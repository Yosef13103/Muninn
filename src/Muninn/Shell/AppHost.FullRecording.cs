using System.Windows.Threading;
using Muninn.NativeUi;
using Muninn.Recording;

namespace Muninn.Shell;

// Explicit Start/Stop. An idle recorder can borrow the approved primary display for this command only.
// An active graph remains bound to its own source and never falls back to a desktop.
internal sealed partial class AppHost
{
    private FullRecordingService? _fullRecording;
    private DispatcherTimer? _fullRecordingTimer;
    private string? _announcedRecording;

    /// <summary>Raised on the UI thread whenever the Record lane changes.</summary>
    internal event Action<FullRecordingStatus>? FullRecordingChanged;

    /// <summary>The service while commands are allowed (personal build, not closing); otherwise null.</summary>
    internal FullRecordingService? FullRecording =>
        AppProfile.IsPersonal && RecorderCommandsAllowed ? _fullRecording ??= CreateFullRecording() : null;

    internal FullRecordingStatus FullRecordingStatusNow => _desktopStart != null && _fullRecording?.Status.Active != true
        ? new() { Phase = FullRecordingPhase.Starting } : _fullRecording?.Status ?? FullRecordingStatus.Idle;

    internal bool OffersPrimaryRecording => RecorderCommandsAllowed && AppSettings.Current.RecordingEnabled &&
        DirectDesktop.CanOffer(Recorder.Instance.State) && CaptureEngine.IsAvailable;

    private FullRecordingService CreateFullRecording()
    {
        var storage = new FullRecordingStorage(() => Path.Combine(AppSettings.Current.ClipsFolder, "Recordings"),
            Path.Combine(AppProfile.LocalDirectory, "recording-journal"));
        var service = new FullRecordingService(new NativeFullRecordingBackend(), storage,
            () => FullRecordingAdmission.Evaluate(RecorderCommandsAllowed, CaptureEngine.IsAvailable,
                AppSettings.Current.RecordingEnabled, Recorder.Instance.State),
            () => Recorder.Instance.State.ReadyEpoch);
        // The service delivers changes in the order they happened and the dispatcher queue keeps that order.
        service.Changed += status => _dispatcher.BeginInvoke(() => OnFullRecordingChanged(status));
        return service;
    }

    /// <summary>The one command behind the pill button, the tray item and the hotkey.</summary>
    internal void ToggleFullRecording()
    {
        if (FullRecording is not { } service) return;
        var seen = service.Status;
        // The click is bound to what the user saw: the recording attempt to stop, or the one pending Start to run.
        if (_desktopStart != null) _desktopStart.Cancel();
        else if (seen.Active) _ = StopFullRecordingAsync(seen.Attempt);
        else if (_recordingDesktop != null) return; // The previous graph is being released.
        else if (OffersPrimaryRecording) _desktopTask = StartPrimaryRecordingAsync(service);
        else _ = StartFullRecordingAsync();
    }

    // The intent is claimed here on the calling thread. A second click while a Start is pending claims nothing and runs nothing.
    internal Task<FullRecordingStatus> StartFullRecordingAsync() =>
        FullRecording is not { } service ? Task.FromResult(FullRecordingStatus.Idle)
        : service.RequestStart() is not { } intent ? Task.FromResult(service.Status)
        : Observed(() => service.Start(intent), start: true);

    internal Task<FullRecordingStatus> StopFullRecordingAsync(long? attempt = null) =>
        _fullRecording is not { } service ? Task.FromResult(FullRecordingStatus.Idle)
        : Observed(() => attempt is { } bound ? service.Stop(bound) : service.Stop(), start: false);

    // The hotkey, tray and pill commands are fire and forget; a fault must still land in the log instead of vanishing.
    private static Task<FullRecordingStatus> Observed(Func<FullRecordingStatus> command, bool start) =>
        Task.Run(command).ContinueWith(task =>
        {
            if (task.IsFaulted && start) Log.Failure(DiagnosticCategory.Capture, "The recording start command failed", task.Exception!.GetBaseException());
            else if (task.IsFaulted) Log.Failure(DiagnosticCategory.Capture, "The recording stop command failed", task.Exception!.GetBaseException());
            return task.IsCompletedSuccessfully ? task.Result : FullRecordingStatus.Idle;
        }, TaskScheduler.Default);

