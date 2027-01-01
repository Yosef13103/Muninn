using Muninn.Shell;

namespace Muninn.Recording;

/// <summary>One preferred-capture session: verified owner, catalog game, exact physical display and the capture
/// settings that shape the plan. Any difference starts a fresh session with no sticky carry-over.</summary>
internal readonly record struct GameCaptureKey(WindowOwner Owner, string? GameId, string DisplayIdentity, string Device,
    AutomaticGameCaptureSource Source, AutomaticObsFallback? Fallback);

internal sealed record GameCaptureRun(string? Error, CaptureEngine.MonitorBackend? Adopted, CaptureEngine.MonitorBackend Preferred,
    CaptureFallbackNotice Notice, string? HookRefusal);

internal static class GameCaptureRouting
{
    /// <summary>Delivery loss must persist this long beyond CaptureHealthSignal's own debounce before a route retires.</summary>
    internal const long SustainedLossMs = 10_000;

    /// <summary>Automatic and a user-selected OBS preference use routed attempts. The legacy OBS fixture trial keeps its
    /// fail-closed route; window-only, display-fallback and display sources keep their existing routes.</summary>
    internal static bool Routes(AutomaticGameCaptureSource source, bool legacyObsRequested) => !legacyObsRequested &&
        source is AutomaticGameCaptureSource.Automatic or AutomaticGameCaptureSource.ObsGameHook;

    /// <summary>Only Automatic with the unsaved default or a saved whole-display choice may widen to a display, and that
    /// display must still be individually allowed when the route is attempted.</summary>
    internal static bool MayWiden(AutomaticGameCaptureSource source, AutomaticObsFallback? fallback) =>
        source == AutomaticGameCaptureSource.Automatic && (fallback is null or AutomaticObsFallback.WholeDisplay);

    /// <summary>Automatic tries OBS first. Only a permitted same-window probe can distinguish frozen hook
    /// content from a static scene. Windows 10 excludes WGC from Automatic, including those probes.
    /// A saved "no fallback" keeps its OBS-only meaning; an invalid saved value plans nothing.
    /// Explicit OBS ignores the saved Automatic fallback and attempts OBS alone.</summary>
    internal static CaptureEngine.MonitorBackend[] Plan(AutomaticGameCaptureSource source, AutomaticObsFallback? fallback, bool windowAvailable)
    {
        static CaptureEngine.MonitorBackend[] R(params CaptureEngine.MonitorBackend[] routes) => routes;
        const CaptureEngine.MonitorBackend obs = CaptureEngine.MonitorBackend.ObsGame;
        const CaptureEngine.MonitorBackend window = CaptureEngine.MonitorBackend.GameWindowGraphics;
        const CaptureEngine.MonitorBackend display = CaptureEngine.MonitorBackend.MonitorOnlyDuplication;
        if (source == AutomaticGameCaptureSource.ObsGameHook) return R(obs);
        if (source != AutomaticGameCaptureSource.Automatic ||
            fallback is { } saved && (!Enum.IsDefined(saved) || saved == AutomaticObsFallback.Unknown))
            return R();
        if (fallback == AutomaticObsFallback.None) return R(obs);
        bool widen = MayWiden(source, fallback);
        if (!windowAvailable) return widen ? R(obs, display) : R(obs);
        return widen ? R(obs, window, display) : R(obs, window);
    }

    internal static string? NoticeText(CaptureFallbackNotice notice, CaptureEngine.MonitorBackend preferred, CaptureEngine.MonitorBackend? adopted) =>
        notice switch
        {
            CaptureFallbackNotice.PreferredUnavailable when adopted is { } actual =>
                $"{Name(preferred)} didn't start for this game. Recording the same game window with {Name(actual)} until the game or capture settings change.",
            CaptureFallbackNotice.WholeDisplayFallback =>
                "Game-window capture didn't start. Recording the entire individually allowed display with Desktop Duplication; anything visible on that display is included.",
            _ => null,
        };

    internal static string Name(CaptureEngine.MonitorBackend route) => route switch
    {
        CaptureEngine.MonitorBackend.ObsGame => "OBS game capture",
        CaptureEngine.MonitorBackend.GameWindowGraphics => "Windows Graphics Capture",
        CaptureEngine.MonitorBackend.MonitorOnlyDuplication => "Desktop Duplication",
        _ => "The preferred capture method",
    };
}

