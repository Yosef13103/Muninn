using QuickClip.Recording;
using Backend = QuickClip.Recording.CaptureEngine.MonitorBackend;

namespace QuickClip.Tests;

public sealed class PreferredCaptureAttemptTests
{
    private const Backend Obs = Backend.ObsGame;
    private const Backend Wgc = Backend.GameWindowGraphics;
    private const Backend Dda = Backend.MonitorOnlyDuplication;

    private static readonly CaptureEngine.StartResult Ok = new(null);
    private static readonly CaptureEngine.StartResult ObsRefused = new("OBS hook refused the window.", ObsUnavailable: true);
    private static readonly CaptureEngine.StartResult WindowRefused = new("Window capture item refused.", WindowUnavailable: true);
    private static readonly CaptureEngine.StartResult DisplayRefused = new("Display capture item refused.", MonitorUnavailable: true);

    [Fact]
    public void Definite_refusal_of_each_route_falls_through_in_order_without_stop()
    {
        var rig = new Rig();
        rig.Results[Obs] = () => ObsRefused;
        rig.Results[Wgc] = () => WindowRefused;
        var attempt = rig.Automatic(Obs, Wgc, Dda);

        var outcome = attempt.RunPass();

        Assert.Equal(CaptureAttemptStatus.Adopted, outcome.Status);
        Assert.Equal(Dda, outcome.Active);
        Assert.Equal(Dda, attempt.ActiveBackend);
        Assert.Equal(CaptureAttemptState.Active, attempt.State);
        Assert.Equal(new[] { CaptureAttemptStep.Refused, CaptureAttemptStep.Refused, CaptureAttemptStep.Adopted },
            outcome.Attempts.Select(entry => entry.Step));
        Assert.Equal(new[]
        {
            "validate", $"authorize {Obs}", $"start {Obs}",
            "validate", $"authorize {Wgc}", $"start {Wgc}",
            "validate", $"authorize {Dda}", $"start {Dda}", "validate", $"authorize {Dda}",
        }, rig.Log);
        Assert.Equal(CaptureAttemptStep.Refused, attempt.FailureOf(Obs));
        Assert.Equal(CaptureAttemptStep.Refused, attempt.FailureOf(Wgc));
        Assert.Null(attempt.FailureOf(Dda));
    }

    [Theory]
    [InlineData((int)Obs, "Encoder initialization failed.", false, false, false)]
    [InlineData((int)Wgc, "Access is denied.", false, false, false)]
    [InlineData((int)Dda, "The game window and its authorized display could not be verified.", false, false, false)]
    [InlineData((int)Obs, "refused", true, false, false)]
    [InlineData((int)Obs, "refused", false, true, true)]
    [InlineData((int)Wgc, "refused", false, false, true)]
    [InlineData((int)Wgc, "refused", true, false, true)]
    [InlineData((int)Wgc, "refused", true, true, false)]
    [InlineData((int)Dda, "refused", true, false, false)]
    [InlineData((int)Dda, "refused", false, true, true)]
    [InlineData((int)Obs, null, false, false, true)]
    [InlineData((int)Wgc, null, true, false, false)]
    [InlineData((int)Dda, " ", false, true, false)]
    [InlineData((int)Obs, "", false, false, false)]
    public void Generic_mismatched_or_contradictory_results_fail_closed_without_fallthrough(
        int route, string? error, bool window, bool monitor, bool obs)
    {
        var first = (Backend)route;
        var rig = new Rig();
        rig.Results[first] = () => new CaptureEngine.StartResult(error, window, monitor, obs);
        var plan = new[] { first }.Concat(new[] { Obs, Wgc, Dda }.Where(other => other != first)).ToArray();
        var attempt = rig.Automatic(plan);
        var generic = !string.IsNullOrWhiteSpace(error) && !window && !monitor && !obs;

        var outcome = attempt.RunPass();
        var again = attempt.RunPass();

        Assert.Equal(CaptureAttemptStatus.FailedClosed, outcome.Status);
        Assert.Equal(generic ? CaptureAttemptStep.Failed : CaptureAttemptStep.Contradictory, Assert.Single(outcome.Attempts).Step);
        Assert.Null(outcome.Active);
        Assert.Equal(first, outcome.Stopped);
        Assert.True(outcome.ReleaseConfirmed);
        Assert.Equal(1, rig.Calls($"stop {first}"));
        Assert.Equal(CaptureAttemptState.Closed, attempt.State);
        Assert.Equal(CaptureAttemptStatus.Closed, again.Status);
        Assert.Equal(1, rig.Starts);
    }

