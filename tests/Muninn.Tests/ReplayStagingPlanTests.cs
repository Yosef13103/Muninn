using Muninn.Library;
using Muninn.Recording;

namespace Muninn.Tests;

/// <summary>
/// Behavioral rules of <see cref="ReplayStagingRuntime.Plan"/>: SSD staging is admitted only on a verified SSD-to-HDD
/// route, only when opted in, and only while the shared 8 GiB budget has room. Every other case must fall back to the
/// direct path (null), never touch the destination and never throw. The route, buffer size, free space and opt-in are
/// injected through the runtime's narrow seams so no real HDD, native ring or process environment is involved.
/// </summary>
[Collection("media")]
public sealed class ReplayStagingPlanTests(MediaFixture media)
{
    private const long Cap = 8L << 30;

    private sealed record Setup(ReplayStagingRuntime Runtime, ReplayArchiveStore Store, string Root, string Volume, string Physical);

    private Setup Create(string name, Func<bool>? optedIn = null, Func<long>? buffer = null, Func<string, long>? free = null, bool route = true)
    {
        string root = Directory.CreateDirectory(media.Out($"plan-{name}")).FullName;
        var settings = new AppSettings { ClipsFolder = root };
        var store = new ReplayArchiveStore(media.Out($"plan-{name}-staging"),
            new ReplaySegmentCatalog(media.Out($"plan-{name}.sqlite3")), () => settings, _ => false);
        store.EnsureDirectories();
        var runtime = new ReplayStagingRuntime(store, _ => { }, _ => { })
        {
            OptedIn = optedIn ?? (() => true),
            BufferBytes = buffer ?? (() => 1L << 30),
            FreeBytes = free ?? (_ => 4 * Cap),
        };
        string volume = LibraryFiles.RootVolume(store.MediaDirectory)!;
        string physical = ReplayArchiveStore.Physical(root);
        if (route) runtime.AssumeRoute(root, physical, volume);
        return new(runtime, store, root, volume, physical);
    }

    private static ReplayAdmissionOrder.Boundary Boundary(string root, ReplayOverlapMode mode = ReplayOverlapMode.Separate, bool indexed = true) =>
        new(Guid.NewGuid(), 1, mode, 2, root, 1, indexed);

