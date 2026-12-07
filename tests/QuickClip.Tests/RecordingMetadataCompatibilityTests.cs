using System.Runtime.InteropServices;
using System.Text.Json;
using QuickClip.Media;
using QuickClip.Recording;
using QuickClip.Web;

namespace QuickClip.Tests;

// Generated files only: Engine::Save without starting acquisition.
[Collection("media")]
public sealed partial class RecordingMetadataCompatibilityTests
{
    private const string Legacy = "QuickClip Full Mix";
    private const string Current = "Muninn Full Mix";

    [DllImport("QuickClipCapture.dll", CharSet = CharSet.Unicode)]
    private static extern int qc_test_discord_replay_layout(string input, string output);
    [DllImport("QuickClipCapture.dll", CharSet = CharSet.Unicode)]
    private static extern int qc_test_recording_metadata_v1(string input, string output, int profile);

    [Theory]
    [InlineData(".mkv")]
    [InlineData(".mp4")]
    public async Task Native_save_profiles_change_only_metadata_and_preserve_legacy_ABI(string extension)
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        var dir = Directory.CreateTempSubdirectory("metadata-native-");
        try
        {
            string input = Path.Combine(dir.FullName, "generated.mp4");
            await MediaFixture.Run(["-f", "lavfi", "-i", "testsrc2=size=320x180:rate=10:duration=1.2",
                "-c:v", "libx264", "-threads", "2", "-preset", "ultrafast", "-g", "2",
                "-keyint_min", "2", "-sc_threshold", "0", "-bf", "0", "-video_track_timescale", "10", input]);
            string old = Path.Combine(dir.FullName, "old" + extension);
            string current = Path.Combine(dir.FullName, "current" + extension);
            string explicitOld = Path.Combine(dir.FullName, "explicit-old" + extension);
            string invalid = Path.Combine(dir.FullName, "invalid" + extension);
            Assert.Equal(1, qc_test_discord_replay_layout(input, old));
            Assert.Equal(1, qc_test_recording_metadata_v1(input, current, 1));
            Assert.Equal(1, qc_test_recording_metadata_v1(input, explicitOld, 0));
            Assert.Equal(0, qc_test_recording_metadata_v1(input, invalid, 2));
            Assert.False(File.Exists(invalid));
            await Verify(old, Legacy, "Recorded with QuickClip");
            await Verify(current, Current, "Recorded with Muninn");
            await Verify(explicitOld, Legacy, "Recorded with QuickClip");
            Assert.Equal(await Packets(old), await Packets(current));
            Assert.Equal(await Packets(old), await Packets(explicitOld));
        }
        finally { dir.Delete(recursive: true); }

