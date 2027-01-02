using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Muninn.Recording;

namespace Muninn.NativeUi;

/// <summary>What the Clips replay dashboard says, projected only from facts the recorder already reported.</summary>
internal sealed record ReplayDashboardView(string Heading, string Ink, string? Time, string Caption, double Fill,
    string Scope, string Headline, string Hint, ReplayPopoverAction Fix, string FixLabel, bool FixEnabled,
    bool SaveFailed, bool CanSave)
{
    /// <summary>A source is feeding replay, even before a held length is known.</summary>
    internal bool SourceLive { get; init; }
}

/// <summary>The dashboard's offer to clip the desktop, or to stop doing so.</summary>
internal sealed record DesktopOfferView(DesktopOfferAction Action, string Label, string Note);
internal enum DesktopOfferAction { None, Start, Stop, Settings, Enable }

// A2 shows one live status at a time: the dashboard on Clips, the compact title bar everywhere else. Both are views of
// UpdateCaptureChrome's single reading and call the same commands. Nothing here owns a timer, a capture session or a
// preview frame; the real recording snapshot still opens only from an explicit click, in the existing popover.
public partial class NativeWindow
{
    private NativeCaptureStatus? dashboardStatus;
    private Ellipse? dashboardDot;
    private TextBlock? dashboardHeading, dashboardTime, dashboardCaption, dashboardScope, dashboardHeadline, dashboardHint;
    private TextBlock? dashboardRecordLabel, dashboardShortcut, dashboardResources;
    private FrameworkElement? dashboardLive, dashboardIdle, dashboardFailure;
    private Border? dashboardKeycap;
    private Button? dashboardSave, dashboardRecord, dashboardFix, dashboardRetry;
    private ReplayRibbon? dashboardRibbon;
    private ReplayDashboardView? dashboardView;
    private FrameworkElement? dashboardRecording;
    private TextBlock? dashboardElapsed, dashboardStillClips, dashboardDesktopNote;
    private Button? dashboardDesktop;
    private DesktopOfferView? desktopOffer;
    private ManualDesktopStatus? desktopStatus;
    private FullRecordingPresentation? dashboardRecordView;
    private bool desktopReading, desktopChanging, dashboardPulsing;
    private long desktopReadAt;
    private string? desktopFailure;
    internal bool DashboardPulsingForTest => dashboardPulsing;
    private NativeCaptureStatus? liveStatusAnchor;
    private bool repinRecordingPreview;

    /// <summary>The dashboard belongs to the Clips sidebar. Jobs is a layer over Clips, so it uses the compact bar too.</summary>
    private bool DashboardVisible => IsGallery && !JobsPageOpen && fullscreen == null && Sidebar.Visibility == Visibility.Visible;

    /// <summary>The compact live status is the fallback wherever the dashboard is not on screen. An isolated window has no
    /// recorder to show twice, so it keeps the title status for its own layout checks.</summary>
    internal static bool ShowsTitleStatus(string page, bool dashboardVisible, bool liveRecorder) =>
        page != "Setup" && !(dashboardVisible && liveRecorder);

    private bool TitleStatusVisible => ShowsTitleStatus(page, DashboardVisible, LiveRecorderAllowed);

    /// <summary>Seconds a save would keep right now, never more than the configured length.</summary>
    private static double? HeldSeconds(ReplayFacts facts)
    {
        double? held = IsKnownSeconds(facts.AvailableSeconds) ? facts.AvailableSeconds : facts.RetainedSeconds;
        if (!IsKnownSeconds(held)) return null;
        return facts.TargetSeconds is double target && target > 0 ? Math.Min(held!.Value, target) : held;
    }

    private static double ReplayFill(ReplayFacts facts) =>
        HeldSeconds(facts) is double held && facts.TargetSeconds is double target && target > 0 ? Math.Clamp(held / target, 0, 1) : 0;

