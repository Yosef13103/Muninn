using Muninn.Recording;
using Muninn.Shell;
using B = Muninn.Recording.CaptureEngine.MonitorBackend;
using S = Muninn.Recording.AutomaticGameCaptureSource;
using F = Muninn.Recording.AutomaticObsFallback;

namespace Muninn.Tests;

[Collection("Exclusive routing settings file")]
public sealed class GameCaptureRoutingTests
{
    private static readonly WindowOwner Owner = new((IntPtr)4, 5, 6, 7);
    private static readonly CaptureEngine.StartResult ObsRefused = new("OBS hook refused the window.", ObsUnavailable: true);
    private static readonly CaptureEngine.StartResult WindowRefused = new("Window capture item refused.", WindowUnavailable: true);
    private static readonly CaptureHealthReading Lossy = new(20, 60, 300, 1, SlotLoss: true, LowThroughput: true);

    private static GameCaptureKey Key(S source = S.Automatic, F? fallback = null, string display = "display-1") =>
        new(Owner, "game", display, @"\\.\DISPLAY1", source, fallback);

    private sealed class Rig(bool syntheticWindowFirst = false)
    {
        // Keep exercising the guarded content probe with an authorized synthetic alternative.
        internal readonly GameCaptureSessions Sessions = syntheticWindowFirst
            ? new((_, _) => [B.GameWindowGraphics, B.ObsGame]) : new();
        internal readonly List<string> Log = [];
        internal readonly Dictionary<B, CaptureEngine.StartResult> Results = [];
        internal readonly HashSet<B> Denied = [];
        internal bool TargetCurrent = true;
        internal GameCaptureRun Run(GameCaptureKey key, bool window = true) =>
            Sessions.Run(key, window, () => TargetCurrent, route => !Denied.Contains(route),
                route => { Log.Add("start:" + route); return Results.TryGetValue(route, out var r) ? r : new(null); },
                route => { Log.Add("stop:" + route); Sessions.Detach(); });
        internal B? Loss(long at, CaptureHealthState state = CaptureHealthState.MissingFrames, CaptureHealthReading? reading = null,
            bool drawable = true, bool authorized = true) =>
            Sessions.ObserveDelivery(at, state, reading ?? Lossy, drawable, authorized, Owner, "display-1");
    }

    [Fact]
    public void Plans_prefer_obs_for_automatic_and_never_widen_explicit_or_saved_no_widen()
    {
        Assert.Equal(new[] { B.ObsGame, B.GameWindowGraphics, B.MonitorOnlyDuplication }, GameCaptureRouting.Plan(S.Automatic, null, true));
        Assert.Equal(new[] { B.ObsGame, B.GameWindowGraphics, B.MonitorOnlyDuplication }, GameCaptureRouting.Plan(S.Automatic, F.WholeDisplay, true));
        Assert.Equal(new[] { B.ObsGame, B.GameWindowGraphics }, GameCaptureRouting.Plan(S.Automatic, F.GameWindow, true));
        Assert.Equal(new[] { B.ObsGame }, GameCaptureRouting.Plan(S.Automatic, F.None, true));
        Assert.Empty(GameCaptureRouting.Plan(S.Automatic, F.Unknown, true));
        Assert.Empty(GameCaptureRouting.Plan(S.Automatic, (F)42, true));
        Assert.Equal(new[] { B.ObsGame, B.MonitorOnlyDuplication }, GameCaptureRouting.Plan(S.Automatic, null, false));
        Assert.Equal(new[] { B.ObsGame }, GameCaptureRouting.Plan(S.Automatic, F.GameWindow, false));
        foreach (F? fallback in new F?[] { null, F.None, F.GameWindow, F.WholeDisplay, F.Unknown, (F)42 })
        {
            Assert.Equal(new[] { B.ObsGame }, GameCaptureRouting.Plan(S.ObsGameHook, fallback, true));
            Assert.Equal(new[] { B.ObsGame }, GameCaptureRouting.Plan(S.ObsGameHook, fallback, false));
        }
        Assert.Empty(GameCaptureRouting.Plan(S.GameWindowOnly, null, true));
        Assert.Empty(GameCaptureRouting.Plan(S.DisplayDuplication, null, true));
        Assert.True(GameCaptureRouting.Routes(S.Automatic, false));
        Assert.True(GameCaptureRouting.Routes(S.ObsGameHook, false));
        Assert.False(GameCaptureRouting.Routes(S.ObsGameHook, true));
        Assert.False(GameCaptureRouting.Routes(S.GameWindowOnly, false));
        Assert.False(GameCaptureRouting.Routes(S.AllowDisplayFallback, false));
    }