    [Theory]
    [InlineData((int)Obs, false, false, true)]
    [InlineData((int)Wgc, true, false, false)]
    [InlineData((int)Dda, false, true, false)]
    public void Only_the_attempted_routes_own_released_refusal_is_definite(int route, bool window, bool monitor, bool obs)
    {
        var owner = (Backend)route;
        var refusal = new CaptureEngine.StartResult("refused", window, monitor, obs);

        foreach (var candidate in new[] { Obs, Wgc, Dda, Backend.GameDisplayFallback, (Backend)999 })
            Assert.Equal(candidate == owner ? CaptureStartKind.Refused : CaptureStartKind.Contradictory,
                PreferredCaptureAttempt.Classify(candidate, refusal));
        Assert.Equal(CaptureStartKind.Started, PreferredCaptureAttempt.Classify(owner, Ok));
        Assert.Equal(CaptureStartKind.Failed, PreferredCaptureAttempt.Classify(owner, new("Encoder failed.")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Revalidation_failure_after_start_stops_the_adopted_graph_and_closes(bool targetChanged)
    {
        var rig = new Rig();
        rig.AfterStart = started =>
        {
            if (targetChanged) rig.TargetValid = false;
            else rig.Authorized.Remove(started);
        };
        var attempt = rig.Automatic(Obs, Wgc);

        var outcome = attempt.RunPass();

        Assert.Equal(CaptureAttemptStatus.RejectedAfterStart, outcome.Status);
        Assert.Equal(CaptureAttemptStep.RejectedAfterStart, Assert.Single(outcome.Attempts).Step);
        Assert.Equal(Obs, outcome.Stopped);
        Assert.True(outcome.ReleaseConfirmed);
        Assert.Null(outcome.Active);
        Assert.Null(attempt.ActiveBackend);
        Assert.Equal(CaptureAttemptState.Closed, attempt.State);
        var expected = new List<string> { "validate", $"authorize {Obs}", $"start {Obs}", "validate" };
        if (!targetChanged) expected.Add($"authorize {Obs}");
        expected.Add($"stop {Obs}");
        Assert.Equal(expected, rig.Log);
        Assert.Equal(CaptureAttemptStatus.Closed, attempt.RunPass().Status);
        Assert.Equal(0, rig.Calls($"start {Wgc}"));
    }

    [Fact]
    public void Target_is_revalidated_before_every_start()
    {
        var rig = new Rig();
        rig.Results[Obs] = () =>
        {
            rig.TargetValid = false;
            return ObsRefused;
        };
        var attempt = rig.Automatic(Obs, Wgc);

        var outcome = attempt.RunPass();

        Assert.Equal(CaptureAttemptStatus.TargetInvalid, outcome.Status);
        Assert.Null(outcome.Stopped);
        Assert.Equal(CaptureAttemptStep.Refused, Assert.Single(outcome.Attempts).Step);
        Assert.Equal(new[] { "validate", $"authorize {Obs}", $"start {Obs}", "validate" }, rig.Log);
        Assert.Equal(CaptureAttemptState.Closed, attempt.State);
    }

    [Fact]
    public void Throwing_target_check_counts_as_invalid_and_starts_nothing()
    {
        var rig = new Rig { ValidateFault = new InvalidOperationException("window query failed") };
        var attempt = rig.Automatic(Obs, Wgc);

        var outcome = attempt.RunPass();

        Assert.Equal(CaptureAttemptStatus.TargetInvalid, outcome.Status);
        Assert.Same(rig.ValidateFault, outcome.Fault);
        Assert.Equal(new[] { "validate" }, rig.Log);
        Assert.Equal(CaptureAttemptState.Closed, attempt.State);
    }

    [Fact]
    public void Unauthorized_display_is_never_started_and_all_refused_has_no_recovery_notice()
    {
        var rig = new Rig();
        rig.Authorized.Remove(Dda);
        rig.Results[Obs] = () => ObsRefused;
        rig.Results[Wgc] = () => WindowRefused;
        var attempt = rig.Automatic(Obs, Wgc, Dda);

        var outcome = attempt.RunPass();

        Assert.Equal(CaptureAttemptStatus.Exhausted, outcome.Status);
        Assert.Null(outcome.Active);
        Assert.Equal(CaptureFallbackNotice.None, outcome.Notice);
        Assert.Equal(CaptureAttemptStep.Unauthorized, attempt.FailureOf(Dda));
        Assert.Equal(0, rig.Calls($"start {Dda}"));
        Assert.Equal(0, rig.Stops);
        Assert.Equal(CaptureAttemptState.Exhausted, attempt.State);
    }

    [Fact]
    public void All_refused_session_never_retries_any_method()
    {
        var rig = new Rig();
        rig.Results[Obs] = () => ObsRefused;
        rig.Results[Wgc] = () => WindowRefused;
        rig.Results[Dda] = () => DisplayRefused;
        var attempt = rig.Automatic(Obs, Wgc, Dda);

        var first = attempt.RunPass();
        var logged = rig.Log.Count;
        var second = attempt.RunPass();

        Assert.Equal(CaptureAttemptStatus.Exhausted, first.Status);
        Assert.Equal(new[] { Obs, Wgc, Dda }, first.Attempts.Select(entry => entry.Backend));
        Assert.All(first.Attempts, entry => Assert.Equal(CaptureAttemptStep.Refused, entry.Step));
        Assert.Equal(CaptureFallbackNotice.None, first.Notice);
        Assert.Equal(CaptureAttemptStatus.Exhausted, second.Status);
        Assert.Empty(second.Attempts);
        Assert.Equal(logged, rig.Log.Count);
        Assert.Equal(0, rig.Stops);
        Assert.Equal(3, attempt.FailedBackends.Count);
        Assert.Equal(CaptureAttemptState.Exhausted, attempt.State);
    }

    [Fact]
    public void Trusted_retirement_stops_before_alternative_and_failures_stay_sticky()
    {
        var rig = new Rig();
        rig.Results[Obs] = () => ObsRefused;
        var attempt = rig.Automatic(Obs, Wgc, Dda);

        var adopted = attempt.RunPass();
        var logged = rig.Log.Count;
        var repeat = attempt.RunPass();

        Assert.Equal(CaptureAttemptStatus.Adopted, adopted.Status);
        Assert.Equal(Wgc, adopted.Active);
        Assert.Equal(CaptureFallbackNotice.None, adopted.Notice);
        Assert.Equal(CaptureAttemptStatus.AlreadyActive, repeat.Status);
        Assert.Equal(logged, rig.Log.Count);

        var retired = attempt.Retire(Wgc, CaptureDeliveryVerdict.ConfirmedStaleContent);

        Assert.Equal(CaptureAttemptStatus.Retired, retired.Status);
        Assert.Equal(Wgc, retired.Stopped);
        Assert.Null(attempt.ActiveBackend);
        Assert.Equal($"stop {Wgc}", rig.Log[^1]);

        var next = attempt.RunPass();

        Assert.Equal(CaptureAttemptStatus.Adopted, next.Status);
        Assert.Equal(Dda, next.Active);
        Assert.Equal(CaptureFallbackNotice.WholeDisplayFallback, next.Notice);
        Assert.Equal(Dda, Assert.Single(next.Attempts).Backend);
        foreach (var route in new[] { Obs, Wgc, Dda })
            Assert.Equal(1, rig.Calls($"start {route}"));
        Assert.True(rig.Log.IndexOf($"stop {Wgc}") < rig.Log.IndexOf($"start {Dda}"));
        Assert.Equal(CaptureAttemptStep.Retired, attempt.FailureOf(Wgc));
    }

    [Theory]
    [InlineData((int)CaptureDeliveryVerdict.Unknown)]
    [InlineData((int)CaptureDeliveryVerdict.Healthy)]
    [InlineData((int)CaptureDeliveryVerdict.StaticContent)]
    [InlineData((int)CaptureDeliveryVerdict.Interrupted)]
    [InlineData(99)]
    public void Untrusted_verdicts_never_retire_or_stop(int value)
    {
        var verdict = (CaptureDeliveryVerdict)value;
        var rig = new Rig();
        var attempt = rig.Automatic(Obs, Wgc);
        attempt.RunPass();

        var outcome = attempt.Retire(Obs, verdict);

        Assert.False(PreferredCaptureAttempt.IsTrustedRetirement(verdict));
        Assert.Equal(CaptureAttemptStatus.RetirementRejected, outcome.Status);
        Assert.Null(outcome.Stopped);
        Assert.Equal(Obs, attempt.ActiveBackend);
        Assert.Null(attempt.FailureOf(Obs));
        Assert.Equal(0, rig.Stops);
        Assert.Equal(CaptureAttemptStatus.AlreadyActive, attempt.RunPass().Status);
    }

    [Theory]
    [InlineData((int)CaptureDeliveryVerdict.ConfirmedStaleContent)]
    [InlineData((int)CaptureDeliveryVerdict.SustainedDeliveryFailure)]
    public void Trusted_verdict_retires_only_the_active_route_once(int value)
    {
        var verdict = (CaptureDeliveryVerdict)value;
        var rig = new Rig();
        var attempt = rig.Automatic(Obs, Wgc);
        attempt.RunPass();

        var foreign = attempt.Retire(Wgc, verdict);
        var retired = attempt.Retire(Obs, verdict);
        var again = attempt.Retire(Obs, verdict);

        Assert.True(PreferredCaptureAttempt.IsTrustedRetirement(verdict));
        Assert.Equal(CaptureAttemptStatus.RetirementRejected, foreign.Status);
        Assert.Equal(CaptureAttemptStatus.Retired, retired.Status);
        Assert.True(retired.ReleaseConfirmed);
        Assert.Equal(CaptureAttemptStatus.RetirementRejected, again.Status);
        Assert.Equal(CaptureAttemptStep.Retired, attempt.FailureOf(Obs));
        Assert.Equal(1, rig.Calls($"stop {Obs}"));
        Assert.Equal(0, rig.Calls($"stop {Wgc}"));
    }

    [Theory]
    [InlineData(false, (int)Obs, (int)Wgc, (int)CaptureFallbackNotice.None)]
    [InlineData(false, (int)Obs, (int)Obs, (int)CaptureFallbackNotice.None)]
    [InlineData(false, (int)Dda, (int)Wgc, (int)CaptureFallbackNotice.None)]
    [InlineData(false, (int)Wgc, (int)Dda, (int)CaptureFallbackNotice.WholeDisplayFallback)]
    [InlineData(false, (int)Obs, (int)Dda, (int)CaptureFallbackNotice.WholeDisplayFallback)]
    [InlineData(true, (int)Obs, (int)Dda, (int)CaptureFallbackNotice.WholeDisplayFallback)]
    [InlineData(true, (int)Obs, (int)Wgc, (int)CaptureFallbackNotice.PreferredUnavailable)]
    [InlineData(true, (int)Wgc, (int)Obs, (int)CaptureFallbackNotice.PreferredUnavailable)]
    [InlineData(true, (int)Dda, (int)Wgc, (int)CaptureFallbackNotice.PreferredUnavailable)]
    [InlineData(true, (int)Wgc, (int)Wgc, (int)CaptureFallbackNotice.None)]
    [InlineData(true, (int)Obs, -1, (int)CaptureFallbackNotice.None)]
    [InlineData(false, (int)Wgc, -1, (int)CaptureFallbackNotice.None)]
    public void Notice_reports_explicit_misses_and_display_widening_only(bool explicitPreference, int preferred, int adopted, int expected)
    {
        Backend? actual = adopted < 0 ? null : (Backend)adopted;

        Assert.Equal((CaptureFallbackNotice)expected, PreferredCaptureAttempt.NoticeFor(explicitPreference, (Backend)preferred, actual));
    }

    [Fact]
    public void Session_notice_reports_explicit_misses_but_automatic_same_window_is_silent()
    {
        var automatic = new Rig();
        automatic.Results[Obs] = () => ObsRefused;
        var chosen = new Rig();
        chosen.Results[Obs] = () => ObsRefused;

        var silent = automatic.Automatic(Obs, Wgc).RunPass();
        var missed = chosen.Explicit(Obs, Obs, Wgc).RunPass();
        var unqualified = new Rig().Explicit(Obs, Wgc).RunPass();

        Assert.Equal(Wgc, silent.Active);
        Assert.Equal(CaptureFallbackNotice.None, silent.Notice);
        Assert.Equal(Wgc, missed.Active);
        Assert.Equal(CaptureFallbackNotice.PreferredUnavailable, missed.Notice);
        Assert.Equal(Wgc, unqualified.Active);
        Assert.Equal(CaptureFallbackNotice.PreferredUnavailable, unqualified.Notice);
    }

    [Theory]
    [InlineData(new[] { (int)Obs, (int)Obs }, -1)]
    [InlineData(new[] { (int)Obs, (int)Wgc, (int)Obs }, -1)]
    [InlineData(new[] { 999 }, -1)]
    [InlineData(new[] { (int)Obs, (int)Backend.Automatic }, -1)]
    [InlineData(new[] { (int)Backend.DesktopDuplication }, -1)]
    [InlineData(new[] { (int)Wgc, (int)Backend.GameDisplayFallback }, -1)]
    [InlineData(new[] { (int)Wgc, (int)Backend.MonitorOnlyGraphics }, -1)]
    [InlineData(new[] { (int)Obs, (int)Wgc }, 999)]
    [InlineData(new[] { (int)Obs, (int)Wgc }, (int)Backend.DiscordDwmMirror)]
    [InlineData(new[] { (int)Obs, (int)Wgc }, (int)Wgc)]
    public void Duplicate_unknown_or_misordered_plans_are_rejected_before_any_hook(int[] plan, int explicitPreference)
    {
        var rig = new Rig();
        Backend? preferred = explicitPreference < 0 ? null : (Backend)explicitPreference;

        var created = PreferredCaptureAttempt.TryCreate(plan.Select(route => (Backend)route).ToArray(), preferred, rig.Hooks,
            out var attempt, out var error);

        Assert.False(created);
        Assert.Null(attempt);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Empty(rig.Log);
    }

    [Fact]
    public void Empty_plan_is_rejected_before_any_hook()
    {
        var rig = new Rig();

        var created = PreferredCaptureAttempt.TryCreate([], null, rig.Hooks, out var attempt, out var error);

        Assert.False(created);
        Assert.Null(attempt);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Empty(rig.Log);
    }

    [Fact]
    public void Start_exception_is_ambiguous_so_graph_is_stopped_without_fallback()
    {
        var rig = new Rig();
        var fault = new InvalidOperationException("native start threw");
        rig.Results[Obs] = () => throw fault;
        var attempt = rig.Automatic(Obs, Wgc);

        var outcome = attempt.RunPass();

        Assert.Equal(CaptureAttemptStatus.FailedClosed, outcome.Status);
        Assert.Same(fault, outcome.Fault);
        Assert.Equal(CaptureAttemptStep.Faulted, Assert.Single(outcome.Attempts).Step);
        Assert.Equal(1, rig.Calls($"stop {Obs}"));
        Assert.Equal(0, rig.Calls($"start {Wgc}"));
        Assert.Equal(CaptureAttemptState.Closed, attempt.State);
    }

    [Fact]
    public void Unconfirmed_release_closes_the_session_and_blocks_alternatives()
    {
        var rig = new Rig();
        var attempt = rig.Automatic(Obs, Wgc);
        attempt.RunPass();
        rig.StopFault = new InvalidOperationException("teardown failed");

        var outcome = attempt.Retire(Obs, CaptureDeliveryVerdict.SustainedDeliveryFailure);

        Assert.Equal(CaptureAttemptStatus.ReleaseUnconfirmed, outcome.Status);
        Assert.False(outcome.ReleaseConfirmed);
        Assert.Same(rig.StopFault, outcome.Fault);
        Assert.Equal(CaptureAttemptState.Closed, attempt.State);
        Assert.Equal(CaptureAttemptStatus.Closed, attempt.RunPass().Status);
        Assert.Equal(0, rig.Calls($"start {Wgc}"));
    }

    [Fact]
    public void Close_stops_the_adopted_graph_once_and_ends_the_session()
    {
        var rig = new Rig();
        var attempt = rig.Automatic(Obs, Wgc);
        attempt.RunPass();

        var closed = attempt.Close();
        var again = attempt.Close();

        Assert.Equal(CaptureAttemptStatus.Closed, closed.Status);
        Assert.Equal(Obs, closed.Stopped);
        Assert.Null(again.Stopped);
        Assert.Equal(1, rig.Calls($"stop {Obs}"));
        Assert.Equal(CaptureAttemptStatus.Closed, attempt.RunPass().Status);
        Assert.Equal(CaptureAttemptStatus.Closed, attempt.Retire(Obs, CaptureDeliveryVerdict.ConfirmedStaleContent).Status);
        Assert.Equal(1, rig.Starts);
    }

    [Fact]
    public void Reentrant_call_is_rejected_and_fails_closed()
    {
        var rig = new Rig();
        PreferredCaptureAttempt? attempt = null;
        rig.Results[Obs] = () =>
        {
            attempt!.RunPass();
            return Ok;
        };
        attempt = rig.Automatic(Obs, Wgc);

        var outcome = attempt.RunPass();

        Assert.Equal(CaptureAttemptStatus.FailedClosed, outcome.Status);
        Assert.IsType<InvalidOperationException>(outcome.Fault);
        Assert.Equal(1, rig.Calls($"start {Obs}"));
        Assert.Equal(1, rig.Calls($"stop {Obs}"));
        Assert.Equal(0, rig.Calls($"start {Wgc}"));
    }

    private sealed class Rig
    {
        internal readonly List<string> Log = [];
        internal readonly Dictionary<Backend, Func<CaptureEngine.StartResult>> Results = new();
        internal readonly HashSet<Backend> Authorized = [Obs, Wgc, Dda];
        internal bool TargetValid = true;
        internal Exception? ValidateFault;
        internal Exception? StopFault;
        internal Action<Backend>? AfterStart;

        internal CaptureAttemptHooks Hooks => new(
            () =>
            {
                Log.Add("validate");
                return ValidateFault is { } fault ? throw fault : TargetValid;
            },
            route =>
            {
                Log.Add($"authorize {route}");
                return Authorized.Contains(route);
            },
            route =>
            {
                Log.Add($"start {route}");
                var result = Results.TryGetValue(route, out var make) ? make() : Ok;
                AfterStart?.Invoke(route);
                return result;
            },
            route =>
            {
                Log.Add($"stop {route}");
                if (StopFault is { } fault) throw fault;
            });

        internal int Starts => Log.Count(line => line.StartsWith("start ", StringComparison.Ordinal));
        internal int Stops => Log.Count(line => line.StartsWith("stop ", StringComparison.Ordinal));
        internal int Calls(string entry) => Log.Count(line => line == entry);

        internal PreferredCaptureAttempt Automatic(params Backend[] plan) => Create(plan, null);
        internal PreferredCaptureAttempt Explicit(Backend preferred, params Backend[] plan) => Create(plan, preferred);

        private PreferredCaptureAttempt Create(Backend[] plan, Backend? preferred)
        {
            if (!PreferredCaptureAttempt.TryCreate(plan, preferred, Hooks, out var attempt, out var error))
                throw new InvalidOperationException(error);
            return attempt;
        }
    }
}
