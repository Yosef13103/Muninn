using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Threading;
using Muninn.Mpv;
using Xunit.Abstractions;
using static Muninn.Mpv.MpvNative;

namespace Muninn.Tests;

/// <summary>
/// Opt-in measurement (set MUNINN_AUTOCROP_GPU to an owned output directory): the production player configuration
/// (vo=gpu-next, hwdec=auto-safe, mpv-owned child window) plays generated 1080p/4K SDR and 4K HDR-tagged clips in an
/// off-screen, non-activating window while the auto-fit capture runs at the production cadence. Reports capture cost,
/// how long another thread's property read waits behind a capture (UI dispatcher exposure) and VO drop/delay counters
/// per capture method. Measurement only: it asserts nothing about thresholds, and labels what was actually exercised.
/// </summary>
[Collection("media")]
public sealed class AutoFitGpuStallTests(ITestOutputHelper output)
{
    private sealed class Host : IDisposable
    {
        private readonly Thread _thread;
        private Dispatcher? _dispatcher;
        private HwndSource? _source;
        internal IntPtr Hwnd { get; private set; }

        internal Host(int w, int h)
        {
            using var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                // WS_POPUP|WS_VISIBLE|WS_CLIPCHILDREN, WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW, far off-screen: no focus or desktop change.
                _source = new HwndSource(new HwndSourceParameters("Muninn autocrop GPU fixture", w, h)
                {
                    PositionX = -6000, PositionY = -6000, WindowStyle = unchecked((int)0x92000000), ExtendedWindowStyle = 0x08000080,
                });
                Hwnd = _source.Handle; _dispatcher = Dispatcher.CurrentDispatcher; ready.Set(); Dispatcher.Run();
            }) { IsBackground = true, Name = "autocrop gpu host" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start(); ready.Wait();
        }

