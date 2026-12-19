using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Media.Effects;
using Muninn.Library;
using Muninn.Media;
using Muninn.NativeUi;
using Muninn.Shell;
using Muninn.Views;

namespace Muninn.Tests;

// Owner-wave UI track: notifications, bulk selection, resolution limits, capacity card, preview recovery and
// overlay placement. Everything here is isolated: injected clocks, in-memory history, off-screen windows.
public sealed class NativeOwnerWaveUiTests
{
    private static MediaJobView Job(MediaJobState state, string? message = null, string kind = "Remux") =>
        new(Guid.NewGuid(), "fixture", false, state, 1, TimeSpan.Zero, null, null, message, false) { Kind = kind };

    // ---- history: noise, dedupe, expiry, pinning, failures -------------------------------------------------

    [Fact]
    public void Routine_index_passes_are_not_recorded_and_incomplete_ones_collapse_into_one_counted_row()
    {
        var h = new ShellActivityHistory();
        h.RecordIndex(LibraryIndexOutcome.Completed);
        h.RecordIndex(LibraryIndexOutcome.Cancelled);
        Assert.Empty(h.Snapshot());
        for (int i = 0; i < 5; i++) h.RecordIndex(LibraryIndexOutcome.Failed);
        var row = Assert.Single(h.Snapshot());
        Assert.Equal(5, row.Count);
        Assert.True(row.NeedsAttention);
        Assert.Single(h.Snapshot(ShellEventFilter.Failures));
    }

    [Fact]
    public void Identical_notices_dedupe_and_expire_after_a_day_but_failures_do_not()
    {
        var now = DateTimeOffset.UnixEpoch;
        var h = new ShellActivityHistory(clock: () => now);
        h.RecordNotice("Copied 3 clips");
        h.RecordNotice("Copied 3 clips");
        var failure = h.RecordFailure("Edited preview unavailable", "boom");
        Assert.Equal(2, h.Snapshot().Length);
        Assert.Equal(2, h.Snapshot().Single(e => e.Title == "Copied 3 clips").Count);
        now += ShellActivityHistory.NoticeLifetime - TimeSpan.FromSeconds(1);
        Assert.Equal(2, h.Snapshot().Length);
        now += TimeSpan.FromSeconds(2);
        var left = Assert.Single(h.Snapshot());
        Assert.Equal(failure, left.Id);
        Assert.Equal(ShellEventOutcome.Failed, left.Outcome);
    }

    [Fact]
    public void Editor_incidents_are_filed_once_as_failures_and_count_repeats()
    {
        var h = new ShellActivityHistory();
        for (int i = 0; i < 7; i++) h.RecordFailure("Edited preview unavailable", "same reason");
        h.RecordFailure("Edited preview unavailable", "another reason");
        var failures = h.Snapshot(ShellEventFilter.Failures);
        Assert.Equal(2, failures.Length);
        Assert.Contains(failures, e => e.Count == 7);
    }

    [Fact]
    public void Update_availability_is_pinned_first_cannot_be_dismissed_and_only_a_clean_check_resolves_it()
    {
        var h = new ShellActivityHistory();
        h.RecordNotice("older notice");
        var id = h.ObserveUpdate("2.0", null);
        h.RecordNotice("newer notice");
        var first = h.Snapshot()[0];
        Assert.True(first.Pinned);
        Assert.Equal(id, first.Id);
        Assert.Equal(ShellActivityTarget.Updates, first.Target);
        Assert.False(h.Dismiss(first.Id));
        h.DismissAll(ShellEventFilter.All);
        Assert.Single(h.Snapshot());
        // A failed check proves nothing about availability.
        h.ObserveUpdate(null, "offline");
        Assert.Contains(h.Snapshot(), e => e.Pinned);
        // A newer release supersedes the older row instead of stacking.
        h.ObserveUpdate("3.0", null);
        Assert.Equal("Update 3.0 available", Assert.Single(h.Snapshot(), e => e.Pinned).Title);
        // Resolved only by a completed check that reports nothing newer.
        h.ObserveUpdate(null, null);
        Assert.DoesNotContain(h.Snapshot(), e => e.Pinned);
    }

