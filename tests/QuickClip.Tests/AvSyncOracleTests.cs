using QuickClip.Recording;

namespace QuickClip.Tests;

// Source-free checks of the live A/V oracle and the native fixture-stem arming rules.
// Synthetic buffers and the calling process only; no device, endpoint or capture.
[Collection("media")]
public sealed class AvSyncOracleTests
{
    private const int Rate = AvSyncOracle.Rate;

    private static byte[] Strip(int id, byte on = 235, byte off = 16, byte background = 30)
    {
        const int stride = AvSyncOracle.StripWidth;
        var strip = new byte[stride * AvSyncOracle.StripHeight];
        Array.Fill(strip, background);
        for (int i = 0; i < 26; i++)
        {
            bool lit = i == 0 || (i >= 2 && ((id >> (25 - i)) & 1) != 0);
            Paint(strip, i, lit ? on : off);
        }
        return strip;
    }

    private static void Paint(byte[] strip, int tile, byte value)
    {
        for (int y = 16; y < 48; y++)
            for (int x = 16 + tile * 40; x < 48 + tile * 40; x++) strip[y * AvSyncOracle.StripWidth + x] = value;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(181)]
    [InlineData(0x00ABCDEF)]
    [InlineData(0x00FFFFFF)]
    public void Frame_id_tiles_round_trip_in_the_workload_layout(int id) =>
        Assert.Equal(id, AvSyncOracle.DecodeFrameId(Strip(id), AvSyncOracle.StripWidth));

    [Fact]
    public void Ambiguous_or_unguarded_tiles_are_refused()
    {
        var gray = Strip(5);
        Paint(gray, 10, 128);
        Assert.Null(AvSyncOracle.DecodeFrameId(gray, AvSyncOracle.StripWidth));
        var whiteGuardMissing = Strip(5);
        Paint(whiteGuardMissing, 0, 16);
        Assert.Null(AvSyncOracle.DecodeFrameId(whiteGuardMissing, AvSyncOracle.StripWidth));
        var blackGuardMissing = Strip(5);
        Paint(blackGuardMissing, 1, 235);
        Assert.Null(AvSyncOracle.DecodeFrameId(blackGuardMissing, AvSyncOracle.StripWidth));
        Assert.Null(AvSyncOracle.DecodeFrameId(new byte[16], AvSyncOracle.StripWidth));
    }

    private static void Add(float[] pcm, float[] burst, int at)
    {
        for (int i = 0; i < burst.Length; i++) pcm[at + i] += burst[i];
    }

    [Fact]
    public void Matched_filter_finds_each_stem_onset_to_the_sample_despite_pre_echo()
    {
        var pcm = new float[Rate * 3];
        int[] game = [12_000, 60_123, 101_777];
        foreach (int s in game) Add(pcm, AvSyncOracle.Chirp(0, 1e-4), s);
        Add(pcm, AvSyncOracle.Chirp(1, 1e-4), 36_000); // another stem's marker leaking into this stream
        var rng = new Random(7);
        foreach (int s in game)
            for (int i = s - 1024; i < s; i++) pcm[i] += (float)((rng.NextDouble() - 0.5) * 2e-6); // AAC-like pre-echo
        var onsets = AvSyncOracle.FindOnsets(pcm, 0);
        Assert.Equal(game, onsets.Select(o => o.Sample));
        Assert.All(onsets, o => Assert.InRange(o.Amplitude, 0.95e-4, 1.05e-4));
        Assert.Equal([36_000], AvSyncOracle.FindOnsets(pcm, 1).Select(o => o.Sample));
        Assert.Empty(AvSyncOracle.FindOnsets(pcm, 2));
        Assert.Empty(AvSyncOracle.FindOnsets(new float[Rate], 0));
    }

    [Fact]
    public void Leakage_compares_energy_inside_the_owning_bursts()
    {
        var owner = new float[Rate];
        var other = new float[Rate];
        Add(owner, AvSyncOracle.Chirp(1, 1e-4), 4_800);
        Add(other, AvSyncOracle.Chirp(1, 1e-6), 4_800); // -40 dB copy
        var bursts = AvSyncOracle.FindOnsets(owner, 1);
        Assert.InRange(AvSyncOracle.LeakageDb(owner, other, bursts), -40.5, -39.5);
        Assert.Equal(-200, AvSyncOracle.LeakageDb(owner, new float[Rate], bursts));
    }