    [Theory]
    [InlineData(19045, false)]
    [InlineData(21999, false)]
    [InlineData(22000, true)]
    [InlineData(26100, true)]
    public void Automatic_uses_obs_first_and_skips_window_capture_on_windows_10(int build, bool window)
    {
        Assert.True(CaptureSourcePolicy.SupportsExplicitGameWindow(build));
        Assert.Equal(window, CaptureSourcePolicy.SupportsAutomaticGameWindow(build));
        var healthy = new Rig();
        Assert.Equal(B.ObsGame, healthy.Run(Key(), window).Adopted);
        Assert.Equal(new[] { "start:ObsGame" }, healthy.Log);
        var fallback = new Rig { Results = { [B.ObsGame] = ObsRefused } };
        Assert.Equal(window ? B.GameWindowGraphics : B.MonitorOnlyDuplication, fallback.Run(Key(), window).Adopted);
        Assert.Equal(new[] { "start:ObsGame", window ? "start:GameWindowGraphics" : "start:MonitorOnlyDuplication" }, fallback.Log);
        if (window) return;

        var content = new ContentRig();
        Assert.Null(content.Observe(healthy, 0));
        Assert.Equal(0, content.Probes);
        foreach (F? choice in new F?[] { null, F.WholeDisplay, F.GameWindow, F.None })
        {
            var denied = new Rig { Results = { [B.ObsGame] = ObsRefused }, Denied = { B.MonitorOnlyDuplication } };
            Assert.NotNull(denied.Run(Key(fallback: choice), window).Error);
            Assert.Equal(new[] { "start:ObsGame" }, denied.Log);
        }
    }

    [Fact]
    public void Automatic_same_window_switch_is_silent()
    {
        var rig = new Rig { Results = { [B.ObsGame] = ObsRefused } };
        var run = rig.Run(Key());
        Assert.Null(run.Error);
        Assert.Equal(B.GameWindowGraphics, run.Adopted);
        Assert.Equal(CaptureFallbackNotice.None, run.Notice);
        Assert.Equal(new[] { "start:ObsGame", "start:GameWindowGraphics" }, rig.Log);
    }

    [Fact]
    public void Explicit_obs_refusal_retries_obs_only_and_denied_obs_starts_nothing()
    {
        var rig = new Rig { Results = { [B.ObsGame] = ObsRefused } };
        var first = rig.Run(Key(S.ObsGameHook));
        Assert.Equal(ObsRefused.Error, first.Error);
        Assert.Null(first.Adopted);
        Assert.Equal(CaptureFallbackNotice.None, first.Notice);
        Assert.Equal(new[] { "start:ObsGame" }, rig.Log);
        rig.Results.Remove(B.ObsGame);
        var second = rig.Run(Key(S.ObsGameHook));
        Assert.Equal(B.ObsGame, second.Adopted);
        Assert.Equal(CaptureFallbackNotice.None, second.Notice);
        Assert.Equal(new[] { "start:ObsGame", "start:ObsGame" }, rig.Log);

        var denied = new Rig { Denied = { B.ObsGame } };
        Assert.NotNull(denied.Run(Key(S.ObsGameHook)).Error);
        Assert.Empty(denied.Log);
    }

