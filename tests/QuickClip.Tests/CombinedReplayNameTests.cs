using Microsoft.Data.Sqlite;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.Tests;

// Disposable catalog and inert files only; no native media or owner profile.
public sealed class CombinedReplayNameTests : IDisposable
{
    private readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory("crn-");
    private readonly string _root;
    private readonly LibraryIndex _index;

    public CombinedReplayNameTests()
    {
        _root = _scratch.CreateSubdirectory("clips").FullName;
        _index = new(Database, readHeader: _ => new(10, DateTimeOffset.UnixEpoch));
    }

    public void Dispose() => _scratch.Delete(recursive: true);

    private string Database => Path.Combine(_scratch.FullName, "library.db");

    private static string Add(string folder, string name)
    {
        string path = Path.Combine(Directory.CreateDirectory(folder).FullName, name);
        File.WriteAllText(path, name);
        return path;
    }

    private async Task LoseAsync(Guid rootId, string path)
    {
        await _index.ReconcileAsync(rootId);
        File.Delete(path);
        Assert.Equal(1, (await _index.ReconcileAsync(rootId)).MarkedMissing);
    }

    private string Row(string path)
    {
        using var db = new LibraryDatabase(Database).Open();
        return Assert.IsType<string>(LibraryDatabase.Scalar(db, null, """
            SELECT id||'|'||root_id||'|'||path||'|'||path_key||'|'||file_id||'|'||availability||'|'||hidden||'|'||revision
            FROM clips WHERE path=$path;
            """, ("$path", path)));
    }

    [Fact]
    public async Task Retry_publishes_beside_a_missing_ordinary_clip_that_still_reserves_the_name()
    {
        var rootId = await _index.RegisterRootAsync(_root);
        string absent = Add(_root, "Combined replay.mp4");
        string[] originals = [Add(_root, "first.mkv"), Add(_root, "second.mkv")];
        await LoseAsync(rootId, absent);
        string history = Row(absent);

        var session = Guid.NewGuid();
        var rows = (await _index.ReadGalleryAsync(rootId, null))
            .Where(row => originals.Contains(row.Path)).OrderBy(row => row.Path).ToArray();
        Assert.Equal(originals, rows.Select(row => row.Path));
        var group = ReplayOverlap.Select(rows.Select((row, i) => new ReplayOverlap.Candidate(row, MediaSource.Capture(row.Path),
            new(SharedReplayManifest.CurrentVersion, Guid.NewGuid(), session, 1, row.Details.CapturedAt, row.Details.Game,
                i * 5_000_000L, i * 5_000_000L + 10_000_000, []))), 60);
        var timeline = group.Clips[0].Manifest with { Id = Guid.NewGuid(), IsCombined = true, LastUs = group.LastUs };
        string stagingPath = ClipNaming.ReserveStagingPath(ReplayStorageJournal.PrepareDirectory(_root), ".mp4");
        File.WriteAllText(stagingPath, "inert combined replay");
        var staged = MediaSource.Capture(stagingPath);
        Task<Guid> PublishAsync(string path)
        {
            var result = staged with { Path = path };
            return _index.PublishReplayUnionAsync(group, timeline, result, result, default, staged: staged);
        }

        // The unique catalog identity stays the final safeguard: the reserved name is refused and nothing moves.
        var collision = await Assert.ThrowsAsync<SqliteException>(() => PublishAsync(absent));
        Assert.Equal(19, collision.SqliteErrorCode); // SQLITE_CONSTRAINT
        Assert.Equal(2067, collision.SqliteExtendedErrorCode);
        Assert.False(_index.ReplayStoragePending);
        Assert.False(File.Exists(absent));
        staged.Verify();
        foreach (var clip in group.Clips) clip.Media.Verify();

        string output = await _index.NextCombinedReplayPathAsync(_root, "Combined replay", default);
        Assert.Equal(Path.Combine(_root, "Combined replay (2).mp4"), output);
        await PublishAsync(output);

        Assert.False(_index.ReplayStoragePending);
        (staged with { Path = output }).Verify();
        Assert.Equal(history, Row(absent));
    }

    [Fact]
    public async Task Missing_ordinary_name_is_matched_without_case_in_its_own_folder_only()
    {
        var rootId = await _index.RegisterRootAsync(_root);
        string game = Path.Combine(_root, "Game");
        string absent = Add(game, "COMBINED replay.MP4");
        await LoseAsync(rootId, absent);

        string otherRoot = _scratch.CreateSubdirectory("other").FullName;
        var otherId = await _index.RegisterRootAsync(otherRoot);
        await LoseAsync(otherId, Add(otherRoot, "Combined replay.mp4"));

        foreach (string folder in new[] { game, game.ToUpperInvariant(), game.ToLowerInvariant() })
            Assert.Equal(Path.Combine(folder, "Combined replay (2).mp4"),
                await _index.NextCombinedReplayPathAsync(folder, "Combined replay", default));
        Assert.Equal(Path.Combine(otherRoot, "Combined replay (2).mp4"),
            await _index.NextCombinedReplayPathAsync(otherRoot, "Combined replay", default));
        // The same leaf name in another folder or root reserves nothing here.
        Assert.Equal(Path.Combine(_root, "Combined replay.mp4"), await _index.NextCombinedReplayPathAsync(_root, "Combined replay", default));
    }

    [Fact]
    public async Task Live_unindexed_files_and_missing_rows_are_both_skipped_and_preserved()
    {
        var rootId = await _index.RegisterRootAsync(_root);
        string absent = Add(_root, "Combined replay.mp4");
        await LoseAsync(rootId, absent);
        string history = Row(absent);
        string livePath = Add(_root, "Combined replay (2).mp4");
        var live = MediaSource.Capture(livePath);

        Assert.Equal(Path.Combine(_root, "Combined replay (3).mp4"),
            await _index.NextCombinedReplayPathAsync(_root, "Combined replay", default));

        live.Verify();
        Assert.Equal("Combined replay (2).mp4", File.ReadAllText(livePath));
        Assert.Equal(history, Row(absent));
    }
}
