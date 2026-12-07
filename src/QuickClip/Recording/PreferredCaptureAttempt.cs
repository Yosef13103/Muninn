using System.Diagnostics.CodeAnalysis;

namespace QuickClip.Recording;

/// <summary>What a route actually records, so whole-display versus isolated-window reporting stays truthful.</summary>
internal enum CaptureAttemptScope { Window, Display }

/// <summary>How one start result reads for the route that was attempted.</summary>
internal enum CaptureStartKind
{
    /// <summary>Null error and no flag: a graph was adopted.</summary>
    Started,
    /// <summary>The attempted route's own refusal-and-released with no other flag; the only result that falls through.</summary>
    Refused,
    /// <summary>Generic, encoder, permission or owner failure without a refusal flag.</summary>
    Failed,
    /// <summary>Blank error text, success carrying a flag, or a foreign/combined refusal flag.</summary>
    Contradictory,
}

/// <summary>Per-candidate result of one call; also the sticky reason a route is never retried in its session.</summary>
internal enum CaptureAttemptStep { Unauthorized, Refused, Adopted, RejectedAfterStart, Failed, Contradictory, Faulted, Retired }

internal enum CaptureAttemptStatus
{
    /// <summary>A route started and passed post-start revalidation; it is now active.</summary>
    Adopted,
    /// <summary>A route is already active; nothing was validated, started or stopped.</summary>
    AlreadyActive,
    /// <summary>Every remaining route was refused-and-released or unauthorized; nothing adopted, nothing to stop.</summary>
    Exhausted,
    /// <summary>The verified target failed revalidation before a start; nothing started. Session closed.</summary>
    TargetInvalid,
    /// <summary>A start succeeded but target or route authorization then failed revalidation; Stop ran. Session closed.</summary>
    RejectedAfterStart,
    /// <summary>Generic, contradictory or throwing start; Stop ran because release is unproven. Session closed.</summary>
    FailedClosed,
    /// <summary>The active route was retired by a trusted verdict and stopped; a later pass may start an alternative.</summary>
    Retired,
    /// <summary>Verdict not trusted or not for the active route; nothing changed.</summary>
    RetirementRejected,
    /// <summary>Stop threw, so release is unconfirmed. Session closed; the caller must use its own fail-safe teardown.</summary>
    ReleaseUnconfirmed,
    /// <summary>The session was already closed, or Close ended it.</summary>
    Closed,
}

internal enum CaptureAttemptState { Ready, Active, Exhausted, Closed }

/// <summary>Caller's delivery-health classification for the active route. Only confirmed stale content and sustained
/// delivery failure can retire a route; generic interruption (VideoLoss.Interrupted) and legitimately static content
/// (paused game, loading screen) never do. There is deliberately no conversion from VideoLoss.</summary>
internal enum CaptureDeliveryVerdict { Unknown = 0, Healthy, StaticContent, Interrupted, ConfirmedStaleContent, SustainedDeliveryFailure }

/// <summary>Notice decided once, at adoption. A session that adopts nothing yields no recovery notice; the caller
/// reports that failure from the status instead.</summary>
internal enum CaptureFallbackNotice { None, PreferredUnavailable, WholeDisplayFallback }

internal readonly record struct CaptureAttemptRecord(CaptureEngine.MonitorBackend Backend, CaptureAttemptStep Step, string? Error = null);

/// <summary>Result of one call. <c>Attempts</c> covers only this call. <c>Stopped</c> names the route whose Stop
/// callback ran during this call; <c>ReleaseConfirmed</c> is false only when that callback threw.</summary>
internal sealed record CaptureAttemptOutcome(
    CaptureAttemptStatus Status,
    CaptureEngine.MonitorBackend? Active,
    IReadOnlyList<CaptureAttemptRecord> Attempts,
    CaptureFallbackNotice Notice = CaptureFallbackNotice.None,
    CaptureEngine.MonitorBackend? Stopped = null,
    bool ReleaseConfirmed = true,
    string? Error = null,
    Exception? Fault = null);

