using QuickClip.Discovery;

namespace QuickClip.Recording;

internal sealed partial class Recorder
{
    private UtilityTarget? _utilityActive;
    private readonly UtilityRetryCooldown _utilityRetry = new();

    private CaptureDisplay? UtilityDisplay(AppSettings settings, WindowOwner owner, IReadOnlyList<MonitorInfo> displays)
    {
        string? device = Monitors.ForWindow(owner);
        var display = displays.FirstOrDefault(m => StringComparer.OrdinalIgnoreCase.Equals(m.DeviceName,device));
        return display?.CaptureIdentity is { } identity && CaptureSourcePolicy.AllowsRecordingDisplay(settings,identity)
            ? new(display.DeviceName,identity) : null;
    }

    private (UtilityTarget? Target, bool CoolingDown) ChooseUtility(AppSettings settings, bool higherPriority, IReadOnlyList<UtilityRule> rules,
        Func<IReadOnlyList<MonitorInfo>> displays)
    {
        if (higherPriority || !settings.RecordingEnabled || !CaptureSourcePolicy.GameWindowOptionsAvailable ||
            !rules.Any(r => r.Id != Guid.Empty && r.Enabled)) return (null, false);
        bool coolingDown = false;
        var target = UtilityRecordingPolicy.Select(rules,true,false,true,GameDetector.ReadPassiveWindows(),
            _utilityActive?.Owner,GameDetector.IsObservableOwner,GameDetector.IsForegroundOwner,GameCatalogRuntime.Match,
            owner => UtilityDisplay(settings,owner,displays()),
            candidate =>
            {
                if (_ownedFixture is { } fixture && !OwnedUtilityFixtureScope.ExactTarget(fixture.Target, candidate))
                    return false;
                bool allowed = _utilityRetry.Allows(candidate);
                coolingDown |= !allowed;
                return allowed;
            });
        return (target, coolingDown);
    }

    private bool UtilityStillAllowed(AppSettings settings, UtilityTarget target)
    {
        if (_ownedFixture is { } fixture &&
            (!OwnedUtilityFixtureScope.ExactTarget(fixture.Target, target) || !FixtureCurrent(fixture, settings))) return false;
        var rule = UtilityRecordingPolicy.Get(settings).FirstOrDefault(r => r.Id == target.Rule.Id);
        if (rule == null || rule != target.Rule || !rule.Enabled || !settings.RecordingEnabled || _manualDisplay != null ||
            _observedGame != null || !OwnedUtilityFixtureScope.WindowRouteAvailable(
                CaptureSourcePolicy.GameWindowOptionsAvailable, _ownedFixture != null, Environment.OSVersion.Version.Build) ||
            !GameDetector.IsObservableOwner(target.Owner)) return false;
        string? path = ProcessScan.ExePath(target.Owner.ProcessId);
        bool foreground = GameDetector.IsForegroundOwner(target.Owner);
        return StringComparer.OrdinalIgnoreCase.Equals(path,rule.Executable) &&
            (rule.Condition != UtilityCondition.ForegroundOnly || foreground) &&
            UtilityRecordingPolicy.CanUse(GameCatalogRuntime.Match(path!,foreground).Kind) &&
            UtilityDisplay(settings,target.Owner,Monitors.List()) == target.Display;
    }

    private void MarkUtilityFailed(UtilityTarget target) => _utilityRetry.MarkFailed(target);

    // True means an admitted start actually failed, not merely that no app was eligible.
    private bool ReconcileUtility(AppSettings settings, UtilityTarget? desired)
    {
        if (_utilityActive != null && (_utilityActive != desired || !UtilityStillAllowed(settings,_utilityActive))) StopGraph();
        if (desired == null || IsRunning || _lifecycle.Mode != RecordingMode.Armed ||
            !UtilityStillAllowed(settings,desired)) return false;
        var result = StartCore(desired.Display.Device,CaptureEngine.MonitorBackend.GameWindowGraphics,
            desired.Display.Identity,desired.Owner,utility:true);
        if (result.Error != null || !IsRunning)
        {
            MarkUtilityFailed(desired);
            Error = result.Error ?? "Application capture could not start.";
            return true;
        }
        _utilityActive = desired;
        if (!UtilityStillAllowed(settings,desired)) { StopGraph(); return false; }
        _sessionGame = desired.Rule.Name;
        _sessionGameId = null;
        _sessionGameExecutable = null;
        _sessionDisplay = desired.Display.Device;
        return false;
    }

    internal Task<bool> SetUtilityRulesAsync(UtilityRule[] expected, UtilityRule[] requested) => Task.Run(() =>
    {
        lock (_gate)
        {
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled) return false;
            var settings = AppSettings.Current;
            if (!UtilityRecordingPolicy.TryUpdate(settings,expected,requested,s=>s.TrySave())) return false;
            _utilityRetry.Clear();
            ReconcilePersonal();
            if (settings.RecordingEnabled && _poll == null) StartPolling();
        }
        StateChanged?.Invoke(State);
        return true;
    });
}
