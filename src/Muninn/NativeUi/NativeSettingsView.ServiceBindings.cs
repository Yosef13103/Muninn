using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using Muninn.Recording;
using Muninn.Shell;

namespace Muninn.NativeUi;

// Narrow delegate seam: production uses only the admitted AppHost, tests use
// disposable read/write fixtures through the same real controls.
internal sealed record NativeSettingsServiceAccess(
    Func<bool> Admitted, Func<bool> Current,
    Func<RecordingStartupPreferences> ReadStartup,
    Func<WindowsStartupStatus> ReadRegistration,
    Func<RecordingStartupPreferences, RecordingStartupPreferences, Task<RecordingPreferenceResult>> SaveStartup,
    Func<bool, bool, Task<RecordingPreferenceResult>> SaveRegistration,
    Func<Task<RecorderDiagnosticsSnapshot>> ReadDiagnostics,
    Func<Task<RecordingPreferenceResult>> Retry,
    Func<bool, bool, Task<RecordingPreferenceResult>> SaveTiming,
    Func<bool> ReadLogEnabled,
    Func<bool, bool, RecordingPreferenceResult> SaveLogEnabled,
    Func<DiagnosticSnapshot?> ReadEvents,
    Func<string, string, string, bool, string, Task<bool>> Confirm,
    NativeDiagnosticOutput? EventOutput = null,
    NativeDiagnosticHistoryAccess? History = null);

internal sealed partial class NativeSettingsView
{
    private readonly NativeSettingsServiceAccess? services;

    private NativeSettingsServiceAccess? LiveServices(AppSettings settings)
    {
        if (!NativeWindow.LiveRecorderAllowed || App.Host is not { } host) return null;
        return new(
            () => NativeWindow.LiveRecorderAllowed && ReferenceEquals(App.Host, host),
            () => IsLoaded && IsVisible,
            () => RecordingStartupPreferences.Read(settings),
            host.ReadWindowsStartupStatus, host.RequestRecordingStartupPreferencesAsync,
            host.RequestWindowsStartupAsync, host.ReadRecordingDiagnosticsAsync,
            host.RequestRecordingRetryAsync, host.RequestRecordingDiagnosticsAsync,
            () => host.RecordingDiagnosticLogEnabled, host.RequestRecordingDiagnosticLog,
            host.ReadRecordingDiagnosticEvents,
            async (title, message, accept, destructive, id) => Window.GetWindow(this) is NativeWindow window &&
                await window.ConfirmOperationOverlayAsync(title, message, accept, destructive: destructive, confirmId: id),
            LiveDiagnosticOutput(), LiveDiagnosticHistory());
    }

