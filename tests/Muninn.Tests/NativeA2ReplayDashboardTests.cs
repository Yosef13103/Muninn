using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Muninn.NativeUi;
using Muninn.Recording;

namespace Muninn.Tests;

// The dashboard is a second view of the recorder's reading, never a second opinion. These cover the projection, which
// surface shows the live status, and that Save and Record stay separate controls.
[Collection("WPF controls")]
public sealed class NativeA2ReplayDashboardTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static object? Call(NativeWindow window, string name, params object[] args) =>
        typeof(NativeWindow).GetMethod(name, Private)!.Invoke(window, args);

    private static T Field<T>(NativeWindow window, string name) =>
        (T)typeof(NativeWindow).GetField(name, Private)!.GetValue(window)!;

    private static ReplayDashboardView Present(RecorderState state, NativeWindow.ReplayFacts facts, bool on = true, bool? microphone = null)
    {
        var chrome = NativeWindow.PresentReplay(true, on, state, false, facts);
        var snapshot = NativeWindow.PresentReplayPopover(true, on, state, chrome, facts, "F8", 60);
        return NativeWindow.PresentReplayDashboard(on, chrome, facts, snapshot, microphone);
    }

    private static RecorderState Running(long? epoch = 1) =>
        new(true, null, "Fixture window", [], []) { Mode = RecordingMode.GameTriggered, ReadyEpoch = epoch };

    private static T Find<T>(NativeWindow window, string id) where T : FrameworkElement
    {
        static IEnumerable<DependencyObject> Tree(DependencyObject node)
        {
            yield return node;
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
                foreach (var nested in Tree(child)) yield return nested;
        }
        return Tree((DependencyObject)window.Content).OfType<T>().Distinct().Single(e => AutomationProperties.GetAutomationId(e) == id);
    }

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(47.9, "0:47")]
    [InlineData(60, "1:00")]
    [InlineData(3725, "1:02:05")]
    public void Held_time_never_rounds_up(double seconds, string expected) => Assert.Equal(expected, NativeWindow.ReplayClock(seconds));

    [Fact]
    public void A_filling_replay_reports_what_a_save_would_keep()
    {
        var view = Present(Running(), new(NativeWindow.ReplaySource.Game, AvailableSeconds: 47, TargetSeconds: 60), microphone: false);
        Assert.Equal("Instant replay", view.Heading);
        Assert.Equal("0:47", view.Time);
        Assert.Equal("of 1:00 ready to save", view.Caption);
        Assert.Equal(47 / 60d, view.Fill, 6);
        Assert.Equal("Fixture window, mic off", view.Scope);
        Assert.True(view.CanSave);
        Assert.Equal(ReplayPopoverAction.None, view.Fix);
    }

    [Fact]
    public void A_buffer_longer_than_the_target_is_shown_as_the_target()
    {
        var view = Present(Running(), new(NativeWindow.ReplaySource.Game, AvailableSeconds: 74, TargetSeconds: 60));
        Assert.Equal("1:00", view.Time);
        Assert.Equal(1, view.Fill);
        Assert.Equal("Fixture window", view.Scope); // unknown microphone routing is not described
    }

    [Fact]
    public void Time_that_cannot_be_saved_yet_is_not_called_ready()
    {
        var view = Present(Running(epoch: null), new(NativeWindow.ReplaySource.Game, AvailableSeconds: 3, TargetSeconds: 60));
        Assert.False(view.CanSave);
        Assert.Equal("of 1:00 held", view.Caption);
    }

    [Fact]
    public void Replay_off_offers_to_turn_it_on_and_shows_no_time()
    {
        var view = Present(new(false, null, "", [], []), default, on: false);
        Assert.Equal("Replay off", view.Heading);
        Assert.Null(view.Time);
        Assert.Equal(ReplayPopoverAction.Enable, view.Fix);
        Assert.True(view.FixEnabled);
        Assert.False(view.CanSave);
    }

    [Fact]
    public void Waiting_explains_itself_and_does_not_offer_to_turn_replay_off()
    {
        var view = Present(new(false, null, "", [], []) { Mode = RecordingMode.Armed }, default);
        Assert.Equal("Replay waiting", view.Heading);
        Assert.Null(view.Time);
        Assert.Equal(ReplayPopoverAction.None, view.Fix);
        Assert.NotEmpty(view.Hint);
    }

    [Fact]
    public void Denied_display_is_paused_and_a_capture_error_offers_a_restart()
    {
        var denied = Present(Running(), new(NativeWindow.ReplaySource.Desktop, 20, 60, DisplayDenied: true));
        Assert.Equal("Replay paused", denied.Heading);
        Assert.Null(denied.Time);
        Assert.False(denied.CanSave);

        var broken = Present(new(false, "Encoder unavailable", "", [], []) { Mode = RecordingMode.Unavailable }, default);
        Assert.Equal("Replay needs attention", broken.Heading);
        Assert.Equal(ReplayPopoverAction.RetryRecording, broken.Fix);
        Assert.Equal("Encoder unavailable", broken.Hint);
    }

    [Fact]
    public void A_failed_save_is_reported_while_the_replay_keeps_running()
    {
        var view = Present(Running(), new(NativeWindow.ReplaySource.Game, 60, 60, SaveSucceeded: false));
        Assert.True(view.SaveFailed);
        Assert.Equal("1:00", view.Time);
        Assert.True(view.CanSave);

        var saved = Present(Running(), new(NativeWindow.ReplaySource.Game, 60, 60, SaveSucceeded: true));
        Assert.Equal("Clip saved", saved.Heading);
        Assert.False(saved.SaveFailed);
        Assert.True(saved.CanSave);
    }

    [Theory]
    [InlineData("Clips", true, true, false)]
    [InlineData("Clips", false, true, true)] // sidebar folded away
    [InlineData("Clips", true, false, true)] // isolated window keeps the title status
    [InlineData("Player", false, true, true)]
    [InlineData("Settings", false, true, true)]
    [InlineData("Setup", false, true, false)]
    public void Exactly_one_live_status_is_on_screen(string page, bool dashboard, bool live, bool title) =>
        Assert.Equal(title, NativeWindow.ShowsTitleStatus(page, dashboard, live));

    private static ManualDesktopStatus Desktop(ManualDesktopAvailability availability, bool requested = false) =>
        new(true, true, availability, "Display 1", requested, requested, requested,
            requested ? ManualDesktopPhase.Ready : ManualDesktopPhase.Idle,
            !requested && availability == ManualDesktopAvailability.Eligible, requested,
            availability == ManualDesktopAvailability.Eligible ? null : "Reason.");

    [Fact]
    public void Desktop_clipping_is_offered_without_a_source_and_can_be_stopped()
    {
        DesktopOfferView? Offer(ManualDesktopStatus? status, bool live = false, bool on = true) =>
            NativeWindow.PresentDesktopOffer(on, live, status);
        Assert.Equal(DesktopOfferAction.Start, Offer(Desktop(ManualDesktopAvailability.Eligible))!.Action);
        Assert.Equal(DesktopOfferAction.Stop, Offer(Desktop(ManualDesktopAvailability.Eligible, requested: true), live: true)!.Action);
        Assert.Equal(DesktopOfferAction.Settings, Offer(Desktop(ManualDesktopAvailability.DisplayPermissionRequired))!.Action);
        Assert.Equal(DesktopOfferAction.Enable, Offer(Desktop(ManualDesktopAvailability.DesktopDisabled))!.Action);
        Assert.Equal(DesktopOfferAction.None, Offer(Desktop(ManualDesktopAvailability.EngineUnavailable))!.Action);
        Assert.Null(Offer(Desktop(ManualDesktopAvailability.Eligible), live: true));
        Assert.Null(Offer(Desktop(ManualDesktopAvailability.Eligible), on: false));
        Assert.Null(Offer(Desktop(ManualDesktopAvailability.HostUnavailable)));
        Assert.Null(Offer(null));
    }

    [Fact]
    public Task Recording_looks_unlike_replay_keeps_Save_and_pulses_only_while_shown() => NativeOverlayTests.Sta(async () =>
    {
        var window = new NativeWindow { Width = 1440, Height = 900 };
        try
        {
            Call(window, "ApplyViewport", false);
            window.Show();
            var ready = Present(Running(), new(NativeWindow.ReplaySource.Game, 47, 60));
            window.ApplyReplayDashboard(ready);
            var live = new FullRecordingPresentation("Recording 01:02", FullRecordingInk.Rec, FullRecordingMark.Live, false, true, null) { Elapsed = "01:02" };
            window.ShowRecordLaneForTest(live);
            window.UpdateLayout();
            Assert.Equal("Recording", Field<TextBlock>(window, "dashboardHeading").Text);
            Assert.Equal("01:02", Find<TextBlock>(window, "DashboardRecordElapsed").Text);
            Assert.False(Field<TextBlock>(window, "dashboardTime").IsVisible);
            var save = Find<Button>(window, "DashboardSaveClip");
            Assert.True(save.IsVisible && save.IsEnabled);
            Assert.Equal(!LayoutMotion.ReducedMotion, window.DashboardPulsingForTest);

            ((Border)window.FindName("ReplayDashboardHost")).Visibility = Visibility.Collapsed;
            window.UpdateLayout();
            Assert.False(window.DashboardPulsingForTest);

            window.ShowRecordLaneForTest(new FullRecordingPresentation("", FullRecordingInk.Quiet, FullRecordingMark.Hollow, true, false, null));
            Assert.Equal(ready.Heading, Field<TextBlock>(window, "dashboardHeading").Text);
            Assert.False(window.DashboardPulsingForTest);
            await Task.CompletedTask;
        }
        finally { Call(window, "DisposeWindow"); }
    });

    [Fact]
    public Task Dashboard_sits_in_the_Clips_sidebar_and_leaves_with_it() => NativeOverlayTests.Sta(async () =>
    {
        Assert.False(NativeWindow.LiveRecorderAllowed);
        var window = new NativeWindow { Width = 1440, Height = 900 };
        try
        {
            var host = (Border)window.FindName("ReplayDashboardHost");
            var sidebar = (Border)window.FindName("Sidebar");
            var page = typeof(NativeWindow).GetField("page", Private)!;
            Call(window, "ApplyViewport", false);
            Assert.Equal(Visibility.Visible, sidebar.Visibility);
            Assert.Equal(Visibility.Visible, host.Visibility);

            foreach (string other in new[] { "Games", "Settings", "Setup" })
            {
                page.SetValue(window, other);
                Call(window, "ApplyViewport", false);
                Assert.Equal(Visibility.Collapsed, host.Visibility);
                Assert.Equal(other == "Setup" ? Visibility.Collapsed : Visibility.Visible,
                    Field<NativeCaptureStatus>(window, "capturePill").Visibility);
            }
            page.SetValue(window, "Clips");
            Call(window, "ApplyViewport", false);
            Assert.Equal(Visibility.Visible, host.Visibility);
            Assert.True(window.OpenJobsPage());
            Assert.Equal(Visibility.Collapsed, host.Visibility);
            Assert.True(window.CloseJobsPage(restoreFocus: false));
            Assert.Equal(Visibility.Visible, host.Visibility);
            await Task.CompletedTask;
        }
        finally { Call(window, "DisposeWindow"); }
    });

    [Theory]
    [InlineData(1440, 900)]
    [InlineData(1200, 720)]
    [InlineData(1101, 620)]
    public Task Save_and_Record_are_independent_and_fit_the_sidebar(double width, double height) => NativeOverlayTests.Sta(async () =>
    {
        var window = new NativeWindow { Width = width, Height = height };
        try
        {
            Call(window, "ApplyViewport", false);
            var save = Find<Button>(window, "DashboardSaveClip");
            var record = Find<Button>(window, "DashboardRecordToggle");
            var status = Find<NativeCaptureStatus>(window, "ReplayDashboardStatus");
            Assert.NotSame(save, Field<Button>(window, "captureSave"));
            record.Visibility = Visibility.Visible;

            var ready = Present(Running(), new(NativeWindow.ReplaySource.Game, 47, 60));
            window.ApplyReplayDashboard(ready);
            window.ShowRecordLaneForTest(new FullRecordingPresentation("Can’t record", FullRecordingInk.Warn, FullRecordingMark.Hollow, false, false, null));
            Assert.True(save.IsEnabled);
            Assert.False(record.IsEnabled);

            window.ApplyReplayDashboard(ready with { CanSave = false });
            window.ShowRecordLaneForTest(new FullRecordingPresentation("Recording 01:02", FullRecordingInk.Rec, FullRecordingMark.Live, false, true, null));
            Assert.False(save.IsEnabled);
            Assert.True(record.IsEnabled);
            Assert.Equal(RecordingText.Get("recording.action.stop.name"), AutomationProperties.GetName(record));

            var root = (FrameworkElement)window.Content;
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
            var host = (Border)window.FindName("ReplayDashboardHost");
            foreach (var control in new FrameworkElement[] { save, record, status, Field<TextBlock>(window, "dashboardTime") })
            {
                var box = control.TransformToAncestor(host).TransformBounds(new Rect(control.RenderSize));
                Assert.True(box.Width > 0 && box.Height > 0, AutomationProperties.GetAutomationId(control));
                Assert.True(box.Left >= -.5 && box.Right <= host.ActualWidth + .5, $"{AutomationProperties.GetAutomationId(control)}: {box} in {host.ActualWidth}");
            }
            Assert.True(save.ActualHeight >= 24 && record.ActualHeight >= 24 && status.ActualHeight >= 24);
            // The library list below keeps a usable share of the sidebar.
            Assert.True(((ScrollViewer)window.FindName("SideScroll")).ActualHeight >= 96);
            await Task.CompletedTask;
        }
        finally { Call(window, "DisposeWindow"); }
    });

    [Fact]
    public Task Without_a_recorder_the_dashboard_claims_nothing_and_opens_nothing() => NativeOverlayTests.Sta(async () =>
    {
        var window = new NativeWindow();
        try
        {
            Call(window, "UpdateCaptureChrome");
            var status = Find<NativeCaptureStatus>(window, "ReplayDashboardStatus");
            Assert.False(status.Focusable); // no preview action
            Assert.False(Find<Button>(window, "DashboardSaveClip").IsEnabled);
            Assert.False(Find<Button>(window, "DashboardFixReplay").IsEnabled);
            Assert.Equal(Visibility.Collapsed, Find<Button>(window, "DashboardRecordToggle").Visibility);
            Assert.Null(Field<object?>(window, "recordingPreview"));
            await Task.CompletedTask;
        }
        finally { Call(window, "DisposeWindow"); }
    });
}
