namespace QuickClip.Recording;

internal sealed partial class Recorder
{
    // UI observations are not consent for an identity that has disconnected or
    // moved. Re-enumerate under the same gate as capture source reconciliation.
    internal Task<bool> SetDisplayPermissionAsync(string identity, bool allow) => Task.Run(() =>
    {
        lock (_gate)
        {
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled) return false;
            if (!TrySetConnectedDisplayPermission(AppSettings.Current, identity, allow,
                allow ? Monitors.List() : [], settings => settings.TrySave())) return false;
            ReconcilePersonal();
            if (AppSettings.Current.RecordingEnabled && _poll == null) StartPolling();
        }
        StateChanged?.Invoke(State);
        return true;
    });

    internal static bool TrySetConnectedDisplayPermission(AppSettings settings, string identity, bool allow,
        IReadOnlyList<MonitorInfo> connected, Func<AppSettings, bool> save)
    {
        if (string.IsNullOrWhiteSpace(identity)) return false;
        // Revocation remains possible after unplugging the display.
        if (allow && Monitors.FindPhysicalDisplay(connected, identity) == null) return false;
        return TryUpdateDisplayPermission(settings, s => CaptureSourcePolicy.SetDisplayPermission(s, identity, allow), save);
    }

    internal Task<bool> SelectManualTargetAsync(string? identity) => Task.Run(() =>
    {
        lock (_gate)
        {
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled) return false;
            var settings = AppSettings.Current;
            if (identity == null) return CaptureSourcePolicy.TryClearManualTarget(settings, s => s.TrySave());
            if (Monitors.FindPhysicalDisplay(Monitors.List(), identity) is not { } display) return false;
            return CaptureSourcePolicy.TrySelectManualTarget(settings, display, s => s.TrySave());
        }
    });

    internal Task<bool> SetManualCaptureMethodAsync(CaptureEngine.MonitorBackend method) => Task.Run(() =>
    {
        lock (_gate)
        {
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled) return false;
            var settings = AppSettings.Current;
            if (!TrySetManualCaptureMethod(settings, method, s => s.TrySave())) return false;
        }
        StateChanged?.Invoke(State);
        return true;
    });

    internal static bool TrySetManualCaptureMethod(AppSettings settings, CaptureEngine.MonitorBackend method,
        Func<AppSettings, bool> save, bool? monitorWgcAvailable = null)
    {
        if (!CaptureSourcePolicy.SupportsManualDesktop(method, monitorWgcAvailable)) return false;
        var previous = settings.CaptureBackend;
        if (previous == method) return true;
        try
        {
            settings.CaptureBackend = method;
            if (save(settings))
            {
                // Next deliberate start only. An earlier queued request must not
                // silently use the newly selected method.
                settings.InvalidateManualDesktopIntents();
                return true;
            }
        }
        catch
        {
            settings.CaptureBackend = previous;
            throw;
        }
        settings.CaptureBackend = previous;
        return false;
    }

    internal Task<bool> RequireExplicitDisplayPermissionsAsync() => Task.Run(() =>
    {
        lock (_gate)
        {
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled) return false;
            var settings = AppSettings.Current;
            if (!TryUpdateDisplayPermission(settings, s => s.AllowRecordingDisplaysByDefault = false,
                s => s.TrySave())) return false;
            ReconcilePersonal();
            if (settings.RecordingEnabled && _poll == null) StartPolling();
        }
        StateChanged?.Invoke(State);
        return true;
    });
}
