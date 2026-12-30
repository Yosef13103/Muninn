using Muninn.Library;
using Muninn.Recording;

namespace Muninn.Tests;

/// <summary>
/// An explicitly selected SSD staging folder: verified without the development opt-in, refused when it
/// shares the destination volume or overlaps a library, and only used while the selection is unchanged.
/// The disk classifier is faked; the physical check lives in the opt-in physical tests.
/// </summary>
[Collection("media")]
public sealed class ReplayStagingSelectionTests(MediaFixture media)
{
    private const long Cap = 8L << 30;

    private (ReplayStagingRuntime Runtime, ReplayArchiveStore Store, string Root) Create(string name,
        Func<string?> selected, IEnumerable<string>? libraries = null, List<string>? classified = null)
    {
        string root = Directory.CreateDirectory(media.Out($"selection-{name}")).FullName;
        var settings = new AppSettings { ClipsFolder = root };
        var store = new ReplayArchiveStore(media.Out($"selection-{name}-private"),
            new ReplaySegmentCatalog(media.Out($"selection-{name}.sqlite3")), () => settings, _ => false);
        store.EnsureDirectories();
        var runtime = new ReplayStagingRuntime(store, _ => { }, _ => { })
        {
            OptedIn = () => false,
            SelectedFolder = selected,
            LibraryRoots = () => libraries ?? new[] { root },
            BufferBytes = () => 1L << 30,
            FreeBytes = _ => 4 * Cap,
            Classify = (path, _) =>
            {
                if (classified != null) lock (classified) classified.Add(path);
                return Task.FromResult(SavedRecordingFolders.Paths.Equals(path, root)
                    ? RecordingDestinationMedia.BackingMedia.Hdd : RecordingDestinationMedia.BackingMedia.Ssd);
            }
        };
        return (runtime, store, root);
    }

    private static ReplayAdmissionOrder.Boundary Boundary(string root) =>
        new(Guid.NewGuid(), 1, ReplayOverlapMode.Separate, 2, root, 1, true);

    [Fact]
    public async Task A_selected_route_stages_in_the_selected_area_without_the_development_opt_in()
    {
        string folder = Directory.CreateDirectory(media.Out("selection-admit-ssd")).FullName;
        var s = Create("admit", () => folder);
        string area = ReplayArchiveStore.SelectedStagingRoot(folder)!;
        s.Store.For(area).EnsureDirectories();   // What a verified probe does before publishing the route.
        s.Runtime.AssumeRoute(s.Root, ReplayArchiveStore.Physical(s.Root), LibraryFiles.RootVolume(folder)!, area);
        try
        {
            var bound = s.Runtime.Plan(Boundary(s.Root), out string? physical);
            Assert.NotNull(bound);
            Assert.Equal(Path.Combine(area, "media"), bound.MediaDirectory);
            Assert.Equal(s.Store.Root, bound.Root);
            Assert.Equal(ReplayArchiveStore.Physical(s.Root), physical);
        }
        finally { await s.Runtime.StopAsync(); }
    }

    [Fact]
    public async Task A_failed_same_volume_recheck_retires_a_previously_verified_route()
    {
        string folder = Directory.CreateDirectory(media.Out("selection-recheck-ssd")).FullName;
        var s = Create("recheck", () => folder);
        string area = ReplayArchiveStore.SelectedStagingRoot(folder)!;
        s.Store.For(area).EnsureDirectories();
        s.Runtime.AssumeRoute(s.Root, ReplayArchiveStore.Physical(s.Root), LibraryFiles.RootVolume(folder)!, area);
        try
        {
            Assert.NotNull(s.Runtime.Plan(Boundary(s.Root), out _));
            Assert.True(await s.Runtime.WarmUpAsync(s.Root));
            Assert.Null(s.Runtime.Plan(Boundary(s.Root), out _));
        }
        finally { await s.Runtime.StopAsync(); }
    }

    [Fact]
    public async Task A_new_library_inside_a_previously_verified_staging_area_blocks_the_next_save()
    {
        string folder = Directory.CreateDirectory(media.Out("selection-later-ssd")).FullName;
        var roots = new List<string>();
        var s = Create("later", () => folder, roots);
        string area = ReplayArchiveStore.SelectedStagingRoot(folder)!;
        s.Store.For(area).EnsureDirectories();
        s.Runtime.AssumeRoute(s.Root, ReplayArchiveStore.Physical(s.Root), LibraryFiles.RootVolume(folder)!, area);
        try
        {
            Assert.NotNull(s.Runtime.Plan(Boundary(s.Root), out _));
            roots.Add(Path.Combine(area, "media"));
            Assert.Null(s.Runtime.Plan(Boundary(s.Root), out string? physical));
            Assert.Null(physical);
        }
        finally { await s.Runtime.StopAsync(); }
    }

