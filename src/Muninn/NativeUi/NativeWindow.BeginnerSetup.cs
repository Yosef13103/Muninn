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
            // A message belongs to the step that produced it; a new step starts from the truthful default.
            status.Show(GuideText.Get("guide.welcome.off"));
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
            var eyebrow = GuideEyebrow(stepLine ?? GuideText.Get("guide.setup.track"));
            eyebrow.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(eyebrow);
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

        string FolderName()
        {
            string trimmed = folderText.Trim().TrimEnd('\\', '/');
            string leaf = Path.GetFileName(trimmed);
            return leaf.Length > 0 ? leaf : trimmed;
        }

        bool HasSound() => settings.UseAudioEndpoints && settings.EndpointTracks.Count > 0;

        Border ReplayTile() => GuideTile("clock", GuideText.Get("guide.tile.replay"), ReplayLengthText(settings.BufferSeconds),
            GuideText.Get("guide.tile.replay.detail"), "Accent");

        Border ClipsTile() => GuideTile("folder", GuideText.Get("guide.tile.clips"), FolderName(), folderText, "Ok");

        Border ShortcutTile(string ink = "Warn") => GuideTile("kbd", GuideText.Get("guide.tile.shortcut"), shortcut.ToString(),
            GuideText.Get("guide.tile.shortcut.detail"), ink);

        void FolderField()
        {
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

        // Each display is a real radio button drawn as a monitor in its own aspect ratio; choosing one is the grant.
        void DisplayChoices(bool automatic)
        {
            var tiles = new WrapPanel { Margin = new Thickness(-4, 0, -4, 0) };
            AutomationProperties.SetName(tiles, GuideText.Get("guide.capture.art"));
            foreach (var display in displays)
            {
                bool selected = chosen != null && chosen.Matches(display);
                string label = GuideText.Format("guide.capture.allow", display.Monitor.Label);
                var face = new StackPanel { Width = 184 };
                face.Children.Add(GuideMonitor(display.Monitor.Width, display.Monitor.Height, selected));
                var name = GuideCaption(display.Monitor.FriendlyName, "Fg1", 13);
                name.FontWeight = FontWeights.SemiBold;
                name.TextAlignment = TextAlignment.Center;
                name.Margin = new Thickness(0, 8, 0, 0);
                face.Children.Add(name);
                var size = GuideCaption(GuideText.Format(display.Monitor.IsPrimary ? "guide.capture.size.main" : "guide.capture.size",
                    display.Monitor.Width, display.Monitor.Height));
                size.TextAlignment = TextAlignment.Center;
                face.Children.Add(size);
                // Only the chosen display carries a filled mark; the others say so quietly and never look like buttons.
                FrameworkElement mark = selected ? GuidePill(GuideText.Get("guide.capture.allowed"), "Accent", true)
                    : GuideCaption(GuideText.Get("guide.capture.not-allowed"), "Fg3", 12.5);
                if (mark is TextBlock quiet) { quiet.TextAlignment = TextAlignment.Center; quiet.Padding = new Thickness(0, 6, 0, 6); }
                mark.Margin = new Thickness(24, 8, 24, 0);
                face.Children.Add(mark);
                var card = new Border { Child = face, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(selected ? 2 : 1),
                    Padding = new Thickness(10, 14, 10, 12) };
                Res(card, Border.BackgroundProperty, "Raised");
                Res(card, Border.BorderBrushProperty, selected ? "Accent" : "Line");
                var option = new RadioButton { Content = card, GroupName = "FirstClipDisplay", IsChecked = selected,
                    Template = GuideBareTemplate(typeof(RadioButton)), Margin = new Thickness(4, 0, 4, 8), Cursor = Cursors.Hand };
                Res(option, FocusVisualStyleProperty, "SetupFocusRing");
                Auto(option, "BeginnerSetupDisplay." + display.Device.Replace(@"\\.\", ""), label);
                option.Checked += (_, _) =>
                {
                    if (chosen != null && chosen.Matches(display)) return;
                    chosen = display;
                    outcome = null;
                    Render(focus: false, keepId: AutomationProperties.GetAutomationId(option));
                };
                tiles.Children.Add(option);
            }
            var art = new List<UIElement> { tiles };
            if (displays.Length == 0) art.Add(GuideCaption(GuideText.Get("guide.capture.none-connected"), "Warn", 13));
            var refresh = GuideButton(GuideText.Get("guide.capture.refresh"), "BeginnerSetupRefreshDisplays", () =>
            {
                ReloadDisplays();
                Render(focus: false, keepId: "BeginnerSetupRefreshDisplays");
                status.Show(GuideText.Plural("guide.capture.refreshed", displays.Length));
            }, "GhostButton");
            refresh.Margin = new Thickness(0, 4, 0, 0);
            refresh.HorizontalAlignment = HorizontalAlignment.Left;
            art.Add(refresh);
            body.Children.Add(GuideArt(GuideText.Get("guide.capture.art"), GuideText.Get(automatic ? "guide.automatic.art.note" : "guide.capture.art.note"),
                "Accent", art.ToArray()));
            body.Children.Add(GuideCaption(GuideText.Get("guide.capture.privacy"), "Fg2", 13));
        }

        void BorderNote()
        {
            // The Windows border consent lives in Settings and its one-time offer; the guide only points there.
            var note = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            var text = GuideCaption(GuideText.Get("guide.capture.border"), "Fg3", 12.5);
            text.VerticalAlignment = VerticalAlignment.Center;
            text.Margin = new Thickness(0, 0, 4, 0);
            note.Children.Add(text);
            note.Children.Add(GuideButton(GuideText.Get("guide.capture.border.open"), "BeginnerSetupBorderSettings",
                () => OpenGuideSetting("recording.capture.border", "capture"), "GhostButton"));
            body.Children.Add(note);
        }

        FrameworkElement SoundArt()
        {
            bool mic = settings.RecordMic;
            return GuideSideBySide(
                GuideTile("volume", GuideText.Get("guide.tile.sound"), GuideText.Get(HasSound() ? "guide.tile.sound.kept" : "guide.tile.sound.none"),
                    null, HasSound() ? "Ok" : "Fg3"),
                GuideTile("mic", GuideText.Get("guide.tile.mic"), GuideText.Get(mic ? "guide.tile.mic.on" : "guide.tile.mic.off"),
                    mic ? GuideText.Get("guide.tile.mic.on.detail") : null, mic ? "Warn" : "Fg3"));
        }

        // The settings automatic setup applies, as compact chips under one heading.
        void SettingsChips()
        {
            var chips = new WrapPanel();
            void Chip(string text, string ink)
            {
                var pill = GuidePill(text, ink, false);
                pill.Margin = new Thickness(0, 0, 8, 8);
                chips.Children.Add(pill);
            }
            Chip(ReplayLengthText(settings.BufferSeconds), "Accent");
            Chip(QualityText(RecordingQualityPreferences.Read(settings)), "Accent");
            Chip(GuideText.Get(HasSound() ? "guide.art.with-sound" : "guide.art.video-only"), "Ok");
            Chip(GuideText.Get(settings.RecordMic ? "guide.art.mic-on" : "guide.art.mic-off"), settings.RecordMic ? "Warn" : "Ok");
            Chip(shortcut.ToString(), "Warn");
            Chip(FolderName(), "Ok");
            body.Children.Add(GuideArt(GuideText.Get("guide.automatic.applied"), null, "Fg3", chips));
        }

        void ShortcutField()
        {
            // Only the keycap area changes while listening, so the focused button that receives the keys survives.
            var face = new ContentControl { Focusable = false, IsTabStop = false, Margin = new Thickness(0, 6, 0, 6) };
            void ShowKeys()
            {
                if (!listening)
                {
                    face.Content = GuideKeycaps(shortcut.ToString());
                    return;
                }
                var prompt = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), Padding = new Thickness(18, 10, 18, 10),
                    HorizontalAlignment = HorizontalAlignment.Center, Child = GuideCaption(GuideText.Get("guide.shortcut.press"), "Accent", 16) };
                Res(prompt, Border.BorderBrushProperty, "Accent");
                face.Content = prompt;
            }
            ShowKeys();
            body.Children.Add(GuideArt(GuideText.Get("guide.shortcut.art"), GuideText.Get("guide.shortcut.art.note"), "Warn", face));
            var keys = new WrapPanel();
            var change = GuideButton(GuideText.Get("guide.shortcut.change"), "BeginnerSetupChangeShortcut", () =>
            {
                listening = true;
                ShowKeys();
                status.Show(GuideText.Get("guide.shortcut.listening"));
            }, help: GuideText.Get("guide.shortcut.change.help"));
            change.Tag = "NativeHotkeyCapture";
            change.LostKeyboardFocus += (_, _) =>
            {
                if (!listening) return;
                listening = false;
                ShowKeys();
            };
            change.PreviewKeyDown += (_, e) =>
            {
                if (!listening) return;
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key == Key.Tab) return;
                e.Handled = true;
                if (key == Key.Escape)
                {
                    listening = false;
                    ShowKeys();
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
                ShowKeys();
                status.Show(GuideText.Format("guide.shortcut.chosen", shortcut));
            };
            keys.Children.Add(change);
            body.Children.Add(keys);
            body.Children.Add(GuideCaption(GuideText.Get("guide.shortcut.note"), "Fg3", 12.5));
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
            body.Children.Add(GuideArt(GuideText.Get("guide.welcome.art"), GuideText.Get("guide.welcome.art.note"), "Ok",
                GuideFlow(
                    GuideTile("clock", GuideText.Get("guide.flow.replay"), ReplayLengthText(settings.BufferSeconds),
                        GuideText.Get("guide.flow.replay.detail"), "Accent"),
                    GuideTile("kbd", GuideText.Get("guide.flow.press"), shortcut.ToString(), GuideText.Get("guide.flow.press.detail"), "Warn"),
                    GuideTile("film", GuideText.Get("guide.flow.clip"), GuideText.Get("guide.flow.clip.line"), null, "Ok"))));
            body.Children.Add(status.Root);
            status.Show(GuideText.Get("guide.welcome.off"));
            var clip = Actions();
            Primary(clip, GuideText.Get("guide.welcome.review"), "BeginnerSetupReview", () => Move(FirstClipGuideStep.Records),
                GuideText.Get("guide.welcome.review.help"));
            clip.Children.Add(GuideButton(GuideText.Get("guide.welcome.automatic"), "BeginnerSetupSkip",
                () => Move(FirstClipGuideStep.Automatic), help: GuideText.Get("guide.welcome.automatic.help")));
            var divider = new Border { Height = 1, Margin = new Thickness(0, 10, 0, 14) };
            Res(divider, Border.BackgroundProperty, "Line");
            body.Children.Add(divider);
            var explore = new WrapPanel();
            var line = GuideCaption(GuideText.Get("guide.welcome.explore.line"), "Fg2", 13);
            line.VerticalAlignment = VerticalAlignment.Center;
            line.Margin = new Thickness(0, 0, 12, 8);
            explore.Children.Add(line);
            bool started = settings.ExploreStopsSeen != 0;
            explore.Children.Add(GuideButton(GuideText.Get(started ? "guide.welcome.explore.resume" : "guide.welcome.explore.start"),
                "BeginnerSetupExplore", () => OpenGuide(GuideDestination.ExploreFeatures)));
            explore.Children.Add(GuideButton(GuideText.Get("guide.welcome.later"), "BeginnerSetupLater", () =>
            {
                // Not now only stops the guide opening by itself; it stays in Settings and nothing else changes.
                NativeSettingCommit.Change(() => settings.FirstClipGuideDeferred, v => settings.FirstClipGuideDeferred = v, true);
                LeaveGuide();
            }, "GhostButton", GuideText.Get("guide.welcome.later.help")));
            body.Children.Add(explore);
        }

        void RenderReview()
        {
            Header(StepTitleKey(step), GuideText.Format(step == FirstClipGuideStep.Sound ? "guide.step.optional" : "guide.step",
                (int)step, FirstClipGuideState.ReviewSteps));
            switch (step)
            {
                case FirstClipGuideStep.Records:
                    body.Children.Add(GuideArt(GuideText.Get("guide.records.art"),
                        GuideText.Get(HasSound() ? "guide.art.with-sound" : "guide.art.video-only"), "Ok",
                        GuideFlow(ReplayTile(),
                            GuideTile("film", GuideText.Get("guide.tile.video"), QualityText(RecordingQualityPreferences.Read(settings)),
                                GuideText.Get("guide.tile.video.detail"), "Warn"),
                            ClipsTile())));
                    var replay = new WrapPanel();
                    replay.Children.Add(GuideButton(GuideText.Get("guide.records.change"), "BeginnerSetupReplaySettings",
                        () => OpenGuideSetting("recording.replay", "recording"), "GhostButton"));
                    body.Children.Add(replay);
                    FolderField();
                    body.Children.Add(GuideCaption(GuideText.Get("guide.records.never"), "Fg3", 12.5));
                    break;
                case FirstClipGuideStep.Capture:
                    DisplayChoices(automatic: false);
                    BorderNote();
                    break;
                case FirstClipGuideStep.Sound:
                    body.Children.Add(GuideArt(GuideText.Get("guide.sound.art"), null, "Fg3", SoundArt()));
                    body.Children.Add(GuideCaption(GuideText.Get("guide.sound.windows"), "Fg2", 13));
                    var audio = new WrapPanel();
                    audio.Children.Add(GuideButton(GuideText.Get("guide.sound.open"), "BeginnerSetupAudioSettings",
                        () => OpenGuideSetting("recording.audio", "audio"), "GhostButton"));
                    body.Children.Add(audio);
                    break;
                case FirstClipGuideStep.Shortcut:
                    ShortcutField();
                    break;
                default:
                    var display = chosen == null
                        ? GuideTile("display", GuideText.Get("guide.tile.display"), GuideText.Get("guide.tile.display.none"), null, "Err")
                        : GuideTile("display", GuideText.Get("guide.tile.display"), chosen.Monitor.FriendlyName,
                            GuideText.Get("guide.tile.display.allowed"), "Ok");
                    body.Children.Add(GuideArt(GuideText.Get("guide.check.art"), GuideText.Get("guide.check.art.note"), "Fg3",
                        GuideSideBySide(140, display, ReplayTile(), ShortcutTile(), ClipsTile())));
                    if (settings.RecordMic) Row(GuideSeverity.Warning, GuideText.Get("guide.summary.mic.on"));
                    else body.Children.Add(GuideCaption(GuideText.Get(HasSound() ? "guide.check.av.sound" : "guide.check.av.video-only"), "Fg2", 13));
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
            body.Children.Add(GuideCaption(GuideText.Get("guide.automatic.intro"), "Fg2", 14));
            DisplayChoices(automatic: true);
            SettingsChips();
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
            return match?.FriendlyName ?? GuideText.Get("guide.result.allowed-display");
        }

        // The truthful pipeline: recording, replay and shortcut each show their own real state.
        FrameworkElement StatusArt(FirstClipReadiness readiness)
        {
            var (recordingKey, recordingInk) = readiness switch
            {
                FirstClipReadiness.Off => ("guide.state.off", "Fg3"),
                FirstClipReadiness.Failed => ("guide.state.failed", "Err"),
                FirstClipReadiness.DisplayNotAllowed => ("guide.state.blocked", "Err"),
                FirstClipReadiness.NeedsTarget => ("guide.state.waiting", "Warn"),
                _ => ("guide.state.on", "Ok"),
            };
            var (replayKey, replayInk) = readiness switch
            {
                FirstClipReadiness.Ready or FirstClipReadiness.ShortcutMissing => ("guide.state.ready", "Ok"),
                FirstClipReadiness.Filling => ("guide.state.filling", "Warn"),
                _ => ("guide.state.not-yet", "Fg3"),
            };
            var registered = host.RegisteredShortcut();
            var (shortcutKey, shortcutInk) = registered is { IsEmpty: false } ? ("guide.state.registered", "Ok")
                : readiness is FirstClipReadiness.ShortcutMissing ? ("guide.state.not-registered", "Warn") : ("guide.state.not-yet", "Fg3");
            return GuideFlow(
                GuideTile("display", GuideText.Get("guide.tile.recording"), GuideText.Get(recordingKey), AllowedDisplayLabel(), recordingInk),
                GuideTile("loop", GuideText.Get("guide.tile.replay"), GuideText.Get(replayKey), ReplayLengthText(settings.BufferSeconds), replayInk),
                GuideTile("kbd", GuideText.Get("guide.tile.shortcut"), GuideText.Get(shortcutKey),
                    (registered is { IsEmpty: false } ? registered : shortcut).ToString(), shortcutInk));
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
            body.Children.Add(GuideArt(GuideText.Get("guide.result.art"), null, "Fg3", StatusArt(readiness)));
            body.Children.Add(status.Root);
            if (outcome is { Accepted: true, Message: { } note }) body.Children.Add(GuideCaption(note, "Fg2", 13));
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
                if (keepId == null) { FocusGuideScreen(scroll, body, primary, "BeginnerSetupClose"); return; }
                if (closed || !scroll.IsLoaded) return;
                var kept = Descendants<Control>(body).FirstOrDefault(c => c.IsVisible && c.IsEnabled && c.Focusable &&
                    AutomationProperties.GetAutomationId(c) == keepId);
                if (kept != null) FocusInWindow(kept);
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