/// <summary>Caller-owned effects. <c>TargetIsCurrent</c> re-verifies the session's live PID/HWND/physical display.
/// <c>IsAuthorized</c> is the route's own source authorization, separate from capability. <c>Start</c> performs one
/// native start. <c>Stop</c> is the caller's existing teardown (which also resets the replay ring); it must be idempotent,
/// safe when nothing is running, and must not touch saved clips.</summary>
internal sealed record CaptureAttemptHooks(
    Func<bool> TargetIsCurrent,
    Func<CaptureEngine.MonitorBackend, bool> IsAuthorized,
    Func<CaptureEngine.MonitorBackend, CaptureEngine.StartResult> Start,
    Action<CaptureEngine.MonitorBackend> Stop);

/// <summary>
/// Pure per-session capture attempt planner/executor for one verified target and one settings snapshot. The caller owns
/// lifecycle and creates a fresh instance whenever the verified target identity or capture settings change; an instance
/// is never retargeted and holds no global state.
/// <para>Plan: an explicit ordered array of routes the caller already qualified for capability. Only same-window
/// ObsGame and GameWindowGraphics plus caller-admitted MonitorOnlyDuplication (DDA) are accepted; an empty plan, a
/// duplicate, an undefined value or any other route rejects the whole plan. The planner never adds a route, so it never
/// grants scope; a display route runs only if the caller listed it and IsAuthorized admits it at that moment.</para>
/// <para>Attempt: before every start the target is revalidated (failure closes the session) and the route's
/// authorization is checked (failure skips the route without starting it). After a successful start both are checked
/// again; on failure the adopted graph is stopped through Stop and the session closes. A pass falls through only on the
/// attempted route's own definite refusal-and-released (ObsGame: ObsRefusedAndReleased; GameWindowGraphics:
/// WindowRefusedAndReleased; MonitorOnlyDuplication: MonitorRefusedAndReleased; any additional flag disqualifies).
/// Generic/encoder/permission/owner errors, contradictory results and start exceptions run Stop (release is unproven)
/// and close the session without fall-through.</para>
/// <para>Stickiness: every refused, unauthorized or retired route stays failed for the session, so each route is
/// attempted at most once per pass (and per session). <see cref="Retire"/> accepts only a trusted verdict for the
/// active route and stops it before any alternative can start; the next <see cref="RunPass"/> continues with the
/// remaining routes.</para>
/// <para>Exceptions: TargetIsCurrent/IsAuthorized throwing counts as "no" and is reported in <c>Fault</c>. Start
/// throwing is ambiguous adoption: Stop runs and the session closes (FailedClosed). Stop throwing yields
/// ReleaseUnconfirmed and closes the session. Only argument validation in TryCreate and overlapping/re-entrant calls
/// throw; the latter throw InvalidOperationException before touching state. Not thread-safe: callers serialize.</para>
/// </summary>
internal sealed class PreferredCaptureAttempt
{
    private readonly CaptureEngine.MonitorBackend[] _plan;
    private readonly CaptureAttemptHooks _hooks;
    private readonly Dictionary<CaptureEngine.MonitorBackend, CaptureAttemptStep> _failed = new();
    private CaptureEngine.MonitorBackend? _active;
    private bool _closed;
    private int _busy;

    private PreferredCaptureAttempt(CaptureEngine.MonitorBackend[] plan, CaptureEngine.MonitorBackend? explicitPreference,
        CaptureAttemptHooks hooks)
    {
        _plan = plan;
        _hooks = hooks;
        Plan = Array.AsReadOnly(plan);
        ExplicitPreference = explicitPreference;
    }

