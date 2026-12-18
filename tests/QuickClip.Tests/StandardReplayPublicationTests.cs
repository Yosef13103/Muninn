using System.Runtime.InteropServices;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.Tests;

// Synthetic, FFmpeg-free coverage of the Personal standard replay publish step.
// The media bytes are opaque here: publication must be an atomic, authorized
// rename of the staged original, and proof registration stays optional.
public sealed class StandardReplayPublicationTests : IDisposable
{
    // COR_E_IO: the HRESULT of a message-only IOException. Win32 file failures
    // (sharing violation, disk full, existing file) surface as 0x8007xxxx instead.
    private const int CorEIo = unchecked((int)0x80131620);

    private readonly string _root = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "quickclip-standard-publish-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string NewDirectory(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    private ReplaySegmentCatalog NewCatalog() => new(Path.Combine(_root, Guid.NewGuid().ToString("N") + ".sqlite3"));

    private static (ReplaySaveReceipt Receipt, byte[] Media, CaptureEngine.ProofOwnership Ownership) Stage(string directory, byte[]? proof = null, bool video = true, string? proofPath = null)
    {
        string staged = ClipNaming.ReserveStagingPath(directory, ".mkv");
        byte[] media = new byte[4096];
        new Random(17).NextBytes(media);
        File.WriteAllBytes(staged, media);
        CaptureEngine.ProofOwnership ownership = default;
        if (proof != null)
        {
            using var created = new FileStream(proofPath ?? SharedReplayStore.ProofPath(staged), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created.Write(proof);
            created.Flush(flushToDisk: true);
            Assert.True(StandardReplayPublication.TryDescribeCreatedProof(created.SafeFileHandle, out ownership));
        }
        var receipt = new ReplaySaveReceipt(staged, "Fixture", Guid.NewGuid(), 15, TimeSpan.FromSeconds(3), TimeSpan.Zero,
            TimeSpan.Zero, TimeSpan.FromSeconds(3), 17, 17, DateTimeOffset.UnixEpoch, [])
        { VideoOutput = video ? new(96, 64, 30) : null };
        return (receipt, media, ownership);
    }

    [Fact]
    public void Authorized_publish_renames_the_staged_original_byte_for_byte_and_leaves_no_staging_files()
    {
        string directory = NewDirectory("authorized");
        var (receipt, media, ownership) = Stage(directory);
        string path = StandardReplayPublication.Publish(receipt, directory, "Clip", () => true, new object(), NewCatalog(), ownership);

        Assert.Equal(Path.Combine(directory, "Clip.mkv"), path);
        Assert.Equal(media, File.ReadAllBytes(path));
        Assert.False(File.Exists(receipt.Path));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(receipt.Path)));
        Assert.Empty(Directory.EnumerateFiles(directory, ".quickclip-tmp-*"));
    }

    [Theory]
    [InlineData("ordinary", true)]
    [InlineData("failed-stop", false)]
    [InlineData("revoked-stop", false)]
    [InlineData("root-change", false)]
    [InlineData("root-restored", false)]
    [InlineData("source-restored", false)]
    [InlineData("display-restored", false)]
    [InlineData("display-revoked", false)]
    [InlineData("master-revoked-and-reenabled", false)]
    [InlineData("fallback-changed", false)]
    public void Completed_snapshot_publication_requires_successful_ordinary_stop_and_unchanged_grant(string change, bool expected)
    {
        string directory = NewDirectory(change);
        var (receipt, media, ownership) = Stage(directory);
        var settings = new AppSettings { ClipsFolder = directory, RecordingEnabled = true,
            DesktopCaptureEnabled = true, AllowedRecordingDisplays = ["fixture-display"] };
        var boundary = new ReplayAdmissionOrder.Boundary(receipt.SessionId, 1,
            ReplayOverlapMode.CombineAfterRecording, 600, directory, 0, true)
        {
            Permission = (settings.PublicationRevision, settings.RecordingDisableRevision, settings.ManualDesktopPolicyRevision)
        };
        var grant = new CompletedReplayPublication(boundary, RecordingMode.ManualDesktop,
            "fixture-display", explicitDisplay: true, obs: false);
        Assert.False(grant.CanPublishAfterStop(settings));
        grant.Retire(ordinary: change != "revoked-stop", released: change != "failed-stop");
        switch (change)
        {
            case "root-restored": settings.ClipsFolder += "-elsewhere"; settings.ClipsFolder = directory; break;
            case "source-restored": settings.AutomaticObsFallback = AutomaticObsFallback.None; settings.AutomaticObsFallback = null; break;
            case "display-restored": settings.AllowedRecordingDisplays = []; settings.AllowedRecordingDisplays = ["fixture-display"]; break;
            case "root-change": settings.ClipsFolder = NewDirectory("different"); break;
            case "display-revoked": settings.AllowedRecordingDisplays = []; break;
            case "master-revoked-and-reenabled": settings.RecordingEnabled = false; settings.RecordingEnabled = true; break;
            case "fallback-changed": settings.AutomaticObsFallback = AutomaticObsFallback.None; break;
        }
        if (expected)
        {
            string path = StandardReplayPublication.Publish(receipt, directory, "Stopped",
                () => grant.CanPublishAfterStop(settings), new object(), NewCatalog(), ownership);
            Assert.Equal(media, File.ReadAllBytes(path));
            Assert.False(File.Exists(receipt.Path));
        }
        else
        {
            Assert.Throws<IOException>(() => StandardReplayPublication.Publish(receipt, directory, "Stopped",
                () => grant.CanPublishAfterStop(settings), new object(), NewCatalog(), ownership));
            Assert.Equal(media, File.ReadAllBytes(receipt.Path));
        }
    }

    [Fact]
    public void Revoked_authorization_refuses_with_a_path_free_COR_E_IO_and_preserves_the_staged_original()
    {
        string directory = NewDirectory("revoked");
        var (receipt, media, ownership) = Stage(directory, proof: new byte[128]);
        var ex = Assert.Throws<IOException>(() =>
            StandardReplayPublication.Publish(receipt, directory, "Revoked", () => false, new object(), NewCatalog(), ownership));

        // The refusal is the only message-only IOException in this step, so it is
        // the one that reports exactly COR_E_IO; it must not carry private paths.
        Assert.Equal(CorEIo, ex.HResult);
        Assert.DoesNotContain(directory, ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_root, ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.EnumerateFiles(directory, "Revoked*"));
        // Staged media is the caller's to discard; the publish step never deletes it.
        Assert.Equal(media, File.ReadAllBytes(receipt.Path));
    }

    [Fact]
    public void Cancellation_during_authorization_publishes_nothing_and_keeps_the_staged_original()
    {
        string directory = NewDirectory("cancelled");
        var (receipt, media, ownership) = Stage(directory);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            StandardReplayPublication.Publish(receipt, directory, "Cancelled", () =>
            {
                cancelled.Token.ThrowIfCancellationRequested();
                return true;
            }, new object(), NewCatalog(), ownership));

        Assert.Empty(Directory.EnumerateFiles(directory, "Cancelled*"));
        Assert.Equal(media, File.ReadAllBytes(receipt.Path));
    }

    [Fact]
    public void A_locked_staged_file_fails_with_a_Win32_sharing_error_not_COR_E_IO_and_publishes_nothing()
    {
        string directory = NewDirectory("locked-staged");
        var (receipt, media, ownership) = Stage(directory);
        IOException ex;
        using (new FileStream(receipt.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
            ex = Assert.ThrowsAny<IOException>(() =>
                StandardReplayPublication.Publish(receipt, directory, "Locked", () => true, new object(), NewCatalog(), ownership));

        // A still-open writer cannot be flushed or renamed; this is distinguishable
        // from an authorization refusal by HRESULT.
        Assert.NotEqual(CorEIo, ex.HResult);
        Assert.Equal(unchecked((int)0x80070020), ex.HResult);
        Assert.Empty(Directory.EnumerateFiles(directory, "Locked*"));
        Assert.Equal(media, File.ReadAllBytes(receipt.Path));
    }

    [Fact]
    public void Occupied_or_locked_destination_names_are_skipped_and_never_overwritten()
    {
        string directory = NewDirectory("occupied");
        string taken = Path.Combine(directory, "Clip.mkv");
        byte[] unrelated = [1, 2, 3, 4];
        File.WriteAllBytes(taken, unrelated);
        string locked = Path.Combine(directory, "Clip (2).mkv");
        File.WriteAllBytes(locked, unrelated);
        var (receipt, media, ownership) = Stage(directory);

        string path;
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            path = StandardReplayPublication.Publish(receipt, directory, "Clip", () => true, new object(), NewCatalog(), ownership);

        Assert.Equal(Path.Combine(directory, "Clip (3).mkv"), path);
        Assert.Equal(media, File.ReadAllBytes(path));
        Assert.Equal(unrelated, File.ReadAllBytes(taken));
        Assert.Equal(unrelated, File.ReadAllBytes(locked));
    }

    [Fact]
    public void Each_collision_rechecks_authorization_so_a_revocation_mid_publish_stops_before_any_rename()
    {
        string directory = NewDirectory("collision-revoked");
        File.WriteAllBytes(Path.Combine(directory, "Clip.mkv"), [9]);
        var (receipt, media, ownership) = Stage(directory);
        int checks = 0;
        var ex = Assert.Throws<IOException>(() =>
            StandardReplayPublication.Publish(receipt, directory, "Clip", () => ++checks == 1, new object(), NewCatalog(), ownership));

        Assert.Equal(CorEIo, ex.HResult);
        Assert.Equal(2, checks);
        Assert.False(File.Exists(Path.Combine(directory, "Clip (2).mkv")));
        Assert.Equal(media, File.ReadAllBytes(receipt.Path));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(40)]
    public void Short_or_empty_proof_is_ignored_and_removed_without_failing_the_media_publish(int proofBytes)
    {
        string directory = NewDirectory("short-proof-" + proofBytes);
        var (receipt, media, ownership) = Stage(directory, proof: new byte[proofBytes]);
        string path = StandardReplayPublication.Publish(receipt, directory, "Clip", () => true, new object(), NewCatalog(), ownership);

        Assert.Equal(media, File.ReadAllBytes(path));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(path)));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(receipt.Path)));
    }

    [Fact]
    public void Refused_registration_keeps_the_published_media_and_removes_only_its_own_proof()
    {
        string directory = NewDirectory("unregistered");
        var (receipt, media, ownership) = Stage(directory, proof: new byte[128], video: false);
        string path = StandardReplayPublication.Publish(receipt, directory, "Clip", () => true, new object(), NewCatalog(), ownership);

        Assert.Equal(media, File.ReadAllBytes(path));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(path)));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(receipt.Path)));
    }

    [Fact]
    public void Invalid_or_truncated_proof_is_an_optional_sidecar_failure_not_a_media_publish_failure()
    {
        string directory = NewDirectory("invalid-proof");
        byte[] garbage = new byte[257];
        new Random(5).NextBytes(garbage);
        var (receipt, media, ownership) = Stage(directory, proof: garbage);
        string path = StandardReplayPublication.Publish(receipt, directory, "Clip", () => true, new object(), NewCatalog(), ownership);

        Assert.Equal(media, File.ReadAllBytes(path));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(path)));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(receipt.Path)));
    }

    [Fact]
    public void An_unrelated_file_at_the_final_proof_name_is_preserved_and_the_media_still_publishes()
    {
        string directory = NewDirectory("unrelated-proof");
        string foreign = SharedReplayStore.ProofPath(Path.Combine(directory, "Clip.mkv"));
        byte[] unrelated = [7, 7, 7];
        File.WriteAllBytes(foreign, unrelated);
        var (receipt, media, ownership) = Stage(directory, proof: new byte[128]);
        string path = StandardReplayPublication.Publish(receipt, directory, "Clip", () => true, new object(), NewCatalog(), ownership);

        Assert.Equal(Path.Combine(directory, "Clip.mkv"), path);
        Assert.Equal(media, File.ReadAllBytes(path));
        Assert.Equal(unrelated, File.ReadAllBytes(foreign));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(receipt.Path)));
    }

    // Minimal well-formed v3 proof: header, one stream base, one packet, zero history.
    private static byte[] ShapedProof(int extraBytes = 0, ulong magic = 0x33304e554c504351UL)
    {
        byte[] bytes = new byte[40 + 8 + 64 + 4 + extraBytes];
        BitConverter.TryWriteBytes(bytes.AsSpan(0), magic);
        BitConverter.TryWriteBytes(bytes.AsSpan(8), 1L);
        BitConverter.TryWriteBytes(bytes.AsSpan(16), 1L);
        BitConverter.TryWriteBytes(bytes.AsSpan(24), 0L);
        BitConverter.TryWriteBytes(bytes.AsSpan(32), 1);
        BitConverter.TryWriteBytes(bytes.AsSpan(36), 1);
        return bytes;
    }

    [Fact]
    public void Proof_shape_check_accepts_the_native_layout_and_rejects_garbage_or_size_mismatch()
    {
        string directory = NewDirectory("proof-shape");
        string good = Path.Combine(directory, "good.proof");
        File.WriteAllBytes(good, ShapedProof());
        Assert.True(StandardReplayPublication.ProofShapeValid(good, new FileInfo(good).Length));
        // A stamp that disagrees with the opened file is not the proof that was captured.
        Assert.False(StandardReplayPublication.ProofShapeValid(good, new FileInfo(good).Length + 1));

        string legacyWithHistory = Path.Combine(directory, "legacy.proof");
        File.WriteAllBytes(legacyWithHistory, ShapedProof(magic: 0x32304e554c504351UL));
        Assert.False(StandardReplayPublication.ProofShapeValid(legacyWithHistory, new FileInfo(legacyWithHistory).Length));

        string oversized = Path.Combine(directory, "oversized.proof");
        File.WriteAllBytes(oversized, ShapedProof(extraBytes: 200_000));
        Assert.False(StandardReplayPublication.ProofShapeValid(oversized, new FileInfo(oversized).Length));

        string garbage = Path.Combine(directory, "garbage.proof");
        byte[] random = new byte[257];
        new Random(5).NextBytes(random);
        File.WriteAllBytes(garbage, random);
        Assert.False(StandardReplayPublication.ProofShapeValid(garbage, random.Length));
    }

    [Fact]
    public void Missing_or_trailing_v3_history_is_not_registered_and_media_still_publishes()
    {
        foreach (byte[] malformed in new[] { ShapedProof()[..^4], ShapedProof(extraBytes: 1) })
        {
            string directory = NewDirectory(Guid.NewGuid().ToString("N"));
            var (receipt, media, ownership) = Stage(directory, proof: malformed);
            string stagedProof = SharedReplayStore.ProofPath(receipt.Path);
            Assert.False(StandardReplayPublication.ProofShapeValid(stagedProof, malformed.Length));
            string path = StandardReplayPublication.Publish(receipt, directory, "Clip", () => true, new object(), NewCatalog(), ownership);
            Assert.Equal(media, File.ReadAllBytes(path));
            Assert.False(File.Exists(SharedReplayStore.ProofPath(path)));
            Assert.False(File.Exists(stagedProof));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Replaced_staged_proof_is_never_published_or_deleted(bool authorized)
    {
        string directory = NewDirectory("replaced-proof-" + authorized);
        var (receipt, media, ownership) = Stage(directory, proof: ShapedProof());
        string stagedProof = SharedReplayStore.ProofPath(receipt.Path);
        string original = stagedProof + ".displaced";
        byte[] foreign = ShapedProof(extraBytes: 8);
        bool Replace()
        {
            File.Move(stagedProof, original);
            File.WriteAllBytes(stagedProof, foreign);
            return authorized;
        }
        if (authorized)
        {
            string path = StandardReplayPublication.Publish(receipt, directory, "Clip", Replace, new object(), NewCatalog(), ownership);
            Assert.Equal(media, File.ReadAllBytes(path));
            Assert.False(File.Exists(SharedReplayStore.ProofPath(path)));
        }
        else
        {
            Assert.Throws<IOException>(() =>
                StandardReplayPublication.Publish(receipt, directory, "Clip", Replace, new object(), NewCatalog(), ownership));
            Assert.Equal(media, File.ReadAllBytes(receipt.Path));
        }
        Assert.Equal(foreign, File.ReadAllBytes(stagedProof));
        Assert.Equal(ShapedProof(), File.ReadAllBytes(original));
    }

    [Fact]
    public void Verified_sibling_rename_never_moves_a_replacement_or_overwrites_a_destination()
    {
        string directory = NewDirectory("exact-rename");
        string source = Path.Combine(directory, "source.proof");
        string destination = Path.Combine(directory, "destination.proof");
        string displaced = Path.Combine(directory, "displaced.proof");
        byte[] original = ShapedProof();
        byte[] foreign = [1, 2, 3];
        File.WriteAllBytes(source, original);
        var expected = MediaSource.Capture(source).Stamp;
        File.Move(source, displaced);
        File.WriteAllBytes(source, foreign);

        Assert.False(LibraryFiles.TryRenameVerifiedSibling(source, expected, destination));
        Assert.Equal(foreign, File.ReadAllBytes(source));
        Assert.False(File.Exists(destination));
        File.WriteAllBytes(destination, foreign);
        var current = MediaSource.Capture(displaced).Stamp;
        Assert.False(LibraryFiles.TryRenameVerifiedSibling(displaced, current, destination));
        Assert.Equal(foreign, File.ReadAllBytes(destination));
        Assert.Equal(original, File.ReadAllBytes(displaced));
        File.Delete(destination);
        Assert.True(LibraryFiles.TryRenameVerifiedSibling(displaced, current, destination));
        Assert.Equal(original, File.ReadAllBytes(destination));
        Assert.False(File.Exists(displaced));
        Assert.True(current.MatchesPublishedRename(MediaSource.Capture(destination).Stamp));
    }

    [Fact]
    public void Shape_valid_proof_that_is_registered_stays_beside_the_published_media()
    {
        string directory = NewDirectory("registered-proof");
        var (receipt, media, ownership) = Stage(directory, proof: ShapedProof());
        var catalog = NewCatalog();
        string path = StandardReplayPublication.Publish(receipt, directory, "Clip", () => true, new object(), catalog, ownership);

        Assert.Equal(media, File.ReadAllBytes(path));
        Assert.Equal(ShapedProof(), File.ReadAllBytes(SharedReplayStore.ProofPath(path)));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(receipt.Path)));
    }

    [Fact]
    public void Shape_valid_but_unregistrable_proof_is_removed_and_a_foreign_final_proof_is_untouched()
    {
        string directory = NewDirectory("unregistrable-shaped");
        var (receipt, media, ownership) = Stage(directory, proof: ShapedProof(), video: false);
        string path = StandardReplayPublication.Publish(receipt, directory, "Clip", () => true, new object(), NewCatalog(), ownership);
        Assert.Equal(media, File.ReadAllBytes(path));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(path)));

        string foreignDirectory = NewDirectory("foreign-shaped");
        string foreign = SharedReplayStore.ProofPath(Path.Combine(foreignDirectory, "Clip.mkv"));
        byte[] unrelated = ShapedProof(extraBytes: 4);
        File.WriteAllBytes(foreign, unrelated);
        var (second, secondMedia, secondOwnership) = Stage(foreignDirectory, proof: ShapedProof());
        string secondPath = StandardReplayPublication.Publish(second, foreignDirectory, "Clip", () => true, new object(), NewCatalog(), secondOwnership);
        Assert.Equal(secondMedia, File.ReadAllBytes(secondPath));
        Assert.Equal(unrelated, File.ReadAllBytes(foreign));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(second.Path)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Absent_or_refused_native_ownership_preserves_foreign_staged_proof(bool refused)
    {
        string directory = NewDirectory("foreign-native-" + refused);
        var (receipt, media, _) = Stage(directory);
        string sidecar = SharedReplayStore.ProofPath(receipt.Path);
        byte[] foreign = ShapedProof();
        File.WriteAllBytes(sidecar, foreign);
        var ownership = new CaptureEngine.ProofOwnership
        {
            Status = (int)(refused ? CaptureEngine.ProofOwnershipStatus.Refused : CaptureEngine.ProofOwnershipStatus.None)
        };
        string path = StandardReplayPublication.Publish(receipt, directory, "Clip", () => true, new object(), NewCatalog(), ownership);
        Assert.Equal(media, File.ReadAllBytes(path));
        Assert.Equal(foreign, File.ReadAllBytes(sidecar));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(path)));
    }

    [Fact]
    public void Owned_proof_cleanup_refuses_same_size_replacement()
    {
        string directory = NewDirectory("owned-cleanup");
        var (receipt, _, ownership) = Stage(directory, ShapedProof());
        string sidecar = SharedReplayStore.ProofPath(receipt.Path);
        string displaced = sidecar + ".original";
        File.Move(sidecar, displaced);
        byte[] foreign = ShapedProof(magic: 0x32304e554c504351UL);
        File.WriteAllBytes(sidecar, foreign);
        Assert.False(StandardReplayPublication.TryDeleteOwnedProof(sidecar, ownership));
        Assert.Equal(foreign, File.ReadAllBytes(sidecar));
        Assert.True(StandardReplayPublication.TryDeleteOwnedProof(displaced, ownership));
        Assert.False(File.Exists(displaced));
    }

    [Fact]
    public void Proof_ownership_layout_matches_the_native_export()
    {
        Assert.Equal(40, Marshal.SizeOf<CaptureEngine.ProofOwnership>());
        Assert.Equal(8, Offset(nameof(CaptureEngine.ProofOwnership.VolumeSerial)));
        Assert.Equal(16, Offset(nameof(CaptureEngine.ProofOwnership.FileIdLow)));
        Assert.Equal(24, Offset(nameof(CaptureEngine.ProofOwnership.FileIdHigh)));
        Assert.Equal(32, Offset(nameof(CaptureEngine.ProofOwnership.Bytes)));

        static int Offset(string field) => (int)Marshal.OffsetOf<CaptureEngine.ProofOwnership>(field);
    }

    [Fact]
    public void Owned_proof_cleanup_compares_the_high_half_of_the_file_id()
    {
        string directory = NewDirectory("owned-high-id");
        byte[] proof = ShapedProof();
        var (receipt, _, ownership) = Stage(directory, proof);
        string sidecar = SharedReplayStore.ProofPath(receipt.Path);
        var mismatched = ownership;
        mismatched.FileIdHigh ^= 1;
        Assert.False(StandardReplayPublication.TryDeleteOwnedProof(sidecar, mismatched));
        Assert.Equal(proof, File.ReadAllBytes(sidecar));
        Assert.True(StandardReplayPublication.TryDeleteOwnedProof(sidecar, ownership));
        Assert.False(File.Exists(sidecar));
    }

    [Fact]
    public void Private_proof_is_registered_in_place_without_an_adjacent_sidecar()
    {
        string directory = NewDirectory("private-registered");
        var catalog = NewCatalog();
        string proof = catalog.ReserveProofPath();
        Assert.True(catalog.IsPrivateProof(proof));
        Assert.False(File.Exists(proof));
        Assert.False(catalog.IsPrivateProof(Path.Combine(catalog.ProofDirectory, "not-a-guid.proof")));
        Assert.False(catalog.IsPrivateProof(Path.Combine(catalog.ProofDirectory, "nested", Path.GetFileName(proof))));
        var (receipt, media, ownership) = Stage(directory, ShapedProof(), proofPath: proof);
        var stamp = MediaSource.Capture(proof).Stamp;
        string path = StandardReplayPublication.Publish(receipt, directory, "Clip", () => true,
            new object(), catalog, ownership, proof);

        Assert.Equal(media, File.ReadAllBytes(path));
        Assert.Equal(ShapedProof(), File.ReadAllBytes(proof));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(path)));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(receipt.Path)));
        var registered = catalog.ReadStandardUnionSources([path], default)[path];
        Assert.Equal(proof, registered.Packets.Proof.Path);
        Assert.Equal(stamp, registered.Packets.Proof.Stamp);
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("unregistrable")]
    [InlineData("no-catalog")]
    public void Private_optional_proof_failure_preserves_media_and_removes_owned_proof(string failure)
    {
        string directory = NewDirectory("private-" + failure);
        var catalog = NewCatalog();
        string proof = catalog.ReserveProofPath();
        var (receipt, media, ownership) = Stage(directory,
            failure == "invalid" ? new byte[128] : ShapedProof(),
            video: failure != "unregistrable", proofPath: proof);
        string path = StandardReplayPublication.Publish(receipt, directory, "Clip", () => true,
            new object(), failure == "no-catalog" ? null : catalog, ownership, proof);

        Assert.Equal(media, File.ReadAllBytes(path));
        Assert.False(File.Exists(proof));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(path)));
        Assert.Empty(catalog.ReadStandardUnionSources([path], default));
    }

    [Fact]
    public void Private_refused_creation_never_deletes_or_registers_a_foreign_proof()
    {
        string directory = NewDirectory("private-refused");
        var catalog = NewCatalog();
        string proof = catalog.ReserveProofPath();
        byte[] foreign = ShapedProof();
        File.WriteAllBytes(proof, foreign);
        var (receipt, media, _) = Stage(directory);
        var ownership = new CaptureEngine.ProofOwnership
        {
            Status = (int)CaptureEngine.ProofOwnershipStatus.Refused
        };
        string path = StandardReplayPublication.Publish(receipt, directory, "Clip", () => true,
            new object(), catalog, ownership, proof);

        Assert.Equal(media, File.ReadAllBytes(path));
        Assert.Equal(foreign, File.ReadAllBytes(proof));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(path)));
        Assert.Empty(catalog.ReadStandardUnionSources([path], default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Private_replaced_proof_is_preserved_even_when_publication_is_cancelled(bool cancelled)
    {
        string directory = NewDirectory("private-replaced-" + cancelled);
        var catalog = NewCatalog();
        string proof = catalog.ReserveProofPath();
        var (receipt, media, ownership) = Stage(directory, ShapedProof(), proofPath: proof);
        string displaced = proof + ".displaced";
        byte[] foreign = ShapedProof();
        foreign[48] ^= 1; // Same size; distinct file identity.
        bool Replace()
        {
            File.Move(proof, displaced);
            File.WriteAllBytes(proof, foreign);
            if (cancelled) throw new OperationCanceledException();
            return true;
        }

        if (cancelled)
        {
            Assert.Throws<OperationCanceledException>(() => StandardReplayPublication.Publish(
                receipt, directory, "Clip", Replace, new object(), catalog, ownership, proof));
            Assert.Equal(media, File.ReadAllBytes(receipt.Path));
            Assert.False(File.Exists(Path.Combine(directory, "Clip.mkv")));
        }
        else
        {
            string path = StandardReplayPublication.Publish(receipt, directory, "Clip", Replace,
                new object(), catalog, ownership, proof);
            Assert.Equal(media, File.ReadAllBytes(path));
            Assert.False(File.Exists(SharedReplayStore.ProofPath(path)));
            Assert.Empty(catalog.ReadStandardUnionSources([path], default));
        }
        Assert.Equal(foreign, File.ReadAllBytes(proof));
        Assert.Equal(ShapedProof(), File.ReadAllBytes(displaced));
    }

    [Fact]
    public void Private_owned_proof_is_removed_on_cancellation_but_staged_media_is_unchanged()
    {
        string directory = NewDirectory("private-cancelled");
        var catalog = NewCatalog();
        string proof = catalog.ReserveProofPath();
        var (receipt, media, ownership) = Stage(directory, ShapedProof(), proofPath: proof);
        Assert.Throws<OperationCanceledException>(() => StandardReplayPublication.Publish(
            receipt, directory, "Clip", () => throw new OperationCanceledException(),
            new object(), catalog, ownership, proof));

        Assert.Equal(media, File.ReadAllBytes(receipt.Path));
        Assert.False(File.Exists(proof));
        Assert.False(File.Exists(Path.Combine(directory, "Clip.mkv")));
    }

    [Fact]
    public void Missing_catalog_or_proof_path_does_not_touch_legacy_sidecar()
    {
        string directory = NewDirectory("private-missing");
        var (receipt, media, _) = Stage(directory);
        string foreign = SharedReplayStore.ProofPath(receipt.Path);
        File.WriteAllBytes(foreign, ShapedProof());
        string path = StandardReplayPublication.Publish(receipt, directory, "Clip", () => true,
            new object(), null, default, null);

        Assert.Equal(media, File.ReadAllBytes(path));
        Assert.Equal(ShapedProof(), File.ReadAllBytes(foreign));
        Assert.False(File.Exists(SharedReplayStore.ProofPath(path)));
    }

    [Fact]
    public void Unavailable_private_directory_refuses_reservation_without_mutating_occupant()
    {
        var catalog = NewCatalog();
        byte[] foreign = [2, 3, 5];
        File.WriteAllBytes(catalog.ProofDirectory, foreign);
        Assert.ThrowsAny<IOException>(() => catalog.ReserveProofPath());
        Assert.Equal(foreign, File.ReadAllBytes(catalog.ProofDirectory));
    }

    [Fact]
    public void Stage_diagnostics_are_bounded_and_path_free()
    {
        string secret = Path.Combine(_root, "private", "Clip.mkv");
        var refusal = new IOException("refused " + secret);
        Assert.True(StandardReplayPublication.IsPermissionRefusal(refusal));
        Assert.False(StandardReplayPublication.IsPermissionRefusal(new FileNotFoundException("x", secret)));

        foreach (StandardReplayPublication.Stage stage in Enum.GetValues<StandardReplayPublication.Stage>())
        {
            string text = StandardReplayPublication.Describe(stage, refusal);
            Assert.DoesNotContain(_root, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("unknown", text);
            Assert.Contains("0x80131620", text);
            Assert.True(text.Length < 120);
            Assert.DoesNotContain(_root, StandardReplayPublication.Describe(stage, null), StringComparison.OrdinalIgnoreCase);
        }
    }
}