    [Fact]
    public void Explicit_obs_delivery_loss_retries_same_backend_without_retirement()
    {
        var rig = new Rig();
        var key = Key(S.ObsGameHook, F.WholeDisplay);
        Assert.Equal(B.ObsGame, rig.Run(key).Adopted);
        Assert.Null(rig.Loss(1_000));
        Assert.Null(rig.Loss(10_999));
        Assert.Equal(B.ObsGame, rig.Loss(11_000));
        Assert.Empty(rig.Sessions.Retired);
        Assert.Equal(B.ObsGame, rig.Sessions.Active);
        rig.Sessions.Detach(); // Recorder schedules the same target through its existing lifecycle.
        Assert.Equal(B.ObsGame, rig.Run(key).Adopted);
        Assert.Equal(new[] { "start:ObsGame", "start:ObsGame" }, rig.Log);
    }

    [Fact]
    public void Display_fallback_requires_individual_authorization_and_is_announced()
    {
        var denied = new Rig { Results = { [B.GameWindowGraphics] = WindowRefused, [B.ObsGame] = ObsRefused }, Denied = { B.MonitorOnlyDuplication } };
        var refused = denied.Run(Key());
        Assert.NotNull(refused.Error);
        Assert.Null(refused.Adopted);
        Assert.DoesNotContain("start:MonitorOnlyDuplication", denied.Log);

        var allowed = new Rig { Results = { [B.GameWindowGraphics] = WindowRefused, [B.ObsGame] = ObsRefused } };
        var run = allowed.Run(Key());
        Assert.Equal(B.MonitorOnlyDuplication, run.Adopted);
        Assert.Equal(CaptureFallbackNotice.WholeDisplayFallback, run.Notice);
        Assert.Equal("OBS hook refused the window.", run.HookRefusal);

        var saved = new Rig { Results = { [B.GameWindowGraphics] = WindowRefused, [B.ObsGame] = ObsRefused } };
        Assert.NotNull(saved.Run(Key(fallback: F.GameWindow)).Error);
        Assert.DoesNotContain("start:MonitorOnlyDuplication", saved.Log);
    }

    [Fact]
    public void Authorization_loss_and_generic_failure_never_fall_through()
    {
        var lost = new Rig { TargetCurrent = false };
        Assert.NotNull(lost.Run(Key()).Error);
        Assert.Empty(lost.Log);

        var generic = new Rig { Results = { [B.ObsGame] = new("The encoder failed.") } };
        var run = generic.Run(Key());
        Assert.Equal("The encoder failed.", run.Error);
        Assert.Equal(new[] { "start:ObsGame", "stop:ObsGame" }, generic.Log);

        var windowFailure = new Rig { Results = { [B.ObsGame] = ObsRefused, [B.GameWindowGraphics] = new("The encoder failed.") } };
        Assert.Equal("The encoder failed.", windowFailure.Run(Key()).Error);
        Assert.Equal(new[] { "start:ObsGame", "start:GameWindowGraphics", "stop:GameWindowGraphics" }, windowFailure.Log);
    }

    [Fact]
    public void Sustained_delivery_loss_stops_before_the_next_route_and_retirement_is_sticky()
    {
        var rig = new Rig();
        Assert.Equal(B.ObsGame, rig.Run(Key()).Adopted);
        Assert.Null(rig.Loss(1_000));
        Assert.Null(rig.Loss(10_999));
        Assert.Equal(B.ObsGame, rig.Loss(11_000));
        Assert.Equal("stop:ObsGame", rig.Log[^1]);
        Assert.Null(rig.Sessions.Active);

        var next = rig.Run(Key());
        Assert.Equal(B.GameWindowGraphics, next.Adopted);
        Assert.Equal(CaptureFallbackNotice.None, next.Notice);
        Assert.True(rig.Log.IndexOf("stop:ObsGame") < rig.Log.IndexOf("start:GameWindowGraphics"));

        // A later exhausted pass starts a fresh attempt but never the retired route.
        rig.Results[B.GameWindowGraphics] = WindowRefused;
        rig.Denied.Add(B.MonitorOnlyDuplication);
        rig.Sessions.Detach();
        rig.Log.Clear();
        Assert.NotNull(rig.Run(Key()).Error);
        Assert.NotNull(rig.Run(Key()).Error);
        Assert.DoesNotContain("start:ObsGame", rig.Log);
        Assert.Contains(B.ObsGame, rig.Sessions.Retired);
    }

