using System.Diagnostics;
using System.Security.Cryptography;
using QuickClip.Gallery;
using QuickClip.Media;
using QuickClip.Mpv;
using QuickClip.Recording;
using QuickClip.Web;
using Xunit.Abstractions;

namespace QuickClip.Tests;

[Collection("media")]
public sealed class NativeEditorStemMediaTests(MediaFixture media, ITestOutputHelper output)
{
    [Theory]
    [InlineData(null)]
    [InlineData("NaN")]
    [InlineData("-1")]
    public void Hybrid_reroute_rejects_missing_or_invalid_clock_before_changing_tracks(string? position)
    {
        using var engine = new RoutingEngine(position);
        var plan = new PlaybackAudioPlan([1, 2, 3], 1) { Editable = [(2, 2), (3, 3)] };

        Assert.False(plan.ConfigureEdited(engine, [new EditTrack(2, 1), new EditTrack(3, 1)]));
        Assert.Equal(0, engine.Mutations);
    }

    [Theory]
    [InlineData(0d, 0d, true, 1)]
    [InlineData(10d, 0d, true, 2)]
    [InlineData(10d, 10d, false, 2)]
    [InlineData(null, 0d, false, 1)]
    [InlineData(10d, null, false, 2)]
    public void Routing_restore_retries_only_a_settled_wrong_clock(double? first, double? second, bool expected, int count)
    {
        int calls = 0;
        Assert.Equal(expected, PlaybackAudioPlan.VerifyRestoredPosition(0, .04, target =>
        {
            Assert.Equal(0, target);
            return calls++ == 0 ? first : second;
        }));
        Assert.Equal(count, calls);
    }

    private sealed class RoutingEngine(string? position) : IPlaybackEngine
    {
        public int Mutations { get; private set; }
        public event Action<long, int>? Ready { add { } remove { } }
        public long Load(string input, IDisposable? reads, CancellationToken token) => throw new NotSupportedException();
        public void Stop() => throw new NotSupportedException();
        public void Dispose() { }
        public string? Get(string name) => name switch
        {
            "lavfi-complex" or "af" => "",
            "aid" => "1",
            "pause" => "yes",
            "time-pos" => position,
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
        public bool Set(string name, string value)
        {
            Mutations++;
            return true;
        }
        public bool Command(params string[] args)
        {
            Mutations++;
            return true;
        }
    }

