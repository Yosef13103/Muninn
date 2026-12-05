using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using QuickClip.Media;
using QuickClip.Recording;
using MuninnE2E;

namespace QuickClip.Tests;

// Same synthetic D3D11 window as the standalone OBS reference; WGC only.
// Captures no other window, audio, camera, or display fallback.
[Collection("media")]
public sealed class OwnedWgcReferenceMemoryTests
{
    private const string Root = @"F:\Projects\Codes\Muninn";
    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")]
    private static extern uint WindowThread(nint hwnd, out uint pid);

    [OptInFact("QUICKCLIP_TEST_WGC_REFERENCE_MEMORY")]
    public async Task Wgc_reference_replay_and_memory_recovery()
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(AppProfile.UsesDefaultDataRoot);
        Assert.Equal("0", Environment.GetEnvironmentVariable("QUICKCLIP_TEST_CAPTURE"));
        Assert.Equal("0", Environment.GetEnvironmentVariable("QUICKCLIP_TEST_OBS_GAME_BRIDGE"));
        Assert.Equal("0", Environment.GetEnvironmentVariable("QUICKCLIP_OBS_TRIAL"));
        string output = Path.GetFullPath(Environment.GetEnvironmentVariable("MUNINN_WGC_REFERENCE_OUTPUT") ?? "");
        Assert.StartsWith(Path.Combine(Root, "7. Evidence") + Path.DirectorySeparatorChar, output, StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        for (var dir = new DirectoryInfo(output); dir != null; dir = dir.Parent)
            Assert.False((dir.Attributes & FileAttributes.ReparsePoint) != 0);
        using var admission = File.Open(Path.Combine(Root, @"4. Shared\Locks\native-preview-admission.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var runtime = File.Open(Path.Combine(Root, @"4. Shared\Locks\native-preview-runtime.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        foreach (string name in new[] { "Muninn", "QuickClip", "testhost", "Muninn.ObsHost", "QuickClip.ObsHost", "obs64", "MuninnObsFixture" })
            foreach (var p in Process.GetProcessesByName(name))
                using (p) Assert.Equal(Environment.ProcessId, p.Id);
        admission.Dispose();
        string fixturePath = Path.Combine(Root, @"7. Evidence\vii-obs-build-1203\MuninnObsFixture.exe");
        using (var f = File.OpenRead(fixturePath))
            Assert.Equal("19A6E0829FC9982D4CEF9A1D345EBA4F4E384F5F7C8B42E78002E45B2927F88F", Convert.ToHexString(SHA256.HashData(f)));
        using (var f = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "QuickClipCapture.dll")))
            Assert.Equal("F6082B9767070F0E4788D9B60F666E4D39D797E9C52529EFB938ACE887B30E9D", Convert.ToHexString(SHA256.HashData(f)));
        using var writer = new StreamWriter(new FileStream(Path.Combine(output, "samples.jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        var json = new JsonSerializerOptions { IncludeFields = true };
        var clock = Stopwatch.StartNew();
        void Write(object row) => writer.WriteLine(JsonSerializer.Serialize(row, json));
        using var self = Process.GetCurrentProcess();
        using var gpu = new OwnedGpuTrace(self.Id);
        var bytes = new byte[CaptureEngine.RecordingPreviewCapacity];
        double last = clock.Elapsed.TotalSeconds, cpu0 = self.TotalProcessorTime.TotalSeconds;
        void Sample(string phase, int cycle, int tick)
        {
            self.Refresh();
            double now = clock.Elapsed.TotalSeconds, cpu = self.TotalProcessorTime.TotalSeconds;
            var ring = CaptureEngine.TryGetReplayMemoryStats(out var r) ? r : (CaptureEngine.ReplayMemoryStats?)null;
            if (ring is { } active) Assert.Equal(0, active.AudioPackets);
            Write(new { kind = "sample", phase, cycle, tick, elapsed = now,
                cpuPercent = now > last ? 100*(cpu-cpu0)/(now-last)/Environment.ProcessorCount : (double?)null,
                process = LiveResourceSampler.ReadProcessMemory(self),
                gc = ProcessMemorySample.Capture(), gpu = gpu.Sample(), ring,
                handles = self.HandleCount, threads = self.Threads.Count, stats = CaptureEngine.GetStats() });
            last = now; cpu0 = cpu;
        }
        async Task Phase(string phase, int cycle, int seconds, Action? verify = null)
        {
            var elapsed = Stopwatch.StartNew();
            for (int tick = 1; tick <= seconds; tick++)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, tick - elapsed.Elapsed.TotalSeconds)));
                verify?.Invoke(); Sample(phase, cycle, tick);
            }
        }
        CaptureEngine.Initialize();
        Assert.Equal(0, CaptureEngine.GetStats().Running);
        Write(new { kind = "configuration", source = "pinned generated D3D11 window", backend = "GameWindowGraphics",
            width = 640, height = 360, fps = 60, encoder = "hevc_nvenc", videoKbps = 20000, bufferSeconds = 20,
            camera = false, audio = false, fallback = false, cycles = 3, liveSeconds = 32, recoverySeconds = 12 });
        await Phase("before-fixture", 0, 5);
        using var scope = new ExportProcessScope();
        using var fixture = Process.Start(new ProcessStartInfo(fixturePath) { UseShellExecute = false, WorkingDirectory = output })!;
        scope.Attach(fixture);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => { fixture.Refresh(); return fixture.HasExited || fixture.MainWindowHandle != 0; }, TimeSpan.FromSeconds(10)));
            Assert.False(fixture.HasExited);
            nint hwnd = fixture.MainWindowHandle;
            Assert.NotEqual(nint.Zero, hwnd);
            Assert.Equal("Muninn VII OBS Fixture", fixture.MainWindowTitle);
            uint thread = WindowThread(hwnd, out uint pid);
            Assert.NotEqual(0u, thread);
            Assert.Equal((uint)fixture.Id, pid);
            var owner = new WindowOwner(hwnd, thread, pid, ProcessScan.StartTime(pid));
            Assert.True(owner.Started > 0 && GameDetector.IsCurrent(owner));
            var device = Monitors.ForWindow(owner);
            Assert.Equal(@"\\.\DISPLAY1", device);
            var display = Assert.Single(Monitors.List(), m => m.DeviceName == device);
            Assert.False(string.IsNullOrWhiteSpace(display.CaptureIdentity));
            void VerifyOwner()
            {
                Assert.False(fixture.HasExited);
                Assert.Equal(thread, WindowThread(hwnd, out uint current));
                Assert.Equal(pid, current);
                Assert.True(GameDetector.IsCurrent(owner));
                Assert.Equal(device, Monitors.ForWindow(owner));
            }
            void VerifyActive()
            {
                VerifyOwner();
                Assert.Equal(1, CaptureEngine.GetStats().Running);
                Assert.Equal(CaptureEngine.VideoLoss.None, CaptureEngine.VideoSourceLoss());
            }
            await Phase("fixture-only", 0, 5, VerifyOwner);
            string clip = Path.Combine(output, "generated-wgc.mp4");
            for (int cycle = 1; cycle <= 3; cycle++)
            {
                VerifyOwner();
                Assert.Equal(0, CaptureEngine.GetStats().Running);
                bool native = false;
                try
                {
                    var started = CaptureEngine.StartWithStatus(display.DeviceName, "", 60, 640, 360, "hevc_nvenc", 20000, 192, 20,
                        false, false, false, [], false, [],
                        new() { Backend = CaptureEngine.MonitorBackend.GameWindowGraphics, Preset = CaptureEngine.NvencSpeed.BalancedP4, Diagnostics = 1 },
                        display.CaptureIdentity, owner, null);
                    Assert.Null(started.Error); Assert.False(started.WindowUnavailable);
                    native = true;
                    Assert.StartsWith("Windows Graphics Capture (window)", CaptureEngine.VideoDiagnostics());
                    await Phase("recording", cycle, 32, VerifyActive);
                    var stats = CaptureEngine.GetStats();
                    Assert.Equal((640,360), (stats.Width,stats.Height));
                    Assert.True(stats.BufferSeconds >= 18 && stats.BufferBytes > 0);
                    Write(new { kind = "diagnostics", cycle, diagnostics = CaptureEngine.VideoDiagnostics() });
                    if (cycle == 3)
                    {
                        var save = Stopwatch.StartNew();
                        Assert.Null(CaptureEngine.Save(clip, 20, "Generated WGC replay reference"));
                        Write(new { kind = "save", cycle, milliseconds = save.Elapsed.TotalMilliseconds });
                        Sample("after-save", cycle, 0);
                    }
                }
                finally { if (native) CaptureEngine.Stop(); }
                Assert.Equal(0, CaptureEngine.GetStats().Running);
                await Phase("recovery", cycle, 12, VerifyOwner);
            }
            await Phase("long-recovery", 3, 15, VerifyOwner);
            var media = await MediaInfo.ProbeAsync(clip);
            Assert.NotNull(media.Video);
            Assert.Equal((640,360), (media.Video!.Width, media.Video.Height));
            Assert.Empty(media.Audio);
            Assert.InRange(media.Duration, 18, 22);
            var (code, frames, error) = await Proc.RunAsync(Deps.FFmpeg!, ["-v","error","-xerror","-i",clip,"-map","0:v:0","-f","framemd5","-"]);
            Assert.Equal(0, code);
            Assert.True(string.IsNullOrWhiteSpace(error), error);
            var data = frames.Split('\n').Where(line => !line.StartsWith("#") && line.Contains(',')).ToArray();
            int distinct = data.Select(line => line.Split(',')[^1].Trim()).Distinct().Count();
            Assert.True(distinct >= 10, "Generated source did not produce changing frames");
            using var file = File.OpenRead(clip);
            Write(new { kind = "complete", distinct, frames = data.Length, media.Duration, sha256 = Convert.ToHexString(SHA256.HashData(file)) });
        }
        catch (Exception ex)
        {
            Write(new { kind = "failure", reason = ex.Message });
            throw;
        }
        finally
        {
            if (!fixture.HasExited) { fixture.CloseMainWindow(); fixture.WaitForExit(3000); }
        }
    }
}
