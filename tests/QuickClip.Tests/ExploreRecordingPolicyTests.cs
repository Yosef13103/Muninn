using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class ExploreRecordingPolicyTests
{
    [Theory]
    [InlineData(int.MinValue, false, false)]
    [InlineData(0, false, false)]
    [InlineData(1, false, true)]
    [InlineData(9, false, true)]
    [InlineData(10, true, true)]
    [InlineData(77, true, true)]
    [InlineData(300, true, true)]
    [InlineData(301, false, false)]
    [InlineData(int.MaxValue, false, false)]
    public void Duration_bounds_are_enforced_before_engine_start(int seconds, bool custom, bool engine)
    {
        Assert.Equal(custom, RecordingPresets.ValidCustomBufferSeconds(seconds));
        Assert.Equal(engine, RecordingPresets.ValidEngineBufferSeconds(seconds));
        var settings = new AppSettings { BufferSeconds = seconds };
        if (engine) Assert.Equal(seconds, RecordingVideoOptions.Resolve(settings).ReplaySeconds);
        else Assert.Throws<ArgumentOutOfRangeException>(() => RecordingVideoOptions.Resolve(settings));
    }

    [Fact]
    public void Estimate_accounts_for_audio_and_bounds_extreme_arithmetic()
    {
        long videoOnly = RecordingPresets.EstimateRamBytes(16000, 0, 77);
        long withAudio = RecordingPresets.EstimateRamBytes(16000, 2, 77);
        Assert.Equal((long)(16000 * 1000d / 8 * 80 * 1.05) + 16L * 1024 * 1024, videoOnly);
        Assert.True(withAudio > videoOnly);
        Assert.Equal(RecordingPresets.EstimateRamBytes(250000, 17, 300),
            RecordingPresets.EstimateRamBytes(int.MaxValue, int.MaxValue, int.MaxValue));
        Assert.Equal(16L * 1024 * 1024,
            RecordingPresets.EstimateRamBytes(int.MinValue, int.MinValue, int.MinValue));
    }

    [Theory]
    [InlineData(19040, false)]
    [InlineData(19041, true)]
    [InlineData(19045, true)]
    [InlineData(22000, true)]
    public void Process_audio_os_floor_does_not_claim_product_availability(int build, bool probe)
    {
        Assert.Equal(probe, AudioRouting.CanProbeProcessLoopback(build));
        Assert.False(AudioRouting.SeparateTracks);
    }
}
