using System.Diagnostics;
using QuickClip.Mpv;

namespace QuickClip.Tests;

internal enum SceneKind { Bright, Dark, DarkVignette, NightSky, Spotlight }

/// <summary>Deterministic synthetic scenes with known ground truth, optionally round-tripped through real x264.</summary>
internal static class AutoCropTestScenes
{
    /// <summary>Limited-range (16-235) or full-range 8-bit luma of a picture of <paramref name="kind"/> inside
    /// <paramref name="picture"/>, with exact-black bars (plus mild noise) everywhere else.</summary>
    internal static byte[] Render(int w, int h, AutoCropRect picture, SceneKind kind, int seed, bool limited = true, double barNoise = 0, int barLift = 0)
    {
        var rnd = new Random(seed);
        int black = limited ? 16 : 0, white = limited ? 235 : 255;
        var y = new byte[w * h];
        double fx = 2 + rnd.NextDouble() * 4, fy = 2 + rnd.NextDouble() * 3, ph = rnd.NextDouble() * 6;
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                double v;
                if (i < picture.X || i >= picture.Right || j < picture.Y || j >= picture.Bottom)
                {
                    v = black + barLift + (barNoise > 0 ? (rnd.NextDouble() - .5) * 2 * barNoise : 0);
                }
                else
                {
                    double u = (i - picture.X) / (double)picture.W, t = (j - picture.Y) / (double)picture.H;
                    double tex = .5 + .22 * Math.Sin(u * fx * 6.283 + ph) + .18 * Math.Sin(t * fy * 6.283 + ph * 1.7) +
                                 .10 * Math.Sin((u + t) * 17 + ph) + (rnd.NextDouble() - .5) * .08;
                    tex = Math.Clamp(tex, 0, 1);
                    switch (kind)
                    {
                        case SceneKind.Bright: v = black + 6 + tex * (white - black - 12); break;
                        case SceneKind.Dark: v = black + 2 + tex * 26; break;       // dim, textured, never above ~black+28
                        case SceneKind.DarkVignette:
                        {
                            double d = Math.Min(Math.Min(u, 1 - u), Math.Min(t, 1 - t)) * 2;       // 0 at edge, 1 at centre
                            v = black + tex * 4 + Math.Pow(Math.Clamp(d * 3, 0, 1), 2) * tex * 70; // edges fade to bar level
                            break;
                        }
                        case SceneKind.Spotlight: // flat dark room, one lit pool: no edge, no boundary
                        {
                            double dx = (u - .5) / .18, dy = (t - .5) / .30;
                            v = black + 6 + 90 * Math.Exp(-(dx * dx + dy * dy)) + (rnd.NextDouble() - .5) * 2;
                            break;
                        }
                        default: // NightSky: the true-black top third is genuinely bar-like picture
                            v = t < .33 ? black + (rnd.NextDouble() - .5) * 2 : black + 2 + tex * 90;
                            break;
                    }
                }
                y[j * w + i] = (byte)Math.Clamp((int)Math.Round(v), 0, 255);
            }
        return y;
    }

    /// <summary>Round-trips frames through x264 (CRF) and returns the decoded luma planes in coded values.
    /// 10-bit planes come back as little-endian 16-bit with 10 significant bits.</summary>
    internal static async Task<List<byte[]>> X264RoundTrip(string dir, string name, IReadOnlyList<byte[]> frames,
        int w, int h, bool tenBit, int crf = 26)
    {
        Directory.CreateDirectory(dir);
        string raw = Path.Combine(dir, name + ".raw"), mp4 = Path.Combine(dir, name + ".mp4");
        int bytes = tenBit ? 2 : 1;
        using (var fs = File.Create(raw))
            foreach (var f in frames)
            {
                var plane = new byte[w * h * bytes];
                for (int i = 0; i < f.Length; i++)
                {
                    if (!tenBit) plane[i] = f[i];
                    else { int v = f[i] << 2 | f[i] >> 6; plane[2 * i] = (byte)v; plane[2 * i + 1] = (byte)(v >> 8); }
                }
                fs.Write(plane);
                var chroma = new byte[w * h / 2 * bytes];
                if (!tenBit) Array.Fill(chroma, (byte)128);
                else for (int i = 0; i < chroma.Length; i += 2) { chroma[i] = 0x00; chroma[i + 1] = 0x02; } // 512
                fs.Write(chroma);
            }
        string pix = tenBit ? "yuv420p10le" : "yuv420p";
        await MediaFixture.Run(["-f", "rawvideo", "-pix_fmt", pix, "-s", $"{w}x{h}", "-r", "10", "-i", raw,
            "-c:v", "libx264", "-crf", crf.ToString(), "-preset", "veryfast", "-pix_fmt", pix, "-color_range", "tv", mp4]);
        var psi = new ProcessStartInfo(Deps.FFmpeg!, ["-hide_banner", "-nostdin", "-v", "error", "-i", mp4,
            "-f", "rawvideo", "-pix_fmt", pix, "-"]) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi)!;
        using var ms = new MemoryStream();
        await p.StandardOutput.BaseStream.CopyToAsync(ms);
        await p.WaitForExitAsync();
        var all = ms.ToArray();
        int frameBytes = w * h * bytes * 3 / 2, lumaBytes = w * h * bytes;
        var result = new List<byte[]>();
        for (int o = 0; o + frameBytes <= all.Length; o += frameBytes)
            result.Add(all.AsSpan(o, lumaBytes).ToArray());
        return result;
    }
}
