using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.Recording;

namespace Muninn.Tests;

public sealed class DiscordReplayLayoutTests
{
    [Fact]
    public async Task Discord_layout_saves_with_native_proofs_only_combine_after_the_session_ends()
    {
        if (!AppProfile.IsPersonal) return;
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        string ffmpeg = Assert.IsType<string>(Deps.FFmpeg);
        string ffprobe = Assert.IsType<string>(Deps.FFprobe);
        var scratch = Directory.CreateTempSubdirectory("qc-de-");
        try
        {
            string input = Path.Combine(scratch.FullName, "generated.mp4");
            var generated = await Proc.RunAsync(ffmpeg,
                ["-hide_banner", "-nostdin", "-v", "error", "-f", "lavfi", "-i",
                    "testsrc2=size=320x180:rate=10:duration=1.2", "-c:v", "libx264", "-threads", "2",
                    "-preset", "ultrafast", "-g", "2", "-keyint_min", "2", "-sc_threshold", "0", "-bf", "0",
                    "-video_track_timescale", "10", input]);
            Assert.True(generated.ExitCode == 0, generated.StdErr);
            string root = Directory.CreateDirectory(Path.Combine(scratch.FullName, "Clips")).FullName;
            string folder = Directory.CreateDirectory(Path.Combine(root, "Discord")).FullName;
            var index = new LibraryIndex(Path.Combine(scratch.FullName, "library.sqlite3"));
            var catalog = new ReplaySegmentCatalog(Path.Combine(scratch.FullName, "catalog.sqlite3"));
            var settings = new AppSettings { ClipsFolder = root, EnableLibraryIndex = true, OverlapMode = ReplayOverlapMode.CombineAfterRecording };
            var service = new ReplayOverlapService(index, catalog);
            var queue = new ReplayAutoConsolidation(() => service, () => settings);
            var order = new ReplayAdmissionOrder(queue);
            var session = Guid.NewGuid();
            var results = new List<string>();
            queue.Combined += results.Add;
            var staged = new[] { ClipNaming.ReserveStagingPath(folder, ".mkv"), ClipNaming.ReserveStagingPath(folder, ".mkv") };
            var proofs = new[] { catalog.ReserveProofPath(), catalog.ReserveProofPath() };
            bool epochCurrent = qc_test_discord_replay_proofs(input, staged[0], staged[1], proofs[0], proofs[1]) == 1;
            Assert.True(epochCurrent, "Native saves must prove the active epoch while the frame position is stale.");

            var originals = new List<MediaSource>();
            var gate = new object();
            for (int i = 0; i < staged.Length; i++)
            {
                long first = i == 0 ? 400_000 : 600_000;
                var capture = DateTimeOffset.UnixEpoch.AddTicks(first * 10);
                var receipt = new ReplaySaveReceipt(staged[i], "Discord", session, 1, TimeSpan.FromSeconds(.6),
                    TimeSpan.FromSeconds(1), ReplayMarkers.Time(first), ReplayMarkers.Time(first + 500_000),
                    1, 1, capture, []) { DiscordWindowSource = true, VideoOutput = new(320, 180, 10) };
                CaptureEngine.ProofOwnership ownership;
                using (var handle = File.OpenHandle(proofs[i], FileMode.Open, FileAccess.Read, FileShare.Read))
                    Assert.True(StandardReplayPublication.TryDescribeCreatedProof(handle, out ownership));
                var path = StandardReplayPublication.Publish(receipt, folder, $"Discord {i}", () => true, gate, catalog, ownership, proofs[i]);
                var details = new ClipDetails(capture, "Discord")
                {
                    RecordingSessionId = session,
                    Bookmarks = i == 0 ? [] : [new(.2, "Clip saved") { SessionId = session }],
                };
                ClipDetailsStore.Write(path, details);
                var media = Assert.IsType<MediaSource>(Recorder.VerifyAdmission(path, session));
                var admitted = Assert.IsType<ReplayAutoConsolidation.Save>(service.AdmitStandard(media, details,
                    settings.OverlapMode, settings.MaximumCombinedReplaySeconds, root));
                Assert.Equal((session, 1L, first, first + 500_000),
                    (admitted.Manifest.Session, admitted.Manifest.Epoch, admitted.Manifest.FirstUs, admitted.Manifest.LastUs));
                originals.Add(media);
                Assert.True(order.Saved(order.Capture(session, 1, settings, personal: true), epochCurrent, media, details));
                await queue.WhenIdle();
            }

            Assert.Empty(results);
            Assert.Equal(originals.Select(clip => clip.Path).Order(),
                (await index.ReadGalleryAsync(null, null)).Select(row => row.Path).Order());
            foreach (var original in originals) original.Verify();
            order.Ended(session, stopped: true);
            await queue.WhenIdle();
            var output = Assert.Single(results);
            var row = Assert.Single(await index.ReadGalleryAsync(null, null));
            Assert.Equal(output, row.Path);
            Assert.Equal(session, row.Details.RecordingSessionId);
            var bookmark = Assert.Single(row.Details.Bookmarks);
            Assert.Equal(.4, bookmark.Seconds, precision: 6);
            Assert.Equal(session, bookmark.SessionId);
            var tracks = await Proc.RunAsync(ffprobe, ["-v", "error", "-select_streams", "a",
                "-show_entries", "stream_tags=handler_name", "-of", "csv=p=0", output]);
            Assert.True(tracks.ExitCode == 0, tracks.StdErr);
            Assert.Equal(new[] { "QuickClip Full Mix", "Game", "Chat", "Mic" },
                tracks.StdOut.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
            var expected = (await FrameHashes(input)).Skip(4).ToArray();
            Assert.Equal(8, expected.Length);
            Assert.Equal(expected, await FrameHashes(output));
            order.Ended(session, stopped: true);
            await queue.WhenIdle();
            Assert.Single(results);
            Assert.True(await index.UndoReplayUnionAsync(settings, default));
            Assert.Equal(originals.Select(clip => clip.Path).Order(),
                (await index.ReadGalleryAsync(null, null)).Select(row => row.Path).Order());
            foreach (var original in originals) original.Verify();
        }
        finally { scratch.Delete(recursive: true); }

        async Task<string[]> FrameHashes(string path)
        {
            var decoded = await Proc.RunAsync(ffmpeg, ["-v", "error", "-i", path, "-map", "0:v:0", "-f", "framemd5", "-"]);
            Assert.True(decoded.ExitCode == 0, decoded.StdErr);
            return decoded.StdOut.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Where(line => !line.StartsWith('#')).Select(line => line.Split(',')[^1].Trim()).ToArray();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replay_mkv_rebases_layout_transitions_to_the_retained_video_packets(bool inBandHeaders)
    {
        if (Environment.GetEnvironmentVariable("MUNINN_CI") == "1") Assert.True(CaptureEngine.IsAvailable);
        if (!CaptureEngine.IsAvailable) return;
        CaptureEngine.Initialize();
        string ffmpeg = Assert.IsType<string>(Deps.FFmpeg);
        string ffprobe = Assert.IsType<string>(Deps.FFprobe);
        var scratch = Directory.CreateTempSubdirectory("qc-layout-");
        try
        {
            string input = Path.Combine(scratch.FullName, inBandHeaders ? "generated.ts" : "generated.mkv");
            string output = Path.Combine(scratch.FullName, "replay.mkv");
            var generated = await Proc.RunAsync(ffmpeg,
                ["-hide_banner", "-nostdin", "-v", "error", "-f", "lavfi", "-i",
                    "testsrc2=size=320x180:rate=10:duration=1.2", "-c:v", "libx264", "-threads", "2",
                    "-preset", "ultrafast", "-g", "2", "-keyint_min", "2", "-sc_threshold", "0", "-bf", "0",
                    "-muxdelay", "0", input]);
            Assert.True(generated.ExitCode == 0, generated.StdErr);
            Assert.Equal(1, qc_test_discord_replay_layout(input, output));
            var decoded = await Proc.RunAsync(ffmpeg, ["-v", "error", "-xerror", "-i", output, "-map", "0", "-f", "null", "-"]);
            Assert.True(decoded.ExitCode == 0, decoded.StdErr);
            var probe = await Proc.RunAsync(ffprobe,
                ["-v", "error", "-select_streams", "v:0", "-show_entries",
                    "format_tags=QUICKCLIP_DISCORD_LAYOUT:packet=pts_time", "-of", "json", output]);
            Assert.True(probe.ExitCode == 0, probe.StdErr);
            using var media = JsonDocument.Parse(probe.StdOut);
            var root = media.RootElement;
            using var timeline = JsonDocument.Parse(root.GetProperty("format").GetProperty("tags")
                .GetProperty("QUICKCLIP_DISCORD_LAYOUT").GetString()!);
            var data = timeline.RootElement;
            Assert.Equal(1, data.GetProperty("version").GetInt32());
            Assert.Equal(new[] { 320, 180 }, Integers(data.GetProperty("canvas")));
            int ticksPerSecond = inBandHeaders ? 90_000 : 1_000;
            Assert.Equal(new[] { 1, ticksPerSecond }, Integers(data.GetProperty("timeBase")));
            var events = data.GetProperty("events").EnumerateArray().ToArray();
            Assert.Equal(new[] { 0, ticksPerSecond / 5, ticksPerSecond * 2 / 5 },
                events.Select(e => e.GetProperty("pts").GetInt32()));
            Assert.Equal(new[] { "main", "placeholder", "main" }, events.Select(e => e.GetProperty("type").GetString()));
            var packetPts = root.GetProperty("packets").EnumerateArray().Select(p =>
                decimal.Parse(p.GetProperty("pts_time").GetString()!, CultureInfo.InvariantCulture) * 1000).ToArray();
            Assert.Equal(new decimal[] { 0, 100, 200, 300, 400, 500, 600 }, packetPts);
            Assert.All(events, e => Assert.Equal(1, e.GetProperty("slots")[0].GetProperty("id").GetInt32()));
            Assert.False(events[1].GetProperty("slots")[0].GetProperty("displayed").GetBoolean());
            var restored = events[2].GetProperty("slots")[0];
            Assert.Equal(new[] { 2560, 1080 }, Integers(restored.GetProperty("native")));
            Assert.Equal(2, restored.GetProperty("blackBars").GetArrayLength());
            Assert.Equal(0.125, restored.GetProperty("fitted")[1].GetDouble(), precision: 8);

            var audioProbe = await Proc.RunAsync(ffprobe,
                ["-v", "error", "-select_streams", "a", "-show_entries",
                    "stream=index:stream_tags=title:stream_disposition=default:packet=stream_index,pts", "-of", "json", output]);
            Assert.True(audioProbe.ExitCode == 0, audioProbe.StdErr);
            using var audio = JsonDocument.Parse(audioProbe.StdOut);
            var streams = audio.RootElement.GetProperty("streams").EnumerateArray().ToArray();
            Assert.Equal(new[] { "QuickClip Full Mix", "Game", "Chat", "Mic" },
                streams.Select(stream => stream.GetProperty("tags").GetProperty("title").GetString()));
            Assert.Equal(new[] { 1, 0, 0, 0 }, streams.Select(stream =>
                stream.GetProperty("disposition").GetProperty("default").GetInt32()));
            foreach (var stream in streams)
            {
                int index = stream.GetProperty("index").GetInt32();
                int[] pts = audio.RootElement.GetProperty("packets").EnumerateArray()
                    .Where(packet => packet.GetProperty("stream_index").GetInt32() == index)
                    .Select(packet => packet.GetProperty("pts").GetInt32()).ToArray();
                Assert.InRange(pts.First(), 0, 21);
                Assert.InRange(pts.Last(), 579, 600);
                Assert.All(pts.Zip(pts.Skip(1), (a, b) => b - a), step => Assert.InRange(step, 21, 22));
            }
        }
        finally { scratch.Delete(recursive: true); }

        static int[] Integers(JsonElement element) => element.EnumerateArray().Select(value => value.GetInt32()).ToArray();
    }

    [DllImport("MuninnCapture.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int qc_test_discord_replay_layout(string input, string output);

    [DllImport("MuninnCapture.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int qc_test_discord_replay_proofs(string input, string first, string second, string firstProof, string secondProof);
}
