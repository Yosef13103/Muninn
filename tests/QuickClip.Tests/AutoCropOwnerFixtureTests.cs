using System.Text.Json;
using QuickClip.Mpv;
using Xunit.Abstractions;

namespace QuickClip.Tests;

/// <summary>
/// Opt-in check of the owner-test fixture set (generated game-like clips with ground truth JSON). Set
/// MUNINN_AUTOCROP_OWNER_FIXTURES to the fixtures directory. Each clip is decoded at 4 Hz and run through the
/// production detector and tracker under both overlay policies. Hard rules: no picture pixel is ever cropped
/// (bounded release after a real aspect change) and, when preserving overlays, no overlay pixel is cropped.
/// </summary>
public sealed class AutoCropOwnerFixtureTests(ITestOutputHelper output)
{
    private const int Hz = 4;

    [Fact]
    public async Task Owner_fixtures_follow_their_ground_truth_under_both_policies()
    {
        if (Environment.GetEnvironmentVariable("MUNINN_AUTOCROP_OWNER_FIXTURES") is not { Length: > 0 } dir || !Directory.Exists(dir))
        { output.WriteLine("skipped: no fixture directory"); return; }
        var results = new Dictionary<string, object>();
        foreach (var truthFile in Directory.GetFiles(dir, "*.truth.json").Order())
        {
            using var truth = JsonDocument.Parse(File.ReadAllText(truthFile));
            var root = truth.RootElement;
            string name = Path.GetFileName(truthFile)[..^".truth.json".Length];
            int w = root.GetProperty("source")[0].GetInt32(), h = root.GetProperty("source")[1].GetInt32();
            var segments = root.TryGetProperty("segments", out var segs)
                ? segs.EnumerateArray().Select(s => (From: s.GetProperty("from").GetDouble(), To: s.GetProperty("to").GetDouble(), Rect: Rect(s.GetProperty("picture")))).ToArray()
                : [(0d, double.MaxValue, Rect(root.GetProperty("picture")))];
            var overlays = root.GetProperty("overlays").EnumerateArray()
                .Select(o => (From: o.GetProperty("from").GetDouble(), To: o.GetProperty("to").GetDouble(), Rect: Rect(o.GetProperty("rect")))).ToArray();
            var luma = await Decode(Path.Combine(dir, root.GetProperty("file").GetString()!), w, h);
            foreach (bool preserve in new[] { false, true })
            {
                var tracker = new AutoCropTracker();
                int cropped = 0, pictureLost = 0, overlayLost = 0, first = -1;
                for (int i = 0; i < luma.Count; i++)
                {
                    double t = i / (double)Hz;
                    tracker.Observe(AutoCropDetector.Analyze(new AutoCropFrame(luma[i], w, h, w, 1, 8, false), tracker.Confirmed, preserve), t);
                    if (tracker.Confirmed is not { } c) continue;
                    cropped++; if (first < 0) first = i;
                    // A real change of picture may take one bounded release; count samples beyond the change itself.
                    if (segments.Any(s => t >= s.From && t < s.To && !c.Contains(s.Rect))) pictureLost++;
                    if (preserve && overlays.Any(o => t >= o.From + 1.0 / Hz && t < o.To && !c.Contains(o.Rect))) overlayLost++;
                }
                string key = $"{name} {(preserve ? "preserve" : "default")}";
                output.WriteLine($"{key}: {luma.Count} samples; cropped {cropped}; first crop {(first < 0 ? "-" : (first / (double)Hz).ToString("F2"))} s; picture-loss samples {pictureLost}; overlay-loss samples {overlayLost}; final {tracker.Confirmed}");
                results[key] = new { samples = luma.Count, cropped, firstCropSeconds = first < 0 ? (double?)null : first / (double)Hz, pictureLost, overlayLost, final = tracker.Confirmed?.ToString() };
                Assert.True(pictureLost <= (segments.Length > 1 ? 1 : 0), $"{key}: picture hidden in {pictureLost} samples");
                Assert.Equal(0, overlayLost);
                if (name.StartsWith("06", StringComparison.Ordinal)) Assert.Equal(0, cropped);
                if (!preserve && (name.StartsWith("01", StringComparison.Ordinal) || name.StartsWith("02", StringComparison.Ordinal) || name.StartsWith("03", StringComparison.Ordinal)))
                    Assert.True(cropped > luma.Count / 2, $"{key}: default policy should crop past the matte overlay ({cropped}/{luma.Count})");
            }
        }
        if (Environment.GetEnvironmentVariable("MUNINN_AUTOCROP_EVIDENCE") is { Length: > 0 } ev)
            File.WriteAllText(Path.ChangeExtension(ev, ".owner-fixtures.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static AutoCropRect Rect(JsonElement a) => new(a[0].GetInt32(), a[1].GetInt32(), a[2].GetInt32(), a[3].GetInt32());

    private static async Task<List<byte[]>> Decode(string file, int w, int h)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(Deps.FFmpeg!, ["-hide_banner", "-nostdin", "-v", "error", "-i", file, "-vf", $"fps={Hz}", "-f", "rawvideo", "-pix_fmt", "yuv420p", "-"])
        { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = System.Diagnostics.Process.Start(psi)!;
        var frames = new List<byte[]>();
        var stream = p.StandardOutput.BaseStream;
        while (true)
        {
            var buf = new byte[w * h * 3 / 2]; // limited-range 4:2:0; the luma plane comes first
            int got = 0, n;
            while (got < buf.Length && (n = await stream.ReadAsync(buf.AsMemory(got))) > 0) got += n;
            if (got < buf.Length) break;
            frames.Add(buf[..(w * h)]);
        }
        await p.WaitForExitAsync();
        return frames;
    }
}
