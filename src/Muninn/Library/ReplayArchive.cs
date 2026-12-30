using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Muninn.Discovery;
using Muninn.Gallery;
using Muninn.Media;
using Muninn.Recording;

namespace Muninn.Library;

// Adapted from the SSD donor's journal and verified copy. Pending media stays private.
// The Gallery, proof catalog and remux worker see only the single final path.
internal sealed record ReplayArchiveJob(Guid Id, string Root, string Directory, string PhysicalDirectory,
    string Stem, MediaSource Original, MediaSource? Proof, ReplaySaveReceipt Receipt, ClipDetails Details,
    string? Destination = null, FileStamp? VerifiedCopy = null, string? Hash = null, bool Committed = false,
    Guid CopyId = default, FileStamp? Writing = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReplayPendingLink? Pending = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Unpublished = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CleanupOnly = false)
{
    // Copy checkpoints can change the collision suffix, never the selected folder or source.
    internal bool SamePendingSource(ReplayArchiveJob other) =>
        Id == other.Id && Original == other.Original && Receipt.SessionId == other.Receipt.SessionId &&
        Root == other.Root && Directory == other.Directory && PhysicalDirectory == other.PhysicalDirectory &&
        Stem == other.Stem;
}

// Receipts always live in the private profile (Root\jobs). Staged media lives either in
// Root\media or, when the owner selects a verified SSD folder, in that folder's
// "Muninn Replay Staging\media". A bound instance (For) fixes the media folder for one
// save, so a settings change between planning and staging cannot redirect the file.
internal sealed class ReplayArchiveStore(string root, ReplaySegmentCatalog catalog, Func<AppSettings> settings,
    Func<string, bool> reserved, string? mediaDirectory = null)
{
    internal const string SelectedStagingFolder = "Muninn Replay Staging";
    internal const string StagingMarker = ".muninn-replay-staging.json";
    internal bool PreferShortcut { get; set; }
    internal PendingReplays? Pending { get; init; }
    private const int MaxManifestBytes = 1 << 20;
    internal string Root { get; } = Path.GetFullPath(root);
    private string DefaultMediaDirectory => Path.Combine(Root, "media");
    internal string MediaDirectory { get; } = mediaDirectory == null ? Path.Combine(Path.GetFullPath(root), "media") : Path.GetFullPath(mediaDirectory);
    private string JobsDirectory => Path.Combine(Root, "jobs");
    private string Manifest(Guid id) => Path.Combine(JobsDirectory, $"{id:N}.json");
    private string Media(Guid id) => Path.Combine(MediaDirectory, $"{id:N}.mkv");

    /// <summary>The owned staging area inside a selected folder; null when the folder is not a plain local path.</summary>
    internal static string? SelectedStagingRoot(string? folder) =>
        CatalogPaths.LocalPath(folder) is { } local ? Path.Combine(local, SelectedStagingFolder) : null;

    /// <summary>The same receipt queue with new staged media written to <paramref name="stagingRoot"/>\media.</summary>
    internal ReplayArchiveStore For(string stagingRoot) =>
        new(Root, catalog, settings, reserved, Path.Combine(Path.GetFullPath(stagingRoot), "media"))
        { PreferShortcut = PreferShortcut, Pending = Pending };

    // A receipt may name media in the default folder or in any marked selected staging area,
    // including one the owner has since deselected: pending transfers must still drain.
    private bool IsStagedMedia(ReplayArchiveJob job)
    {
        string path = job.Original.Path;
        if (!Path.IsPathFullyQualified(path) || Path.GetFullPath(path) != path ||
            !string.Equals(Path.GetFileName(path), $"{job.Id:N}.mkv", StringComparison.Ordinal))
            return false;
        string? directory = Path.GetDirectoryName(path);
        if (directory == null || LibraryFiles.Within(directory, job.Root)) return false;
        if (SavedRecordingFolders.Paths.Equals(directory, DefaultMediaDirectory) ||
            SavedRecordingFolders.Paths.Equals(directory, MediaDirectory)) return true;
        string? area = Path.GetDirectoryName(directory);
        return area != null && string.Equals(Path.GetFileName(directory), "media", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Path.GetFileName(area), SelectedStagingFolder, StringComparison.OrdinalIgnoreCase) &&
            LibraryFiles.InspectPath(Path.Combine(area, StagingMarker), false) == ClipAvailability.Available;
    }

    internal void EnsureDirectories()
    {
        string? selectedArea = SavedRecordingFolders.Paths.Equals(MediaDirectory, DefaultMediaDirectory) ? null : Path.GetDirectoryName(MediaDirectory);
        foreach (string directory in new[] { Root, JobsDirectory, selectedArea, MediaDirectory })
        {
            if (directory == null) continue;
            if (ClipLibrary.IsMomentsPath(directory) || ManagedLibraryArea.Contains(directory) ||
                LibraryFiles.InspectPath(directory, true) == ClipAvailability.Unavailable)
                throw new IOException("The replay staging directory is unavailable or linked.");
            Directory.CreateDirectory(directory);
            using var pin = LibraryFiles.OpenSafeDirectory(directory);
            if (directory == selectedArea && LibraryFiles.InspectPath(Path.Combine(directory, StagingMarker), false) == ClipAvailability.Missing)
            {
                using var marker = new FileStream(Path.Combine(directory, StagingMarker), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                JsonSerializer.Serialize(marker, new { Product = "Muninn", Kind = "replay-staging", Version = 1 });
                marker.Flush(flushToDisk: true);
            }
        }
    }

    internal static string Physical(string path)
    {
        using var pin = LibraryFiles.OpenSafeDirectory(path);
        var stable = LibraryFiles.StablePath(pin);
        if (!stable.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase))
            throw new IOException("The archive destination volume could not be verified.");
        return stable;
    }

    private bool Authorized(ReplayArchiveJob job)
    {
        var current = settings();
        if (!SavedRecordingFolders.Paths.Equals(current.ClipsFolder, job.Root) ||
            LibraryFiles.RootPath(job.Root) != job.Root || !Path.IsPathFullyQualified(job.Directory) ||
            Path.GetFullPath(job.Directory) != job.Directory || !LibraryFiles.Within(job.Directory, job.Root) ||
            LibraryFiles.Within(job.Directory, Root) || LibraryFiles.Within(Root, job.Root) ||
            string.IsNullOrWhiteSpace(job.Stem) || job.Stem.Length > 200 || !CatalogPaths.SafeLeaf(job.Stem))
            return false;
        string target = job.Destination ?? Path.Combine(job.Directory, job.Stem + ".mkv");
        return Path.GetDirectoryName(target) == job.Directory && CatalogPaths.SafeLeaf(Path.GetFileName(target)) &&
            Path.GetExtension(target) == ".mkv" && !LibraryFiles.IsExcluded(job.Root, target, [.. current.LibraryExclusions ?? []]) &&
            job.Id != Guid.Empty && job.Original is { Stamp.Identity: not null, Stamp.Bytes: > 0 } &&
            IsStagedMedia(job) && job.Receipt is { SessionId: var session, FirstSourceId: > 0 } &&
            job.Receipt.Path == job.Original.Path && !job.Receipt.SpansCaptureEpochs && session != Guid.Empty &&
            job.Details?.RecordingSessionId == session && job.Details.Game == job.Receipt.Game &&
            (job.Pending == null || job.Pending.Stamp.Identity != null &&
                job.Pending.Stamp.Identity != job.Original.Stamp.Identity &&
                job.Pending.ShortcutHash is null or { Length: 64 }) &&
            job.Receipt.Markers != null && job.Details.Bookmarks != null &&
            (job.Proof == null || job.Proof.Stamp.Identity != null && catalog.IsPrivateProof(job.Proof.Path)) &&
            (job.Writing == null || job.CopyId != Guid.Empty && job.VerifiedCopy == null &&
                job.Writing is { Identity: not null, Bytes: 0 } && job.Writing.Value.Identity != job.Original.Stamp.Identity) &&
            (!job.Unpublished || job.VerifiedCopy != null && !job.Committed) &&
            (!job.CleanupOnly || job.Committed && job.Pending != null) &&
            (job.VerifiedCopy == null
                ? job.Hash == null && !job.Committed && job.Destination == null
                : job.CopyId != Guid.Empty && job.Hash?.Length == 64 && job.Destination != null &&
                  job.VerifiedCopy.Value.Identity != null && job.VerifiedCopy.Value.Bytes == job.Original.Stamp.Bytes &&
                  job.VerifiedCopy.Value.Identity != job.Original.Stamp.Identity);
    }

    internal bool CanViewPending(ReplayArchiveJob job)
    {
        var current = settings();
        string area = Path.GetDirectoryName(Path.GetDirectoryName(job.Original.Path)!)!;
        return SavedRecordingFolders.Paths.Equals(current.ClipsFolder, job.Root) &&
            ReplayStagingRuntime.OutsideLibraries(area, [current.ClipsFolder, .. current.AdditionalClipSources ?? []]) &&
            !LibraryFiles.IsExcluded(job.Root, Path.Combine(job.Directory, job.Stem + ".mkv"),
                [.. current.LibraryExclusions ?? []]);
    }

    internal IDisposable? OpenPending(ReplayArchiveJob job)
    {
        try
        {
            if (!CanViewPending(job)) return null;
            using var pin = LibraryFiles.OpenSafeDirectory(JobsDirectory);
            // Check the immutable binding, allowing the worker to atomically
            // replace the journal with a later copy checkpoint during the read.
            string path = Manifest(job.Id);
            if (LibraryFiles.InspectPath(path, false) != ClipAvailability.Available) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > MaxManifestBytes || !LibraryFiles.HasSingleLink(stream.SafeFileHandle) ||
                !string.Equals(LibraryFiles.StablePath(stream.SafeFileHandle),
                    Path.Combine(LibraryFiles.StablePath(pin), Path.GetFileName(path)), StringComparison.OrdinalIgnoreCase))
                return null;
            var current = JsonSerializer.Deserialize<ReplayArchiveJob>(stream);
            if (current == null || !Authorized(current) || !job.SamePendingSource(current)) return null;
            var held = job.Original.OpenVerified();
            if (LibraryFiles.HasSingleLink(held)) return held;
            held.Dispose();
        }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex) ||
            ex is ExportException or ArgumentException or JsonException or InvalidOperationException) { }
        return null;
    }

    // Flush the manifest before its atomic install. The recorder gate protects only
    // the last policy check and rename, never the flush, copy or database work.
    private void Persist(ReplayArchiveJob job, Action<Action>? admit = null)
    {
        using var pin = LibraryFiles.OpenSafeDirectory(JobsDirectory);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(job);
        if (bytes.Length > MaxManifestBytes) throw new IOException("Replay receipt is too large.");
        string path = Manifest(job.Id);
        string temp = path + $".{Guid.NewGuid():N}.tmp";
        using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            file.Write(bytes);
            file.Flush(flushToDisk: true);
        }
        var staged = MediaSource.Capture(temp);
        try
        {
            if (admit != null) admit(() => File.Move(temp, path));
            else File.Replace(temp, path, null);
        }
        catch
        {
            LibraryFiles.TryDeleteVerified(temp, staged.Stamp, requireSingleLink: true);
            throw;
        }
    }

    internal ReplayArchiveJob Stage(ReplaySaveReceipt receipt, ClipDetails details, string destinationRoot,
        string directory, string stem, MediaSource? proof, Action<Guid, Action> admit, string? physicalDirectory = null)
    {
        using var pin = LibraryFiles.OpenSafeDirectory(MediaDirectory);
        if (Path.GetDirectoryName(receipt.Path) != MediaDirectory ||
            LibraryFiles.InspectPath(receipt.Path, false) != ClipAvailability.Available)
            throw new IOException("Invalid replay staging file.");
        var original = Flush(receipt.Path);
        if (proof != null && (!catalog.IsPrivateProof(proof.Path) || Flush(proof.Path) != proof))
            throw new IOException("The staged packet proof changed.");
        Guid id = Guid.NewGuid();
        string path = Media(id);
        var job = new ReplayArchiveJob(id, destinationRoot, directory, physicalDirectory ?? Physical(directory), stem,
            original with { Path = path }, proof, receipt with { Path = path }, details);
        if (!Authorized(job)) throw new IOException("Archive destination is no longer authorized.");
        if (!LibraryFiles.TryRenameVerifiedSibling(original.Path, original.Stamp, path))
            throw new IOException("Could not place the staged replay.");
        try
        {
            var placed = MediaSource.Capture(path);
            if (!original.Stamp.MatchesPublishedRename(placed.Stamp))
                throw new IOException("Staged replay identity changed.");
            job = job with { Original = placed };
            using var held = placed.OpenVerified();
            Persist(job, install => admit(id, Pending == null ? install : () => Pending.Install(this, job, install)));
            return job;
        }
        catch
        {
            if (LibraryFiles.InspectPath(path, false) == ClipAvailability.Available)
            {
                var stamp = MediaSource.Capture(path).Stamp;
                if (original.Stamp.MatchesPublishedRename(stamp))
                    LibraryFiles.TryDeleteVerified(path, stamp, requireSingleLink: true);
            }
            throw;
        }
    }

    private static MediaSource Flush(string path)
    {
        if (LibraryFiles.InspectPath(path, false) != ClipAvailability.Available)
            throw new IOException("Replay file is unavailable.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        stream.Flush(flushToDisk: true);
        if (!LibraryFiles.HasSingleLink(stream.SafeFileHandle)) throw new IOException("Unexpected media link.");
        return new(path, LibraryFiles.ReadStamp(stream.SafeFileHandle));
    }

    internal List<ReplayArchiveJob> Load(out int skipped)
    {
        var jobs = Load(out int transient, out int unreadable);
        skipped = transient + unreadable;
        return jobs;
    }

    // skipped: receipts that could not be opened right now (access/sharing) and may load on a later attempt.
    // unreadable: receipts that never will (oversized, corrupt, wrong name, no longer authorized). They stay on
    // disk untouched, together with the staged media they describe.
    internal List<ReplayArchiveJob> Load(out int skipped, out int unreadable)
    {
        skipped = 0;
        unreadable = 0;
        var jobs = new List<ReplayArchiveJob>();
        if (LibraryFiles.InspectPath(JobsDirectory, true) == ClipAvailability.Missing) return jobs;
        using var pin = LibraryFiles.OpenSafeDirectory(JobsDirectory);
        foreach (string path in Directory.EnumerateFiles(JobsDirectory, "*.json"))
        {
            try
            {
                using var file = new FileStream(LibraryFiles.OpenMedia(path), FileAccess.Read);
                if (file.Length > MaxManifestBytes) { unreadable++; continue; }
                var job = JsonSerializer.Deserialize<ReplayArchiveJob>(file);
                if (job != null && path == Manifest(job.Id) && Authorized(job)) jobs.Add(job);
                else unreadable++;
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
            {
                unreadable++;
            }
            catch (Exception ex) when (LibraryFiles.IsAccessError(ex))
            {
                skipped++;
            }
        }
        return jobs;
    }

    internal ReplaySaveReceipt Archive(ReplayArchiveJob job, CancellationToken token,
        Action<ReplayArchiveJob>? checkpoint = null) => ArchiveWithCleanup(job, token, checkpoint).Receipt;

    internal static IDisposable OpenDestination(ReplayArchiveJob job, string physicalRoot)
    {
        string expectedDirectory = Path.Combine(physicalRoot, Path.GetRelativePath(job.Root, job.Directory));
        if (!string.Equals(job.PhysicalDirectory, expectedDirectory, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The destination volume changed.");
        RecordingCollections.EnsureSaveDirectory(job.Root, job.Directory);
        var destination = LibraryFiles.OpenSafeDirectory(job.Directory);
        try
        {
            if (!string.Equals(LibraryFiles.StablePath(destination), job.PhysicalDirectory, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The destination volume changed.");
            return destination;
        }
        catch { destination.Dispose(); throw; }
    }

    internal (ReplaySaveReceipt Receipt, bool CleanupPending) ArchiveWithCleanup(ReplayArchiveJob job,
        CancellationToken token, Action<ReplayArchiveJob>? checkpoint = null,
        Func<ReplayArchiveJob, MediaSource, bool>? deferRetirement = null)
    {
        token.ThrowIfCancellationRequested();
        if (!Authorized(job)) throw new IOException("Archive authorization changed.");
        using var receipts = LibraryFiles.OpenSafeDirectory(JobsDirectory);
        _ = VerifyManifest(job);
        bool resumed = job.VerifiedCopy != null;
        using var sourceDirectory = LibraryFiles.OpenSafeDirectory(Path.GetDirectoryName(job.Original.Path)!);
        using var rootDirectory = LibraryFiles.OpenSafeDirectory(job.Root);
        using var destination = OpenDestination(job, LibraryFiles.StablePath(rootDirectory));
        if (!job.Committed) job = PublishPendingAccess(job);
        // Only a journal that positively precedes rename can authorize a fresh copy.
        // Older receipts and a missing published destination are ambiguous. Keep the SSD source.
        if (job.Unpublished && LibraryFiles.InspectPath(Partial(job), false) == ClipAvailability.Missing)
        {
            if (LibraryFiles.InspectPath(job.Destination!, false) != ClipAvailability.Missing)
                throw new IOException("The unplaced archive copy moved or its destination is occupied.");
            using var original = job.Original.OpenVerified(sequential: true);
            if (LibraryFiles.HashMedia(original, token) != job.Hash)
                throw new IOException("The staged original changed before archive recovery.");
            job = job with { Unpublished = false, VerifiedCopy = null, Destination = null, Hash = null, CopyId = default };
        }
        if (job.VerifiedCopy == null)
        {
            string final = NextPath(job, token);
            if (job.Writing == null || LibraryFiles.InspectPath(Partial(job), false) == ClipAvailability.Missing)
                job = job with { CopyId = Guid.NewGuid(), Writing = null };
            var (stamp, hash) = CopyVerified(job, token);
            job = job with { Destination = final, VerifiedCopy = stamp, Hash = hash, Writing = null, Unpublished = true };
            Persist(job);
            checkpoint?.Invoke(job);
        }

        string path = job.Destination!;
        FileStamp copy = job.VerifiedCopy.Value;
        if (!job.Committed && LibraryFiles.InspectPath(Partial(job), false) == ClipAvailability.Available)
        {
            if (!Authorized(job) || job.Original.Stamp.Identity == null)
                throw new IOException("Archive placement was revoked.");
            using var source = job.Original.OpenVerified();
            if (LibraryFiles.InspectPath(path, false) != ClipAvailability.Missing ||
                reserved(path) || catalog.HasRegisteredStandardPath(path))
                path = NextPath(job, token);
            job = job with { Destination = path, Unpublished = false };
            Persist(job);
            token.ThrowIfCancellationRequested();
            if (!Authorized(job)) throw new IOException("The archive destination was revoked before placement.");
            Pending?.TrackPlacement(job.Id, new(path, copy));
            if (!LibraryFiles.TryRenameVerifiedSibling(Partial(job), copy, path))
                throw new IOException("The verified copy cannot be placed.");
            checkpoint?.Invoke(job);
        }
        else if (job.Unpublished) throw new IOException("The verified archive partial is unavailable.");
        else Pending?.TrackPlacement(job.Id, new(path, copy));
        using var current = LibraryFiles.OpenMedia(path, sequential: true);
        var placed = LibraryFiles.ReadStamp(current);
        if (!copy.MatchesPublishedRename(placed) || !LibraryFiles.HasSingleLink(current) ||
            !LibraryFiles.StablePath(current).Equals(Path.Combine(job.PhysicalDirectory, Path.GetFileName(path)), StringComparison.OrdinalIgnoreCase) ||
            LibraryFiles.HashMedia(current, token) != job.Hash || LibraryFiles.ReadStamp(current) != placed)
            throw new IOException("Archive content or identity verification failed.");
        var receipt = job.Receipt with { Path = path, PublishedMedia = new(path, placed), PublishedDetails = job.Details };
        // A legacy job has no captured overlap policy. Protect its cleanup and resume
        // ordinary remux without inferring permission to combine from today's settings.
        catalog.Remember(receipt with { ArchiveJobId = job.Id,
            FollowUp = receipt.FollowUp ?? new(job.Id, job.Root, 0, false) });
        if (!job.Committed)
        {
            using var source = job.Original.OpenVerified();
            if (!Authorized(job)) throw new IOException("Archive destination changed before registration.");
            if (job.Proof is { } proof)
            {
                using var held = proof.OpenVerified();
                if (!StandardReplayPublication.ProofShapeValid(held, proof.Stamp.Bytes) ||
                    catalog.Register(receipt, proof, placed, standard: true) == null)
                    throw new IOException("The archive proof could not be registered.");
            }
            if (Recorder.VerifyAdmission(path, receipt.SessionId) == null)
                ClipDetailsStore.Write(path, job.Details, token, durable: true);
            if (Recorder.VerifyAdmission(path, receipt.SessionId) != receipt.PublishedMedia)
                throw new IOException("Replay metadata could not be verified.");
            job = job with { Committed = true };
            Persist(job);
            checkpoint?.Invoke(job);
        }
        token.ThrowIfCancellationRequested();
        // Keep the verified destination pinned until exclusive, exact-stamp retirement.
        var manifest = VerifyManifest(job);
        if (resumed && LibraryFiles.InspectPath(job.Original.Path, false) != ClipAvailability.Missing)
        {
            using var original = job.Original.OpenVerified(sequential: true);
            if (LibraryFiles.HashMedia(original, token) != job.Hash)
                throw new IOException("The staged replay no longer matches the archived copy.");
        }
        token.ThrowIfCancellationRequested();
        if (job.Proof is { } expectedProof)
        {
            var registered = catalog.ReadStandardUnionSources([path], token);
            if (!registered.TryGetValue(path, out var entry) || entry.Packets.Proof != expectedProof ||
                entry.Packets.Source.Media != receipt.PublishedMedia || entry.Packets.Source.Session != receipt.SessionId ||
                entry.Packets.Source.FirstSourceId != receipt.FirstSourceId ||
                entry.Packets.Source.FirstUs != receipt.FirstFrameTime.Ticks / 10 ||
                entry.LastFrameUs != receipt.LastFrameTime.Ticks / 10)
                throw new IOException("The archived replay proof or selection changed.");
        }
        token.ThrowIfCancellationRequested();
        if (!Authorized(job) || Recorder.VerifyAdmission(path, receipt.SessionId) != receipt.PublishedMedia)
            throw new IOException("Archive authorization or metadata changed before retirement.");
        if (deferRetirement?.Invoke(job, receipt.PublishedMedia!) == true) return (receipt, true);
        var retirement = Pending?.ReserveRetirement(job, receipt.PublishedMedia!)
            ?? MediaOwnership.Current.TryReserveVisibility([job.Original, receipt.PublishedMedia!])
            ?? throw new IOException("A replay reader or edit is still using the transfer.");
        bool settled = false;
        try
        {
            if (ReferenceEquals(Pending, PendingReplays.Current))
                PendingReplayDrafts.Migrate(job, receipt.PublishedMedia!, token);
            settled = true;
            if (!LibraryFiles.TryUpdatePendingEntry(job, retire: true))
            {
                // Placement is verified. A busy or foreign shell entry must never authorize deleting its target.
                if (!job.CleanupOnly) Persist(job with { CleanupOnly = true });
                return (receipt, true);
            }
            if (LibraryFiles.InspectPath(job.Original.Path, false) != ClipAvailability.Missing &&
                !LibraryFiles.TryDeleteVerified(job.Original.Path, job.Original.Stamp, requireSingleLink: true))
                throw new IOException("The staged replay is still in use or changed.");
            if (!LibraryFiles.TryDeleteVerified(manifest.Path, manifest.Stamp, requireSingleLink: true))
                throw new IOException("Archive receipt is in use.");
            return (receipt, false);
        }
        finally
        {
            retirement.Dispose();
            Pending?.EndMigration(job.Id, settled);
        }
    }

    private ReplayArchiveJob PublishPendingAccess(ReplayArchiveJob job)
    {
        if (job.Pending == null && job.VerifiedCopy != null) return job;
        using var original = job.Original.OpenVerified();
        if (!LibraryFiles.HasSingleLink(original)) throw new IOException("Unexpected link to the staged original.");
        if (job.Pending == null && ReplayPendingLink.Prepare(job, PreferShortcut) is { } pending)
        {
            job = job with { Pending = pending };
            Persist(job);
        }
        if (!Authorized(job)) throw new IOException("Pending replay access was revoked.");
        LibraryFiles.TryUpdatePendingEntry(job, retire: false);
        return job;
    }

    private MediaSource VerifyManifest(ReplayArchiveJob job)
    {
        var manifest = MediaSource.Capture(Manifest(job.Id));
        using (var held = new FileStream(manifest.OpenVerified(), FileAccess.Read))
        {
            byte[] expected = JsonSerializer.SerializeToUtf8Bytes(job);
            if (held.Length != expected.Length || !LibraryFiles.HasSingleLink(held.SafeFileHandle))
                throw new IOException("Archive receipt changed.");
            byte[] bytes = new byte[expected.Length];
            held.ReadExactly(bytes);
            if (!bytes.AsSpan().SequenceEqual(expected)) throw new IOException("Archive receipt changed.");
        }
        return manifest;
    }

    private string NextPath(ReplayArchiveJob job, CancellationToken token)
    {
        for (int ordinal = 1; ordinal <= 1000; ordinal++)
        {
            token.ThrowIfCancellationRequested();
            string path = ClipNaming.Candidate(job.Directory, job.Stem, ".mkv", ordinal);
            if (LibraryFiles.InspectPath(path, false) == ClipAvailability.Missing &&
                !catalog.HasRegisteredStandardPath(path) && !reserved(path))
                return path;
        }
        throw new IOException("No vacant archive name.");
    }

    private static string Partial(ReplayArchiveJob job) => Path.Combine(job.Directory, $".muninn-{job.CopyId:N}.partial");

    // Hash during the single sequential copy. The verified rename preserves the
    // copy's identity. Read back the final destination before retiring staging.
    private (FileStamp Stamp, string Hash) CopyVerified(ReplayArchiveJob job, CancellationToken token)
    {
        using var source = job.Original.OpenVerified(sequential: true);
        string partial = Partial(job);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        bool resume = job.Writing != null;
        if (resume && LibraryFiles.InspectPath(partial, false) != ClipAvailability.Available)
            throw new IOException("Archive partial is unavailable or linked.");
        using var target = new FileStream(partial, resume ? FileMode.Open : FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 1 << 20, FileOptions.SequentialScan);
        if (!resume) MediaStagingCompression.PrepareNewFile(target);
        var opened = LibraryFiles.ReadStamp(target.SafeFileHandle);
        if (opened.Identity == null || !LibraryFiles.HasSingleLink(target.SafeFileHandle) ||
            !LibraryFiles.StablePath(target.SafeFileHandle).Equals(Path.Combine(job.PhysicalDirectory, Path.GetFileName(partial)),
                StringComparison.OrdinalIgnoreCase) || opened.Bytes > job.Original.Stamp.Bytes ||
            job.Writing is { } previous && (previous.Identity != opened.Identity || previous.Created != opened.Created))
            throw new IOException("Archive partial ownership changed.");
        // Record ownership before the first byte. A crash, removal or full disk
        // can leave only a prefix, never permission to overwrite a replacement.
        if (!resume) Persist(job with { Writing = opened });
        long copied = 0;
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            while (copied < job.Original.Stamp.Bytes)
            {
                token.ThrowIfCancellationRequested();
                long remaining = opened.Bytes - copied;
                int length = remaining > 0 ? (int)Math.Min(remaining, buffer.Length / 2) : buffer.Length;
                int count = RandomAccess.Read(source, buffer.AsSpan(0, length), copied);
                if (count == 0) throw new IOException("Staged replay ended early.");
                if (remaining > 0)
                {
                    target.ReadExactly(buffer, count, count);
                    if (!buffer.AsSpan(0, count).SequenceEqual(buffer.AsSpan(count, count)))
                        throw new IOException("Archive partial content changed.");
                }
                else target.Write(buffer, 0, count);
                sha.AppendData(buffer, 0, count);
                copied += count;
            }
            target.Flush(flushToDisk: true);
            if (copied != job.Original.Stamp.Bytes || LibraryFiles.ReadStamp(source) != job.Original.Stamp)
                throw new IOException("Staging copy changed.");
            var expected = LibraryFiles.ReadStamp(target.SafeFileHandle);
            target.Dispose();
            var closed = MediaSource.Capture(partial).Stamp;
            if (expected.Identity == null || expected.Identity != closed.Identity || closed.Bytes != copied)
                throw new IOException("Archive partial changed.");
            string hash = Convert.ToHexString(sha.GetHashAndReset());
            using var check = new MediaSource(partial, closed).OpenVerified(sequential: true);
            if (LibraryFiles.HashMedia(check, token) != hash)
                throw new IOException("Archive copy failed verification.");
            return (closed, hash);
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }
}
