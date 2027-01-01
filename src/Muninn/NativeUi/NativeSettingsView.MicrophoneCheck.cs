using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Muninn.Recording;
using Muninn.Shell;
using ComboBox = System.Windows.Controls.ComboBox;

namespace Muninn.NativeUi;

internal sealed partial class NativeSettingsView
{
    private sealed record MicrophoneChoice(string Id, string Label);
    private static ProgressBar AudioLevel()
    {
        var level = new ProgressBar { Maximum = 1, Height = 8, Focusable = false, Margin = new Thickness(0, 4, 0, 4) };
        level.SetResourceReference(Control.ForegroundProperty, "AccentFg");
        level.SetResourceReference(Control.BackgroundProperty, "Sunken");
        var track = new FrameworkElementFactory(typeof(Border));
        track.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        track.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background")
            { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var lane = new FrameworkElementFactory(typeof(Grid), "PART_Track");
        lane.SetValue(UIElement.ClipToBoundsProperty, true);
        var fill = new FrameworkElementFactory(typeof(Border), "PART_Indicator");
        fill.SetValue(FrameworkElement.HorizontalAlignmentProperty, System.Windows.HorizontalAlignment.Left);
        fill.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        fill.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Foreground")
            { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        lane.AppendChild(fill);
        track.AppendChild(lane);
        level.Template = new ControlTemplate(typeof(ProgressBar)) { VisualTree = track };
        return level;
    }

    private void BuildMicrophoneCheck(GroupUi group, AppSettings settings)
    {
        var host = App.Host;
        bool admitted = NativeWindow.LiveRecorderAllowed && AppProfile.IsPersonal && host != null;
        var body = new StackPanel();
        var picker = new ComboBox { DisplayMemberPath = nameof(MicrophoneChoice.Label), MinWidth = 0 };
        AutomationProperties.SetAutomationId(picker, "SettingsMicDevice");
        AutomationProperties.SetName(picker, "Microphone to test");
        var refresh = ActionButton("Refresh", "SettingsMicRefresh");
        AutomationProperties.SetName(refresh, "Refresh microphones");
        refresh.Margin = new Thickness(8, 0, 0, 0);
        refresh.VerticalAlignment = VerticalAlignment.Center;
        var level = AudioLevel();
        AutomationProperties.SetAutomationId(level, "SettingsMicLevel");
        AutomationProperties.SetName(level, "Microphone activity");
        var status = Note("Choose a microphone.");
        AutomationProperties.SetAutomationId(status, "SettingsMicStatus");
        var test = ActionButton("Test", "SettingsMicTest");
        AutomationProperties.SetName(test, "Record and play (5 sec)");
        var finish = ActionButton("Finish test", "SettingsMicFinish");
        var cancel = ActionButton("Cancel test / playback", "SettingsMicCancel");
        var actions = new WrapPanel();
        foreach (var button in new[] { finish, cancel }) actions.Children.Add(button);
        AutomationProperties.SetAutomationId(body, "SettingsMicrophoneCheck");
        var help = new NativeSettingsInfoButton("SettingsMicHelp", "About microphone testing",
            InterfaceText.Get("audio.miccheck.help"));
        var title = new WrapPanel();
        title.Children.Add(Text(SettingsLayoutText.Get("row.micTest"), "Fg1", null, FontWeights.SemiBold));
        title.Children.Add(help);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(title);
        words.Children.Add(SubText(SettingsLayoutText.Get("help.micTest")));
        var heading = new DockPanel();
        test.VerticalAlignment = VerticalAlignment.Center;
        test.Margin = new Thickness(16, 0, 0, 0);
        DockPanel.SetDock(test, Dock.Right);
        heading.Children.Add(test);
        heading.Children.Add(words);
        body.Children.Add(heading);
        var options = new StackPanel();
        var deviceLabel = Text("Microphone", "Fg2", 12, FontWeights.Medium);
        deviceLabel.Margin = new Thickness(0, 8, 0, 4);
        options.Children.Add(deviceLabel);
        var devices = new DockPanel();
        DockPanel.SetDock(refresh, Dock.Right);
        devices.Children.Add(refresh);
        devices.Children.Add(picker);
        options.Children.Add(devices);
        var meterLabel = Text("Input activity", "Fg2", 12, FontWeights.Medium);
        meterLabel.Margin = new Thickness(0, 12, 0, 0);
        options.Children.Add(meterLabel);
        options.Children.Add(level);
        actions.Margin = new Thickness(0, 8, 0, 0);
        options.Children.Add(actions);
        var more = DetailsToggle("SettingsMicOptions", SettingsLayoutText.Get("row.micOptions"), options);
        body.Children.Add(more);
        body.Children.Add(options);
        body.Children.Add(status);
        AddRow(group, CardSurface(body), "Microphone check", "Live activity and explicit microphone record and playback test.");
        group.Rows[^1] = group.Rows[^1] with { Details = more };
        if (!admitted)
        {
            const string reason = "Microphone access is not admitted in this preview.";
            status.Text = reason;
            foreach (var control in new Control[] { picker, refresh, test, finish, cancel })
            {
                control.IsEnabled = false;
                control.ToolTip = reason;
                ToolTipService.SetShowOnDisabled(control, true);
                AutomationProperties.SetHelpText(control, reason);
            }
            return;
        }

        bool current() => body.IsLoaded && body.IsVisible && Window.GetWindow(body)?.WindowState != WindowState.Minimized && NativeWindow.LiveRecorderAllowed && ReferenceEquals(App.Host, host);
        bool canTest() => current() && !Recorder.Instance.IsRunning && CaptureEngine.IsAvailable;
        string? Selected() => (picker.SelectedItem as MicrophoneChoice)?.Id;
        var check = new SettingsMicrophoneCheck(canTest,
            id => Recorder.Instance.StartSettingsMicrophoneSample(id, canTest),
            CaptureEngine.ReadMicrophoneTest, CaptureEngine.ReadMicrophoneSample,
            CaptureEngine.FinishMicrophoneSample, CaptureEngine.StopMicrophoneTest,
            (wave, cancellation) => host!.RecorderCommandsAllowed && !Recorder.Instance.IsRunning && ClipSoundOutput.Play(null, 100, wave, cancellation));
        var buffer = new CaptureEngine.NativeAudioSignal[32];
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(83) };
        bool enumerating = false, rendering = false, pending = false;
        int generation = 0;
        string? enumerationError = null;

        void Update()
        {
            if (!current()) { Stop(); return; }
            var id = Selected();
            check.Tick(id);
            picker.IsEnabled = refresh.IsEnabled = !enumerating && !check.Busy;
            test.IsEnabled = !enumerating && check.CanStart(id);
            finish.IsEnabled = check.CanFinish;
            cancel.IsEnabled = check.Busy;
            double peak = check.Level;
            string words = check.Status;
            if (!check.Busy && Recorder.Instance.IsRunning && id != null)
            {
                // ReadAudioSignals never initializes a device or starts a stream.
                try
                {
                    int count = Math.Clamp(CaptureEngine.ReadAudioSignals(buffer), 0, buffer.Length);
                    var signal = buffer.Take(count).Where(s => SettingsMicrophoneCheck.MatchesExact(s, id))
                        .Select(s => (CaptureEngine.NativeAudioSignal?)s).FirstOrDefault();
                    peak = signal.HasValue ? SettingsMicrophoneCheck.Meter(signal.Value) : 0;
                    words = signal.HasValue ? MicrophoneSignal.Describe(signal.Value) : "No active recording lane for this microphone.";
                }
                catch (Exception ex)
                {
                    Log.Failure(DiagnosticCategory.Capture, "Microphone activity unavailable", ex);
                    words = "Microphone activity unavailable.";
                }
                finally { Array.Clear(buffer); }
            }
            else if (!check.Busy && settings.RecordingEnabled)
                words = id == null ? "Choose a connected microphone." : "Instant Replay armed; no active recording. Ready to test.";
            else if (!check.Busy && id == null)
                words = "Choose a connected microphone.";
            level.Value = peak;
            status.Text = enumerationError ?? words;
        }

        async Task EnumerateAsync()
        {
            if (!current()) return;
            if (enumerating) { pending = true; return; }
            if (check.Busy) return;
            enumerating = true;
            int expected = generation;
            var prior = Selected();
            enumerationError = null;
            picker.IsEnabled = refresh.IsEnabled = test.IsEnabled = false;
            try
            {
                var endpoints = await Task.Run(() =>
                {
                    if (!CaptureEngine.IsAvailable) throw new InvalidOperationException("Capture engine unavailable.");
                    CaptureEngine.Initialize();
                    return CaptureEngine.EnumAudioEndpoints();
                });
                if (expected != generation || !current()) return;
                var rows = endpoints.Where(e => e.Flow == EndpointFlow.Microphone && !string.IsNullOrWhiteSpace(e.Id) && e.Id.Length < 512)
                    .GroupBy(e => e.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1)
                    .Select(g => g.Single()).Select(e => new MicrophoneChoice(e.Id,
                        (string.IsNullOrWhiteSpace(e.Name) ? "Microphone" : e.Name) + (e.IsDefault ? " (Windows default)" : ""))).ToArray();
                rendering = true;
                try
                {
                    picker.ItemsSource = rows;
                    // Never silently replace a disconnected selected endpoint.
                    picker.SelectedIndex = prior == null ? -1 : Array.FindIndex(rows, e => StringComparer.OrdinalIgnoreCase.Equals(e.Id, prior));
                }
                finally { rendering = false; }
                if (rows.Length == 0) enumerationError = "No connected microphones found.";
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Microphone enumeration failed", ex);
                if (expected != generation || !current()) return;
                rendering = true;
                try { picker.ItemsSource = null; }
                finally { rendering = false; }
                enumerationError = "Could not list microphones. Refresh to try again.";
            }
            finally
            {
                enumerating = false;
                if (current() && generation == expected) Update();
                if (pending) { pending = false; await EnumerateAsync(); }
            }
        }

        void Stop()
        {
            timer.Stop();
            generation++;
            pending = false;
            if (check.Busy) check.Cancel();
            level.Value = 0;
            test.IsEnabled = finish.IsEnabled = cancel.IsEnabled = false;
        }

        void Enter()
        {
            if (!current()) { Stop(); return; }
            if (!timer.IsEnabled) { timer.Start(); _ = EnumerateAsync(); }
            Update();
        }
        timer.Tick += (_, _) => Update();
        picker.SelectionChanged += (_, _) =>
        {
            if (!rendering && current()) { check.Cancel("Ready to test the selected microphone."); Update(); }
        };
        refresh.Click += async (_, _) => await EnumerateAsync();
        test.Click += (_, _) =>
        {
            if (current() && !enumerating) { check.Start(Selected()); Update(); }
        };
        finish.Click += (_, _) => { if (current()) { check.Finish(); Update(); } };
        cancel.Click += (_, _) => { check.Cancel(); Update(); };
        Window? containingWindow = null;
        EventHandler windowStateChanged = (_, _) => Enter();
        body.Loaded += (_, _) =>
        {
            if (containingWindow != null) containingWindow.StateChanged -= windowStateChanged;
            containingWindow = Window.GetWindow(body);
            if (containingWindow != null) containingWindow.StateChanged += windowStateChanged;
            Enter();
        };
        body.IsVisibleChanged += (_, _) => Enter();
        body.Unloaded += (_, _) =>
        {
            if (containingWindow != null) containingWindow.StateChanged -= windowStateChanged;
            containingWindow = null;
            Stop();
        };
        test.IsEnabled = finish.IsEnabled = cancel.IsEnabled = false;
    }
}