    [Fact]
    public void Static_interrupted_hidden_or_unauthorized_content_never_retires()
    {
        var rig = new Rig();
        rig.Run(Key());
        var lowOnly = new CaptureHealthReading(20, 60, 0, 1, SlotLoss: false, LowThroughput: true);
        var slotsOnly = new CaptureHealthReading(60, 60, 30, 1, SlotLoss: true, LowThroughput: false);
        foreach (var at in new long[] { 0, 5_000, 20_000, 40_000 })
        {
            Assert.Null(rig.Loss(at, reading: lowOnly));
            Assert.Null(rig.Loss(at, reading: slotsOnly));
            Assert.Null(rig.Loss(at, CaptureHealthState.Healthy));
            Assert.Null(rig.Loss(at, CaptureHealthState.Unknown));
            Assert.Null(rig.Loss(at, drawable: false));
            Assert.Null(rig.Loss(at, authorized: false));
        }
        Assert.Null(rig.Sessions.ObserveDelivery(60_000, CaptureHealthState.MissingFrames, Lossy, true, true, Owner, "display-2"));
        Assert.Null(rig.Sessions.ObserveDelivery(80_000, CaptureHealthState.MissingFrames, Lossy, true, true, new((IntPtr)9, 5, 6, 7), "display-1"));
        Assert.Equal(B.ObsGame, rig.Sessions.Active);
        Assert.DoesNotContain(rig.Log, entry => entry.StartsWith("stop:"));
    }

    [Fact]
    public void Last_permitted_method_is_never_retired_and_key_change_starts_fresh()
    {
        var only = new Rig();
        Assert.Equal(B.ObsGame, only.Run(Key(fallback: F.None)).Adopted);
        Assert.Null(only.Loss(0));
        Assert.Null(only.Loss(30_000));
        Assert.Equal(B.ObsGame, only.Sessions.Active);

        var rig = new Rig();
        rig.Run(Key());
        rig.Loss(0);
        Assert.Equal(B.ObsGame, rig.Loss(10_000));
        rig.Log.Clear();
        var moved = rig.Run(Key(display: "display-2"));
        Assert.Equal(B.ObsGame, moved.Adopted);
        Assert.Empty(rig.Sessions.Retired);
        Assert.Equal(new[] { "start:ObsGame" }, rig.Log);
    }

    // Stale OBS content: identical published picture while the same authorized window keeps changing.
    private static CaptureRecoveryPolicy.Reading Health(long at, ulong copies, ulong samples, long staticUs) =>
        new(default, at, new() { State = CaptureEngine.ObsContentState.SuspectStatic, Session = 1, Source = 2, Generation = 3,
            PublicationAgeUs = 100_000, SampleAgeUs = 200_000, CopyAgeUs = 100_000, StaticUs = staticUs, Copies = copies, Samples = samples });

    private static CaptureRecoveryPolicy.Reading[] StaleSequence() =>
        [Health(5_000_000, 240, 15, 3_800_000), Health(5_000_000, 240, 15, 3_800_000), Health(8_500_000, 480, 31, 7_500_000)];