    [Fact]
    public async Task An_invalid_custom_folder_never_matches_a_cached_default_route()
    {
        var s = Create("invalid", () => @"\\invalid\share");
        s.Runtime.AssumeRoute(s.Root, ReplayArchiveStore.Physical(s.Root), LibraryFiles.RootVolume(s.Root)!);
        try
        {
            Assert.Null(s.Runtime.Plan(Boundary(s.Root), out string? physical));
            Assert.Null(physical);
        }
        finally { await s.Runtime.StopAsync(); }
    }

    [Fact]
    public async Task A_changed_or_cleared_selection_never_reuses_the_old_route()
    {
        string folder = Directory.CreateDirectory(media.Out("selection-changed-ssd")).FullName;
        string? current = folder;
        var s = Create("changed", () => current);
        string area = ReplayArchiveStore.SelectedStagingRoot(folder)!;
        s.Runtime.AssumeRoute(s.Root, ReplayArchiveStore.Physical(s.Root), LibraryFiles.RootVolume(folder)!, area);
        try
        {
            current = Directory.CreateDirectory(media.Out("selection-changed-other")).FullName;
            Assert.Null(s.Runtime.Plan(Boundary(s.Root), out string? physical));
            Assert.Null(physical);
            current = null;   // Cleared and not opted in: staging is off entirely.
            Assert.Null(s.Runtime.Plan(Boundary(s.Root), out _));
        }
        finally { await s.Runtime.StopAsync(); }
    }

    [Fact]
    public async Task A_selected_folder_on_the_destination_volume_is_refused()
    {
        string folder = Directory.CreateDirectory(media.Out("selection-same-ssd")).FullName;
        var s = Create("same", () => folder);
        try
        {
            Assert.True(await s.Runtime.WarmUpAsync(s.Root));
            Assert.True(s.Runtime.IsHdd(s.Root));
            Assert.Null(s.Runtime.Plan(Boundary(s.Root), out _));
            Assert.False(Directory.Exists(ReplayArchiveStore.SelectedStagingRoot(folder)));
        }
        finally { await s.Runtime.StopAsync(); }
    }

    [Fact]
    public async Task A_selected_folder_in_a_library_is_refused_before_it_is_probed()
    {
        string library = Directory.CreateDirectory(media.Out("selection-library-clips")).FullName;
        string inside = Directory.CreateDirectory(Path.Combine(library, "Staging")).FullName;
        foreach (var (folder, name) in new[] { (inside, "inside"), (library, "root") })
        {
            List<string> classified = [];
            var s = Create($"library-{name}", () => folder, [library], classified);
            try
            {
                Assert.True(await s.Runtime.WarmUpAsync(s.Root));
                lock (classified) Assert.Equal([s.Root], classified);   // The staging folder is never probed.
                Assert.Null(s.Runtime.Plan(Boundary(s.Root), out _));
                Assert.False(Directory.Exists(ReplayArchiveStore.SelectedStagingRoot(folder)));
            }
            finally { await s.Runtime.StopAsync(); }
        }
    }

    // Two real volumes, fake media types: MUNINN_TEST_CROSS_VOLUME=1 and MUNINN_TEST_CROSS_VOLUME_DIR naming an empty folder on another volume.
    [OptInFact("MUNINN_TEST_CROSS_VOLUME")]
    public async Task A_selected_folder_on_another_ssd_volume_is_verified_and_marked()
    {
        string other = Path.GetFullPath(Environment.GetEnvironmentVariable("MUNINN_TEST_CROSS_VOLUME_DIR")!);
        string folder = Directory.CreateDirectory(Path.Combine(other, $"selection-{Guid.NewGuid():N}")).FullName;
        var s = Create("cross", () => folder);
        Assert.NotEqual(LibraryFiles.RootVolume(folder), LibraryFiles.RootVolume(s.Root));
        try
        {
            Assert.True(await s.Runtime.WarmUpAsync(s.Root));
            var bound = s.Runtime.Plan(Boundary(s.Root), out string? physical);
            Assert.NotNull(bound);
            string area = ReplayArchiveStore.SelectedStagingRoot(folder)!;
            Assert.Equal(Path.Combine(area, "media"), bound.MediaDirectory);
            Assert.True(File.Exists(Path.Combine(area, ReplayArchiveStore.StagingMarker)));
            Assert.Equal(ReplayArchiveStore.Physical(s.Root), physical);
        }
        finally
        {
            await s.Runtime.StopAsync();
            Directory.Delete(folder, recursive: true);
        }
    }
}
