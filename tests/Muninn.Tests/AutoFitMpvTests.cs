using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Muninn.Media;
using Muninn.Mpv;
using Muninn.Web;
using Xunit.Abstractions;
using static Muninn.Mpv.MpvNative;

namespace Muninn.Tests;

/// <summary>
/// Real libmpv: generated letterboxed clips are decoded and rendered by mpv's software render context at the
/// real viewport size, the real PlaybackController samples and drives the view transform, and the rendered
/// pixels (not telemetry) are measured. Playback-only: vf, committed crops and export are never involved.
/// </summary>
[Collection("media")]
public sealed class AutoFitMpvTests(MediaFixture media, ITestOutputHelper output)
{
    [Fact]
    public void Software_sampling_is_limited_to_verified_unrotated_SDR()
    {
        var properties = new Dictionary<string, string>
        {
            ["hwdec-current"] = "d3d11va", ["video-params/hw-pixelformat"] = "nv12",
            ["video-params/gamma"] = "bt.1886", ["video-params/colormatrix"] = "bt.709",
            ["video-params/rotate"] = "0", ["screenshot-sw"] = "no"
        };
        Assert.True(MpvPlayer.UseSoftwareSample(key => properties[key]));
        foreach (var missing in properties.Keys)
            Assert.False(MpvPlayer.UseSoftwareSample(key => key == missing ? null : properties[key]));
        foreach (string transfer in new[] { "pq", "hlg", "linear" })
            Assert.False(MpvPlayer.UseSoftwareSample(key => key == "video-params/gamma" ? transfer : properties[key]));
        Assert.False(MpvPlayer.UseSoftwareSample(key => key == "video-params/rotate" ? "90" : properties[key]));
        Assert.False(MpvPlayer.UseSoftwareSample(key => key == "video-params/hw-pixelformat" ? "p010" : properties[key]));
    }

    private static void Record(string key, object value)
    {
        if (Environment.GetEnvironmentVariable("MUNINN_AUTOCROP_EVIDENCE") is not { Length: > 0 } path) return;
        lock (typeof(AutoFitMpvTests))
        {
            var file = Path.ChangeExtension(path, ".mpv.json");
            var all = File.Exists(file) ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(file)) ?? new() : new();
            all[key] = value;
            File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(all, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private sealed class Geometry : ISurfaceGeometry
    {
        public bool TryMap(PlaybackLayoutRequest layout, out DeviceRect rect) { rect = default; return false; }
    }

    private sealed class Rig : IDisposable
    {
        internal readonly MpvPlayer Mpv;
        internal readonly MpvPlaybackEngine Engine;
        internal readonly NativeSurfaceState Surface = new();
        internal readonly ConcurrentQueue<Action> Queue = new();
        internal readonly PlaybackController Player;
        private readonly IntPtr _ctx;
        private IntPtr _buffer, _raw;
        private int _w, _h;

        internal Rig(string path, PlaybackSource source)
        {
            Mpv = new MpvPlayer(IntPtr.Zero, new Dictionary<string, string>
            {
                ["vo"] = "libmpv", ["hwdec"] = "no", ["force-window"] = "no", ["aid"] = "no", ["ao"] = "null",
                ["keep-open"] = "always", ["osd-level"] = "0", ["mute"] = "yes",
            });
            _ctx = Mpv.CreateSoftwareRenderContext();
            Engine = new MpvPlaybackEngine(Mpv);
            Player = new PlaybackController(() => Engine, (_, _) => Task.FromResult(source), Surface, new Geometry(), Queue.Enqueue);
        }

        internal void Viewport(int w, int h) => Surface.ApplyLayout(new DeviceRect(0, 0, w, h), []);

        internal void Pump() { while (Queue.TryDequeue(out var a)) a(); }

        private readonly Stopwatch _since = Stopwatch.StartNew();
        private double _lastSample = -1;
        /// <summary>Sampler step at roughly the production cadence (the real timer is 450-900 ms); throttled so polling loops stay realistic.</summary>
        internal void Sample()
        {
            if (_lastSample >= 0 && _since.Elapsed.TotalMilliseconds - _lastSample < 250) { Pump(); return; }
            _lastSample = _since.Elapsed.TotalMilliseconds;
            Player.AutoFitSampleOnce(); Pump();
        }

        /// <summary>Presents the next frame at the current viewport (what the render loop does during playback).</summary>
        internal void Tick(int w, int h) { if ((mpv_render_context_update(_ctx) & 1) != 0) Render(w, h); }

        /// <summary>Renders the current frame into a w×h BGR0 buffer exactly as the player would present it.</summary>
        internal byte[] Render(int w, int h)
        {
            if (_w != w || _h != h)
            {
                if (_raw != IntPtr.Zero) Marshal.FreeHGlobal(_raw);
                _raw = Marshal.AllocHGlobal(w * h * 4 + 63); _buffer = new IntPtr((_raw.ToInt64() + 63) & ~63L); _w = w; _h = h;
            }
            var size = Marshal.AllocHGlobal(8); Marshal.WriteInt32(size, w); Marshal.WriteInt32(size, 4, h);
            var stride = Marshal.AllocHGlobal(IntPtr.Size); Marshal.WriteIntPtr(stride, new IntPtr(w * 4));
            var format = Marshal.StringToCoTaskMemUTF8("bgr0");
            var block = Marshal.AllocHGlobal(4); Marshal.WriteInt32(block, 0);
            try
            {
                mpv_render_context_update(_ctx);
                int r = mpv_render_context_render(_ctx, [new(12, block), new(17, size), new(18, format), new(19, stride), new(20, _buffer), default]);
                Assert.True(r >= 0, "render " + r);
                var bytes = new byte[w * h * 4];
                Marshal.Copy(_buffer, bytes, 0, bytes.Length);
                return bytes;
            }
            finally { Marshal.FreeHGlobal(size); Marshal.FreeHGlobal(stride); Marshal.FreeCoTaskMem(format); Marshal.FreeHGlobal(block); }
        }

        /// <summary>Bounding box of lit (picture) pixels in a rendered frame.</summary>
        internal static (int X0, int Y0, int X1, int Y1) Lit(byte[] bgr0, int w, int h, int threshold = 28)
        {
            int x0 = w, y0 = h, x1 = -1, y1 = -1;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int o = (y * w + x) * 4;
                    if ((54 * bgr0[o + 2] + 183 * bgr0[o + 1] + 19 * bgr0[o]) >> 8 <= threshold) continue;
                    if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y;
                }
            return (x0, y0, x1, y1);
        }

        public void Dispose()
        {
            Player.SetAutoFit(false);
            if (_ctx != IntPtr.Zero) mpv_render_context_free(_ctx); // render context must go before the decoder core
            Player.Dispose(); // detaches and disposes the engine (decoder core)
            if (_raw != IntPtr.Zero) Marshal.FreeHGlobal(_raw);
        }
    }

    private async Task<string> Encoded(string name, string lavfi, string vf, string[] encode, int seconds = 4)
    {
        string dir = Path.Combine(media.Dir, "af"); Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name + ".mkv");
        if (!File.Exists(path))
            await MediaFixture.Run(["-f", "lavfi", "-i", lavfi, "-vf", vf, "-t", seconds.ToString(), .. encode, path]);
        return path;
    }

