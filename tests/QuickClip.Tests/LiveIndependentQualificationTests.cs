using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using QuickClip.NativeUi;
using QuickClip.Recording;
using QuickClip.Web;
using Xunit.Abstractions;

namespace QuickClip.Tests;

// Never mount a window or popup, invoke physical input, enumerate devices,
// start a recorder, or touch a real profile. These are baseline regression
// contracts, not a replacement for the owner-operated Live journey.
[Collection("WPF controls")]
public sealed class LiveIndependentQualificationTests(ITestOutputHelper output)
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, Hidden)!.GetValue(target)!;
    private static object? Call(object target, string name, params object[] args) =>
        target.GetType().GetMethod(name, Hidden)!.Invoke(target, args);
    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var nested in Walk(child)) yield return nested;
    }

    [Fact]
    public Task L6_02_mark_seen_action_is_discoverable_without_scrolling_a_long_library_rail() =>
        NativeOverlayTests.Sta(() =>
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(NativeWindow.LiveRecorderAllowed);
        var window = new NativeWindow();
        try
        {
            var summary = new LibrarySummaryDto(32, true)
            {
                Games = Enumerable.Range(0, 32).Select(i => new LibraryFacetDto("Fixture game " + i, 1)).ToArray(),
                NewBadgeIds = [Guid.NewGuid()]
            };
            typeof(NativeWindow).GetField("summary", Hidden)!.SetValue(window, summary);
            typeof(NativeWindow).GetField("libraryReady", Hidden)!.SetValue(window, true);
            typeof(NativeWindow).GetField("loading", Hidden)!.SetValue(window, false);
            window.Width = 1440; window.Height = 800;
            Call(window, "ApplyViewport", false);
            Call(window, "BuildSidebar");
            var root = (FrameworkElement)window.Content;
            root.Measure(new Size(1440, 800));
            root.Arrange(new Rect(0, 0, 1440, 800));
            root.UpdateLayout();
            var button = Walk(root).OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "MarkAllNewSeen");
            var scroll = (ScrollViewer)window.FindName("SideScroll");
            Assert.True(button.IsEnabled);
            Assert.True(button.ActualHeight > 0);
            Assert.Equal(0, scroll.VerticalOffset);
            Rect bounds = button.TransformToAncestor(root).TransformBounds(new Rect(button.RenderSize));
            Rect visibleRail = scroll.TransformToAncestor(root).TransformBounds(new Rect(scroll.RenderSize));
            output.WriteLine($"Mark all as seen bounds={bounds}; initial rail viewport={visibleRail}; owner window never shown");
            // If moved to a persistent header, it need not be inside the rail.
            bool outsideScrollingRail = !scroll.IsAncestorOf(button);
            Assert.True(outsideScrollingRail || visibleRail.Contains(bounds),
                "Mark all as seen is below the initially visible rail for a populated library.");
        }
        finally { Call(window, "DisposeWindow"); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task L6_04_games_step_does_not_require_a_redundant_review_button() =>
        NativeOverlayTests.Sta(() =>
    {
        var settings = new AppSettings { GuidedSetupStep = 5, RecordingEnabled = false };
        var card = new NativeSettingsView.SetupGuideCard();
        card.Show(settings, 5, active: true, busy: false);
        Assert.False(settings.RecordingEnabled);
        Assert.Equal(5, settings.GuidedSetupStep);
        Assert.DoesNotContain(Walk(card), element => AutomationProperties.GetAutomationId(element) == "NativeSetupGames");
        Assert.Equal(Visibility.Visible, card.Next.Visibility);
        return Task.CompletedTask;
    });

    [Fact]
    public Task L6_04_completed_guide_is_not_a_persistent_recording_page_card() =>
        NativeOverlayTests.Sta(() =>
    {
        var settings = new AppSettings { ReplayOnboardingCompleted = true, GuidedSetupStep = null, RecordingEnabled = false };
        var card = new NativeSettingsView.SetupGuideCard();
        card.Show(settings, 8, active: false, busy: false);
        Assert.False(NativeSettingsView.ShouldOfferSetup(settings));
        Assert.False(settings.RecordingEnabled);
        output.WriteLine($"Completed card visibility={card.Visibility}; Start={card.Start.Visibility}; no host admission");
        Assert.Equal(Visibility.Collapsed, card.Visibility);
        return Task.CompletedTask;
    });

    [Fact]
    public void L6_08_ready_status_distinguishes_game_desktop_and_discord_without_faking_readiness()
    {
        var modes = new[] { RecordingMode.GameTriggered, RecordingMode.ManualDesktop, RecordingMode.Companion };
        var labels = new List<string>();
        foreach (var mode in modes)
        {
            // The same neutral summary prevents a label test from passing due
            // to arbitrary fixture strings instead of the actual recorder mode.
            var filling = new RecorderState(true, null, "Fixture", [], []) { Mode = mode };
            Assert.False(NativeWindow.PresentReplay(true, true, filling, false).CanSave);
            var ready = filling with { ReadyEpoch = 42 };
            var view = NativeWindow.PresentReplay(true, true, ready, false);
            Assert.True(view.CanSave);
            Assert.False(NativeWindow.PresentReplay(false, true, ready, false).CanSave);
            Assert.False(NativeWindow.PresentReplay(true, false, ready, false).CanSave);
            labels.Add(NativeWindow.ReplayLabel(view, NativeWindow.ReplaySourceFor(ready)));
            output.WriteLine($"{mode}: filling={NativeWindow.ReplayLabel(NativeWindow.PresentReplay(true, true, filling, false), NativeWindow.ReplaySourceFor(filling))}; ready={labels[^1]}");
        }
        Assert.Equal(modes.Length, labels.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public Task L6_11_actual_pin_disables_automatic_popup_outside_click_dismissal() =>
        NativeOverlayTests.Sta(() =>
    {
        Assert.False(NativeWindow.LiveRecorderAllowed);
        var owner = new Window();
        try
        {
            int opens = 0, reads = 0, releases = 0;
            var lease = new RecordingPreviewLease(Guid.NewGuid(), 1);
            using var controller = new RecordingPreviewController(
                _ => { opens++; return new(RecordingPreviewStatus.Waiting, lease); },
                (_, _) => { reads++; return new(RecordingPreviewStatus.Waiting); },
                _ => { }, _ => releases++);
            using var popover = new NativeRecordingPreviewPopover(owner, new NativeCaptureStatus(), controller, () => true, surfaceOpen: () => true);
            Assert.Equal(0, opens);
            popover.PrepareAdmission();
            var pin = Field<ToggleButton>(popover, "pin");
            var popup = Field<Popup>(popover, "popup");
            Assert.False(popup.IsOpen);
            Assert.False(owner.IsVisible);
            pin.IsChecked = true; // actual Checked handler, no input and no HWND.
            Assert.True(controller.Pinned);
            Assert.Equal(1, opens);
            Assert.Equal(0, reads);
            bool pinnedStaysOpen = popup.StaysOpen;
            pin.IsChecked = false;
            Assert.False(controller.Pinned);
            popover.Dispose();
            Assert.Equal(1, releases);
            output.WriteLine($"Pinned WPF Popup.StaysOpen={pinnedStaysOpen}; popup never mounted.");
            Assert.True(pinnedStaysOpen, "WPF automatic outside-click dismissal remains active even when pinned.");
        }
        finally { owner.Close(); }
        return Task.CompletedTask;
    });
    [Fact]
    public void L6_06_reconnect_uses_unique_verified_physical_identity_without_granting_permission()
    {
        var settings = AppSettings.Parse(new AppSettings {
            RecordMonitor = @"\\.\DISPLAY1", RecordMonitorIdentity = "fixture-physical-one",
            AllowRecordingDisplaysByDefault = false
        }.ToJson());
        var original = new MonitorInfo(@"\\.\DISPLAY1", "Fixture", 0, 0, 1920, 1080) { CaptureIdentity = "fixture-physical-one" };
        var renamed = new MonitorInfo(@"\\.\DISPLAY2", "Fixture", 0, 0, 1920, 1080) { CaptureIdentity = "fixture-physical-one" };
        var other = new MonitorInfo(@"\\.\DISPLAY1", "Fixture", 0, 0, 1920, 1080) { CaptureIdentity = "fixture-physical-two" };
        Assert.Equal(original.DeviceName, CaptureSourcePolicy.StoredManualTarget(settings, [original])?.DeviceName);
        Assert.Null(CaptureSourcePolicy.StoredManualTarget(settings, [other]));
        Assert.False(CaptureSourcePolicy.AllowsRecordingDisplay(settings, "fixture-physical-one"));
        Assert.False(CaptureSourcePolicy.AllowsRecordingDisplay(settings, "fixture-physical-two"));
        Assert.Equal(renamed.DeviceName, CaptureSourcePolicy.StoredManualTarget(settings, [other, renamed])?.DeviceName);
        Assert.Null(CaptureSourcePolicy.StoredManualTarget(settings, [original, renamed]));
        Assert.False(CaptureSourcePolicy.AllowsRecordingDisplay(settings, "fixture-physical-one"));
    }

    [Fact]
    public void L6_07_14_fresh_defaults_and_saved_preferences_are_not_overwritten()
    {
        var fresh = new AppSettings();
        var chord = new QuickClip.Shell.Hotkey(QuickClip.Shell.Hotkey.Alt, 0x79);
        Assert.Equal(chord, QuickClip.Shell.RecordingHotkeys.Read(fresh, QuickClip.Shell.RecordingCommand.SaveClip));
        Assert.True(fresh.CloseToTray);
        var before = fresh.ToJson();
        var calls = new List<QuickClip.Shell.Hotkey>();
        var status = QuickClip.Shell.RecordingHotkeys.Register(fresh, true, (_, key) => { calls.Add(key); return false; });
        Assert.Equal(chord, Assert.Single(calls));
        Assert.Equal(QuickClip.Shell.HotkeyRegistration.Unavailable, status[QuickClip.Shell.RecordingCommand.SaveClip]);
        Assert.Equal(before, fresh.ToJson());
        var saved = AppSettings.Parse("""{"HotkeyKey":0,"HotkeyModifiers":0,"CloseToTray":false,"StartInTray":true}""");
        var reopened = AppSettings.Parse(saved.ToJson());
        Assert.True(QuickClip.Shell.RecordingHotkeys.Read(reopened, QuickClip.Shell.RecordingCommand.SaveClip).IsEmpty);
        Assert.False(reopened.CloseToTray);
        Assert.True(reopened.StartInTray);
        var legacy = AppSettings.Parse("""{"MinimizeToTray":false}""");
        Assert.False(legacy.StartInTray);
        Assert.True(legacy.CloseToTray);
    }
}
