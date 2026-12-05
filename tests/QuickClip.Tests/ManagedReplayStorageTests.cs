using System.Runtime.InteropServices;
using System.Security.Cryptography;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;

namespace QuickClip.Tests;

// Generated disposable files only; every root is a unique temporary directory.
public sealed class ManagedReplayStorageTests : IDisposable
{
    private readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory("mrs-");
    private readonly string _root;

    public ManagedReplayStorageTests() => _root = _scratch.CreateSubdirectory("clips").FullName;
    public void Dispose() => _scratch.Delete(true);

    private string Database => Path.Combine(_scratch.FullName, "index.db");
    // Every call is a fresh instance, as after a restart.
    private ReplayStorageJournal Journal() => new(new LibraryDatabase(Database));

    private MediaSource Media(string relative, string content = "generated fixture")
    {
        string path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return MediaSource.Capture(path);
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private void RejectsBeforeMoving(ReplayStorageJournal.Intent intent)
    {
        var journal = Journal();
        Assert.Throws<IOException>(() => journal.Apply(intent, default));
        Assert.False(journal.Pending);
        foreach (var move in intent.Moves) move.Source.Verify();
    }

    [Fact]
    public async Task Managed_original_survives_interruption_commit_and_undo_across_restarts()
    {
        var original = Media(@"Game\original.mkv");
        string hash = Hash(original.Path);
        var index = new LibraryIndex(Database, null, _ => new ClipHeader(4, null));
        var rootId = await index.RegisterRootAsync(_root);
        await index.ReconcileAsync(rootId);
        var clip = Assert.Single(await index.ReadGalleryAsync(rootId, null)).Details.IndexId!.Value;

        string retained = ReplayStorageJournal.AllocateManaged(_root, original.Path);
        Assert.Equal(Path.Combine(_root, "Muninn", ReplayStorageJournal.Folder), Path.GetDirectoryName(retained));
        Assert.Equal(".mkv", Path.GetExtension(retained));
        Assert.NotEqual(retained, ReplayStorageJournal.AllocateManaged(_root, original.Path));
        Assert.False(Directory.Exists(Path.Combine(_root, ReplayStorageJournal.Folder)));
        // Existing guards and the scanner already recognize this location.
        Assert.True(ClipLibrary.IsRetainedReplayPath(retained));
        Assert.True(ManagedLibraryArea.Contains(retained));

        var forward = new ReplayStorageJournal.Intent(clip, true, [new(_root, original, retained, hash)]);
        // Interrupted before the catalog commit: restart returns the exact original.
        Journal().Apply(forward, default);
        Assert.False(File.Exists(original.Path));
        Assert.Equal(original.Stamp, MediaSource.Capture(retained).Stamp);
        Assert.Empty(ClipLibrary.Scan(_root));
        Assert.True(Journal().Pending);
        Journal().RecoverIfPending();
        original.Verify();
        Assert.False(File.Exists(retained));
        Assert.False(Journal().Pending);

        // Committed: restart only retires the receipt.
        Journal().Apply(forward, default);
        using (var db = new LibraryDatabase(Database).Open())
            LibraryDatabase.Execute(db, null, """
                INSERT INTO replay_unions(clip_id,result_path,result_identity,result_created,result_modified,result_bytes,
                    media_path,media_identity,media_created,media_modified,media_bytes,published_ticks)
                VALUES($id,'fixture','fixture',0,0,0,'fixture','fixture',0,0,0,0);
                """, ("$id", clip.ToString("N")));
        Journal().RecoverIfPending();
        Assert.False(Journal().Pending);
        var stored = original with { Path = retained };
        stored.Verify();

        // Undo interrupted before its commit returns the media to managed storage.
        var undo = new ReplayStorageJournal.Intent(clip, false, [new(_root, stored, original.Path, hash)]);
        Journal().Apply(undo, default);
        original.Verify();
        Journal().RecoverIfPending();
        stored.Verify();
        Assert.False(File.Exists(original.Path));

        Journal().Apply(undo, default);
        using (var db = new LibraryDatabase(Database).Open())
            LibraryDatabase.Execute(db, null, "UPDATE replay_unions SET active=0 WHERE clip_id=$id;", ("$id", clip.ToString("N")));
        Journal().RecoverIfPending();
        Assert.False(Journal().Pending);
        original.Verify();
        Assert.Equal(hash, Hash(original.Path));
        Assert.False(File.Exists(retained));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Journal_move_and_rollback_fence_same_database_but_not_unrelated_scans(bool sameDatabase)
    {
        var original = Media("original.mkv");
        var writer = new LibraryIndex(Database, null, _ => new ClipHeader(4, null));
        var writerRoot = await writer.RegisterRootAsync(_root);
        await writer.ReconcileAsync(writerRoot);
        var clip = Assert.Single(await writer.ReadGalleryAsync(writerRoot, null)).Details.IndexId!.Value;

        // Choose an unrelated database that collided in the old 32-slot fence.
        int stripe = (SavedRecordingFolders.Paths.GetHashCode(Database) & int.MaxValue) % 32;
        string other = Enumerable.Range(0, 4096)
            .Select(i => Path.Combine(_scratch.FullName, $"other-{i}.db"))
            .First(p => (SavedRecordingFolders.Paths.GetHashCode(p) & int.MaxValue) % 32 == stripe);
        string scanDb = sameDatabase ? Database : other;
        string scanRoot = sameDatabase ? _root : _scratch.CreateSubdirectory("other-clips").FullName;
        string fresh = Path.Combine(scanRoot, "fresh.mp4");
        File.WriteAllText(fresh, "generated scan fixture");
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var scanner = new LibraryIndex(scanDb, null, path =>
        {
            if (path == fresh)
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Scan fixture was not released.");
            }
            return new ClipHeader(4, null);
        });
        var scanId = sameDatabase ? writerRoot : await scanner.RegisterRootAsync(scanRoot);
        var scan = scanner.ReconcileAsync(scanId);
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(15)));
            string retained = ReplayStorageJournal.AllocateManaged(_root, original.Path);
            Journal().Apply(new(clip, true, [new(_root, original, retained, Hash(original.Path))]), default);
            Assert.False(File.Exists(original.Path));
            (original with { Path = retained }).Verify();
            // Finish rollback before the scanner resumes. Pending alone would
            // miss the intermediate filesystem state in the same database.
            Journal().RecoverIfPending();
            original.Verify();
            Assert.False(File.Exists(retained));
        }
        finally { release.Set(); }

        if (sameDatabase)
            await Assert.ThrowsAsync<LibraryConflictException>(async () => await scan);
        else
            await scan;
        await scanner.ReconcileAsync(scanId);
        var rows = await new LibraryIndex(scanDb).ReadGalleryAsync(scanId, null);
        Assert.Contains(rows, row => row.Path == fresh);
        if (sameDatabase)
            Assert.Contains(rows, row => row.Details.IndexId == clip && row.Path == original.Path);
        original.Verify();
    }


    [Fact]
    public void Historical_retained_paths_still_round_trip_and_are_not_relocated()
    {
        var original = Media("original.mkv");
        string legacy = ReplayStorageJournal.Allocate(_root, original.Path);
        Assert.Equal(Path.Combine(_root, ReplayStorageJournal.Folder), Path.GetDirectoryName(legacy));
        // Allocating historical storage never claims a managed folder.
        Assert.Null(ManagedLibraryArea.Find(_root));
        Journal().Apply(new(Guid.NewGuid(), true, [new(_root, original, legacy)]), default);
        ManagedLibraryArea.Ensure(_root);
        Assert.True(File.Exists(legacy));
        Journal().RecoverIfPending();
        original.Verify();

        // Undo with both historical and managed storage in one receipt.
        Journal().Apply(new(Guid.NewGuid(), true, [new(_root, original, legacy)]), default);
        File.Delete(Database + ".replay-storage.json"); // Fixture stands in for a committed receipt.
        var result = Media("Combined replay.mp4", "combined fixture");
        string managed = ReplayStorageJournal.AllocateManaged(_root, result.Path);
        Journal().Apply(new(Guid.NewGuid(), false,
            [new(_root, result, managed), new(_root, original with { Path = legacy }, original.Path)]), default);
        original.Verify();
        (result with { Path = managed }).Verify();
        Assert.False(File.Exists(legacy));
    }

    [Fact]
    public void Unowned_redirected_or_unavailable_managed_storage_moves_nothing()
    {
        var original = Media("original.mkv");
        // A user's own Muninn folder is never claimed or written.
        string mine = Media(@"Muninn\notes.txt", "owner bytes").Path;
        string id = Guid.NewGuid().ToString("N") + ".mkv";
        string unowned = Directory.CreateDirectory(Path.Combine(_root, "Muninn", ReplayStorageJournal.Folder)).FullName;
        RejectsBeforeMoving(new(Guid.NewGuid(), true, [new(_root, original, Path.Combine(unowned, id))]));
        string retained = ReplayStorageJournal.AllocateManaged(_root, original.Path);
        Assert.Equal(Path.Combine(_root, "Muninn (app data)", ReplayStorageJournal.Folder), Path.GetDirectoryName(retained));
        Assert.Equal("owner bytes", File.ReadAllText(mine));
        Assert.Empty(Directory.EnumerateFileSystemEntries(unowned));

        string storage = Path.GetDirectoryName(retained)!;
        Directory.Delete(storage);
        File.WriteAllText(storage, "foreign file");
        Assert.Throws<IOException>(() => ReplayStorageJournal.AllocateManaged(_root, original.Path));
        Assert.Equal("foreign file", File.ReadAllText(storage));
        File.Delete(storage);

        string elsewhere = _scratch.CreateSubdirectory("elsewhere").FullName;
        bool linked = true;
        try { Directory.CreateSymbolicLink(storage, elsewhere); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { linked = false; }
        if (linked)
        {
            Assert.Throws<IOException>(() => ReplayStorageJournal.AllocateManaged(_root, original.Path));
            // Redirection after allocation is refused by placement and recovers in place.
            Assert.Throws<IOException>(() => Journal().Apply(new(Guid.NewGuid(), true, [new(_root, original, retained)]), default));
            Journal().RecoverIfPending();
            Assert.False(Journal().Pending);
            Assert.Empty(Directory.EnumerateFileSystemEntries(elsewhere));
            Directory.Delete(storage);
        }
        original.Verify();
    }

    [Fact]
    public void Receipts_accept_only_the_exact_managed_shape_and_reject_invalid_remux_paths()
    {
        var original = Media("original.mkv");
        string retained = ReplayStorageJournal.AllocateManaged(_root, original.Path);
        string storage = Path.GetDirectoryName(retained)!, area = Path.GetDirectoryName(storage)!;
        string id = Path.GetFileName(retained);
        Directory.CreateDirectory(Path.Combine(storage, "nested"));
        string deleted = ManagedLibraryArea.Find(_root)!.PrepareDirectory(ManagedLibraryArea.DeletedFolder);
        foreach (string destination in new[]
        {
            Path.Combine(storage, "original.mkv"),
            Path.Combine(storage, ".quickclip-tmp-" + id),
            Path.Combine(storage, Path.ChangeExtension(id, ".txt")),
            Path.Combine(storage, "nested", id),
            Path.Combine(area, "..", "Game", ReplayStorageJournal.Folder, id),
            Path.Combine(_root, "Game", ReplayStorageJournal.Folder, id),
            Path.Combine(_root, "Game", "Muninn", ReplayStorageJournal.Folder, id),
            Path.Combine(_scratch.FullName, "Muninn", ReplayStorageJournal.Folder, id),
        })
            RejectsBeforeMoving(new(Guid.NewGuid(), true, [new(_root, original, destination)]));
        Assert.Empty(Directory.EnumerateFileSystemEntries(deleted));

        // Managed media is a source only for Undo, and cannot be shuffled to other storage.
        var stored = Media(Path.GetRelativePath(_root, retained), "stored fixture");
        string visible = Path.Combine(_root, "visible.mkv");
        RejectsBeforeMoving(new(Guid.NewGuid(), true, [new(_root, stored, visible)]));
        RejectsBeforeMoving(new(Guid.NewGuid(), false, [new(_root, stored, ReplayStorageJournal.Allocate(_root, visible))]));

        // Remux supports managed retained originals, but not arbitrary named files there.
        string legacy = ReplayStorageJournal.PrepareDirectory(_root);
        string scratchPath = Path.Combine(legacy, ".quickclip-tmp-fixture.mp4");
        File.WriteAllText(scratchPath, "remux fixture");
        var output = MediaSource.Capture(scratchPath);
        RejectsBeforeMoving(new(Guid.NewGuid(), true,
            [new(_root, original, Path.Combine(storage, "not-a-guid.mkv"), Hash(original.Path)),
             new(_root, output, Path.ChangeExtension(original.Path, ".mp4"), Hash(output.Path))],
            new(Guid.NewGuid(), new ClipDetails(DateTimeOffset.UtcNow, "Fixture", "Original"))));
    }

    [Fact]
    public void Managed_publication_scratch_is_only_the_last_forward_move_and_recovers_without_legacy_directory()
    {
        var original=Media("original.mkv");
        string retained=ReplayStorageJournal.AllocateManaged(_root,original.Path);
        string storage=Path.GetDirectoryName(retained)!;
        var scratch=Media(Path.GetRelativePath(_root,Path.Combine(storage,".quickclip-tmp-"+Guid.NewGuid().ToString("N")+".mp4")),"generated output");
        string output=Path.Combine(_root,"published.mp4");
        Assert.False(ReplayStorageJournal.IsRecordedRetentionPath(_root,scratch.Path));
        RejectsBeforeMoving(new(Guid.NewGuid(),true,[new(_root,original,scratch.Path)]));
        RejectsBeforeMoving(new(Guid.NewGuid(),true,[new(_root,scratch,output),new(_root,original,retained)]));
        RejectsBeforeMoving(new(Guid.NewGuid(),false,[new(_root,scratch,output)]));
        var journal=Journal();
        journal.Apply(new(Guid.NewGuid(),true,[new(_root,original,retained),new(_root,scratch,output)]),default);
        Assert.False(File.Exists(original.Path));
        (scratch with {Path=output}).Verify();
        Journal().RecoverIfPending();
        original.Verify();
        Assert.False(File.Exists(output));Assert.False(File.Exists(scratch.Path));Assert.False(File.Exists(retained));
        Assert.False(Journal().Pending);
        Assert.False(Directory.Exists(Path.Combine(_root,ReplayStorageJournal.Folder)));
    }
    [Fact]
    public void Collision_shared_identity_and_changed_hash_roll_back_without_losing_bytes()
    {
        var first = Media("first.mkv", "first fixture");
        var second = Media("second.mkv", "second fixture");
        string one = ReplayStorageJournal.AllocateManaged(_root, first.Path);
        string two = ReplayStorageJournal.AllocateManaged(_root, second.Path);

        // A foreign occupant of the second destination is preserved; the first move reverses.
        File.WriteAllText(two, "foreign bytes");
        FailsThenRecovers(new(_root, first, one), new(_root, second, two));
        Assert.Equal("foreign bytes", File.ReadAllText(two));
        File.Delete(two);

        FailsThenRecovers(new(_root, first, one), new(_root, second, two, new string('0', 64)));
        Assert.False(File.Exists(two));

        // Another hard-link name still references these bytes, so the file is not moved.
        string alias = Path.Combine(_scratch.FullName, "alias.mkv");
        Assert.True(CreateHardLinkW(alias, second.Path, IntPtr.Zero));
        second = MediaSource.Capture(second.Path);
        FailsThenRecovers(new(_root, first, one), new(_root, second, two));
        Assert.Equal("second fixture", File.ReadAllText(alias));

        void FailsThenRecovers(params ReplayStorageJournal.Move[] moves)
        {
            Assert.Throws<IOException>(() => Journal().Apply(new(Guid.NewGuid(), true, moves), default));
            Assert.True(Journal().Pending);
            Journal().RecoverIfPending();
            Assert.False(Journal().Pending);
            foreach (var move in moves) move.Source.Verify();
            Assert.False(File.Exists(one));
        }
    }

    [Fact]
    public void Lost_ownership_after_placement_still_returns_the_original()
    {
        var original = Media("original.mkv");
        string retained = ReplayStorageJournal.AllocateManaged(_root, original.Path);
        Journal().Apply(new(Guid.NewGuid(), true, [new(_root, original, retained, Hash(original.Path))]), default);
        string marker = Path.Combine(_root, "Muninn", ManagedLibraryArea.MarkerName);
        File.WriteAllText(marker, "not json");
        Journal().RecoverIfPending();
        Assert.False(Journal().Pending);
        original.Verify();
        Assert.False(File.Exists(retained));
        // The unreadable marker grants no new writes into that folder.
        RejectsBeforeMoving(new(Guid.NewGuid(), true, [new(_root, original, retained)]));
        Assert.Equal("not json", File.ReadAllText(marker));
    }

    [Fact]
    public void Interrupted_undo_does_not_write_into_an_area_that_lost_ownership()
    {
        var original = Media("original.mkv");
        string retained = ReplayStorageJournal.AllocateManaged(_root, original.Path);
        var publish = new ReplayStorageJournal.Intent(Guid.NewGuid(), true, [new(_root, original, retained)]);
        Journal().Apply(publish, default);
        // The first placement is committed for this disposable fixture.
        File.Delete(Database + ".replay-storage.json");
        var stored = original with { Path = retained };
        var undo = new ReplayStorageJournal.Intent(Guid.NewGuid(), false, [new(_root, stored, original.Path)]);
        Journal().Apply(undo, default);
        string marker = Path.Combine(_root, "Muninn", ManagedLibraryArea.MarkerName);
        string validMarker = File.ReadAllText(marker);
        File.WriteAllText(marker, "not json");

        Assert.Throws<IOException>(() => Journal().RecoverIfPending());
        Assert.True(Journal().Pending);
        original.Verify();
        Assert.False(File.Exists(retained));

        File.WriteAllText(marker, validMarker);
        Journal().RecoverIfPending();
        Assert.False(Journal().Pending);
        stored.Verify();
        Assert.False(File.Exists(original.Path));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string link, string existing, IntPtr security);
}
