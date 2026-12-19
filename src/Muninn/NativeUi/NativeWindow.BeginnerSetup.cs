using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Muninn.Recording;
using Muninn.Shell;

namespace Muninn.NativeUi;

/// <summary>What the first-clip guide can truthfully say about recording right now.</summary>
internal enum FirstClipReadiness { Off, NeedsTarget, DisplayNotAllowed, Filling, Ready, ShortcutMissing, Failed }

/// <summary>
/// The only host operations the first-clip guide uses. Production binds them to the admitted <see cref="AppHost"/>;
/// offscreen tests bind synthetic ones, so no test can reach a real recorder, display grant or shortcut.
/// </summary>
internal sealed record FirstClipHost(
    Func<bool> Admitted,
    Func<Hotkey> SuggestShortcut,
    Func<Hotkey?> RegisteredShortcut,
    Func<RecorderState> State,
    Func<IReadOnlyList<MonitorInfo>> Displays,
    Func<string, Hotkey, FirstClipDisplay, CancellationToken, Task<BeginnerSetupResult>> Arm,
    Func<Task<bool>> TurnOnKept)
{
    internal static FirstClipHost From(AppHost host) => new(
        () => NativeWindow.LiveRecorderAllowed && ReferenceEquals(App.Host, host),
        host.SuggestBeginnerShortcut,
        () => host.ActiveSaveShortcut,
        () => Recorder.Instance.State,
        Monitors.List,
        host.RequestBeginnerSetupAsync,
        () => host.RequestRecordingEnabledAsync(true));
}

public partial class NativeWindow
{
    internal void OpenBeginnerSetup() => OpenGuide(GuideDestination.SetupReview);

    internal static bool BeginnerCanSave(RecorderState state, Hotkey? shortcut) =>
        ReadinessOf(true, state, shortcut) == FirstClipReadiness.Ready;

    /// <summary>
    /// Ready only when the recorder is running with a valid ready epoch, no error, and a shortcut Windows actually
    /// registered. Everything else is reported as what it is, never as ready.
    /// </summary>
    internal static FirstClipReadiness ReadinessOf(bool enabled, RecorderState state, Hotkey? registeredShortcut)
    {
        if (!enabled) return FirstClipReadiness.Off;
        if (state.Error != null || state.Mode == RecordingMode.Unavailable) return FirstClipReadiness.Failed;
        if (!state.Running) return state.DisplayDenied ? FirstClipReadiness.DisplayNotAllowed : FirstClipReadiness.NeedsTarget;
        if (!state.ReadyEpoch.HasValue || state.Mode == RecordingMode.Recovering) return FirstClipReadiness.Filling;
        return registeredShortcut is { IsEmpty: false } ? FirstClipReadiness.Ready : FirstClipReadiness.ShortcutMissing;
    }

    private static string ReplayLengthText(int seconds) =>
        seconds % 60 == 0 ? GuideText.Plural("guide.replay.minutes", seconds / 60) : GuideText.Plural("guide.replay.seconds", seconds);

    private static string QualityText(RecordingQualityPreferences quality) =>
        quality == FirstClipGuideState.Factory ? GuideText.Get("guide.records.quality.recommended") :
        quality.Resolution <= 0 ? GuideText.Format("guide.records.quality.native", quality.Fps) :
        GuideText.Format("guide.records.quality.custom", quality.Resolution, quality.Fps);

    private static string StepTitleKey(FirstClipGuideStep step) => step switch
    {
        FirstClipGuideStep.Records => "guide.records.title",
        FirstClipGuideStep.Capture => "guide.capture.title",
        FirstClipGuideStep.Sound => "guide.sound.title",
        FirstClipGuideStep.Shortcut => "guide.shortcut.title",
        _ => "guide.check.title",
    };

    private static string TagKey(GuideSeverity severity) => severity switch
    {
        GuideSeverity.Ready => "guide.tag.ready",
        GuideSeverity.Warning => "guide.tag.warning",
        GuideSeverity.Blocking => "guide.tag.blocking",
        _ => "guide.tag.info",
    };