    internal static string ReplayClock(double seconds)
    {
        var whole = TimeSpan.FromSeconds(Math.Floor(Math.Max(0, seconds)));
        return whole.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)whole.TotalHours}:{whole.Minutes:00}:{whole.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{whole.Minutes}:{whole.Seconds:00}");
    }

    internal static ReplayDashboardView PresentReplayDashboard(bool on, ReplayChrome chrome, ReplayFacts facts,
        ReplayPopoverSnapshot snapshot, bool? microphone)
    {
        double? held = snapshot.Live ? HeldSeconds(facts) : null;
        string heading = !on ? "Replay off"
            : chrome.Mark == ReplayMark.Saving ? "Saving clip"
            : chrome.Mark == ReplayMark.Completed ? "Clip saved"
            : snapshot.Live ? chrome.Mark == ReplayMark.Paused && !chrome.CanSave ? "Replay paused" : "Instant replay"
            : chrome.Mark == ReplayMark.Paused ? "Replay paused"
            : chrome.Mark == ReplayMark.Warning ? "Replay needs attention"
            : "Replay waiting";
        string readiness = chrome.CanSave ? "ready to save" : "held";
        string caption = facts.TargetSeconds is double target && target > 0 ? $"of {ReplayClock(target)} {readiness}" : readiness;
        string scope = string.IsNullOrWhiteSpace(snapshot.SourceName) ? "Recording details" : snapshot.SourceName;
        if (snapshot.Live && microphone is bool mic) scope += mic ? ", mic on" : ", mic off";
        // Offer the one action that gets replay going again. Turning a waiting replay off is not a fix; it stays in details.
        bool fixable = snapshot.Action is ReplayPopoverAction.Enable or ReplayPopoverAction.RetryRecording;
        return new(heading, chrome.Ink, held is double seconds ? ReplayClock(seconds) : null, caption, ReplayFill(facts),
            scope, snapshot.Title, snapshot.Description,
            fixable ? snapshot.Action : ReplayPopoverAction.None, fixable ? snapshot.ActionLabel : "",
            fixable && snapshot.ActionEnabled, snapshot.Live && facts.SaveSucceeded == false, chrome.CanSave) { SourceLive = snapshot.Live };
    }

    private void BuildReplayDashboard()
    {
        if (dashboardStatus != null) return;
        var layout = new StackPanel();
        Auto(ReplayDashboardHost, "ReplayDashboard", "Instant replay");

        var header = new DockPanel { Height = 26 };
        var settings = IconBtn("gear", () => OpenPopoverSettings("recording"), "Recording settings", 26, 26);
        Auto(settings, "ReplayDashboardSettings", "Recording settings");
        DockPanel.SetDock(settings, Dock.Right);
        header.Children.Add(settings);
        var identity = H();
        dashboardDot = new Ellipse { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center };
        identity.Children.Add(dashboardDot);
        dashboardHeading = T("", 12, "Fg1", true);
        AutomationProperties.SetHeadingLevel(dashboardHeading, AutomationHeadingLevel.Level2);
        Append(identity, dashboardHeading, 8);
        header.Children.Add(identity);
        layout.Children.Add(header);

        var live = new StackPanel();
        var clock = H();
        clock.Margin = new Thickness(0, 2, 0, 6);
        dashboardTime = T("", 40, "Fg1", true);
        Res(dashboardTime, TextBlock.FontFamilyProperty, "DisplayFont");
        System.Windows.Documents.Typography.SetNumeralAlignment(dashboardTime, FontNumeralAlignment.Tabular);
        dashboardTime.LineHeight = 46;
        dashboardTime.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        clock.Children.Add(dashboardTime);
        dashboardCaption = T("", 12, "Fg2");
        dashboardCaption.VerticalAlignment = VerticalAlignment.Bottom;
        dashboardCaption.Margin = new Thickness(8, 0, 0, 7);
        clock.Children.Add(dashboardCaption);
        live.Children.Add(clock);
        dashboardRibbon = new ReplayRibbon();
        live.Children.Add(dashboardRibbon);
        dashboardLive = live;
        layout.Children.Add(live);

        var idle = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        dashboardHeadline = T("", 18, "Fg1", true);
        dashboardHeadline.TextWrapping = TextWrapping.Wrap;
        idle.Children.Add(dashboardHeadline);
        dashboardHint = T("", 12, "Fg2");
        dashboardHint.TextWrapping = TextWrapping.Wrap;
        dashboardHint.Margin = new Thickness(0, 4, 0, 0);
        idle.Children.Add(dashboardHint);
        dashboardIdle = idle;
        layout.Children.Add(idle);

        // Full recording replaces the replay clock: it is writing a file, not holding a buffer to clip from.
        var recording = new StackPanel { Margin = new Thickness(0, 2, 0, 0), Visibility = Visibility.Collapsed };
        dashboardElapsed = T("", 40, "Err", true);
        Res(dashboardElapsed, TextBlock.FontFamilyProperty, "DisplayFont");
        System.Windows.Documents.Typography.SetNumeralAlignment(dashboardElapsed, FontNumeralAlignment.Tabular);
        dashboardElapsed.LineHeight = 46;
        dashboardElapsed.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        Auto(dashboardElapsed, "DashboardRecordElapsed", "Recording time");
        recording.Children.Add(dashboardElapsed);
        dashboardStillClips = T("", 12, "Fg2");
        dashboardStillClips.TextWrapping = TextWrapping.Wrap;
        recording.Children.Add(dashboardStillClips);
        dashboardRecording = recording;
        layout.Children.Add(recording);

        // The same status control as the title bar, so the details popover, keyboard and automation behave identically.
        dashboardStatus = new NativeCaptureStatus { CornerRadius = new CornerRadius(7), Padding = new Thickness(6, 0, 4, 0),
            Margin = new Thickness(-6, 6, -4, 6), Height = 28, Background = System.Windows.Media.Brushes.Transparent };
        AutomationProperties.SetAutomationId(dashboardStatus, "ReplayDashboardStatus");
        dashboardStatus.SetResourceDescription("Show recording details and the live snapshot");
        Res(dashboardStatus, FocusVisualStyleProperty, "FocusRing");
        dashboardStatus.MouseEnter += (_, _) => Res(dashboardStatus, Border.BackgroundProperty, "Raised");
        dashboardStatus.MouseLeave += (_, _) => dashboardStatus.Background = System.Windows.Media.Brushes.Transparent;
        dashboardStatus.ToolTipOpening += (_, e) => { if (recordingPreview?.IsOpen == true) e.Handled = true; };
        var scopeRow = new DockPanel();
        var eye = Glyph("eye", 14);
        DockPanel.SetDock(eye, Dock.Right);
        scopeRow.Children.Add(eye);
        dashboardScope = T("", 12, "Fg2");
        scopeRow.Children.Add(dashboardScope);
        dashboardStatus.Child = scopeRow;
        layout.Children.Add(dashboardStatus);

        var failure = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        dashboardRetry = Btn("Try again", async () => await SaveRecordingAsync(), null, "SmallTextActionButton", 26, "DashboardRetrySave");
        DockPanel.SetDock(dashboardRetry, Dock.Right);
        failure.Children.Add(dashboardRetry);
        var failed = T("Clip was not saved", 12, "Err", true);
        failure.Children.Add(failed);
        dashboardFailure = failure;
        layout.Children.Add(failure);

        dashboardFix = Btn("Turn on instant replay", RunDashboardFix, null, "PrimaryButton", 36, "DashboardFixReplay");
        layout.Children.Add(Wide(dashboardFix));

        dashboardDesktop = Btn("Clip the desktop", RunDesktopOffer, null, "PrimaryButton", 36, "DashboardDesktopClip");
        dashboardDesktop.Visibility = Visibility.Collapsed;
        layout.Children.Add(Wide(dashboardDesktop));
        dashboardDesktopNote = T("", 12, "Fg2");
        dashboardDesktopNote.TextWrapping = TextWrapping.Wrap;
        dashboardDesktopNote.Margin = new Thickness(0, 4, 0, 8);
        dashboardDesktopNote.Visibility = Visibility.Collapsed;
        Auto(dashboardDesktopNote, "DashboardDesktopNote", "Desktop clipping status");
        layout.Children.Add(dashboardDesktopNote);

        dashboardSave = Btn("Save clip", async () => await SaveRecordingAsync(), "save", "PrimaryButton", 36, "DashboardSaveClip");
        dashboardKeycap = new Border();
        Res(dashboardKeycap, StyleProperty, "ShellKeycap");
        dashboardShortcut = new TextBlock();
        Res(dashboardShortcut, StyleProperty, "ShellKeycapText");
        dashboardKeycap.Child = dashboardShortcut;
        Append((StackPanel)dashboardSave.Content, dashboardKeycap, 8);
        layout.Children.Add(Wide(dashboardSave));

        dashboardRecord = Btn(RecordingText.Get("recording.action.start.name"), () => App.Host?.ToggleFullRecording(), null,
            "StandardButton", 32, "DashboardRecordToggle");
        layout.Children.Add(Wide(dashboardRecord, 6));
        dashboardRecordLabel = T("", 12, "Fg2");
        dashboardRecordLabel.TextWrapping = TextWrapping.Wrap;
        dashboardRecordLabel.Margin = new Thickness(0, 6, 0, 0);
        layout.Children.Add(dashboardRecordLabel);
        dashboardResources = T("", 11, "Fg3");
        dashboardResources.Margin = new Thickness(0, 8, 0, 0);
        layout.Children.Add(dashboardResources);
        ReplayDashboardHost.Child = layout;
        // The pulse only runs while its dot can be seen.
        dashboardDot.IsVisibleChanged += (_, _) => ApplyRecordingLook();
        StateChanged += (_, _) => ApplyRecordingLook();

        static Button Wide(Button button, double before = 0)
        {
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Margin = new Thickness(0, before, 0, 0);
            ToolTipService.SetShowOnDisabled(button, true);
            return button;
        }
    }

    private async void RunDashboardFix()
    {
        if (closed || dashboardView is not { FixEnabled: true } view) return;
        dashboardFix!.IsEnabled = false;
        try
        {
            if (!await PerformReplayPopoverActionAsync(view.Fix) && !closed)
                Notify("Could not change instant replay. Check Recording settings and try again.");
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Capture, "Replay dashboard command rejected", ex);
            if (!closed) Notify("Recording request failed. Review settings.");
        }
        finally { if (!closed) { dashboardFix.IsEnabled = dashboardView?.FixEnabled == true; UpdateCaptureChrome(); } }
    }

    private void UpdateReplayDashboard(bool on, ReplayChrome chrome, ReplayFacts facts, string description, object? saveToolTip)
    {
        if (dashboardStatus == null) return;
        var settings = AppSettings.Current;
        // Endpoint routing names its own inputs, so the single microphone switch says nothing about it.
        var view = PresentReplayDashboard(on, chrome, facts, replayPopoverSnapshot, settings.UseAudioEndpoints ? null : settings.RecordMic);
        dashboardStatus.UpdateDescription(description);
        dashboardStatus.SetPreviewAction(LiveRecorderAllowed ? ToggleRecordingPreview : null);
        string shortcut = App.Host?.ActiveSaveShortcut?.ToString() ?? "";
        dashboardShortcut!.Text = shortcut;
        dashboardKeycap!.Visibility = Shown(shortcut.Length > 0 && shortcut.Length <= (dense ? 10 : 14)); // a longer one stays in the tooltip
        dashboardSave!.ToolTip = dashboardRetry!.ToolTip = chrome.CanSave && shortcut.Length > 0 ? $"{saveToolTip} ({shortcut})" : saveToolTip;
        dashboardResources!.Text = liveResourceLabel?.Text ?? "";
        dashboardResources.Visibility = Shown(width >= 1500 && LiveRecorderAllowed);
        ApplyReplayDashboard(view);
        RefreshDesktopOffer(on);
    }

    internal static DesktopOfferView? PresentDesktopOffer(bool on, bool replayLive, ManualDesktopStatus? status)
    {
        if (!on || status == null || status.Availability == ManualDesktopAvailability.HostUnavailable) return null;
        if (status.Requested && status.CanStop)
            return new(DesktopOfferAction.Stop, "Stop clipping desktop", !status.Running ? status.Reason ?? "Waiting for the display."
                : status.ReplayReady ? "Clipping your desktop." : "Desktop replay is filling.");
        if (replayLive) return null; // a game or app is already being clipped
        if (status.CanStart)
            return new(DesktopOfferAction.Start, "Clip the desktop",
                $"Keeps a replay of {status.DefaultDisplayLabel ?? "your display"}. Nothing is saved until you save a clip.");
        // One click turns desktop recording on and starts it. A display that still needs
        // permission then shows up as the next offer.
        if (status.Availability == ManualDesktopAvailability.DesktopDisabled)
            return new(DesktopOfferAction.Enable, "Clip the desktop",
                "Turns on desktop recording and keeps a replay of your screen. Nothing is saved until you save a clip.");
        string reason = status.Reason ?? "Desktop clipping is unavailable.";
        return status.Availability == ManualDesktopAvailability.EngineUnavailable
            ? new(DesktopOfferAction.None, "", reason)
            : new(DesktopOfferAction.Settings, "Desktop capture settings", reason);
    }

    // Read on the existing capture tick, only while the offer could be shown. The read is never a command.
    private async void RefreshDesktopOffer(bool on)
    {
        bool wanted = on && LiveRecorderAllowed && DashboardVisible && App.Host != null &&
            (dashboardView?.SourceLive != true || desktopStatus?.Requested == true ||
             Recorder.Instance.State.Mode == RecordingMode.ManualDesktop);
        if (!wanted) { ApplyDesktopOffer(false, null); return; }
        ApplyDesktopOffer(true, desktopStatus);
        if (desktopReading || desktopChanging || Environment.TickCount64 - desktopReadAt < 2000) return;
        desktopReading = true;
        desktopReadAt = Environment.TickCount64;
        try
        {
            var status = await App.Host!.ReadManualDesktopStatusAsync();
            if (!closed) ApplyDesktopOffer(AppSettings.Current.RecordingEnabled, desktopStatus = status);
        }
        catch (Exception ex) { Log.Failure(DiagnosticCategory.Capture, "Could not read desktop capture status", ex); }
        finally { desktopReading = false; }
    }

    internal void ApplyDesktopOffer(bool on, ManualDesktopStatus? status)
    {
        if (dashboardDesktop == null) return;
        var offer = PresentDesktopOffer(on, dashboardView?.SourceLive == true, status);
        if (offer?.Action != desktopOffer?.Action) desktopFailure = null;
        desktopOffer = offer;
        dashboardDesktop.Visibility = Shown(offer is { Action: not DesktopOfferAction.None });
        dashboardDesktopNote!.Visibility = Shown(offer != null);
        if (offer == null) return;
        dashboardDesktopNote.Text = desktopFailure ?? offer.Note;
        dashboardDesktop.IsEnabled = !desktopChanging;
        Res(dashboardDesktop, StyleProperty, offer.Action is DesktopOfferAction.Start or DesktopOfferAction.Enable ? "PrimaryButton" : "StandardButton");
        ((StackPanel)dashboardDesktop.Content).Children.OfType<TextBlock>().Single().Text = offer.Label;
        AutomationProperties.SetName(dashboardDesktop, offer.Label);
    }

    private async void RunDesktopOffer()
    {
        if (closed || desktopChanging || desktopOffer is not { } offer) return;
        if (offer.Action == DesktopOfferAction.Settings) { OpenPopoverSettings("capture"); return; }
        if (App.Host is not { } host) return;
        desktopChanging = true;
        desktopFailure = null;
        dashboardDesktop!.IsEnabled = false;
        try
        {
            bool done;
            if (offer.Action == DesktopOfferAction.Enable)
                done = await host.RequestDesktopCaptureEnabledAsync(true) &&
                    (!(await host.ReadManualDesktopStatusAsync()).CanStart || await host.RequestManualDesktopAsync(true));
            else done = await host.RequestManualDesktopAsync(offer.Action == DesktopOfferAction.Start);
            if (!done)
                desktopFailure = "Desktop clipping could not be changed. Check Desktop capture settings.";
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Capture, "Desktop capture request rejected", ex);
            desktopFailure = "Desktop clipping request failed.";
        }
        finally
        {
            desktopChanging = false;
            desktopReadAt = 0;
            if (!closed)
            {
                dashboardDesktop.IsEnabled = true;
                if (desktopFailure != null) dashboardDesktopNote!.Text = desktopFailure;
                UpdateCaptureChrome();
            }
        }
    }

    // Recording has its own heading, colour, clock and pulse, laid over whatever replay is doing underneath.
    private void ApplyRecordingLook()
    {
        if (dashboardStatus == null || dashboardView is not { } view) return;
        var record = dashboardRecordView;
        bool active = record?.Elapsed != null;
        dashboardHeading!.Text = !active ? view.Heading : record!.Mark switch
        {
            FullRecordingMark.Starting => "Starting recording",
            FullRecordingMark.Finishing => "Finishing recording",
            FullRecordingMark.Stalled => "Recording stalled",
            _ => "Recording",
        };
        Res(dashboardDot!, Shape.FillProperty, !active ? view.Ink : record!.Mark == FullRecordingMark.Stalled ? "Warn" : "Err");
        dashboardRecording!.Visibility = Shown(active);
        dashboardLive!.Visibility = Shown(!active && view.Time != null);
        dashboardIdle!.Visibility = Shown(!active && view.Time == null);
        if (active)
        {
            dashboardElapsed!.Text = record!.Elapsed;
            dashboardStillClips!.Text = view.CanSave
                ? view.Time != null ? $"You can still clip: {view.Time} of replay ready." : "You can still save a clip."
                : "No replay to clip right now.";
        }
        bool pulse = active && record!.Mark == FullRecordingMark.Live && dashboardDot!.IsVisible &&
            WindowState != WindowState.Minimized && !LayoutMotion.ReducedMotion;
        if (pulse == dashboardPulsing) return;
        dashboardPulsing = pulse;
        DoubleAnimation? animation = null;
        if (pulse)
        {
            animation = new DoubleAnimation(1, .2, TimeSpan.FromSeconds(.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
            Timeline.SetDesiredFrameRate(animation, 20);
        }
        dashboardDot!.BeginAnimation(OpacityProperty, animation);
    }

    internal void ApplyReplayDashboard(ReplayDashboardView view)
    {
        if (dashboardStatus == null || dashboardView == view) return;
        dashboardView = view;
        Res(dashboardDot!, Shape.FillProperty, view.Ink);
        dashboardHeading!.Text = view.Heading;
        dashboardTime!.Text = view.Time ?? "";
        dashboardCaption!.Text = view.Caption;
        dashboardRibbon!.Fill = view.Fill;
        dashboardScope!.Text = view.Scope;
        dashboardHeadline!.Text = view.Headline;
        dashboardHint!.Text = view.Hint;
        dashboardFailure!.Visibility = Shown(view.SaveFailed);
        dashboardRetry!.IsEnabled = dashboardSave!.IsEnabled = view.CanSave;
        bool fix = view.Fix != ReplayPopoverAction.None;
        dashboardFix!.Visibility = Shown(fix);
        dashboardSave.Visibility = Shown(!fix);
        dashboardFix.IsEnabled = view.FixEnabled;
        if (fix)
        {
            ((StackPanel)dashboardFix.Content).Children.OfType<TextBlock>().Single().Text = view.FixLabel;
            AutomationProperties.SetName(dashboardFix, view.FixLabel);
        }
        ApplyRecordingLook();
    }

    private static Visibility Shown(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    // Called with the same presentation the title lane shows, so the two can never disagree about a recording.
    private void UpdateDashboardRecord(FullRecordingPresentation view)
    {
        if (dashboardRecord == null || recordButton == null) return;
        string action = RecordingText.Get(view.CanStop ? "recording.action.stop.name" : "recording.action.start.name");
        ((StackPanel)dashboardRecord.Content).Children.OfType<TextBlock>().Single().Text = action;
        AutomationProperties.SetName(dashboardRecord, action);
        dashboardRecord.IsEnabled = view.CanStart || view.CanStop;
        dashboardRecord.ToolTip = view.Detail ?? action;
        if (view.CanStop) Res(dashboardRecord, Control.BorderBrushProperty, "Err");
        else dashboardRecord.ClearValue(Control.BorderBrushProperty);
        dashboardRecordLabel!.Text = view.Label;
        dashboardRecordLabel.ToolTip = view.Detail;
        Res(dashboardRecordLabel, TextBlock.ForegroundProperty, view.Mark == FullRecordingMark.Live ? "Fg2" : RecordInkKey(view.Ink));
        // The large clock already says it while recording; the line stays for the size.
        dashboardRecordLabel.Visibility = Shown(view.Mark != FullRecordingMark.Hollow);
        dashboardRecordView = view;
        ApplyRecordingLook();
    }

    private void ShowDashboardRecord(bool available)
    {
        if (dashboardRecord == null) return;
        dashboardRecord.Visibility = Shown(available);
        if (available) return;
        dashboardRecordLabel!.Visibility = Visibility.Collapsed;
        dashboardRecordView = null;
        ApplyRecordingLook();
    }

    /// <summary>Moves the live status between the dashboard and the title bar after navigation, a viewport change or the
    /// recorder becoming available.</summary>
    private void UpdateLiveStatusSurface()
    {
        if (capturePill == null || captureSave == null || dashboardStatus == null) return;
        ReplayDashboardHost.Visibility = Shown(IsGallery && !JobsPageOpen);
        dashboardTime!.FontSize = dashboardElapsed!.FontSize = height <= 760 ? 34 : 40;
        ShowTitleStatus();
        bool title = TitleStatusVisible;
        // Only the surface on screen announces changes.
        AutomationProperties.SetLiveSetting(capturePill, title ? AutomationLiveSetting.Polite : AutomationLiveSetting.Off);
        AutomationProperties.SetLiveSetting(dashboardStatus, title ? AutomationLiveSetting.Off : AutomationLiveSetting.Polite);
        // Setup hides both surfaces; a suspended preview waits for the one it was opened from.
        var anchor = title ? capturePill : dashboardStatus;
        if (page == "Setup" || ReferenceEquals(liveStatusAnchor, anchor)) return;
        liveStatusAnchor = anchor;
        UpdateRecordLane();
        RetargetRecordingPreview();
    }

    private void ShowTitleStatus() => capturePill!.Visibility = captureSave!.Visibility = Shown(TitleStatusVisible);

    // The popover is bound to one anchor for life. A pinned preview follows the live status to its new surface; an
    // unpinned one closes with the control that opened it.
    private void RetargetRecordingPreview()
    {
        if (recordingPreview is not { IsDisposed: false } preview) return;
        repinRecordingPreview = preview.IsPinned;
        RetireRecordingPreview();
        if (repinRecordingPreview) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(RestorePinnedPreview));
    }

    private void RestorePinnedPreview()
    {
        // Navigation or an inactive window can hold this back; the recorder tick tries again.
        if (!repinRecordingPreview || closed || transition || modalDepth > 0 || !IsActive) return;
        ShowRecordingPreview(toggle: false);
        if (recordingPreview is not { IsOpen: true } preview) return;
        repinRecordingPreview = false;
        if (LogicalDescendants(preview.PresentationRoot).OfType<ToggleButton>()
            .FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == "PinRecordingPreview") is { IsEnabled: true } pin)
            pin.IsChecked = true;
    }

    private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var nested in LogicalDescendants(child)) yield return nested;
        }
    }
}

