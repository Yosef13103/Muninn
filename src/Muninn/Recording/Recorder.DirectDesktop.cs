namespace Muninn.Recording;

// One explicit Record command may borrow the idle graph. It cannot grant a display,
// change the replay preference, follow another primary, or replace an active graph.
internal sealed record DirectDesktop(AppSettings Settings, int Revision, int Policy, MonitorInfo Display)
{
    internal static bool CanOffer(RecorderState state) =>
        state is { Running: false, Mode: RecordingMode.Armed, Error: null, DisplayDenied: false };

    internal static DirectDesktop? Select(AppSettings settings, int revision, int policy, IReadOnlyList<MonitorInfo> displays)
    {
        var primary = displays.Where(m => m.IsPrimary).Take(2).ToArray();
        if (primary.Length != 1 || primary[0].CaptureIdentity is not { } identity ||
            Monitors.FindPhysicalDisplay(displays, identity) != primary[0]) return null;
        var request = new DirectDesktop(settings, revision, policy, primary[0]);
        return request.Current(settings) ? request : null;
    }

    internal bool Current(AppSettings settings) =>
        ReferenceEquals(Settings, settings) && settings.RecordingEnabled &&
        settings.RecordingDisableRevision == Revision && settings.ManualDesktopPolicyRevision == Policy &&
        Display.CaptureIdentity is { } id && CaptureSourcePolicy.HasExplicitDisplayPermission(settings, id);

    internal bool OwnsSource(AppSettings settings, RecordingMode mode, string? identity, string? device) =>
        mode == RecordingMode.ManualDesktop && Current(settings) &&
        StringComparer.OrdinalIgnoreCase.Equals(Display.CaptureIdentity, identity) &&
        StringComparer.OrdinalIgnoreCase.Equals(Display.DeviceName, device);
}

internal sealed partial class Recorder
{
    private DirectDesktop? _directDesktop;

    internal bool BeginDirectDesktop(DirectDesktop request, CancellationToken cancellation)
    {
        lock (_gate)
        {
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled || _ownedFixture != null ||
                _poll == null || _manualDisplay != null || _directDesktop != null || _observedGame != null ||
                !DirectDesktop.CanOffer(State) || !request.Current(AppSettings.Current) ||
                !CaptureSourcePolicy.SupportsManualDesktop(request.Settings.CaptureBackend) ||
                DirectDesktop.Select(request.Settings, request.Revision, request.Policy, Monitors.List()) != request ||
                cancellation.IsCancellationRequested) return false;
            _directDesktop = request;
            ReconcilePersonal();
            return OwnsDirectDesktop(request);
        }
    }

    internal bool OwnsDirectDesktop(DirectDesktop request) =>
        ReferenceEquals(Volatile.Read(ref _directDesktop), request) && IsRunning &&
        request.OwnsSource(AppSettings.Current, _lifecycle.Mode, _captureDisplayIdentity, _captureDevice);

    internal void EndDirectDesktop(DirectDesktop request)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_directDesktop, request)) return;
            _directDesktop = null;
            if (_lifecycle.Mode == RecordingMode.ManualDesktop) _lifecycle.InvalidateGraph();
            if (_poll != null && AppSettings.Current.RecordingEnabled) ReconcilePersonal();
        }
        StateChanged?.Invoke(State);
    }
}