    private int _fullRecordingPolling;

    // The tick only schedules: the native read and any finalization it triggers run off the UI thread, one at a time.
    private void PollFullRecording()
    {
        if (_fullRecording is not { } service || _recorderCommandsClosing || Interlocked.Exchange(ref _fullRecordingPolling, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try { service.Poll(); }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Capture, "Could not read the recording status", ex); }
            finally { Volatile.Write(ref _fullRecordingPolling, 0); }
        });
    }

    private void OnFullRecordingChanged(FullRecordingStatus status)
    {
        if (!status.Active && _fullRecording?.Status.Active != true && _desktopStart == null &&
            _recordingDesktop is { } desktop)
            _desktopTask = ReleasePrimaryAsync(desktop);
        // Callbacks arrive after the fact: the timer follows the service as it is now, never a status that was already
        // replaced, and never restarts once the app is closing.
        if (_fullRecording?.Status.Active == true && !_recorderCommandsClosing)
        {
            _fullRecordingTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background,
                (_, _) => PollFullRecording(), _dispatcher);
            _fullRecordingTimer.Start();
        }
        else _fullRecordingTimer?.Stop(); // nothing polls while no recording runs
        UpdateTooltip();
        FullRecordingChanged?.Invoke(status);
        // Announced with or without a window: a hotkey or tray start has no window to show its refusal or its result.
        AnnounceFullRecording(status);
    }

    // One durable Activity row and toast per outcome, worded from facts the native writer verified.
    private void AnnounceFullRecording(FullRecordingStatus status)
    {
        string? key = status.Phase switch
        {
            FullRecordingPhase.Saved or FullRecordingPhase.Failed or FullRecordingPhase.Interrupted =>
                $"{status.Attempt}|{status.Phase}|{status.Path}|{status.Detail}|{status.End}",
            FullRecordingPhase.Idle when status.End == FullRecordingEnd.Refused => $"{status.Attempt}|refused|{status.BlockedReasonKey}",
            _ => null,
        };
        if (key == null || key == _announcedRecording) return;
        _announcedRecording = key;
        var presentation = FullRecordingPresenter.Present(status, FullRecordingAdmission.Yes);
        switch (status.Phase)
        {
            case FullRecordingPhase.Saved:
                NotifySource(RecordingText.Get("recording.toast.saved"),
                    $"{presentation.Label} · {System.IO.Path.GetFileName(status.Path)}");
                break;
            case FullRecordingPhase.Failed or FullRecordingPhase.Interrupted:
                NotifySource(RecordingText.Get(status.Phase == FullRecordingPhase.Failed ? "recording.toast.failed" : "recording.lane.interrupted.detail"),
                    presentation.Label + (status.Path == null ? "" : " · " + System.IO.Path.GetFileName(status.Path)));
                break;
            default:
                NotifySource(RecordingText.Get("recording.toast.refused"),
                    RecordingText.Get(status.BlockedReasonKey ?? "recording.blocked.notready"));
                break;
        }
    }

    private void RecoverFullRecordings()
    {
        if (_readOnlyPreview || FullRecording is not { } service) return;
        try
        {
            service.RecoverInterrupted();
            if (service.UnresolvedJournals > 0)
                Log.Event(DiagnosticCategory.Capture, "Recording journals were left untouched: not trusted or not safely resolvable",
                    DiagnosticSeverity.Warning, service.UnresolvedJournals);
        }
        catch (Exception ex) { Log.Failure(DiagnosticCategory.Capture, "Could not check for an interrupted recording", ex); }
    }

    // A quit cancels a Start that is still pending, lets one already at the writer's door finish, then finalizes the
    // recording this host owns as a user stop, all before the capture engine is torn down.
    private async Task FinishFullRecordingForShutdownAsync()
    {
        _fullRecordingTimer?.Stop();
        _desktopStart?.Cancel();
        await _desktopTask;
        if (_fullRecording is { } service) await Task.Run(service.Close);
        if (_recordingDesktop is { } desktop) await ReleasePrimaryAsync(desktop);
    }
}