/// <summary>The held replay as a strip: now is the right edge, and the fill reaches back as far as a save would.</summary>
internal sealed class ReplayRibbon : Grid
{
    private readonly ColumnDefinition empty = new(), held = new();
    private readonly Border paint;

    internal ReplayRibbon()
    {
        Height = 9;
        IsHitTestVisible = false;
        ColumnDefinitions.Add(empty);
        ColumnDefinitions.Add(held);
        var track = new Border { CornerRadius = new CornerRadius(4.5) };
        track.SetResourceReference(Border.BackgroundProperty, "Raised2");
        SetColumnSpan(track, 2);
        Children.Add(track);
        var now = new Border { Width = 2, HorizontalAlignment = HorizontalAlignment.Right };
        now.SetResourceReference(Border.BackgroundProperty, "Fg1");
        paint = new Border { CornerRadius = new CornerRadius(4.5, 0, 0, 4.5), Child = now };
        paint.SetResourceReference(Border.BackgroundProperty, "Accent");
        SetColumn(paint, 1);
        Children.Add(paint);
        var marks = new UniformGrid { Rows = 1, Columns = 6 };
        for (int i = 0; i < 5; i++)
        {
            var mark = new Border { BorderThickness = new Thickness(0, 0, 1, 0) };
            mark.SetResourceReference(Border.BorderBrushProperty, "Side"); // gaps in the panel colour stay visible over the accent
            marks.Children.Add(mark);
        }
        SetColumnSpan(marks, 2);
        Children.Add(marks);
        Fill = 0;
    }

    internal double Fill
    {
        get => held.Width.Value;
        set
        {
            double fill = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
            held.Width = new GridLength(fill, GridUnitType.Star);
            empty.Width = new GridLength(1 - fill, GridUnitType.Star);
            paint.Visibility = fill > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