    [Fact]
    public void A_failed_job_appears_once_under_jobs_and_failures_and_survives_notice_floods()
    {
        var h = new ShellActivityHistory();
        var failed = Job(MediaJobState.Failed, "Could not process this media.");
        h.RecordJob(failed);                  // the queue's terminal event
        h.ObserveJobs([failed]);              // the title strip observing the same job on its next tick
        h.RecordJob(failed);
        var row = Assert.Single(h.Snapshot(ShellEventFilter.Failures));
        Assert.Equal(ShellEventSource.Job, row.Source);
        Assert.Equal(ShellEventOutcome.Failed, row.Outcome);
        Assert.Equal(failed.Id, row.JobId);
        Assert.Single(h.Snapshot(ShellEventFilter.Jobs));
        // Far more routine rows than the history holds must not push the failure out.
        for (int i = 0; i < ShellActivityHistory.DefaultCapacity * 3; i++) h.RecordNotice("routine " + i);
        Assert.Single(h.Snapshot(ShellEventFilter.Failures), e => e.JobId == failed.Id);
        // Dismissing the row is an explicit act; observing the still-listed job again does not bring it back.
        Assert.True(h.Dismiss(row.Id));
        h.ObserveJobs([failed]);
        Assert.Empty(h.Snapshot(ShellEventFilter.Failures));
    }