        async Task Verify(string path, string marker, string comment)
        {
            var info = await MediaInfo.ProbeAsync(path);
            Assert.Equal(new[] { marker, "Game", "Chat", "Mic" }, info.Audio.Select(a => a.Title));
            Assert.Equal(new[] { true, false, false, false }, info.Audio.Select(a => a.IsDefault));
            Assert.Equal(marker, info.PlaybackMix?.Title);
            Assert.Equal(new[] { "Game", "Chat", "Mic" }, info.EditableAudio.Select(a => a.Title));
            using var probe = await Probe(path, "-show_streams", "-show_format");
            var root = probe.RootElement;
            Assert.Equal(comment, Tag(root.GetProperty("format").GetProperty("tags"), "comment"));
            var audio = root.GetProperty("streams").EnumerateArray()
                .Where(s => s.GetProperty("codec_type").GetString() == "audio").ToArray();
            string[] names = [marker, "Game", "Chat", "Mic"];
            for (int i = 0; i < names.Length; i++)
            {
                var tags = audio[i].GetProperty("tags");
                Assert.Equal(names[i], Tag(tags, extension == ".mkv" ? "title" : "handler_name"));
                if (extension == ".mkv") Assert.Equal(names[i], Tag(tags, "handler_name"));
                Assert.Equal(i == 0 ? 1 : 0, audio[i].GetProperty("disposition").GetProperty("default").GetInt32());
            }
        }
    }

    private static string? Tag(JsonElement tags, string key)
    {
        foreach (var tag in tags.EnumerateObject())
            if (tag.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) return tag.Value.GetString();
        return null;
    }

    private static async Task<JsonDocument> Probe(string path, params string[] fields)
    {
        var (code, json, error) = await Proc.RunAsync(Deps.FFprobe!,
            ["-v", "error", "-of", "json", ..fields, path]);
        Assert.True(code == 0, error);
        return JsonDocument.Parse(json);
    }

    private static async Task<string[]> Packets(string path)
    {
        using var probe = await Probe(path, "-show_packets", "-show_data_hash", "sha256",
            "-show_entries", "packet=stream_index,pts,dts,duration,size,flags,data_hash");
        var packets = probe.RootElement.GetProperty("packets").EnumerateArray().Select(p => p.GetRawText()).ToArray();
        Assert.NotEmpty(packets);
        Assert.All(packets, p => Assert.Contains("SHA256:", p));
        return packets;
    }

    [Theory]
    [InlineData(Legacy, true)]
    [InlineData(Current, true)]
    [InlineData("Muninn Full MiX", false)]
    [InlineData("quickclip full mix", false)]
    public void Readers_use_exact_markers_but_only_hide_first_default_composite(string title, bool recognized)
    {
        var info = new MediaInfo { Path = "fixture" };
        info.Audio.Add(new() { Index = 1, Title = title, IsDefault = true });
        info.Audio.Add(new() { Index = 2, Title = "Game" });
        Assert.Equal(recognized, info.Audio[0].IsPlaybackMix);
        Assert.Equal(recognized, info.PlaybackMix != null);
        Assert.Equal(recognized ? 1 : 2, info.EditableAudio.Count);
        info.Audio[0] = new() { Index = 1, Title = title, IsDefault = false };
        Assert.Null(info.PlaybackMix);
        info.Audio.Reverse();
        Assert.Null(info.PlaybackMix);
        info.Audio.RemoveAt(0);
        Assert.Null(info.PlaybackMix);
        Assert.True(ExportBuilder.IsReservedMixTitle(title));
        using var engine = new Playback(title);
        Assert.Equal(recognized, PlaybackController.SelectAudio(engine));
        Assert.Equal(recognized ? "3" : null, engine.Aid);
    }

    [Fact]
    public void Endpoint_reservation_preserves_both_names_and_does_not_change_settings()
    {
        var settings = new AppSettings { UseAudioEndpoints = true, EndpointTracks = [
            new(EndpointFlow.Playback, "a", "Muninn Full Mix", DefaultMixPercent: 70),
            new(EndpointFlow.Playback, "b", "muninn full mix (2)"),
            new(EndpointFlow.Microphone, "c", "QUICKCLIP FULL MIX"),
            new(EndpointFlow.Microphone, "d", "QuickClip Full Mix (2)")] };
        var source = settings.EndpointTracks.ToArray();
        var plan = EndpointAudio.Plan(settings)!;
        Assert.Equal(new[] { "Muninn Full Mix (2)", "muninn full mix (2) (2)",
            "QUICKCLIP FULL MIX (2)", "QuickClip Full Mix (2) (2)" }, plan.Select(t => t.Label));
        Assert.Equal(source.Select(t => t.DeviceId), plan.Select(t => t.DeviceId));
        Assert.Equal(source, settings.EndpointTracks);
        Assert.All(plan, t => Assert.False(ExportBuilder.IsReservedMixTitle(t.Label)));
        Assert.Equal(new[] {"Muninn Full Mix (3)", "muninn full mix (2)", "QuickClip Full Mix (2)"},
            ExportBuilder.SafeStemNames([Current, "muninn full mix (2)", Legacy]));
    }

    private sealed class Playback(string title) : IPlaybackEngine
    {
        public event Action<long, int>? Ready { add {} remove {} }
        internal string? Aid;
        public long Load(string input, IDisposable? reads, CancellationToken token) => throw new NotSupportedException();
        public void Stop() => throw new NotSupportedException();
        public bool Set(string name, string value) { Assert.Equal("aid", name); Aid = value; return true; }
        public string? Get(string name) => name switch {
            "track-list/count" => "3", "track-list/0/type" => "video",
            "track-list/1/type" or "track-list/2/type" => "audio",
            "track-list/1/title" => title, "track-list/1/id" => "3", "track-list/2/id" => "7", _ => null };
        public bool Command(params string[] args) => throw new NotSupportedException();
        public void Dispose() {}
    }

    [Fact]
    public async Task Managed_export_and_montage_regenerate_one_profile_marker_from_both_legacy_and_current()
    {
        var dir = Directory.CreateTempSubdirectory("metadata-managed-");
        try
        {
            var sources = new List<MediaInfo>();
            foreach (string marker in new[] { Legacy, Current })
            {
                string path = Path.Combine(dir.FullName, marker + ".mp4");
                await MediaFixture.Run(["-f", "lavfi", "-i", "testsrc2=size=320x180:rate=10:duration=1",
                    "-f", "lavfi", "-i", "sine=frequency=440:duration=1",
                    "-f", "lavfi", "-i", "sine=frequency=880:duration=1",
                    "-f", "lavfi", "-i", "sine=frequency=1320:duration=1",
                    "-map", "0:v", "-map", "1:a", "-map", "2:a", "-map", "3:a",
                    "-c:v", "libx264", "-threads", "2", "-preset", "ultrafast", "-c:a", "aac",
                    "-metadata:s:a:0", "handler_name=" + marker, "-metadata:s:a:1", "handler_name=Game",
                    "-metadata:s:a:2", "handler_name=Chat", "-disposition:a:0", "default",
                    "-disposition:a:1", "0", "-disposition:a:2", "0", path]);
                var src = await MediaInfo.ProbeAsync(path);
                Assert.Equal(marker, src.PlaybackMix?.Title);
                Assert.Equal(2, src.EditableAudio.Count);
                sources.Add(src);
            }
            string expected = AppProfile.IsPersonal ? Current : Legacy;
            Assert.Equal(expected, ExportBuilder.FullMixTitle);
            foreach (var src in sources)
            {
                string output = Path.Combine(dir.FullName, Path.GetFileNameWithoutExtension(src.Path) + "-export.mp4");
                var request = new ExportRequest { Media = src, OutputPath = output, Container = Containers.Mp4,
                    Start = 0, End = src.Duration, HybridAudio = true,
                    Tracks = src.EditableAudio.Select(t => new TrackExport(t.Index, t.Codec, t.Channels, t.BitRate, t.DisplayName, 1)).ToArray() };
                var (code, _, error) = await Proc.RunAsync(Deps.FFmpeg!, ExportBuilder.BuildArgs(request));
                Assert.True(code == 0, error);
                await Verify(output, expected);
            }
            string montage = Path.Combine(dir.FullName, "montage.mp4");
            string graph = Path.Combine(dir.FullName, "montage.txt");
            var built = Montage.Build(sources, null, VideoEncoders.Find("libx264")!, montage, graph, hybridAudio: true);
            await File.WriteAllTextAsync(graph, built.Graph);
            var result = await Proc.RunAsync(Deps.FFmpeg!, built.Args);
            Assert.True(result.ExitCode == 0, result.StdErr);
            await Verify(montage, expected);
        }
        finally { dir.Delete(recursive: true); }

        static async Task Verify(string output, string expected)
        {
            var info = await MediaInfo.ProbeAsync(output);
            Assert.Equal(expected, info.PlaybackMix?.Title);
            Assert.Single(info.Audio, t => t.IsPlaybackMix);
            Assert.Equal(new[] { "Game", "Chat" }, info.EditableAudio.Select(t => t.Title));
            Assert.All(info.EditableAudio, t => Assert.False(t.IsDefault));
            using var probe = await Probe(output, "-show_streams");
            var first = probe.RootElement.GetProperty("streams").EnumerateArray()
                .First(s => s.GetProperty("codec_type").GetString() == "audio");
            Assert.Equal(expected, Tag(first.GetProperty("tags"), "handler_name"));
        }
    }
}