    internal IReadOnlyList<CaptureEngine.MonitorBackend> Plan { get; }
    internal CaptureEngine.MonitorBackend? ExplicitPreference { get; }
    internal CaptureEngine.MonitorBackend? ActiveBackend => _active;
    internal CaptureAttemptState State => _closed ? CaptureAttemptState.Closed
        : _active is not null ? CaptureAttemptState.Active
        : _failed.Count >= _plan.Length ? CaptureAttemptState.Exhausted
        : CaptureAttemptState.Ready;
    internal IReadOnlyCollection<CaptureEngine.MonitorBackend> FailedBackends => [.. _failed.Keys];
    internal CaptureAttemptStep? FailureOf(CaptureEngine.MonitorBackend route) =>
        _failed.TryGetValue(route, out var step) ? step : null;
    private CaptureEngine.MonitorBackend Preferred => ExplicitPreference ?? _plan[0];

    /// <summary>Validates the plan and creates a session; no hook runs here and the array is copied.
    /// <paramref name="explicitPreference"/> is the user's explicit method (null = automatic); if it is in the plan it
    /// must be first, and if it was not qualified it only affects the adoption notice.</summary>
    internal static bool TryCreate(CaptureEngine.MonitorBackend[] plan, CaptureEngine.MonitorBackend? explicitPreference,
        CaptureAttemptHooks hooks, [NotNullWhen(true)] out PreferredCaptureAttempt? attempt, [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(hooks.TargetIsCurrent);
        ArgumentNullException.ThrowIfNull(hooks.IsAuthorized);
        ArgumentNullException.ThrowIfNull(hooks.Start);
        ArgumentNullException.ThrowIfNull(hooks.Stop);
        var copy = (CaptureEngine.MonitorBackend[])plan.Clone();
        error = ValidatePlan(copy, explicitPreference);
        if (error is not null)
        {
            attempt = null;
            return false;
        }
        attempt = new PreferredCaptureAttempt(copy, explicitPreference, hooks);
        return true;
    }

    internal static string? ValidatePlan(IReadOnlyList<CaptureEngine.MonitorBackend> plan, CaptureEngine.MonitorBackend? explicitPreference)
    {
        if (plan.Count == 0) return "No qualified capture route was supplied.";
        var seen = new HashSet<CaptureEngine.MonitorBackend>();
        foreach (var route in plan)
        {
            if (ScopeOf(route) is null) return $"Capture route {route} is not supported by preferred capture attempts.";
            if (!seen.Add(route)) return $"Capture route {route} appears more than once.";
        }
        if (explicitPreference is not { } preferred) return null;
        if (ScopeOf(preferred) is null) return $"Preferred capture route {preferred} is not supported.";
        return seen.Contains(preferred) && plan[0] != preferred ? $"Preferred capture route {preferred} must be attempted first." : null;
    }

    /// <summary>Scope of a supported route; null for every other or undefined value (fail closed).</summary>
    internal static CaptureAttemptScope? ScopeOf(CaptureEngine.MonitorBackend route) => route switch
    {
        CaptureEngine.MonitorBackend.ObsGame or CaptureEngine.MonitorBackend.GameWindowGraphics => CaptureAttemptScope.Window,
        CaptureEngine.MonitorBackend.MonitorOnlyDuplication => CaptureAttemptScope.Display,
        _ => null,
    };

    internal static CaptureStartKind Classify(CaptureEngine.MonitorBackend route, CaptureEngine.StartResult result)
    {
        var flagged = result.WindowUnavailable || result.MonitorUnavailable || result.ObsUnavailable;
        if (result.Error is null) return flagged ? CaptureStartKind.Contradictory : CaptureStartKind.Started;
        if (string.IsNullOrWhiteSpace(result.Error)) return CaptureStartKind.Contradictory;
        if (!flagged) return CaptureStartKind.Failed;
        var definite = route switch
        {
            CaptureEngine.MonitorBackend.ObsGame => result.ObsRefusedAndReleased,
            CaptureEngine.MonitorBackend.GameWindowGraphics => result.WindowRefusedAndReleased && !result.ObsUnavailable,
            CaptureEngine.MonitorBackend.MonitorOnlyDuplication => result.MonitorRefusedAndReleased && !result.ObsUnavailable,
            _ => false,
        };
        return definite ? CaptureStartKind.Refused : CaptureStartKind.Contradictory;
    }

    /// <summary>Explicit preference not honored, or any window-scoped preference widened to a display, is announced;
    /// an automatic switch that stays window-scoped is silent; nothing adopted means no recovery notice.</summary>
    internal static CaptureFallbackNotice NoticeFor(bool explicitPreference, CaptureEngine.MonitorBackend preferred,
        CaptureEngine.MonitorBackend? adopted)
    {
        if (adopted is not { } actual || actual == preferred) return CaptureFallbackNotice.None;
        if (ScopeOf(preferred) == CaptureAttemptScope.Window && ScopeOf(actual) != CaptureAttemptScope.Window)
            return CaptureFallbackNotice.WholeDisplayFallback;
        return explicitPreference ? CaptureFallbackNotice.PreferredUnavailable : CaptureFallbackNotice.None;
    }

    internal static bool IsTrustedRetirement(CaptureDeliveryVerdict verdict) =>
        verdict is CaptureDeliveryVerdict.ConfirmedStaleContent or CaptureDeliveryVerdict.SustainedDeliveryFailure;

    /// <summary>Attempts the remaining routes once each, in plan order, and stops at the first adoption or at any
    /// result that is not the attempted route's own definite refusal-and-released.</summary>
    internal CaptureAttemptOutcome RunPass()
    {
        Enter();
        try
        {
            if (_closed) return ClosedOutcome();
            if (_active is { } active) return new(CaptureAttemptStatus.AlreadyActive, active, []);
            var attempts = new List<CaptureAttemptRecord>(_plan.Length);
            foreach (var route in _plan)
            {
                if (_failed.ContainsKey(route)) continue;
                Exception? fault = null;
                if (!Holds(_hooks.TargetIsCurrent, ref fault))
                {
                    _closed = true;
                    return new(CaptureAttemptStatus.TargetInvalid, null, [.. attempts],
                        Error: "The verified capture target failed revalidation before start.", Fault: fault);
                }
                if (!Holds(() => _hooks.IsAuthorized(route), ref fault))
                {
                    _failed[route] = CaptureAttemptStep.Unauthorized;
                    attempts.Add(new(route, CaptureAttemptStep.Unauthorized,
                        fault is null ? null : $"Authorization check threw {fault.GetType().Name}."));
                    continue;
                }
                CaptureEngine.StartResult result;
                try
                {
                    result = _hooks.Start(route);
                }
                catch (Exception ex)
                {
                    return FailClosed(route, CaptureAttemptStep.Faulted, CaptureAttemptStatus.FailedClosed, attempts,
                        $"Capture start threw {ex.GetType().Name}.", ex);
                }
                switch (Classify(route, result))
                {
                    case CaptureStartKind.Refused:
                        _failed[route] = CaptureAttemptStep.Refused;
                        attempts.Add(new(route, CaptureAttemptStep.Refused, result.Error));
                        continue;
                    case CaptureStartKind.Started:
                        if (!Holds(_hooks.TargetIsCurrent, ref fault) || !Holds(() => _hooks.IsAuthorized(route), ref fault))
                            return FailClosed(route, CaptureAttemptStep.RejectedAfterStart, CaptureAttemptStatus.RejectedAfterStart,
                                attempts, "The capture target or route authorization failed revalidation after start.", fault);
                        _active = route;
                        attempts.Add(new(route, CaptureAttemptStep.Adopted));
                        return new(CaptureAttemptStatus.Adopted, route, [.. attempts],
                            NoticeFor(ExplicitPreference is not null, Preferred, route));
                    case CaptureStartKind.Failed:
                        return FailClosed(route, CaptureAttemptStep.Failed, CaptureAttemptStatus.FailedClosed, attempts, result.Error, null);
                    default:
                        return FailClosed(route, CaptureAttemptStep.Contradictory, CaptureAttemptStatus.FailedClosed, attempts,
                            string.IsNullOrWhiteSpace(result.Error) ? "Contradictory capture start result." : result.Error, null);
                }
            }
            return new(CaptureAttemptStatus.Exhausted, null, [.. attempts]);
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>Retires the active route on a trusted verdict only (confirmed stale content or sustained delivery
    /// failure for that same route). The route becomes sticky-failed and Stop runs before this returns, so no
    /// alternative can start until the caller's next <see cref="RunPass"/>. Generic interruption, static content,
    /// unknown values and verdicts for any other route change nothing.</summary>
    internal CaptureAttemptOutcome Retire(CaptureEngine.MonitorBackend route, CaptureDeliveryVerdict verdict)
    {
        Enter();
        try
        {
            if (_closed) return ClosedOutcome();
            if (!IsTrustedRetirement(verdict))
                return new(CaptureAttemptStatus.RetirementRejected, _active, [], Error: $"Verdict {verdict} cannot retire a capture route.");
            if (_active != route)
                return new(CaptureAttemptStatus.RetirementRejected, _active, [], Error: "Only the active capture route can be retired.");
            _active = null;
            _failed[route] = CaptureAttemptStep.Retired;
            CaptureAttemptRecord[] retirement = [new(route, CaptureAttemptStep.Retired, verdict.ToString())];
            if (TryStop(route, out var fault)) return new(CaptureAttemptStatus.Retired, null, retirement, Stopped: route);
            _closed = true;
            return new(CaptureAttemptStatus.ReleaseUnconfirmed, null, retirement, Stopped: route, ReleaseConfirmed: false, Fault: fault);
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>The caller stopped the active graph for a reason that is not a delivery verdict (source loss, lifecycle
    /// invalidation). The route is not failed and may start again in a later pass. Never runs Stop and never enters the
    /// call guard, so it is safe from inside a Stop callback.</summary>
    internal void Detach()
    {
        if (!_closed) _active = null;
    }

    /// <summary>Ends the session (for example before the caller creates a fresh one for a new target or settings).
    /// Stops the active graph once through Stop; later calls only report Closed.</summary>
    internal CaptureAttemptOutcome Close()
    {
        Enter();
        try
        {
            if (_closed) return ClosedOutcome();
            _closed = true;
            if (_active is not { } active) return ClosedOutcome();
            _active = null;
            if (TryStop(active, out var fault)) return new(CaptureAttemptStatus.Closed, null, [], Stopped: active);
            return new(CaptureAttemptStatus.ReleaseUnconfirmed, null, [], Stopped: active, ReleaseConfirmed: false, Fault: fault);
        }
        finally
        {
            Exit();
        }
    }

    private CaptureAttemptOutcome FailClosed(CaptureEngine.MonitorBackend route, CaptureAttemptStep step, CaptureAttemptStatus status,
        List<CaptureAttemptRecord> attempts, string? error, Exception? fault)
    {
        _closed = true;
        _failed[route] = step;
        attempts.Add(new(route, step, error));
        if (TryStop(route, out var stopFault))
            return new(status, null, [.. attempts], Stopped: route, Error: error, Fault: fault);
        return new(CaptureAttemptStatus.ReleaseUnconfirmed, null, [.. attempts], Stopped: route, ReleaseConfirmed: false,
            Error: error, Fault: fault is null ? stopFault : new AggregateException(fault, stopFault));
    }

    private bool TryStop(CaptureEngine.MonitorBackend route, [NotNullWhen(false)] out Exception? fault)
    {
        try
        {
            _hooks.Stop(route);
            fault = null;
            return true;
        }
        catch (Exception ex)
        {
            fault = ex;
            return false;
        }
    }

    private static bool Holds(Func<bool> check, ref Exception? fault)
    {
        try
        {
            return check();
        }
        catch (Exception ex)
        {
            fault = ex;
            return false;
        }
    }

    private static CaptureAttemptOutcome ClosedOutcome() => new(CaptureAttemptStatus.Closed, null, []);

    private void Enter()
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0)
            throw new InvalidOperationException("Preferred capture attempt calls must not overlap or re-enter.");
    }

    private void Exit() => Volatile.Write(ref _busy, 0);
}
