using QuickClip.Media;

namespace QuickClip.Tests;

[Collection("media")]
public sealed class V22MediaMetadataTests(MediaFixture media)
{
    [Theory]
    [InlineData("24000/1001", 24000d / 1001)]
    [InlineData("60", 60)]
    public async Task Reported_fps_available_from_generated_mkv_and_mp4_not_recording_setting(string rate, double expected)
    {
        string mkv = media.Out($"v22-fps-{expected:0.00}.mkv");
        string mp4 = Path.ChangeExtension(mkv, ".mp4");
        await MediaFixture.Run(["-f", "lavfi", "-i", $"testsrc2=size=128x96:rate={rate}",
            "-t", "3", "-c:v", "libx264", "-preset", "ultrafast", "-threads", "2", mkv]);
        await MediaFixture.Run(["-i", mkv, "-map", "0:v:0", "-c", "copy", mp4]);
        foreach (string path in new[] { mkv, mp4 })
        {
            var video = Assert.IsType<VideoStreamInfo>((await MediaInfo.ProbeAsync(path)).Video);
            Assert.NotNull(video.ReportedAverageFps);
            Assert.NotNull(video.ReportedNominalFps);
            Assert.InRange(video.Fps, expected - .15, expected + .15);
            Assert.Equal(video.ReportedAverageFps!.Value, video.Fps);
        }
    }

    [Fact]
    public async Task Audio_only_has_no_video_fps_to_display()
    {
        string path = media.Out("v22-fps-audio.m4a");
        await MediaFixture.Run(["-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
            "-t", "1", "-c:a", "aac", path]);
        var info = await MediaInfo.ProbeAsync(path);
        Assert.Null(info.Video);
        Assert.DoesNotContain("fps", info.Summary);
    }
}
