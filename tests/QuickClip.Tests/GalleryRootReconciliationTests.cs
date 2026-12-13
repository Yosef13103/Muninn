using QuickClip.Library;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("Exclusive profile settings")]
public sealed class GalleryRootReconciliationTests
{
    [Fact]
    public async Task First_gallery_load_indexes_and_shows_later_root_while_primary_clip_is_locked()
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(AppProfile.UsesDefaultDataRoot);
        var scratch = Directory.CreateTempSubdirectory("muninn-gallery-roots-");
        var settings = AppSettings.Current;
        var previous = (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex);
        try
        {
            string primary = scratch.CreateSubdirectory("primary").FullName;
            string healthy = scratch.CreateSubdirectory("healthy").FullName;
            string lockedPath = Path.Combine(primary, "locked.mp4");
            string healthyPath = Path.Combine(healthy, "healthy.mp4");
            File.WriteAllBytes(lockedPath, [1, 2, 3]);
            File.WriteAllBytes(healthyPath, [4, 5, 6]);

            settings.ClipsFolder = primary;
            settings.AdditionalClipSources = [healthy];
            settings.LibraryExclusions = [];
            settings.EnableLibraryIndex = true;
            Assert.Equal(new[] { primary, healthy }, LibraryPageService.EligibleRoots(settings));

            var index = LibraryIndex.ForCurrentProfile();
            Guid primaryId = await index.RegisterRootAsync(primary);
            Guid healthyId = await index.RegisterRootAsync(healthy);
            Assert.True((await index.ReconcileAsync(primaryId)).Complete);
            var primaryClip = Assert.Single(await index.QueryClipsAsync(new() { RootId = primaryId }));
            Assert.Equal(ClipAvailability.Available, primaryClip.Availability);
            var healthyQuery = new ClipQuery { RootId = healthyId };
            Assert.Empty(await index.QueryClipsAsync(healthyQuery));

            var library = LibraryPageService.ForPersonalLibrary(new SessionMediaRegistry(), reconcileOnFirstLoad: true);
            using var locked = File.Open(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None);
            LibraryPageDto? page = null;
            var error = await Record.ExceptionAsync(async () =>
            {
                page = await library.PageAsync(new(0, 100, "", true, false), 0, default);
            });

            // Read SQLite directly so the assertions cannot trigger another Gallery scan.
            var blocked = Assert.Single(await index.QueryClipsAsync(new() { RootId = primaryId }));
            Assert.Equal((primaryClip.Id, ClipAvailability.Unavailable), (blocked.Id, blocked.Availability));
            var healthyRows = await index.QueryClipsAsync(healthyQuery);
            Assert.True(healthyRows.Length > 0,
                $"First Gallery load left the later root unindexed. Load error: {error?.Message ?? "none"}");
            var indexed = Assert.Single(healthyRows);
            Assert.Equal((healthyPath, ClipAvailability.Available), (indexed.Path, indexed.Availability));
            Assert.Null(error);
            Assert.NotNull(page);
            Assert.Equal<Guid?>(indexed.Id, Assert.Single(page.Items).IndexId);
        }
        finally
        {
            (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex) = previous;
            scratch.Delete(recursive: true);
        }
    }
}
