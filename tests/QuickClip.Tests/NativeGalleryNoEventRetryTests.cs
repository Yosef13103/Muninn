using System.Reflection;
using System.Windows.Controls;
using System.Windows.Threading;
using QuickClip.Library;
using QuickClip.NativeUi;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("Exclusive profile settings")]
public sealed class NativeGalleryNoEventRetryTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Unlock_without_another_event_recovers_the_clip(bool scopedChange) => NativeOverlayTests.Sta(async () =>
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(AppProfile.UsesDefaultDataRoot);
        Assert.False(NativeWindow.LiveRecorderAllowed);
        var scratch = Directory.CreateTempSubdirectory("muninn-gallery-no-event-");
        var settings = AppSettings.Current;
        var previous = (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex);
        NativeWindow? window = null;
        try
        {
            var primary = scratch.CreateSubdirectory("primary");
            string changed = primary.CreateSubdirectory("game").FullName;
            string healthy = scratch.CreateSubdirectory("healthy").FullName;
            string lockedPath = Path.Combine(changed, "locked.mp4");
            string healthyPath = Path.Combine(healthy, "healthy.mp4");
            File.WriteAllBytes(lockedPath, [1, 2, 3]);
            File.WriteAllBytes(healthyPath, [4, 5, 6]);
            settings.ClipsFolder = primary.FullName;
            settings.AdditionalClipSources = [healthy];
            settings.LibraryExclusions = [];
            settings.EnableLibraryIndex = true;
            Assert.Equal(new[] { primary.FullName, healthy }, LibraryPageService.EligibleRoots(settings));

            var index = LibraryIndex.ForCurrentProfile();
            Guid primaryId = await index.RegisterRootAsync(primary.FullName);
            Guid healthyId = await index.RegisterRootAsync(healthy);
            Assert.True((await index.ReconcileAsync(primaryId)).Complete);
            var query = new ClipQuery { RootId = primaryId };
            var original = Assert.Single(await index.QueryClipsAsync(query));
            Assert.Equal((lockedPath, ClipAvailability.Available), (original.Path, original.Availability));

            // Match the final step of InitializeLibraryAsync without showing the
            // window or starting a FileSystemWatcher that could report the unlock.
            window = new NativeWindow();
            var type = typeof(NativeWindow);
            type.GetField("libraryReady", Private)!.SetValue(window, true);
            var timer = Assert.IsType<DispatcherTimer>(type.GetField("diskChangeTimer", Private)!.GetValue(window));
            var pending = Assert.IsType<GalleryDiskChanges>(type.GetField("pendingDiskChanges", Private)!.GetValue(window));
            var drain = type.GetMethod("DrainGalleryChanges", Private)!.CreateDelegate<EventHandler>(window);
            var nextDrain = new DrainCompletion();
            timer.Tick += (sender, args) =>
            {
                var current = nextDrain;
                nextDrain = new DrainCompletion();
                current.Observe(drain, sender, args);
            };
            var list = (ListBox)window.FindName("GalleryList");
            Guid?[] VisibleIds() => list.Items.Cast<NativeGalleryRow>().Where(row => row.Kind == "cards")
                .SelectMany(row => row.Clips).Select(clip => clip.IndexId).ToArray();

            if (scopedChange)
            {
                await window.RefreshAsync(true);
                Assert.Contains<Guid?>(original.Id, VisibleIds());
            }
            Assert.False(timer.IsEnabled);
            Assert.False(pending.Pending);
            bool retryArmed;
            Guid?[] duringLock;
            using (File.Open(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                if (scopedChange)
                {
                    // Deliver exactly one directory receipt through the production debounce.
                    var firstDrain = nextDrain.Finished;
                    pending.Merge([changed]);
                    type.GetMethod("ScheduleGalleryChanges", Private)!.Invoke(window, null);
                    Assert.True(timer.IsEnabled, "Gallery did not arm the initial change.");
                    await firstDrain;
                }
                else
                {
                    await window.RefreshAsync(true);
                }

                // Sample the real timer on this dispatcher turn, before yielding
                // to SQLite. No time threshold or polling decides the failure.
                retryArmed = timer.IsEnabled;
                duringLock = VisibleIds();
                var blocked = Assert.Single(await index.QueryClipsAsync(query));
                Assert.Equal((original.Id, ClipAvailability.Unavailable), (blocked.Id, blocked.Availability));
            }

            // No new receipt, page request, timer start or explicit refresh after unlock.
            var retry = nextDrain.Finished;
            var other = Assert.Single(await index.QueryClipsAsync(new() { RootId = healthyId }));
            Assert.Equal((healthyPath, ClipAvailability.Available), (other.Path, other.Availability));
            if (!scopedChange) Assert.Equal<Guid?>(other.Id, Assert.Single(duringLock));
            Assert.True(retryArmed,
                $"Gallery finished {(scopedChange ? "the scoped drain" : "first load")} with an unavailable clip " +
                $"but scheduled no retry (pending changes: {pending.Pending}).");
            await retry;
            var recovered = Assert.Single(await index.QueryClipsAsync(query));
            Assert.Equal((original.Id, ClipAvailability.Available), (recovered.Id, recovered.Availability));
            Assert.Contains<Guid?>(other.Id, duringLock);
            var visible = VisibleIds();
            Assert.Equal(2, visible.Length);
            Assert.Contains<Guid?>(original.Id, visible);
            Assert.Contains<Guid?>(other.Id, visible);
        }
        finally
        {
            if (window != null) typeof(NativeWindow).GetMethod("DisposeWindow", Private)!.Invoke(window, null);
            (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex) = previous;
            scratch.Delete(recursive: true);
        }
    });

    // DrainGalleryChanges is async void. Observe its completion, including the
    // final ScheduleGalleryChanges call, while WPF dispatches every continuation.
    private sealed class DrainCompletion : SynchronizationContext
    {
        private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SynchronizationContext dispatcher = Current!;
        private int active;
        internal Task Finished => finished.Task;

        internal void Observe(EventHandler drain, object? sender, EventArgs args)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try { drain(sender, args); }
            finally { SetSynchronizationContext(previous); }
        }

        public override void Post(SendOrPostCallback callback, object? state) => dispatcher.Post(callback, state);
        public override void OperationStarted() => Interlocked.Increment(ref active);
        public override void OperationCompleted()
        {
            if (Interlocked.Decrement(ref active) == 0) finished.TrySetResult();
        }
    }
}
