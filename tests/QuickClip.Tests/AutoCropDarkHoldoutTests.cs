using System.Diagnostics;
using System.Text.Json;
using QuickClip.Mpv;
using Xunit.Abstractions;

namespace QuickClip.Tests;

/// <summary>
/// Independent dark holdout (not used to tune the original thresholds): ffmpeg-generated textures (fractal, cellular
/// life, automaton, gradients, test pattern) darkened to 10-18 % luma, with film-like grain on the picture only or over
/// the whole frame, x264 8-bit and 10-bit at CRF 24-30. Exact ground truth: 2.40:1 letterbox (picture 960x400 at y=70 in
/// 960x540) or full frame. Reports detections, false negatives, false positives and picture loss; asserts only the
/// safety properties (no false crop of a full-frame picture, no lost picture pixel).
/// </summary>
[Collection("media")]
public sealed class AutoCropDarkHoldoutTests(MediaFixture media, ITestOutputHelper output)
{
    private static readonly string[] Sources =
    [
        "mandelbrot=s={0}:rate=4",
        "life=s={0}:rate=4:ratio=0.2:mold=8:life_color=#c0c0c0:death_color=#202020:mold_color=#406040",
        "cellauto=s={0}:rate=4:rule=30",
        "gradients=s={0}:rate=4:speed=0.05:c0=#304060:c1=#a08040:c2=#205030",
        "testsrc2=s={0}:rate=4",
    ];

    private static async Task<List<byte[]>> Decode(string mp4, int w, int h, bool tenBit)
    {
        string pix = tenBit ? "yuv420p10le" : "yuv420p";
        var psi = new ProcessStartInfo(Deps.FFmpeg!, ["-hide_banner", "-nostdin", "-v", "error", "-i", mp4, "-f", "rawvideo", "-pix_fmt", pix, "-"])
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi)!;
        using var ms = new MemoryStream();
        await p.StandardOutput.BaseStream.CopyToAsync(ms);
        await p.WaitForExitAsync();
        var all = ms.ToArray();
        int b = tenBit ? 2 : 1, frame = w * h * b * 3 / 2, luma = w * h * b;
        var result = new List<byte[]>();
        for (int o = 0; o + frame <= all.Length; o += frame) result.Add(all.AsSpan(o, luma).ToArray());
        return result;
    }

    internal sealed record Case(string Name, bool Letterbox, List<byte[]> Planes, bool TenBit);

    internal static async Task<List<Case>> Build(string dir)
    {
        Directory.CreateDirectory(dir);
        var cases = new List<Case>();
        int i = 0;
        foreach (var src in Sources)
            foreach (var gain in new[] { .10, .18 })
                foreach (bool letter in new[] { true, false })
                {
                    bool tenBit = i / 2 % 2 == 1, grainAll = i % 3 == 0;
                    int crf = 24 + 2 * (i % 4);
                    string size = letter ? "960x400" : "960x540";
                    string dark = $"format=yuv420p,lutyuv=y='16+(val-16)*{gain.ToString(System.Globalization.CultureInfo.InvariantCulture)}'";
                    string vf = letter
                        ? (grainAll ? $"{dark},pad=960:540:0:70:black,noise=alls=5:allf=t" : $"{dark},noise=alls=5:allf=t,pad=960:540:0:70:black")
                        : $"{dark},noise=alls=5:allf=t";
                    string name = $"h{i:00}-{src[..src.IndexOf('=')]}-{(letter ? "letter" : "full")}-g{gain * 100:0}-{(tenBit ? "10" : "8")}bit-crf{crf}{(grainAll ? "-grainall" : "")}";
                    string mp4 = Path.Combine(dir, name + ".mp4");
                    string pix = tenBit ? "yuv420p10le" : "yuv420p";
                    if (!File.Exists(mp4))
                        await MediaFixture.Run(["-f", "lavfi", "-i", string.Format(src, size), "-vf", vf + $",format={pix}", "-t", "3",
                            "-c:v", "libx264", "-preset", "veryfast", "-crf", crf.ToString(), "-pix_fmt", pix, "-color_range", "tv", mp4]);
                    cases.Add(new(name, letter, await Decode(mp4, 960, 540, tenBit), tenBit));
                    i++;
                }
        return cases;
    }

    [Fact]
    public async Task Independent_dark_holdout_reports_misses_and_never_crops_wrongly()
    {
        var truth = new AutoCropRect(0, 70, 960, 400);
        var cases = await Build(Path.Combine(media.Dir, "dark-holdout"));
        int letterFrames = 0, detected = 0, lostFrames = 0, fullFrames = 0, falsePositives = 0;
        var perCase = new List<object>();
        foreach (var c in cases)
        {
            int hit = 0;
            foreach (var plane in c.Planes)
            {
                var f = new AutoCropFrame(plane, 960, 540, c.TenBit ? 1920 : 960, c.TenBit ? 2 : 1, c.TenBit ? 10 : 8, false);
                var o = AutoCropDetector.Analyze(f);
                if (c.Letterbox)
                {
                    letterFrames++;
                    if (o.Kind != AutoCropKind.Bars) continue;
                    hit++; detected++;
                    if (!o.Active.Contains(truth)) lostFrames++;
                }
                else
                {
                    fullFrames++;
                    if (o.Kind == AutoCropKind.Bars) { hit++; falsePositives++; }
                }
            }
            perCase.Add(new { c.Name, frames = c.Planes.Count, bars = hit });
        }
        output.WriteLine($"independent dark holdout: letterbox {detected}/{letterFrames} detected ({letterFrames - detected} false negatives, {lostFrames} over-crops); full frame {falsePositives}/{fullFrames} false positives");
        foreach (var p in perCase) output.WriteLine(JsonSerializer.Serialize(p));
        if (Environment.GetEnvironmentVariable("MUNINN_AUTOCROP_EVIDENCE") is { Length: > 0 } path)
            File.WriteAllText(Path.ChangeExtension(path, ".darkholdout.json"), JsonSerializer.Serialize(new { letterFrames, detected, lostFrames, fullFrames, falsePositives, perCase }, new JsonSerializerOptions { WriteIndented = true }));
        Assert.Equal(0, falsePositives);
        Assert.Equal(0, lostFrames);
    }
}
