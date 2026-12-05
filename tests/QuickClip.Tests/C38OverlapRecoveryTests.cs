using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class C38OverlapRecoveryTests : IDisposable
{
    private readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory("qc-overlap-recovery-");

    public void Dispose() => _scratch.Delete(recursive: true);

    [Fact]
    public async Task Cancelling_after_replay_placement_rolls_back_catalog_and_restores_originals()
    {
        string root = _scratch.CreateSubdirectory("clips").FullName;
        string database = Path.Combine(_scratch.FullName, "library.db");
        LibraryIndex OpenIndex() => new(database, readHeader: _ => new(10, DateTimeOffset.UnixEpoch));
        var index = OpenIndex();
        var rootId = await index.RegisterRootAsync(root);
        string[] paths = [Path.Combine(root, "first.mkv"), Path.Combine(root, "second.mkv")];
        foreach (string path in paths)
            File.WriteAllText(path, Path.GetFileName(path));
        await index.ReconcileAsync(rootId);

        var rows = (await index.ReadGalleryAsync(rootId, null)).OrderBy(row => row.Path).ToArray();
        Assert.Equal(paths, rows.Select(row => row.Path));
        var session = Guid.NewGuid();
        var candidates = rows.Select((row, i) =>
        {
            long firstUs = i * 5_000_000L;
            return new ReplayOverlap.Candidate(row, MediaSource.Capture(row.Path),
                new(SharedReplayManifest.CurrentVersion, Guid.NewGuid(), session, 1,
                    row.Details.CapturedAt, row.Details.Game, firstUs, firstUs + 10_000_000, []));
        }).ToArray();
        var group = ReplayOverlap.Select(candidates, 60);
        var timeline = group.Clips[0].Manifest with
        {
            Id = Guid.NewGuid(),
            IsCombined = true,
            LastUs = group.LastUs,
        };

        // Exercise the catalog and journal boundary with inert bytes in place of a native pack.
        string stagingDirectory = ReplayStorageJournal.PrepareDirectory(root);
        string stagingPath = ClipNaming.ReserveStagingPath(stagingDirectory, ".mp4");
        File.WriteAllText(stagingPath, "inert combined replay");
        var staged = MediaSource.Capture(stagingPath);
        var result = staged with { Path = Path.Combine(root, "Combined replay.mp4") };
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => index.PublishReplayUnionAsync(
            group, timeline, result, result, cancellation.Token, beforeCommit: () =>
            {
                Assert.False(cancellation.IsCancellationRequested);
                Assert.True(index.ReplayStoragePending);
                Assert.All(paths, path => Assert.False(File.Exists(path)));
                result.Verify();
                cancellation.Cancel();
            }, staged: staged));

        var reopened = OpenIndex();
        Assert.False(reopened.ReplayStoragePending);
        Assert.False(File.Exists(result.Path));
        Assert.False(File.Exists(stagingPath));
        string retained = Path.Combine(root, ManagedLibraryArea.PreferredName, ReplayStorageJournal.Folder);
        Assert.Empty(Directory.GetFiles(retained));
        foreach (var clip in candidates)
        {
            clip.Media.Verify();
            Assert.Equal(Path.GetFileName(clip.Media.Path), File.ReadAllText(clip.Media.Path));
        }

        await reopened.ReconcileAsync(rootId);
        var restored = (await reopened.ReadGalleryAsync(rootId, null)).OrderBy(row => row.Path).ToArray();
        Assert.Equal(paths, restored.Select(row => row.Path));
        Assert.Equal(rows.Select(row => row.Details.IndexId), restored.Select(row => row.Details.IndexId));
        Assert.All(restored, row => Assert.False(row.IsCombined));
    }
}