    private sealed class ContentRig
    {
        internal readonly Queue<CaptureRecoveryPolicy.Reading> Readings = new(StaleSequence());
        internal int Probes;
        internal int Changes = 6;
        internal (long, CaptureEngine.ObsContentHealth)? Read() =>
            Readings.TryDequeue(out var r) ? (r.ReadUs, r.Health) : null;
        internal B? Observe(Rig rig, long nowMs, bool drawable = true, WindowOwner? owner = null)
        {
            var result = rig.Sessions.ObserveContent(nowMs, drawable, owner ?? Owner, "display-1", Read,
                target => { Probes++; return new(target, 5_100_000, 8_400_000, 12, Changes, true); });
            Assert.True(SpinWait.SpinUntil(() => !rig.Sessions.ContentProbePending, 5_000));
            return result;
        }
    }

    [Fact]
    public void Confirmed_stale_obs_content_retires_once_and_restarts_on_the_same_window()
    {
        var rig = new Rig();
        Assert.Equal(B.ObsGame, rig.Run(Key()).Adopted);
        var content = new ContentRig();
        Assert.Null(content.Observe(rig, 0)); // starts the bounded probe
        Assert.Equal(1, content.Probes);
        Assert.Equal(B.ObsGame, content.Observe(rig, 100));
        Assert.Contains(B.ObsGame, rig.Sessions.Retired);
        Assert.Equal("stop:ObsGame", rig.Log[^1]);
        Assert.Null(rig.Sessions.Active);
        rig.Log.Clear();
        Assert.Equal(B.GameWindowGraphics, rig.Run(Key()).Adopted);
        Assert.DoesNotContain("start:ObsGame", rig.Log);
        // Content observation is inert on the window route; the retired hook is never cycled back.
        var later = new ContentRig();
        Assert.Null(later.Observe(rig, 200_000));
        Assert.Equal(0, later.Probes);
        Assert.Equal(B.GameWindowGraphics, rig.Sessions.Active);
    }

    [Fact]
    public void A_stale_hook_does_not_hide_a_later_whole_display_warning()
    {
        var rig = new Rig { Results = { [B.GameWindowGraphics] = WindowRefused } };
        Assert.Equal(B.ObsGame, rig.Run(Key()).Adopted);
        var content = new ContentRig();
        Assert.Null(content.Observe(rig, 0));
        Assert.Equal(B.ObsGame, content.Observe(rig, 100));
        var run = rig.Run(Key());
        Assert.Equal(B.MonitorOnlyDuplication, run.Adopted);
        Assert.Equal(CaptureFallbackNotice.WholeDisplayFallback, run.Notice);
    }

    [Fact]
    public void Exhausted_retry_after_hook_retirement_still_announces_display_scope_once()
    {
        var rig = new Rig();
        Assert.Equal(B.ObsGame, rig.Run(Key(), window: false).Adopted);
        Assert.Null(rig.Loss(0));
        Assert.Equal(B.ObsGame, rig.Loss(10_000));
        rig.Denied.Add(B.MonitorOnlyDuplication);
        Assert.NotNull(rig.Run(Key(), window: false).Error);
        Assert.DoesNotContain("start:MonitorOnlyDuplication", rig.Log);
        rig.Denied.Clear();
        var retry = rig.Run(Key(), window: false);
        Assert.Equal(B.MonitorOnlyDuplication, retry.Adopted);
        Assert.Equal(B.ObsGame, retry.Preferred);
        Assert.Equal(CaptureFallbackNotice.WholeDisplayFallback, retry.Notice);
        rig.Sessions.Detach();
        Assert.Equal(CaptureFallbackNotice.None, rig.Run(Key(), window: false).Notice);
    }

    [Fact]
    public void Windows_10_delivery_loss_cannot_retire_obs_for_a_denied_display()
    {
        var rig = new Rig { Denied = { B.MonitorOnlyDuplication } };
        Assert.Equal(B.ObsGame, rig.Run(Key(), window: false).Adopted);
        Assert.Null(rig.Loss(0));
        Assert.Null(rig.Loss(10_000));
        Assert.Empty(rig.Sessions.Retired);
        Assert.Equal(new[] { "start:ObsGame" }, rig.Log);
    }

