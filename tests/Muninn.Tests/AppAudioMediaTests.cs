using Muninn.Gallery;
using Muninn.Media;
using Muninn.Web;

namespace Muninn.Tests;

[Collection("media")]
public sealed class AppAudioMediaTests(MediaFixture media)
{
    // Deliberately include chat in the default mix. Any accidental reuse after muting
    // that stem leaks the chat tone into the output even if all other stems are correct.
    [Fact]
    public async Task App_stems_remain_editable_and_muted_chat_is_absent_from_shared_audio()
    {
        string source = media.Out("app-stems.mkv");
        string[] roles = ["Game", "Chat", "Music", "Microphone"];
        int[] frequencies = [300, 2000, 5000, 8000];
        var args = new List<string> { "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=25:duration=3" };
        foreach (int hz in frequencies)
            args.AddRange(["-f", "lavfi", "-i", $"sine=frequency={hz}:sample_rate=48000:duration=3"]);
        args.AddRange(["-filter_complex", "[1:a][2:a][3:a][4:a]amix=inputs=4:normalize=0[mix]",
            "-map", "0:v", "-map", "[mix]", "-metadata:s:a:0", "title=" + ExportBuilder.FullMixTitle,
            "-disposition:a:0", "default"]);
        for (int i = 0; i < roles.Length; i++)
            args.AddRange(["-map", $"{i+1}:a", $"-metadata:s:a:{i+1}", "title=" + roles[i],
                $"-disposition:a:{i+1}", "0"]);
        args.AddRange(["-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", "-ac", "2", source]);
        await MediaFixture.Run(args);

        var clip = await MediaInfo.ProbeAsync(source);
        var playback = Assert.IsType<PlaybackAudioPlan>(PlaybackAudioPlan.FromMedia(clip));
        Assert.Equal(1, playback.MixId);
        Assert.Equal(new[] { 2, 3, 4, 5 }, playback.Editable.Select(e => e.Id));
        var editor = EditorExportService.Describe(clip);
        Assert.Equal(roles, editor.Tracks.Select(t => t.Name));
        Assert.Equal(roles, Montage.TrackNames([clip], hybridAudio: true));
        var direct = ShareCopy.Plan(clip, media.Out("app-direct.mp4"), "libx264");
        Assert.Equal(clip.PlaybackMix!.Index, Assert.Single(direct.Tracks).StreamIndex);
        Assert.True(await MediaFixture.BandLevel(source, 0, 2000, .5, 1) > -35);

        var selected = editor.Tracks.Where(t => t.Name != "Chat").Select(t => new EditTrack(t.Index, 1)).ToArray();
        var edit = new EditSelection([new(.2, 2.7)], null, selected, "mp4", "high", null);
        var request = EditorExportService.Plan(clip, new ClipDetails(DateTimeOffset.UtcNow, "Synthetic"),
            edit, media.Out("app-edited.mp4"));
        await ExportRunner.RunAsync(ExportBuilder.BuildArgs(request), request.OutputPath, request.Duration,
            new Progress<double>(), CancellationToken.None);
        var result = await MediaInfo.ProbeAsync(request.OutputPath);
        Assert.Equal("aac", Assert.Single(result.Audio).Codec);
        Assert.InRange(result.Duration, 2.4, 2.6);
        foreach (int hz in frequencies)
        {
            double db = await MediaFixture.BandLevel(request.OutputPath, 0, hz, .5, 1);
            Assert.True(hz == 2000 ? db < -52 : db > -40, $"{hz} Hz measured {db} dB");
        }
    }
}
