namespace QuickClip.Recording;

/// <summary>
/// A completed, exact native snapshot which passed live source authorization.
/// Capture permission is never renewed here. Only an explicitly ordinary and
/// successful retirement can transfer that snapshot to the publication phase.
/// All access is under the recorder gate.
/// </summary>
internal sealed class CompletedReplayPublication
{
    internal ReplayAdmissionOrder.Boundary Boundary { get; }
    private readonly RecordingMode _mode;
    private readonly string _display;
    private readonly bool _explicitDisplay;
    private readonly bool _obs;
    private bool _ordinaryStopped;

    internal CompletedReplayPublication(ReplayAdmissionOrder.Boundary boundary, RecordingMode mode,
        string display, bool explicitDisplay, bool obs)
    {
        Boundary = boundary;
        _mode = mode;
        _display = display;
        _explicitDisplay = explicitDisplay;
        _obs = obs;
    }

    private bool _retired;
    internal void Retire(bool ordinary, bool released)
    {
        if (_retired) return;
        _retired = true;
        _ordinaryStopped = ordinary && released;
    }

    internal bool CanPublishAfterStop(AppSettings settings) =>
        _ordinaryStopped && Boundary.Session != Guid.Empty &&
        _mode is RecordingMode.GameTriggered or RecordingMode.ManualDesktop &&
        Boundary.Current(settings) &&
        (!_explicitDisplay || CaptureSourcePolicy.HasExplicitDisplayPermission(settings, _display)) &&
        Recorder.MaySaveFromDisplay(settings, _mode, _display, manualGranted: true, legacyObsRequested: _obs);
}