    [Fact]
    public async Task Transient_unknown_retries_during_warmup_without_waiting_for_a_save()
    {
        var s = Create("transient", route: false);
        int calls = 0;
        var runtime = new ReplayStagingRuntime(s.Store, _ => { }, _ => { })
        {
            SelectedFolder = () => null,
            OptedIn = () => true,
            Classify = (path, _) => Task.FromResult(path != s.Root ? RecordingDestinationMedia.BackingMedia.Ssd :
                ++calls == 1 ? RecordingDestinationMedia.BackingMedia.Unknown : RecordingDestinationMedia.BackingMedia.Hdd)
        };
        try
        {
            var first = runtime.WarmUpAsync(s.Root);
            Assert.Same(first, runtime.WarmUpAsync(s.Root));
            Assert.True(await first.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(2, calls);
            Assert.True(runtime.IsHdd(s.Root));
        }
        finally { await runtime.StopAsync(); await s.Runtime.StopAsync(); }
    }

    [Fact]
    public async Task Rechecked_ssd_retires_the_old_route_and_skips_repeated_probes_during_a_burst()
    {
        var s = Create("burst", route: false);
        int calls = 0;
        var runtime = new ReplayStagingRuntime(s.Store, _ => { }, _ => { })
        {
            SelectedFolder = () => null, OptedIn = () => true,
            BufferBytes = () => 1024, FreeBytes = _ => 4 * Cap,
            Classify = (_, _) => { calls++; return Task.FromResult(RecordingDestinationMedia.BackingMedia.Ssd); }
        };
        runtime.AssumeRoute(s.Root, s.Physical, s.Volume);
        try
        {
            Assert.NotNull(runtime.Plan(Boundary(s.Root), out _));
            Assert.False(await runtime.WarmUpAsync(s.Root));
            for (int i = 0; i < 5; i++) Assert.Null(runtime.Plan(Boundary(s.Root), out _));
            Assert.False(await runtime.WarmUpAsync(s.Root));
            Assert.Equal(2, calls);
        }
        finally { await runtime.StopAsync(); await s.Runtime.StopAsync(); }
    }

    [Fact]
    public async Task A_folder_change_during_a_probe_is_classified_once_for_both_settings_and_staging()
    {
        var s = Create("probe-change", route: false);
        string other = Directory.CreateDirectory(Path.Combine(s.Root, "Other")).FullName;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();
        var runtime = new ReplayStagingRuntime(s.Store, _ => { }, _ => { })
        {
            OptedIn = () => false,
            Classify = async (root, token) =>
            {
                calls.Add(root);
                if (root == s.Root)
                {
                    started.SetResult();
                    await release.Task.WaitAsync(token);
                    return RecordingDestinationMedia.BackingMedia.Ssd;
                }
                return RecordingDestinationMedia.BackingMedia.Hdd;
            }
        };
        try
        {
            var first = runtime.WarmUpAsync(s.Root);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var next = runtime.WarmUpAsync(other);
            Assert.Same(next, runtime.WarmUpAsync(other));
            Assert.False(next.IsCompleted);
            release.SetResult();
            Assert.False(await first);
            Assert.True(await next.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(runtime.IsHdd(other));
            Assert.Equal(new[] { s.Root, other }, calls);
        }
        finally
        {
            release.TrySetResult();
            await runtime.StopAsync();
            await s.Runtime.StopAsync();
        }
    }

    [Fact]
    public async Task A_verified_route_within_budget_is_admitted_with_its_physical_root()
    {
        var s = Create("admit");
        var store = s.Runtime.Plan(Boundary(s.Root), out string? physical);
        Assert.Same(s.Store, store);
        Assert.Equal(s.Physical, physical);
        await s.Runtime.StopAsync();
    }

    [Fact]
    public async Task Opting_out_never_stages_even_on_a_verified_route()
    {
        var s = Create("optout", optedIn: () => false);
        Assert.Null(s.Runtime.Plan(Boundary(s.Root), out string? physical));
        Assert.Null(physical);
        await s.Runtime.StopAsync();
    }

    [Fact]
    public async Task Automatic_default_requires_a_verified_non_library_route_and_can_be_disabled()
    {
        var s = Create("automatic", optedIn: () => false, route: false);
        bool disabled = false, libraryOverlaps = false;
        var runtime = new ReplayStagingRuntime(s.Store, _ => { }, _ => { })
        {
            OptedIn = () => false,
            AutomaticStagingAllowed = () => true,
            StagingDisabled = () => disabled,
            Classify = (_, _) => Task.FromResult(RecordingDestinationMedia.BackingMedia.Unknown),
            LibraryRoots = () => libraryOverlaps ? [s.Root, s.Store.Root] : [s.Root],
            BufferBytes = () => 1L << 30,
            FreeBytes = _ => 4 * Cap
        };
        try
        {
            Assert.Null(runtime.Plan(Boundary(s.Root), out _));
            runtime.AssumeRoute(s.Root, s.Physical, s.Volume);
            Assert.Same(s.Store, runtime.Plan(Boundary(s.Root), out _));
            libraryOverlaps = true;
            Assert.Null(runtime.Plan(Boundary(s.Root), out _));
            libraryOverlaps = false;
            disabled = true;
            Assert.Null(runtime.Plan(Boundary(s.Root), out _));
        }
        finally { await runtime.StopAsync(); await s.Runtime.StopAsync(); }
    }

    [Fact]
    public void Staging_off_round_trips_and_older_settings_default_to_automatic_policy()
    {
        Assert.False(AppSettings.Parse("{}").ReplayStagingDisabled);
        Assert.True(AppSettings.Parse(new AppSettings { ReplayStagingDisabled = true }.ToJson()).ReplayStagingDisabled);
    }

    [Theory]
    [InlineData((int)ReplayOverlapMode.CombineAfterRecording)]
    public async Task A_combining_mode_without_an_indexed_library_falls_back_to_the_direct_path(int value)
    {
        var mode = (ReplayOverlapMode)value;
        var s = Create("nocombine-" + mode);
        Assert.Null(s.Runtime.Plan(Boundary(s.Root, mode, indexed: false), out string? physical));
        Assert.Null(physical);
        // The same modes are eligible once the library is indexed.
        Assert.Same(s.Store, s.Runtime.Plan(Boundary(s.Root, mode, indexed: true), out _));
        await s.Runtime.StopAsync();
    }

    [Fact]
    public async Task A_missing_route_falls_back_and_never_returns_a_physical_root()
    {
        var s = Create("noroute", route: false);
        Assert.Null(s.Runtime.Plan(Boundary(s.Root), out string? physical));
        Assert.Null(physical);
        await s.Runtime.StopAsync();
    }

    [Fact]
    public async Task A_route_for_another_destination_or_staging_volume_is_not_reused()
    {
        var s = Create("mismatch", route: false);
        s.Runtime.AssumeRoute(Path.Combine(s.Root, "Other"), s.Physical, s.Volume);
        Assert.Null(s.Runtime.Plan(Boundary(s.Root), out _));
        s.Runtime.AssumeRoute(s.Root, s.Physical, @"Z:\Not-the-staging-volume\");
        Assert.Null(s.Runtime.Plan(Boundary(s.Root), out _));
        s.Runtime.AssumeRoute(s.Root, s.Physical, s.Volume);
        Assert.Same(s.Store, s.Runtime.Plan(Boundary(s.Root), out _));
        await s.Runtime.StopAsync();
    }

    [Fact]
    public async Task An_empty_native_buffer_is_never_staged()
    {
        var s = Create("empty", buffer: () => 0);
        Assert.Null(s.Runtime.Plan(Boundary(s.Root), out _));
        await s.Runtime.StopAsync();
    }

    [Fact]
    public async Task The_shared_budget_counts_encoded_bytes_and_pending_files_exactly()
    {
        long encoded = 1L << 30;
        var s = Create("budget", buffer: () => encoded);
        File.WriteAllBytes(Path.Combine(s.Store.MediaDirectory, "interrupted.mkv"), new byte[10]);
        encoded = Cap - 10;                       // exactly fills the budget with the 10 pending bytes: admitted
        Assert.Same(s.Store, s.Runtime.Plan(Boundary(s.Root), out _));
        encoded = Cap - 9;                        // one byte over: direct path
        Assert.Null(s.Runtime.Plan(Boundary(s.Root), out string? physical));
        Assert.Null(physical);
        await s.Runtime.StopAsync();
    }

    [Fact]
    public async Task Free_space_must_hold_the_whole_budget_beyond_the_encoded_bytes()
    {
        long encoded = 2L << 30, free = Cap + encoded;
        var s = Create("free", buffer: () => encoded, free: _ => free);
        Assert.Same(s.Store, s.Runtime.Plan(Boundary(s.Root), out _));   // free - encoded == Cap
        free = Cap + encoded - 1;
        Assert.Null(s.Runtime.Plan(Boundary(s.Root), out _));
        await s.Runtime.StopAsync();
    }

    [Fact]
    public async Task A_full_pending_queue_falls_back_without_evicting_any_original()
    {
        var s = Create("queue");
        var files = Enumerable.Range(0, ReplayOverlap.MaxClips).Select(i => Path.Combine(s.Store.MediaDirectory, $"{i:D3}.mkv")).ToArray();
        foreach (string file in files) File.WriteAllBytes(file, [1]);
        Assert.Null(s.Runtime.Plan(Boundary(s.Root), out _));
        Assert.All(files, file => Assert.True(File.Exists(file)));
        File.Delete(files[0]);
        Assert.Same(s.Store, s.Runtime.Plan(Boundary(s.Root), out _));
        await s.Runtime.StopAsync();
    }

    [Theory]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(IOException))]
    public async Task An_unreadable_volume_falls_back_instead_of_failing_the_save(Type failure)
    {
        var s = Create("unavailable-" + failure.Name, free: _ => throw (Exception)Activator.CreateInstance(failure)!);
        Assert.Null(s.Runtime.Plan(Boundary(s.Root), out string? physical));
        Assert.Null(physical);
        await s.Runtime.StopAsync();
    }
}
