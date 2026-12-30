using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Muninn.Mpv;
using Xunit.Abstractions;

namespace Muninn.Tests;

/// <summary>
/// Playback autocrop qualification: fit geometry, per-frame detector, and temporal tracker against synthetic
/// scenes with known ground truth, including real x264 8/10-bit round trips. Metrics are written to
/// MUNINN_AUTOCROP_EVIDENCE when set. These do not prove universal correctness.
/// </summary>
[Collection("media")]
public sealed class AutoCropTests(MediaFixture media, ITestOutputHelper output)
{
    private static readonly Dictionary<string, object> Metrics = new();
    private static void Record(string key, object value)
    {
        lock (Metrics) Metrics[key] = value;
        if (Environment.GetEnvironmentVariable("MUNINN_AUTOCROP_EVIDENCE") is { Length: > 0 } path)
            lock (Metrics) File.WriteAllText(path, JsonSerializer.Serialize(Metrics, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static AutoCropFrame Frame(byte[] y, int w, int h, bool limited = true) => new(y, w, h, w, 1, 8, !limited);

    /// <summary>Lit picture pixels (above picture level) outside the crop: real content a wrong crop would hide.</summary>
    private static int LostPixels(AutoCropFrame f, AutoCropRect crop)
    {
        int lost = 0;
        for (int y = 0; y < f.Height; y++)
            for (int x = 0; x < f.Width; x++)
                if ((x < crop.X || x >= crop.Right || y < crop.Y || y >= crop.Bottom) && f.Level(x, y) > AutoCropDetector.ContentLevel) lost++;
        return lost;
    }

    // ───────── geometry ─────────

    [Fact]
    public void Geometry_applies_only_when_removal_enlarges_the_fitted_picture()
    {
        // Ultrawide viewport, 16:9 encode with a 2.39 picture: removing top/bottom bars gives ~1.34x.
        var scope = new AutoCropRect(0, 138, 1920, 804);
        Assert.True(AutoCropGeometry.Beneficial(1920, 1080, 1, scope, 3440, 1440, false));
        // The same file on a 16:9 viewport is width limited: no gain, so no crop (bars stay as bars).
        Assert.False(AutoCropGeometry.Beneficial(1920, 1080, 1, scope, 2560, 1440, false));
        // 21:9 canvas with a 16:9 section: side bars on an ultrawide are already height limited: no gain.
        Assert.False(AutoCropGeometry.Beneficial(3440, 1440, 1, new(440, 0, 2560, 1440), 3440, 1440, false));
        // 16:9 viewport with narrow picture inside a wider canvas: removing side bars helps until height limit.
        var narrow = new AutoCropRect(560, 0, 1440, 1080);
        Assert.True(AutoCropGeometry.Beneficial(2560, 1080, 1, narrow, 1920, 1080, false));
        Assert.False(AutoCropGeometry.Beneficial(2560, 1080, 1, narrow, 2560, 1080, false));
        // Picture is already the viewport shape: nothing to gain either way.
        Assert.False(AutoCropGeometry.Beneficial(1920, 1080, 1, new(0, 0, 1920, 1080), 3440, 1440, false));
        // Out-of-frame candidate is never applied.
        Assert.False(AutoCropGeometry.Beneficial(1920, 1080, 1, new(0, 0, 2000, 1080), 3440, 1440, false));
    }

    [Fact]
    public void Geometry_view_transform_fits_picture_without_hiding_any_of_it()
    {
        foreach (var (sw, sh, par, active, vw, vh) in new (int, int, double, AutoCropRect, double, double)[]
        {
            (1920, 1080, 1, new(0, 138, 1920, 804), 3440, 1440),
            (2560, 1080, 1, new(560, 0, 1440, 1080), 1920, 1080),
            (1920, 800, 1, new(0, 0, 1920, 800), 1000, 1000),
            (1440, 1080, 4 / 3d, new(0, 130, 1440, 820), 3440, 1440), // anamorphic (SAR 4:3) 16:9 display
            (1920, 1080, 1, new(120, 138, 1680, 804), 3440, 1440),    // off-centre picture
        })
        {
            if (!AutoCropGeometry.Beneficial(sw, sh, par, active, vw, vh, false)) continue;
            var t = AutoCropGeometry.ViewTransform(sw, sh, par, active, vw, vh);
            var r = AutoCropGeometry.ProjectedRect(sw, sh, par, active, vw, vh, t);
            Assert.InRange(r.X, -1.5, vw * .5); Assert.InRange(r.Y, -1.5, vh * .5);
            Assert.True(r.X + r.W <= vw + 1.5 && r.Y + r.H <= vh + 1.5, $"clips: {r}");
            // The picture should use the limiting dimension fully (no shrink, no stretch: aspect preserved).
            Assert.True(Math.Abs(r.W / r.H - active.W * par / active.H) < 1e-3);
            Assert.True(r.W >= vw - 1.5 || r.H >= vh - 1.5, $"not fitted: {r}");
        }
    }

    [Fact]
    public void Geometry_hysteresis_prevents_flicker_while_the_viewport_is_resized()
    {
        var scope = new AutoCropRect(0, 138, 1920, 804);
        bool applied = false;
        int toggles = 0;
        // Drag the window width back and forth across the threshold (viewport aspect 16:9 -> ultrawide).
        for (int cycle = 0; cycle < 3; cycle++)
            foreach (var width in Enumerable.Range(0, 400).Select(i => cycle % 2 == 0 ? 1600 + i * 5 : 3600 - i * 5))
            {
                bool next = AutoCropGeometry.Beneficial(1920, 1080, 1, scope, width, 1000, applied);
                if (next != applied) toggles++;
                applied = next;
            }
        Assert.InRange(toggles, 1, 4); // at most one toggle per crossing, none while jittering through hysteresis
        Record("geometry.resize_toggles_for_3_crossings", toggles);
    }

    // ───────── detector: per-frame ground truth ─────────

    [Fact]
    public void Nested_bars_rescan_columns_after_the_top_boundary_changes()
    {
        const int width = 640, height = 360;
        var picture = new AutoCropRect(64, 40, 512, 280);
        var pixels = AutoCropTestScenes.Render(width, height, picture, SceneKind.Bright, 7, limited: false);
        // Corner interference hides the top edge on the first pass. The left
        // margin can only be measured fully after those rows are excluded.
        Array.Fill(pixels, (byte)48, 24, 16);
        for (int y = 1; y <= 7; y++) pixels[y * width + 55] = 80;
        var observed = AutoCropDetector.Analyze(Frame(pixels, width, height, limited: false));
        Assert.Equal(AutoCropKind.Bars, observed.Kind);
        // Keep the detector's chroma-aligned safety margin on all sides.
        Assert.Equal(new AutoCropRect(62, 38, 516, 284), observed.Active);
    }

    public static IEnumerable<object[]> Layouts() => new[]
    {
        new object[] { "letterbox-2.39", 0, 138, 1920, 804 },
        new object[] { "letterbox-asymmetric", 0, 118, 1920, 808 },       // 118 / 154 bars
        new object[] { "pillarbox-4x3", 240, 0, 1440, 1080 },
        new object[] { "pillarbox-asymmetric", 200, 0, 1440, 1080 },     // 200 / 280 bars
        new object[] { "nested", 240, 130, 1440, 820 },
    };

    [Theory, MemberData(nameof(Layouts))]
    public void Detector_finds_bars_in_limited_and_full_range_without_clipping(string name, int x, int y, int w, int h)
    {
        var truth = new AutoCropRect(x, y, w, h);
        foreach (bool limited in new[] { true, false })
            foreach (var noise in new[] { 0d, 3d })
            {
                var f = Frame(AutoCropTestScenes.Render(1920, 1080, truth, SceneKind.Bright, 7, limited, noise), 1920, 1080, limited);
                var o = AutoCropDetector.Analyze(f);
                Assert.True(o.Kind == AutoCropKind.Bars, $"{name} limited={limited} noise={noise}: {o}");
                Assert.True(o.Active.Contains(truth), $"{name}: clipped {o.Active} vs {truth}");
                Assert.True(Math.Abs(o.Active.X - truth.X) <= 4 && Math.Abs(o.Active.Y - truth.Y) <= 4 &&
                            Math.Abs(o.Active.Right - truth.Right) <= 4 && Math.Abs(o.Active.Bottom - truth.Bottom) <= 4, $"{name}: {o.Active} vs {truth}");
                Assert.Equal(0, LostPixels(f, o.Active));
            }
    }

    [Fact]
    public async Task Detector_survives_x264_compression_at_8_and_10_bit()
    {
        var results = new List<string>();
        foreach (bool ten in new[] { false, true })
            foreach (var (name, x, y, w, h) in new[] { ("letterbox", 0, 66, 960, 408), ("pillar", 120, 0, 720, 540), ("nested", 120, 64, 720, 412) })
            {
                var truth = new AutoCropRect(x, y, w, h);
                var src = Enumerable.Range(0, 6).Select(i => AutoCropTestScenes.Render(960, 540, truth, SceneKind.Bright, 20 + i)).ToList();
                var decoded = await AutoCropTestScenes.X264RoundTrip(Path.Combine(media.Dir, "ac"), $"{name}-{(ten ? 10 : 8)}", src, 960, 540, ten);
                Assert.Equal(6, decoded.Count);
                foreach (var plane in decoded)
                {
                    var f = ten ? new AutoCropFrame(plane, 960, 540, 1920, 2, 10, false) : new AutoCropFrame(plane, 960, 540, 960, 1, 8, false);
                    var o = AutoCropDetector.Analyze(f);
                    Assert.True(o.Kind == AutoCropKind.Bars, $"{name} {(ten ? 10 : 8)}-bit: {o}");
                    Assert.True(o.Active.Contains(truth) , $"clipped {o.Active} vs {truth}");
                    Assert.True(o.Active.Near(truth, 6), $"loose {o.Active} vs {truth}");
                    Assert.Equal(0, LostPixels(f, o.Active));
                }
                results.Add($"{name}/{(ten ? 10 : 8)}bit ok");
            }
        Record("detector.x264_matrix", results);
    }

    [Fact]
    public async Task Dark_holdout_never_becomes_a_bar_in_synthetic_and_x264_scenes()
    {
        var full = new AutoCropRect(0, 0, 960, 540);
        int scenes = 0, falsePositives = 0, ambiguous = 0;
        var frames = new List<byte[]>();
        foreach (var kind in new[] { SceneKind.Dark, SceneKind.DarkVignette, SceneKind.Spotlight })
            for (int seed = 0; seed < 40; seed++)
                frames.Add(AutoCropTestScenes.Render(960, 540, full, kind, 100 + seed, seed % 2 == 0));
        var coded = await AutoCropTestScenes.X264RoundTrip(Path.Combine(media.Dir, "ac"), "dark", frames, 960, 540, false, crf: 28);
        for (int i = 0; i < frames.Count; i++)
            foreach (var plane in new[] { frames[i], coded[i] })
            {
                bool limited = i % 2 == 0 || plane == coded[i];
                var o = AutoCropDetector.Analyze(new AutoCropFrame(plane, 960, 540, 960, 1, 8, !limited));
                scenes++;
                if (o.Kind == AutoCropKind.Bars) falsePositives++;
                if (o.Kind == AutoCropKind.Ambiguous) ambiguous++;
            }
        output.WriteLine($"dark holdout: {scenes} frames, {falsePositives} bar false positives, {ambiguous} ambiguous");
        Record("detector.dark_holdout", new { frames = scenes, falsePositives, ambiguous });
        Assert.Equal(0, falsePositives);
    }

    [Fact]
    public void Dark_picture_inside_true_letterbox_is_never_over_cropped()
    {
        // Dark scenes inside real bars may stay ambiguous (a miss), but if bars are claimed no picture may be lost.
        var truth = new AutoCropRect(0, 138, 1920, 804);
        int bars = 0, misses = 0;
        foreach (var kind in new[] { SceneKind.Dark, SceneKind.DarkVignette })
            for (int seed = 0; seed < 20; seed++)
            {
                var f = Frame(AutoCropTestScenes.Render(1920, 1080, truth, kind, 300 + seed), 1920, 1080);
                var o = AutoCropDetector.Analyze(f);
                if (o.Kind == AutoCropKind.Bars) { bars++; Assert.True(o.Active.Contains(truth), $"{kind}/{seed} clipped {o.Active}"); Assert.Equal(0, LostPixels(f, o.Active)); }
                else misses++;
            }
        output.WriteLine($"dark-in-letterbox: {bars} detected, {misses} held (false negatives)");
        Record("detector.dark_in_letterbox", new { detected = bars, heldFalseNegatives = misses });
    }

    [Fact]
    public void Raised_noisy_mattes_are_still_bars_but_a_spotlight_in_a_dark_room_is_not()
    {
        var truth = new AutoCropRect(0, 138, 1920, 804);
        foreach (int lift in new[] { 4, 8, 12 })
        {
            var f = Frame(AutoCropTestScenes.Render(1920, 1080, truth, SceneKind.Bright, 11, true, 2, lift), 1920, 1080);
            var o = AutoCropDetector.Analyze(f);
            Assert.True(o.Kind == AutoCropKind.Bars && o.Active.Contains(truth), $"lift {lift}: {o}");
        }
        var full = new AutoCropRect(0, 0, 1920, 1080);
        for (int seed = 0; seed < 10; seed++)
            Assert.NotEqual(AutoCropKind.Bars, AutoCropDetector.Analyze(Frame(AutoCropTestScenes.Render(1920, 1080, full, SceneKind.Spotlight, 500 + seed), 1920, 1080)).Kind);
    }

    [Fact]
    public void Night_sky_with_genuinely_black_top_is_not_cropped_as_a_single_bar()
    {
        var full = new AutoCropRect(0, 0, 1920, 1080);
        for (int seed = 0; seed < 10; seed++)
        {
            var o = AutoCropDetector.Analyze(Frame(AutoCropTestScenes.Render(1920, 1080, full, SceneKind.NightSky, 400 + seed), 1920, 1080));
            Assert.NotEqual(AutoCropKind.Bars, o.Kind);
        }
    }

    [Fact]
    public void Single_sided_or_tiny_bars_are_not_cropped()
    {
        foreach (var picture in new[] { new AutoCropRect(0, 160, 1920, 920), new AutoCropRect(0, 0, 1920, 920), new AutoCropRect(180, 0, 1740, 1080), new AutoCropRect(0, 4, 1920, 1072) })
        {
            var o = AutoCropDetector.Analyze(Frame(AutoCropTestScenes.Render(1920, 1080, picture, SceneKind.Bright, 9), 1920, 1080));
            Assert.NotEqual(AutoCropKind.Bars, o.Kind);
        }
    }

    [Fact]
    public void Black_fade_and_flat_frames_are_blank_not_bars()
    {
        var black = new byte[1920 * 1080]; Array.Fill(black, (byte)16);
        Assert.Equal(AutoCropKind.Blank, AutoCropDetector.Analyze(Frame(black, 1920, 1080)).Kind);
        var dim = AutoCropTestScenes.Render(1920, 1080, new(0, 138, 1920, 804), SceneKind.Dark, 5);
        Assert.NotEqual(AutoCropKind.NoBars, AutoCropDetector.Analyze(Frame(dim, 1920, 1080)).Kind); // letterboxed dim picture is not "full frame"
    }

    [Fact]
    public void Detector_cost_is_bounded_on_1080p()
    {
        var f = Frame(AutoCropTestScenes.Render(1920, 1080, new(0, 138, 1920, 804), SceneKind.Bright, 3), 1920, 1080);
        AutoCropDetector.Analyze(f, new AutoCropRect(0, 138, 1920, 804));
        var sw = Stopwatch.StartNew();
        const int n = 40;
        for (int i = 0; i < n; i++) AutoCropDetector.Analyze(f, new AutoCropRect(0, 138, 1920, 804));
        double ms = sw.Elapsed.TotalMilliseconds / n;
        output.WriteLine($"Analyze 1080p letterbox: {ms:F2} ms/frame");
        Record("detector.analyze_ms_1080p", Math.Round(ms, 2));
        Assert.True(ms < 25, $"{ms} ms");
    }

    // ───────── tracker: temporal behaviour ─────────

    private static AutoCropObservation Look(AutoCropRect truth, SceneKind kind, int seed, AutoCropRect? applied, int w = 1920, int h = 1080) =>
        AutoCropDetector.Analyze(Frame(AutoCropTestScenes.Render(w, h, truth, kind, seed), w, h), applied);

    [Fact]
    public void Tracker_confirms_slowly_and_reveals_at_once()
    {
        var scope = new AutoCropRect(0, 138, 1920, 804);
        var fullFrame = new AutoCropRect(0, 0, 1920, 1080);
        var t = new AutoCropTracker();
        double now = 0; int samples = 0; double? confirmedAt = null;
        while (confirmedAt == null && samples < 20)
        {
            t.Observe(Look(scope, SceneKind.Bright, samples, t.Confirmed), now);
            samples++; now += .5;
            if (t.Confirmed != null) confirmedAt = now - .5;
        }
        Assert.NotNull(confirmedAt);
        Assert.InRange(confirmedAt!.Value, AutoCropTracker.MinSpan, 2.5);
        Assert.True(t.Confirmed!.Value.Contains(scope));
        output.WriteLine($"acquire latency {confirmedAt:F1}s over {samples} samples");

        // Scene cut to full-frame picture: the very next observation must release the crop.
        t.Observe(Look(fullFrame, SceneKind.Bright, 99, t.Confirmed), now);
        Assert.Null(t.Confirmed);

        // Re-acquire after a known rectangle (one recent reveal adds a short flicker backoff), then a seek must drop it immediately.
        for (int i = 0; i < 8; i++) { t.Observe(Look(scope, SceneKind.Bright, 50 + i, t.Confirmed), now); now += .25; }
        Assert.NotNull(t.Confirmed);
        Assert.True(t.Seek());
        Assert.Null(t.Confirmed);
        Record("tracker.acquire_latency_s", confirmedAt!.Value);
    }

    [Fact]
    public void Tracker_holds_through_fades_dark_frames_and_subtitles_but_reveals_real_picture()
    {
        var scope = new AutoCropRect(0, 138, 1920, 804);
        var t = new AutoCropTracker();
        double now = 0;
        for (int i = 0; i < 6; i++) { t.Observe(Look(scope, SceneKind.Bright, i, t.Confirmed), now); now += .5; }
        var held = t.Confirmed;
        Assert.NotNull(held);

        // Black frame and a dark textured scene inside the same bars: no change either way.
        var black = new byte[1920 * 1080]; Array.Fill(black, (byte)16);
        t.Observe(AutoCropDetector.Analyze(Frame(black, 1920, 1080), t.Confirmed), now); now += .5;
        Assert.Equal(held, t.Confirmed);
        for (int i = 0; i < 3; i++) { t.Observe(Look(scope, SceneKind.Dark, 60 + i, t.Confirmed), now); now += .5; } // inside HoldMax
        Assert.Equal(held, t.Confirmed);

        // Burned-in subtitle in the lower bar (~16 % ink coverage per text row).
        var plane = AutoCropTestScenes.Render(1920, 1080, scope, SceneKind.Bright, 77);
        var rnd = new Random(5);
        for (int y = 960; y < 1000; y++)
            for (int x = 400; x < 1520; x++) if (rnd.NextDouble() < .16) plane[y * 1920 + x] = 220;
        for (int i = 0; i < 6; i++) { t.Observe(AutoCropDetector.Analyze(Frame(plane, 1920, 1080), t.Confirmed), now); now += .5; }
        Assert.Equal(held, t.Confirmed);

        // Real picture arriving in the bars (letterbox -> full frame): reveal in one observation.
        t.Observe(Look(new(0, 0, 1920, 1080), SceneKind.Bright, 88, t.Confirmed), now);
        Assert.Null(t.Confirmed);
    }

    [Fact]
    public void Tracker_releases_the_crop_when_unusable_frames_persist()
    {
        // A dark picture that replaces the letterboxed one must not stay clipped: ambiguity favours the full frame.
        var scope = new AutoCropRect(0, 138, 1920, 804);
        var t = new AutoCropTracker();
        double now = 0;
        for (int i = 0; i < 6; i++) { t.Observe(Look(scope, SceneKind.Bright, i, t.Confirmed), now); now += .5; }
        Assert.NotNull(t.Confirmed);
        var dark = new AutoCropRect(0, 0, 1920, 1080);
        double? releasedAfter = null, startedAt = now;
        for (int i = 0; i < 12 && releasedAfter == null; i++)
        {
            t.Observe(Look(dark, SceneKind.Dark, 200 + i, t.Confirmed), now); now += .5;
            if (t.Confirmed == null) releasedAfter = now - startedAt;
        }
        Assert.NotNull(releasedAfter);
        Assert.InRange(releasedAfter!.Value, 0, AutoCropTracker.HoldMax + 1.0);
        Record("tracker.dark_cut_release_s", releasedAfter.Value);
    }

    [Fact]
    public void Tracker_alternating_aspect_ratios_never_hide_picture()
    {
        // 2.39 scenes alternating with full 16:9 every 1.2 s, sampled at 4 Hz, for 60 s of content.
        var scope = new AutoCropRect(0, 138, 1920, 804);
        var fullFrame = new AutoCropRect(0, 0, 1920, 1080);
        var t = new AutoCropTracker();
        int hiddenFrames = 0, frames = 0, croppedFrames = 0, changes = 0, exposedSamples = 0; long lostPixels = 0, exposedPixels = 0;
        for (int i = 0; i < 240; i++)
        {
            double now = i * .25;
            bool scene = (int)(now / 1.2) % 2 == 0;
            var truth = scene ? scope : fullFrame;
            var f = Frame(AutoCropTestScenes.Render(1920, 1080, truth, SceneKind.Bright, i), 1920, 1080);
            // The crop in force when this frame is first presented is the one confirmed before it was sampled:
            // that exposure is the sampling-limited reveal latency (one sample interval per cut).
            if (t.Confirmed is { } before && LostPixels(f, before) is > 0 and var exposed) { exposedSamples++; exposedPixels += exposed; }
            if (t.Observe(AutoCropDetector.Analyze(f, t.Confirmed), now)) changes++;
            frames++;
            // After the observation the crop is verified against this frame: it must never hide lit picture.
            if (t.Confirmed is { } c) { croppedFrames++; int lost = LostPixels(f, c); if (lost > 0) { hiddenFrames++; lostPixels += lost; } }
        }
        output.WriteLine($"alternating: {frames} samples, cropped {croppedFrames}, changes {changes}, hidden-after-observe {hiddenFrames}, exposed-before-observe {exposedSamples} ({exposedPixels} px)");
        Record("tracker.alternating_60s", new { frames, croppedFrames, changes, hiddenFrames, lostPixels, exposedSamples, exposedPixels });
        Assert.Equal(0, hiddenFrames);
    }
}

/// <summary>
/// Read-only comparison against the owner's donor VLC AutoCrop holdout clips (generated, no private media). Opt-in:
/// set MUNINN_AUTOCROP_DONOR to the donor "dark-independent-holdout" directory. Ground truth comes from the donor's
/// own generator: 960x540 frames, matte rows 0-67 and 472-539, picture dims through black around t=4 s, and the
/// vignette clip becomes a bar-free full frame at t=4 s. Nothing is written to the donor tree.
/// </summary>
public sealed class AutoCropDonorComparisonTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Donor_holdout_clips_with_known_ground_truth()
    {
        if (Environment.GetEnvironmentVariable("MUNINN_AUTOCROP_DONOR") is not { Length: > 0 } dir || !Directory.Exists(dir)) { output.WriteLine("skipped: no donor directory"); return; }
        var results = new Dictionary<string, object>();
        var bars = new AutoCropRect(0, 68, 960, 404);
        foreach (var name in new[] { "raised-clean-bars-fade", "raised-noisy-bars-fade", "cropped-dark-cut-strong-vignette" })
        {
            string file = Path.Combine(dir, name + ".mp4");
            if (!File.Exists(file)) { output.WriteLine("missing " + name); continue; }
            var psi = new System.Diagnostics.ProcessStartInfo(Deps.FFmpeg!, ["-hide_banner", "-nostdin", "-v", "error", "-i", file, "-vf", "fps=4", "-f", "rawvideo", "-pix_fmt", "yuv420p", "-"])
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            using var p = System.Diagnostics.Process.Start(psi)!;
            using var ms = new MemoryStream(); await p.StandardOutput.BaseStream.CopyToAsync(ms); await p.WaitForExitAsync();
            var all = ms.ToArray(); int fb = 960 * 540 * 3 / 2, n = all.Length / fb;
            var tracker = new AutoCropTracker();
            int cropWrongFrames = 0, cropFrames = 0, barsKinds = 0, ambiguous = 0, blank = 0, noBars = 0, firstCropFrame = -1, releaseAfterCut = -1;
            for (int i = 0; i < n; i++)
            {
                double t = i / 4.0;
                bool truthFull = name.EndsWith("vignette") && t >= 4;
                var f = new AutoCropFrame(all.AsSpan(i * fb, 960 * 540).ToArray(), 960, 540, 960, 1, 8, false);
                var o = AutoCropDetector.Analyze(f, tracker.Confirmed);
                tracker.Observe(o, t);
                switch (o.Kind) { case AutoCropKind.Bars: barsKinds++; break; case AutoCropKind.Ambiguous: ambiguous++; break; case AutoCropKind.Blank: blank++; break; default: noBars++; break; }
                if (tracker.Confirmed is { } c)
                {
                    cropFrames++; if (firstCropFrame < 0) firstCropFrame = i;
                    // Wrong = crop in force when the truth is a full frame, or a crop that hides any matte-free row.
                    if (truthFull || !c.Contains(bars)) cropWrongFrames++;
                }
                else if (truthFull && releaseAfterCut < 0 && i >= 16) releaseAfterCut = i;
            }
            output.WriteLine($"{name}: {n} samples@4Hz; kinds bars {barsKinds} ambiguous {ambiguous} blank {blank} nobars {noBars}; cropped {cropFrames}; wrong-crop samples {cropWrongFrames}; first crop at {(firstCropFrame < 0 ? "-" : (firstCropFrame / 4.0).ToString("F2"))}s; released after cut at {(releaseAfterCut < 0 ? "n/a" : (releaseAfterCut / 4.0).ToString("F2"))}s");
            results[name] = new { samples = n, bars = barsKinds, ambiguous, blank, noBars, cropped = cropFrames, wrongCropSamples = cropWrongFrames, firstCropSeconds = firstCropFrame / 4.0, releaseAfterCutSeconds = releaseAfterCut / 4.0 };
            // The vignette clip cuts from letterbox to a dark bar-free frame: the crop may linger at most the bounded hold.
            Assert.True(cropWrongFrames <= (name.EndsWith("vignette") ? (int)(AutoCropTracker.HoldMax * 4) : 0), $"{name}: {cropWrongFrames} wrong-crop samples");
        }
        if (Environment.GetEnvironmentVariable("MUNINN_AUTOCROP_EVIDENCE") is { Length: > 0 } ev)
            File.WriteAllText(Path.ChangeExtension(ev, ".donor.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
    }
}
