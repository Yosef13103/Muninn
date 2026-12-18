using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;

namespace QuickClip.Tests;

public sealed class LibraryMetadataIsolationTests
{
    [Fact]
    public void Contained_fixture_root_is_allowed_but_nested_reserved_folders_are_not()
    {
        var scratch = Directory.CreateTempSubdirectory("muninn-root-isolation-");
        try
        {
            var root = scratch.CreateSubdirectory("clips").FullName;
            Assert.Equal(root, LibraryFiles.RootPath(root));
            foreach (string name in new[] { "Projects", "Cache", "thumbs", "QuickClip" })
                Assert.Throws<ArgumentException>(() => LibraryFiles.RootPath(Path.Combine(root, name)));
            Assert.Throws<ArgumentException>(() => LibraryFiles.RootPath(Path.Combine(root, "Projects", "Montage", "Clips")));
        }
        finally { scratch.Delete(recursive: true); }
    }

    [Fact]
    public void Portable_default_clips_root_allows_ordinary_Projects_ancestor_only()
    {
        const string root = @"F:\Projects\Muninn Builds\New DEV\Profile\clips";
        Assert.False(LibraryFiles.HasExcludedRootComponent(root, root, null));
        Assert.True(LibraryFiles.HasExcludedRootComponent(root, null, null));
        Assert.True(LibraryFiles.HasExcludedRootComponent(Path.Combine(root, "Projects", "Montage"), root, null));
        Assert.True(LibraryFiles.HasExcludedRootComponent(@"F:\Projects\Unrelated\clips", root, null));
        const string cache = @"F:\Projects\Cache\Profile\clips";
        Assert.True(LibraryFiles.HasExcludedRootComponent(cache, cache, null));
    }

    [Fact]
    public async Task Concurrent_recording_admission_during_header_read_refreshes_without_duplicate_or_lost_metadata()
    {
        var scratch = Directory.CreateTempSubdirectory("muninn-scan-publication-");
        try
        {
            string root = scratch.CreateSubdirectory("clips").FullName;
            string path = Path.Combine(root, "clip.mkv");
            await File.WriteAllTextAsync(path, "owned fixture");
            string db = Path.Combine(scratch.FullName, "library.sqlite3");
            var writer = new LibraryIndex(db);
            var id = await writer.RegisterRootAsync(root);
            var media = MediaSource.Capture(path);
            var details = new ClipDetails(DateTimeOffset.UnixEpoch, "Fixture")
            {
                RecordingSessionId = Guid.NewGuid(), RecordedDurationSeconds = 4, Bookmarks = [new(1, "Marker")]
            };
            ClipDetailsStore.Write(path, details);
            var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            var reader = new LibraryIndex(db, null, _ =>
            {
                reading.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
                return new ClipHeader(4, null);
            });
            var scan = reader.ReconcileAsync(id);
            Guid? expected;
            try
            {
                await reading.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.True(await writer.IndexFreshRecordingForRemuxAsync(id, media, details, default));
                expected = Assert.Single(await writer.ReadGalleryAsync(id, null)).Details.IndexId;
            }
            finally { release.Set(); }
            Assert.True((await scan).Complete);
            var row = Assert.Single(await reader.ReadGalleryAsync(id, null));
            Assert.Equal(expected, row.Details.IndexId);
            Assert.Equal(details.RecordingSessionId, row.Details.RecordingSessionId);
            Assert.Equal("Marker", Assert.Single(row.Details.Bookmarks).Label);
        }
        finally { scratch.Delete(recursive: true); }
    }

    [Fact]
    public async Task Favorite_only_save_preserves_automatic_game_and_existing_annotations()
    {
        var scratch = Directory.CreateTempSubdirectory("muninn-metadata-isolation-");
        try
        {
            string root = scratch.CreateSubdirectory("clips").FullName;
            string game = Directory.CreateDirectory(Path.Combine(root, "Fixture")).FullName;
            string path = Path.Combine(game, "clip.mp4");
            await File.WriteAllTextAsync(path, "unchanged fixture");
            string db = Path.Combine(scratch.FullName, "library.sqlite3");
            var index = new LibraryIndex(db, null, _ => new ClipHeader(4, null));
            var rootId = await index.RegisterRootAsync(root);
            await index.ReconcileAsync(rootId);
            var first = Assert.Single(await index.ReadGalleryAsync(rootId, null));
            var initial = new ClipAnnotationTarget(path, first.Stamp, first.Details) { Source = MediaSource.Capture(path).Stamp };
            await index.SaveGalleryDetailsAsync(initial, first.Details with
            {
                Tags = ["Ranked"],
                Bookmarks = [new QuickClip.Gallery.ClipBookmark(1, "Moment")]
            }, default);
            var before = Assert.Single(await index.ReadGalleryAsync(rootId, null));

            using (var connection = new LibraryDatabase(db).Open())
            {
                Assert.Equal(0L, LibraryDatabase.Scalar(connection, null, "SELECT game_edited FROM clips;"));
                // An unrelated write is observable even if it recreates exactly the same values.
                LibraryDatabase.Execute(connection, null, """
                    CREATE TRIGGER protect_tags BEFORE DELETE ON clip_tags
                    BEGIN SELECT RAISE(ABORT, 'unrelated tag write'); END;
                    CREATE TRIGGER protect_bookmarks BEFORE UPDATE ON bookmarks
                    BEGIN SELECT RAISE(ABORT, 'unrelated bookmark write'); END;
                    """);
            }

            var target = new ClipAnnotationTarget(path, before.Stamp, before.Details) { Source = MediaSource.Capture(path).Stamp };
            long revision = await index.SaveGalleryDetailsAsync(target, before.Details with { IsFavorite = true }, default);
            var reopened = Assert.Single(await new LibraryIndex(db).ReadGalleryAsync(rootId, null));
            Assert.Equal(before.Details.IndexId, reopened.Details.IndexId);
            Assert.Equal(before.Details.IndexRevision + 1, revision);
            Assert.Equal(revision, reopened.Details.IndexRevision);
            Assert.True(reopened.Details.IsFavorite);
            Assert.Equal(before.Details.Game, reopened.Details.Game);
            Assert.Equal(before.Details.TagDefinitions, reopened.Details.TagDefinitions);
            Assert.Equal(before.Details.Bookmarks, reopened.Details.Bookmarks);
            Assert.Equal(before.Identity, reopened.Identity);
            Assert.Equal("unchanged fixture", await File.ReadAllTextAsync(path));
            await Assert.ThrowsAsync<LibraryConflictException>(() =>
                index.SaveGalleryDetailsAsync(target, before.Details with { IsFavorite = false }, default));
            using var verified = new LibraryDatabase(db).Open();
            Assert.Equal(0L, LibraryDatabase.Scalar(verified, null, "SELECT game_edited FROM clips;"));
            Assert.Equal("ok", LibraryDatabase.Scalar(verified, null, "PRAGMA quick_check;"));
        }
        finally { scratch.Delete(recursive: true); }
    }
}
