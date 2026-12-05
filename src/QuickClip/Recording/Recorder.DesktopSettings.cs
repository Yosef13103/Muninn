namespace QuickClip.Recording;

internal sealed partial class Recorder
{
    // The caller holds the recorder gate. Persist the candidate before publishing
    // the new policy; a failed disk write must not invalidate existing consent.
    internal static bool TryChangeDesktopPolicy(AppSettings settings,bool enabled,Func<bool,bool> save,Action revoke)
    {
        if(settings.DesktopCaptureEnabled==enabled)return true;
        if(!save(enabled))return false;
        if(!enabled)revoke();
        return true;
    }

    // Called off the UI thread. Capture the policy and graph state under the
    // same gate as mutations; enumeration cannot activate a recording graph.
    internal ManualDesktopStatus ReadManualDesktopStatus()
    {
        lock (_gate)
        {
            var settings = AppSettings.Current;
            var admission = ManualDesktopAdmission.Inspect(settings, AppProfile.IsPersonal && !AppSettings.SaveDisabled,
                CaptureEngine.IsAvailable, Monitors.List);
            return ManualDesktopStatus.Project(settings, admission, State, ManualDesktopRequested);
        }
    }

    internal ManualDesktopStatus ReadPersistentDesktopStatus()
    {
        lock (_gate)
        {
            return ManualDesktopStatus.ProjectPersistent(AppSettings.Current,
                AppProfile.IsPersonal && !AppSettings.SaveDisabled, CaptureEngine.IsAvailable, Monitors.List, State, _persistentDesktopActive);
        }
    }

    private bool _persistentDesktopActive;

    internal static MonitorInfo? PersistentDesktopTarget(AppSettings settings, IReadOnlyList<MonitorInfo> displays) =>
        settings.RecordingEnabled && settings.DesktopCaptureEnabled && settings.PersistentDesktopEnabled &&
        CaptureSourcePolicy.HasExplicitDisplayPermission(settings, settings.PersistentDesktopDisplay)
            ? Monitors.FindPhysicalDisplay(displays, settings.PersistentDesktopDisplay) : null;

    internal Task<bool> SetPersistentDesktopAsync(bool enabled, string? identity, int policyRevision, int disableRevision) => Task.Run(() =>
    {
        lock (_gate)
        {
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled) return false;
            var settings = AppSettings.Current;
            if (enabled && (string.IsNullOrWhiteSpace(identity) ||
                policyRevision != settings.ManualDesktopPolicyRevision || disableRevision != settings.RecordingDisableRevision ||
                !CaptureEngine.IsAvailable || !CaptureSourcePolicy.SupportsManualDesktop(settings.CaptureBackend) ||
                !CaptureSourcePolicy.HasExplicitDisplayPermission(settings, identity) ||
                Monitors.FindPhysicalDisplay(Monitors.List(), identity) == null)) return false;
            if (!settings.TrySave(desktopCaptureEnabled: enabled, persistentDesktopDisplay: enabled ? identity : "")) return false;
            Interlocked.Increment(ref _manualRequestSequence);
            _manualDisplay = null;
            _manualAuthorized.Clear();
            _persistentDesktopActive = false;
            _gameHandoff.Reset();
            if(settings.RecordingEnabled) ReconcilePersonal();
        }
        StateChanged?.Invoke(State);
        return true;
    });

    // AppHost must admit this through its existing serialized settings queue.
    internal Task<bool> SetDesktopCaptureEnabledAsync(bool enabled)=>Task.Run(()=>{
        lock(_gate)
        {
            if(!AppProfile.IsPersonal||AppSettings.SaveDisabled)return false;
            var settings=AppSettings.Current;
            if(!TryChangeDesktopPolicy(settings,enabled,value=>settings.TrySave(desktopCaptureEnabled:value),()=>{
                Interlocked.Increment(ref _manualRequestSequence);
                bool active=_manualDisplay!=null||_lifecycle.Mode==RecordingMode.ManualDesktop;
                _manualDisplay=null;
                _manualAuthorized.Clear();
                if(active)
                {
                    _gameHandoff.Reset();
                    ReconcilePersonal();
                }
            }))return false;
        }
        StateChanged?.Invoke(State);
        return true;
    });
}