    private static void ShowServiceResult(TextBlock status, string message)
    {
        status.Text = message;
        UIElementAutomationPeer.CreatePeerForElement(status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void BuildStartupBindings(GroupUi startup, NativeSettingsServiceAccess access)
    {
        bool Admitted() => access.Admitted();
        var saved = access.ReadStartup();
        WindowsStartupStatus? registration = null;
        bool busy = false, syncingStartup = false;

        var register = SwitchControl("Start with Windows", "StartwithWindows", false, out var registered);
        register.Margin = new Thickness(0, 0, 16, 0);
        register.VerticalAlignment = VerticalAlignment.Center;
        var refresh = ActionButton("Refresh", "RefreshWindowsStartup");
        refresh.Margin = new Thickness(0, 4, 0, 4);
        var registrationStatus = RecordingStatus("WindowsStartupStatus");
        var registrationControls = new StackPanel();
        var actions = new WrapPanel();
        actions.Children.Add(register);
        actions.Children.Add(refresh);
        registrationControls.Children.Add(actions);
        registrationControls.Children.Add(registrationStatus);
        Row(startup, "Start with Windows", InterfaceText.Get("startup.windows.help"), registrationControls);

        string replayHelp = InterfaceText.Get("startup.replay.help");
        var replay = RecordingPicker("ReplayAtWindowsStartup", "Replay at Windows startup");
        Row(startup, "Replay at Windows startup", replayHelp, replay);
        var tray = SwitchControl("Start in tray", "Startintray", saved.StartInTray, out var startInTray);
        Row(startup, "Start in tray", "Open in the tray when Windows starts Muninn.", tray);

        var close = new WrapPanel();
        var keep = SegmentButton("Keep in tray");
        var exit = SegmentButton("Exit");
        AutomationProperties.SetName(keep, "When you close the window: Keep in tray");
        AutomationProperties.SetName(exit, "When you close the window: Exit");
        AutomationProperties.SetAutomationId(keep, "Whenyouclosethewindow:True");
        AutomationProperties.SetAutomationId(exit, "Whenyouclosethewindow:False");
        close.Children.Add(keep);
        close.Children.Add(exit);
        Row(startup, "When you close the window", "Keep Muninn running in the tray or exit.", SegmentHost(close));
        var result = RecordingStatus("RecordingStartupResult");
        Row(startup, "Startup preferences", "Saved in your profile.", result);

        FillRecordingPicker(replay, new (bool? Value, string Label, bool Available)[]
        {
            (null, "Profile default", true), (true, "Enable replay", true), (false, "Keep replay off", true)
        }, saved.ReplayAtWindowsStartup);

        void Render()
        {
            syncingStartup = true;
            try
            {
                bool enabled = Admitted() && !busy;
                register.Visibility = Admitted() && registration?.Registered != null ? Visibility.Visible : Visibility.Collapsed;
                registered.IsChecked = registration?.Registered == true;
                registered.IsEnabled = enabled && registration is { Available: true, Registered: not null };
                refresh.IsEnabled = enabled;
                registrationStatus.Text = (Admitted() ? registration?.Registered : null) switch
                {
                    true => "Registered",
                    false => "Unregistered",
                    null => !Admitted() ? "Windows startup is not admitted." : registration?.Message ?? "Refresh to check registration.",
                };
                replay.SelectedIndex = saved.ReplayAtWindowsStartup switch { true => 1, false => 2, null => 0 };
                startInTray.IsChecked = saved.StartInTray;
                keep.IsChecked = saved.CloseToTray;
                exit.IsChecked = !saved.CloseToTray;
                replay.IsEnabled = startInTray.IsEnabled = close.IsEnabled = enabled;
            }
            finally { syncingStartup = false; }
        }

        async Task Run(Func<Task<RecordingPreferenceResult>> action, bool readRegistration, string success)
        {
            if (busy || syncingStartup || !Admitted() || !access.Current()) { Render(); return; }
            busy = true;
            Render();
            try
            {
                var outcome = await action();
                ShowServiceResult(result, outcome.Accepted ? success : outcome.Message ?? "Startup change could not be confirmed.");
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Startup settings operation failed", ex);
                ShowServiceResult(result, "Startup settings could not be confirmed. Refresh and try again.");
            }
            finally
            {
                saved = access.ReadStartup();
                if (readRegistration)
                {
                    try { registration = Admitted() ? access.ReadRegistration() : null; }
                    catch (Exception ex)
                    {
                        Log.Failure(DiagnosticCategory.Settings, "Startup registration read failed", ex);
                        registration = new(false, null, "Registration could not be confirmed.");
                    }
                }
                busy = false;
                Render();
            }
        }

        Task Save(RecordingStartupPreferences requested)
        {
            var expected = saved;
            return Run(() => access.SaveStartup(expected, requested), false, "Startup preference saved.");
        }

        void RefreshRegistration()
        {
            if (busy || !Admitted() || !access.Current()) return;
            saved = access.ReadStartup();
            try { registration = access.ReadRegistration(); }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Startup registration read failed", ex);
                registration = new(false, null, "Registration could not be confirmed.");
            }
            Render();
        }
        // Registration is a read-only observation, not a startup change.
        // Check on visible entry; Refresh remains an explicit retry.
        registrationControls.Loaded += (_, _) => { if (registrationControls.IsVisible) RefreshRegistration(); };
        registrationControls.IsVisibleChanged += (_, _) => { if (registrationControls.IsLoaded && registrationControls.IsVisible) RefreshRegistration(); };
        refresh.Click += (_, _) => RefreshRegistration();
        registered.Click += async (_, _) =>
        {
            if (registration is not { Available: true, Registered: bool expected }) { Render(); return; }
            bool requested = registered.IsChecked == true;
            await Run(async () =>
            {
                if (!await access.Confirm("Change Windows startup?",
                        requested ? "Register Muninn to start when you sign in to Windows?" :
                            "Remove Muninn’s registration to start when you sign in to Windows?",
                        requested ? "Register" : "Remove registration", false, "ConfirmWindowsStartup") ||
                    !Admitted() || !access.Current())
                    return RecordingPreferenceResult.Rejected("Windows startup change canceled.");
                return await access.SaveRegistration(expected, requested);
            }, true, "Windows startup registration updated.");
        };
        replay.SelectionChanged += async (_, _) =>
        {
            if (!syncingStartup && replay.SelectedItem is ComboBoxItem item)
                await Save(saved with { ReplayAtWindowsStartup = (bool?)item.Tag });
        };
        startInTray.Click += async (_, _) => await Save(saved with { StartInTray = startInTray.IsChecked == true });
        keep.Checked += async (_, _) => { if (!syncingStartup) await Save(saved with { CloseToTray = true }); };
        exit.Checked += async (_, _) => { if (!syncingStartup) await Save(saved with { CloseToTray = false }); };
        Render();
    }

    internal static string RecordingDiagnosticsStatus(RecorderDiagnosticsSnapshot? snapshot) => snapshot switch
    {
        { Busy: true } => "Busy",
        { State: null } or null => "Unsupported or unavailable",
        { MasterEnabled: false } => "Off",
        { State: { Running: true, ReadyEpoch: not null } } => "Ready",
        { State: { Running: true, AwaitingFrames: true } } => UiText.Get("capture.quiet"),
        { State: { Running: true } } => "Filling",
        { State.Mode: RecordingMode.Recovering } => "Recovering",
        { State.Mode: RecordingMode.Armed } => "Armed",
        _ => "Unavailable",
    };

    internal static string RecordingDiagnosticsStats(RecorderDiagnosticsSnapshot? snapshot)
    {
        if (snapshot is not { Busy: false, Stats: { } measured }) return "Not reported";
        string target = snapshot.ActiveVideo is { Fps: > 0 } options
            ? $"{options.Fps} target fps" : "target fps unavailable";
        return $"{measured.Width} \u00d7 {measured.Height} \u00b7 {measured.Fps:N1} measured fps / {target}\n" +
            $"{measured.DroppedFrames:N0} dropped (total for this capture)\n" +
            $"{measured.BufferSeconds:N1} s of replay \u00b7 {measured.BufferBytes:N0} bytes";
    }

    internal static bool CanRetryRecording(RecorderDiagnosticsSnapshot? snapshot) =>
        snapshot is { Busy: false, MasterEnabled: true, State.Running: false };

    internal static async Task<RecordingPreferenceResult?> ApplyTimingSamplingAsync(
        bool expected, bool requested, Func<Task<bool>> confirm, Func<bool> admitted,
        Func<bool, bool, Task<RecordingPreferenceResult>> apply)
    {
        if (expected == requested || !admitted() || !await confirm() || !admitted()) return null;
        return await apply(expected, requested);
    }

    private void BuildDiagnosticBindings(SectionUi section, GroupUi connection, GroupUi logs, NativeSettingsServiceAccess access)
    {
        bool Admitted() => access.Admitted();
        RecorderDiagnosticsSnapshot? snapshot = null;
        bool busy = false, polling = false, snapshotLogEnabled = false, samplingOn = false;
        string? refreshFailure = null;
        var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(5),
        };

        var capture = StatusPill("DiagnosticsStatus:Capture", "Capture", out var captureValue);
        Row(connection, "Capture", "Armed waits for an authorized source. Ready means decodable replay was observed.", capture);
        var encoder = StatusPill("DiagnosticsStatus:Encoder", "Active encoder", out var encoderValue);
        Row(connection, "Encoder", "Encoder reported by the running graph.", encoder);
        var stats = RecordingStatus("DiagnosticsRecordingStats");
        Row(connection, "Recording statistics", "Resolution, frame rate, dropped frames and retained replay.", stats);
        var problem = RecordingStatus("DiagnosticsStatus:Lastproblem");
        Row(connection, "Last problem", "Recorder error or diagnostic read status.", problem);
        var refresh = ActionButton("Refresh from Muninn", "RefreshRecordingDiagnostics");
        Row(connection, "Refresh from Muninn", "Read current recorder status without starting recording.", refresh);
        var retry = ActionButton("Retry recording", "RetryRecordingDiagnostics");
        Row(connection, "Retry recording", "Retry with current capture permissions when no recording is active.", retry);
        var result = RecordingStatus("RecordingDiagnosticsResult");
        Row(connection, "Operation status", null, result);

        var timing = SwitchControl("Timing sampling", "RecordingTimingSampling", false, out var sampling);
        var timingState = RecordingStatus("RecordingTimingStatus");
        var timingControls = new StackPanel();
        timingControls.Children.Add(timing);
        timingControls.Children.Add(timingState);
        // Sampling that is on, or was requested, costs replay restarts: it is shown without opening Advanced.
        var timingRows = TechnicalGroup(section, "Logs", SettingsLayoutText.Get("layout.advanced.timing"), () => samplingOn);
        Row(timingRows, "Timing sampling", "Saved preference. Changing it can discard unsaved replay.", timingControls);
        var measurements = RecordingStatus("RecordingTimingMeasurements");
        Row(timingRows, "Timing measurements", "Video and last save timing when reported.", measurements);
        var logging = SwitchControl("Detailed logging", "RecordingDiagnosticLog", false, out var log);
        Row(logs, "Detailed logging", "Keep categorized events for this session.", logging);
        var refreshEvents = BuildDiagnosticEventPanel(logs, access);
        BuildDiagnosticHistoryPanel(logs, access);

        void Render()
        {
            bool enabled = Admitted() && !busy;
            if (!Admitted()) snapshot = null;
            bool current = snapshot is { Busy: false, State: not null };
            captureValue.Text = RecordingDiagnosticsStatus(snapshot);
            encoderValue.Text = EncoderLabel(snapshot?.ActiveEncoder);
            problem.Text = snapshot?.State?.Error ?? snapshot?.Message ?? refreshFailure ?? "Not reported";
            stats.Text = RecordingDiagnosticsStats(snapshot);
            measurements.Text = string.Join("\n", new[] { snapshot?.VideoTiming, snapshot?.LastSaveTiming }.OfType<string>());
            if (measurements.Text.Length == 0) measurements.Text = "Not reported";
            timing.Visibility = current ? Visibility.Visible : Visibility.Collapsed;
            sampling.IsChecked = snapshot?.SamplingRequested == true;
            timingState.Text = snapshot switch
            {
                { SamplingActive: true } => "Sampling active",
                { SamplingRequested: true, Busy: false, State: not null } => "Saved on · waiting for active sampling",
                { SamplingRequested: false, Busy: false, State: not null } => "Saved off",
                _ => "Sampling status unavailable",
            };
            sampling.IsEnabled = enabled && current;
            bool on = snapshot is { SamplingRequested: true } or { SamplingActive: true };
            if (on != samplingOn) { samplingOn = on; RefreshTechnical(section); }
            refresh.IsEnabled = enabled;
            retry.IsEnabled = enabled && CanRetryRecording(snapshot);
            snapshotLogEnabled = Admitted() && access.ReadLogEnabled();
            log.IsChecked = snapshotLogEnabled;
            log.IsEnabled = enabled;
            refreshEvents();
        }

        async Task Run(Func<Task>? action = null)
        {
            if (busy || !Admitted() || !access.Current()) return;
            busy = true;
            Render();
            try
            {
                if (action != null) await action();
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Recording diagnostic operation failed", ex);
                ShowServiceResult(result, "The operation could not be confirmed.");
            }
            finally
            {
                refreshFailure = null;
                try
                {
                    snapshot = Admitted() && access.Current() ? await access.ReadDiagnostics() : null;
                    if (!Admitted() || !access.Current()) snapshot = null;
                }
                catch (Exception ex)
                {
                    Log.Failure(DiagnosticCategory.Settings, "Recording diagnostic read failed", ex);
                    snapshot = null;
                    refreshFailure = "Could not refresh recorder status.";
                }
                finally
                {
                    busy = false;
                    Render();
                }
            }
        }

        Window? owner = null;
        void UpdatePolling()
        {
            bool active = IsLoaded && IsVisible && IsEnabled && owner?.WindowState != WindowState.Minimized &&
                (connection.Root.IsVisible || logs.Root.IsVisible) && selected == "diagnostics" && search.Text.Length == 0 && Admitted();
            if (active == polling) { if (!Admitted()) Render(); return; }
            polling = active;
            if (active) { timer.Start(); _ = Run(); }
            else { timer.Stop(); if (!Admitted()) Render(); }
        }

        recordingPageChanged += UpdatePolling;
        void WindowStateChanged(object? sender, EventArgs args) => UpdatePolling();
        Loaded += (_, _) =>
        {
            owner = Window.GetWindow(this);
            if (owner != null) owner.StateChanged += WindowStateChanged;
            UpdatePolling();
        };
        Unloaded += (_, _) =>
        {
            if (owner != null) owner.StateChanged -= WindowStateChanged;
            owner = null;
            polling = false;
            timer.Stop();
        };
        IsEnabledChanged += (_, _) => UpdatePolling();
        IsVisibleChanged += (_, _) => UpdatePolling();
        connection.Root.IsVisibleChanged += (_, _) => UpdatePolling();
        logs.Root.IsVisibleChanged += (_, _) => UpdatePolling();
        timer.Tick += async (_, _) =>
        {
            UpdatePolling();
            if (polling) await Run();
        };

        refresh.Click += async (_, _) => await Run();
        retry.Click += async (_, _) =>
        {
            if (!CanRetryRecording(snapshot)) return;
            await Run(async () =>
            {
                var outcome = await access.Retry();
                ShowServiceResult(result, outcome.Message ?? (outcome.Accepted ? "Retry requested." : "Retry rejected."));
            });
        };
        sampling.Click += async (_, _) =>
        {
            if (snapshot is not { Busy: false, State: not null } current || !sampling.IsEnabled) { Render(); return; }
            bool requested = sampling.IsChecked == true;
            await Run(async () =>
            {
                var outcome = await ApplyTimingSamplingAsync(current.SamplingRequested, requested,
                    () => current.State?.Running != true || current.Stats is { BufferSeconds: <= 0 } ? Task.FromResult(true) :
                        access.Confirm("Change timing sampling?",
                        "If recording is active, changing timing sampling restarts recording and discards unsaved replay. Save any replay you want to keep first.",
                        "Apply change", true, "ConfirmRecordingTimingSampling"),
                    () => Admitted() && access.Current(), access.SaveTiming);
                ShowServiceResult(result, outcome == null ? "Timing sampling change canceled." :
                    outcome.Accepted ? "Timing sampling preference saved." : outcome.Message ?? "Timing sampling change rejected.");
            });
        };
        log.Click += async (_, _) =>
        {
            bool expected = snapshotLogEnabled;
            bool requested = log.IsChecked == true;
            await Run(() =>
            {
                var outcome = access.SaveLogEnabled(expected, requested);
                ShowServiceResult(result, outcome.Message ?? (outcome.Accepted ? "Session logging updated." : "Logging change rejected."));
                return Task.CompletedTask;
            });
        };
        Render();
    }
}