    [Fact]
    public void Genuinely_static_window_keeps_obs_and_backs_off()
    {
        bool prior = Log.IndependentlyEnabled;
        try
        {
            Log.SetEnabled(true);
            DiagnosticCursor cursor = default;
            _ = Log.ReadIncremental(ref cursor);
            var rig = new Rig();
            rig.Run(Key());
            var content = new ContentRig { Changes = 0 };
            Assert.Null(content.Observe(rig, 0));
            Assert.Null(content.Observe(rig, 100)); // inconclusive verdict consumed; backoff starts
            foreach (var r in StaleSequence()) content.Readings.Enqueue(r);
            Assert.Null(content.Observe(rig, 60_099));
            Assert.Equal(1, content.Probes);
            Assert.Null(content.Observe(rig, 60_100));
            Assert.Equal(2, content.Probes);
            Assert.Equal(B.ObsGame, rig.Sessions.Active);
            Assert.Empty(rig.Sessions.Retired);
            Assert.DoesNotContain(rig.Log, entry => entry.StartsWith("stop:"));
            var capture = Log.ReadIncremental(ref cursor)!.Entries.Where(e => e.Category == DiagnosticCategory.Capture);
            Assert.Equal("OBS game capture adopted", Assert.Single(capture).Message);
        }
        finally { Log.SetEnabled(prior); }

    }

    [Fact]
    public void Stale_probe_never_widens_scope_or_retires_the_last_method()
    {
        // A saved Automatic fallback cannot authorize even a content probe under explicit OBS.
        var only = new Rig();
        Assert.Equal(B.ObsGame, only.Run(Key(S.ObsGameHook, F.WholeDisplay)).Adopted);
        var none = new ContentRig();
        Assert.Null(none.Observe(only, 0));
        Assert.Equal(0, none.Probes);

        // Window route not individually authorized, window not drawable, or another owner: no probe.
        var rig = new Rig();
        rig.Run(Key());
        var refused = new ContentRig();
        rig.Denied.Add(B.GameWindowGraphics);
        Assert.Null(refused.Observe(rig, 0));
        rig.Denied.Clear();
        Assert.Null(refused.Observe(rig, 0, drawable: false));
        Assert.Null(refused.Observe(rig, 0, owner: new((IntPtr)9, 5, 6, 7)));
        Assert.Equal(0, refused.Probes);

        // The window route already failed in this attempt (Automatic fell through to OBS).
        var failed = new Rig(syntheticWindowFirst: true);
        failed.Results[B.GameWindowGraphics] = WindowRefused;
        Assert.Equal(B.ObsGame, failed.Run(Key()).Adopted);
        var content = new ContentRig();
        Assert.Null(content.Observe(failed, 0));
        Assert.Equal(0, content.Probes);
        Assert.Equal(B.ObsGame, failed.Sessions.Active);
    }

    [Fact]
    public void Stale_verdict_from_a_replaced_graph_is_ignored()
    {
        var rig = new Rig();
        rig.Run(Key());
        var content = new ContentRig();
        using var gate = new ManualResetEventSlim();
        Assert.Null(rig.Sessions.ObserveContent(0, true, Owner, "display-1", content.Read,
            target => { gate.Wait(5_000); return new(target, 5_100_000, 8_400_000, 12, 6, true); }));
        rig.Sessions.Detach();
        Assert.Equal(B.ObsGame, rig.Run(Key()).Adopted); // same key, new graph
        gate.Set();
        Assert.True(SpinWait.SpinUntil(() => !rig.Sessions.ContentProbePending, 5_000));
        Assert.Null(content.Observe(rig, 100));
        Assert.Empty(rig.Sessions.Retired);
        Assert.Equal(B.ObsGame, rig.Sessions.Active);
    }
}
