using Muninn.NativeUi;
using Muninn.Recording;

namespace Muninn.Shell;

internal sealed partial class AppHost
{
    private CancellationTokenSource? _desktopStart;
    private DirectDesktop? _recordingDesktop;
    private Task _desktopTask = Task.CompletedTask;

    private async Task StartPrimaryRecordingAsync(FullRecordingService service)
    {
        var settings = AppSettings.Current;
        int revision = settings.RecordingDisableRevision, policy = settings.ManualDesktopPolicyRevision;
        using var cancel = _desktopStart = new CancellationTokenSource();
        var recorder = Recorder.Instance;
        void Refuse(string reason)
        {
            if (RecorderCommandsAllowed && !cancel.IsCancellationRequested)
                NotifySource(RecordingText.Get("recording.toast.refused"), RecordingText.Get(reason));
        }
        try
        {
            FullRecordingChanged?.Invoke(FullRecordingStatusNow);
            var desktop = await Task.Run(() => DirectDesktop.Select(settings, revision, policy, Monitors.List()));
            if (desktop == null) { Refuse("recording.primary.permission"); return; }
            if (!RecorderCommandsAllowed || cancel.IsCancellationRequested) return;
            _recordingDesktop = desktop;
            if (!await Task.Run(() => recorder.BeginDirectDesktop(desktop, cancel.Token)))
            { Refuse("recording.primary.failed"); return; }

            // Wait for the first authorized video epoch, never the full replay duration.
            long until = Environment.TickCount64 + 10000;
            while (recorder.OwnsDirectDesktop(desktop) && recorder.Feedback == null && Environment.TickCount64 < until)
                await Task.Delay(40, cancel.Token);
            if (cancel.IsCancellationRequested || !RecorderCommandsAllowed) return;
            if (!recorder.OwnsDirectDesktop(desktop) || recorder.Feedback is not { } ready ||
                ready.Mode != RecordingMode.ManualDesktop || service.RequestStart() is not { } intent)
            { Refuse("recording.primary.failed"); return; }

            var result = await Observed(() => service.Start(intent, () => !cancel.IsCancellationRequested &&
                recorder.OwnsDirectDesktop(desktop) && intent.ReadyEpoch == ready.Epoch), start: true);
            if (cancel.IsCancellationRequested && result.Active)
                await StopFullRecordingAsync(result.Attempt);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Capture, "Primary display recording could not start", ex);
            Refuse("recording.primary.failed");
        }
        finally
        {
            _desktopStart = null;
            if (!service.Status.Active && _recordingDesktop is { } desktop)
                await ReleasePrimaryAsync(desktop);
            if (!_recorderCommandsClosing) FullRecordingChanged?.Invoke(FullRecordingStatusNow);
        }
    }

    private async Task ReleasePrimaryAsync(DirectDesktop desktop)
    {
        try { await Task.Run(() => Recorder.Instance.EndDirectDesktop(desktop)); }
        catch (Exception ex) { Log.Failure(DiagnosticCategory.Capture, "Primary recording cleanup failed", ex); }
        finally { if (ReferenceEquals(desktop, _recordingDesktop)) _recordingDesktop = null; }
    }
}
