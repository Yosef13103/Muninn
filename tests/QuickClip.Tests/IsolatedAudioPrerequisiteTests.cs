using System.Runtime.InteropServices;
using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class IsolatedAudioPrerequisiteTests
{
    [Theory]
    [InlineData(0, 0, 0, 1)]
    [InlineData(0, 1, 0, 0)]
    [InlineData(0, 0, 1, 0)]
    [InlineData(0, 1, 1, 0)]
    [InlineData(1, 0, 0, 1)]
    [InlineData(1, 1, 0, 1)]
    [InlineData(1, 0, 1, 1)]
    [InlineData(1, 1, 1, 1)]
    public void Native_admission_refuses_unqualified_split_graph_but_preserves_endpoint_and_simple_modes(
        int endpoint, int chat, int music, int expected)
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        Assert.Equal(expected, qc_test_isolated_audio_admission(endpoint, chat, music));
    }

    [Theory]
    [InlineData(0, 0, -1, 0)] // include never becomes a system mix
    [InlineData(1, 0, -1, 1)] // ordinary desktop retains its existing fallback
    [InlineData(1, 0, 0, 0)]
    [InlineData(1, 1, -1, 0)] // strict exclude never becomes a system mix
    [InlineData(0, 1, -1, 0)]
    [InlineData(1, 1, 0, 0)]
    [InlineData(2, 0, -1, 0)]
    [InlineData(3, 0, -1, 0)]
    [InlineData(2, 1, -1, 0)]
    [InlineData(3, 1, -1, 0)]
    [InlineData(99, 0, -1, 0)]
    public void Only_legacy_process_exclude_failure_may_fall_back_to_default_render(
        int kind, int strict, int result, int expected)
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        Assert.Equal(expected, qc_test_process_audio_fallback(kind, strict, result));
    }

    [Theory]
    [InlineData(0, 1)] // exact own-process creation stamp
    [InlineData(1, 0)] // same PID, different incarnation
    [InlineData(2, 0)] // unknown creation stamp
    [InlineData(3, 0)] // invalid PID
    [InlineData(4, 0)] // system PID (refused before opening)
    public void Native_process_lease_requires_exact_live_process_lifetime(int fixture, int expected)
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        Assert.Equal(expected, qc_test_process_audio_lease(fixture));
    }

    [Fact]
    public void Saved_legacy_split_preferences_do_not_admit_application_tracks_or_mutate_endpoint_routes()
    {
        var settings = new AppSettings
        {
            SplitChatAudio = true, SplitMusicAudio = true, RecordMic = false,
            UseAudioEndpoints = false, EndpointTracks = [new(EndpointFlow.Playback, "fixture", "Device")]
        };
        var before = settings.ToJson();
        var plan = AudioSourcePlan.Create(settings, () => throw new InvalidOperationException("No microphone"));
        Assert.False(AudioRouting.SeparateTracks);
        Assert.False(plan.SplitChat);
        Assert.False(plan.SplitMusic);
        Assert.Equal(1, plan.AudioTracks);
        Assert.Null(plan.Endpoints);
        Assert.Equal(before, settings.ToJson());
        settings.UseAudioEndpoints = true;
        before = settings.ToJson();
        plan = AudioSourcePlan.Create(settings, () => throw new InvalidOperationException("No microphone"));
        Assert.False(plan.SplitChat);
        Assert.False(plan.SplitMusic);
        Assert.Equal("fixture", Assert.Single(plan.Endpoints!).DeviceId);
        Assert.Equal(1, plan.AudioTracks);
        Assert.Equal(before, settings.ToJson());
    }

    [DllImport("QuickClipCapture.dll")]
    private static extern int qc_test_isolated_audio_admission(int endpointMode, int splitChat, int splitMusic);
    [DllImport("QuickClipCapture.dll")]
    private static extern int qc_test_process_audio_fallback(int kind, int isolated, int result);
    [DllImport("QuickClipCapture.dll")]
    private static extern int qc_test_process_audio_lease(int fixture);
}
