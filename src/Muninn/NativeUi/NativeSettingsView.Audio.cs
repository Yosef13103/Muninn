using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Muninn.Recording;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using ToggleButton = System.Windows.Controls.Primitives.ToggleButton;
using Panel = System.Windows.Controls.Panel;
using TextBox = System.Windows.Controls.TextBox;

namespace Muninn.NativeUi;

internal sealed partial class NativeSettingsView
{
    private AudioRouteWarnings routeWarnings = new();
    private Action<bool>? updateSettingsRail;
    private Action<AudioGraphReading?>? refreshAudioWarnings;

    internal void AttachAudioWarnings(AudioRouteWarnings warnings, Action<bool> updateRail)
    {
        routeWarnings = warnings;
        updateSettingsRail = updateRail;
        // Navigation is built after the audio panel. Paint the existing result without another poll.
        RefreshAudioWarnings(null);
    }

    internal void DetachAudioWarnings()
    {
        // A device listing or a save can complete after navigation.
        updateSettingsRail = null;
        routeWarnings = new();
    }

    internal void RefreshAudioWarnings(AudioGraphReading? reading) => refreshAudioWarnings?.Invoke(reading);

    private void BuildAudioRouting(GroupUi group, AppSettings settings)
    {
        Func<Task<IReadOnlyList<AudioEndpoint>>>? enumerate = null;
        if (NativeWindow.LiveRecorderAllowed)
            enumerate = () => Task.Run(() =>
            {
                if (!NativeWindow.LiveRecorderAllowed || !CaptureEngine.IsAvailable)
                    throw new InvalidOperationException("Capture engine unavailable");
                CaptureEngine.Initialize();
                return CaptureEngine.ReadAudioInventory();
            });

        bool preview = !NativeWindow.LiveRecorderAllowed;
        var panel = CreateAudioRoutingPanel(settings, enumerate, (baseline, candidate) =>
            preview ? Task.FromResult(ApplyExploreRouting(settings, baseline, candidate))
                : NativeWindow.LiveRecorderAllowed ? App.Host!.RequestAudioRoutingAsync(baseline, candidate)
                : Task.FromResult(AudioRoutingApplyResult.Rejected), preview,
            listApps: preview ? null : () => Task.Run(() =>
                NativeWindow.LiveRecorderAllowed ? AppAudioProcess.List() : []),
            pendingLayout: () => NativeWindow.LiveRecorderAllowed && Recorder.Instance.AudioLayoutPending,
            inputsMuted: () => NativeWindow.LiveRecorderAllowed && Recorder.Instance.AudioInputsMuted);
        AddRow(group, panel, "Audio routing", "Sources Desktop microphone playback endpoint track mix device advanced simple audio routing application audio selected apps game chat music mixer media aux solo volume");
        BuildMicrophoneCheck(group, settings);
    }

    // Explore is an in-memory draft transaction, not a recorder command.
    // Do not choose a live route at completion of a session-only request.
    internal static AudioRoutingApplyResult ApplyExploreRouting(AppSettings settings,
        AudioRoutingPreferences baseline, AudioRoutingPreferences candidate)
    {
        if (!AppSettings.SaveDisabled || NativeWindow.LiveRecorderAllowed) return AudioRoutingApplyResult.Rejected;
        if (!AudioRoutingPreferences.Read(settings).Equivalent(baseline))
            return AudioRoutingApplyResult.StaleDraft;
        if (!AudioRoutingPreferences.Valid(candidate)) return AudioRoutingApplyResult.Rejected;
        if (baseline.Equivalent(candidate)) return AudioRoutingApplyResult.Unchanged;
        candidate.Copy().Write(settings);
        return AudioRoutingApplyResult.Saved;
    }

