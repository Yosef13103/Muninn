using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using QuickClip.Media;
using QuickClip.Recording;
using MuninnE2E;

namespace QuickClip.Tests
{
    // Separate from the ordinary owned-window functional smoke. Explicitly opt-in,
    // exact generated HWND only, no audio, no desktop or fallback, no forced GC.
    [Collection("media")]
    public sealed class OwnedCapturePerformanceTests
    {
        private const string Root = @"F:\Projects\Codes\Muninn";
        private const int Cycles = 3, LiveSeconds = 30, RecoverySeconds = 10;
        private static readonly JsonSerializerOptions Json = new() { IncludeFields = true };
        [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")]
        private static extern uint WindowThread(nint hwnd, out uint pid);

        [OptInFact("QUICKCLIP_TEST_OWNED_CAPTURE_PERF")]
        public async Task Owned_wgc_hevc_nvenc_bounded_resource_and_pacing()
        {
            Assert.True(AppSettings.SaveDisabled);
            Assert.Equal("0", Environment.GetEnvironmentVariable("QUICKCLIP_TEST_CAPTURE"));
            Assert.Equal("0", Environment.GetEnvironmentVariable("QUICKCLIP_TEST_OBS_GAME_BRIDGE"));
            string output = ContainedOutput();
            // The test itself owns admission/runtime, not an inferred lock from another process.
            using var admit = File.Open(Path.Combine(Root, @"4. Shared\Locks\native-preview-admission.lock"),
                FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            using var runtime = File.Open(Path.Combine(Root, @"4. Shared\Locks\native-preview-runtime.lock"),
                FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            AssertNoOtherRecorder();
            admit.Dispose();
            string binary = Path.Combine(AppContext.BaseDirectory, "QuickClipCapture.dll");
            string expected = Environment.GetEnvironmentVariable("MUNINN_CAPTURE_PERF_NATIVE_SHA256") ?? "";
            Assert.Equal(64, expected.Length);
            using (var native = File.OpenRead(binary))
                Assert.Equal(expected.ToUpperInvariant(), Convert.ToHexString(SHA256.HashData(native)));
            Assert.True(CaptureEngine.IsAvailable);
            CaptureEngine.Initialize();
            Assert.Equal(0, CaptureEngine.GetStats().Running);
            Assert.Contains("hevc_nvenc", await VideoEncoders.GetAvailableAsync());
            using var writer = new StreamWriter(new FileStream(Path.Combine(output, "capture-resources.jsonl"),
                FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
            void Write(object row) => writer.WriteLine(JsonSerializer.Serialize(row, Json));
            using var gpu = new OwnedGpuTrace(Environment.ProcessId);
            using var process = Process.GetCurrentProcess();
            var clock = Stopwatch.StartNew();
            double lastTime = 0, lastCpu = process.TotalProcessorTime.TotalSeconds;
            void Sample(string phase, int cycle, int tick, double phaseElapsed, int missed)
            {
                process.Refresh();
                double now = clock.Elapsed.TotalSeconds, cpu = process.TotalProcessorTime.TotalSeconds;
                double interval = now - lastTime;
                var stats = CaptureEngine.GetStats();
                CaptureEngine.ReplayMemoryStats? ring = CaptureEngine.TryGetReplayMemoryStats(out var memory) ? memory : null;
                if (ring is { } r) { Assert.Equal(0, r.AudioPackets); Assert.Equal(0, r.AudioPayloadBytes); }
                Write(new { kind = "sample", phase, cycle, tick, phaseElapsed, missed, elapsedSeconds = now,
                    utc = DateTime.UtcNow, pid = process.Id, startedUtc = process.StartTime.ToUniversalTime(),
                    cpuSeconds = cpu, intervalSeconds = interval, cpuOneCorePercent = interval > 0 ? 100 * (cpu - lastCpu) / interval : (double?)null,
                    cpuMachinePercent = interval > 0 ? 100 * (cpu - lastCpu) / interval / Environment.ProcessorCount : (double?)null,
                    logicalProcessors = Environment.ProcessorCount, memory = ProcessMemorySample.Capture(),
                    handles = process.HandleCount, threads = process.Threads.Count, gpu = gpu.Sample(), stats, ring });
                lastTime = now; lastCpu = cpu;
            }
            async Task Phase(string phase, int cycle, int seconds, Action? verify = null)
            {
                var phaseClock = Stopwatch.StartNew();
                int count = 0;
                for (int tick = 1; tick <= seconds;)
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, tick - phaseClock.Elapsed.TotalSeconds)));
                    int actual = Math.Max(tick, (int)phaseClock.Elapsed.TotalSeconds);
                    if (actual > seconds) { Write(new { kind = "missed-phase-end", phase, cycle, tick, actual }); break; }
                    verify?.Invoke();
                    Sample(phase, cycle, actual, phaseClock.Elapsed.TotalSeconds, actual - tick);
                    count++;
                    tick = actual + 1;
                }
                Assert.True(count >= Math.Ceiling(seconds * .8), "Insufficient resource sample coverage for " + phase);
            }
            Write(new { kind = "configuration", nativeSha256 = expected, cycles = Cycles, liveSeconds = LiveSeconds,
                recoverySeconds = RecoverySeconds, encoder = "hevc_nvenc", backend = "GameWindowGraphics", width = 320,
                height = 240, fps = 30, videoKbps = 2000, bufferSeconds = 8, audio = false, cursor = false,
                scope = "testhost including generated WPF source and sampler; not recording-only or quiet-qualified" });
            Sample("host-before-window", 0, 0, 0, 0); // primes PDH
            await Phase("host-before-window", 0, 5);
            var monitor = Monitors.List().First(m => m.IsPrimary);
            using var fixture = GeneratedWindow.Show(monitor.Left + 120, monitor.Top + 120);
            uint thread = WindowThread(fixture.Handle, out uint pid);
            Assert.NotEqual(0u, thread);
            Assert.Equal((uint)Environment.ProcessId, pid);
            var owner = new WindowOwner(fixture.Handle, thread, pid, ProcessScan.StartTime(pid));
            Assert.True(owner.Started > 0 && GameDetector.IsCurrent(owner));
            string? device = null;
            for (int attempt = 0; attempt < 20 && device == null; attempt++)
            { device = Monitors.ForWindow(owner); if (device == null) await Task.Delay(100); }
            Assert.NotNull(device);
            var display = Assert.Single(Monitors.List(), m => m.DeviceName == device);
            Assert.False(string.IsNullOrWhiteSpace(display.CaptureIdentity));
            void VerifyOwner()
            {
                Assert.Equal(thread, WindowThread(fixture.Handle, out uint current));
                Assert.Equal(pid, current);
                Assert.True(GameDetector.IsCurrent(owner));
                Assert.Equal(device, Monitors.ForWindow(owner));
            }
            await Phase("window-only", 0, 5, VerifyOwner);
            string clip = Path.Combine(output, "owned-window-perf.mp4");
            for (int cycle = 1; cycle <= Cycles; cycle++)
            {
                VerifyOwner(); AssertNoOtherRecorder();
                Assert.Equal(0, CaptureEngine.GetStats().Running);
                var phaseStart = clock.Elapsed.TotalSeconds;
                try
                {
                    var started = CaptureEngine.StartWithStatus(display.DeviceName, "", 30, 320, 240,
                        "hevc_nvenc", 2000, 192, 8, false, false, false, [], false, [],
                        new() { Backend = CaptureEngine.MonitorBackend.GameWindowGraphics, Diagnostics = 1 },
                        display.CaptureIdentity, owner, null);
                    Assert.Null(started.Error); Assert.False(started.WindowUnavailable);
                    Write(new { kind = "start", cycle, elapsedSeconds = clock.Elapsed.TotalSeconds,
                        startMs = (clock.Elapsed.TotalSeconds - phaseStart) * 1000 });
                    void VerifyCapture()
                    {
                        VerifyOwner(); AssertNoOtherRecorder();
                        var loss = CaptureEngine.VideoSourceLoss();
                        if (loss != CaptureEngine.VideoLoss.None)
                        {
                            Write(new { kind = "source-loss", cycle, elapsedSeconds = clock.Elapsed.TotalSeconds,
                                reason = loss.ToString(), diagnostics = CaptureEngine.VideoDiagnostics() });
                            Sample("source-loss", cycle, 0, 0, 0);
                        }
                        Assert.Equal(CaptureEngine.VideoLoss.None, loss);
                        Assert.Equal(1, CaptureEngine.GetStats().Running);
                    }
                    await Phase("capture", cycle, LiveSeconds, VerifyCapture);
                    var stats = CaptureEngine.GetStats();
                    Assert.Equal((320, 240), (stats.Width, stats.Height));
                    Assert.True(stats.BufferBytes > 0);
                    Assert.True(stats.BufferSeconds >= 6, "Replay buffer did not reach steady span");
                    string diagnostics = CaptureEngine.VideoDiagnostics();
                    Assert.Contains("Windows Graphics Capture (window)", diagnostics);
                    Assert.Contains("hevc_nvenc", diagnostics);
                    Write(new { kind = "capture-diagnostics", cycle, elapsedSeconds = clock.Elapsed.TotalSeconds, diagnostics });
                    if (cycle == Cycles)
                    {
                        VerifyCapture();
                        Sample("before-save", cycle, 0, 0, 0);
                        var save = Stopwatch.StartNew();
                        Assert.Null(CaptureEngine.Save(clip, 6, "Owned synthetic WGC resource test"));
                        Write(new { kind = "save", cycle, elapsedSeconds = clock.Elapsed.TotalSeconds, saveMs = save.Elapsed.TotalMilliseconds });
                        Sample("after-save", cycle, 0, 0, 0);
                    }
                }
                finally
                {
                    var stop = Stopwatch.StartNew();
                    CaptureEngine.Stop();
                    Write(new { kind = "stop", cycle, elapsedSeconds = clock.Elapsed.TotalSeconds, stopMs = stop.Elapsed.TotalMilliseconds });
                    Sample("stopped", cycle, 0, 0, 0);
                }
                Assert.Equal(0, CaptureEngine.GetStats().Running);
                await Phase("after-stop", cycle, RecoverySeconds, () => { VerifyOwner(); AssertNoOtherRecorder(); Assert.Equal(0, CaptureEngine.GetStats().Running); });
            }
            fixture.Dispose();
            await Phase("after-window-close", 0, 5);
            // Decode/probe only after the resource sampling finishes.
            var info = await MediaInfo.ProbeAsync(clip);
            Assert.NotNull(info.Video); Assert.Equal((320, 240), (info.Video!.Width, info.Video.Height));
            Assert.Empty(info.Audio); Assert.InRange(info.Duration, 5, 8.5);
            var (code, _, error) = await Proc.RunAsync(Deps.FFmpeg!,
                ["-hide_banner", "-nostdin", "-i", clip, "-vf", "signalstats,metadata=mode=print", "-f", "null", "-"]);
            Assert.Equal(0, code);
            double Average(string key) => System.Text.RegularExpressions.Regex.Matches(error, $@"lavfi\.signalstats\.{key}=([\d.]+)")
                .Select(m => double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Average();
            double u = Average("UAVG"), v = Average("VAVG");
            Assert.True(u > 170 && v < 135, "Generated blue source chroma mismatch");
            var (decodeCode, frames, decodeError) = await Proc.RunAsync(Deps.FFmpeg!,
                ["-v", "error", "-xerror", "-i", clip, "-map", "0:v:0", "-f", "framemd5", "-"]);
            Assert.Equal(0, decodeCode); Assert.True(string.IsNullOrWhiteSpace(decodeError), decodeError);
            int distinct = frames.Split('\n').Where(line => !line.StartsWith("#") && line.Contains(','))
                .Select(line => line.Split(',')[^1].Trim()).Distinct().Count();
            Assert.True(distinct >= 2);
            var (probeCode, probeJson, probeError) = await Proc.RunAsync(Deps.FFprobe!,
                ["-v", "error", "-show_streams", "-show_frames", "-show_entries",
                 "stream=codec_name,codec_type,width,height,avg_frame_rate:frame=media_type,best_effort_timestamp_time",
                 "-of", "json", clip]);
            Assert.Equal(0, probeCode); Assert.True(string.IsNullOrWhiteSpace(probeError), probeError);
            File.WriteAllText(Path.Combine(output, "capture-ffprobe.json"), probeJson);
            using var probe = JsonDocument.Parse(probeJson);
            var stream = Assert.Single(probe.RootElement.GetProperty("streams").EnumerateArray());
            Assert.Equal("hevc", stream.GetProperty("codec_name").GetString());
            Assert.Equal("video", stream.GetProperty("codec_type").GetString());
            var times = probe.RootElement.GetProperty("frames").EnumerateArray()
                .Select(frame => double.Parse(frame.GetProperty("best_effort_timestamp_time").GetString()!,
                    System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            Assert.True(times.Length >= 2 && times.All(double.IsFinite));
            var gaps = times.Zip(times.Skip(1), (a, b) => (b - a) * 1000).ToArray();
            Assert.All(gaps, gap => Assert.True(gap >= 0, "Presentation timestamps moved backwards"));
            var sorted = gaps.Order().ToArray();
            double Percentile(double fraction) => sorted[Math.Max(0, (int)Math.Ceiling(fraction * sorted.Length) - 1)];
            int slots(double ms) => (int)Math.Round(ms * 30 / 1000);
            Write(new { kind = "saved-presentation-pacing", frames = times.Length,
                presentationFps = (times.Length - 1) / (times[^1] - times[0]),
                intervalP50Ms = Percentile(.50), intervalP95Ms = Percentile(.95),
                intervalP99Ms = Percentile(.99), intervalMaxMs = sorted[^1],
                duplicateSlots = gaps.Count(gap => slots(gap) == 0),
                skippedSlots = gaps.Sum(gap => Math.Max(0, slots(gap) - 1)),
                scope = "decoded saved PTS, not real-time arrival or display jitter" });
            using var clipFile = File.OpenRead(clip);
            Write(new { kind = "complete", source = "generated blue/dark-blue owned HWND", u, v, distinct,
                duration = info.Duration, bytes = clipFile.Length, sha256 = Convert.ToHexString(SHA256.HashData(clipFile)) });
        }

        private static string ContainedOutput()
        {
            string output = Environment.GetEnvironmentVariable("MUNINN_CAPTURE_PERF_OUTPUT") ?? "";
            Assert.True(Path.IsPathFullyQualified(output));
            output = Path.GetFullPath(output);
            Assert.StartsWith(Path.Combine(Root, "7. Evidence") + Path.DirectorySeparatorChar, output, StringComparison.OrdinalIgnoreCase);
            Assert.True(Directory.Exists(output));
            Assert.Empty(Directory.EnumerateFileSystemEntries(output));
            for (var p = new DirectoryInfo(output); p != null; p = p.Parent)
                Assert.False((p.Attributes & FileAttributes.ReparsePoint) != 0);
            return output;
        }
        private static void AssertNoOtherRecorder()
        {
            foreach (string name in new[] { "Muninn", "QuickClip", "testhost", "QuickClip.ObsHost", "Muninn.ObsHost" })
                foreach (var p in Process.GetProcessesByName(name))
                    using (p) Assert.Equal(Environment.ProcessId, p.Id);
        }

        // Same generated colour alternation and ownership as the existing
        // functional smoke; separate lifetime so the donor remains untouched.
        private sealed class GeneratedWindow(Dispatcher dispatcher, Thread thread, nint handle) : IDisposable
        {
            private bool disposed;
            internal nint Handle => handle;
            internal static GeneratedWindow Show(int x, int y)
            {
                var ready = new TaskCompletionSource<GeneratedWindow>(TaskCreationOptions.RunContinuationsAsynchronously);
                var thread = new Thread(() =>
                {
                    try
                    {
                        var brushes = new[] { new SolidColorBrush(Colors.Blue), new SolidColorBrush(Colors.DarkBlue) };
                        var window = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                            ShowInTaskbar = true, Topmost = true, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
                            Left = x, Top = y, Width = 320, Height = 240, Background = brushes[0] };
                        int n = 0;
                        EventHandler render = (_, _) => window.Background = brushes[n++ & 1];
                        CompositionTarget.Rendering += render;
                        try
                        {
                            window.Show();
                            ready.SetResult(new(Dispatcher.CurrentDispatcher, Thread.CurrentThread, new WindowInteropHelper(window).Handle));
                            Dispatcher.Run();
                        }
                        finally { CompositionTarget.Rendering -= render; window.Close(); }
                    }
                    catch (Exception ex) { ready.TrySetException(ex); }
                }) { IsBackground = true };
                thread.SetApartmentState(ApartmentState.STA); thread.Start();
                return ready.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            }
            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
                Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "Generated window did not close");
            }
        }
    }
}

// The linked production QA sampler logs capability through this tiny test-only
// adapter. No app launch, capture, or fabricated samples in the adapter.
namespace MuninnE2E
{
    internal static class Check
    {
        internal static void Log(string kind, object data) => Console.WriteLine(kind + " " + JsonSerializer.Serialize(data));
    }
}
