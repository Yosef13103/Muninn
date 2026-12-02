using QuickClip.Media;

namespace QuickClip.Tests;

[Collection("media")]
public sealed class MultiRangeExportTests(MediaFixture media)
{
    private static TrackExport Track(AudioStreamInfo a, double volume = 1) =>
        new(a.Index, a.Codec, a.Channels, a.BitRate, a.DisplayName, volume);

    private async Task<ExportRequest> Request(string outName, Container container, IReadOnlyList<MediaRange>? ranges,
        double start = 0, double end = 0)
    {
        var src = await MediaInfo.ProbeAsync(media.TwoTracks);
        return new ExportRequest
        {
            Media = src,
            OutputPath = media.Out(outName),
            Container = container,
            Start = start,
            End = end,
            Ranges = ranges,
            Tracks = src.Audio.Select(a => Track(a)).ToList(),
            EncoderId = "libx264",
        };
    }

    private static string Graph(List<string> args) => args[args.IndexOf("-filter_complex") + 1];

    private static string After(List<string> args, string option) => args[args.IndexOf(option) + 1];

    private static readonly MediaRange[] TwoRanges = [new(0.5, 1.5), new(3, 4.5)];

    [Fact]
    public async Task Null_ranges_keep_the_exact_legacy_arguments()
    {
        var legacy = await Request("legacy.mp4", Containers.Mp4, null, start: 1, end: 4);
        Assert.Null(legacy.Ranges);
        Assert.Equal(3, legacy.Duration, 6);
        var args = ExportBuilder.BuildArgs(legacy);
        Assert.Equal("1", After(args, "-ss"));
        Assert.Equal("3", After(args, "-t"));
        Assert.Contains("-copypriorss:a", args);
        Assert.DoesNotContain(args, a => a.Contains("concat=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task One_range_uses_the_single_span_arguments()
    {
        var legacy = ExportBuilder.BuildArgs(await Request("one.mp4", Containers.Mp4, null, start: 1, end: 4));
        var unset = ExportBuilder.BuildArgs(await Request("one.mp4", Containers.Mp4, [new(1, 4)]));
        var matching = ExportBuilder.BuildArgs(await Request("one.mp4", Containers.Mp4, [new(1, 4)], start: 1, end: 4));
        Assert.Equal(legacy, unset);
        Assert.Equal(legacy, matching);
    }

    [Fact]
    public async Task Exactly_touching_ranges_join_but_a_real_gap_stays_cut()
    {
        var legacy = ExportBuilder.BuildArgs(await Request("touch.mp4", Containers.Mp4, null, start: 1, end: 3));
        var touching = ExportBuilder.BuildArgs(await Request("touch.mp4", Containers.Mp4, [new(1, 2), new(2, 3)]));
        Assert.Equal(legacy, touching);

        var gap = ExportBuilder.BuildArgs(await Request("gap.mp4", Containers.Mp4, [new(1, 2), new(2.001, 3)]));
        Assert.Contains("concat=n=2:v=1:a=2", Graph(gap));
    }

    [Fact]
    public async Task A_positive_gap_shorter_than_a_frame_is_still_cut_and_matches_metadata_ranges()
    {
        MediaRange[] nearTouch = [new(1, 2), new(2.0002, 3)];
        var request = await Request("near.mp4", Containers.Mp4, nearTouch);
        var resolved = MultiRangeExportGraph.Resolve(request);
        Assert.Equal(nearTouch, resolved.Ranges);
        Assert.Equal(MediaRanges.Normalize(nearTouch), resolved.Ranges);
        var graph = Graph(ExportBuilder.BuildArgs(request));
        Assert.Contains("concat=n=2:v=1:a=2", graph);
        Assert.Contains("trim=start=1.0002:end=2", graph);

        // Rounding-level differences (including a hair of overlap) are one continuous span.
        var rounding = MultiRangeExportGraph.Resolve(await Request("round.mp4", Containers.Mp4, [new(1, 2), new(2.0000005, 3)]));
        Assert.Null(rounding.Ranges);
        Assert.Equal(1, rounding.Start);
        Assert.Equal(3, rounding.End);
    }

    [Fact]
    public async Task Duration_is_the_sum_of_kept_ranges_and_the_request_copies_them()
    {
        var list = new List<MediaRange>(TwoRanges);
        var request = await Request("sum.mp4", Containers.Mp4, list);
        list[0] = new MediaRange(0, 5);
        list.Add(new MediaRange(5, 6));
        Assert.Equal(TwoRanges, request.Ranges);
        Assert.Equal(2.5, request.Duration, 6);
        Assert.Equal(2.5, (request with { Quality = "good" }).Duration, 6);
    }

    public static TheoryData<MediaRange[], double, double> InvalidRanges => new()
    {
        { [], 0, 0 },
        { [new(2, 3), new(1, 1.5)], 0, 0 },          // out of order
        { [new(1, 3), new(2, 4)], 0, 0 },            // overlap
        { [new(1, 2), new(5, 7)], 0, 0 },            // past the 6 s clip
        { [new(-1, 2), new(3, 4)], 0, 0 },           // before the clip
        { [new(double.NaN, 2), new(3, 4)], 0, 0 },
        { [new(1, double.PositiveInfinity)], 0, 0 },
        { [new(1, 1.01), new(3, 4)], 0, 0 },         // too short
        { [new(0.5, 1.5), new(3, 4.5)], 1, 4 },      // in/out points disagree with the ranges
    };

    [Theory]
    [MemberData(nameof(InvalidRanges))]
    public async Task Invalid_or_ambiguous_ranges_are_rejected(MediaRange[] ranges, double start, double end)
    {
        var request = await Request("bad.mp4", Containers.Mp4, ranges, start, end);
        Assert.Throws<ExportException>(() => ExportBuilder.BuildArgs(request));
    }

    [Fact]
    public async Task Too_many_ranges_are_rejected()
    {
        var ranges = Enumerable.Range(0, MediaRanges.MaxCount + 1).Select(i => new MediaRange(i * 0.09, i * 0.09 + 0.06)).ToArray();
        var request = await Request("many.mp4", Containers.Mp4, ranges);
        Assert.Throws<ExportException>(() => ExportBuilder.BuildArgs(request));
    }

    [Fact]
    public async Task Joined_ranges_require_encoding()
    {
        var request = await Request("copy.mp4", Containers.Mp4, TwoRanges) with { Quality = "original", VideoMode = VideoMode.Copy };
        var error = Assert.Throws<ExportException>(() => ExportBuilder.BuildArgs(request));
        Assert.Contains("join", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("several ranges are joined into one clip", ExportBuilder.ReencodeReason(request, false, [0, 3]));
        Assert.Null(ExportBuilder.ReencodeReason(request with { Ranges = [new(0, 2)] }, false, [0]));
    }

    [Fact]
    public async Task Graph_trims_each_range_in_order_and_concats_without_the_gap()
    {
        var request = await Request("graph.mp4", Containers.Mp4, TwoRanges);
        var args = ExportBuilder.BuildArgs(request);
        Assert.Equal("0.5", After(args, "-ss"));
        Assert.Equal("4", After(args, "-t")); // outer span, decoded once
        string graph = Graph(args);
        var v = request.Media.Video!;
        Assert.Contains($"[0:{v.Index}]split=2[mv0][mv1]", graph);
        int first = graph.IndexOf("[mv0]trim=start=0:end=1,setpts=PTS-STARTPTS[mvs0]", StringComparison.Ordinal);
        int second = graph.IndexOf("[mv1]trim=start=2.5:end=4,setpts=PTS-STARTPTS[mvs1]", StringComparison.Ordinal);
        Assert.True(first >= 0 && second > first);
        Assert.Contains("[ma0_0]atrim=start=0:end=1,asetpts=PTS-STARTPTS[mas0_0]", graph);
        Assert.Contains("[ma1_1]atrim=start=2.5:end=4,asetpts=PTS-STARTPTS[mas1_1]", graph);
        Assert.Contains("[mvs0][mas0_0][mas1_0][mvs1][mas0_1][mas1_1]concat=n=2:v=1:a=2[mvcat][macat0][macat1]", graph);
        Assert.Contains("[mvcat]format=yuv420p[vout]", graph);
        Assert.DoesNotContain("copy", args);
        Assert.DoesNotContain("-copypriorss:a", args);
        Assert.Contains("[macat0]", args);
        Assert.Contains("[macat1]", args);
        Assert.Contains("-metadata", args);
        Assert.Contains("QUICKCLIP_DISCORD_LAYOUT=", args);
    }

    [Fact]
    public async Task Hybrid_audio_mixes_the_joined_stems_and_keeps_the_full_mix_title()
    {
        var request = await Request("hybrid.mp4", Containers.Mp4, TwoRanges) with { HybridAudio = true };
        var args = ExportBuilder.BuildArgs(request);
        string graph = Graph(args);
        Assert.Contains("[macat0]volume=1,aformat=", graph);
        Assert.Contains("[macat1]volume=1,aformat=", graph);
        Assert.Contains($"title={ExportBuilder.FullMixTitle}", args);
        Assert.Contains("-disposition:a:0", args);
    }

    [Fact]
    public async Task Added_sounds_are_rejected_with_several_ranges()
    {
        var request = await Request("sound.mp4", Containers.Mp4, TwoRanges);
        request = request with
        {
            Tracks = [.. request.Tracks, new TrackExport(0, "aac", 2, 0, "Sound", 1) { SoundPath = media.TwoTracks, Offset = 1 }],
        };
        var error = Assert.Throws<ExportException>(() => ExportBuilder.BuildArgs(request));
        Assert.Contains("Added sounds", error.Message);
    }

    [Fact]
    public async Task Target_size_budgets_for_the_summed_duration()
    {
        // Adjusted volumes make both encode the audio, so only the duration can differ.
        static ExportRequest Size(ExportRequest r) => r with
        {
            Quality = "size", TargetSizeMB = 2, Tracks = [.. r.Tracks.Select(t => t with { Volume = 0.5 })],
        };
        var joined = Size(await Request("size.mp4", Containers.Mp4, TwoRanges));
        var single = Size(await Request("size.mp4", Containers.Mp4, null, start: 0.5, end: 3));
        Assert.Equal(single.Duration, joined.Duration, 6);
        Assert.Equal(After(ExportBuilder.BuildArgs(single), "-b:v"), After(ExportBuilder.BuildArgs(joined), "-b:v"));
    }

    [Fact]
    public async Task Ffmpeg_joins_ranges_into_the_summed_length_with_separate_stems()
    {
        var request = await Request("joined.mp4", Containers.Mp4, TwoRanges);
        var args = ExportBuilder.BuildArgs(request);
        await ExportRunner.RunAsync(args, request.OutputPath, request.Duration, new Progress<double>(), CancellationToken.None);
        var output = await MediaInfo.ProbeAsync(request.OutputPath);
        Assert.Equal(2.5, output.Duration, 1);
        Assert.NotNull(output.Video);
        Assert.Equal([1, 2], output.Audio.Select(a => a.Channels));
    }

    [Fact]
    public async Task Ffmpeg_joins_ranges_with_hybrid_audio()
    {
        var request = await Request("joined-hybrid.mkv", Containers.Mkv, TwoRanges) with { HybridAudio = true };
        var args = ExportBuilder.BuildArgs(request);
        await ExportRunner.RunAsync(args, request.OutputPath, request.Duration, new Progress<double>(), CancellationToken.None);
        var output = await MediaInfo.ProbeAsync(request.OutputPath);
        Assert.Equal(2.5, output.Duration, 1);
        Assert.Equal(3, output.Audio.Count);
    }

    [Fact]
    public async Task Ffmpeg_joins_ranges_audio_only()
    {
        var request = await Request("joined.m4a", Containers.M4a, TwoRanges);
        var args = ExportBuilder.BuildArgs(request);
        Assert.Contains("concat=n=2:v=0:a=2[macat0][macat1]", Graph(args));
        await ExportRunner.RunAsync(args, request.OutputPath, request.Duration, new Progress<double>(), CancellationToken.None);
        var output = await MediaInfo.ProbeAsync(request.OutputPath);
        Assert.Equal(2.5, output.Duration, 1);
        Assert.Null(output.Video);
        Assert.Single(output.Audio);
    }

    [Fact]
    public async Task Ffmpeg_joins_ranges_video_only()
    {
        var request = await Request("joined-video.mp4", Containers.Mp4, TwoRanges) with { Tracks = [] };
        var args = ExportBuilder.BuildArgs(request);
        Assert.Contains("concat=n=2:v=1:a=0[mvcat]", Graph(args));
        await ExportRunner.RunAsync(args, request.OutputPath, request.Duration, new Progress<double>(), CancellationToken.None);
        var output = await MediaInfo.ProbeAsync(request.OutputPath);
        Assert.Equal(2.5, output.Duration, 1);
        Assert.Empty(output.Audio);
    }
}