    private async Task<string> Clip(string name, string lavfi, string vf, int seconds = 6)
    {
        string dir = Path.Combine(media.Dir, "af"); Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name + ".mp4");
        if (!File.Exists(path))
            await MediaFixture.Run(["-f", "lavfi", "-i", lavfi, "-vf", vf + ",format=yuv420p", "-t", seconds.ToString(), "-c:v", "libx264", "-crf", "20", "-g", "10", "-color_range", "tv", path]);
        return path;
    }

    private async Task<Rig> Open(string path, int vw, int vh)
    {
        var info = await MediaInfo.ProbeAsync(path, default, localOnly: true);
        var rig = new Rig(path, new PlaybackSource(path, null, null, PlaybackAudioPlan.FromMedia(info)));
        await rig.Player.OpenAsync("af", default);
        await Until(rig, () => rig.Player.State("af").Status == PlaybackStateDto.Ready, 8, "ready");
        rig.Viewport(vw, vh); // OpenAsync clears the surface; the host reports layout afterwards
        rig.Render(vw, vh);
        return rig;
    }

    private static async Task Until(Rig rig, Func<bool> test, double seconds, string label)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed.TotalSeconds < seconds)
        {
            rig.Pump();
            if (test()) return;
            await Task.Delay(15);
        }
        Assert.Fail($"timeout: {label}: autofit={rig.Player.AutoFit} confirmed={rig.Player.AutoFitConfirmed} cost={rig.Player.AutoFitCost}");
    }

    // libmpv publishes video-zoom before its software renderer presents the
    // redraw. On this paused 16:9 fixture the old picture is exactly 1280 wide.
    // Only wait out that stale geometry. Validate the first different picture
    // with the caller's original pixel, aspect and crop checks.
    private async Task<(int X0, int Y0, int X1, int Y1)> PresentAutoFit(Rig rig)
    {
        var elapsed = Stopwatch.StartNew();
        var picture = Rig.Lit(rig.Render(1720, 720), 1720, 720);
        if (picture.X1 - picture.X0 + 1 == 1280)
        {
            await Until(rig, () =>
            {
                picture = Rig.Lit(rig.Render(1720, 720), 1720, 720);
                return picture.X1 - picture.X0 + 1 != 1280;
            }, 1, "software renderer still presents the unzoomed 1280px picture");
            output.WriteLine($"Observed unzoomed frame before redraw at {elapsed.ElapsedMilliseconds} ms");
        }
        Assert.True(rig.Player.AutoFit.Active);
        Assert.True(rig.Mpv.GetDouble("video-zoom") > 0);
        return picture;
    }

    [Fact]
    public async Task Real_player_enlarges_letterboxed_clip_only_where_it_fits_larger_and_never_hides_picture()
    {
        // 640x272 picture in a 640x360 frame (2.35:1 letterbox).
        var path = await Clip("scope", "testsrc2=size=640x272:rate=10", "pad=640:360:0:44:black");
        using var rig = await Open(path, 1720, 720); // ultrawide viewport
        var baseline = Rig.Lit(rig.Render(1720, 720), 1720, 720);
        // Height-limited 16:9 fit: ~1280 wide picture band centred, 2.35 aspect.
        Assert.InRange(baseline.X1 - baseline.X0 + 1, 1270, 1290);

        rig.Player.SetAutoFit(true);
        var started = Stopwatch.StartNew();
        await Until(rig, () => { rig.Sample(); return rig.Player.AutoFit.Active; }, 12, "autofit engages");
        double acquireMs = started.Elapsed.TotalMilliseconds;
        var fitted = await PresentAutoFit(rig);
        int fw = fitted.X1 - fitted.X0 + 1, fh = fitted.Y1 - fitted.Y0 + 1;
        output.WriteLine($"ultrawide baseline lit width {baseline.X1 - baseline.X0 + 1}, auto-fit lit {fw}x{fh} after {acquireMs:F0} ms; cost {rig.Player.AutoFitCost}");
        // Whole picture visible, filling the viewport height, aspect preserved (no stretch, no clip).
        // Picture rows 272 of the 276 kept (1 px safety margin each side, even rounding): fills the 720 px height to within that margin.
        Assert.InRange(fh, 700, 720);
        Assert.InRange(fw / (double)fh, 640 / 272d * .985, 640 / 272d * 1.015);
        Assert.True(fw >= 1650 && fitted.X0 >= 0 && fitted.X1 <= 1719);
        Assert.True(rig.Player.AutoFitConfirmed is { } c && c.W == 640 && c.H is >= 270 and <= 276);
        // The decode graph and committed-edit path are untouched.
        Assert.Equal("", rig.Engine.Get("vf") ?? "");
        Assert.Equal(new(0, 0, 640, 360), rig.Player.VideoOutputRegion());

        // 16:9 window: width limited already, so removing bars would gain nothing: must release.
        rig.Viewport(1280, 720); rig.Player.AutoFitReapply(); rig.Pump();
        Assert.False(rig.Player.AutoFit.Active);
        // Back to ultrawide re-engages without re-detection.
        rig.Viewport(1720, 720); rig.Player.AutoFitReapply(); rig.Pump();
        Assert.True(rig.Player.AutoFit.Active);
        var reapplied = await PresentAutoFit(rig);
        Assert.InRange(reapplied.X1 - fitted.X0 + 1, fw - 3, fw + 3);
        Assert.InRange(reapplied.X1 - reapplied.X0 + 1, fw - 3, fw + 3);
    }

    [Fact]
    public async Task Manual_zoom_wins_and_reset_shows_the_original_frame()
    {
        var path = await Clip("scope", "testsrc2=size=640x272:rate=10", "pad=640:360:0:44:black");
        using var rig = await Open(path, 1720, 720);
        rig.Player.SetAutoFit(true);
        await Until(rig, () => { rig.Sample(); return rig.Player.AutoFit.Active; }, 12, "engage");

        // Manual wheel zoom takes over from the current auto view; auto-fit stands down.
        rig.Player.ZoomAt(860, 360, 120);
        Assert.False(rig.Player.AutoFit.Active);
        Assert.NotEqual(100, rig.Player.ViewportState.Percent);
        // Reset from a manual view returns to the automatic view.
        rig.Player.ResetViewport("af");
        Assert.True(rig.Player.AutoFit.Active);
        // Reset while auto-fit shows the full original frame and keeps it for this clip.
        rig.Player.ResetViewport("af");
        Assert.False(rig.Player.AutoFit.Active);
        Assert.True(rig.Player.AutoFit.Suppressed);
        var original = Rig.Lit(rig.Render(1720, 720), 1720, 720);
        Assert.InRange(original.X1 - original.X0 + 1, 1270, 1290);
        for (int i = 0; i < 6; i++) { await Task.Delay(260); rig.Sample(); }
        Assert.False(rig.Player.AutoFit.Active);
        // Turning the feature off and on clears the suppression.
        rig.Player.SetAutoFit(false); rig.Player.SetAutoFit(true);
        await Until(rig, () => { rig.Sample(); return rig.Player.AutoFit.Active; }, 12, "re-engage");
        rig.Player.SetAutoFit(false);
        Assert.False(rig.Player.AutoFit.Active);
        var off = Rig.Lit(rig.Render(1720, 720), 1720, 720);
        Assert.InRange(off.X1 - off.X0 + 1, 1270, 1290);
    }

    [Fact]
    public async Task First_large_watch_play_waits_off_dispatcher_and_reuses_the_renderer_check()
    {
        var path = await Clip("renderer", "testsrc2=size=640x272:rate=10", "pad=640:360:0:44:black");
        using var rig = await Open(path, 1720, 720);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holder = Task.Run(() => rig.Engine.WhileAlive<bool>(() =>
        {
            entered.SetResult();
            return release.Wait(TimeSpan.FromSeconds(10));
        }));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var first = rig.Player.PrepareWatchPlay(largeVideo: true);
            Assert.False(first.IsCompleted);
            Assert.Same(first, rig.Player.PrepareWatchPlay(largeVideo: true));
            release.Set();
            await first.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("yes", rig.Mpv.GetString("pause"));
        }
        finally { release.Set(); await holder; }
    }

    [Fact]
    public async Task Play_before_opening_read_cancels_only_the_opening_sample()
    {
        var path = await Clip("earlyplay", "testsrc2=size=640x272:rate=10", "pad=640:360:0:44:black");
        using var rig = await Open(path, 1720, 720);
        rig.Player.SetAutoFit(true);
        Assert.Equal("yes", rig.Mpv.GetString("pause"));
        Assert.True(rig.Player.PrepareWatchPlay().IsCompleted);
        var samples = rig.Player.AutoFitCost.Samples;
        rig.Player.AutoFitSampleOnce(opening: true);
        Assert.Equal(samples, rig.Player.AutoFitCost.Samples);
        rig.Player.AutoFitSampleOnce();
        Assert.True(rig.Player.AutoFitCost.Samples > samples);
    }

    [Fact]
    public async Task Paused_confirmed_bars_stop_readbacks_until_policy_changes()
    {
        var path = await Clip("settled", "testsrc2=size=640x272:rate=10", "pad=640:360:0:44:black");
        using var rig = await Open(path, 1720, 720);
        rig.Player.SetAutoFit(true);
        await Until(rig, () => { rig.Sample(); return rig.Player.AutoFit.Active; }, 12, "initial fit");
        Assert.Equal("yes", rig.Mpv.GetString("pause"));
        rig.Engine.WhileAlive<int>(() => 1);
        rig.Pump();
        long samples = rig.Player.AutoFitCost.Samples;
        for (int i = 0; i < 4; i++) rig.Player.AutoFitSampleOnce();
        Assert.Equal(samples, rig.Player.AutoFitCost.Samples);
        rig.Player.SetAutoFit(true, preserveOverlays: true);
        rig.Player.AutoFitSampleOnce();
        rig.Pump();
        Assert.True(rig.Player.AutoFitCost.Samples > samples);
    }

    [Fact]
    public async Task Paused_full_frame_stops_readbacks_and_play_resumes_them()
    {
        var path = await Clip("settled-full", "testsrc2=size=640x360:rate=10", "null");
        using var rig = await Open(path, 1720, 720);
        rig.Player.SetAutoFit(true);
        await Until(rig, () => { rig.Sample(); return rig.Player.AutoFitCost.Samples >= 3; }, 8, "initial samples");
        rig.Pump();
        long paused = rig.Player.AutoFitCost.Samples;
        rig.Player.AutoFitSampleOnce();
        Assert.Equal(paused, rig.Player.AutoFitCost.Samples);
        Assert.False(rig.Player.AutoFit.Active);
        rig.Player.Command(new("af", PlaybackAction.Play, null));
        await Until(rig, () => { rig.Sample(); return rig.Player.AutoFitCost.Samples > paused; }, 5, "resume samples");
        Assert.False(rig.Player.AutoFit.Active);
    }

    [Fact]
    public async Task Hidden_playback_stops_sampling_and_discards_the_previous_scene()
    {
        var path = await Clip("hidden", "testsrc2=size=640x272:rate=10", "pad=640:360:0:44:black");
        using var rig = await Open(path, 1720, 720);
        rig.Player.SetAutoFit(true);
        await Until(rig, () => { rig.Sample(); return rig.Player.AutoFit.Active; }, 12, "engage");

        rig.Player.InvalidateLayout();
        rig.Engine.WhileAlive<int>(() => 1); // Drain any sample already reading the last visible frame.
        var samples = rig.Player.AutoFitCost.Samples;
        rig.Player.AutoFitSampleOnce();
        rig.Pump();
        Assert.Equal(samples, rig.Player.AutoFitCost.Samples);
        Assert.Null(rig.Player.AutoFitConfirmed);
        Assert.False(rig.Player.AutoFit.Active);

        rig.Viewport(1720, 720);
        await Until(rig, () => { rig.Sample(); return rig.Player.AutoFit.Active; }, 12, "resume sampling");
    }

    [Fact]
    public async Task Seek_and_scene_change_release_the_crop_and_full_frame_content_is_never_cropped()
    {
        // 6 s of 2.35 letterbox, then 3 s of full-frame picture.
        var scope = await Clip("scope6", "testsrc2=size=640x272:rate=10", "pad=640:360:0:44:black");
        var full = await Clip("full3", "testsrc2=size=640x360:rate=10", "null", 3);
        string list = Path.Combine(media.Dir, "af", "mix.txt"), mix = Path.Combine(media.Dir, "af", "mix.mp4");
        await File.WriteAllTextAsync(list, $"file '{scope.Replace('\\', '/')}'\nfile '{full.Replace('\\', '/')}'\n");
        await MediaFixture.Run(["-f", "concat", "-safe", "0", "-i", list, "-c", "copy", mix]);
        using var rig = await Open(mix, 1720, 720);
        rig.Player.SetAutoFit(true);
        await Until(rig, () => { rig.Sample(); return rig.Player.AutoFit.Active; }, 12, "engage");

        // A seek into the full-frame section drops the crop at once (before any sample) and none re-forms.
        // Simulate an outstanding sample whose dispatcher callback is delayed past the seek.
        rig.Player.Command(new("af", PlaybackAction.Play, null));
        await Until(rig, () => rig.Engine.Get("pause") == "no", 3, "playing");
        long before = rig.Player.AutoFitCost.Samples;
        rig.Player.AutoFitSampleOnce();
        await Task.Delay(550);
        rig.Tick(1720, 720);
        rig.Player.AutoFitSampleOnce();
        Assert.True(rig.Player.AutoFitCost.Samples >= before + 2);
        Assert.NotEmpty(rig.Queue);
        rig.Player.Command(new("af", PlaybackAction.Pause, null));
        rig.Player.Command(new("af", PlaybackAction.Seek, 7.0));
        rig.Pump();
        Assert.False(rig.Player.AutoFit.Active);
        await Until(rig, () => rig.Engine.Get("seeking") == "no", 5, "seek done");
        rig.Render(1720, 720);
        for (int i = 0; i < 8; i++) { await Task.Delay(260); rig.Sample(); }
        Assert.False(rig.Player.AutoFit.Active);
        var fullFrame = Rig.Lit(rig.Render(1720, 720), 1720, 720);
        int w = fullFrame.X1 - fullFrame.X0 + 1, h = fullFrame.Y1 - fullFrame.Y0 + 1;
        output.WriteLine($"full-frame section lit {w}x{h} (16:9 in 2.39 viewport expects 1280x720)");
        Assert.InRange(h, 716, 720); Assert.InRange(w, 1270, 1290);

        // Seeking back into letterbox: re-acquires (fast path) and renders the larger picture.
        rig.Player.Command(new("af", PlaybackAction.Seek, 2.0));
        await Until(rig, () => rig.Engine.Get("seeking") == "no", 5, "seek back");
        rig.Render(1720, 720);
        await Until(rig, () => { rig.Sample(); return rig.Player.AutoFit.Active; }, 12, "re-acquire after seek");
        var again = await PresentAutoFit(rig);
        Assert.True(again.X1 - again.X0 + 1 >= 1650);
        var cost = rig.Player.AutoFitCost;
        output.WriteLine($"samples {cost.Samples}: capture mean {cost.CaptureMs:F1} ms (max {cost.CaptureMaxMs:F1}), analyze mean {cost.AnalyzeMs:F2} ms");
    }

    [Fact]
    public async Task Playing_scene_cut_reveals_within_one_sample_interval_and_reports_latency()
    {
        var scope = await Clip("scope6", "testsrc2=size=640x272:rate=10", "pad=640:360:0:44:black");
        var full = await Clip("full3", "testsrc2=size=640x360:rate=10", "null", 3);
        string list = Path.Combine(media.Dir, "af", "mix.txt"), mix = Path.Combine(media.Dir, "af", "mix.mp4");
        if (!File.Exists(mix))
        {
            await File.WriteAllTextAsync(list, $"file '{scope.Replace('\\', '/')}'\nfile '{full.Replace('\\', '/')}'\n");
            await MediaFixture.Run(["-f", "concat", "-safe", "0", "-i", list, "-c", "copy", mix]);
        }
        using var rig = await Open(mix, 1720, 720);
        rig.Player.Command(new("af", PlaybackAction.Seek, 0.0));
        await Until(rig, () => rig.Engine.Get("seeking") == "no", 5, "seek 0");
        rig.Player.SetAutoFit(true); // real timer-driven sampler, as in the app
        rig.Player.Command(new("af", PlaybackAction.Play, null));
        var clock = Stopwatch.StartNew();
        double? engagedAt = null, cutSeenAt = null, revealedAt = null;
        while (clock.Elapsed.TotalSeconds < 14 && revealedAt == null)
        {
            rig.Pump(); rig.Tick(1720, 720);
            double pos = double.TryParse(rig.Engine.Get("time-pos"), System.Globalization.CultureInfo.InvariantCulture, out var p) ? p : 0;
            if (engagedAt == null && rig.Player.AutoFit.Active) engagedAt = clock.Elapsed.TotalSeconds;
            if (engagedAt != null && cutSeenAt == null && pos >= 6.0) cutSeenAt = clock.Elapsed.TotalSeconds;
            if (cutSeenAt != null && !rig.Player.AutoFit.Active) revealedAt = clock.Elapsed.TotalSeconds;
            await Task.Delay(8);
        }
        Assert.NotNull(engagedAt); Assert.NotNull(cutSeenAt); Assert.NotNull(revealedAt);
        double latencyMs = (revealedAt!.Value - cutSeenAt!.Value) * 1000;
        output.WriteLine($"engaged at {engagedAt:F2}s of playback, scene cut reveal latency {latencyMs:F0} ms, cost {rig.Player.AutoFitCost}");
        // Sampling is every 450 ms while cropped, plus capture/analysis; allow scheduling slack on a loaded machine.
        Assert.InRange(latencyMs, 0, PlaybackController.AutoFitFastMs + 400);
        Record("real_mpv.scene_cut_reveal_latency_ms", Math.Round(latencyMs));
        Record("real_mpv.engage_after_play_s", Math.Round(engagedAt.Value, 2));
        Record("real_mpv.sampler_cost_640x360", new { rig.Player.AutoFitCost.Samples, CaptureMsMean = Math.Round(rig.Player.AutoFitCost.CaptureMs, 2), AnalyzeMsMean = Math.Round(rig.Player.AutoFitCost.AnalyzeMs, 3) });
    }

    [Theory]
    [InlineData("full-range-8bit", "yuv420p", "pc", "")]
    [InlineData("limited-10bit", "yuv420p10le", "tv", "")]
    [InlineData("hdr-tagged-10bit", "yuv420p10le", "tv", "hdr")]
    public async Task Real_pipeline_detects_bars_for_range_bit_depth_and_hdr_tags(string name, string pix, string range, string hdr)
    {
        string[] hdrTags = hdr == "" ? [] : ["-color_primaries", "bt2020", "-color_trc", "smpte2084", "-colorspace", "bt2020nc"];
        var path = await Encoded(name, "testsrc2=size=960x400:rate=10", $"pad=960:540:0:70:black,format={pix}",
            ["-c:v", "libx264", "-crf", "22", "-pix_fmt", pix, "-color_range", range, .. hdrTags]);
        using var rig = await Open(path, 1720, 720);
        rig.Player.SetAutoFit(true);
        await Until(rig, () => { rig.Sample(); return rig.Player.AutoFit.Active || rig.Player.AutoFitConfirmed != null; }, 12, name + " engage");
        Assert.True(rig.Player.AutoFitConfirmed is { } c && c.W == 960 && c.H is >= 396 and <= 404, name + " " + rig.Player.AutoFitConfirmed);
        output.WriteLine($"{name}: confirmed {rig.Player.AutoFitConfirmed}, active={rig.Player.AutoFit.Active}");
        Record("real_mpv.format." + name, new { confirmed = rig.Player.AutoFitConfirmed?.ToString(), active = rig.Player.AutoFit.Active });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Black_frames_and_a_logo_alone_never_establish_picture_bounds(bool logo)
    {
        // A station ident is the only visible content. Cropping to the bright island
        // would turn a small graphic into a false picture and zoom into the black slate.
        const string mark = "drawbox=x=504:y=208:w=272:h=124:color=magenta:t=10," +
            "drawbox=x=556:y=252:w=168:h=36:color=magenta:t=fill";
        var path = await Clip(logo ? "black-ident" : "black-slate", "color=black:size=1280x540:rate=10",
            logo ? mark : "null");
        using var rig = await Open(path, 960, 540);
        int original = Magenta(rig.Render(960, 540));
        if (logo) Assert.True(original > 1000);
        else Assert.Equal(0, original);
        foreach (bool preserve in new[] { false, true })
        {
            rig.Player.SetAutoFit(true, preserveOverlays: preserve);
            var start = rig.Player.AutoFitCost.Samples;
            await Until(rig, () =>
            {
                rig.Sample();
                Assert.False(rig.Player.AutoFit.Active);
                Assert.Null(rig.Player.AutoFitConfirmed);
                return rig.Player.AutoFitCost.Samples >= start + 6;
            }, 10, "black slate samples");
            Assert.Equal(original, Magenta(rig.Render(960, 540)));
        }
    }

    [Fact]
    public async Task Real_pipeline_dark_full_frame_scene_never_engages()
    {
        // Dim, textured full-frame picture (a dark film scene with no bars): luma scaled down to ~12 %, 10-bit.
        var path = await Encoded("dark-full", "testsrc2=size=960x540:rate=10", "lutyuv=y=val*0.12+16,format=yuv420p10le",
            ["-c:v", "libx264", "-crf", "22", "-pix_fmt", "yuv420p10le", "-color_range", "tv"]);
        using var rig = await Open(path, 1720, 720);
        rig.Player.SetAutoFit(true);
        for (int i = 0; i < 12; i++) { await Task.Delay(260); rig.Sample(); }
        Assert.False(rig.Player.AutoFit.Active);
        Assert.Null(rig.Player.AutoFitConfirmed);
        Record("real_mpv.dark_full_frame_samples_no_engage", rig.Player.AutoFitCost.Samples);
    }

    [Fact]
    public async Task Real_pipeline_capture_cost_at_4k()
    {
        var path = await Clip("scope4k", "testsrc2=size=3840x1600:rate=5", "pad=3840:2160:0:280:black", 2);
        using var rig = await Open(path, 3440, 1440);
        rig.Player.SetAutoFit(true);
        await Until(rig, () => { rig.Sample(); return rig.Player.AutoFit.Active; }, 20, "4k engage");
        var cost = rig.Player.AutoFitCost;
        output.WriteLine($"4K: samples {cost.Samples}, capture mean {cost.CaptureMs:F1} ms, max {cost.CaptureMaxMs:F1} ms, analyze mean {cost.AnalyzeMs:F2} ms");
        Record("real_mpv.cost_3840x2160", new { cost.Samples, CaptureMsMean = Math.Round(cost.CaptureMs, 1), CaptureMsMax = Math.Round(cost.CaptureMaxMs, 1), AnalyzeMsMean = Math.Round(cost.AnalyzeMs, 2) });
        Assert.True(cost.AnalyzeMs < 40, $"analyze {cost.AnalyzeMs}");
    }

    /// <summary>Magenta (overlay colour) pixels in a rendered frame; the generated game picture is greyscale.</summary>
    private static int Magenta(byte[] bgr0)
    {
        int n = 0;
        for (int o = 0; o < bgr0.Length; o += 4) if (bgr0[o] > 140 && bgr0[o + 2] > 140 && bgr0[o + 1] < 90) n++;
        return n;
    }

    /// <summary>16:9 game (greyscale, moving) pillarboxed in a 1280x540 ultrawide canvas, with a voice-overlay-like
    /// column of magenta avatars and name pills in the far-left matte (x 8-130, y 20-168); optionally only from 4 s to 6.5 s.</summary>
    private Task<string> OverlayClip(string name, bool transient)
    {
        string en = transient ? ":enable='between(t,4,6.5)'" : "";
        var boxes = string.Join(",", Enumerable.Range(0, 4).SelectMany(i => new[]
        {
            $"drawbox=x=8:y={20 + i * 40}:w=28:h=28:color=magenta:t=fill{en}",
            $"drawbox=x=40:y={29 + i * 40}:w=90:h=10:color=magenta:t=fill{en}",
        }));
        return Clip(name, "testsrc2=size=960x540:rate=10", $"hue=s=0,pad=1280:540:160:0:black,{boxes}", 10);
    }

    [Fact]
    public async Task Overlay_policy_default_fills_viewport_hiding_matte_overlay_and_preserve_keeps_it_visible()
    {
        var path = await OverlayClip("overlay-persist", false);
        using var rig = await Open(path, 960, 540); // 16:9 window: the 21:9 canvas is width limited, the game is not
        var baseline = rig.Render(960, 540);
        var b = Rig.Lit(baseline, 960, 540);
        Assert.True(Magenta(baseline) > 200, "overlay visible without auto-fit");

        rig.Player.SetAutoFit(true, preserveOverlays: false);
        await Until(rig, () => { rig.Sample(); return rig.Player.AutoFit.Active; }, 12, "default engages despite overlay");
        var off = rig.Render(960, 540);
        // As in PresentAutoFit, the renderer can still return the pre-zoom image.
        // Inspect the first change in geometry, regardless of the overlay color.
        if (Rig.Lit(off, 960, 540) == b)
            await Until(rig, () => Rig.Lit(off = rig.Render(960, 540), 960, 540) != b,
                1, "renderer still presents the original overlay geometry");
        var lo = Rig.Lit(off, 960, 540);
        Assert.Equal(0, Magenta(off)); // ignored overlay is outside the enlarged view (owner-accepted)
        Assert.True(lo.Y1 - lo.Y0 + 1 >= 530 && lo.X1 - lo.X0 + 1 >= 950, $"game fills the viewport: {lo}");

        rig.Player.SetAutoFit(true, preserveOverlays: true);
        await Until(rig, () => { rig.Sample(); return Magenta(rig.Render(960, 540)) > 200; }, 6, "preserve shows overlay");
        var on = rig.Render(960, 540);
        var lon = Rig.Lit(on, 960, 540);
        int gameH = lon.Y1 - lon.Y0 + 1;
        output.WriteLine($"baseline lit {b}, default {lo}, preserve {lon} (magenta {Magenta(on)}), active={rig.Player.AutoFit}");
        Assert.True(rig.Player.AutoFit.Active && gameH > (b.Y1 - b.Y0 + 1) + 20, "preserve still enlarges where it can");
        Assert.True(rig.Player.AutoFitConfirmed is { } c && c.X <= 8 && c.Right >= 1120, $"{rig.Player.AutoFitConfirmed}");

        // Wide window: nothing to gain under either policy; seek drops the view at once.
        rig.Viewport(1280, 540); rig.Player.AutoFitReapply(); rig.Pump();
        Assert.False(rig.Player.AutoFit.Active);
        rig.Viewport(960, 540); rig.Player.AutoFitReapply(); rig.Pump();
        Assert.True(rig.Player.AutoFit.Active);
        rig.Player.Command(new("af", PlaybackAction.Seek, 5.0)); rig.Pump();
        Assert.False(rig.Player.AutoFit.Active);
        Assert.Equal("", rig.Engine.Get("vf") ?? "");
        Assert.Equal(new(0, 0, 1280, 540), rig.Player.VideoOutputRegion());
        Record("real_mpv.overlay_policy", new { baselineLit = b.ToString(), defaultLit = lo.ToString(), preserveLit = lon.ToString(), preserveConfirmed = rig.Player.AutoFitConfirmed?.ToString() });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Transient_overlay_while_playing_follows_the_policy(bool preserve)
    {
        var path = await OverlayClip("overlay-transient", true);
        using var rig = await Open(path, 960, 540);
        rig.Player.Command(new("af", PlaybackAction.Seek, 0.0));
        await Until(rig, () => rig.Engine.Get("seeking") == "no", 5, "seek 0");
        rig.Player.SetAutoFit(true, preserve);
        rig.Player.Command(new("af", PlaybackAction.Play, null));
        var clock = Stopwatch.StartNew();
        double? engaged = null, overlayAt = null, shownAt = null; int hiddenWhilePresent = 0, released = 0, renders = 0;
        bool wasActive = false;
        while (clock.Elapsed.TotalSeconds < 12)
        {
            rig.Pump(); rig.Tick(960, 540);
            double pos = double.TryParse(rig.Engine.Get("time-pos"), System.Globalization.CultureInfo.InvariantCulture, out var p) ? p : 0;
            bool active = rig.Player.AutoFit.Active;
            if (engaged == null && active) engaged = pos;
            if (wasActive && !active && pos < 8) released++;
            wasActive = active;
            if (engaged != null && pos is >= 4.05 and < 6.4)
            {
                overlayAt ??= clock.Elapsed.TotalSeconds;
                var frame = rig.Render(960, 540); renders++;
                bool visible = Magenta(frame) > 100;
                if (visible) shownAt ??= clock.Elapsed.TotalSeconds; else if (shownAt == null) hiddenWhilePresent++;
            }
            if (pos >= 8) break;
            await Task.Delay(8);
        }
        Assert.NotNull(engaged); Assert.NotNull(overlayAt);
        Assert.True(engaged < 4, $"engaged at {engaged}");
        double? latency = shownAt is { } s ? (s - overlayAt!.Value) * 1000 : null;
        output.WriteLine($"preserve={preserve}: engaged at {engaged:F2}s, renders during overlay {renders}, overlay shown after {latency:F0} ms, releases {released}, cost {rig.Player.AutoFitCost}");
        if (!preserve)
        {
            Assert.Null(shownAt);        // default: the overlay neither reveals nor flickers the view
            Assert.Equal(0, released);
            Assert.True(rig.Player.AutoFit.Active);
        }
        else
        {
            Assert.NotNull(shownAt);     // preserve: widened within about one fast sampling interval
            Assert.InRange(latency!.Value, 0, PlaybackController.AutoFitFastMs + 450);
        }
        Record($"real_mpv.overlay_transient.preserve_{preserve}", new { engagedAt = engaged, shownLatencyMs = latency is { } l ? Math.Round(l) : (double?)null, releasesWhilePlaying = released });
    }
}