/// <summary>
/// Owns the <see cref="PreferredCaptureAttempt"/> for one <see cref="GameCaptureKey"/>. Refused routes stay skipped
/// within an attempt; a route retired by a trusted delivery verdict stays retired for the whole key, across lifecycle
/// restarts. A key change starts a fresh session. Hooks are rebound on every call so each start revalidates the current
/// activation. Not thread-safe; the Recorder serializes calls.
/// </summary>
internal sealed class GameCaptureSessions(
    Func<AutomaticObsFallback?, bool, CaptureEngine.MonitorBackend[]>? planAutomaticRoutes = null)
{
    private GameCaptureKey? _key;
    private PreferredCaptureAttempt? _attempt;
    private readonly HashSet<CaptureEngine.MonitorBackend> _retired = [];
    private bool _noticeShown;
    private long _lossSince = -1;
    private Func<bool> _target = () => false;
    private Func<CaptureEngine.MonitorBackend, bool> _authorized = _ => false;
    private Func<CaptureEngine.MonitorBackend, CaptureEngine.StartResult> _start = _ => new("No capture start is bound.");
    private Action<CaptureEngine.MonitorBackend> _stop = _ => { };

    internal long Serial { get; private set; }
    internal long Graph { get; private set; }
    internal CaptureEngine.MonitorBackend? Active => _attempt?.ActiveBackend;
    internal IReadOnlyCollection<CaptureEngine.MonitorBackend> Retired => _retired;

    internal GameCaptureRun Run(GameCaptureKey key, bool windowAvailable, Func<bool> targetIsCurrent,
        Func<CaptureEngine.MonitorBackend, bool> isAuthorized, Func<CaptureEngine.MonitorBackend, CaptureEngine.StartResult> start,
        Action<CaptureEngine.MonitorBackend> stop)
    {
        (_target, _authorized, _start, _stop) = (targetIsCurrent, isAuthorized, start, stop);
        if (_key != key)
        {
            _attempt?.Close();
            (_key, _attempt, _noticeShown, _lossSince) = (key, null, false, -1);
            (_contentProbe, _contentProbeAfterMs, _contentBackoffMs) = (null, 0, ContentProbeBackoffMs);
            _retired.Clear();
            Serial++;
        }
        var full = key.Source == AutomaticGameCaptureSource.Automatic && planAutomaticRoutes != null
            ? planAutomaticRoutes(key.Fallback, windowAvailable)
            : GameCaptureRouting.Plan(key.Source, key.Fallback, windowAvailable);
        CaptureEngine.MonitorBackend? explicitPreference = key.Source == AutomaticGameCaptureSource.ObsGameHook
            ? CaptureEngine.MonitorBackend.ObsGame : null;
        var preferred = explicitPreference ?? (full.Length > 0 ? full[0] : CaptureEngine.MonitorBackend.ObsGame);
        if (_attempt is null || _attempt.State is CaptureAttemptState.Closed or CaptureAttemptState.Exhausted)
        {
            var plan = full.Where(route => !_retired.Contains(route)).ToArray();
            if (plan.Length == 0)
                return new(full.Length == 0
                    ? "The saved game capture settings do not permit any capture method. Choose a method in Capture & displays."
                    : "No permitted capture method kept delivering video for this game. Restart the game or choose another capture method.",
                    null, preferred, CaptureFallbackNotice.None, null);
            if (!PreferredCaptureAttempt.TryCreate(plan, explicitPreference,
                    new(() => _target(), route => _authorized(route), route => _start(route), route => _stop(route)),
                    out var created, out var error))
                return new(error, null, preferred, CaptureFallbackNotice.None, null);
            _attempt = created;
        }
        // Run is only called to start a graph; an attempt still marked active is stale.
        _attempt.Detach();
        var outcome = _attempt.RunPass();
        var hook = outcome.Attempts.FirstOrDefault(a => a.Backend == CaptureEngine.MonitorBackend.ObsGame &&
            a.Step != CaptureAttemptStep.Adopted).Error;
        if (outcome.Status == CaptureAttemptStatus.Adopted)
        {
            if (outcome.Active == CaptureEngine.MonitorBackend.ObsGame)
                Log.Event(DiagnosticCategory.Capture, "OBS game capture adopted");
            Graph++;
            _lossSince = -1;
            // A retry plan omits retired routes. Compare scope against the original preference.
            var notice = _noticeShown ? CaptureFallbackNotice.None :
                PreferredCaptureAttempt.NoticeFor(explicitPreference.HasValue, preferred, outcome.Active);
            if (notice != CaptureFallbackNotice.None) _noticeShown = true;
            return new(null, outcome.Active, preferred, notice, hook);
        }
        var reason = outcome.Error ?? outcome.Attempts.LastOrDefault(a => a.Error != null).Error ??
            "No permitted capture method could start for this game.";
        return new(reason, null, preferred, CaptureFallbackNotice.None, hook);
    }

    /// <summary>The caller stopped the graph for a reason that is not a delivery verdict; the route may start again.</summary>
    internal void Detach() => _attempt?.Detach();

    /// <summary>Retires the active route on sustained delivery loss: CaptureHealthSignal must report missing frames with
    /// both missed timeline slots and low throughput in the current reading for <see cref="GameCaptureRouting.SustainedLossMs"/>,
    /// for the same owner and display, while the window is drawable and authorization is current, and an untried permitted
    /// alternative must remain. Repeated identical frames (static or paused content) and generic interruption never qualify.
    /// Stop runs before this returns for a retired route. Explicit OBS instead returns its failed route for a
    /// same-backend retry through the lifecycle, without retiring it.</summary>
    internal CaptureEngine.MonitorBackend? ObserveDelivery(long nowMs, CaptureHealthState state, CaptureHealthReading? reading,
        bool drawable, bool authorized, WindowOwner owner, string displayIdentity)
    {
        if (_attempt?.ActiveBackend is not { } route || _key is not { } key || key.Owner != owner ||
            !string.Equals(key.DisplayIdentity, displayIdentity, StringComparison.OrdinalIgnoreCase))
        {
            _lossSince = -1;
            return null;
        }
        bool loss = state == CaptureHealthState.MissingFrames && reading is { SlotLoss: true, LowThroughput: true };
        if (!loss || !drawable || !authorized)
        {
            _lossSince = -1;
            return null;
        }
        if (_lossSince < 0 || nowMs < _lossSince) _lossSince = nowMs;
        if (nowMs - _lossSince < GameCaptureRouting.SustainedLossMs) return null;
        var target = new CaptureRecoveryPolicy.Target(new(Serial, Graph, 0), owner, displayIdentity);
        long nowUs = nowMs * 1000;
        if (CaptureRecoveryPolicy.Assess(target, nowUs, authorized, drawable, recoveryAttempted: false,
                delivery: new(target, nowUs, true)) != CaptureRecoveryPolicy.Verdict.SustainedDeliveryLoss)
            return null;
        if (key.Source == AutomaticGameCaptureSource.ObsGameHook)
        {
            _lossSince = -1;
            return route;
        }
        // Never retire the last permitted method; recording continues and the HUD keeps showing missing frames.
        if (!_attempt.Plan.Any(r => r != route && _attempt.FailureOf(r) is null && !_retired.Contains(r) && _authorized(r)))
            return null;
        var outcome = _attempt.Retire(route, CaptureDeliveryVerdict.SustainedDeliveryFailure);
        _lossSince = -1;
        if (outcome.Status is not (CaptureAttemptStatus.Retired or CaptureAttemptStatus.ReleaseUnconfirmed)) return null;
        _retired.Add(route);
        return route;
    }

    internal const long ContentProbeBackoffMs = 60_000, ContentProbeMaxBackoffMs = 600_000;
    internal const int ContentProbeDurationMs = 3_500;
    private Task<CaptureRecoveryPolicy.Verdict>? _contentProbe;
    private (long Serial, long Graph) _contentProbeFor;
    private long _contentProbeAfterMs, _contentBackoffMs = ContentProbeBackoffMs;
    internal bool ContentProbePending => _contentProbe is { IsCompleted: false };

    /// <summary>Retires an adopted OBS hook whose published content stayed identical while an independent, bounded
    /// Windows Graphics Capture sample of the same authorized game window kept changing (<see cref="CaptureRecoveryPolicy"/>
    /// ConfirmedStaleContent). Runs only while that same-window route is permitted, authorized, untried and unretired, so
    /// it never widens scope and never retires the last method. Genuinely static content yields no probe motion and only
    /// backs off (1 to 10 minutes). The probe runs off the caller's thread; its verdict applies only to the graph that
    /// started it. Returns the retired route once; the caller restarts through its lifecycle.</summary>
    internal CaptureEngine.MonitorBackend? ObserveContent(long nowMs, bool drawable, WindowOwner owner, string displayIdentity,
        Func<(long ReadUs, CaptureEngine.ObsContentHealth Health)?> read,
        Func<CaptureRecoveryPolicy.Target, CaptureRecoveryPolicy.Motion?> probe)
    {
        const CaptureEngine.MonitorBackend route = CaptureEngine.MonitorBackend.ObsGame;
        const CaptureEngine.MonitorBackend window = CaptureEngine.MonitorBackend.GameWindowGraphics;
        if (_attempt is not { ActiveBackend: route } attempt || _key is not { } key || key.Owner != owner ||
            !string.Equals(key.DisplayIdentity, displayIdentity, StringComparison.OrdinalIgnoreCase))
        {
            _contentProbe = null;
            return null;
        }
        bool permitted = drawable && attempt.Plan.Contains(window) && attempt.FailureOf(window) is null &&
            !_retired.Contains(window) && _authorized(route) && _authorized(window);
        if (_contentProbe is { } pending)
        {
            if (!pending.IsCompleted) return null;
            _contentProbe = null;
            var verdict = pending.IsCompletedSuccessfully ? pending.Result : CaptureRecoveryPolicy.Verdict.Observe;
            if (verdict == CaptureRecoveryPolicy.Verdict.ConfirmedStaleContent && permitted && _contentProbeFor == (Serial, Graph))
            {
                var outcome = attempt.Retire(route, CaptureDeliveryVerdict.ConfirmedStaleContent);
                if (outcome.Status is not (CaptureAttemptStatus.Retired or CaptureAttemptStatus.ReleaseUnconfirmed)) return null;
                _retired.Add(route);
                // The caller states the specific reason. A later switch to an entire display still needs a notice.
                return route;
            }
            _contentProbeAfterMs = nowMs + _contentBackoffMs;
            _contentBackoffMs = Math.Min(_contentBackoffMs * 2, ContentProbeMaxBackoffMs);
            return null;
        }
        if (!permitted || nowMs < _contentProbeAfterMs || read() is not { } latest) return null;
        var h = latest.Health;
        var target = new CaptureRecoveryPolicy.Target(new(h.Session, h.Source, h.Generation), owner, displayIdentity);
        if (CaptureRecoveryPolicy.Assess(target, latest.ReadUs, true, drawable, false, new(target, latest.ReadUs, h)) !=
            CaptureRecoveryPolicy.Verdict.ProbeWindowMotion)
            return null;
        _contentProbeFor = (Serial, Graph);
        _contentProbe = Task.Run(() =>
        {
            if (Read(read, target) is not { } before) return CaptureRecoveryPolicy.Verdict.Observe;
            var motion = probe(target);
            if (motion is null || Read(read, target) is not { } after) return CaptureRecoveryPolicy.Verdict.Observe;
            return CaptureRecoveryPolicy.Assess(target, after.ReadUs, true, true, false, after, null, before, motion);
        });
        return null;
    }

    // The native read is try-lock only; retry briefly and bind the reading to the probed epoch.
    private static CaptureRecoveryPolicy.Reading? Read(Func<(long ReadUs, CaptureEngine.ObsContentHealth Health)?> read,
        CaptureRecoveryPolicy.Target target)
    {
        for (int i = 0; i < 10; i++)
        {
            if (read() is { } r)
                return r.Health.Session == target.Epoch.Session && r.Health.Source == target.Epoch.Source &&
                    r.Health.Generation == target.Epoch.Generation ? new(target, r.ReadUs, r.Health) : null;
            Thread.Sleep(10);
        }
        return null;
    }
}