    // ---- activity panel: pinned update row, flat full-width style ---------------------------------------------

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var item in Walk(child)) yield return item;
    }

    [Fact]
    public Task Pinned_update_row_goes_straight_to_the_update_control_and_rows_are_flat() => NativeOverlayTests.Sta(() =>
    {
        var h = new ShellActivityHistory();
        h.RecordFailure("Remux finished with problems", "1 failed");
        var id = h.ObserveUpdate("9.9.9", null)!.Value;
        var targets = new List<ShellActivityTarget>();
        int closes = 0;
        var panel = new NativeActivityPanel(h, targets.Add, () => closes++, () => { });
        panel.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Muninn;component/NativeUi/Design.xaml", UriKind.Relative) });
        panel.Refresh();
        var all = Walk(panel.Feed).ToArray();
        // One cohesive surface: nothing in the feed is a shadowed card.
        Assert.DoesNotContain(all.OfType<FrameworkElement>(), e => e.Effect is DropShadowEffect);
        Assert.DoesNotContain(all, e => e.GetType().Name == "NotificationBanner");
        Assert.DoesNotContain(all.OfType<Button>(), b => AutomationProperties.GetAutomationId(b) == "ActivityDismiss" + id);
        var open = all.OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "ActivityOpen" + id);
        open.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.Equal(new[] { ShellActivityTarget.Updates }, targets);
        Assert.Equal(1, closes);
        // The row sits at the top of the feed even though a newer failure exists below it.
        Assert.Equal(id, h.Snapshot()[0].Id);
        return Task.CompletedTask;
    });

    // ---- bulk selection ----------------------------------------------------------------------------------------

    [Fact]
    public void Bulk_action_success_clears_selection_and_leaves_multi_select()
    {
        string[] current = ["a", "b", "c"];
        var (remaining, exit) = NativeBulkSelection.Settle(current, ["c", "b", "a"], null, accepted: true);
        Assert.Empty(remaining);
        Assert.True(exit);
    }

    [Fact]
    public void Bulk_action_partial_failure_keeps_only_the_failed_clips_selected()
    {
        string[] current = ["a", "b", "c"];
        var (remaining, exit) = NativeBulkSelection.Settle(current, current, ["b"], accepted: true);
        Assert.Equal(new[] { "b" }, remaining);
        Assert.False(exit);
    }

    [Fact]
    public void Bulk_action_that_is_cancelled_rejected_or_never_started_keeps_everything()
    {
        string[] current = ["a", "b"];
        foreach (var (attempted, accepted) in new (string[], bool)[] { (current, false), ([], true) })
        {
            var (remaining, exit) = NativeBulkSelection.Settle(current, attempted, null, accepted);
            Assert.Equal(current, remaining);
            Assert.False(exit);
        }
    }

    [Fact]
    public void Single_clip_actions_and_changed_selections_do_not_touch_multi_select()
    {
        // The context menu of one clip acts on that clip only while others stay selected.
        var (remaining, exit) = NativeBulkSelection.Settle(["a", "b", "c"], ["b"], null, accepted: true);
        Assert.Equal(new[] { "a", "b", "c" }, remaining);
        Assert.False(exit);
        // The selection changed while a long action ran: the finished result no longer describes it.
        (remaining, exit) = NativeBulkSelection.Settle(["a", "b", "d"], ["a", "b", "c"], null, accepted: true);
        Assert.Equal(new[] { "a", "b", "d" }, remaining);
        Assert.False(exit);
    }

    // ---- export resolution presets --------------------------------------------------------------------------------

    [Theory]
    [InlineData(1920, 1080, 1080)]   // landscape
    [InlineData(1080, 1920, 1080)]   // portrait: same short side
    [InlineData(2560, 1440, 1440)]
    public void Effective_short_side_is_orientation_independent(int w, int h, int expected) =>
        Assert.Equal(expected, ExportResolutionLimit.EffectiveShortSide(w, h, null));

    [Fact]
    public void Crop_and_part_canvas_define_the_frame_that_reaches_the_resize_step()
    {
        Assert.Equal(700, ExportResolutionLimit.EffectiveShortSide(3840, 2160, (0, 0, 1280, 700)));
        Assert.Equal(500, ExportResolutionLimit.EffectiveShortSide(3840, 2160, null, (900, 500)));
        // Crop wins over a part canvas, matching the export builder.
        Assert.Equal(300, ExportResolutionLimit.EffectiveShortSide(3840, 2160, (0, 0, 640, 300), (900, 500)));
    }

    [Theory]
    [InlineData(2160, 1080, false)]   // larger than the frame: an upscale
    [InlineData(1440, 1080, false)]
    [InlineData(1080, 1080, true)]    // same size
    [InlineData(720, 1080, true)]     // downscale
    [InlineData(0, 1080, true)]       // original
    [InlineData(2160, 0, true)]       // unknown geometry never blocks
    public void Only_presets_larger_than_the_frame_are_unavailable(int preset, int shortSide, bool allowed) =>
        Assert.Equal(allowed, ExportResolutionLimit.Allowed(preset, shortSide));

    [Fact]
    public void A_selection_that_stops_fitting_returns_to_the_original_size_never_an_upscale()
    {
        Assert.Equal(0, ExportResolutionLimit.Revalidate(1440, 1080));   // crop made the frame smaller
        Assert.Equal(720, ExportResolutionLimit.Revalidate(720, 1080));
        Assert.Equal(1080, ExportResolutionLimit.Revalidate(1080, 1080));
        Assert.Equal(0, ExportResolutionLimit.Revalidate(1080, 480));
    }

    [Fact]
    public Task Native_resolution_options_disable_upscales_and_reset_after_a_tighter_crop()=>NativeOverlayTests.Sta(()=>
    {
        using var session=new NativeLibrarySession();
        using var view=new NativeEditView(new EditSourceInfo(2,1280,720,[]),
            new EditSelection([new(0,2)],null,[],"mp4","high",null),session,"resolution-fixture",default);
        view.SelectTab("Export");
        view.ShowExportOptions();
        static IEnumerable<DependencyObject> Walk(DependencyObject node)
        {
            yield return node;
            foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
                foreach(var inner in Walk(child))yield return inner;
        }
        RadioButton Button(int side)=>Assert.Single(Walk(view.Inspector).OfType<RadioButton>(),
            r=>AutomationProperties.GetAutomationId(r)=="ExportResolution:"+side);
        Assert.False(Button(1080).IsEnabled);
        var equal=Button(720);Assert.True(equal.IsEnabled);
        Assert.True(Button(480).IsEnabled);
        equal.IsChecked=true;
        Assert.Equal(720,view.Selection.NativeMaxShortSide);
        Assert.True(view.SetCrop(new(0,0,640,480)));
        Assert.False(equal.IsEnabled);
        Assert.True(Button(480).IsEnabled);
        Assert.True(Button(0).IsChecked);
        Assert.Equal(0,view.Selection.NativeMaxShortSide);
        return Task.CompletedTask;
    });

    // ---- capacity card ----------------------------------------------------------------------------------------------

    private static ShellStorageValue Reading(string id, long free, long? clipBytes = 100, string root = "D:\\")
    {
        var volume = new ShellVolumeCapacity(root, id, 1000, free, free);
        var clips = clipBytes is long bytes ? new ShellClipMeasurement(bytes, bytes, 4, false) : null;
        return new(volume, clips, DateTimeOffset.UtcNow);
    }

    [Fact]
    public void Capacity_card_keeps_the_last_valid_reading_while_refreshing_and_swaps_atomically()
    {
        var state = new StorageFooterState();
        var first = state.Next(Reading("v1", 400), "D:\\Clips", refreshing: false);
        Assert.Contains("free", first.Free);
        Assert.False(first.Stale);
        // A refresh in flight returns no value: nothing flashes, nothing is replaced.
        var during = state.Next(null, "D:\\Clips", refreshing: true);
        Assert.Equal(first with { }, during);
        Assert.DoesNotContain("unavailable", during.Legend);
        Assert.DoesNotContain("measuring", during.Legend);
        // The next valid reading replaces the whole view at once.
        var next = state.Next(Reading("v1", 300), "D:\\Clips", refreshing: false);
        Assert.NotEqual(first.Free, next.Free);
        Assert.False(next.Stale);
    }

    [Fact]
    public void Capacity_card_marks_genuine_failure_stale_and_never_leaks_across_folders_or_volumes()
    {
        var state = new StorageFooterState();
        var good = state.Next(Reading("v1", 400), "D:\\Clips", refreshing: false);
        var failed = state.Next(ShellStorageValue.Unknown(), "D:\\Clips", refreshing: false);
        Assert.True(failed.Stale);
        Assert.EndsWith("stale", failed.Legend);
        Assert.Equal(good.Free, failed.Free);
        // A different folder starts clean: no cached numbers, only an honest measuring/unavailable state.
        var other = state.Next(null, "E:\\Other", refreshing: true);
        Assert.NotEqual(good.Free, other.Free);
        Assert.DoesNotContain("free ·", other.Free);
        Assert.Contains("measuring", other.Free);
        // Same folder moving to a different volume drops the clip total that belonged to the old one.
        state.Next(Reading("v1", 400), "D:\\Clips", refreshing: false);
        var moved = state.Next(Reading("v2", 800, clipBytes: null), "D:\\Clips", refreshing: false);
        Assert.StartsWith("Clips ·", moved.Clips);
        Assert.DoesNotContain("files", moved.Clips);
    }

    // ---- edited-preview fault gate ------------------------------------------------------------------------------------

    [Fact]
    public void Preview_fault_gate_blocks_only_the_same_failed_selection_until_the_backoff_passes()
    {
        long now = 1_000;
        var gate = new EditPreviewFaultGate(() => now);
        Assert.False(gate.Blocked("crop-a"));
        gate.RecordFailure("crop-a");
        Assert.True(gate.Blocked("crop-a"));
        Assert.False(gate.Blocked("crop-b"));          // a different selection always tries
        now += EditPreviewFaultGate.Backoff[1] + 1;
        Assert.False(gate.Blocked("crop-a"));
        gate.RecordFailure("crop-a");
        gate.RecordFailure("crop-a");
        Assert.Equal(3, gate.Failures);
        gate.RecordSuccess();
        Assert.False(gate.Blocked("crop-a"));
        Assert.Equal(0, gate.Failures);
    }

    [Fact]
    public void Preview_fault_gate_logs_one_line_per_incident_per_window()
    {
        long now = 0;
        var gate = new EditPreviewFaultGate(() => now);
        Assert.True(gate.ShouldLog("x"));
        for (int i = 0; i < 20; i++) Assert.False(gate.ShouldLog("x"));
        Assert.True(gate.ShouldLog("y"));
        now += EditPreviewFaultGate.LogWindowMs;
        Assert.True(gate.ShouldLog("x"));
    }

    [Fact]
    public void Preview_signature_changes_with_the_crop_so_an_edited_selection_is_retried()
    {
        var a = new EditSelection([], new EditCrop(0, 0, 100, 100), [], "mp4", "balanced", null);
        var b = a with { Crop = new EditCrop(0, 0, 100, 90) };
        Assert.NotEqual(NativeWindow.PreviewSignature(a), NativeWindow.PreviewSignature(b));
        Assert.Equal("source", NativeWindow.PreviewSignature(null));
    }

    // ---- placement ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_stale_origin_outside_the_owner_is_not_an_anchor()
    {
        var owner = new Rect(1920, 200, 1280, 800);
        Assert.True(NativePopupPlacement.Plausible(new Point(2400, 232), owner));
        Assert.True(NativePopupPlacement.Plausible(new Point(1919, 199), owner)); // within the 2px frame tolerance
        Assert.False(NativePopupPlacement.Plausible(new Point(0, 0), owner));      // the top-left jump
        Assert.False(NativePopupPlacement.Plausible(new Point(-1, -1), owner));
        Assert.True(NativePopupPlacement.Plausible(new Point(0, 0), Rect.Empty));  // no usable bounds: do not block
        // Secondary monitor to the left (negative coordinates) behaves the same.
        var left = new Rect(-1600, 40, 1200, 700);
        Assert.True(NativePopupPlacement.Plausible(new Point(-1200, 72), left));
        Assert.False(NativePopupPlacement.Plausible(new Point(0, 0), left));
    }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Native rect);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr window, IntPtr order, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [StructLayout(LayoutKind.Sequential)] private struct Native { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [Theory]
    [InlineData(false, 1.25)]
    [InlineData(true, 1.5)]
    public Task Native_overlay_anchors_before_show_and_resists_deactivation_and_unsignaled_moves(bool pill, double scale)
        => NativeOverlayTests.Sta(async () =>
    {
        var primary = new Rect(26000, 20000, 1920, 1080);
        var secondary = new Rect(-26000, -22000, 2560, 1440);
        var awareness = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try
        {
            using var overlay = new ClipNotificationOverlay
            {
                DisplaySource = () =>
                [
                    new ClipNotificationOverlay.Display(IntPtr.Zero, "fixture-primary", primary, true, primary),
                    new ClipNotificationOverlay.Display(IntPtr.Zero, "fixture-secondary", secondary, false, secondary) { DpiScale = scale }
                ]
            };
            if (pill) overlay.ShowRecordingIndicator("fixture-secondary", OverlayAnchor.TopRight, MicrophoneIndicatorState.Quiet);
            else await overlay.ShowAsync(new ClipOverlayOptions
            {
                Enabled = true, Animation = OverlayAnimation.None, Seconds = 5, Anchor = OverlayAnchor.TopRight, Display = "fixture-secondary"
            }, "Clip saved", true);

            Assert.True(overlay.IsVisible, overlay.IndicatorFailure);
            var window = overlay.WindowHandle;
            Assert.True(GetWindowRect(window, out var expected));
            Assert.InRange(expected.Right, (int)secondary.Right - 4, (int)secondary.Right);
            Assert.InRange(expected.Top, (int)secondary.Top, (int)secondary.Top + 4);
            if (pill) Assert.Equal((int)Math.Round(28 * scale), expected.Bottom - expected.Top);

            // SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER. Simulates the
            // window manager relocating a no-activate overlay to a monitor origin.
            const uint neutral = 0x0214, noChangingMessage = 0x0400;
            Assert.True(SetWindowPos(window, IntPtr.Zero, (int)primary.Left, (int)primary.Top, 67, 32, neutral));
            Assert.True(GetWindowRect(window, out var clamped));
            Assert.Equal(expected, clamped);

            SendMessageW(window, 0x0006, IntPtr.Zero, IntPtr.Zero); // WM_ACTIVATE, WA_INACTIVE
            Assert.True(SetWindowPos(window, IntPtr.Zero, (int)secondary.Left, (int)secondary.Top, 64, 29, neutral | noChangingMessage));
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            SetThreadDpiAwarenessContext(new IntPtr(-4));
            Assert.True(GetWindowRect(window, out var repaired));
            Assert.Equal(expected, repaired);

            overlay.Hide();
            Assert.False(overlay.RestoreOverlayPlacement());
            Assert.False(overlay.IsVisible);
        }
        finally { if (awareness != IntPtr.Zero) SetThreadDpiAwarenessContext(awareness); }
    });

    [Theory]
    [InlineData("TopLeft")]
    [InlineData("TopRight")]
    [InlineData("BottomLeft")]
    [InlineData("BottomRight")]
    public Task Recording_pill_returns_to_its_corner_when_something_moves_it_to_the_top_left(string anchorName) => NativeOverlayTests.Sta(async () =>
    {
        var anchor = Enum.Parse<OverlayAnchor>(anchorName);
        // Far outside every monitor: the real window is created and placed, never visible, never captured.
        foreach (var bounds in new[] { new Rect(-26000, -26000, 1920, 1080), new Rect(26000, 20000, 3840, 2160), new Rect(-30000, 25000, 1280, 720) })
        {
            var awareness = SetThreadDpiAwarenessContext(new IntPtr(-4));
            try
            {
                using var overlay = new ClipNotificationOverlay
                {
                    DisplaySource = () => [new ClipNotificationOverlay.Display(IntPtr.Zero, "fixture", bounds, true, bounds)],
                };
                overlay.ShowRecordingIndicator("fixture", anchor, MicrophoneIndicatorState.Quiet);
                Assert.True(overlay.IsVisible, overlay.IndicatorFailure);
                Assert.True(GetWindowRect(overlay.WindowHandle, out var placed));
                Assert.False(overlay.RestoreIndicatorPlacement());                   // nothing moved: nothing to do
                int w = placed.Right - placed.Left, h = placed.Bottom - placed.Top;
                // The reported failure: the pill ends up at the display's origin. Kept off-screen: nothing real is ever shown.
                foreach (var (x, y) in new[] { ((int)bounds.X, (int)bounds.Y), ((int)bounds.X - 400, (int)bounds.Y - 400) })
                {
                    Assert.True(SetWindowPos(overlay.WindowHandle, new IntPtr(-1), x, y, w, h, 0x0210));
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    // The dispatcher may leave the thread in another DPI context; read rectangles in the app's own.
                    SetThreadDpiAwarenessContext(new IntPtr(-4));
                    overlay.RestoreIndicatorPlacement();
                    Assert.True(GetWindowRect(overlay.WindowHandle, out var now));
                    Assert.True((placed.Left, placed.Top, placed.Right, placed.Bottom) == (now.Left, now.Top, now.Right, now.Bottom),
                        $"{bounds} moved to ({x},{y}): placed=({placed.Left},{placed.Top}) now=({now.Left},{now.Top})");
                }
                overlay.Hide();
                Assert.False(overlay.RestoreIndicatorPlacement());                   // hidden: never re-shown by the restore
                Assert.False(overlay.IsVisible);
            }
            finally { if (awareness != IntPtr.Zero) SetThreadDpiAwarenessContext(awareness); }
        }
    });
}