    [Fact]
    public void Skew_subtracts_the_fixtures_own_audio_lead_and_uses_the_frame_actually_recorded()
    {
        const long t0 = 1_000_000_000, frame100ns = 83_333; // 120 fps fixture
        var lines = new List<string>
        {
            "{\"kind\":\"start\",\"role\":\"av\",\"stem\":0,\"fps\":120,\"periodMs\":1000}",
        };
        long Present(int id) => t0 + id * frame100ns;
        for (int id = 1; id <= 1300; id++) lines.Add($"{{\"kind\":\"present\",\"id\":{id},\"t\":{Present(id)}}}");
        var gameAudio = new Dictionary<int, long>();
        for (int k = 0; k < 8; k++)
        {
            int frame = 240 + 120 * k;
            long t = Present(frame) + 170_000; // the fixture's own burst starts 17 ms after the present
            gameAudio[k] = t;
            lines.Add($"{{\"kind\":\"marker\",\"stem\":0,\"k\":{k},\"frame\":{frame},\"sample\":{k * 48000},\"t\":{t}}}");
            lines.Add($"{{\"kind\":\"marker\",\"stem\":1,\"k\":{k},\"frame\":-1,\"sample\":{k * 48000},\"t\":{t + 2_500_000}}}");
        }
        lines.Add("{\"kind\":\"end\",\"frames\":1300,\"markers\":8,\"audioFailed\":false}");
        var log = AvSyncOracle.FixtureLog.Read(lines);
        Assert.True(log.Ended);
        Assert.False(log.AudioFailed);

        // The 60 fps recording holds odd fixture frames only, so each marker frame is recorded one frame late.
        var video = Enumerable.Range(0, 650).Select(i => 2 * i + 1)
            .Select(id => new AvSyncOracle.VideoFrame(0.5 + (Present(id) - Present(1)) / 1e7, id)).ToList();
        const double recorderAudioLate = 0.023, chatLate = 0.004;
        var gameOnsets = new List<AvSyncOracle.Onset>();
        var chatOnsets = new List<AvSyncOracle.Onset>();
        AvSyncOracle.Onset At(double seconds) => new((int)Math.Round(seconds * Rate), 1, 1e-4);
        for (int k = 0; k < 8; k++)
        {
            var recorded = video.First(v => v.Id >= 240 + 120 * k);
            double game = recorded.Pts + (gameAudio[k] - Present(recorded.Id)) / 1e7 + recorderAudioLate;
            gameOnsets.Add(At(game));
            chatOnsets.Add(At(game + 0.250 + chatLate));
        }

        var skews = AvSyncOracle.GameSkews(log, video, gameOnsets);
        Assert.Equal(8, skews.Count);
        Assert.All(skews, s => Assert.True(s.Frame % 2 == 1 && s.Frame == 241 + 120 * (int)s.K));
        Assert.All(skews, s => Assert.InRange(s.Skew, recorderAudioLate - 3e-5, recorderAudioLate + 3e-5));
        var chat = AvSyncOracle.StemOffsets(log, 1, skews, chatOnsets);
        Assert.Equal(8, chat.Count);
        Assert.All(chat, c => Assert.InRange(c.Offset, chatLate - 3e-5, chatLate + 3e-5));
        var summary = AvSyncOracle.Summarize(skews.Select(s => s.Skew));
        Assert.Equal(8, summary.Count);
        Assert.InRange(summary.Median, recorderAudioLate - 3e-5, recorderAudioLate + 3e-5);

        // A marker whose recorded frame is outside one marker period, or with no onset in the window, is not paired.
        Assert.Empty(AvSyncOracle.GameSkews(log, video.Where(v => v.Id < 200).ToList(), gameOnsets));
        Assert.Empty(AvSyncOracle.GameSkews(log, video, gameOnsets.Select(o => o with { Sample = o.Sample + Rate / 2 }).ToList()));
    }

    [Fact]
    public void Native_fixture_stem_arming_is_validated_one_shot_and_expires()
    {
        if (Environment.GetEnvironmentVariable("QUICKCLIP_CI") == "1")
            Assert.True(CaptureEngine.IsAvailable, "Strict CI requires the bundled native capture DLL.");
        if (!CaptureEngine.IsAvailable) return;
        CaptureEngine.Initialize();
        Assert.True(CaptureEngine.TestFixtureAudioArming());
    }

    [Fact]
    public void Armed_fixture_stems_never_join_a_graph_with_endpoints_or_legacy_routing()
    {
        if (Environment.GetEnvironmentVariable("QUICKCLIP_CI") == "1")
            Assert.True(CaptureEngine.IsAvailable, "Strict CI requires the bundled native capture DLL.");
        if (!CaptureEngine.IsAvailable) return;
        CaptureEngine.Initialize();
        const string refusal = "Fixture audio requires a fresh plan and an endpoint-free graph.";
        (uint, long)[] fake = [((uint)Environment.ProcessId + 1, 7L)];
        string? Start(IReadOnlyList<EndpointTrack>? endpoints)
        {
            Assert.True(CaptureEngine.TestArmFixtureAudio(fake));
            try
            {
                return CaptureEngine.StartWithStatus("fixture-display", "", 30, 320, 240, "libx264", 2000,
                    RecordingPresets.AudioKbps, 10, false, false, false, [], false, endpoints,
                    new() { Backend = CaptureEngine.MonitorBackend.MonitorOnlyDuplication }, null, null, null).Error;
            }
            finally
            {
                CaptureEngine.TestArmFixtureAudio([]);
                CaptureEngine.Stop();
            }
        }
        // Legacy routing would capture system audio; a real endpoint would capture a device.
        Assert.Equal(refusal, Start(null));
        Assert.Equal(refusal, Start([new EndpointTrack(EndpointFlow.Playback, "fixture-endpoint", "Game")]));
        // Endpoint mode with no endpoints passes the fixture gate and fails later on the missing display.
        Assert.NotEqual(refusal, Start([]));
        Assert.NotNull(Start([]));
    }
}
