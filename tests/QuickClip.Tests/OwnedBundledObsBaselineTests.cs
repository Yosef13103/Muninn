using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using QuickClip.Media;
using QuickClip.Recording;
using QuickClip.Recording.Obs;
using MuninnE2E;

namespace QuickClip.Tests;

[Collection("media")]
public sealed class OwnedBundledObsBaselineTests
{
    private const string Root = @"F:\Projects\Codes\Muninn";
    [DllImport("kernel32.dll")] private static extern uint GetProcessId(Microsoft.Win32.SafeHandles.SafeProcessHandle process);

    // Production bundled route, not the refused legacy diagnostic. Only the
    // pinned generated D3D11 window on the explicitly authorized primary display.
    [OptInFact("QUICKCLIP_TEST_BUNDLED_OBS_BASELINE")]
    public async Task Bundled_obs_exact_generated_d3d11_window()
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(AppProfile.UsesDefaultDataRoot);
        Assert.Equal("0", Environment.GetEnvironmentVariable("QUICKCLIP_TEST_CAPTURE"));
        Assert.Equal("0", Environment.GetEnvironmentVariable("QUICKCLIP_TEST_OBS_GAME_BRIDGE"));
        Assert.Equal("0", Environment.GetEnvironmentVariable("QUICKCLIP_OBS_TRIAL"));
        string output = Path.GetFullPath(Environment.GetEnvironmentVariable("MUNINN_BUNDLED_OBS_BASELINE_OUTPUT") ?? "");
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
        using (var file = File.OpenRead(fixturePath))
            Assert.Equal("19A6E0829FC9982D4CEF9A1D345EBA4F4E384F5F7C8B42E78002E45B2927F88F", Convert.ToHexString(SHA256.HashData(file)));
        using (var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "QuickClipCapture.dll")))
            Assert.Equal("3B66E4F4F0D29EF6F16F6A18E47812E7DA729DFA33D68631B61DF7B9E85F1C44", Convert.ToHexString(SHA256.HashData(file)));
        using var writer = new StreamWriter(new FileStream(Path.Combine(output, "samples.jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        var json = new JsonSerializerOptions { IncludeFields = true };
        var clock = Stopwatch.StartNew();
        void Write(object row) => writer.WriteLine(JsonSerializer.Serialize(row, json));
        Write(new { kind = "configuration", source = "pinned generated D3D11 window", backend = "ObsGame",
            width = 640, height = 360, fps = 60, encoder = "hevc_nvenc", videoKbps = 20000, bufferSeconds = 20,
            camera = false, audio = false, fallback = false });
        using var self = Process.GetCurrentProcess();
        using var gpu = new OwnedGpuTrace(self.Id);
        Write(new { kind = "idle", memory = ProcessMemorySample.Capture(), gpu = gpu.Sample() });
        using var scope = new ExportProcessScope();
        using var fixture = Process.Start(new ProcessStartInfo(fixturePath) { UseShellExecute = false, WorkingDirectory = output })!;
        scope.Attach(fixture);
        ObsTrialSession? trial = null;
        bool native = false;
        try
        {
            Assert.True(SpinWait.SpinUntil(() => { fixture.Refresh(); return fixture.HasExited || fixture.MainWindowHandle != 0; }, TimeSpan.FromSeconds(10)));
            Assert.False(fixture.HasExited);
            nint hwnd = fixture.MainWindowHandle;
            Assert.NotEqual(nint.Zero, hwnd);
            Assert.Equal("Muninn VII OBS Fixture", fixture.MainWindowTitle);
            var described = ObsTargetAdmission.Describe(hwnd.ToInt64(), Win32TargetProbe.Instance);
            Assert.True(described.HasValue);
            var target = described!.Value;
            Assert.Equal((uint)fixture.Id, target.Pid);
            Assert.Equal(fixture.StartTime.ToFileTimeUtc(), target.ProcessCreated);
            var owner = new WindowOwner(hwnd, target.Window.ThreadId, target.Pid, target.ProcessCreated);
            CaptureEngine.Initialize();
            var display = Monitors.CurrentPhysicalDisplay(Monitors.ForWindow(owner));
            Assert.NotNull(display);
            Assert.Equal(@"\\.\DISPLAY1", display!.Device);
            int adapter = CaptureEngine.qc_obs_display_adapter(display.Device);
            Assert.True(adapter >= 0);
            bool Current() => !fixture.HasExited &&
                ObsTargetAdmission.Describe(hwnd.ToInt64(), Win32TargetProbe.Instance) == target &&
                GameDetector.IsObservableOwner(owner) &&
                Monitors.CurrentPhysicalDisplay(Monitors.ForWindow(owner)) == display;
            Assert.True(Current());
            Write(new { kind = "target-admitted", elapsed = clock.Elapsed.TotalSeconds, adapter, fixturePid = fixture.Id });
            trial = ObsTrialSession.StartBundled(owner, target, Current, 640, 360, 60, adapter, false);
            Assert.True(trial.Current && trial.TextureHandle != 0 && trial.TextureHandle != uint.MaxValue);
            int hostPid = checked((int)GetProcessId(trial.HostProcess));
            using var host = Process.GetProcessById(hostPid);
            Assert.Equal((long)trial.HostCreated, host.StartTime.ToFileTimeUtc());
            using var hostGpu = new OwnedGpuTrace(hostPid);
            Write(new { kind = "host-gpu-frame", elapsed = clock.Elapsed.TotalSeconds, hostPid });
            var start = CaptureEngine.StartWithStatus(display.Device, "", 60, 640, 360, "hevc_nvenc", 20000, 192, 20,
                false, false, false, [], false, [],
                new() { Backend = CaptureEngine.MonitorBackend.ObsGame, Preset = CaptureEngine.NvencSpeed.BalancedP4, Diagnostics = 1 },
                display.Identity, owner, null, obsTrial: trial, obsDisplays: [display]);
            Assert.Null(start.Error);
            native = true;
            Assert.True(CaptureEngine.HasVideoOutput());
            Write(new { kind = "native-started", elapsed = clock.Elapsed.TotalSeconds });
            double last = clock.Elapsed.TotalSeconds, ac0 = self.TotalProcessorTime.TotalSeconds, hc0 = host.TotalProcessorTime.TotalSeconds;
            for (int tick = 1; tick <= 30; tick++)
            {
                await Task.Delay(1000);
                Assert.True(Current() && trial.Current);
                Assert.Equal(CaptureEngine.VideoLoss.None, CaptureEngine.VideoSourceLoss());
                self.Refresh(); host.Refresh();
                double now = clock.Elapsed.TotalSeconds, ac = self.TotalProcessorTime.TotalSeconds, hc = host.TotalProcessorTime.TotalSeconds;
                var stats = CaptureEngine.GetStats();
                Assert.Equal(1, stats.Running);
                CaptureEngine.ReplayMemoryStats? ring = CaptureEngine.TryGetReplayMemoryStats(out var memory) ? memory : null;
                if (ring is { } r) Assert.Equal(0, r.AudioPackets);
                var hm = LiveResourceSampler.ReadProcessMemory(host);
                Write(new { kind = "sample", elapsed = now, tick, stats, ring, app = ProcessMemorySample.Capture(),
                    appPrivateResident = LiveResourceSampler.ReadProcessMemory(self).PrivateWorkingSetBytes,
                    appCpuPercent = 100*(ac-ac0)/(now-last)/Environment.ProcessorCount,
                    hostCpuPercent = 100*(hc-hc0)/(now-last)/Environment.ProcessorCount,
                    hostMemory = new { hm.PrivateBytes, hm.WorkingSetBytes, hm.PrivateWorkingSetBytes },
                    appGpu = gpu.Sample(), hostGpu = hostGpu.Sample() });
                last = now; ac0 = ac; hc0 = hc;
            }
            Assert.True(CaptureEngine.GetStats().BufferSeconds >= 18);
            string clip = Path.Combine(output, "generated-obs.mp4");
            var save = Stopwatch.StartNew();
            Assert.Null(CaptureEngine.Save(clip, 10, "Generated OBS baseline"));
            Write(new { kind = "save", milliseconds = save.Elapsed.TotalMilliseconds });
            ObsTrialSession.ReleaseOrdered(trial.Revoke, CaptureEngine.Stop, trial.Dispose);
            native = false; trial = null;
            for (int tick = 1; tick <= 10; tick++)
            {
                await Task.Delay(1000);
                Assert.Equal(0, CaptureEngine.GetStats().Running);
                Write(new { kind = "recovery", tick, memory = ProcessMemorySample.Capture(), gpu = gpu.Sample() });
            }
            var media = await MediaInfo.ProbeAsync(clip);
            Assert.NotNull(media.Video);
            Assert.Equal((640,360), (media.Video!.Width, media.Video.Height));
            Assert.Empty(media.Audio);
            Assert.InRange(media.Duration, 9, 12);
            var (code, frames, error) = await Proc.RunAsync(Deps.FFmpeg!, ["-v","error","-xerror","-i",clip,"-map","0:v:0","-f","framemd5","-"]);
            Assert.Equal(0, code);
            Assert.True(string.IsNullOrWhiteSpace(error), error);
            int distinct = frames.Split('\n').Where(line => !line.StartsWith("#") && line.Contains(',')).Select(line => line.Split(',')[^1].Trim()).Distinct().Count();
            Assert.True(distinct >= 10, "Generated changing D3D11 source did not produce changing frames");
            using var clipFile = File.OpenRead(clip);
            Write(new { kind = "complete", distinct, media.Duration, sha256 = Convert.ToHexString(SHA256.HashData(clipFile)) });
        }
        catch (Exception ex)
        {
            Write(new { kind = "failure", elapsed = clock.Elapsed.TotalSeconds, type = ex.GetType().Name, reason = ex.Message });
            throw;
        }
        finally
        {
            try { trial?.Revoke(); if (native) CaptureEngine.Stop(); }
            finally
            {
                try { trial?.Dispose(); }
                finally { if (!fixture.HasExited) { fixture.CloseMainWindow(); fixture.WaitForExit(3000); } }
            }
        }
    }
}
