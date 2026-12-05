using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using QuickClip.Recording;
using QuickClip.Recording.Obs;

namespace QuickClip.Tests;

// Owner-authorized Portal app 400 only. No media files, fallback, input or settings writes.
[Collection("media")]
public sealed class OwnedPortalObsProbeTests
{
    private const string Root = @"F:\Projects\Codes\Muninn";
    private const string PortalExe = @"D:\Games\SteamLibrary\steamapps\common\Portal\hl2.exe";
    private const string PortalSha = "0DBC5FB2F27E9A5FEF519D3E05E6C8F4444986010CA1F2E9CBFB4CC1CA9F97FE";
    [DllImport("kernel32.dll")] private static extern uint GetProcessId(Microsoft.Win32.SafeHandles.SafeProcessHandle process);

    [OptInFact("QUICKCLIP_TEST_OWNER_PORTAL_OBS")]
    public async Task Owner_portal_exact_window_obs_probe()
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(AppProfile.UsesDefaultDataRoot);
        Assert.Equal("0", Environment.GetEnvironmentVariable("QUICKCLIP_TEST_CAPTURE"));
        Assert.Equal("0", Environment.GetEnvironmentVariable("QUICKCLIP_TEST_OBS_GAME_BRIDGE"));
        Assert.Equal("0", Environment.GetEnvironmentVariable("QUICKCLIP_OBS_TRIAL"));
        string output = Path.GetFullPath(Environment.GetEnvironmentVariable("MUNINN_PORTAL_OBS_OUTPUT") ?? "");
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
        using var game = Process.GetProcessById(int.Parse(Environment.GetEnvironmentVariable("MUNINN_PORTAL_PID")!));
        long created = long.Parse(Environment.GetEnvironmentVariable("MUNINN_PORTAL_CREATED")!);
        Assert.Equal(created, game.StartTime.ToFileTimeUtc());
        Assert.Equal(PortalExe, game.MainModule!.FileName, StringComparer.OrdinalIgnoreCase);
        using (var f = File.OpenRead(PortalExe)) Assert.Equal(PortalSha, Convert.ToHexString(SHA256.HashData(f)));
        game.Refresh();
        nint hwnd = game.MainWindowHandle;
        Assert.NotEqual(nint.Zero, hwnd);
        var described = ObsTargetAdmission.Describe(hwnd.ToInt64(), Win32TargetProbe.Instance);
        Assert.True(described.HasValue);
        var target = described!.Value;
        Assert.Equal((uint)game.Id, target.Pid);
        Assert.Equal(created, target.ProcessCreated);
        var owner = new WindowOwner(hwnd, target.Window.ThreadId, target.Pid, target.ProcessCreated);
        CaptureEngine.Initialize();
        var display = Monitors.CurrentPhysicalDisplay(Monitors.ForWindow(owner));
        Assert.NotNull(display);
        Assert.Equal(@"\\.\DISPLAY1", display!.Device);
        int adapter = CaptureEngine.qc_obs_display_adapter(display.Device);
        Assert.True(adapter >= 0);
        bool Current() => !game.HasExited &&
            ObsTargetAdmission.Describe(hwnd.ToInt64(), Win32TargetProbe.Instance) == target &&
            GameDetector.IsObservableOwner(owner) &&
            Monitors.CurrentPhysicalDisplay(Monitors.ForWindow(owner)) == display;
        Assert.True(Current());
        using var writer = new StreamWriter(new FileStream(Path.Combine(output, "samples.jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        var json = new JsonSerializerOptions { IncludeFields = true };
        var clock = Stopwatch.StartNew();
        void Write(object row) => writer.WriteLine(JsonSerializer.Serialize(row, json));
        Write(new { kind = "target-admitted", source = "Portal app 400", pid = game.Id, adapter, mediaSaved = false });
        ObsTrialSession? trial = null;
        bool native = false;
        try
        {
            trial = ObsTrialSession.StartBundled(owner, target, Current, 640, 360, 60, adapter, false);
            Assert.True(trial.Current && trial.TextureHandle != 0 && trial.TextureHandle != uint.MaxValue);
            int hostPid = checked((int)GetProcessId(trial.HostProcess));
            using var host = Process.GetProcessById(hostPid);
            Assert.Equal((long)trial.HostCreated, host.StartTime.ToFileTimeUtc());
            Write(new { kind = "host-gpu-frame", elapsed = clock.Elapsed.TotalSeconds, hostPid });
            var start = CaptureEngine.StartWithStatus(display.Device, "", 60, 640, 360, "hevc_nvenc", 20000, 192, 20,
                false, false, false, [], false, [],
                new() { Backend = CaptureEngine.MonitorBackend.ObsGame, Preset = CaptureEngine.NvencSpeed.BalancedP4, Diagnostics = 1 },
                display.Identity, owner, null, obsTrial: trial, obsDisplays: [display]);
            Assert.Null(start.Error);
            native = true;
            Assert.True(CaptureEngine.HasVideoOutput());
            Assert.StartsWith("OBS game capture", CaptureEngine.VideoDiagnostics());
            using var self = Process.GetCurrentProcess();
            Write(new { kind = "native-started", elapsed = clock.Elapsed.TotalSeconds });
            double last = clock.Elapsed.TotalSeconds, ac0 = self.TotalProcessorTime.TotalSeconds, hc0 = host.TotalProcessorTime.TotalSeconds;
            for (int tick = 1; tick <= 20; tick++)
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
                Write(new { kind = "sample", elapsed = now, tick, stats, ring, diagnostics = CaptureEngine.VideoDiagnostics(),
                    app = LiveResourceSampler.ReadProcessMemory(self), host = LiveResourceSampler.ReadProcessMemory(host),
                    appCpuPercent = 100*(ac-ac0)/(now-last)/Environment.ProcessorCount,
                    hostCpuPercent = 100*(hc-hc0)/(now-last)/Environment.ProcessorCount });
                last = now; ac0 = ac; hc0 = hc;
            }
            Assert.True(CaptureEngine.GetStats().BufferSeconds >= 10);
            ObsTrialSession.ReleaseOrdered(trial.Revoke, CaptureEngine.Stop, trial.Dispose);
            native = false; trial = null;
            Assert.Equal(0, CaptureEngine.GetStats().Running);
            Write(new { kind = "complete", mediaSaved = false, elapsed = clock.Elapsed.TotalSeconds });
        }
        catch (Exception ex)
        {
            Write(new { kind = "failure", elapsed = clock.Elapsed.TotalSeconds, type = ex.GetType().Name, reason = ex.Message });
            throw;
        }
        finally
        {
            try { trial?.Revoke(); if (native) CaptureEngine.Stop(); }
            finally { trial?.Dispose(); }
        }
    }
}
