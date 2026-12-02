using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuickClip.Recording;
using QuickClip.Shell;
using ComboBox = System.Windows.Controls.ComboBox;

namespace QuickClip.NativeUi;

internal sealed partial class NativeSettingsView
{
    private event Action? DisplaySelectionChanged;

    private void BuildDisplayPermissions(GroupUi group, AppSettings settings, bool recordingPage = false)
    {
        if (!NativeWindow.LiveRecorderAllowed)
        {
            Unavailable(group, recordingPage ? "Manual display selector" : "Allowed displays", "Muninn only records displays you allow.",
                "Display identities and permissions are not shown or changed here.");
            return;
        }
        IReadOnlyList<MonitorInfo> displays = [];
        bool listed = false, busy = false, pending = false, subscribed = false;
        int generation = 0;
        var panel = new StackPanel { MinWidth = 240 };
        var status = Note("Loading connected displays. Listing displays does not start recording.");
        string Prefix(string id) => recordingPage ? "Recording" + id : id;
        var refresh = ActionButton("Refresh displays", recordingPage ? "RecordingManualRefresh" : "RefreshRecordingDisplays");
        var cards = new StackPanel();
        panel.Children.Add(status);
        panel.Children.Add(refresh);
        panel.Children.Add(cards);
        bool VisibleNow() => panel.IsLoaded && panel.IsVisible && NativeWindow.LiveRecorderAllowed;

        async Task RefreshAsync()
        {
            if (!VisibleNow()) return;
            if (busy) { pending = true; return; }
            busy = true;
            int expected = generation;
            panel.IsEnabled = false;
            try
            {
                var snapshot = await Task.Run(Monitors.List);
                if (expected != generation || !VisibleNow()) return;
                displays = snapshot;
                listed = true;
                status.Text = "Only verified physical displays can be allowed.";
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
                panel.IsEnabled = true;
                if (expected == generation && VisibleNow()) Render();
                if (pending) { pending = false; await RefreshAsync(); }
            }
        }

        async Task RunAsync(Func<Task<bool>> apply, string success)
        {
            if (!VisibleNow() || busy) return;
            busy = true;
            int expected = generation;
            panel.IsEnabled = false;
            try
            {
                bool accepted = await apply();
                if (accepted) DisplaySelectionChanged?.Invoke();
                if (expected == generation && VisibleNow())
                    status.Text = accepted ? success : "Change not confirmed. The saved settings are shown below.";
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
                panel.IsEnabled = true;
                if (expected == generation && VisibleNow()) Render();
                if (pending) { pending = false; await RefreshAsync(); }
            }
        }

        void Render()
        {
            cards.Children.Clear();
            if (!listed) return;
            bool legacy = settings.AllowRecordingDisplaysByDefault;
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
            var selected = CaptureSourcePolicy.StoredManualTarget(settings, displays);
            var grid = new NativeSettingsColumnsPanel { MinColumnWidth = 245, MaxColumns = 3, ColumnGap = 10, RowGap = 10,
                Margin = new Thickness(0, 8, 0, 8) };
            cards.Children.Add(grid);
            string targetGroup = "ManualDisplay:" + Guid.NewGuid().ToString("N");
            for (int i = 0; i < displays.Count; i++)
            {
                var display = displays[i];
                string? identity = display.CaptureIdentity;
                bool verified = Monitors.FindPhysicalDisplay(displays, identity) != null;
                bool allowed = verified && CaptureSourcePolicy.HasExplicitDisplayPermission(settings, identity!);
                bool targetSelected = allowed && Equals(selected, display);
                var card = new Border { Padding = new Thickness(12), CornerRadius = new CornerRadius(9),
                    BorderThickness = new Thickness(1) };
                card.SetResourceReference(Border.BackgroundProperty, "Raised");
                card.SetResourceReference(Border.BorderBrushProperty, "Line");
                var content = new StackPanel();
                card.Child = content;
                grid.Children.Add(card);
                string name = string.IsNullOrWhiteSpace(display.FriendlyName) ? "Monitor" : display.FriendlyName;
                string number = QuickClip.Views.SettingsView.DisplayNumber(display.DeviceName, i + 1);
                var label = Note($"Display {number} - {name}");
                label.FontWeight = FontWeights.SemiBold;
                content.Children.Add(label);
                content.Children.Add(Note($"{display.Width} x {display.Height}{(display.IsPrimary ? " (main)" : "")}"));
                var illustration = new System.Windows.Controls.Button { Content = DisplayIllustration(display, number, allowed, targetSelected), IsEnabled = verified,
                    ToolTip = allowed ? "Revoke recording permission" : "Allow recording on this display", Padding = new Thickness(0) };
                AutomationProperties.SetAutomationId(illustration, Prefix("DisplayPermissionIllustration:") + i);
                AutomationProperties.SetName(illustration, (allowed ? "Revoke" : "Grant") + " display " + number + " recording permission");
                illustration.Click += async (_, _) => { if (identity != null) await RunAsync(() => App.Host!.RequestDisplayPermissionAsync(identity, !allowed), "Display permission saved."); };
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
                            "Display permission saved; the recorder has re-evaluated its active source.");
                };
                content.Children.Add(permission);
                var target = new System.Windows.Controls.RadioButton { Content = "Default for manual capture",
                    GroupName = targetGroup, IsChecked = targetSelected, IsEnabled = allowed,
                    Margin = new Thickness(0, 7, 0, 0),
                    ToolTip = "Choose an already allowed screen for future manual capture; does not start recording." };
                AutomationProperties.SetAutomationId(target, Prefix("ManualDisplayTarget:") + i);
                AutomationProperties.SetName(target, $"Default for manual capture, display {number}");
                target.Click += async (_, _) => await RunAsync(() => App.Host!.RequestManualTargetAsync(identity),
                    "Manual default saved. Capture permission is unchanged.");
                content.Children.Add(target);
                if (!verified) content.Children.Add(Note("Physical identity unavailable; recording remains blocked."));
                else if (legacy && !allowed && CaptureSourcePolicy.AllowsRecordingDisplay(settings, identity!))
                    content.Children.Add(Note("Legacy permission still applies; no individual grant."));
                if (Equals(selected, display) && !allowed) content.Children.Add(Note("Manual default is blocked until allowed."));
            }
            if (AppHost.HasManualTargetPreference(settings) && selected == null)
                cards.Children.Add(Note("Saved physical display disconnected or ambiguous. Reconnect it or select a different display."));
            var none = new System.Windows.Controls.RadioButton { Content = "No preferred display", GroupName = targetGroup,
                IsChecked = !AppHost.HasManualTargetPreference(settings), Margin = new Thickness(0, 6, 0, 6) };
            AutomationProperties.SetAutomationId(none, Prefix("ClearManualDisplayTarget"));
            none.Click += async (_, _) => await RunAsync(() => App.Host!.RequestManualTargetAsync(null),
                "Manual default cleared. No new capture permission granted.");
            cards.Children.Add(none);
            if (!AppHost.HasManualTargetPreference(settings))
                cards.Children.Add(Note("No preferred display is saved. A deliberate start may use a single connected, individually allowed display."));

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
        refresh.Click += async (_, _) => await RefreshAsync();
        var layout = new StackPanel();
        layout.Children.Add(Text("Allowed displays", "Fg1", null, FontWeights.SemiBold));
        layout.Children.Add(Note("An allowed display may include private windows. Select only displays you intend to record. Manual defaults do not grant permission."));
        layout.Children.Add(panel);
        AddRow(group, layout, "Allowed displays", "Capture permission, manual target, connected displays");
    }

    // Reuse the original QuickClip monitor aspect calculation; schematic only.
    internal static FrameworkElement DisplayIllustration(MonitorInfo display, string number, bool allowed, bool selected)
    {
        var size = QuickClip.Views.SettingsView.ScreenIllustrationSize(display);
        var art = new Grid { Width = 230, Height = 112 };
        var screen = new Border { Width = size.Width, Height = size.Height, CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        screen.SetResourceReference(Border.BackgroundProperty, "Raised");
        screen.SetResourceReference(Border.BorderBrushProperty, allowed ? "Accent" : "Line");
        var numberLabel = new TextBlock { Text = number, FontSize = 15, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        numberLabel.SetResourceReference(TextBlock.ForegroundProperty, "Fg1");
        screen.Child = numberLabel;
        art.Children.Add(screen);
        if (selected && allowed)
        {
            var outline = new System.Windows.Shapes.Rectangle { Width = size.Width + 6, Height = size.Height + 6,
                RadiusX = 6, RadiusY = 6, StrokeThickness = 2, StrokeDashArray = new System.Windows.Media.DoubleCollection { 3, 2 },
                IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -1, 0, 0) };
            outline.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Fg2");
            AutomationProperties.SetAutomationId(outline, "ManualDefaultOutline");
            art.Children.Add(outline);
        }
        var stem = new Border { Width = 5, Height = 11, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 10) };
        stem.SetResourceReference(Border.BackgroundProperty, "Line");
        art.Children.Add(stem);
        var foot = new Border { Width = 36, Height = 4, CornerRadius = new CornerRadius(2),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 7) };
        foot.SetResourceReference(Border.BackgroundProperty, "Line");
        art.Children.Add(foot);
        return new Viewbox { MaxWidth = 236, Height = 112, Stretch = System.Windows.Media.Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly, Child = art };
    }

    private void BuildDesktopEligibility(GroupUi group, AppSettings settings)
    {
        var control = SwitchControl("Desktop recording", "Desktoprecording", settings.DesktopCaptureEnabled, out var toggle);
        bool pending = false;
        const string help = "Allow manual desktop recording on an explicitly permitted display. This never starts capture or enables instant replay.";
        void Update()
        {
            toggle.IsChecked = settings.DesktopCaptureEnabled;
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
            try { Report("Desktop recording", await App.Host!.RequestDesktopCaptureEnabledAsync(desired)); }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Settings, "Desktop eligibility change rejected", ex); Report("Desktop recording", false); }
            finally { pending = false; Update(); }
        };
        Update();
        Row(group, "Desktop recording", help, control);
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
