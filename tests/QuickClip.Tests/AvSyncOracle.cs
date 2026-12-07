using System.Globalization;
using System.Text.Json;

namespace QuickClip.Tests;

/// <summary>
/// Decoded-clip oracle for the generated A/V fixture (tests/Native/AvSyncFixture.cpp). Video truth is the
/// per-frame ID tile row; audio truth is a per-stem linear chirp found by a matched filter in the decoded stem.
/// Fixture reference times (100 ns QPC) only ever enter as differences within the fixture, so no clock mapping
/// between the fixture and the recorder is assumed. Pure functions; no media tools or devices.
/// </summary>
internal static class AvSyncOracle
{
    internal const int Rate = 48000;
    internal const double BurstSeconds = 0.030;
    internal static readonly double[] StemF0 = [1200, 2800, 4200];
    internal static readonly double[] StemF1 = [2400, 3800, 5200];
    internal static readonly string[] StemTitles = ["Game", "Chat", "Music"];
    internal const int StripWidth = 1056, StripHeight = 48;

    /// <summary>Same waveform as the fixture's Chirp() at unit amplitude.</summary>
    internal static float[] Chirp(int stem, double amplitude = 1)
    {
        int n = (int)Math.Round(BurstSeconds * Rate), ramp = Rate * 3 / 1000;
        double f0 = StemF0[stem], sweep = (StemF1[stem] - f0) / BurstSeconds;
        var samples = new float[n];
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / Rate, gain = 1;
            if (i < ramp) gain = 0.5 - 0.5 * Math.Cos(Math.PI * i / ramp);
            else if (i >= n - ramp) gain = 0.5 - 0.5 * Math.Cos(Math.PI * (n - 1 - i) / ramp);
            samples[i] = (float)(amplitude * gain * Math.Sin(2 * Math.PI * (f0 * t + 0.5 * sweep * t * t)));
        }
        return samples;
    }

    /// <summary>Reads the 24-bit ID from a gray strip (top-left <see cref="StripWidth"/> x <see cref="StripHeight"/>
    /// of the frame). Null unless both guards and every bit tile are unambiguous.</summary>
    internal static int? DecodeFrameId(ReadOnlySpan<byte> strip, int stride)
    {
        if (stride < StripWidth || strip.Length < stride * StripHeight) return null;
        if (TileBit(strip, stride, 0) != 1 || TileBit(strip, stride, 1) != 0) return null;
        int id = 0;
        for (int tile = 2; tile < 26; tile++)
        {
            if (TileBit(strip, stride, tile) is not { } bit) return null;
            id = (id << 1) | bit;
        }
        return id;
    }

    // Mean of the tile's central 16x16; 1 = white, 0 = black, null = ambiguous.
    private static int? TileBit(ReadOnlySpan<byte> strip, int stride, int tile)
    {
        long sum = 0;
        for (int y = 24; y < 40; y++)
            for (int x = 24 + tile * 40; x < 40 + tile * 40; x++) sum += strip[y * stride + x];
        double mean = sum / 256.0;
        return mean >= 160 ? 1 : mean <= 96 ? 0 : null;
    }

    /// <summary>Burst onsets (sample index of the chirp's first sample) found by envelope gating then a
    /// normalized matched filter, so AAC pre-echo before the attack cannot move the estimate.</summary>
    internal static IReadOnlyList<Onset> FindOnsets(ReadOnlySpan<float> pcm, int stem, double minCorrelation = 0.6)
    {
        var reference = Chirp(stem);
        double referenceEnergy = reference.Sum(v => (double)v * v);
        const int block = Rate / 1000;
        int blocks = pcm.Length / block;
        var energy = new double[blocks];
        double peak = 0;
        for (int b = 0; b < blocks; b++)
        {
            double e = 0;
            for (int i = b * block; i < (b + 1) * block; i++) e += (double)pcm[i] * pcm[i];
            energy[b] = e;
            peak = Math.Max(peak, e);
        }
        var onsets = new List<Onset>();
        if (peak <= 0) return onsets;
        double gate = peak * 1e-3;
        for (int b = 0; b < blocks;)
        {
            if (energy[b] < gate) { b++; continue; }
            int first = b;
            while (b < blocks && energy[b] >= gate) b++;
            int from = Math.Max(0, (first - 25) * block), to = Math.Min(pcm.Length - reference.Length, (b + 5) * block);
            double best = double.NegativeInfinity, bestNorm = 0;
            int bestLag = -1;
            for (int lag = from; lag <= to; lag++)
            {
                double dot = 0, local = 0;
                for (int i = 0; i < reference.Length; i++)
                {
                    double v = pcm[lag + i];
                    dot += v * reference[i];
                    local += v * v;
                }
                if (dot > best)
                {
                    best = dot;
                    bestLag = lag;
                    bestNorm = local > 0 ? dot / Math.Sqrt(local * referenceEnergy) : 0;
                }
            }
            if (bestLag >= 0 && bestNorm >= minCorrelation &&
                (onsets.Count == 0 || bestLag - onsets[^1].Sample > reference.Length))
                onsets.Add(new(bestLag, bestNorm, best / referenceEnergy)); // least-squares scale of the unit chirp
        }
        return onsets;
    }

    internal readonly record struct Onset(int Sample, double Correlation, double Amplitude)
    {
        internal double Seconds => (double)Sample / Rate;
    }

    internal readonly record struct VideoFrame(double Pts, int Id);
    internal readonly record struct Marker(int Stem, long K, long Frame, long Sample, long T);

    internal sealed class FixtureLog
    {
        internal Dictionary<int, long> Presents { get; } = new();
        internal List<Marker> Markers { get; } = new();
        internal int PeriodMs { get; private set; }
        internal int Fps { get; private set; }
        internal bool Ended { get; private set; }
        internal bool AudioFailed { get; private set; }

        internal static FixtureLog Read(IEnumerable<string> lines, FixtureLog? into = null)
        {
            var log = into ?? new FixtureLog();
            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                switch (r.GetProperty("kind").GetString())
                {
                    case "start" when r.GetProperty("role").GetString() == "av":
                        log.PeriodMs = r.GetProperty("periodMs").GetInt32();
                        log.Fps = r.GetProperty("fps").GetInt32();
                        break;
                    case "present":
                        log.Presents[r.GetProperty("id").GetInt32()] = r.GetProperty("t").GetInt64();
                        break;
                    case "marker":
                        log.Markers.Add(new(r.GetProperty("stem").GetInt32(), r.GetProperty("k").GetInt64(),
                            r.GetProperty("frame").GetInt64(), r.GetProperty("sample").GetInt64(), r.GetProperty("t").GetInt64()));
                        break;
                    case "end":
                        log.Ended = true;
                        log.AudioFailed |= r.GetProperty("audioFailed").GetBoolean();
                        break;
                }
            }
            return log;
        }
    }

    internal readonly record struct GameSkew(long K, int Frame, double Pts, double Onset, double FixtureOffset, double Skew);
    internal readonly record struct StemOffset(int Stem, long K, double Expected, double Onset, double Offset);

    /// <summary>
    /// Skew of each Game marker: (decoded onset − decoded PTS of the frame) − (fixture audio reference − fixture
    /// present time of that same frame). Positive means the recording's audio is later than its video. The frame used
    /// is the first decoded frame whose ID is at or after the marker frame, within one marker period.
    /// </summary>
    internal static IReadOnlyList<GameSkew> GameSkews(FixtureLog log, IReadOnlyList<VideoFrame> video,
        IReadOnlyList<Onset> gameOnsets, double windowSeconds = 0.25)
    {
        var result = new List<GameSkew>();
        int periodFrames = Math.Max(1, log.Fps * log.PeriodMs / 1000);
        foreach (var marker in log.Markers.Where(m => m.Stem == 0 && m.Frame >= 0))
        {
            int index = -1;
            for (int i = 0; i < video.Count; i++)
                if (video[i].Id >= marker.Frame) { index = i; break; }
            if (index < 0 || video[index].Id >= marker.Frame + periodFrames ||
                !log.Presents.TryGetValue(video[index].Id, out long presented)) continue;
            double fixtureOffset = (marker.T - presented) / 1e7;
            double expected = video[index].Pts + fixtureOffset;
            var onset = Nearest(gameOnsets, expected, windowSeconds);
            if (onset is null) continue;
            result.Add(new(marker.K, video[index].Id, video[index].Pts, onset.Value.Seconds, fixtureOffset,
                onset.Value.Seconds - video[index].Pts - fixtureOffset));
        }
        return result;
    }

    /// <summary>Chat/Music onsets relative to the nearest (fixture time) resolved Game marker.</summary>
    internal static IReadOnlyList<StemOffset> StemOffsets(FixtureLog log, int stem, IReadOnlyList<GameSkew> game,
        IReadOnlyList<Onset> onsets, double windowSeconds = 0.25)
    {
        var anchors = game.Select(g => (g, log.Markers.First(m => m.Stem == 0 && m.K == g.K))).ToList();
        var result = new List<StemOffset>();
        if (anchors.Count == 0) return result;
        foreach (var marker in log.Markers.Where(m => m.Stem == stem))
        {
            var (anchor, anchorMarker) = anchors.MinBy(a => Math.Abs(a.Item2.T - marker.T));
            double expected = anchor.Onset + (marker.T - anchorMarker.T) / 1e7;
            var onset = Nearest(onsets, expected, windowSeconds);
            if (onset is null) continue;
            result.Add(new(stem, marker.K, expected, onset.Value.Seconds, onset.Value.Seconds - expected));
        }
        return result;
    }

    /// <summary>Energy of <paramref name="pcm"/> inside the given bursts relative to the owning stem's energy
    /// there, in dB (very negative = no leakage).</summary>
    internal static double LeakageDb(ReadOnlySpan<float> owner, ReadOnlySpan<float> other, IReadOnlyList<Onset> bursts)
    {
        int length = (int)Math.Round(BurstSeconds * Rate);
        double own = 0, leak = 0;
        foreach (var burst in bursts)
            for (int i = burst.Sample; i < burst.Sample + length && i < owner.Length && i < other.Length; i++)
            {
                own += (double)owner[i] * owner[i];
                leak += (double)other[i] * other[i];
            }
        if (own <= 0) return double.NaN;
        return leak <= 0 ? -200 : 10 * Math.Log10(leak / own);
    }

    private static Onset? Nearest(IReadOnlyList<Onset> onsets, double seconds, double window)
    {
        Onset? best = null;
        foreach (var onset in onsets)
            if (Math.Abs(onset.Seconds - seconds) <= window &&
                (best is null || Math.Abs(onset.Seconds - seconds) < Math.Abs(best.Value.Seconds - seconds)))
                best = onset;
        return best;
    }

    internal sealed record Summary(int Count, double Median, double P05, double P95, double Min, double Max, double StdDev);

    internal static Summary Summarize(IEnumerable<double> values)
    {
        var v = values.OrderBy(x => x).ToArray();
        if (v.Length == 0) return new(0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN);
        double Q(double q) => v[(int)Math.Clamp(Math.Round(q * (v.Length - 1)), 0, v.Length - 1)];
        double mean = v.Average();
        return new(v.Length, Q(0.5), Q(0.05), Q(0.95), v[0], v[^1], Math.Sqrt(v.Sum(x => (x - mean) * (x - mean)) / v.Length));
    }

    internal static string Ms(double seconds) => (seconds * 1000).ToString("0.###", CultureInfo.InvariantCulture);
}
