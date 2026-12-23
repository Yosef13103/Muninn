using System.Runtime.InteropServices;
using Muninn.NativeUi;
using Muninn.Recording;
using Policy = Muninn.Recording.CaptureRecoveryPolicy;

namespace Muninn.Tests;

/// <summary>Exact-window Graphics Capture is silent while its window does not change. Synthetic only: no window, session,
/// encoder or audio device is opened.</summary>
public sealed class QuietWindowCaptureTests
{
    [DllImport("MuninnCapture.dll")]
    private static extern int qc_test_quiet_window_capture();

    private const long Second = 1_000_000;
    private const string Display = "fixture-display";
    private static readonly WindowOwner Owner = new(new IntPtr(101), 102, 103, 104);

    private static CaptureEngine.WindowCaptureStatus Status(long quietUs, long frames = 5, long source = 1, long retainedUs = 20 * Second) =>
        new() { Session = 1, Source = source, Frames = frames, QuietUs = quietUs, RetainedUs = retainedUs };

    [Fact]
    public void Native_watchdog_keeps_a_quiet_window_but_not_a_stopped_silent_or_foreign_one()
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        Assert.Equal(0, qc_test_quiet_window_capture());
    }

    [Fact]
    public void Quiet_state_requires_a_delivered_frame_and_a_vouched_silence()
    {
        Assert.Equal(TimeSpan.FromSeconds(20), QuietReplay.From(false, Status(5 * Second))!.Retained);
        Assert.Equal(TimeSpan.Zero, QuietReplay.From(false, Status(5 * Second, retainedUs: -1))!.Retained);
        Assert.Null(QuietReplay.From(true, Status(5 * Second)));
        Assert.Null(QuietReplay.From(false, null));
        Assert.Null(QuietReplay.From(false, Status(-1)));
        Assert.Null(QuietReplay.From(false, Status(-1, frames: 0)));
        Assert.Null(QuietReplay.From(false, Status(QuietReplay.MinimumQuietUs - 1)));
    }

    [Fact]
    public void Quiet_window_without_a_verified_endpoint_stays_paused_and_cannot_save()
    {
        var starting = new RecorderState(true, null, "Fixture", [], []) { Mode = RecordingMode.GameTriggered };
        Assert.Equal("Starting", NativeWindow.PresentReplay(true, true, starting, false).Label);

        var quiet = starting with { AwaitingFrames = true };
        var facts = new NativeWindow.ReplayFacts(NativeWindow.ReplaySource.Game, RetainedSeconds: 20);
        var view = NativeWindow.PresentReplay(true, true, quiet, false, facts);
        Assert.Equal("Paused, no new frames", view.Label);
        Assert.Equal(NativeWindow.ReplayMark.Paused, view.Mark);
        Assert.False(view.CanSave);
        var popup = NativeWindow.PresentReplayPopover(true, true, quiet, view, facts, null, 60);
        Assert.Equal("Paused, no new frames", popup.Title);
        Assert.Contains("20 s of earlier replay is still in memory", popup.Description);
        var empty = NativeWindow.PresentReplayPopover(true, true, quiet, view, facts with { RetainedSeconds = 0 }, null, 60);
        Assert.DoesNotContain("still in memory", empty.Description);

        // Real recovery, denial and readiness keep precedence over the quiet state.
        Assert.Equal("Recovering", NativeWindow.PresentReplay(true, true, quiet with { Mode = RecordingMode.Recovering }, false).Label);
        Assert.Equal("Can't record", NativeWindow.PresentReplay(true, true, quiet with { Error = "failed" }, false).Label);
        Assert.Equal("Waiting for source", NativeWindow.PresentReplay(true, true, quiet with { Running = false }, false).Label);
        Assert.True(NativeWindow.PresentReplay(true, true, quiet with { ReadyEpoch = 7 }, false).CanSave);
    }

    [Fact]
    public void Save_request_without_a_retained_epoch_is_refused_with_the_real_reason()
    {
        var quiet = new RecorderState(true, null, "Fixture", [], []) { Mode = RecordingMode.GameTriggered, AwaitingFrames = true };
        var refusal = ReplaySaveFailure.CheckRequest(quiet, personal: true, requireReady: true);
        Assert.Contains("not changing", refusal!.Message);
        Assert.Contains("still filling",
            ReplaySaveFailure.CheckRequest(quiet with { AwaitingFrames = false }, true, true)!.Message);
        Assert.Null(ReplaySaveFailure.CheckRequest(quiet with { ReadyEpoch = 7 }, true, true));
    }

    [Fact]
    public void Short_burst_between_polls_can_be_saved_without_becoming_live_ready()
    {
        var readiness = new ReplayReadiness();
        var status = Status(3 * Second, retainedUs: 48_883_334);
        var quiet = readiness.ObserveQuietWindow(true, status)!;
        var state = new RecorderState(true, null, "Fixture", [], [])
        {
            Mode = RecordingMode.GameTriggered, AwaitingFrames = true, RetainedWindowEpoch = quiet.SaveEpoch
        };
        Assert.Null(state.ReadyEpoch);
        Assert.NotNull(state.SaveEpoch);
        Assert.Null(ReplaySaveFailure.CheckRequest(state, true, true));
        var facts = new NativeWindow.ReplayFacts(NativeWindow.ReplaySource.Game, TargetSeconds: 60,
            RetainedSeconds: quiet.Retained.TotalSeconds);
        var view = NativeWindow.PresentReplay(true, true, state, false, facts);
        Assert.Equal(NativeWindow.ReplayMark.Ready, view.Mark);
        Assert.True(view.CanSave);
        Assert.Equal("Replay active · window still", view.Label);
        Assert.Contains("includes available audio", NativeWindow.PresentReplayPopover(true, true, state, view, facts, null, 60).Description);
        Assert.Contains("30 s", NativeWindow.PresentReplayPopover(true, true, state, view,
            facts with { TargetSeconds = 30 }, null, 60).Description);
        Assert.DoesNotContain("up to 0 s", NativeWindow.PresentReplayPopover(true, true, state, view,
            facts with { RetainedSeconds = .016 }, null, 60).Description);
        var endpoint = new CaptureEngine.ReplayPosition
        {
            Session = 1, Source = 1, FirstSequence = 1, Sequence = 707, EventUs = 52_419_188, FrameUs = 49_416_667
        };
        readiness.RequireSavePosition(state.SaveEpoch, endpoint, 533_333);
        Assert.Null(readiness.Observe(true, null, -1));
        Assert.Equal(state.SaveEpoch, readiness.Observe(true, endpoint, 533_333));
        Assert.Throws<IOException>(() => readiness.RequireSavePosition(state.SaveEpoch, endpoint with { Source = 2 }, 533_333));
        Assert.Throws<IOException>(() => readiness.RequireSavePosition(state.SaveEpoch, endpoint with { Session = 2 }, 533_333));
        Assert.Throws<IOException>(() => readiness.RequireSavePosition(state.SaveEpoch, endpoint, endpoint.FrameUs));
        Assert.Null(readiness.ObserveQuietWindow(false, status));
        Assert.Throws<IOException>(() => readiness.RequireSavePosition(state.SaveEpoch, endpoint, 533_333));
        Assert.NotEqual(state.SaveEpoch, readiness.ObserveQuietWindow(true, status)!.SaveEpoch);
        Assert.Null(readiness.ObserveQuietWindow(true, status with { QuietUs = -1 }));
        Assert.Null(readiness.ObserveQuietWindow(true, status with { RetainedUs = 0 })!.SaveEpoch);
        foreach (var invalid in new[] { state with { Running = false }, state with { DisplayDenied = true },
            state with { Mode = RecordingMode.Companion }, state with { Mode = RecordingMode.Recovering },
            state with { Error = "lost" }, state with { AwaitingFrames = false } })
            Assert.NotNull(ReplaySaveFailure.CheckRequest(invalid, true, true));
    }

    private sealed class Probe
    {
        internal readonly QuietWindowWatch Watch = new();
        internal int Calls;
        internal TaskCompletionSource<Policy.Motion?> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal bool Observe(long nowMs, CaptureEngine.WindowCaptureStatus? status, bool permitted = true,
            WindowOwner? owner = null, string display = Display) =>
            Watch.Observe(nowMs, status, permitted, owner ?? Owner, display, target =>
            {
                Interlocked.Increment(ref Calls);
                Target = target;
                return Result.Task.GetAwaiter().GetResult();
            });

        internal Policy.Target Target;

        internal void Finish(int changes, bool complete = true)
        {
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref Calls) > 0, 5000));
            Result.SetResult(new(Target, 0, 3_500_000, 14, changes, complete));
            Settle();
        }

        internal void Settle() => Assert.True(SpinWait.SpinUntil(() => !Watch.ProbePending, 5000));
    }

    [Fact]
    public void Dead_capture_is_retired_once_only_after_the_same_window_visibly_changed()
    {
        var probe = new Probe();
        Assert.False(probe.Observe(0, Status(QuietWindowWatch.ProbeAfterQuietUs - 1)));
        Assert.Equal(0, probe.Calls);
        Assert.False(probe.Observe(1_000, Status(10 * Second)));
        Assert.False(probe.Observe(2_000, Status(11 * Second))); // still sampling, and never two at once
        probe.Finish(changes: 5);
        Assert.Equal(1, probe.Calls);
        Assert.Equal(Owner, probe.Target.Owner);
        Assert.Equal(Display, probe.Target.DisplayIdentity);
        Assert.True(probe.Observe(5_000, Status(14 * Second)));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)] // the first difference alone may come from opening the sample
    [InlineData(5, false)]
    public void Unchanged_or_incomplete_sample_keeps_the_replay_and_backs_off(int changes, bool complete)
    {
        var probe = new Probe();
        Assert.False(probe.Observe(0, Status(10 * Second)));
        probe.Finish(changes, complete);
        Assert.False(probe.Observe(4_000, Status(14 * Second)));
        Assert.False(probe.Observe(4_000 + QuietWindowWatch.BackoffMs - 1, Status(40 * Second)));
        Assert.Equal(1, probe.Calls);
        Assert.False(probe.Observe(4_000 + QuietWindowWatch.BackoffMs, Status(44 * Second)));
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref probe.Calls) == 2, 5000));
        probe.Settle();
    }

    [Theory]
    [InlineData("frame")]
    [InlineData("source")]
    [InlineData("permission")]
    [InlineData("owner")]
    [InlineData("display")]
    [InlineData("loss")]
    public void Motion_is_ignored_when_the_capture_recovered_or_its_authority_changed(string change)
    {
        var probe = new Probe();
        Assert.False(probe.Observe(0, Status(10 * Second)));
        probe.Finish(changes: 5);
        Assert.False(change switch
        {
            "frame" => probe.Observe(4_000, Status(14 * Second, frames: 6)),
            "source" => probe.Observe(4_000, Status(14 * Second, source: 2)),
            "permission" => probe.Observe(4_000, Status(14 * Second), permitted: false),
            "owner" => probe.Observe(4_000, Status(14 * Second), owner: Owner with { ProcessId = 999 }),
            "display" => probe.Observe(4_000, Status(14 * Second), display: "other-display"),
            _ => probe.Observe(4_000, null),
        });
    }

    [Fact]
    public void Unauthorized_or_unvouched_silence_is_never_sampled_and_a_failed_sample_is_harmless()
    {
        var probe = new Probe();
        Assert.False(probe.Observe(0, Status(60 * Second), permitted: false));
        Assert.False(probe.Observe(0, Status(-1)));
        Assert.False(probe.Observe(0, Status(60 * Second, frames: 0)));
        Assert.False(probe.Observe(0, null));
        Assert.Equal(0, probe.Calls);

        Assert.False(probe.Observe(0, Status(60 * Second)));
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref probe.Calls) == 1, 5000));
        probe.Result.SetException(new InvalidOperationException("fixture"));
        probe.Settle();
        Assert.False(probe.Observe(4_000, Status(64 * Second)));
    }
}