    [Fact]
    public async Task Reopened_remux_uses_current_stem_indices_for_trim_crop_and_export()
    {
        string original = media.Out("editor-reopen.mkv");
        const string captured = "2026-11-30T22:33:44Z";
        await MediaFixture.Run([
            "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=30",
            "-f", "lavfi", "-i", "sine=5000:sample_rate=48000",
            "-f", "lavfi", "-i", "sine=300:sample_rate=48000",
            "-f", "lavfi", "-i", "sine=2000:sample_rate=48000",
            "-map", "0:v", "-map", "1:a", "-map", "2:a", "-map", "3:a", "-t", "4",
            "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", "-af", "asetpts=PTS+1024/SR/TB", "-output_ts_offset", "3",
            "-metadata", $"creation_time={captured}",
            "-metadata:s:a:0", "title=" + ExportBuilder.FullMixTitle,
            "-metadata:s:a:1", "title=Game", "-metadata:s:a:2", "title=Mic",
            "-disposition:a:0", "default", "-disposition:a:1", "0", "-disposition:a:2", "0", original,
        ]);
        string originalHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(original)));
        var source = await MediaInfo.ProbeAsync(original, default, localOnly: true);
        string remux = media.Out("editor-reopen-staged.mp4");
        var remuxPlan = await MediaRemux.PlanAsync([original], default);
        Assert.Empty(remuxPlan.Rejected);
        Assert.Single(remuxPlan.Eligible);
        var fixtureJobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            await foreach (var item in MediaRemux.StageBatchAsync(remuxPlan, fixtureJobs, default))
            {
                Assert.True(item.State == MediaJobState.Completed, item.Message);
                using var stage = Assert.IsType<MediaRemux.StagedRemux>(item.Stage);
                using var verified = stage.OpenVerifiedOutput();
                await using var copy = new FileStream(remux, FileMode.CreateNew);
                await verified.CopyToAsync(copy);
            }
        }
        finally { await fixtureJobs.StopAsync(); }
        var reopened = await MediaInfo.ProbeAsync(remux, default, localOnly: true);
        Assert.Equal(source.EmbeddedCreationTime, reopened.EmbeddedCreationTime);
        Assert.Equal(0, reopened.PlaybackMix!.Ordinal);
        var info = EditorExportService.Describe(reopened);
        Assert.Equal(new[] { "Game", "Mic" }, info.Tracks.Select(track => track.Name));

        var ready = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var engine = new MpvPlaybackEngine(SharedReplayPlaybackSafetyTests.Headless());
        engine.Ready += (_, error) => ready.TrySetResult(error);
        var plan = PlaybackAudioPlan.FromMedia(reopened)!;
        Assert.True(plan.Configure(engine));
        Assert.True(engine.Load(remux, null, default) > 0);
        Assert.Equal(0, await ready.Task.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.True(plan.Matches(engine));
        EditTrack[] included = [new(info.Tracks[0].Index, .5)];
        Assert.True(plan.ConfigureEdited(engine, included));

        const double start = 1, end = 3;
        var selection = new EditSelection([new(start, end)], new(32, 16, 160, 120), included, "mp4", "high", null);
        string export = media.Out("editor-reopen-edit.mp4");
        var request = EditorExportService.Plan(reopened, new ClipDetails(DateTimeOffset.Parse(captured), "Fixture"),
            selection, export);
        await ExportRunner.RunAsync(ExportBuilder.BuildArgs(request), export, request.Duration, new Progress<double>(), default);
        var edited = await MediaInfo.ProbeAsync(export, default, localOnly: true);
        Assert.Equal((160, 120), (edited.Video!.Width, edited.Video.Height));
        Assert.InRange(edited.Duration, 1.95, 2.10);
        Assert.Single(edited.Audio);
        var game = await MediaFixture.BandLevel(export, 0, 300, .4, .5);
        var originalGame = await MediaFixture.BandLevel(remux, 1, 300, start + .4, .5);
        Assert.InRange(game - originalGame, -7, -5);
        Assert.True(game - await MediaFixture.BandLevel(export, 0, 2000, .4, .5) > 25);
        Assert.True(game - await MediaFixture.BandLevel(export, 0, 5000, .4, .5) > 25);
        Assert.Equal(originalHash, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(original))));
    }


    // Fast generated-media stress test of the production routing path. No speakers,
    // windows, capture or owner media. Stress the paused playhead with larger read-ahead.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Hybrid_paused_reroute_preserves_position_across_read_ahead(bool concurrentLoad)
    {
        string source = media.Out("hybrid-reroute-stress.mkv");
        await MediaFixture.Run([
            "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=25",
            "-f", "lavfi", "-i", "sine=frequency=300:sample_rate=48000",
            "-f", "lavfi", "-i", "sine=frequency=2000:sample_rate=48000",
            "-f", "lavfi", "-i", "sine=frequency=5000:sample_rate=48000",
            "-t", "24", "-map", "0:v", "-map", "3:a", "-map", "1:a", "-map", "2:a",
            "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "pcm_s16le", "-ac", "2",
            "-metadata:s:a:0", "title=" + ExportBuilder.FullMixTitle,
            "-disposition:a:0", "default", "-disposition:a:1", "0", "-disposition:a:2", "0", source]);
        var info = await MediaInfo.ProbeAsync(source, default, localOnly: true);
        Assert.NotNull(info.PlaybackMix);
        EditTrack[] tracks = info.EditableAudio.Select(a => new EditTrack(a.Index, 1)).ToArray();
        var failures = new List<string>();
        using var pressureStop = new CancellationTokenSource();
        // Two owned, bounded CPU workers reproduce scheduler contention without
        // touching a GPU, desktop, audio device, or any non-fixture file.
        Task[] pressure = concurrentLoad ? Enumerable.Range(0, 2).Select(_ =>
            Task.Factory.StartNew(() =>
            {
                while (!pressureStop.IsCancellationRequested)
                {
                    Thread.SpinWait(8192);
                    Thread.Yield();
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray() : [];
        try
        {
            for (int i = 0; i < 16; i++)
            {
                string readAhead = i % 2 == 0 ? "12" : "30";
                var ready = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                var events = new System.Collections.Concurrent.ConcurrentQueue<string>();
                var timer = Stopwatch.StartNew();
                var player = new MpvPlayer(IntPtr.Zero, new Dictionary<string, string>
                {
                    ["vo"] = "null", ["hwdec"] = "no", ["force-window"] = "no", ["keep-open"] = "no",
                    ["ao"] = "pcm", ["ao-pcm-file"] = media.Out($"reroute-stress-{i}.wav"),
                    ["ao-pcm-waveheader"] = "yes", ["demuxer-readahead-secs"] = readAhead,
                });
                using var engine = new MpvPlaybackEngine(player);
                player.EventReceived += (evt, error) =>
                {
                    if (evt is MpvEventId.FileLoaded or MpvEventId.PlaybackRestart or MpvEventId.Seek)
                        events.Enqueue($"{timer.ElapsedMilliseconds}:{evt}:{error}");
                };
                engine.Ready += (_, error) => ready.TrySetResult(error);
                var plan = PlaybackAudioPlan.FromMedia(info)!;
                Assert.True(plan.Configure(engine));
                Assert.True(engine.Load(source, null, default) > 0);
                Assert.Equal(0, await ready.Task.WaitAsync(TimeSpan.FromSeconds(15)));
                Assert.True(plan.Matches(engine));
                if (i % 4 >= 2) await Task.Delay(100);
                double start = Assert.IsType<double>(player.GetDouble("time-pos"));
                string? before = engine.Get("demuxer-cache-time");
                Assert.Equal("yes", engine.Get("pause"));
                events.Enqueue($"{timer.ElapsedMilliseconds}:before-route:aid={engine.Get("aid")}:audio-pts={engine.Get("audio-pts")}");
                long routingStart = timer.ElapsedMilliseconds;
                Assert.True(plan.ConfigureEdited(engine, tracks));
                long routingMs = timer.ElapsedMilliseconds - routingStart;
                events.Enqueue($"{timer.ElapsedMilliseconds}:after-route:aid={engine.Get("aid")}:audio-pts={engine.Get("audio-pts")}:seeking={engine.Get("seeking")}");
                var settle = Stopwatch.StartNew();
                while (engine.Get("seeking") != "no" && settle.Elapsed < TimeSpan.FromSeconds(5))
                    await Task.Delay(15);
                double first = Assert.IsType<double>(player.GetDouble("time-pos"));
                await Task.Delay(250);
                double end = Assert.IsType<double>(player.GetDouble("time-pos"));
                string record = $"concurrent-load={concurrentLoad}, routing-ms={routingMs}, trial={i}, read-ahead={readAhead}, start={start:F3}, first={first:F3}, settled={end:F3}, cache-before={before}, cache-after={engine.Get("demuxer-cache-time")}, seeking={engine.Get("seeking")}, events={string.Join(",", events)}";
                output.WriteLine(record);
                if (Math.Abs(first - start) > .04 || Math.Abs(end - start) > .04 || engine.Get("seeking") != "no")
                    failures.Add(record);
            }
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }
        finally
        {
            pressureStop.Cancel();
            await Task.WhenAll(pressure);
        }
    }

    // Real libmpv output, never speakers or capture. The Full Mix carries a
    // deliberately distinct sentinel frequency to expose accidental mix routing.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Live_stem_gains_mute_unmute_and_export_match(bool hybrid)
    {
        string source = media.Out(hybrid ? "stem-hybrid.mkv" : "stem-ordinary.mkv");
        var args = new List<string> {
            "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=25",
            "-f", "lavfi", "-i", "sine=frequency=300:sample_rate=48000",
            "-f", "lavfi", "-i", "sine=frequency=2000:sample_rate=48000",
            "-f", "lavfi", "-i", "sine=frequency=5000:sample_rate=48000",
            "-t", "24", "-map", "0:v"
        };
        if (hybrid) args.AddRange(["-map", "3:a"]);
        args.AddRange(["-map", "1:a", "-map", "2:a", "-c:v", "libx264", "-preset", "ultrafast",
            "-c:a", "pcm_s16le", "-ac", "2"]);
        if (hybrid) args.AddRange(["-metadata:s:a:0", "title=" + ExportBuilder.FullMixTitle,
            "-disposition:a:0", "default", "-disposition:a:1", "0", "-disposition:a:2", "0"]);
        args.Add(source);
        await MediaFixture.Run(args);
        string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));
        var info = await MediaInfo.ProbeAsync(source, default, localOnly: true);
        Assert.Equal(hybrid, info.PlaybackMix != null);
        var plan = PlaybackAudioPlan.FromMedia(info)!;
        int first = info.EditableAudio[0].Index, second = info.EditableAudio[1].Index;
        EditTrack[] Tracks(double a, double b) => [new(first, a), new(second, b)];
        string wav = media.Out(hybrid ? "hybrid-preview.wav" : "ordinary-preview.wav");
        var ready = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new MpvPlayer(IntPtr.Zero, new Dictionary<string, string>
        {
            ["vo"] = "null", ["hwdec"] = "no", ["force-window"] = "no",
            ["keep-open"] = "no", ["ao"] = "pcm", ["ao-pcm-file"] = wav, ["ao-pcm-waveheader"] = "yes",
            // Exercise track selection with packets prefetched beyond the first cutover.
            ["demuxer-readahead-secs"] = "12",
        });
        using (var engine = new MpvPlaybackEngine(player))
        {
            engine.Ready += (_, error) => ready.TrySetResult(error);
            player.EventReceived += (evt, _) => { if (evt == MpvEventId.EndFile) ended.TrySetResult(); };
            Assert.True(plan.Configure(engine));
            Assert.True(engine.Load(source, null, default) > 0);
            Assert.Equal(0, await ready.Task.WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.True(plan.Matches(engine));
            double? ReadPosition() => player.GetDouble("time-pos");
            string ClockState() =>
                $"time-pos={ReadPosition():F3}, seeking={engine.Get("seeking")}, audio-pts={engine.Get("audio-pts")}, cache={engine.Get("demuxer-cache-time")}";
            double startPosition = Assert.IsType<double>(ReadPosition());
            Assert.True(plan.ConfigureEdited(engine, Tracks(1, 1)));
            if (hybrid)
            {
                // While paused, a settled jump identifies a decoder reroute issue
                // independently of how late the running playback poll is scheduled.
                var seekClock = Stopwatch.StartNew();
                while (engine.Get("seeking") != "no" && seekClock.Elapsed < TimeSpan.FromSeconds(15))
                    await Task.Delay(15);
                output.WriteLine($"Hybrid reroute from {startPosition:F3}s after {seekClock.Elapsed.TotalMilliseconds:F0}ms. {ClockState()}");
                Assert.Equal("no", engine.Get("seeking"));
                Assert.InRange(Assert.IsType<double>(ReadPosition()), startPosition - .04, startPosition + .04);
            }
            Assert.Equal("yes", engine.Get("pause"));
            var playbackClock = Stopwatch.StartNew();
            Assert.True(engine.Set("pause", "no"));
            async Task Until(double position)
            {
                var clock = Stopwatch.StartNew();
                TimeSpan previous = playbackClock.Elapsed;
                while (clock.Elapsed < TimeSpan.FromSeconds(20))
                {
                    double? sample = ReadPosition();
                    TimeSpan now = playbackClock.Elapsed;
                    if (sample is double t && t >= position)
                    {
                        output.WriteLine($"Reached {position}s at {t:F3}s after {now.TotalSeconds:F3}s wall. Last poll gap {(now - previous).TotalMilliseconds:F0}ms. {ClockState()}");
                        Assert.InRange(t, position, position + .7);
                        return;
                    }
                    previous = now;
                    await Task.Delay(15);
                }
                throw new TimeoutException($"Playback did not reach {position}s. {ClockState()}");
            }
            await Until(4);
            Assert.True(plan.ConfigureEdited(engine, Tracks(.25, 1)));
            await Until(8);
            Assert.True(plan.ConfigureEdited(engine, [new EditTrack(second, 1)]));
            await Until(12);
            Assert.True(plan.ConfigureEdited(engine, Tracks(2, .5)));
            await Until(16);
            Assert.True(plan.ConfigureEdited(engine, []));
            await Until(20);
            Assert.True(plan.Configure(engine, preservePosition: true));
            Assert.Equal("no", engine.Get("pause"));
            await ended.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
        // Sample well inside each phase, away from decoder and output buffers.
        async Task<double> Level(int hz, double start) => await MediaFixture.BandLevel(wav, 0, hz, start, 1);
        var a0 = await Level(300, 1);
        var b0 = await Level(2000, 1);
        double aQuarter = await Level(300, 6), bQuarter = await Level(2000, 6);
        double aMuted = await Level(300, 10), bMuted = await Level(2000, 10);
        double aFinal = await Level(300, 14), bFinal = await Level(2000, 14);
        double aSilent = await Level(300, 18), bSilent = await Level(2000, 18);
        double aSource = await Level(300, 22), bSource = await Level(2000, 22), sentinel = await Level(5000, 22);
        output.WriteLine($"hybrid={hybrid}: unity {a0}/{b0}; quarter {aQuarter}/{bQuarter}; mute {aMuted}/{bMuted}; boost {aFinal}/{bFinal}; silence {aSilent}/{bSilent}; source {aSource}/{bSource}/{sentinel} dBFS");
        Assert.InRange(a0, -32, -15);
        Assert.InRange(b0, -32, -15);
        Assert.InRange(aQuarter - a0, -13, -11);
        Assert.InRange(bQuarter - b0, -.6, .6);
        Assert.True(aMuted - a0 < -30);
        Assert.InRange(bMuted - b0, -.6, .6);
        Assert.InRange(aFinal - a0, 5, 7);
        Assert.InRange(bFinal - b0, -7, -5);
        Assert.True(aSilent < -75 && bSilent < -75);
        if (hybrid)
        {
            Assert.True(await Level(5000, 14) < -50);
            Assert.InRange(sentinel, -32, -15);
            Assert.True(aSource < -50 && bSource < -50);
        }
        else
        {
            Assert.InRange(aSource - a0, -.6, .6);
            Assert.InRange(bSource - b0, -.6, .6);
        }

        string export = media.Out(hybrid ? "hybrid-export.mp4" : "ordinary-export.mp4");
        var selection = new EditSelection([new(0, 4)], null, Tracks(2, .5), "mp4", "high", null);
        var request = EditorExportService.Plan(info, new ClipDetails(DateTimeOffset.UtcNow, "Fixture", "Audio"), selection, export);
        var (code, _, error) = await Proc.RunAsync(Deps.FFmpeg!, ExportBuilder.BuildArgs(request));
        Assert.True(code == 0, error);
        Assert.Single((await MediaInfo.ProbeAsync(export, default, localOnly: true)).Audio);
        Assert.InRange(await MediaFixture.BandLevel(export, 0, 300, 1, 1) - aFinal, -1.2, 1.2);
        Assert.InRange(await MediaFixture.BandLevel(export, 0, 2000, 1, 1) - bFinal, -1.2, 1.2);
        Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source))));
    }
}
