using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.Mpv;
using Muninn.NativeUi;
using Muninn.Recording;
using Muninn.Web;

namespace Muninn.Tests;

public sealed partial class ReplayOverlapMediaTests
{
    [OptInFact("MUNINN_TEST_PENDING_CONTINUITY")]
    public async Task Pending_playback_preserves_pcm_through_placement()
    {
        Assert.False(AppProfile.UsesDefaultDataRoot);
        bool physical = Environment.GetEnvironmentVariable("MUNINN_TEST_PENDING_HDD") == "1";
        string root = physical ? PhysicalRoot("continuity") : Directory.CreateDirectory(media.Out("continuity-gallery")).FullName;
        var fixture = new PhysicalStore(media.Out("continuity-state"), root);
        if (physical)
        {
            await ProbeMediaAsync(fixture.Store.MediaDirectory, RecordingDestinationMedia.BackingMedia.Ssd);
            await ProbeMediaAsync(root, RecordingDestinationMedia.BackingMedia.Hdd);
            Assert.NotEqual(LibraryFiles.RootVolume(fixture.Store.MediaDirectory), LibraryFiles.RootVolume(root));
        }
        var registry = new PendingReplays();
        var settings = new AppSettings { ClipsFolder = root };
        fixture.Store = new ReplayArchiveStore(fixture.Store.Root, fixture.Catalog, () => settings, _ => false)
            { Pending = registry };
        // Independent seeded noise per track exposes repeated blocks, skips and accidental stem substitution.
        var (master, _) = await GenerateAsync("continuity", audio: true, stereoNoise: true);
        string temp = ClipNaming.ReserveStagingPath(fixture.Store.MediaDirectory, ".mkv");
        string proof = fixture.Catalog.ReserveProofPath();
        var span = Snapshot(master, temp, 0, 8_000_000, audioEndUs: 8_000_000, proofPath: proof);
        Assert.Equal((0L, 8_000_000L), span);
        var receipt = new ReplaySaveReceipt(temp, "Game", Guid.NewGuid(), 8, null, TimeSpan.Zero,
            TimeSpan.Zero, TimeSpan.FromSeconds(8), 17, 17, DateTimeOffset.UnixEpoch, [])
            { VideoOutput = new(96, 64, 30) };
        var job = fixture.Stage(new PhysicalClip(temp, proof, receipt, new FileInfo(temp).Length),
            "continuity", (_, install) => install());
        var warnings = new List<string>();
        var worker = new ReplayStagingRuntime(fixture.Store, _ => { }, warnings.Add);
        string wav = media.Out("continuity-played.wav");
        try
        {
            using var lease = Assert.IsType<PendingReplayLease>(registry.TryAcquire(job.Id));
            var view = NativeLibrarySession.OpenPendingMedia(lease);
            var posts = new ConcurrentQueue<Action>();
            var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool ready = false;
            MpvPlaybackEngine CreatePlayer()
            {
                var player = new MpvPlayer(IntPtr.Zero, new Dictionary<string, string>
                {
                    ["vo"] = "null", ["hwdec"] = "no", ["force-window"] = "no", ["keep-open"] = "no",
                    ["ao"] = "pcm", ["ao-pcm-file"] = wav, ["ao-pcm-waveheader"] = "yes",
                    ["untimed"] = "no", ["framedrop"] = "no", ["audio-buffer"] = "0.1"
                });
                player.EventReceived += (evt, _) => { if (evt == MpvEventId.EndFile) ended.TrySetResult(); };
                return new MpvPlaybackEngine(player);
            }

            MediaSource placed;
            using (var host = new PlaybackController(CreatePlayer,
                (id, token) => Task.Run(() => view.Library.OpenPlaybackAsync(id, token), token),
                new NativeSurfaceState(), new HeadlessGeometry(), posts.Enqueue))
            {
                string id = view.Clip.Id;
                host.NativeReady += () => ready = true;
                var opened = await host.OpenAsync(id, default, prepareDuringProbe: true);
                Assert.NotEqual(PlaybackStateDto.Failed, opened.Status);
                var clock = Stopwatch.StartNew();
                async Task PumpUntil(Func<bool> done, string phase)
                {
                    while (!done())
                    {
                        while (posts.TryDequeue(out var apply)) apply();
                        Assert.True(clock.Elapsed.TotalSeconds < 40, $"Timed out during {phase}.");
                        await Task.Delay(2);
                    }
                }
                await PumpUntil(() => ready, "open");
                var playing = host.Command(new(id, PlaybackAction.Play, null));
                Assert.False(playing.Paused);
                Assert.False(playing.Muted);
                long Written() => new FileInfo(wav) is { Exists: true } f ? f.Length : 0;
                await PumpUntil(() => ended.Task.IsCompleted ||
                    (host.State(id).PositionSeconds >= .25 && Written() > 4096), "first PCM");
                Assert.False(ended.Task.IsCompleted, "Stream ended before transfer began.");
                Assert.False(lease.Placement.IsCompleted);
                double before = Assert.IsType<double>(host.State(id).PositionSeconds);
                worker.Wake();
                await PumpUntil(() => lease.Placement.IsCompleted, "archive");
                placed = Assert.IsType<MediaSource>(await lease.Placement);
                // PCM may run ahead of video. Require new samples and advancing playback *after*
                // placement, not just a still-open player or an outstanding archive request.
                long atPlacement = Written();
                double at = Assert.IsType<double>(host.State(id).PositionSeconds);
                Assert.True(File.Exists(job.Original.Path));
                await PumpUntil(() => ended.Task.IsCompleted ||
                    (host.State(id).PositionSeconds >= Math.Max(before, at) + .5 && Written() > atPlacement + 4096),
                    "post-placement PCM");
                Assert.False(ended.Task.IsCompleted, $"No overlapping playback. Start {before}, placed {at}, bytes {atPlacement}.");
                Assert.False(host.State(id).Paused);
                await PumpUntil(() => ended.Task.IsCompleted, "playback EOF");
            }
            Assert.Equal(HashFile(job.Original.Path), HashFile(placed.Path));
            lease.Dispose();
            await worker.WhenIdle().WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Empty(warnings);
            Assert.False(File.Exists(job.Original.Path));
            var info = await MediaInfo.ProbeAsync(placed.Path, localOnly: true);
            Assert.NotNull(info.PlaybackMix);
            async Task<byte[]> Decode(string source, string name)
            {
                string raw = media.Out(name + ".s16");
                await MediaFixture.Run(["-i", source, "-map", "0:a:0", "-ar", "48000", "-ac", "2", "-f", "s16le", raw]);
                return await File.ReadAllBytesAsync(raw);
            }
            var expected = await Decode(placed.Path, "continuity-source");
            var actual = await Decode(wav, "continuity-output");
            CheckContinuousPlayback(expected, actual);
        }
        finally { await worker.StopAsync(); }
    }