        public void Dispose()
        {
            _dispatcher?.Invoke(() => _source?.Dispose());
            _dispatcher?.InvokeShutdown(); _thread.Join(5000);
        }
    }

    private static string? Dir => Environment.GetEnvironmentVariable("MUNINN_AUTOCROP_GPU") is { Length: > 0 } d ? d : null;

    private static async Task<string> Clip(string dir, string name, string[] args)
    {
        string path = Path.Combine(dir, name);
        if (!File.Exists(path)) await MediaFixture.Run([.. args, path]);
        return path;
    }

    private static double Percentile(List<double> v, double p) { if (v.Count == 0) return 0; v.Sort(); return v[Math.Min(v.Count - 1, (int)(p * v.Count))]; }

    private static long Count(MpvPlayer p, string name) => long.TryParse(p.GetString(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : -1;

    /// <summary>Raw screenshot-raw command time without our conversion (same call the player makes).</summary>
    private static double CommandOnlyMs(MpvPlayer p)
    {
        var ctx = (IntPtr)typeof(MpvPlayer).GetField("_ctx", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(p)!;
        var ptrs = new IntPtr[3];
        try
        {
            ptrs[0] = Marshal.StringToCoTaskMemUTF8("screenshot-raw"); ptrs[1] = Marshal.StringToCoTaskMemUTF8("video");
            long t0 = Stopwatch.GetTimestamp();
            if (mpv_command_ret(ctx, ptrs, out var node) < 0) return -1;
            double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            mpv_free_node_contents(ref node);
            return ms;
        }
        finally { foreach (var x in ptrs) if (x != IntPtr.Zero) Marshal.FreeCoTaskMem(x); }
    }

    private sealed record Phase(string Name, int Captures, double CaptureMeanMs, double CaptureMaxMs, double CommandMeanMs,
        double ProbeP50Ms, double ProbeP99Ms, double ProbeMaxMs, int ProbeOver16, int ProbeOver33, long VoDrops, long VoDelayed,
        long DecoderDrops, long Mistimed, double PlayedSeconds, string? Hwdec, string? CaptureFormat, double AnalyzeMeanMs, string Kinds);

    private async Task<Phase> Run(MpvPlayer player, string name, string mode, double seconds, int cadenceMs)
    {
        player.SetProperty("screenshot-sw", mode.StartsWith("sw"));
        // Start each phase near the clip start so a loop wrap never resets the counters mid-phase.
        player.Command("seek", "0.2", "absolute"); await Task.Delay(400);
        long drops0 = Count(player, "frame-drop-count"), delayed0 = Count(player, "vo-delayed-frame-count"),
            dec0 = Count(player, "decoder-frame-drop-count"), mis0 = Count(player, "mistimed-frame-count");
        double pos0 = player.GetDouble("playback-time") ?? 0;
        var probes = new List<double>(); var captures = new List<double>(); var commands = new List<double>(); var analyses = new List<double>(); var kinds = new List<string>();
        string? format = null;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        // A UI-like reader: one cheap property every 8 ms, as the timeline/clock polling does.
        var probe = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                long t = Stopwatch.GetTimestamp(); player.GetString("time-pos");
                lock (probes) probes.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
                await Task.Delay(8);
            }
        });
        var sampler = Task.Run(async () =>
        {
            if (mode == "off") return;
            while (!stop.IsCancellationRequested)
            {
                if (mode.EndsWith("cmd")) commands.Add(CommandOnlyMs(player));
                else
                {
                    // Production path: borrowed frame, detector runs inside the capture scope (no copy/conversion).
                    long t = Stopwatch.GetTimestamp(), ta = 0;
                    var o = player.WithVideoFrame<AutoCropObservation>(f => { ta = Stopwatch.GetTimestamp(); format ??= $"{f.Width}x{f.Height}"; return AutoCropDetector.Analyze(f); });
                    long te = Stopwatch.GetTimestamp();
                    captures.Add(Stopwatch.GetElapsedTime(t, ta == 0 ? te : ta).TotalMilliseconds); if (ta != 0) analyses.Add(Stopwatch.GetElapsedTime(ta, te).TotalMilliseconds);
                    kinds.Add(o?.Kind.ToString() ?? "null");
                }
                try { await Task.Delay(cadenceMs, stop.Token); } catch (OperationCanceledException) { }
            }
        });
        await Task.WhenAll(probe, sampler);
        double pos1 = player.GetDouble("playback-time") ?? 0;
        double[] all = [.. captures];
        var phase = new Phase(name, captures.Count, all.Length > 0 ? all.Average() : 0, all.Length > 0 ? all.Max() : 0,
            commands.Count > 0 ? commands.Average() : 0, Percentile(probes, .5), Percentile(probes, .99), probes.Count > 0 ? probes.Max() : 0,
            probes.Count(p => p > 16), probes.Count(p => p > 33),
            Count(player, "frame-drop-count") - drops0, Count(player, "vo-delayed-frame-count") - delayed0,
            Count(player, "decoder-frame-drop-count") - dec0, Count(player, "mistimed-frame-count") - mis0,
            Math.Round(pos1 - pos0, 2), player.GetString("hwdec-current"), format, analyses.Count > 0 ? analyses.Average() : 0,
            string.Join(",", kinds.GroupBy(k => k).Select(g => $"{g.Key}:{g.Count()}")));
        output.WriteLine(JsonSerializer.Serialize(phase));
        return phase;
    }

    [Fact]
    public async Task Production_gpu_next_capture_stall_profile()
    {
        if (Dir is not { } dir) { output.WriteLine("skipped: MUNINN_AUTOCROP_GPU not set"); return; }
        Directory.CreateDirectory(dir);
        // Game-like moving content (testsrc2 + moving boxes), 2.39 letterbox, 60 fps. HDR is PQ/BT.2020 tagged 10-bit HEVC:
        // tags and decode path only; this machine's display HDR state is not controlled or claimed.
        string scene(int w, int h) => $"testsrc2=size={w}x{h}:rate=60,drawbox=x='mod(t*400,{w})':y={h / 3}:w={w / 10}:h={h / 6}:color=white@0.9:t=fill";
        var clips = new (string Label, string Path)[]
        {
            ("1080p60 h264 SDR", await Clip(dir, "g1080.mp4", ["-f", "lavfi", "-i", scene(1920, 804), "-vf", "pad=1920:1080:0:138:black,format=yuv420p", "-t", "12", "-c:v", "libx264", "-preset", "veryfast", "-crf", "22", "-g", "120"])),
            ("2160p60 h264 SDR", await Clip(dir, "g2160.mp4", ["-f", "lavfi", "-i", scene(3840, 1608), "-vf", "pad=3840:2160:0:276:black,format=yuv420p", "-t", "12", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "24", "-g", "120"])),
            ("2160p60 hevc main10 PQ-tagged", await Clip(dir, "g2160pq-v2.mkv", ["-f", "lavfi", "-i", scene(3840, 1608), "-vf", "pad=3840:2160:0:276:black,format=yuv420p10le", "-t", "12", "-c:v", "libx265", "-preset", "ultrafast", "-crf", "26", "-x265-params", "log-level=error:keyint=120", "-bsf:v", "hevc_metadata=colour_primaries=9:transfer_characteristics=16:matrix_coefficients=9", "-color_primaries", "bt2020", "-color_trc", "smpte2084", "-colorspace", "bt2020nc", "-tag:v", "hvc1"])),
        };
        var results = new Dictionary<string, object>();
        foreach (var (label, path) in clips)
        {
            using var host = new Host(1280, 720);
            using var player = new MpvPlayer(host.Hwnd, new Dictionary<string, string> { ["ao"] = "null", ["mute"] = "yes", ["loop-file"] = "inf", ["pause"] = "no" });
            player.Command("loadfile", path);
            var wait = Stopwatch.StartNew();
            while ((player.GetDouble("playback-time") ?? 0) < 1.0 && wait.Elapsed.TotalSeconds < 20) await Task.Delay(50);
            if (path.EndsWith("g2160pq-v2.mkv", StringComparison.Ordinal)) Assert.Equal("pq", player.GetString("video-params/gamma"));
            var phases = new List<Phase>
            {
                await Run(player, "off", "off", 5, 450),
                await Run(player, "vo-screenshot (current)", "vo", 6, 450),
                await Run(player, "vo-screenshot command only", "vo-cmd", 4, 450),
                await Run(player, "screenshot-sw", "sw", 6, 450),
                await Run(player, "screenshot-sw command only", "sw-cmd", 4, 450),
                await Run(player, "off (again)", "off", 5, 450),
            };
            results[label] = new { hwdecCurrent = player.GetString("hwdec-current"), vo = player.GetString("current-vo"), gpuApi = player.GetString("current-gpu-context"), displayFps = player.GetString("display-fps"), phases };
            player.SetProperty("pause", true);
        }
        var file = Path.Combine(dir, $"stall-{DateTime.Now:HHmmss}.json");
        File.WriteAllText(file, JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
        output.WriteLine("wrote " + file);
    }

    private sealed class Geometry : Muninn.Web.ISurfaceGeometry
    {
        public bool TryMap(Muninn.Web.PlaybackLayoutRequest layout, out Muninn.Web.DeviceRect rect) { rect = new(0, 0, layout.Width, layout.Height); return true; }
    }

    /// <summary>
    /// The real PlaybackController on the production player: the Watch poll (State every 16 ms from the UI thread,
    /// here the test thread) while the timer-driven auto-fit sampler runs at its own cadence on a 4K clip.
    /// </summary>
    [Fact]
    public async Task Production_watch_poll_latency_while_auto_fit_samples_4k()
    {
        if (Dir is not { } dir) { output.WriteLine("skipped: MUNINN_AUTOCROP_GPU not set"); return; }
        var paths = new[] { "g2160.mp4", "g2160pq-v2.mkv" }.Select(name => Path.Combine(dir, name)).Where(File.Exists).ToArray();
        if (paths.Length == 0) { output.WriteLine("skipped: run the stall profile first (clip cache)"); return; }
        var results = new Dictionary<string, object>();
        foreach (var path in paths)
        foreach (bool auto in new[] { false, true })
        {
            using var host = new Host(1720, 720);
            var shaderCache = Directory.CreateTempSubdirectory("muninn-shader-");
            var player = new MpvPlayer(host.Hwnd, new Dictionary<string, string> { ["ao"] = "null", ["mute"] = "yes", ["loop-file"] = "inf", ["gpu-shader-cache-dir"] = shaderCache.FullName });
            var engine = new Muninn.Web.MpvPlaybackEngine(player);
            var queue = new System.Collections.Concurrent.ConcurrentQueue<Action>();
            var surface = new Muninn.Web.NativeSurfaceState();
            var info = await Muninn.Media.MediaInfo.ProbeAsync(path, default, localOnly: true);
            var controller = new Muninn.Web.PlaybackController(() => engine,
                (_, _) => Task.FromResult(new Muninn.Web.PlaybackSource(path, null, null, Muninn.Web.PlaybackAudioPlan.FromMedia(info))), surface, new Geometry(), queue.Enqueue);
            try
            {
                controller.NativeReady += () =>
                {
                    controller.SetAutoFit(auto);
                    controller.SetAutoFitArea(1720, 720);
                    controller.Layout(new("g", 0, 0, 1720, 720, 1720, 720, false));
                };
                await controller.OpenAsync("g", default);
                var ready = Stopwatch.StartNew();
                while (controller.State("g").Status != Muninn.Web.PlaybackStateDto.Ready && ready.Elapsed.TotalSeconds < 15) { while (queue.TryDequeue(out var a)) a(); await Task.Delay(15); }
                Assert.Equal(Muninn.Web.PlaybackStateDto.Ready, controller.State("g").Status);
                await Task.Delay(350);
                while (queue.TryDequeue(out var draw)) draw();
                await controller.AutoFitRead.WaitAsync(TimeSpan.FromSeconds(5));
                long pausedSamples = controller.AutoFitCost.Samples;
                if (auto && player.GetString("hwdec-current") == "d3d11va" && player.GetString("video-params/hw-pixelformat") == "p010")
                    Assert.True(pausedSamples > 0, "The first P010 read should run during the opening pause.");
                if (!auto) Assert.Equal(0, pausedSamples);
                long before = Count(player, "frame-drop-count"), decoder = Count(player, "decoder-frame-drop-count");
                controller.Command(new("g", Muninn.Web.PlaybackAction.Play, null));
                var lat = new List<double>(); var clock = Stopwatch.StartNew();
                while (clock.Elapsed.TotalSeconds < 10)
                {
                    while (queue.TryDequeue(out var a)) a();
                    long t = Stopwatch.GetTimestamp(); controller.State("g");
                    lat.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
                    await Task.Delay(16);
                }
                var cost = controller.AutoFitCost;
                var r = new { auto, pausedSamples, gamma = player.GetString("video-params/gamma"), polls = lat.Count, p50 = Percentile(lat, .5), p99 = Percentile(lat, .99), max = lat.Max(), over16 = lat.Count(x => x > 16), over33 = lat.Count(x => x > 33),
                    active = controller.AutoFit.Active, samples = cost.Samples, captureMeanMs = cost.CaptureMs, captureMaxMs = cost.CaptureMaxMs, analyzeMeanMs = cost.AnalyzeMs,
                    hwdec = player.GetString("hwdec-current"), vf = player.GetString("vf"), drops = Count(player, "frame-drop-count") - before, decoderDrops = Count(player, "decoder-frame-drop-count") - decoder };
                output.WriteLine(JsonSerializer.Serialize(r));
                results[(path.EndsWith(".mkv", StringComparison.Ordinal) ? "pq-" : "") + (auto ? "autofit-on" : "autofit-off")] = r;
            }
            finally
            {
                controller.SetAutoFit(false);
                var detached = controller.DetachEngineForDisposal();
                await Task.Run(() => detached?.Dispose()); // as the app does: off the UI thread, possibly while a sample is in flight
                shaderCache.Delete(recursive: true);
            }
        }
        File.WriteAllText(Path.Combine(dir, $"watch-poll-{DateTime.Now:HHmmss}.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
    }
}
