using System.Text.Json;
using Muninn.Recording;

namespace Muninn.Tests;

public sealed class CaptureHealthTests
{
    private static readonly Guid Session = Guid.NewGuid();
    private static RecorderDiagnosticsSnapshot Row(long drops = 0) =>
        new(false, false, false, true, new RecorderState(true, "SECRET", "SECRET", ["SECRET"], [])
        { Mode = RecordingMode.GameTriggered }, null, new CaptureEngine.Stats { Running = 1, DroppedFrames = drops },
        null, null, "SECRET") { RecordingSession = Session, GraphGeneration = 8, Position = new() { Sequence = 1 } };

    [Fact]
    public void Drops_require_consecutive_samples_from_one_running_graph()
    {
        CaptureHealthSampler samples = default;
        Assert.Null(samples.Observe(Row(3)).DroppedSinceSample);
        Assert.Equal(2, samples.Observe(Row(5)).DroppedSinceSample);
        Assert.Equal(0, samples.Observe(Row(5)).DroppedSinceSample);
        Assert.Null(samples.Observe(Row(2)).DroppedSinceSample);
        Assert.Null(samples.Observe(Row(5) with { Busy = true }).DroppedSinceSample);
        Assert.Null(samples.Observe(Row(8)).DroppedSinceSample);
        Assert.Null(samples.Observe(Row(9) with { GraphGeneration = 9 }).DroppedSinceSample);
        Assert.Null(samples.Observe(Row(10) with { GraphGeneration = 9, RecordingSession = Guid.NewGuid() }).DroppedSinceSample);
        Assert.Null(samples.Observe(Row(11) with { Stats = null }).DroppedSinceSample);
        Assert.Null(samples.Observe(Row(12)).DroppedSinceSample);
    }

    [Fact]
    public void Quiet_and_retained_pictures_are_not_conflated_with_missing_video()
    {
        var s = Row();
        Assert.Equal("recent-marker", CaptureHealth.PictureStatus(s));
        Assert.Equal("busy", CaptureHealth.PictureStatus(s with { Busy = true }));
        Assert.Equal("inactive", CaptureHealth.PictureStatus(s with { State = s.State! with { Running = false } }));
        Assert.Equal("unavailable", CaptureHealth.PictureStatus(s with { Position = null }));
        Assert.Equal("awaiting-frames", CaptureHealth.PictureStatus(s with { State = s.State! with { AwaitingFrames = true } }));
        s = s with { Position = new() };
        Assert.Equal("no-recent-marker", CaptureHealth.PictureStatus(s));
        Assert.Equal("no-buffered-video", CaptureHealth.PictureStatus(s with { ReplayMemory = new() }));
        Assert.Equal("retained-without-recent-marker", CaptureHealth.PictureStatus(s with { ReplayMemory = new() { VideoPackets = 90 } }));
    }

    [Fact]
    public void Audio_classifies_delivery_not_loudness()
    {
        var input = new EndpointStatus(0, EndpointFlow.Playback, EndpointStage.Streaming, 0, 48000, 2, 48000, 9, 1999, 0)
            { SilentPackets = 9, MixFormat = "SECRET" };
        Assert.Equal("recent-packet", CaptureHealth.AudioInput(input));
        Assert.Equal("no-recent-packet", CaptureHealth.AudioInput(input with { MillisecondsSincePacket = 2000 }));
        Assert.Equal("age-unknown", CaptureHealth.AudioInput(input with { MillisecondsSincePacket = null }));
        Assert.Equal("no-packets-yet", CaptureHealth.AudioInput(input with { PacketCount = 0 }));
        Assert.Equal("error", CaptureHealth.AudioInput(input with { HResult = -1, Stage = EndpointStage.Complete }));
        Assert.Equal("complete", CaptureHealth.AudioInput(input with { Stage = EndpointStage.Complete }));
        string json = JsonSerializer.Serialize(DiagnosticSession.RecordingData(Row() with { Audio = [input] }, new { }));
        Assert.Contains("recent-packet", json);
        Assert.DoesNotContain("SECRET", json);
    }

    [Theory]
    [InlineData(1, "higher-priority-source")]
    [InlineData(2, "awaiting-probe")]
    [InlineData(3, "awaiting-call-evidence")]
    [InlineData(4, "window-or-policy-ineligible")]
    [InlineData(5, "retry-backoff")]
    [InlineData(6, "starting")]
    [InlineData(7, "capturing")]
    [InlineData(8, "display-denied")]
    [InlineData(9, "awaiting-drawable-window")]
    [InlineData(99, "unavailable")]
    public void Discord_decisions_are_fixed_labels_even_without_a_running_capture(int gate, string label)
    {
        var sample = Row();
        var row = sample with { LastDiscordGate = gate, State = sample.State! with { Running = false } };
        string json = JsonSerializer.Serialize(DiagnosticSession.RecordingData(row, new { }));
        Assert.Contains(label, json);
        Assert.DoesNotContain("SECRET", json);
        Assert.Equal("unavailable", new CaptureHealthSampler().Observe(row with { Busy = true }).DiscordWindow);
    }

    [Fact]
    public void Route_labels_never_copy_private_audio_identifiers()
    {
        Assert.Equal("game", CaptureHealth.Role(new(EndpointFlow.Playback, "muninn:app:game", "SECRET")));
        Assert.Equal("chat", CaptureHealth.Role(new(EndpointFlow.Playback, "muninn:app:chat", "SECRET")));
        Assert.Equal("playback", CaptureHealth.Role(new(EndpointFlow.Playback, "muninn:mixer:SECRET", "SECRET")));
        Assert.Equal("microphone", CaptureHealth.Role(new(EndpointFlow.Microphone, "SECRET", "SECRET")));
        Assert.Equal("disabled", CaptureHealth.Role(new(EndpointFlow.Playback, "SECRET", "SECRET", false)));
    }

    [Fact]
    public void Keep_mixer_activity_and_static_obs_observations_even_when_markers_are_fresh()
    {
        var signal = CaptureEngine.ToEndpointStatus(new CaptureEngine.NativeAudioSignal
        {
            TrackIndex = 1, PacketCount = 42, NonzeroPackets = 18, NonzeroMixerBlocks = 16,
            SelectedId = "SECRET", ResolvedId = "SECRET", DefaultCaptureId = "SECRET"
        });
        var snapshot = Row() with
        {
            Audio = [signal], AudioPlan = new(90, 2, false, false, true, ["game", "chat"]),
            ObsContent = new() { Copies = 200, Changes = 14, StaticUs = 2000000 }
        };
        string json = JsonSerializer.Serialize(DiagnosticSession.RecordingData(snapshot, new { }));
        using var bundle = JsonDocument.Parse(json);
        var root = bundle.RootElement;
        Assert.Equal(18, root.GetProperty("Audio")[0].GetProperty("NonzeroPackets").GetInt64());
        Assert.Equal(16, root.GetProperty("Audio")[0].GetProperty("NonzeroMixerBlocks").GetInt64());
        Assert.Equal("chat", root.GetProperty("AudioPlan").GetProperty("LaneRoles")[1].GetString());
        Assert.Equal(2000000, root.GetProperty("obsContent").GetProperty("StaticUs").GetInt64());
        Assert.Equal("recent-marker", root.GetProperty("captureHealth").GetProperty("Picture").GetString());
        Assert.DoesNotContain("SECRET", json);
    }
}
