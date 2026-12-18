using System.Text.Json;
using QuickClip.Mpv;
using Xunit.Abstractions;

namespace QuickClip.Tests;

/// <summary>
/// Overlay policy (owner decision 2026-12-15): by default sparse, localized overlays baked into verified bars (voice/chat
/// overlay column, logo, notification, burned-in text) neither prevent nor undo the crop; with "preserve overlays" every
/// such pixel stays inside the crop (or nothing is cropped). Ground truth is exact: synthetic picture, bars and overlay
/// rectangles. Overlays are pixels only; these tests make no semantic claim and do not prove universal behaviour.
/// </summary>
[Collection("media")]
public sealed class AutoCropOverlayTests(MediaFixture media, ITestOutputHelper output)
{
    private const int W = 1920, H = 1080, Ink = 200;
    private static readonly AutoCropRect Pillar = new(240, 0, 1440, 1080), Letter = new(0, 138, 1920, 804);

    private static void Record(string key, object value)
    {
        if (Environment.GetEnvironmentVariable("MUNINN_AUTOCROP_EVIDENCE") is not { Length: > 0 } path) return;
        lock (typeof(AutoCropOverlayTests))
        {
            var file = Path.ChangeExtension(path, ".overlay.json");
            var all = File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(file)) ?? new() : new();
            all[key] = value;
            File.WriteAllText(file, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private static AutoCropFrame Frame(byte[] y) => new(y, W, H, W, 1, 8, false);

    /// <summary>Voice/chat-overlay-like column: n round avatars with a name pill beside each. Returns its bounding box.</summary>
    internal static AutoCropRect VoiceColumn(byte[] y, int w, int x, int top, int n, int r = 16, int pill = 120, int level = Ink)
    {
        int rowH = 2 * r + 12, right = x, bottom = top;
        for (int i = 0; i < n; i++)
        {
            int cy = top + r + i * rowH, cx = x + r;
            for (int j = cy - r; j <= cy + r; j++)
                for (int k = cx - r; k <= cx + r; k++)
                    if ((j - cy) * (j - cy) + (k - cx) * (k - cx) <= r * r) y[j * w + k] = (byte)level;
            for (int j = cy - 6; j <= cy + 6; j++)
                for (int k = x + 2 * r + 8; k < x + 2 * r + 8 + pill; k++) y[j * w + k] = (byte)(level - 40);
            right = Math.Max(right, x + 2 * r + 8 + pill); bottom = cy + r + 1;
        }
        return new(x, top, right - x, bottom - top);
    }

    internal static AutoCropRect Box(byte[] y, int w, AutoCropRect r, int level = Ink)
    {
        for (int j = r.Y; j < r.Bottom; j++) for (int i = r.X; i < r.Right; i++) y[j * w + i] = (byte)level;
        return r;
    }

    /// <summary>Burned-in-text-like rows: ~16 % ink scattered over a centred stretch.</summary>
    internal static AutoCropRect Text(byte[] y, int w, AutoCropRect r, int seed)
    {
        var rnd = new Random(seed);
        for (int j = r.Y; j < r.Bottom; j++) for (int i = r.X; i < r.Right; i++) if (rnd.NextDouble() < .16) y[j * w + i] = 220;
        return r;
    }

    private static int Lost(AutoCropFrame f, AutoCropRect crop, AutoCropRect region)
    {
        int lost = 0;
        for (int y = region.Y; y < region.Bottom; y++)
            for (int x = region.X; x < region.Right; x++)
                if ((x < crop.X || x >= crop.Right || y < crop.Y || y >= crop.Bottom) && f.Level(x, y) > AutoCropDetector.ContentLevel) lost++;
        return lost;
    }

    public static IEnumerable<object[]> Placements() => new[]
    {
        new object[] { "left-voice-column", "pillar", "left" },
        new object[] { "right-voice-column", "pillar", "right" },
        new object[] { "left-large-column", "pillar", "left-large" },     // >30 % of each column lit: "dense" by the old rule
        new object[] { "top-logo", "letter", "top" },
        new object[] { "bottom-burned-text", "letter", "bottom" },
        new object[] { "left-near-boundary", "pillar", "near" },          // touches the picture edge
        new object[] { "corner-notification", "pillar", "corner" },       // touches the frame edge
    };

    private static (byte[] Plane, AutoCropRect Picture, AutoCropRect Overlay) Scene(string layout, string where, SceneKind kind, int seed, double noise = 0)
    {
        var picture = layout == "pillar" ? Pillar : Letter;
        var y = AutoCropTestScenes.Render(W, H, picture, kind, seed, true, noise);
        var o = where switch
        {
            "left" => VoiceColumn(y, W, 12, 40, 5),
            "right" => VoiceColumn(y, W, W - 240 + 30, 60, 4, pill: 150),
            "left-large" => VoiceColumn(y, W, 12, 30, 9, r: 20),
            "top" => Box(y, W, new(60, 30, 260, 60)),
            "bottom" => Text(y, W, new(400, 960, 1120, 40), seed),
            "near" => VoiceColumn(y, W, 240 - 2 * 16 - 8 - 120, 300, 4),
            _ => Box(y, W, new(0, 0, 200, 70)),
        };
        return (y, picture, o);
    }

    [Theory, MemberData(nameof(Placements))]
    public void Default_ignores_sparse_overlays_in_verified_bars_and_preserve_keeps_every_overlay_pixel(string name, string layout, string where)
    {
        foreach (var noise in new[] { 0d, 2d })
        {
            var (plane, picture, overlay) = Scene(layout, where, SceneKind.Bright, 31, noise);
            var f = Frame(plane);

            var off = AutoCropDetector.Analyze(f);
            Assert.True(off.Kind == AutoCropKind.Bars, $"{name} noise={noise} default: {off}");
            Assert.True(off.Active.Contains(picture) && off.Active.Near(picture, 4), $"{name} default crop {off.Active} vs picture {picture}");
            Assert.Equal(0, Lost(f, off.Active, picture));

            var on = AutoCropDetector.Analyze(f, null, preserveOverlays: true);
            // Preserve: either a crop that contains the picture and every overlay pixel, or no crop at all.
            if (on.Kind == AutoCropKind.Bars)
            {
                Assert.True(on.Active.Contains(picture), $"{name} preserve clipped picture {on.Active}");
                Assert.Equal(0, Lost(f, on.Active, overlay));
            }
            output.WriteLine($"{name} noise={noise}: default {off.Active}, preserve {on.Kind} {on.Active}");
            Record($"overlay.{name}.noise{noise}", new { defaultCrop = off.Active.ToString(), preserve = on.Kind.ToString(), preserveCrop = on.Active.ToString() });
        }
    }

    [Fact]
    public void Look_alike_detail_and_unverifiable_bars_are_never_cropped()
    {
        var full = new AutoCropRect(0, 0, W, H);
        int frames = 0, bars = 0;
        for (int seed = 0; seed < 12; seed++)
            foreach (var kind in new[] { SceneKind.Dark, SceneKind.DarkVignette, SceneKind.Spotlight, SceneKind.NightSky })
                foreach (bool preserve in new[] { false, true })
                {
                    // Full-frame dark picture with HUD-like panels or lamps hugging both side edges (mirror-symmetric on purpose).
                    var y = AutoCropTestScenes.Render(W, H, full, kind, 700 + seed);
                    var rnd = new Random(seed);
                    int top = 60 + rnd.Next(500), width = 60 + rnd.Next(120);
                    Box(y, W, new(14, top, width, 40 + rnd.Next(80)), 120 + rnd.Next(120));
                    Box(y, W, new(W - 14 - width, top, width, 40 + rnd.Next(80)), 120 + rnd.Next(120));
                    VoiceColumn(y, W, 20, 700, 3);
                    frames++;
                    if (AutoCropDetector.Analyze(Frame(y), null, preserve).Kind == AutoCropKind.Bars) bars++;
                }
        // Asymmetric bars bridged across an overlay are not trusted.
        var asym = AutoCropTestScenes.Render(W, H, new(200, 0, 1440, 1080), SceneKind.Bright, 3);
        VoiceColumn(asym, W, 12, 40, 5);
        Assert.NotEqual(AutoCropKind.Bars, AutoCropDetector.Analyze(Frame(asym)).Kind);
        // Bright full-frame picture with a HUD in its own edge: picture edges, nothing to remove.
        var hud = AutoCropTestScenes.Render(W, H, full, SceneKind.Bright, 4);
        VoiceColumn(hud, W, 12, 40, 5);
        Assert.NotEqual(AutoCropKind.Bars, AutoCropDetector.Analyze(Frame(hud)).Kind);
        output.WriteLine($"look-alike holdout: {frames} frames, {bars} cropped");
        Record("overlay.lookalike_holdout", new { frames, falsePositives = bars });
        Assert.Equal(0, bars);
    }

    [Fact]
    public async Task Dark_holdout_with_edge_overlays_stays_uncropped_after_x264()
    {
        var full = new AutoCropRect(0, 0, 960, 540);
        var frames = new List<byte[]>();
        foreach (var kind in new[] { SceneKind.Dark, SceneKind.DarkVignette, SceneKind.Spotlight })
            for (int seed = 0; seed < 30; seed++)
            {
                var y = AutoCropTestScenes.Render(960, 540, full, kind, 900 + seed);
                var rnd = new Random(seed);
                VoiceColumn(y, 960, 6 + rnd.Next(20), 20 + rnd.Next(200), 3, r: 10, pill: 60);
                if (seed % 2 == 0) VoiceColumn(y, 960, 960 - 6 - 100 - rnd.Next(20), 20 + rnd.Next(200), 3, r: 10, pill: 60);
                frames.Add(y);
            }
        var coded = await AutoCropTestScenes.X264RoundTrip(Path.Combine(media.Dir, "aco"), "dark-overlay", frames, 960, 540, false, crf: 28);
        int n = 0, bars = 0;
        foreach (var plane in frames.Concat(coded))
            foreach (bool preserve in new[] { false, true })
            {
                n++;
                if (AutoCropDetector.Analyze(new AutoCropFrame(plane, 960, 540, 960, 1, 8, false), null, preserve).Kind == AutoCropKind.Bars) bars++;
            }
        output.WriteLine($"dark+overlay holdout: {n} analyses, {bars} cropped");
        Record("overlay.dark_holdout", new { analyses = n, falsePositives = bars });
        Assert.Equal(0, bars);
    }

    [Fact]
    public void Dark_game_with_overlay_in_true_pillarbox_never_loses_picture_or_preserved_overlay()
    {
        int detected = 0, total = 0;
        foreach (var kind in new[] { SceneKind.Dark, SceneKind.DarkVignette })
            for (int seed = 0; seed < 15; seed++)
                foreach (bool preserve in new[] { false, true })
                {
                    var (plane, picture, overlay) = Scene("pillar", "left", kind, 40 + seed);
                    var f = Frame(plane);
                    var o = AutoCropDetector.Analyze(f, null, preserve);
                    total++;
                    if (o.Kind != AutoCropKind.Bars) continue;
                    detected++;
                    Assert.True(o.Active.Contains(picture), $"{kind}/{seed} clipped {o.Active}");
                    Assert.Equal(0, Lost(f, o.Active, picture));
                    if (preserve) Assert.Equal(0, Lost(f, o.Active, overlay));
                }
        output.WriteLine($"dark game + overlay in pillarbox: {detected}/{total} cropped, rest held (false negatives)");
        Record("overlay.dark_in_pillarbox", new { detected, total });
    }

    private static AutoCropObservation Look(byte[] y, AutoCropTracker t, bool preserve) => AutoCropDetector.Analyze(Frame(y), t.Confirmed, preserve);

    [Fact]
    public void Transient_overlay_neither_undoes_the_default_crop_nor_stays_hidden_when_preserved()
    {
        var clean = AutoCropTestScenes.Render(W, H, Pillar, SceneKind.Bright, 5);
        var with = (byte[])clean.Clone();
        var overlay = VoiceColumn(with, W, 12, 40, 9, r: 20); // large: the old density rule alone would have revealed
        foreach (bool preserve in new[] { false, true })
        {
            var t = new AutoCropTracker();
            double now = 0;
            for (int i = 0; i < 4; i++) { t.Observe(Look(clean, t, preserve), now); now += .5; }
            var held = t.Confirmed;
            Assert.True(held is { } h && h.Contains(Pillar), $"preserve={preserve} acquire {held}");

            // The overlay appears for 3 s.
            int changes = 0;
            for (int i = 0; i < 6; i++)
            {
                var o = Look(with, t, preserve);
                if (t.Observe(o, now)) changes++;
                now += .5;
                if (!preserve) Assert.Equal(held, t.Confirmed); // default: never reveals or flickers
                else Assert.True(t.Confirmed is null || Lost(Frame(with), t.Confirmed.Value, overlay) == 0, $"overlay hidden at sample {i}: {t.Confirmed}");
                if (preserve && i == 0) Assert.True(t.Confirmed is { } c && c.Contains(held!.Value), "preserve widens at once");
            }
            Assert.Equal(preserve ? 1 : 0, changes);

            // It goes away: the default keeps its crop; preserve re-confirms the tighter crop (not instantly).
            for (int i = 0; i < 6; i++) { t.Observe(Look(clean, t, preserve), now); now += .5; }
            Assert.Equal(held, t.Confirmed);
            Record($"overlay.transient.preserve_{preserve}", new { viewChanges = changes });
        }
    }

    [Fact]
    public void Policy_toggle_takes_effect_on_the_next_samples_and_real_picture_still_wins()
    {
        var with = AutoCropTestScenes.Render(W, H, Pillar, SceneKind.Bright, 6);
        var overlay = VoiceColumn(with, W, 12, 40, 5);
        var t = new AutoCropTracker();
        double now = 0;
        for (int i = 0; i < 4; i++) { t.Observe(Look(with, t, false), now); now += .5; }
        var tight = t.Confirmed!.Value;
        Assert.True(tight.Near(Pillar, 4));
        // Turn preserve on: the next sample widens to keep the overlay.
        t.Observe(Look(with, t, true), now); now += .5;
        Assert.True(t.Confirmed is { } wide && wide.Contains(overlay) && wide.Contains(tight), $"{t.Confirmed}");
        // Turn it off again: back to the tight crop after normal confirmation, never hiding picture.
        for (int i = 0; i < 6; i++) { t.Observe(Look(with, t, false), now); now += .5; }
        Assert.Equal(tight, t.Confirmed);
        // Real full-frame picture (with the same overlay drawn on it) reveals immediately under both policies.
        foreach (bool preserve in new[] { false, true })
        {
            var tt = new AutoCropTracker(); double n2 = 0;
            for (int i = 0; i < 4; i++) { tt.Observe(Look(with, tt, preserve), n2); n2 += .5; }
            var full = AutoCropTestScenes.Render(W, H, new(0, 0, W, H), SceneKind.Bright, 7);
            VoiceColumn(full, W, 12, 40, 5);
            tt.Observe(Look(full, tt, preserve), n2);
            Assert.Null(tt.Confirmed);
        }
    }

    [Fact]
    public void Persistent_overlay_acquires_at_normal_latency_under_both_policies()
    {
        var with = AutoCropTestScenes.Render(W, H, Letter, SceneKind.Bright, 8);
        var overlay = Box(with, W, new(60, 30, 260, 60));
        foreach (bool preserve in new[] { false, true })
        {
            var t = new AutoCropTracker(); double now = 0, at = -1;
            for (int i = 0; i < 8 && at < 0; i++) { t.Observe(Look(with, t, preserve), now); if (t.Confirmed != null) at = now; now += .5; }
            Assert.InRange(at, AutoCropTracker.MinSpan, 1.5);
            Assert.True(preserve ? Lost(Frame(with), t.Confirmed!.Value, overlay) == 0 : t.Confirmed!.Value.Near(Letter, 4), $"{preserve}: {t.Confirmed}");
        }
    }
}
