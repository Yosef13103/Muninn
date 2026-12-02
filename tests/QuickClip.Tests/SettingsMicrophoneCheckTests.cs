using QuickClip.Recording;
using static QuickClip.Recording.CaptureEngine;

namespace QuickClip.Tests;

public sealed class SettingsMicrophoneCheckTests
{
    private sealed class Fixture
    {
        internal bool Admitted = true;
        internal long Time;
        internal int Starts, Reads, Stops, Finishes, Plays;
        internal int Count = 4;
        internal (int Result, long Token) StartResult = (0, 17);
        internal NativeAudioSignal? Signal = new NativeAudioSignal
        {
            Flow = EndpointFlow.Microphone, ActualFlow = 1, SelectedId = "mic-a", ResolvedId = "mic-a",
            Stage = EndpointStage.Streaming, MillisecondsSincePacket = 10, RecentPeak = .25f
        };
        internal short[]? Buffer;
        internal byte[]? Wave;
        internal Func<CancellationToken, bool> Play = _ => true;
        internal SettingsMicrophoneCheck Create() => new(() => Admitted,
            id => { Assert.Equal("mic-a", id); Starts++; return StartResult; },
            token => { Assert.Equal(17L, token); Reads++; return Signal; },
            (token, buffer) =>
            {
                Assert.Equal(17L, token);
                Buffer = buffer;
                buffer[0] = 123; buffer[1] = -123;
                return Count;
            },
            token => { Assert.Equal(17L, token); Finishes++; return true; },
            token => { Assert.Equal(17L, token); Stops++; },
            (wave, cancellation) => { Interlocked.Increment(ref Plays); Wave = wave; return Play(cancellation); },
            () => Time);
        internal void Complete() => Signal = Signal!.Value with { Stage = EndpointStage.Complete };
    }

    [Fact]
    public void Protected_or_invalid_selection_never_starts_and_busy_start_does_not_create_token()
    {
        var f = new Fixture { Admitted = false };
        var check = f.Create();
        Assert.False(check.Start("mic-a"));
        check.Tick("mic-a");
        Assert.Equal(0, f.Starts);
        Assert.Equal(0, f.Reads);
        f.Admitted = true;
        Assert.False(check.Start(""));
        Assert.False(check.Start(new string('x', 512)));
        Assert.Equal(0, f.Starts);
        f.StartResult = (unchecked((int)0x800700AA), 0);
        Assert.False(check.Start("mic-a"));
        Assert.Contains("busy", check.Status);
        Assert.False(check.Busy);
        Assert.Equal(0, f.Stops);
    }

    [Fact]
    public void Finish_at_five_seconds_and_timeout_stop_once_without_playback()
    {
        var f = new Fixture();
        var check = f.Create();
        Assert.True(check.Start("mic-a"));
        Assert.False(check.Start("mic-a"));
        check.Tick("mic-a");
        Assert.True(check.Level > 0);
        f.Time = 4999;
        check.Tick("mic-a");
        Assert.Equal(0, f.Finishes);
        f.Time = 5000;
        check.Tick("mic-a");
        Assert.Equal(1, f.Finishes);
        Assert.False(check.CanFinish);
        check.Finish();
        Assert.Equal(1, f.Finishes);
        f.Time = 12000;
        check.Tick("mic-a");
        Assert.False(check.Busy);
        Assert.Equal(0, check.Level);
        Assert.Equal(1, f.Stops);
        Assert.Equal(0, f.Plays);
        Assert.Contains("timed out", check.Status);
        check.Cancel();
        Assert.Equal(1, f.Stops);
    }

    [Theory]
    [InlineData("mic-b", true)]
    [InlineData("mic-a", false)]
    public void Selection_or_admission_loss_revokes_before_reading_sample(string selected, bool admitted)
    {
        var f = new Fixture();
        var check = f.Create();
        Assert.True(check.Start("mic-a"));
        f.Complete();
        f.Admitted = admitted;
        check.Tick(selected);
        Assert.False(check.Busy);
        Assert.Equal(1, f.Stops);
        Assert.Equal(0, f.Reads);
        Assert.Null(f.Buffer);
        Assert.Equal(0, f.Plays);
    }

    [Fact]
    public void Wrong_resolved_endpoint_or_stale_packets_never_drive_a_valid_test()
    {
        var f = new Fixture();
        var check = f.Create();
        var signal = f.Signal!.Value;
        Assert.True(SettingsMicrophoneCheck.MatchesExact(signal, "MIC-A"));
        Assert.False(SettingsMicrophoneCheck.MatchesExact(signal with { ActualFlow = 0 }, "mic-a"));
        Assert.False(SettingsMicrophoneCheck.MatchesExact(signal with { ResolvedId = "mic-b" }, "mic-a"));
        Assert.Equal(0, SettingsMicrophoneCheck.Meter(signal with { MillisecondsSincePacket = 501 }));
        Assert.Equal(0, SettingsMicrophoneCheck.Meter(signal with { HResult = -1 }));
        Assert.True(check.Start("mic-a"));
        f.Signal = signal with { ResolvedId = "mic-b", Stage = EndpointStage.Complete };
        check.Tick("mic-a");
        Assert.False(check.Busy);
        Assert.Equal(1, f.Stops);
        Assert.Null(f.Buffer);
        Assert.Equal(0, f.Plays);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(MicrophoneSampleCapacity + 2)]
    public void Invalid_native_sample_is_cleared_without_playback(int count)
    {
        var f = new Fixture { Count = count };
        var check = f.Create();
        Assert.True(check.Start("mic-a"));
        f.Complete();
        check.Tick("mic-a");
        Assert.False(check.Busy);
        Assert.Equal(1, f.Stops);
        Assert.All(f.Buffer!, value => Assert.Equal((short)0, value));
        Assert.Equal(0, f.Plays);
    }

    [Fact]
    public async Task Completed_sample_is_played_once_and_all_pcm_is_cleared()
    {
        var f = new Fixture();
        var check = f.Create();
        Assert.True(check.Start("mic-a"));
        f.Complete();
        check.Tick("mic-a");
        Assert.Equal(1, f.Stops);
        Assert.All(f.Buffer!, value => Assert.Equal((short)0, value));
        await Drain(check);
        Assert.Equal(1, f.Plays);
        Assert.Equal("Microphone sample played.", check.Status);
        Assert.All(f.Wave!, value => Assert.Equal((byte)0, value));
    }

    [Fact]
    public async Task Cancel_playback_keeps_ownership_until_worker_stops_then_clears_wave()
    {
        var f = new Fixture();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Play = cancellation =>
        {
            entered.TrySetResult();
            return !cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
        };
        var check = f.Create();
        Assert.True(check.Start("mic-a"));
        f.Complete();
        check.Tick("mic-a");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        check.Cancel("View closed.");
        Assert.False(check.Start("mic-a"));
        await Drain(check);
        Assert.Equal("View closed.", check.Status);
        Assert.Equal(1, f.Stops);
        Assert.All(f.Wave!, value => Assert.Equal((byte)0, value));
    }

    private static async Task Drain(SettingsMicrophoneCheck check)
    {
        for (int i = 0; i < 100 && check.Busy; i++)
        {
            await Task.Delay(10);
            check.Tick("mic-a");
        }
        Assert.False(check.Busy);
    }
}
