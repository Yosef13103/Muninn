using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using QuickClip.Recording;
using QuickClip.Shell;
using ComboBox = System.Windows.Controls.ComboBox;

namespace QuickClip.NativeUi;

internal sealed partial class NativeSettingsView
{
    private sealed record MicrophoneChoice(string Id, string Label);
    private void BuildMicrophoneCheck(GroupUi group, AppSettings settings)
    {
        if (!NativeWindow.LiveRecorderAllowed || !AppProfile.IsPersonal || App.Host is not { } host)
        {
            Unavailable(group, "Microphone check", "Live activity and an explicit five-second record/playback test.",
                "Microphone access is not admitted in this preview.");
            return;
        }

        var body = new StackPanel();
        var picker = new ComboBox { DisplayMemberPath = nameof(MicrophoneChoice.Label), MinWidth = 180 };
        AutomationProperties.SetAutomationId(picker, "SettingsMicDevice");
        AutomationProperties.SetName(picker, "Microphone to test");
        var refresh = ActionButton("Refresh microphones", "SettingsMicRefresh");
        var level = new ProgressBar { Maximum = 1, Height = 6, Focusable = false, Margin = new Thickness(0, 8, 0, 4) };
        level.SetResourceReference(Control.ForegroundProperty, "AccentFg");
        AutomationProperties.SetAutomationId(level, "SettingsMicLevel");
        AutomationProperties.SetName(level, "Microphone activity");
        var status = Note("Choose a microphone.");
        AutomationProperties.SetAutomationId(status, "SettingsMicStatus");
        var test = ActionButton("Record and play (5 sec)", "SettingsMicTest");
        var finish = ActionButton("Finish test", "SettingsMicFinish");
        var cancel = ActionButton("Cancel test / playback", "SettingsMicCancel");
        var actions = new WrapPanel();
        foreach (var button in new[] { test, finish, cancel }) actions.Children.Add(button);
        body.Children.Add(Note("Activity shows audio already received by the recorder. Testing explicitly opens only the chosen microphone, records up to five seconds and plays it on the Windows default output. Nothing is saved. Turn instant replay off before testing; the test never changes it for you."));
        body.Children.Add(picker);
        body.Children.Add(refresh);
        body.Children.Add(level);
        body.Children.Add(status);
        body.Children.Add(actions);
        bool current() => body.IsLoaded && body.IsVisible && Window.GetWindow(body)?.WindowState != WindowState.Minimized && NativeWindow.LiveRecorderAllowed && ReferenceEquals(App.Host, host);
        bool canTest() => current() && !settings.RecordingEnabled && !Recorder.Instance.IsRunning && CaptureEngine.IsAvailable;
        string? Selected() => (picker.SelectedItem as MicrophoneChoice)?.Id;
        var check = new SettingsMicrophoneCheck(canTest,
            id => Recorder.Instance.StartSettingsMicrophoneSample(id, canTest),
            CaptureEngine.ReadMicrophoneTest, CaptureEngine.ReadMicrophoneSample,
            CaptureEngine.FinishMicrophoneSample, CaptureEngine.StopMicrophoneTest,
            (wave, cancellation) => host.RecorderCommandsAllowed && !settings.RecordingEnabled && !Recorder.Instance.IsRunning && ClipSoundOutput.Play(null, 100, wave, cancellation));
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
                words = "Turn instant replay off before testing. No active microphone meter.";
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
        Row(group, "Microphone check", "Check the actual signal or record an explicit temporary sample, independent of saved routing.", body);
    }
}
