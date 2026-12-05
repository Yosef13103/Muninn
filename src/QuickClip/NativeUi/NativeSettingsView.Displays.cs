using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuickClip.Recording;
using QuickClip.Shell;
using RadioButton = System.Windows.Controls.RadioButton;

namespace QuickClip.NativeUi;

internal sealed partial class NativeSettingsView
{
    private event Action? DisplaySelectionChanged;
    private event Action? ManualDefaultChanged;

    private void BuildDisplayPermissions(GroupUi group, AppSettings settings, bool recordingPage = false)
    {
        if (!NativeWindow.LiveRecorderAllowed)
        {
            Unavailable(group, recordingPage ? "Manual display selector" : "Allowed displays", "Muninn only records displays you allow.",
                "Display identities and permissions are not shown or changed here.");
            return;
        }
        IReadOnlyList<MonitorInfo> displays = [], rendered = [];
        bool listed = false, busy = false, pending = false, subscribed = false;
        bool savingDefault = false, renderedListed = false, renderedLegacy = false;
        string? pendingDefault = null;
        int generation = 0;
        var defaults = new List<(MonitorInfo Display, RadioButton Target, Border Face, Border Card,
            System.Windows.Controls.Button Illustration, System.Windows.Controls.Primitives.ToggleButton Permission,
            TextBlock PermissionStatus, TextBlock Warning)>();
        var panel = new StackPanel();
        var status = Note("Loading connected displays. Listing displays does not start recording.");
        string Prefix(string id) => recordingPage ? "Recording" + id : id;
        var refresh = ActionButton("Refresh displays", recordingPage ? "RecordingManualRefresh" : "RefreshRecordingDisplays");
        var cards = new StackPanel();
        var defaultStatus = Note("");
        AutomationProperties.SetLiveSetting(defaultStatus, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        defaultStatus.Visibility = Visibility.Collapsed;
        panel.Children.Add(status);
        panel.Children.Add(refresh);
        panel.Children.Add(cards);
        panel.Children.Add(defaultStatus);
        bool VisibleNow() => panel.IsLoaded && panel.IsVisible && NativeWindow.LiveRecorderAllowed;

        string DefaultFeedback(string? previous, string message)
        {
            var selected = CaptureSourcePolicy.ResolveManualDefault(settings, displays);
            return selected != null && !StringComparer.OrdinalIgnoreCase.Equals(previous, selected.CaptureIdentity)
                ? "Manual default changed to " + selected.Label + ". " + message : message;
        }

        async Task RefreshAsync()
        {
            if (!VisibleNow()) return;
            if (busy || savingDefault) { pending = true; return; }
            busy = true;
            int expected = generation;
            refresh.IsEnabled = false;
            try
            {
                var snapshot = await Task.Run(Monitors.List);
                if (expected != generation || !VisibleNow()) return;
                displays = snapshot;
                listed = true;
                var previous = settings.RecordMonitorIdentity;
                var selected = CaptureSourcePolicy.ResolveManualDefault(settings, displays);
                if (!settings.PersistentDesktopEnabled && selected != null &&
                    (!StringComparer.OrdinalIgnoreCase.Equals(previous, selected.CaptureIdentity) ||
                     !StringComparer.OrdinalIgnoreCase.Equals(settings.RecordMonitor, selected.DeviceName)))
                {
                    bool accepted = await App.Host!.RequestManualTargetAsync(null);
                    if (expected != generation || !VisibleNow()) return;
                    status.Text = accepted ? DefaultFeedback(previous, "Only individually allowed displays are eligible.") :
                        "Could not save the replacement default. Refresh to retry; permissions are unchanged.";
                    if (accepted) ManualDefaultChanged?.Invoke();
                }
                else if (!renderedListed || !rendered.SequenceEqual(displays))
                    status.Text = "Choose which display to record.";
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Listing recording displays failed", ex);
                if (expected != generation || !VisibleNow()) return;
                displays = [];
                listed = false;
                status.Text = "Could not list displays. Saved permissions are unchanged.";
            }
            finally
            {
                busy = false;
                refresh.IsEnabled = true;
                if (expected == generation && VisibleNow()) Render();
                if (pending) { pending = false; await RefreshAsync(); }
            }
        }

        async Task RunAsync(Func<Task<bool>> apply, string success)
        {
            if (!VisibleNow() || busy || savingDefault) { UpdateDefaults(); return; }
            busy = true;
            int expected = generation;
            var previous = settings.RecordMonitorIdentity;
            refresh.IsEnabled = false;
            try
            {
                bool accepted = await apply();
                if (accepted) DisplaySelectionChanged?.Invoke();
                if (expected == generation && VisibleNow())
                    status.Text = accepted ? DefaultFeedback(previous, success) : "Change not confirmed. The saved settings are shown below.";
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Display preference could not be confirmed", ex);
                if (expected == generation && VisibleNow())
                    status.Text = "Change not confirmed. Review saved settings and recording status.";
            }
            finally
            {
                busy = false;
                refresh.IsEnabled = true;
                if (expected == generation && VisibleNow()) Render();
                if (pending) { pending = false; await RefreshAsync(); }
            }
        }

        void UpdateDefaults()
        {
            var selected = settings.PersistentDesktopEnabled
                ? Monitors.FindPhysicalDisplay(displays, settings.PersistentDesktopDisplay)
                : CaptureSourcePolicy.ResolveManualDefault(settings, displays);
            bool available = false;
            foreach (var (display, target, face, card, illustration, permission, permissionStatus, warning) in defaults)
            {
                bool verified = Monitors.FindPhysicalDisplay(displays, display.CaptureIdentity) == display;
                bool allowed = verified && CaptureSourcePolicy.HasExplicitDisplayPermission(settings, display.CaptureIdentity!);
                bool isDefault = allowed && (savingDefault
                    ? StringComparer.OrdinalIgnoreCase.Equals(pendingDefault, display.CaptureIdentity)
                    : Equals(selected, display));
                available |= isDefault;
                ApplyDisplayCardState(permission, target, face, card, illustration, verified, allowed, isDefault);
                permissionStatus.Text = allowed ? "Allowed" : "Not allowed";
                warning.Text = !verified ? "This display cannot be verified for recording." :
                    settings.AllowRecordingDisplaysByDefault && !allowed && CaptureSourcePolicy.AllowsRecordingDisplay(settings, display.CaptureIdentity!)
                        ? "Older automatic permission is still active. Allow this display individually to select it." : "";
                warning.Visibility = warning.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
            defaultStatus.Text = listed && !available
                ? "Allow recording on a connected display to choose it." : "";
            defaultStatus.Visibility = defaultStatus.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        async Task SaveDefaultAsync(string identity)
        {
            if (!VisibleNow() || busy || savingDefault) { UpdateDefaults(); return; }
            savingDefault = true;
            pendingDefault = identity;
            int expected = generation;
            UpdateDefaults();
            try
            {
                bool accepted = await App.Host!.RequestManualTargetAsync(identity);
                if (accepted) ManualDefaultChanged?.Invoke();
                if (expected == generation && VisibleNow())
                    status.Text = accepted ? "Recording display saved." :
                        "Change not confirmed. The saved default is shown below.";
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Manual default could not be confirmed", ex);
                if (expected == generation && VisibleNow())
                    status.Text = "Could not change the recording display.";
            }
            finally
            {
                savingDefault = false;
                pendingDefault = null;
                if (VisibleNow()) UpdateDefaults();
                if (pending) { pending = false; await RefreshAsync(); }
            }
        }

        void Render()
        {
            bool legacy = settings.AllowRecordingDisplaysByDefault;
            // Stable controls for unchanged topology, including permission updates.
            if (renderedListed == listed && renderedLegacy == legacy && rendered.SequenceEqual(displays))
            {
                UpdateDefaults();
                return;
            }
            rendered = displays.ToArray();
            renderedListed = listed;
            renderedLegacy = legacy;
            defaults.Clear();
            cards.Children.Clear();
            if (!listed) { UpdateDefaults(); return; }
            if (legacy)
            {
                cards.Children.Add(Note("Legacy automatic display permission is enabled. Retire it to require individual grants; existing exact grants are retained."));
                var explicitOnly = ActionButton("Require explicit approval", Prefix("RequireExplicitDisplayApproval"));
                explicitOnly.Click += async (_, _) => await RunAsync(
                    () => App.Host!.RequestExplicitDisplayPermissionsAsync(),
                    "Explicit approval enabled. Only existing individual grants retained.");
                cards.Children.Add(explicitOnly);
            }
            if (displays.Count == 0)
                cards.Children.Add(Note("No recording-capable displays found. Reconnect a monitor or refresh."));
            var grid = new NativeSettingsColumnsPanel { MinColumnWidth = 255, MaxColumns = 3, ColumnGap = 12, RowGap = 12,
                Margin = new Thickness(0, 8, 0, 8) };
            cards.Children.Add(grid);
            string targetGroup = "ManualDisplay:" + Guid.NewGuid().ToString("N");
            for (int i = 0; i < displays.Count; i++)
            {
                var display = displays[i];
                string? identity = display.CaptureIdentity;
                bool verified = Monitors.FindPhysicalDisplay(displays, identity) != null;
                bool allowed = verified && CaptureSourcePolicy.HasExplicitDisplayPermission(settings, identity!);
                var card = new Border { Padding = new Thickness(12), CornerRadius = new CornerRadius(10),
                    BorderThickness = new Thickness(2) };
                card.SetResourceReference(Border.BackgroundProperty, "Raised");
                card.SetResourceReference(Border.BorderBrushProperty, "Line");
                var content = new StackPanel();
                card.Child = content;
                grid.Children.Add(card);
                string name = string.IsNullOrWhiteSpace(display.FriendlyName) ? "Monitor" : display.FriendlyName;
                string number = QuickClip.Views.SettingsView.DisplayNumber(display.DeviceName, i + 1);
                content.Children.Add(Text("Display " + number + (display.IsPrimary ? " · Main" : ""), "Fg1", 14, FontWeights.SemiBold));
                var label = Text(name, "Fg2", 12, FontWeights.Medium);
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                label.TextWrapping = TextWrapping.NoWrap;
                label.ToolTip = name;
                label.Margin = new Thickness(0, 3, 0, 0);
                content.Children.Add(label);
                content.Children.Add(SubText($"{display.Width} × {display.Height}"));
                var illustration = new System.Windows.Controls.Button { Content = DisplayIllustration(display, number, allowed, out var face), IsEnabled = allowed, Height = 160, MinHeight = 0, MinWidth = 0, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
                    ToolTip = "Choose this display for desktop recording.", Padding = new Thickness(0),
                    BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent,
                    Margin = new Thickness(0, 9, 0, 9) };
                ToolTipService.SetShowOnDisabled(illustration, true);
                illustration.SizeChanged += (_, e) =>
                {
                    if (e.WidthChanged && e.NewSize.Width > 0)
                        illustration.Height = DisplayIllustrationHeight(e.NewSize.Width);
                };
                AutomationProperties.SetAutomationId(illustration, Prefix("ManualDisplayIllustration:") + i);
                AutomationProperties.SetName(illustration, "Set display " + number + " as manual default");
                illustration.Click += async (_, _) => { if (identity != null) await SaveDefaultAsync(identity); };
                content.Children.Add(illustration);
                var permission = SwitchControl(legacy ? "Explicitly allow here" : "Allow recording here",
                    Prefix("DisplayPermission:") + i, allowed, out var toggle);
                AutomationProperties.SetName(toggle, $"Allow recording on display {number}");
                toggle.IsEnabled = verified;
                toggle.Click += async (_, _) =>
                {
                    bool allow = toggle.IsChecked == true;
                    if (identity != null)
                        await RunAsync(() => App.Host!.RequestDisplayPermissionAsync(identity, allow),
                            "Display permission saved.");
                };
                var permissionRow = new Grid { Margin = new Thickness(0, 4, 0, 0) };
                permissionRow.ColumnDefinitions.Add(new ColumnDefinition());
                permissionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var permissionLabel = Text(legacy ? "Explicit recording permission" : "Recording permission", "Fg1", 12, FontWeights.Medium);
                permissionLabel.VerticalAlignment = VerticalAlignment.Center;
                permissionLabel.Margin = new Thickness(0, 0, 8, 0);
                permissionRow.Children.Add(permissionLabel);
                Grid.SetColumn(permission, 1);
                permissionRow.Children.Add(permission);
                content.Children.Add(permissionRow);
                var permissionStatus = SubText(allowed ? "Allowed" : "Not allowed");
                content.Children.Add(permissionStatus);
                var target = new RadioButton { Content = new TextBlock { Text = "Record this display", TextWrapping = TextWrapping.Wrap },
                    GroupName = targetGroup,
                    Margin = new Thickness(0, 7, 0, 0),
                    ToolTip = "Choose the display to record when desktop recording is on." };
                AutomationProperties.SetAutomationId(target, Prefix("ManualDisplayTarget:") + i);
                AutomationProperties.SetName(target, $"Default for manual capture, display {number}");
                target.Click += async (_, _) => { if (identity != null) await SaveDefaultAsync(identity); };
                content.Children.Add(target);
                var warning = Note("");
                content.Children.Add(warning);
                defaults.Add((display, target, face, card, illustration, toggle, permissionStatus, warning));
            }
            UpdateDefaults();
        }

        EventHandler topology = (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (VisibleNow()) _ = RefreshAsync();
        }));
        panel.Loaded += (_, _) =>
        {
            if (!subscribed)
            {
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged += topology;
                subscribed = true;
            }
            if (VisibleNow()) _ = RefreshAsync();
        };
        panel.Unloaded += (_, _) =>
        {
            generation++;
            pending = false;
            if (subscribed)
            {
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= topology;
                subscribed = false;
            }
        };
        panel.IsVisibleChanged += (_, _) => { if (VisibleNow()) _ = RefreshAsync(); };
        DisplaySelectionChanged += () => { if (VisibleNow() && !busy) _ = RefreshAsync(); };
        ManualDefaultChanged += () => { if (VisibleNow() && !savingDefault) UpdateDefaults(); };
        refresh.Click += async (_, _) => await RefreshAsync();
        var layout = new StackPanel();
        layout.Children.Add(Text("Allowed displays", "Fg1", null, FontWeights.SemiBold));
        layout.Children.Add(Note("Allow recording only on displays you intend to capture, then choose which one to record."));
        layout.Children.Add(panel);
        AddRow(group, layout, "Allowed displays", "Capture permission, manual target, connected displays");
    }

    internal static void ApplyDisplayCardState(System.Windows.Controls.Primitives.ToggleButton permission,
        RadioButton target, Border face, Border card, System.Windows.Controls.Button illustration,
        bool verified, bool allowed, bool selected)
    {
        // Never restart permission animations during a default-only update.
        if (permission.IsChecked != allowed) permission.IsChecked = allowed;
        if (permission.IsEnabled != verified) permission.IsEnabled = verified;
        if (target.IsChecked != selected) target.IsChecked = selected;
        target.IsEnabled = allowed;
        illustration.IsEnabled = allowed;
        illustration.ToolTip = allowed ? "Choose this display for desktop recording." :
            "Allow recording on this display before choosing it.";
        SetDisplayFaceDefault(face, selected);
        card.SetResourceReference(Border.BorderBrushProperty, selected ? "AccentLine" : "Line");
    }

    internal static double DisplayIllustrationHeight(double width) => Math.Clamp(width * .68 + 16, 142, 430);

    // Reuse the original QuickClip monitor aspect calculation; schematic only.
    internal static FrameworkElement DisplayIllustration(MonitorInfo display, string number, bool allowed, out Border face)
    {
        var size = QuickClip.Views.SettingsView.ScreenIllustrationSize(display);
        var art = new StackPanel { Width = size.Width * 1.32 };
        face = new Border { Width = art.Width, Height = size.Height * 1.32, CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(2) };
        face.SetResourceReference(Border.BorderBrushProperty, "Line");
        SetDisplayFaceDefault(face, false);
        var numberLabel = new TextBlock { Text = number, FontSize = 20, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        numberLabel.SetResourceReference(TextBlock.ForegroundProperty, "Fg1");
        face.Child = numberLabel;
        AutomationProperties.SetAutomationId(face, "DisplayFace");
        art.Children.Add(face);
        var stem = new Border { Width = 5, Height = 11, HorizontalAlignment = HorizontalAlignment.Center };
        stem.SetResourceReference(Border.BackgroundProperty, "Line");
        art.Children.Add(stem);
        var foot = new Border { Width = 36, Height = 4, CornerRadius = new CornerRadius(2),
            HorizontalAlignment = HorizontalAlignment.Center };
        foot.SetResourceReference(Border.BackgroundProperty, "Line");
        art.Children.Add(foot);
        return new Viewbox { MaxHeight = 430, Stretch = System.Windows.Media.Stretch.Uniform,
            StretchDirection = StretchDirection.Both, Child = art };
    }

    internal static void SetDisplayFaceDefault(Border face, bool selected)
    {
        face.SetResourceReference(Border.BackgroundProperty, selected ? "Accent" : "Sunken");
        face.SetResourceReference(Border.BorderBrushProperty, selected ? "AccentLine" : "Line");
        if (face.Child is TextBlock number)
            number.SetResourceReference(TextBlock.ForegroundProperty, selected ? "OnAccent" : "Fg1");
    }

    private void BuildDesktopEligibility(GroupUi group, AppSettings settings)
    {
        var toggle = Toggle("Desktop recording", "Desktoprecording", "", settings.PersistentDesktopEnabled);
        var feedback = Note("");
        feedback.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        bool pending = false;
        const string help = "Record your chosen display when no game is recording. Turn off to stop. If Instant Replay is off, this starts when you turn replay on.";
        void Update()
        {
            toggle.IsChecked = settings.PersistentDesktopEnabled;
            toggle.IsEnabled = NativeWindow.LiveRecorderAllowed && !pending;
            toggle.ToolTip = NativeWindow.LiveRecorderAllowed ? help : "Read-only in this preview.";
            ToolTipService.SetShowOnDisabled(toggle, true);
            AutomationProperties.SetHelpText(toggle, toggle.ToolTip.ToString()!);
        }
        Action<RecorderState> changed = _ => Dispatcher.BeginInvoke(new Action(() => { if (toggle.IsLoaded && !pending) Update(); }));
        if (NativeWindow.LiveRecorderAllowed)
        {
            toggle.Loaded += (_, _) => { Recorder.Instance.StateChanged -= changed; Recorder.Instance.StateChanged += changed; Update(); };
            toggle.Unloaded += (_, _) => Recorder.Instance.StateChanged -= changed;
        }
        toggle.Click += async (_, _) =>
        {
            if (!NativeWindow.LiveRecorderAllowed || pending) { Update(); return; }
            bool desired = toggle.IsChecked == true;
            pending = true; Update();
            feedback.Visibility = Visibility.Collapsed;
            try
            {
                bool accepted = await App.Host!.RequestPersistentDesktopAsync(desired);
                var state = await App.Host!.ReadPersistentDesktopStatusAsync();
                feedback.Text = accepted ? state.Reason ?? "" :
                    state.Availability == ManualDesktopAvailability.Eligible
                        ? "Could not save the desktop recording setting. Try again."
                        : state.Reason ?? "Could not change desktop recording.";
                feedback.Visibility = string.IsNullOrWhiteSpace(feedback.Text) ? Visibility.Collapsed : Visibility.Visible;
                RefreshPresentation();
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Desktop recording change rejected", ex);
                feedback.Text = "Could not change desktop recording. Check your display connection and try again.";
                feedback.Visibility = Visibility.Visible;
            }
            finally { pending = false; Update(); }
        };
        Update();
        Row(group, "Desktop recording", help, toggle);
        AddRow(group, feedback, "Desktop recording status", null);
    }

    private void BuildManualDesktop(GroupUi group, AppSettings settings)
    {
        if (!NativeWindow.LiveRecorderAllowed)
        {
            Unavailable(group, "Screen for manual capture", "Only allowed displays are offered.",
                "Displays are not listed or selected in this preview.");
            return;
        }
        var panel = new StackPanel();
        var status = Note("");
        var action = ActionButton("Start manual desktop recording", "ManualDesktopRecording");
        panel.Children.Add(status);
        panel.Children.Add(action);
        bool pending = false;
        void Update()
        {
            if (!NativeWindow.LiveRecorderAllowed) { action.IsEnabled = false; return; }
            var recorder = Recorder.Instance;
            bool requested = recorder.ManualDesktopRequested;
            action.Content = requested ? "Stop manual desktop recording" : "Start manual desktop recording";
            action.IsEnabled = !pending && (requested || settings.RecordingEnabled);
            status.Text = !settings.RecordingEnabled ? "Enable instant replay first." :
                requested ? recorder.State.Mode == RecordingMode.ManualDesktop && recorder.State.Running
                    ? recorder.State.ReadyEpoch.HasValue ? "Manual desktop recording; replay available." : "Manual desktop recording; filling replay buffer."
                    : recorder.State.Error ?? "Manual capture requested; waiting for the authorized display."
                : "Choose an allowed display in Capture & displays before starting.";
        }
        Action<RecorderState> changed = _ => Dispatcher.BeginInvoke(new Action(() => { if (panel.IsLoaded && !pending) Update(); }));
        panel.Loaded += (_, _) =>
        {
            Recorder.Instance.StateChanged -= changed;
            Recorder.Instance.StateChanged += changed;
            Update();
        };
        panel.Unloaded += (_, _) => Recorder.Instance.StateChanged -= changed;
        action.Click += async (_, _) =>
        {
            if (!NativeWindow.LiveRecorderAllowed || pending) return;
            bool start = !Recorder.Instance.ManualDesktopRequested;
            pending = true;
            action.IsEnabled = false;
            bool accepted = false;
            try { accepted = await App.Host!.RequestManualDesktopAsync(start); }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Manual desktop capture request failed", ex);
            }
            finally
            {
                pending = false;
                Update();
                if (!accepted) status.Text = "Manual capture request rejected. Check the master switch, physical display identity and permission.";
            }
        };
        Update();
        Row(group, "Manual desktop recording", "Deliberately start or stop capture on the allowed manual default. Stopping returns to automatic recording.", panel);
    }

}