    private static void CheckContinuousPlayback(byte[] reference, byte[] rendered)
    {
        var source = MemoryMarshal.Cast<byte, short>(reference.AsSpan());
        var output = MemoryMarshal.Cast<byte, short>(rendered.AsSpan());
        const int rate = 48000, channels = 2, window = rate / 50, edge = 2048;
        Assert.InRange(source.Length / channels, 8 * rate - edge, 8 * rate + edge);
        Assert.InRange(Math.Abs(output.Length - source.Length), 0, channels * edge);
        // One constant AAC priming offset only. Never realign subsequent windows after a discontinuity.
        int shift = 0;
        double best = double.MaxValue;
        for (int offset = -edge; offset <= edge; offset++)
        {
            double cost = 0;
            for (int i = rate / 4; i < rate / 4 + window; i += 4)
            {
                double d = source[channels * i] - output[channels * (i + offset)];
                cost += d * d;
            }
            if (cost < best) (best, shift) = (cost, offset);
        }
        int end = Math.Min(source.Length / channels, output.Length / channels - shift);
        for (int first = Math.Max(0, -shift); first + window <= end; first += window)
        {
            double signal = 0, error = 0;
            for (int i = channels * first; i < channels * (first + window); i++)
            {
                double sample = source[i], delta = sample - output[i + channels * shift];
                signal += sample * sample;
                error += delta * delta;
            }
            Assert.True(signal > 0 && error < .01 * signal,
                $"Playback diverged at {first / (double)rate:F3}s, offset {shift} frames, error ratio {error / signal:G3}.");
        }
    }
}
