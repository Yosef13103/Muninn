using System.Security.Cryptography;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.Web;

namespace Muninn.Tests;

[Collection("media")]
public sealed class HdrExportPolicyTests(MediaFixture media)
{
    [Theory]
    [InlineData("smpte2084")]
    [InlineData("arib-std-b67")]
    public async Task Tagged_hdr_editor_save_and_replace_reject_before_queue_without_touching_source(string transfer)
    {
        string dir = Directory.CreateDirectory(media.Out($"guard-{transfer}")).FullName;
        string original = Path.Combine(dir, "original.mkv");
        var info = await CreateVideoAsync(original, "bt2020", transfer, "bt2020nc", "yuv420p10le");
        string originalHash = Hash(original);
        string destination = Path.Combine(dir, "save-as.mp4");

        var file = new FileInfo(original);
        var captured = new DateTimeOffset(file.CreationTimeUtc);
        var clip = new ClipItem(file, new ClipDetails(captured, "Generated", "HDR fixture"), new ClipHeader(null, captured));
        var library = new LibraryPageService(_ => Task.FromResult(new LibrarySnapshot([clip], 1)), () => 1,
            c => MediaSource.Capture(c.Path), new SessionMediaRegistry(), () => [dir]);
        string id = (await library.PageAsync(new(0, 10, "", true, false), 1, default)).Items.Single().Id;
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        var retention = new EditorReplacement(Path.Combine(dir, "journal"));
        var editor = new WebEditorService(library, jobs, replacement: retention);
        var draft = new EditSelection([new(0, 1)], new EditCrop(0, 0, 128, 80), [new(info.Audio.Single().Index, 1)], "mp4", "high", null);

        var saveError = await Assert.ThrowsAsync<ExportException>(
            () => editor.SubmitAsync(id, draft, default, exportDestination: destination));
        var replaceError = await Assert.ThrowsAsync<ExportException>(() => editor.ReplaceAsync(id, draft, default));
        Assert.Contains("can't preserve HDR", saveError.Message);
        Assert.Equal(saveError.Message, replaceError.Message);
        Assert.Empty(jobs.Snapshot());
        Assert.False(File.Exists(destination));
        Assert.Equal(originalHash, Hash(original));
        Assert.Equal([original], Directory.GetFiles(dir, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("smpte2084")]
    [InlineData("arib-std-b67")]
    public async Task Tagged_hdr_can_still_copy_video_and_export_audio(string transfer)
    {
        string original = media.Out($"allowed-{transfer}.mkv");
        var info = await CreateVideoAsync(original, "bt2020", transfer, "bt2020nc", "yuv420p10le");
        var plan = Request(info, media.Out($"copy-{transfer}.mkv")) with { VideoMode = VideoMode.Copy };
        var copy = await RunAsync(plan);
        Assert.Equal(("hevc", "yuv420p10le", transfer, "bt2020"),
            (copy.Video!.Codec, copy.Video.PixelFormat, copy.Video.ColorTransfer, copy.Video.ColorPrimaries));
        var frames = await DecodeVideoAsync(original);
        Assert.Equal(12, frames.Length);
        Assert.Equal(frames, await DecodeVideoAsync(copy.Path));

        var audio = await RunAsync(plan with
        {
            OutputPath = media.Out($"audio-{transfer}.m4a"), Container = Containers.M4a, VideoMode = VideoMode.Encode,
        });
        Assert.Null(audio.Video);
        Assert.Equal("aac", Assert.Single(audio.Audio).Codec);
        await MediaFixture.Run(["-xerror", "-i", audio.Path, "-map", "0:a:0", "-f", "null", "-"]);
    }

    [Theory]
    [InlineData("bt709", "bt709", "bt709", "yuv420p")]
    [InlineData("bt2020", "bt2020-10", "bt2020nc", "yuv420p10le")]
    public async Task Sdr_reencode_still_produces_a_decodable_edited_file(string primaries, string transfer, string colorspace, string pixfmt)
    {
        string original = media.Out($"sdr-{transfer}.mkv");
        var info = await CreateVideoAsync(original, primaries, transfer, colorspace, pixfmt);
        var plan = Request(info, media.Out($"sdr-{transfer}.mp4")) with
        {
            Container = Containers.Mp4, Crop = (0, 0, 128, 80),
        };
        var output = await RunAsync(plan);
        Assert.Equal((128, 80), (output.Video!.Width, output.Video.Height));
        Assert.Equal("h264", output.Video.Codec);
        Assert.Equal("yuv420p", output.Video.PixelFormat);
        Assert.Equal(12, (await DecodeVideoAsync(output.Path)).Length);
    }

    [Fact]
    public async Task An_over_cap_hdr_stream_copy_does_not_silently_retry_as_an_encode()
    {
        string original = media.Out("over-cap-pq.mkv");
        var info = await CreateVideoAsync(original, "bt2020", "smpte2084", "bt2020nc", "yuv420p10le");
        string sourceHash = Hash(original);
        string destination = media.Out("over-cap-pq-copy.mkv");
        var plan = TargetSizeExport.Plan(Request(info, destination) with { VideoMode = VideoMode.Copy }, .0001, adaptive: false);
        var error = await Assert.ThrowsAsync<ExportException>(() => TargetSizeExport.RunAsync(plan,
            plan.SizeCeilingBytes!.Value, null, new Progress<(int, double)>(), null, default));
        Assert.Contains("can't preserve HDR", error.Message);
        Assert.False(File.Exists(destination));
        Assert.Equal(sourceHash, Hash(original));
    }

    private static async Task<MediaInfo> CreateVideoAsync(string path, string primaries, string transfer, string colorspace, string pixfmt)
    {
        await MediaFixture.Run(["-f", "lavfi", "-i", $"testsrc2=size=160x90:rate=12,format={pixfmt},setparams=color_primaries={primaries}:color_trc={transfer}:colorspace={colorspace}",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
            "-t", "1", "-map", "0:v", "-map", "1:a",
            "-c:v", "libx265", "-pix_fmt", pixfmt, "-x265-params", $"pools=1:frame-threads=1:log-level=error:colorprim={primaries}:transfer={transfer}:colormatrix={colorspace}",
            "-color_primaries", primaries, "-color_trc", transfer, "-colorspace", colorspace, "-c:a", "aac", path]);
        var info = await MediaInfo.ProbeAsync(path, localOnly: true);
        Assert.Equal((transfer, pixfmt), (info.Video!.ColorTransfer, info.Video.PixelFormat));
        return info;
    }

    private static ExportRequest Request(MediaInfo input, string path)
    {
        var track = Assert.Single(input.Audio);
        return new()
        {
            Media = input, OutputPath = path, Container = Containers.Mkv, Start = 0, End = 1,
            EncoderId = "libx264", Tracks = [new(track.Index, track.Codec, track.Channels, track.BitRate, track.DisplayName, 1)],
        };
    }

    private static async Task<MediaInfo> RunAsync(ExportRequest plan)
    {
        await ExportRunner.RunAsync(ExportBuilder.BuildArgs(plan), plan.OutputPath, plan.Duration, new Progress<double>(), default);
        return await MediaInfo.ProbeAsync(plan.OutputPath, localOnly: true);
    }

    private static async Task<string[]> DecodeVideoAsync(string path)
    {
        var (exit, output, error) = await Proc.RunAsync(Deps.FFmpeg!,
            ["-hide_banner", "-nostdin", "-v", "error", "-xerror", "-i", path, "-map", "0:v:0", "-f", "framemd5", "-"]);
        Assert.True(exit == 0, error);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith('#')).Select(line => line.Split(',')[^1].Trim()).ToArray();
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
