using QuickClip.Recording;
using QuickClip.Shell;
using B = QuickClip.Recording.CaptureEngine.MonitorBackend;
using S = QuickClip.Recording.AutomaticGameCaptureSource;
using F = QuickClip.Recording.AutomaticObsFallback;

namespace QuickClip.Tests;

public sealed class GameCaptureRoutingTests
{
    private static readonly WindowOwner Owner = new((IntPtr)4, 5, 6, 7);
    private static readonly CaptureEngine.StartResult ObsRefused = new("OBS hook refused the window.", ObsUnavailable: true);
    private static readonly CaptureEngine.StartResult WindowRefused = new("Window capture item refused.", WindowUnavailable: true);
    private static readonly CaptureHealthReading Lossy = new(20, 60, 300, 1, SlotLoss: true, LowThroughput: true);

    private static GameCaptureKey Key(S source = S.Automatic, F? fallback = null, string display = "display-1") =>
        new(Owner, "game", display, @"\\.\DISPLAY1", source, fallback);

    private sealed class Rig
    {
        internal readonly GameCaptureSessions Sessions = new();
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
    public void Plans_prefer_window_for_automatic_and_never_widen_explicit_or_saved_no_widen()
    {
        Assert.Equal(new[] { B.GameWindowGraphics, B.ObsGame, B.MonitorOnlyDuplication }, GameCaptureRouting.Plan(S.Automatic, null, true));
        Assert.Equal(new[] { B.GameWindowGraphics, B.ObsGame, B.MonitorOnlyDuplication }, GameCaptureRouting.Plan(S.Automatic, F.WholeDisplay, true));
        Assert.Equal(new[] { B.GameWindowGraphics, B.ObsGame }, GameCaptureRouting.Plan(S.Automatic, F.GameWindow, true));
        Assert.Equal(new[] { B.ObsGame }, GameCaptureRouting.Plan(S.Automatic, F.None, true));
        Assert.Empty(GameCaptureRouting.Plan(S.Automatic, F.Unknown, true));
        Assert.Empty(GameCaptureRouting.Plan(S.Automatic, (F)42, true));
        Assert.Equal(new[] { B.ObsGame, B.MonitorOnlyDuplication }, GameCaptureRouting.Plan(S.Automatic, null, false));
        Assert.Equal(new[] { B.ObsGame }, GameCaptureRouting.Plan(S.Automatic, F.GameWindow, false));
        Assert.Equal(new[] { B.ObsGame, B.GameWindowGraphics }, GameCaptureRouting.Plan(S.ObsGameHook, null, true));
        Assert.Equal(new[] { B.ObsGame, B.GameWindowGraphics }, GameCaptureRouting.Plan(S.ObsGameHook, F.WholeDisplay, true));
        Assert.Equal(new[] { B.ObsGame }, GameCaptureRouting.Plan(S.ObsGameHook, F.None, true));
        Assert.Empty(GameCaptureRouting.Plan(S.GameWindowOnly, null, true));
        Assert.Empty(GameCaptureRouting.Plan(S.DisplayDuplication, null, true));
        Assert.True(GameCaptureRouting.Routes(S.Automatic, false));
        Assert.True(GameCaptureRouting.Routes(S.ObsGameHook, false));
        Assert.False(GameCaptureRouting.Routes(S.ObsGameHook, true));
        Assert.False(GameCaptureRouting.Routes(S.GameWindowOnly, false));
        Assert.False(GameCaptureRouting.Routes(S.AllowDisplayFallback, false));
    }

    [Fact]
    public void Automatic_same_window_switch_is_silent()
    {
        var rig = new Rig { Results = { [B.GameWindowGraphics] = WindowRefused } };
        var run = rig.Run(Key());
        Assert.Null(run.Error);
        Assert.Equal(B.ObsGame, run.Adopted);
        Assert.Equal(CaptureFallbackNotice.None, run.Notice);
        Assert.Equal(new[] { "start:GameWindowGraphics", "start:ObsGame" }, rig.Log);
    }

    [Fact]
    public void Explicit_preference_fallback_notifies_once_and_failed_route_is_sticky()
    {
        var rig = new Rig { Results = { [B.ObsGame] = ObsRefused } };
        var first = rig.Run(Key(S.ObsGameHook));
        Assert.Equal(B.GameWindowGraphics, first.Adopted);
        Assert.Equal(CaptureFallbackNotice.PreferredUnavailable, first.Notice);
        var text = GameCaptureRouting.NoticeText(first.Notice, first.Preferred, first.Adopted);
        Assert.Contains("OBS game capture", text);
        Assert.Contains("Windows Graphics Capture", text);
        Assert.DoesNotContain("start:MonitorOnlyDuplication", rig.Log);

        rig.Sessions.Detach(); // ordinary source loss stops the graph; the lifecycle restarts the same session
        rig.Log.Clear();
        var second = rig.Run(Key(S.ObsGameHook));
        Assert.Equal(B.GameWindowGraphics, second.Adopted);
        Assert.Equal(CaptureFallbackNotice.None, second.Notice);
        Assert.Equal(new[] { "start:GameWindowGraphics" }, rig.Log);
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

        var generic = new Rig { Results = { [B.GameWindowGraphics] = new("The encoder failed.") } };
        var run = generic.Run(Key());
        Assert.Equal("The encoder failed.", run.Error);
        Assert.Equal(new[] { "start:GameWindowGraphics", "stop:GameWindowGraphics" }, generic.Log);
    }

    [Fact]
    public void Sustained_delivery_loss_stops_before_the_next_route_and_retirement_is_sticky()
    {
        var rig = new Rig();
        Assert.Equal(B.GameWindowGraphics, rig.Run(Key()).Adopted);
        Assert.Null(rig.Loss(1_000));
        Assert.Null(rig.Loss(10_999));
        Assert.Equal(B.GameWindowGraphics, rig.Loss(11_000));
        Assert.Equal("stop:GameWindowGraphics", rig.Log[^1]);
        Assert.Null(rig.Sessions.Active);

        var next = rig.Run(Key());
        Assert.Equal(B.ObsGame, next.Adopted);
        Assert.Equal(CaptureFallbackNotice.None, next.Notice);
        Assert.True(rig.Log.IndexOf("stop:GameWindowGraphics") < rig.Log.IndexOf("start:ObsGame"));

        // A later exhausted pass starts a fresh attempt but never the retired route.
        rig.Results[B.ObsGame] = ObsRefused;
        rig.Denied.Add(B.MonitorOnlyDuplication);
        rig.Sessions.Detach();
        rig.Log.Clear();
        Assert.NotNull(rig.Run(Key()).Error);
        Assert.NotNull(rig.Run(Key()).Error);
        Assert.DoesNotContain("start:GameWindowGraphics", rig.Log);
        Assert.Contains(B.GameWindowGraphics, rig.Sessions.Retired);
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
        Assert.Equal(B.GameWindowGraphics, rig.Sessions.Active);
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
        Assert.Equal(B.GameWindowGraphics, rig.Loss(10_000));
        rig.Log.Clear();
        var moved = rig.Run(Key(display: "display-2"));
        Assert.Equal(B.GameWindowGraphics, moved.Adopted);
        Assert.Empty(rig.Sessions.Retired);
        Assert.Equal(new[] { "start:GameWindowGraphics" }, rig.Log);
    }
}