    private static FrameworkElement SourceSwitch(string label, string id, bool value, out ToggleButton toggle)
    {
        var control = SwitchControl(label, id, value, out toggle);
        var line = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 4, 0, 4) };
        DockPanel.SetDock(control, Dock.Right);
        line.Children.Add(control);
        var name = Text(label, "Fg1", 13, FontWeights.Normal);
        name.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(name);
        return line;
    }

    // Direct edits use the recorder transaction. Only failed saves need a retry or discard.
    // Explore stays in memory and never opens devices.
    internal FrameworkElement CreateAudioRoutingPanel(AppSettings settings,
        Func<Task<IReadOnlyList<AudioEndpoint>>>? enumerate,
        Func<AudioRoutingPreferences, AudioRoutingPreferences, Task<AudioRoutingApplyResult>> applyRouting,
        bool preview = false, Func<Task<IReadOnlyList<AppAudioCandidate>>>? listApps = null,
        Func<bool>? pendingLayout = null, Func<bool>? inputsMuted = null, bool? appAudioSupported = null)
    {
        var baseline = AudioRoutingPreferences.Read(settings).Copy();
        var draft = baseline.Copy();
        bool appsAvailable = appAudioSupported ?? AudioRouting.AppAudioSupported;
        var appPickers = new AppAudioPickers(preview || !appsAvailable ? null : listApps);
        Action? refreshAppChoices = null;
        int ModeIndex() => draft.AppAudio.Enabled ? 2 : draft.Exact ? 1 : 0;
        IReadOnlyList<AudioEndpoint> endpoints = [];
        bool checkedDevices = false, busy = false, syncing = false, listing = false, entered = false;
        bool needsDecision = false, pending = false;
        bool reorderingAudio=false;
        var warningLines = new List<(EndpointTrack Track, ToggleButton Enabled, TextBlock Title, TextBlock Line)>();

        var levelTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(350) };

        var panel = new StackPanel();
        AutomationProperties.SetAutomationId(panel, "AudioSourcesPanel");
        var warning = Note(UiText.Get("appaudio.layout.pending"));
        warning.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
        AutomationProperties.SetAutomationId(warning, "AudioPendingLayout");
        AutomationProperties.SetLiveSetting(warning, AutomationLiveSetting.Polite);
        panel.Children.Add(warning);
        var mode = new ComboBox { MinWidth = 170, MaxWidth = 280 };
        mode.Items.Add("Simple — Desktop + Microphone");
        mode.Items.Add("Advanced — exact Windows endpoints");
        var appOption = new ComboBoxItem { Content = UiText.Get("appaudio.tile"), IsEnabled = appsAvailable };
        string appHint = appsAvailable ? UiText.Get("appaudio.tile.hint") : AudioRouting.AppAudioUnsupportedMessage;
        AutomationProperties.SetHelpText(appOption, appHint);
        mode.Items.Add(appOption);
        mode.SelectedIndex = ModeIndex();
        AutomationProperties.SetAutomationId(mode, "AudioRoutingMode");
        AutomationProperties.SetName(mode, "Audio routing mode");
        // Tiles move the selector only; its change handler owns the draft.
        var routes = ChoiceTiles(mode, "AudioRouteChoice", "Audio route",
            [("Simple", SettingsLayoutText.Get("row.everything"), "All desktop audio, plus optional microphones"),
             ("Exact", SettingsLayoutText.Get("row.devices"), "One track for each Windows device you choose"),
             ("Apps", SettingsLayoutText.Get("row.apps"), appsAvailable ? appHint : SettingsLayoutText.Get("row.appUnsupported"))], 3);
        var routeHelp = SubText("");
        var routeWords = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var routeTitle = new WrapPanel();
        routeTitle.Children.Add(Text(SettingsLayoutText.Get("row.sound"), "Fg1", null, FontWeights.SemiBold));
        routeTitle.Children.Add(new NativeSettingsInfoButton("SettingHelp:audio:Route",
            SettingsLayoutText.Format("row.help", SettingsLayoutText.Get("row.sound")), UiText.Get("appaudio.route.help")));
        routeWords.Children.Add(routeTitle);
        routeWords.Children.Add(routeHelp);
        routeWords.Children.Add(SubText(SettingsLayoutText.Get("help.route.reset")));
        var routeCard = new DockPanel();
        var chooser = Chooser(mode, routes);
        chooser.VerticalAlignment = VerticalAlignment.Center;
        chooser.Margin = new Thickness(16, 0, 0, 0);
        DockPanel.SetDock(chooser, Dock.Right);
        routeCard.Children.Add(chooser);
        routeCard.Children.Add(routeWords);
        var routeSurface = CardSurface(routeCard);
        AutomationProperties.SetAutomationId(routeSurface, "AudioRouteCard");
        panel.Children.Add(routeSurface);

        var refresh = ActionButton("Refresh devices", "AudioRefreshDevices");
        // The header action and the first switch below it are separate targets.
        var rows = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        var deviceCard = new StackPanel();
        var deviceHeading = Text("", "Fg1", 14, FontWeights.SemiBold);
        deviceHeading.VerticalAlignment = VerticalAlignment.Center;
        var deviceHeader = new DockPanel();
        DockPanel.SetDock(refresh, Dock.Right);
        deviceHeader.Children.Add(refresh);
        deviceHeader.Children.Add(deviceHeading);
        deviceCard.Children.Add(deviceHeader);
        deviceCard.Children.Add(rows);
        var devices = CardSurface(deviceCard);
        panel.Children.Add(devices);

        var summary = Note("");
        AutomationProperties.SetAutomationId(summary, "AudioDraftSummary");
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        var savedSummary = Note("");
        AutomationProperties.SetAutomationId(savedSummary, "AudioSavedSummary");
        var status = Note(preview ? "Protected preview: changes are session-only; devices are not accessed."
            : UiText.Get("appaudio.apply"));
        string idle = status.Text;
        AutomationProperties.SetAutomationId(status, "AudioRoutingStatus");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var retry = ActionButton(UiText.Get("appaudio.retry"), "AudioRetryRouting");
        var cancel = ActionButton("Discard changes", "AudioDiscardRouting");
        var actions = new WrapPanel();
        actions.Children.Add(retry); actions.Children.Add(cancel);
        var summaryCard = new StackPanel();
        AutomationProperties.SetName(summaryCard, UiText.Get("appaudio.saved.title"));
        var processAudio = Note(appsAvailable ? UiText.Get("appaudio.hint") : appHint);
        if (!appsAvailable) processAudio.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
        AutomationProperties.SetAutomationId(processAudio, "AudioApplicationCaptureStatus");
        summaryCard.Children.Add(processAudio);
        foreach (var element in new UIElement[] { summary, savedSummary, status, actions }) summaryCard.Children.Add(element);
        panel.Children.Add(summaryCard);
        refresh.IsEnabled = enumerate != null;
        if (enumerate == null)
        {
            refresh.ToolTip = "Device access is not admitted in this preview.";
            ToolTipService.SetShowOnDisabled(refresh, true);
            AutomationProperties.SetHelpText(refresh, (string)refresh.ToolTip);
        }

        StackPanel Words(string heading, string detail)
        {
            var body = new StackPanel();
            body.Children.Add(Text(heading, "Fg1", null, FontWeights.SemiBold));
            if (detail.Length > 0) body.Children.Add(SubText(detail));
            return body;
        }

        Border AddCard(Panel parent, StackPanel body)
        {
            var card = new Border { Child = body, CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1), Padding = new Thickness(12),
                Margin = new Thickness(0, 8, 0, 0) };
            card.SetResourceReference(Border.BackgroundProperty, "Panel");
            card.SetResourceReference(Border.BorderBrushProperty, "Line");
            parent.Children.Add(card);
            return card;
        }

        string Describe(AudioRoutingPreferences value)
        {
            if (value.AppAudio.Enabled) return DescribeAppAudio(value.AppAudio);
            var snapshot = new AppSettings();
            value.Copy().Write(snapshot);
            var source = AudioSourcePlan.Create(snapshot, () => endpoints.Where(e => e.Flow == EndpointFlow.Microphone)
                .Select(e => new CaptureEngine.AudioDevice { Id = e.Id, Name = e.Name, IsDefault = e.IsDefault ? 1 : 0 }).ToArray());
            if (source.Endpoints is { } plan)
                return plan.Count == 0 ? "Advanced: video only — no enabled endpoints."
                    : $"Advanced: {plan.Count} enabled exact endpoint track(s); no additional Desktop or microphone mix." +
                    (checkedDevices && plan.Any(t => EndpointAudio.FindEndpoint(t, endpoints) == null) ? " Some selections were absent from the last device list." : "");
            if (source.Mics.Count == 0) return "Simple: Desktop only.";
            var mics = source.Mics;
            int tracks = source.SeparateMics ? mics.Count : Math.Min(1, mics.Count);
            var defaultMic = checkedDevices
                ? endpoints.FirstOrDefault(e => e.Flow == EndpointFlow.Microphone && e.IsDefault)
                : null;
            bool defaultMatchesExplicit = defaultMic != null && mics.Any(m => m.DeviceId == "")
                && mics.Any(m => string.Equals(m.DeviceId, defaultMic.Id, StringComparison.OrdinalIgnoreCase));
            return $"Simple: Desktop + {tracks} planned microphone track(s), {mics.Count} reserved microphone input slot(s)." +
                (defaultMatchesExplicit ? InterfaceText.Get("audio.simple.alias") : "") +
                (!checkedDevices ? InterfaceText.Get("audio.simple.unchecked") : "");
        }

        void UpdateSummary()
        {
            bool changed = !baseline.Equivalent(draft);
            if (!changed) needsDecision = false;
            summary.Text = UiText.Format("appaudio.selected.route", Describe(draft));
            savedSummary.Visibility = changed ? Visibility.Visible : Visibility.Collapsed;
            if (changed) savedSummary.Text = UiText.Format(preview ? "appaudio.session.route" : "appaudio.saved.route",
                Describe(AudioRoutingPreferences.Read(settings)));
            processAudio.Visibility = draft.AppAudio.Enabled ? Visibility.Visible : Visibility.Collapsed;
            bool missing = appsAvailable && draft.AppAudio.Enabled && appPickers.Missing(draft.AppAudio, endpoints, checkedDevices);
            if (missing) summary.Text = UiText.Get("appaudio.blocked");
            summary.Visibility = changed || missing || needsDecision ? Visibility.Visible : Visibility.Collapsed;
            routeHelp.Text = SettingsLayoutText.Get(draft.AppAudio.Enabled ? "help.route.apps" : draft.Exact ? "help.route.exact" : "help.route.simple");
            deviceHeading.Text = SettingsLayoutText.Get(draft.AppAudio.Enabled ? "row.apps" : draft.Exact ? "row.devices" : "row.microphone");
            cancel.IsEnabled = !busy && changed;
            retry.IsEnabled = needsDecision && cancel.IsEnabled && AudioRoutingPreferences.Valid(draft);
            actions.Visibility = needsDecision ? Visibility.Visible : Visibility.Collapsed;
            status.Visibility = status.Text == idle ? Visibility.Collapsed : Visibility.Visible;
        }

        void Edited()
        {
            UpdateSummary();
            if (draft.AppAudio.Enabled) appPickers.UpdateMeters(null, baseline.AppAudio, draft.AppAudio);
            if (!reorderingAudio) _ = CommitDirectAsync();
        }

        // Reads status and repaints in place; it never lists devices, opens a stream or edits routing.
        void ShowWarnings(AudioGraphReading? reading = null, IReadOnlyList<AudioEndpoint>? inventory = null)
        {
            bool waiting = !preview && (pendingLayout?.Invoke() ?? pending);
            if (waiting) warning.Text = UiText.Get(inputsMuted?.Invoke() == true ? "appaudio.layout.muted" : "appaudio.layout.pending");
            warning.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
            var saved = AudioRoutingPreferences.Read(settings);
            appPickers.UpdateMeters(reading, saved.AppAudio, draft.AppAudio);
            var found = routeWarnings.Project(saved, inventory, reading);
            foreach (var (track, enabled, title, line) in warningLines)
            {
                var warning = enabled.IsChecked == true
                    ? found.FirstOrDefault(w => EndpointAudio.SameDevice(w.Flow, w.DeviceId, track.Flow, track.DeviceId)) : null;
                if (warning == null && line.Visibility == Visibility.Collapsed) continue;
                line.Text = warning == null ? "" : "! " + warning.Message;
                line.Visibility = warning == null ? Visibility.Collapsed : Visibility.Visible;
                AutomationProperties.SetName(line, warning == null ? "" : $"Warning, {title.Text}: {warning.Message}");
            }
            bool warn = found.Count > 0 || (!appsAvailable && saved.AppAudio.Enabled);
            ShowAudioCategoryWarning(warn);
            ShowAttention("audio", warn || waiting);
            updateSettingsRail?.Invoke(warn);
        }

        void Render(IReadOnlyList<AudioEndpoint>? freshInventory = null)
        {
            rows.Children.Clear();
            refreshAppChoices = null;
            warningLines.Clear();
            // A saved route can outlive the OS it was set up on. Keep it selected until the user chooses an alternative.
            bool blocked = !appsAvailable && draft.AppAudio.Enabled;
            devices.Visibility = blocked ? Visibility.Collapsed : Visibility.Visible;
            if (blocked)
            {
                UpdateSummary();
                ShowWarnings(inventory: freshInventory);
                return;
            }
            if (draft.AppAudio.Enabled)
            {
                // Only an explicit edit may choose silence. Simply opening the Apps route
                // with no selection must not change the saved recording preferences.
                void SaveSelection(AppAudioSelection selection)
                {
                    draft = draft with { AppAudio = selection with { AllowEmpty = selection.Empty } };
                    Edited();
                }
                var choices = new StackPanel();
                void RenderChoices()
                {
                    choices.Children.Clear();
                    appPickers.Render(choices, endpoints, checkedDevices, () => draft.AppAudio, selection =>
                    {
                        if (syncing) return;
                        SaveSelection(selection);
                    }, RenderChoices);
                }
                rows.Children.Add(MixerBoard(() => draft.AppAudio.Mixer ?? new(), config =>
                {
                    if (syncing) return;
                    var previous = draft.AppAudio.Mixer;
                    SaveSelection(draft.AppAudio with { Mixer = config });
                    if (previous?.Enabled != config.Enabled || !config.Layout().SequenceEqual(previous.Layout()))
                        RenderChoices();
                }, async () => preview || listApps == null ? [] : MixerConfig.Catalog(await listApps())));
                rows.Children.Add(choices);
                refreshAppChoices = RenderChoices;
                RenderChoices();
            }
            else if (draft.Exact)
            {
                rows.Children.Add(SubText(InterfaceText.Get("audio.exact.help")));
                rows.Children.Add(SubText("Levels set the initial editor mix. Captured audio is unchanged."));
                var pickers = new NativeSettingsColumnsPanel { MinColumnWidth = 280, MaxColumns = 2, ColumnGap = 12, RowGap = 8 };
                foreach (var flow in new[] { EndpointFlow.Playback, EndpointFlow.Microphone })
                {
                    var flowCards=new StackPanel();
                    var flowTracks=draft.Tracks.Where(t=>t.Flow==flow).ToArray();
                    var grips=new Dictionary<UIElement,FrameworkElement>();
                    // Keep headers outside the reorder host: its child indices must be audio cards only.
                    if (flow == EndpointFlow.Microphone)
                    {
                        var divider = new Border { Height = 1, Margin = new Thickness(0, 16, 0, 12) };
                        divider.SetResourceReference(Border.BackgroundProperty, "Line");
                        rows.Children.Add(divider);
                    }
                    var heading = Text(flow == EndpointFlow.Playback ? "Playback outputs" : "Microphones",
                        "Fg1", 14, FontWeights.SemiBold);
                    heading.Margin = new Thickness(0, 8, 0, 0);
                    AutomationProperties.SetAutomationId(heading, flow == EndpointFlow.Playback
                        ? "AudioPlaybackGroup" : "AudioMicrophoneGroup");
                    AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level3);
                    rows.Children.Add(heading);
                    if (flowTracks.Length == 0)
                        rows.Children.Add(SubText(flow == EndpointFlow.Playback
                            ? "No playback outputs configured." : "No microphones configured."));
                    rows.Children.Add(flowCards);
                    foreach (var track in flowTracks)
                    {
                        int index = draft.Tracks.IndexOf(track);
                        var endpoint = EndpointAudio.FindEndpoint(track, endpoints);
                        string availability = endpoint != null
                            ? (string.IsNullOrWhiteSpace(endpoint.Name) ? track.DeviceId : endpoint.Name) + (endpoint.IsDefault ? " — Windows default" : "")
                            : !checkedDevices ? "Availability not checked"
                            : track.Enabled ? "Absent from last device list; selection retained" : "Disconnected at last check; selection retained";
                        string kind = track.Flow == EndpointFlow.Playback ? "Playback output" : "Microphone";
                        string Title(string value) => string.IsNullOrWhiteSpace(value) ? kind : value;
                        var include = SwitchControl("Include source in recordings", "AudioTrackEnabled:" + index, track.Enabled, out var enabled);
                        AutomationProperties.SetName(enabled, "Enable audio track " + track.Label);
                        AutomationProperties.SetAutomationId(enabled, "AudioTrackEnabled:" + index);
                        enabled.Checked += (_, _) => UpdateTrack(track, t => t with { Enabled = true });
                        enabled.Unchecked += (_, _) => UpdateTrack(track, t => t with { Enabled = false });
                        var title = Text(Title(track.Label), "Fg1", null, FontWeights.SemiBold);
                        var words = new StackPanel();
                        words.Children.Add(title);
                        words.Children.Add(SubText(kind));
                        var device = SubText(availability);
                        AutomationProperties.SetAutomationId(device, "AudioTrackAvailability:" + index);
                        device.ToolTip = track.DeviceId;
                        words.Children.Add(device);
                        var warningLine = SubText("");
                        warningLine.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
                        warningLine.Visibility = Visibility.Collapsed;
                        AutomationProperties.SetAutomationId(warningLine, "AudioTrackWarning:" + index);
                        words.Children.Add(warningLine);
                        warningLines.Add((track, enabled, title, warningLine));
                        var label = new TextBox { Text = track.Label, MaxLength = 100, MinWidth = 80, Margin = new Thickness(0, 4, 10, 4) };
                        AutomationProperties.SetName(label, "Track label");
                        AutomationProperties.SetAutomationId(label, "AudioTrackLabel:" + index);
                        // One save per finished name or level, not one per keystroke or slider step.
                        label.TextChanged += (_, _) => { title.Text = Title(label.Text); UpdateTrack(track, t => t with { Label = label.Text }, commit: false); };
                        label.LostFocus += (_, _) => { if (!syncing) Edited(); };
                        label.KeyDown += (_, e) => { if (e.Key == Key.Enter && !syncing) Edited(); };
                        var mixLabel = Text($"{track.DefaultMixPercent}%", "Fg2", 12, FontWeights.Normal);
                        mixLabel.Width = 44;
                        mixLabel.TextAlignment = TextAlignment.Right;
                        mixLabel.Margin = new Thickness(0, 0, 14, 0);
                        var mix = new Slider { Minimum = 0, Maximum = 200, Value = track.DefaultMixPercent, TickFrequency = 1, IsSnapToTickEnabled = true,
                            Width = 110, Margin = new Thickness(12, 0, 0, 0), ToolTip = "Initial editor mix. Captured audio is unchanged." };
                        mix.SetResourceReference(FrameworkElement.StyleProperty, "EdRange");
                        AutomationProperties.SetName(mix, "Initial editor mix percent");
                        AutomationProperties.SetHelpText(mix, "Initial editor mix. Captured audio is unchanged.");
                        AutomationProperties.SetAutomationId(mix, "AudioTrackMix:" + index);
                        mix.ValueChanged += (_, _) =>
                        {
                            int percent = (int)Math.Round(mix.Value);
                            UpdateTrack(track, t => t with { DefaultMixPercent = percent }, commit: false);
                            mixLabel.Text = $"{percent}%";
                            levelTimer.Stop(); levelTimer.Start();
                        };
                        mix.LostFocus += (_, _) => { if (!syncing) Edited(); };
                        var controls = new WrapPanel();
                        var up = NativeLiveReorder.IconAction(ActionButton("Move up", "AudioTrackUp:" + index), "↑", "Move audio track up");
                        var down = NativeLiveReorder.IconAction(ActionButton("Move down", "AudioTrackDown:" + index), "↓", "Move audio track down");
                        up.IsEnabled = draft.Tracks.Take(index).Any(t => t.Flow == track.Flow);
                        down.IsEnabled = draft.Tracks.Skip(index + 1).Any(t => t.Flow == track.Flow);
                        up.Click += (_, _) => { if (!syncing) { draft = draft with { Tracks = EndpointAudio.ReorderWithinFlow(draft.Tracks, track, -1) }; Render(); Edited(); } };
                        down.Click += (_, _) => { if (!syncing) { draft = draft with { Tracks = EndpointAudio.ReorderWithinFlow(draft.Tracks, track, 1) }; Render(); Edited(); } };
                        var remove = NativeLiveReorder.IconAction(ActionButton("Remove", "AudioRemoveTrack:" + index), "✕", "Remove audio track", true);
                        remove.Click += (_, _) => { if (!syncing) { draft.Tracks.RemoveAll(t => EndpointAudio.SameDevice(t.Flow, t.DeviceId, track.Flow, track.DeviceId)); Render(); Edited(); } };
                        controls.Children.Add(up); controls.Children.Add(down); controls.Children.Add(remove);
                        var naming = new DockPanel();
                        var nameLabel = Text("Track name", "Fg2", 12, FontWeights.Normal);
                        nameLabel.VerticalAlignment = VerticalAlignment.Center;
                        nameLabel.Margin = new Thickness(0, 0, 8, 0);
                        DockPanel.SetDock(nameLabel, Dock.Left);
                        naming.Children.Add(nameLabel);
                        naming.Children.Add(label);
                        var row = new StackPanel();
                        row.Children.Add(DeviceLine(track.Flow == EndpointFlow.Playback ? IconData("audio") : MicrophoneIcon, words, mix, mixLabel, include));
                        var trackActions = new NativeSettingsColumnsPanel { MinColumnWidth = 265, MaxColumns = 2,
                            ColumnGap = 8, RowGap = 2, Margin = new Thickness(46, 6, 0, 0) };
                        trackActions.Children.Add(naming);
                        trackActions.Children.Add(controls);
                        row.Children.Add(trackActions);
                        var grip = new NativeLiveReorder.Grip { HorizontalAlignment = HorizontalAlignment.Right,
                            ToolTip = "Drag to reorder this audio source" };
                        AutomationProperties.SetName(grip, "Drag to reorder " + track.Label);
                        row.Children.Insert(0, grip);
                        var card=AddCard(flowCards,row);grips.Add(card,grip);
                    }
                    NativeLiveReorder.AttachCards(flowCards,grips,()=>!busy&&!syncing&&flowCards.IsLoaded,
                        (from,to)=>{
                            if(from<0||to<0||from>=flowTracks.Length||to>=flowTracks.Length)return;
                            var current=draft.Tracks.Where(t=>t.Flow==flow).ToArray();
                            if(!current.Select(t=>t.DeviceId).SequenceEqual(flowTracks.Select(t=>t.DeviceId),StringComparer.OrdinalIgnoreCase))return;
                            draft=draft with{Tracks=EndpointAudio.MoveWithinFlow(draft.Tracks,current[from],current[to],to>from)};
                            Render();
                            reorderingAudio = false;
                            Edited();
                        }, () => reorderingAudio = true, _ => reorderingAudio = false);
                    var flowPicker = Words(flow == EndpointFlow.Playback ? "Add playback output" : "Add microphone", "");
                    var available = endpoints.Where(e => e.Flow == flow &&
                        !draft.Tracks.Any(t => StringComparer.OrdinalIgnoreCase.Equals(t.DeviceId, e.Id))).ToArray();
                    AddPicker(flowPicker, available.Select(e => string.IsNullOrWhiteSpace(e.Name) ? e.Id : e.Name).ToArray(),
                        flow == EndpointFlow.Playback ? "AudioEndpointPicker" : "AudioExactMicrophonePicker", index =>
                    {
                        var e = available[index];
                        if (draft.Tracks.Count >= EndpointAudio.MaxTracks ||
                            draft.Tracks.Any(t => StringComparer.OrdinalIgnoreCase.Equals(t.DeviceId, e.Id))) return;
                        draft.Tracks.Add(new EndpointTrack(e.Flow, e.Id, string.IsNullOrWhiteSpace(e.Name) ? e.Flow.ToString() : e.Name));
                        Render();
                        Edited();
                    }, draft.Tracks.Count < EndpointAudio.MaxTracks);
                    pickers.Children.Add(flowPicker);
                }
                pickers.Margin = new Thickness(0, 12, 0, 4);
                rows.Children.Add(pickers);
                rows.Children.Add(SubText(InterfaceText.Format("audio.exact.count", draft.Tracks.Count, EndpointAudio.MaxTracks)));
            }
            else
            {
                var micCard = new StackPanel();
                var micSwitch = SwitchControl("Record microphone", "RecordMicrophone", draft.RecordMic, out var mic);
                micSwitch.Margin = new Thickness(16, 0, 0, 0);
                var micLine = new DockPanel();
                DockPanel.SetDock(micSwitch, Dock.Right);
                micLine.Children.Add(micSwitch);
                micLine.Children.Add(Words("Record microphone", SettingsLayoutText.Get("help.micRecord")));
                micCard.Children.Add(micLine);
                var inputs = new StackPanel { IsEnabled = draft.RecordMic, Margin = new Thickness(0, 6, 0, 0) };
                var separateSwitch = SourceSwitch("Separate microphone tracks", "SeparateMicrophoneTracks", draft.SeparateMic, out var separate);
                AutomationProperties.SetAutomationId(separate, "SeparateMicrophoneTracks");
                inputs.Children.Add(separateSwitch);
                var micState = Note("");
                void UpdateMic()
                {
                    inputs.IsEnabled = draft.RecordMic;
                    inputs.Visibility = draft.RecordMic ? Visibility.Visible : Visibility.Collapsed;
                    micState.Visibility = draft.RecordMic ? Visibility.Visible : Visibility.Collapsed;
                    micState.Text = !draft.RecordMic ? SettingsLayoutText.Get("row.offHelp")
                        : draft.Mics.Count == 0 ? "No microphone selected. Add an input to record microphone audio."
                        : draft.SeparateMic ? "Reserve a separate track for each selected microphone input." : "Selected microphones share one Mic track.";
                    UpdateSummary();
                }
                separate.Checked += (_, _) => { if (!syncing) { draft = draft with { SeparateMic = true }; UpdateMic(); Edited(); } };
                separate.Unchecked += (_, _) => { if (!syncing) { draft = draft with { SeparateMic = false }; UpdateMic(); Edited(); } };
                mic.Checked += (_, _) => { if (!syncing) { draft = draft with { RecordMic = true }; UpdateMic(); Edited(); } };
                mic.Unchecked += (_, _) => { if (!syncing) { draft = draft with { RecordMic = false }; UpdateMic(); Edited(); } };
                micState.Margin = new Thickness(0, 6, 0, 0);
                micCard.Children.Add(micState);
                foreach (var id in draft.Mics.ToArray())
                {
                    var endpoint = endpoints.FirstOrDefault(e => e.Flow == EndpointFlow.Microphone &&
                        (id == "" ? e.IsDefault : StringComparer.OrdinalIgnoreCase.Equals(e.Id, id)));
                    string name = id == "" ? "Windows default microphone" : endpoint?.Name ?? "Saved microphone";
                    var row = new DockPanel { LastChildFill = true };
                    var availability = Note(name + (endpoint != null ? id == "" ? ": " + endpoint.Name : " — listed"
                        : checkedDevices ? " — disconnected or no default; selection retained" : " — availability not checked"));
                    AutomationProperties.SetAutomationId(availability, "AudioMicAvailability:" + draft.Mics.IndexOf(id));
                    availability.ToolTip = id == "" ? "Follows the Windows default microphone" : id;
                    availability.VerticalAlignment = VerticalAlignment.Center;
                    var remove = ActionButton("Remove", "AudioRemoveMic:" + draft.Mics.IndexOf(id));
                    remove.Click += (_, _) => { if (!syncing && draft.RecordMic) { draft.Mics.Remove(id); Render(); Edited(); } };
                    DockPanel.SetDock(remove, Dock.Right); row.Children.Add(remove); row.Children.Add(availability);
                    var rowCard = new StackPanel(); rowCard.Children.Add(row); AddCard(inputs, rowCard);
                }
                var choices = new[] { new AudioEndpoint(EndpointFlow.Microphone, "", "Windows default microphone", true) }
                    .Concat(endpoints.Where(e => e.Flow == EndpointFlow.Microphone))
                    .Where(e => !draft.Mics.Contains(e.Id, StringComparer.OrdinalIgnoreCase)).ToArray();
                AddPicker(inputs, choices.Select(e => string.IsNullOrWhiteSpace(e.Name) ? e.Id : e.Name).ToArray(), "AudioMicrophonePicker", index =>
                {
                    if (!draft.RecordMic || draft.Mics.Contains(choices[index].Id, StringComparer.OrdinalIgnoreCase)) return;
                    draft.Mics.Add(choices[index].Id); Render(); Edited();
                }, true);
                micCard.Children.Add(inputs);
                micCard.Margin = new Thickness(0, 0, 0, 0);
                rows.Children.Add(micCard);
                UpdateMic();
            }
            UpdateSummary();
            ShowWarnings(inventory: freshInventory);
        }

        void UpdateTrack(EndpointTrack track, Func<EndpointTrack, EndpointTrack> update, bool commit = true)
        {
            if (syncing) return;
            var index = draft.Tracks.FindIndex(t => EndpointAudio.SameDevice(t.Flow, t.DeviceId, track.Flow, track.DeviceId));
            if (index < 0) return;
            draft.Tracks[index] = update(draft.Tracks[index]);
            if (commit) { Edited(); ShowWarnings(); } else UpdateSummary();
        }

        void AddPicker(Panel target, string[] labels, string id, Action<int> add, bool canAdd)
        {
            // Choosing a device adds it. Typing must not choose one while the list is closed.
            var picker = new ComboBox { ItemsSource = labels, SelectedIndex = -1, IsEnabled = canAdd && labels.Length > 0, MinWidth = 100,
                Margin = new Thickness(0, 4, 6, 4), IsTextSearchEnabled = false };
            AutomationProperties.SetName(picker, "Choose audio device to add");
            AutomationProperties.SetAutomationId(picker, id);
            AutomationProperties.SetHelpText(picker, canAdd ? "Choosing a device adds it." : "Endpoint track limit reached.");
            // Nor may the arrow keys or wheel: browsing a closed list would add every device passed.
            picker.PreviewKeyDown += (_, e) =>
            {
                if (picker.IsDropDownOpen || e.Key is not (Key.Up or Key.Down or Key.Left or Key.Right
                    or Key.Home or Key.End or Key.PageUp or Key.PageDown)) return;
                picker.IsDropDownOpen = true;
                e.Handled = true;
            };
            picker.PreviewMouseWheel += (_, e) => { if (!picker.IsDropDownOpen && picker.IsKeyboardFocusWithin) e.Handled = true; };
            picker.SelectionChanged += (_, _) =>
            {
                int index = picker.SelectedIndex;
                if (syncing || !canAdd || index < 0 || index >= labels.Length) return;
                // Adding rebuilds this list; let an open one finish closing first.
                if (picker.IsDropDownOpen) Dispatcher.BeginInvoke(new Action(() => { if (!syncing) add(index); }));
                else add(index);
            };
            if (labels.Length == 0)
                target.Children.Add(Note(!checkedDevices ? "Refresh devices to list available sources." : "No additional devices available for this group."));
            target.Children.Add(picker);
        }

        void ReloadSaved()
        {
            baseline = AudioRoutingPreferences.Read(settings).Copy();
            draft = baseline.Copy();
            syncing = true;
            try { mode.SelectedIndex = ModeIndex(); Render(); }
            finally { syncing = false; }
        }

        void SetBusy(bool value)
        {
            busy = value;
            UpdateSummary();
        }

        // Leave controls live and serialize saves. Changes during one request form a single
        // follow-up against the confirmed baseline, even if Settings has since been closed.
        async Task CommitDirectAsync()
        {
            if (busy) return;
            levelTimer.Stop();
            while (!baseline.Equivalent(draft))
            {
                if (draft.AppAudio.Enabled && !draft.AppAudio.IsValid)
                {
                    status.Text = UiText.Get(draft.AppAudio.Empty ? "appaudio.draft" : "appaudio.invalid");
                    return;
                }
                if (!await ApplyAsync()) return;
            }
        }

        mode.SelectionChanged += (_, _) =>
        {
            if (!syncing && mode.SelectedIndex >= 0)
            {
                if (mode.SelectedItem == appOption && !appsAvailable)
                {
                    syncing = true;
                    try { mode.SelectedIndex = ModeIndex(); }
                    finally { syncing = false; }
                    return;
                }
                draft = draft with
                {
                    Exact = mode.SelectedIndex == 2 ? draft.Exact : mode.SelectedIndex == 1,
                    AppAudio = mode.SelectedIndex == 2 ? EveryAppByDefault(draft.AppAudio) : draft.AppAudio with { Enabled = false }
                };
                Render(); Edited();
            }
        };
        cancel.Click += (_, _) =>
        {
            if (busy || !needsDecision) return;
            ReloadSaved();
            status.Text = "Unsaved routing changes discarded.";
        };
        retry.Click += async (_, _) =>
        {
            if (needsDecision && retry.IsEnabled) await CommitDirectAsync();
        };

        // True when the service confirmed the candidate.
        async Task<bool> ApplyAsync()
        {
            var candidate = draft.Copy();
            if (!AudioRoutingPreferences.Valid(candidate))
            {
                status.Text = "Invalid routing. Previous preferences retained.";
                needsDecision = true;
                UpdateSummary();
                return false;
            }
            bool reload = false, confirmed = false;
            try
            {
                SetBusy(true);
                status.Text = UiText.Get("appaudio.saving");
                var result = await applyRouting(baseline.Copy(), candidate);
                status.Text = result switch
                {
                    AudioRoutingApplyResult.Unchanged => "Routing unchanged.",
                    AudioRoutingApplyResult.AppUnavailable => UiText.Get("appaudio.unavailable.route"),
                    AudioRoutingApplyResult.Saved => preview ? "Session routing applied. No device or capture opened." : UiText.Get("appaudio.saved"),
                    AudioRoutingApplyResult.SavedDeferred => "Routing saved for the next recording. No replay graph started.",
                    AudioRoutingApplyResult.SavedPendingLayout => UiText.Get("appaudio.saved"),
                    AudioRoutingApplyResult.SavedWithoutRestart => "Routing saved without restarting replay.",
                    AudioRoutingApplyResult.Rejected => "Routing not saved. Previous preferences retained.",
                    AudioRoutingApplyResult.StaleDraft => UiText.Get("appaudio.stale"),
                    _ => "Routing could not be confirmed. Check the saved preferences and recording status."
                };
                reload = result != AudioRoutingApplyResult.Rejected;
                confirmed = result is AudioRoutingApplyResult.Unchanged or AudioRoutingApplyResult.Saved
                    or AudioRoutingApplyResult.SavedDeferred or AudioRoutingApplyResult.SavedWithoutRestart
                    or AudioRoutingApplyResult.SavedPendingLayout or AudioRoutingApplyResult.AppUnavailable;
                if (confirmed) pending = result == AudioRoutingApplyResult.SavedPendingLayout;
                needsDecision = !reload;
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Audio, "Audio routing request failed", ex);
                reload = true;
                status.Text = "Routing could not be confirmed. Reloaded current preferences.";
            }
            finally
            {
                // Restore input before rendering the saved draft. A rendering
                // fault cannot turn a completed service transaction into a retry.
                SetBusy(false);
                try
                {
                    var saved = AudioRoutingPreferences.Read(settings).Copy();
                    // A confirmed direct save already matches the controls. Rebuilding them would
                    // interrupt typing or dragging and drop edits made during the transaction. If
                    // another writer changed it since, reload instead of overwriting that change.
                    if (confirmed && saved.Equivalent(candidate))
                    {
                        baseline = saved;
                        UpdateSummary();
                    }
                    else if (reload) ReloadSaved();
                    RefreshPresentation();
                    ShowWarnings();
                }
                catch (Exception ex)
                {
                    Log.Failure(DiagnosticCategory.Audio, "Audio routing presentation refresh failed", ex);
                    status.Text += " Reopen Settings to refresh the controls.";
                    confirmed = false;
                }
            }
            return confirmed;
        }

        // Listing must not hide why a direct change is still waiting.
        void DeviceStatus(string text) { if (!needsDecision) status.Text = text; }

        async Task ListDevicesAsync()
        {
            if (syncing || listing || enumerate == null) return;
            listing = true;
            var projection = routeWarnings;
            var revision = projection.Revision;
            var saved = AudioRoutingPreferences.Read(settings).Copy();
            bool CurrentListing() => projection == routeWarnings && revision == projection.Revision &&
                saved.GraphEquivalent(AudioRoutingPreferences.Read(settings));
            // Edits stay live while Windows lists endpoints.
            refresh.IsEnabled = false;
            DeviceStatus("Listing Windows audio endpoints...");
            try
            {
                endpoints = (await enumerate()).Where(e => Enum.IsDefined(e.Flow) && !string.IsNullOrWhiteSpace(e.Id)
                    && !e.Id.Contains('\0')).DistinctBy(e => e.Id, StringComparer.OrdinalIgnoreCase).ToArray();
                checkedDevices = true;
                DeviceStatus(endpoints.Count == 0 ? "No active endpoints found." : "Devices refreshed. No audio capture started.");
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Audio, "Listing native audio endpoints failed", ex);
                if (CurrentListing()) projection.InventoryFailed();
                endpoints = []; checkedDevices = false;
                DeviceStatus("Could not list audio devices. Saved selections retained.");
            }
            finally
            {
                listing = false;
                refresh.IsEnabled = true;
                var inventory = checkedDevices && CurrentListing() ? endpoints : null;
                if (refreshAppChoices == null) Render(inventory);
                else
                {
                    // Refresh microphone options without rebuilding the mixer or scanning apps again.
                    refreshAppChoices();
                    UpdateSummary();
                    ShowWarnings(inventory: inventory);
                }
            }
        }

        refresh.Click += async (_, _) => await ListDevicesAsync();
        // First visible entry only: never while collapsed, hidden or in the protected preview.
        panel.IsVisibleChanged += async (_, _) =>
        {
            if (!panel.IsVisible)
            {
                // Leaving finishes a typed name or level still waiting for its pause.
                if (!needsDecision) await CommitDirectAsync();
            }
            else if (!entered)
            {
                entered = true;
                await ListDevicesAsync();
            }
        };
        levelTimer.Tick += (_, _) => { levelTimer.Stop(); Edited(); };
        // A slow status read while Settings is on screen keeps the category mark current.
        refreshAudioWarnings = reading => ShowWarnings(reading);
        Render();
        return panel;
    }

    private TextBlock? audioCategoryWarning;

    private void ShowAudioCategoryWarning(bool warn) =>
        ShowCategoryMark("audio", "Audio", ref audioCategoryWarning, "AudioCategoryWarning", warn ? "needs attention" : null);

    /// <summary>A (!) beside a category; <paramref name="attention"/> null hides it. The mark is made on first need.</summary>
    private void ShowCategoryMark(string key, string title, ref TextBlock? mark, string id, string? attention)
    {
        if (!guideCategories.TryGetValue(key, out var nav) || nav.Content is not DockPanel content) return;
        if (mark == null)
        {
            if (attention == null) return;
            mark = Text("!", "Warn", 13, FontWeights.Bold);
            mark.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetAutomationId(mark, id);
            DockPanel.SetDock(mark, Dock.Right);
            content.Children.Insert(content.Children.Count - 1, mark); // the title stays last to fill
        }
        mark.Visibility = attention == null ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(nav, attention == null ? title : title + ", " + attention);
    }

    private Button ActionButton(string label, string id)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 4, 6, 4) };
        button.SetResourceReference(FrameworkElement.StyleProperty, "StandardButton");
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, label);
        return button;
    }
}