    private ScrollViewer BuildBeginnerSetup(FirstClipHost? port = null)
    {
        var settings = AppSettings.Current;
        var host = port ?? FirstClipHost.From(App.Host!);
        var body = new StackPanel();
        var scroll = GuideSurface(body, "BeginnerSetup", GuideText.Get("guide.setup.name"));
        var status = new GuideStatus("BeginnerSetupStatus");
        Hotkey shortcut = host.SuggestShortcut();
        string folderText = settings.ClipsFolder;
        FirstClipDisplay? chosen = null;
        FirstClipDisplay[] displays = FirstClipDisplay.List(host.Displays());
        FirstClipGuideStep step = FirstClipGuideState.Step(settings.FirstClipGuideStep);
        BeginnerSetupResult? outcome = null;
        CancellationTokenSource? checking = null;
        FirstClipReadiness? shownReadiness = null;
        bool listening = false, detached = false;
        Button? primary = null;
        TextBlock? shortcutText = null;

        // A refresh never keeps a display that changed; the person must choose again.
        void ReloadDisplays()
        {
            displays = FirstClipDisplay.List(host.Displays());
            if (chosen != null) chosen = displays.FirstOrDefault(chosen.Matches);
        }

        void Move(FirstClipGuideStep next)
        {
            outcome = null;
            listening = false;
            step = next;
            bool saved = NativeSettingCommit.Change(() => settings.FirstClipGuideStep, v => settings.FirstClipGuideStep = v, (int)next);
            Render(focus: true);
            if (!saved) status.Show(GuideText.Get("guide.progress.not-saved"), GuideSeverity.Warning);
        }

        void Header(string titleKey, string? stepLine)
        {
            var top = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 4) };
            var close = GuideButton(GuideText.Get("guide.action.save-close"), "BeginnerSetupClose", LeaveGuide, "GhostButton",
                GuideText.Get("guide.action.save-close.help"));
            DockPanel.SetDock(close, Dock.Right);
            top.Children.Add(close);
            top.Children.Add(GuideLine(stepLine ?? GuideText.Get("guide.setup.track"), 12, "Fg3"));
            body.Children.Add(top);
            body.Children.Add(GuideHeading(GuideText.Get(titleKey), 1, 24));
        }

        Panel Actions()
        {
            var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            body.Children.Add(actions);
            return actions;
        }

        Button Primary(Panel actions, string text, string id, Action run, string? help = null)
        {
            var button = GuideButton(text, id, run, "PrimaryButton", help);
            button.IsDefault = true;
            actions.Children.Add(button);
            primary = button;
            return button;
        }

        void Row(GuideSeverity severity, string text)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 6) };
            row.Children.Add(GuideTag(severity));
            var line = GuideLine(text, 14, "Fg1");
            line.Margin = new Thickness(0);
            AutomationProperties.SetName(line, GuideText.Format("guide.status.announce", GuideText.Get(TagKey(severity)), text));
            row.Children.Add(line);
            body.Children.Add(row);
        }

        void FolderField()
        {
            body.Children.Add(GuideHeading(GuideText.Get("guide.records.folder"), 2, 16));
            var folder = new TextBox { Text = folderText, MinHeight = 34, Margin = new Thickness(0, 0, 8, 8),
                VerticalContentAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
            Res(folder, FocusVisualStyleProperty, "SetupFocusRing");
            Auto(folder, "BeginnerSetupFolder", GuideText.Get("guide.records.folder"));
            AutomationProperties.SetHelpText(folder, GuideText.Get("guide.records.folder.help"));
            folder.TextChanged += (_, _) => folderText = folder.Text;
            // Enter in a text field never runs the primary action.
            folder.GotKeyboardFocus += (_, _) => { if (primary != null) primary.IsDefault = false; };
            folder.LostKeyboardFocus += (_, _) => { if (primary != null) primary.IsDefault = true; };
            var browse = GuideButton(GuideText.Get("guide.records.browse"), "BeginnerSetupBrowse", () =>
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog { Title = GuideText.Get("guide.records.browse.title") };
                if (Directory.Exists(folder.Text)) dialog.InitialDirectory = folder.Text;
                if (dialog.ShowDialog(this) == true) folder.Text = dialog.FolderName;
                folder.Focus();
            });
            var line = new DockPanel();
            DockPanel.SetDock(browse, Dock.Right);
            line.Children.Add(browse);
            line.Children.Add(folder);
            body.Children.Add(line);
        }

        void DisplayChoices(bool automatic)
        {
            body.Children.Add(GuideHeading(GuideText.Get("guide.capture.displays"), 2, 16));
            if (displays.Length == 0)
                Row(GuideSeverity.Warning, GuideText.Get("guide.capture.none-connected"));
            var group = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
            AutomationProperties.SetName(group, GuideText.Get("guide.capture.displays"));
            foreach (var display in displays)
            {
                string label = GuideText.Format("guide.capture.allow", display.Monitor.Label);
                var option = new RadioButton
                {
                    Content = GuideLine(label, 14, "Fg1"),
                    GroupName = "FirstClipDisplay", MinHeight = 32, Margin = new Thickness(0, 0, 0, 4),
                    VerticalContentAlignment = VerticalAlignment.Center, IsChecked = chosen != null && chosen.Matches(display),
                };
                Res(option, FocusVisualStyleProperty, "SetupFocusRing");
                Auto(option, "BeginnerSetupDisplay." + display.Device.Replace(@"\\.\", ""), label);
                option.Checked += (_, _) =>
                {
                    if (chosen != null && chosen.Matches(display)) return;
                    chosen = display;
                    outcome = null;
                    // The automatic summary names the chosen display on its primary button.
                    if (automatic) Render(focus: false, keepId: AutomationProperties.GetAutomationId(option));
                };
                group.Children.Add(option);
            }
            body.Children.Add(group);
            body.Children.Add(GuideLine(GuideText.Get("guide.capture.privacy")));
            var tools = new WrapPanel();
            tools.Children.Add(GuideButton(GuideText.Get("guide.capture.refresh"), "BeginnerSetupRefreshDisplays", () =>
            {
                ReloadDisplays();
                Render(focus: false, keepId: "BeginnerSetupRefreshDisplays");
                status.Show(GuideText.Plural("guide.capture.refreshed", displays.Length));
            }));
            body.Children.Add(tools);
        }

        void BorderNote()
        {
            // The Windows border consent lives in Settings and its one-time offer; the guide only points there.
            body.Children.Add(GuideLine(GuideText.Get("guide.capture.border")));
            var link = new WrapPanel();
            link.Children.Add(GuideButton(GuideText.Get("guide.capture.border.open"), "BeginnerSetupBorderSettings",
                () => OpenGuideSetting("recording.capture.border", "capture"), "GhostButton"));
            body.Children.Add(link);
        }

        void SoundRows()
        {
            Row(GuideSeverity.Info, settings.UseAudioEndpoints && settings.EndpointTracks.Count > 0
                ? GuideText.Get("guide.summary.sound.kept") : GuideText.Get("guide.summary.sound.video-only"));
            Row(settings.RecordMic ? GuideSeverity.Warning : GuideSeverity.Info,
                GuideText.Get(settings.RecordMic ? "guide.summary.mic.on" : "guide.summary.mic.off"));
        }

        void Summary()
        {
            Row(GuideSeverity.Info, GuideText.Format("guide.summary.replay", ReplayLengthText(settings.BufferSeconds)));
            Row(GuideSeverity.Info, GuideText.Format("guide.summary.video", QualityText(RecordingQualityPreferences.Read(settings))));
            SoundRows();
            Row(GuideSeverity.Info, GuideText.Format("guide.summary.shortcut", shortcut));
            Row(GuideSeverity.Info, GuideText.Format("guide.summary.folder", folderText));
        }

        void ShortcutField()
        {
            var keys = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
            shortcutText = GuideLine(GuideText.Format("guide.shortcut.current", shortcut), 16, "Fg1");
            shortcutText.Margin = new Thickness(0, 6, 12, 6);
            keys.Children.Add(shortcutText);
            var change = GuideButton(GuideText.Get("guide.shortcut.change"), "BeginnerSetupChangeShortcut", () =>
            {
                listening = true;
                status.Show(GuideText.Get("guide.shortcut.listening"));
            }, help: GuideText.Get("guide.shortcut.change.help"));
            change.Tag = "NativeHotkeyCapture";
            change.LostKeyboardFocus += (_, _) => listening = false;
            change.PreviewKeyDown += (_, e) =>
            {
                if (!listening) return;
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key == Key.Tab) return;
                e.Handled = true;
                if (key == Key.Escape)
                {
                    listening = false;
                    status.Show(GuideText.Format("guide.shortcut.kept", shortcut));
                    return;
                }
                if (e.IsRepeat || Hotkey.IsModifierKey(key)) return;
                var candidate = Hotkey.FromWpf(Keyboard.Modifiers, key);
                if (RecordingHotkeys.Validate(candidate) != HotkeyRegistration.Registered)
                {
                    status.Show(GuideText.Format("guide.shortcut.reserved", candidate, shortcut), GuideSeverity.Warning);
                    return;
                }
                shortcut = candidate;
                listening = false;
                outcome = null;
                if (shortcutText != null) shortcutText.Text = GuideText.Format("guide.shortcut.current", shortcut);
                status.Show(GuideText.Format("guide.shortcut.chosen", shortcut));
            };
            keys.Children.Add(change);
            body.Children.Add(keys);
            body.Children.Add(GuideLine(GuideText.Get("guide.shortcut.note")));
        }

        void ShowOutcome()
        {
            if (outcome is not { Accepted: false } failure) return;
            status.Show(failure.Recovery == BeginnerSetupRecovery.Display
                ? GuideText.Get("guide.check.display-changed")
                : failure.Message ?? GuideText.Get("guide.check.failed"), GuideSeverity.Blocking);
        }

        void TurnOn(Panel actions, bool automatic)
        {
            // Automatic setup with exactly one display names it on the button: one explicit, named grant.
            FirstClipDisplay? target = chosen ?? (automatic && displays.Length == 1 ? displays[0] : null);
            string text = target == null ? GuideText.Get("guide.check.turn-on")
                : GuideText.Format("guide.check.turn-on.display", target.Monitor.Label);
            var button = Primary(actions, text, "BeginnerSetupSubmit", () => _ = ArmAsync(target),
                GuideText.Get(target == null ? "guide.check.needs-display" : "guide.check.turn-on.help"));
            button.IsEnabled = target != null;
        }

        void RenderWelcome()
        {
            Header("guide.welcome.title", null);
            body.Children.Add(GuideLine(GuideText.Get("guide.welcome.intro")));
            body.Children.Add(status.Root);
            status.Show(GuideText.Get("guide.welcome.off"));
            body.Children.Add(GuideHeading(GuideText.Get("guide.welcome.clip.title"), 2, 18));
            body.Children.Add(GuideLine(GuideText.Get("guide.welcome.clip.body")));
            var clip = Actions();
            Primary(clip, GuideText.Get("guide.welcome.review"), "BeginnerSetupReview", () => Move(FirstClipGuideStep.Records),
                GuideText.Get("guide.welcome.review.help"));
            clip.Children.Add(GuideButton(GuideText.Get("guide.welcome.automatic"), "BeginnerSetupSkip",
                () => Move(FirstClipGuideStep.Automatic), help: GuideText.Get("guide.welcome.automatic.help")));
            body.Children.Add(GuideHeading(GuideText.Get("guide.welcome.explore.title"), 2, 18));
            body.Children.Add(GuideLine(GuideText.Get("guide.welcome.explore.body")));
            var explore = Actions();
            bool started = settings.ExploreStopsSeen != 0;
            explore.Children.Add(GuideButton(GuideText.Get(started ? "guide.welcome.explore.resume" : "guide.welcome.explore.start"),
                "BeginnerSetupExplore", () => OpenGuide(GuideDestination.ExploreFeatures)));
            explore.Children.Add(GuideButton(GuideText.Get("guide.welcome.later"), "BeginnerSetupLater", () =>
            {
                // Not now only stops the guide opening by itself; it stays in Settings and nothing else changes.
                NativeSettingCommit.Change(() => settings.FirstClipGuideDeferred, v => settings.FirstClipGuideDeferred = v, true);
                LeaveGuide();
            }, "GhostButton", GuideText.Get("guide.welcome.later.help")));
        }

        void RenderReview()
        {
            Header(StepTitleKey(step), GuideText.Format(step == FirstClipGuideStep.Sound ? "guide.step.optional" : "guide.step",
                (int)step, FirstClipGuideState.ReviewSteps));
            switch (step)
            {
                case FirstClipGuideStep.Records:
                    body.Children.Add(GuideLine(GuideText.Get("guide.records.goal")));
                    Row(GuideSeverity.Info, GuideText.Format("guide.summary.replay", ReplayLengthText(settings.BufferSeconds)));
                    Row(GuideSeverity.Info, GuideText.Format("guide.summary.video", QualityText(RecordingQualityPreferences.Read(settings))));
                    var replay = new WrapPanel();
                    replay.Children.Add(GuideButton(GuideText.Get("guide.records.change"), "BeginnerSetupReplaySettings",
                        () => OpenGuideSetting("recording.replay", "recording"), "GhostButton"));
                    body.Children.Add(replay);
                    FolderField();
                    body.Children.Add(GuideLine(GuideText.Get("guide.records.never")));
                    break;
                case FirstClipGuideStep.Capture:
                    body.Children.Add(GuideLine(GuideText.Get("guide.capture.goal")));
                    DisplayChoices(automatic: false);
                    BorderNote();
                    body.Children.Add(GuideLine(GuideText.Get("guide.capture.continue-without")));
                    break;
                case FirstClipGuideStep.Sound:
                    body.Children.Add(GuideLine(GuideText.Get("guide.sound.goal")));
                    SoundRows();
                    body.Children.Add(GuideLine(GuideText.Get("guide.sound.windows")));
                    var audio = new WrapPanel();
                    audio.Children.Add(GuideButton(GuideText.Get("guide.sound.open"), "BeginnerSetupAudioSettings",
                        () => OpenGuideSetting("recording.audio", "audio"), "GhostButton"));
                    body.Children.Add(audio);
                    break;
                case FirstClipGuideStep.Shortcut:
                    body.Children.Add(GuideLine(GuideText.Get("guide.shortcut.goal")));
                    ShortcutField();
                    break;
                default:
                    body.Children.Add(GuideLine(GuideText.Get("guide.check.goal")));
                    if (chosen != null) Row(GuideSeverity.Ready, GuideText.Format("guide.summary.display", chosen.Monitor.Label));
                    else Row(GuideSeverity.Blocking, GuideText.Get("guide.summary.display.none"));
                    Summary();
                    break;
            }
            body.Children.Add(status.Root);
            ShowOutcome();
            var actions = Actions();
            var previous = step > FirstClipGuideStep.Records ? step - 1 : FirstClipGuideStep.Welcome;
            actions.Children.Add(GuideButton(GuideText.Get("guide.action.back"), "BeginnerSetupBack", () => Move(previous)));
            if (step == FirstClipGuideStep.Sound)
                actions.Children.Add(GuideButton(GuideText.Get("guide.action.skip"), "BeginnerSetupSkipStep",
                    () => Move(FirstClipGuideStep.Shortcut), help: GuideText.Get("guide.sound.skip.help")));
            if (step < FirstClipGuideStep.Check)
                Primary(actions, GuideText.Format("guide.action.next", GuideText.Get(StepTitleKey(step + 1))), "BeginnerSetupNext",
                    () => Move(step + 1));
            else
            {
                if (chosen == null)
                    actions.Children.Add(GuideButton(GuideText.Get("guide.check.choose"), "BeginnerSetupChooseDisplay",
                        () => Move(FirstClipGuideStep.Capture)));
                TurnOn(actions, automatic: false);
            }
        }

        void RenderAutomatic()
        {
            Header("guide.automatic.title", GuideText.Get("guide.automatic.track"));
            body.Children.Add(GuideLine(GuideText.Get("guide.automatic.intro")));
            DisplayChoices(automatic: true);
            body.Children.Add(GuideHeading(GuideText.Get("guide.automatic.applied"), 2, 16));
            Summary();
            BorderNote();
            body.Children.Add(status.Root);
            ShowOutcome();
            var actions = Actions();
            actions.Children.Add(GuideButton(GuideText.Get("guide.automatic.review"), "BeginnerSetupReviewInstead",
                () => Move(FirstClipGuideStep.Records)));
            TurnOn(actions, automatic: true);
        }

        void RenderKept()
        {
            Header("guide.kept.title", null);
            body.Children.Add(GuideLine(GuideText.Get(settings.RequiresLegacyMigrationReview ? "guide.kept.upgraded" : "guide.kept.custom")));
            body.Children.Add(status.Root);
            status.Show(GuideText.Get("guide.welcome.off"));
            var actions = Actions();
            actions.Children.Add(GuideButton(GuideText.Get("guide.kept.capture"), "BeginnerSetupCaptureSettings",
                () => OpenGuideSetting("recording.capture.displays", "capture")));
            Primary(actions, GuideText.Get("guide.kept.turn-on"), "BeginnerSetupTurnOnKept", () => _ = TurnOnKeptAsync(),
                GuideText.Get("guide.kept.turn-on.help"));
            actions.Children.Add(GuideButton(GuideText.Get("guide.welcome.explore.start"), "BeginnerSetupExplore",
                () => OpenGuide(GuideDestination.ExploreFeatures)));
        }

        string AllowedDisplayLabel()
        {
            var allowed = settings.AllowedRecordingDisplays;
            var match = host.Displays().FirstOrDefault(m => m.CaptureIdentity != null &&
                allowed.Contains(m.CaptureIdentity, StringComparer.OrdinalIgnoreCase));
            return match?.Label ?? GuideText.Get("guide.result.allowed-display");
        }

        void RenderResult()
        {
            var readiness = ReadinessOf(settings.RecordingEnabled, host.State(), host.RegisteredShortcut());
            shownReadiness = readiness;
            Header(readiness switch
            {
                FirstClipReadiness.Ready => "guide.result.ready.title",
                FirstClipReadiness.Failed => "guide.result.failed.title",
                FirstClipReadiness.Off => "guide.result.off.title",
                _ => "guide.result.waiting.title",
            }, GuideText.Get("guide.setup.track"));
            body.Children.Add(status.Root);
            if (outcome is { Accepted: true, Message: { } note }) body.Children.Add(GuideLine(note));
            var actions = Actions();
            switch (readiness)
            {
                case FirstClipReadiness.Ready:
                    status.Show(GuideText.Format("guide.result.ready", host.RegisteredShortcut()), GuideSeverity.Ready);
                    Primary(actions, GuideText.Get("guide.result.view-clips"), "BeginnerSetupOpenClips", () => Navigate("Clips"));
                    break;
                case FirstClipReadiness.Filling:
                    status.Show(GuideText.Get("guide.result.filling"));
                    break;
                case FirstClipReadiness.NeedsTarget:
                    status.Show(GuideText.Format("guide.result.needs-game", AllowedDisplayLabel()));
                    break;
                case FirstClipReadiness.DisplayNotAllowed:
                    status.Show(GuideText.Format("guide.result.display-not-allowed", AllowedDisplayLabel()), GuideSeverity.Warning);
                    actions.Children.Add(GuideButton(GuideText.Get("guide.kept.capture"), "BeginnerSetupCaptureSettings",
                        () => OpenGuideSetting("recording.capture.displays", "capture")));
                    break;
                case FirstClipReadiness.ShortcutMissing:
                    status.Show(GuideText.Get("guide.result.shortcut-missing"), GuideSeverity.Warning);
                    actions.Children.Add(GuideButton(GuideText.Get("guide.result.shortcut-settings"), "BeginnerSetupShortcutSettings",
                        () => OpenGuideSetting("recording.hotkeys.save", "hotkeys")));
                    break;
                case FirstClipReadiness.Failed:
                    status.Show(GuideText.Get("guide.result.failed"), GuideSeverity.Blocking);
                    actions.Children.Add(GuideButton(GuideText.Get("guide.kept.capture"), "BeginnerSetupCaptureSettings",
                        () => OpenGuideSetting("recording.capture.methods", "capture")));
                    break;
                default:
                    status.Show(GuideText.Get("guide.result.off"));
                    actions.Children.Add(GuideButton(GuideText.Get("guide.result.recording-settings"), "BeginnerSetupRecordingSettings",
                        () => OpenGuideSetting("recording.replay", "recording")));
                    break;
            }
            actions.Children.Add(GuideButton(GuideText.Get("guide.welcome.explore.start"), "BeginnerSetupExplore",
                () => OpenGuide(GuideDestination.ExploreFeatures)));
            actions.Children.Add(GuideButton(GuideText.Get("guide.result.done"), "BeginnerSetupDone", LeaveGuide, "GhostButton"));
        }

        void Render(bool focus, string? keepId = null)
        {
            primary = null;
            shortcutText = null;
            body.Children.Clear();
            if (checking != null)
            {
                Header("guide.check.title", GuideText.Get("guide.setup.track"));
                body.Children.Add(status.Root);
                status.Show(GuideText.Get("guide.check.running"));
                Actions().Children.Add(GuideButton(GuideText.Get("guide.check.cancel"), "BeginnerSetupCancel", () => checking?.Cancel()));
            }
            else if (!settings.CanRunBeginnerSetup) RenderResult();
            else if (!FirstClipGuideState.CanArm(settings)) RenderKept();
            else if (step == FirstClipGuideStep.Welcome) RenderWelcome();
            else if (step == FirstClipGuideStep.Automatic) RenderAutomatic();
            else RenderReview();
            if (!focus && keepId == null) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (closed || !scroll.IsLoaded) return;
                var buttons = Descendants<Control>(body).Where(c => c.IsVisible && c.IsEnabled && c.Focusable).ToArray();
                var target = keepId != null
                    ? buttons.FirstOrDefault(c => AutomationProperties.GetAutomationId(c) == keepId)
                    : primary is { IsEnabled: true } ? primary : buttons.FirstOrDefault();
                if (target != null) FocusInWindow(target);
            });
        }

        async Task ArmAsync(FirstClipDisplay? target)
        {
            if (target == null || !host.Admitted() || checking != null || listening ||
                !FirstClipGuideState.CanArm(settings)) return;
            using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            checking = request;
            outcome = null;
            Render(focus: true);
            try
            {
                var result = await host.Arm(folderText.Trim(), shortcut, target, request.Token);
                if (!request.IsCancellationRequested) outcome = result;
                if (result.Recovery == BeginnerSetupRecovery.Display)
                {
                    chosen = null;
                    ReloadDisplays();
                }
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            finally
            {
                checking = null;
                if (!closed && !detached)
                {
                    Render(focus: true);
                    if (outcome == null) status.Show(GuideText.Get("guide.check.cancelled"));
                }
            }
        }

        async Task TurnOnKeptAsync()
        {
            if (!host.Admitted() || checking != null) return;
            bool accepted = await host.TurnOnKept();
            if (closed || detached) return;
            Render(focus: true);
            if (!accepted) status.Show(GuideText.Get("guide.kept.turn-on.failed"), GuideSeverity.Blocking);
        }

        // Esc saves and closes, except while choosing new shortcut keys, during the check, or in an open list.
        scroll.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || listening || checking != null || e.OriginalSource is ComboBoxItem) return;
            e.Handled = true;
            LeaveGuide();
        };
        var updates = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        updates.Tick += (_, _) =>
        {
            // Only the result view follows live recorder state; it is rebuilt when the truthful state changes.
            if (checking != null || settings.CanRunBeginnerSetup) return;
            if (ReadinessOf(settings.RecordingEnabled, host.State(), host.RegisteredShortcut()) != shownReadiness)
                Render(focus: false);
        };
        scroll.Loaded += (_, _) => { detached = false; Render(focus: true); updates.Start(); };
        scroll.Unloaded += (_, _) => { detached = true; updates.Stop(); checking?.Cancel(); };
        Render(focus: false);
        return scroll;
    }
}
