using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using QuickClip.Media;
using QuickClip.Recording;
using QuickClip.Recording.Obs;

namespace QuickClip.Tests;

/// <summary>
/// Live A/V synchronization and stem isolation through the real capture graph, using only generated processes:
/// the AvSyncFixture "av" window (frame-ID tiles, Game chirps locked to marker frames) and two audio-only "tone"
/// processes (Chat, Music). Stems are strict process-loopback INCLUDE captures of exactly those child processes
/// (CaptureEngine.TestArmFixtureAudio); no system mix, owner endpoint, microphone, camera or cursor is recorded,
/// and markers render at -80 dBFS by default. The saved MKV is decoded (video tiles + AAC stems) and compared with
/// the fixtures' own reference logs. Parent-run only: physical display DISPLAY1, idle desktop, pinned fixture.
/// </summary>
[Collection("media")]
public sealed class XiLiveAvSyncTests
{
    private const string Root = @"F:\Projects\Codes\Muninn";
    private const string Evidence = Root + @"\7. Evidence\xii-quickclip-parity-audit-20261206";
    // RunSeconds is only the fixtures' upper bound; the test stops them through a stop file.
    private const int Width = 1920, Height = 1080, Fps = 60, FixtureFps = 120, PeriodMs = 1000, RunSeconds = 180, SaveSeconds = 20;

    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Size, Tick; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref Input info);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint hwnd, System.Text.StringBuilder text, int count);
    [DllImport("kernel32.dll")] private static extern uint GetProcessId(Microsoft.Win32.SafeHandles.SafeProcessHandle process);

    private static bool Idle()
    {
        // Explicit owner-present opt-in for only the pinned generated WGC window test.
        // All identity, scope, lock, locked-desktop and process-audio guards still apply.
        if (Env("MUNINN_X_OWNER_PRESENT_WGC") == "1" && Env("MUNINN_X_ROUTE") == "wgc" &&
            string.Equals(Env("MUNINN_X_AV_FIXTURE"), @"F:\Projects\Codes\Muninn\5. Data\Fixtures\xi-av-1207\native-draw\AvSyncFixture.exe", StringComparison.OrdinalIgnoreCase) &&
            Env("MUNINN_X_AV_FIXTURE_SHA256") == "4F34D9495DB89BA244D12352615DB1F6732785568D2E4ADA74EB9ACF6A065825")
            return true;
        var i = new Input { Size = (uint)Marshal.SizeOf<Input>() };
        return GetLastInputInfo(ref i) && unchecked((uint)Environment.TickCount - i.Tick) >= 120000;
    }
    private static bool Locked() { var ps = Process.GetProcessesByName("LogonUI"); try { return ps.Length != 0; } finally { foreach (var p in ps) p.Dispose(); } }
    private static string WindowTitle(nint hwnd) { var b = new System.Text.StringBuilder(256); return GetWindowTextW(hwnd, b, b.Capacity) > 0 ? b.ToString() : ""; }
    private static string Env(string name, string fallback = "") => Environment.GetEnvironmentVariable(name) ?? fallback;
    private static double EnvDouble(string name, double fallback) =>
        double.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;

    private static Process Launch(ExportProcessScope scope, string exe, string output, string tag, IEnumerable<string> args)
    {
        var info = new ProcessStartInfo(exe) { WorkingDirectory = output, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in args) info.ArgumentList.Add(a);
        foreach (string n in new[] { "APPDATA", "LOCALAPPDATA", "TEMP", "TMP" })
        {
            string sub = Directory.CreateDirectory(Path.Combine(output, tag + "-" + n)).FullName;
            info.Environment[n] = sub;
        }
        var p = Process.Start(info)!;
        try { scope.Attach(p); return p; }
        catch { if (!p.HasExited) p.Kill(); p.Dispose(); throw; }
    }

    [OptInFact("MUNINN_TEST_LIVE_AV_SYNC")]
    public async Task Generated_stems_stay_isolated_and_in_sync_through_live_capture_and_save()
    {
        Assert.True(AppProfile.IsPersonal && !AppProfile.UsesDefaultDataRoot && AppSettings.SaveDisabled && Idle() && !Locked());
        Assert.True(CaptureEngine.IsAvailable && Deps.FFmpeg != null && Deps.FFprobe != null);
        string output = Path.GetFullPath(Env("MUNINN_X_OUTPUT"));
        Assert.StartsWith(Evidence + Path.DirectorySeparatorChar, output, StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        for (DirectoryInfo? d = new(output); d != null; d = d.Parent) Assert.False((d.Attributes & FileAttributes.ReparsePoint) != 0);
        string fixture = Env("MUNINN_X_AV_FIXTURE"), fixtureHash = Env("MUNINN_X_AV_FIXTURE_SHA256");
        Assert.True(Path.IsPathFullyQualified(fixture));
        Assert.Matches("^[0-9A-F]{64}$", fixtureHash);
        using var fixturePin = File.Open(fixture, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.Equal(fixtureHash, Convert.ToHexString(SHA256.HashData(fixturePin)));
        string route = Env("MUNINN_X_ROUTE", "wgc");
        Assert.Contains(route, new[] { "wgc", "obs-off", "stock-off", "stock-shmem", "stock-bitblt" });
        double amplitude = EnvDouble("MUNINN_X_AV_AMPLITUDE", 1e-4);
        Assert.InRange(amplitude, 1e-5, 1e-3);
        double skewBoundMs = EnvDouble("MUNINN_X_AV_SKEW_MS", 100), jitterBoundMs = EnvDouble("MUNINN_X_AV_JITTER_MS", 20),
            stemBoundMs = EnvDouble("MUNINN_X_AV_STEM_MS", 20), leakBoundDb = EnvDouble("MUNINN_X_AV_LEAK_DB", -30);
        foreach (string n in new[] { "Muninn", "QuickClip", "Muninn.ObsHost", "QuickClip.ObsHost", "obs64", "workload", "AvSyncFixture",
            "Terraria", "Godot_v4.7.2-stable_win64", "GLTFSample_DX12", "LogonUI" })
            foreach (var p in Process.GetProcessesByName(n)) using (p) Assert.Fail("Competing runtime " + n);
        using var admission = File.Open(Path.Combine(Root, @"4. Shared\Locks\native-preview-admission.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var runtime = File.Open(Path.Combine(Root, @"4. Shared\Locks\native-preview-runtime.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        using var writer = new StreamWriter(new FileStream(Path.Combine(output, "samples.jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        var json = new JsonSerializerOptions { IncludeFields = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
        object gate = new();
        void Write(object x) { lock (gate) writer.WriteLine(JsonSerializer.Serialize(x, json)); }
        string encoder = Env("MUNINN_X_ENCODER", "hevc_nvenc");
        int videoKbps = (int)EnvDouble("MUNINN_X_VIDEO_KBPS", 20000);
        Assert.Contains(encoder, new[] { "hevc_nvenc", "h264_nvenc" });
        Write(new { kind = "configuration", route, width = Width, height = Height, fps = Fps, fixtureFps = FixtureFps, periodMs = PeriodMs,
            saveSeconds = SaveSeconds, amplitude, fixtureSha256 = fixtureHash, encoder, videoKbps, audioKbps = 192,
            stems = AvSyncOracle.StemTitles, ownerEndpoints = false, microphone = false, cursor = false, camera = false });

        string title = "MuninnAV-" + Guid.NewGuid().ToString("N");
        string Log(string stem) => Path.Combine(output, "fixture-" + stem + ".jsonl");
        string amp = amplitude.ToString("R", CultureInfo.InvariantCulture);
        using var scope = new ExportProcessScope();
        using var av = Launch(scope, fixture, output, "av", ["av", Width.ToString(), Height.ToString(), FixtureFps.ToString(),
            RunSeconds.ToString(), PeriodMs.ToString(), amp, title, Log("game")]);
        using var chat = Launch(scope, fixture, output, "chat", ["tone", "1", RunSeconds.ToString(), PeriodMs.ToString(), "250", amp, Log("chat")]);
        using var music = Launch(scope, fixture, output, "music", ["tone", "2", RunSeconds.ToString(), PeriodMs.ToString(), "500", amp, Log("music")]);
        var outputs = new[] { av, chat, music }.Select(p => (Out: p.StandardOutput.ReadToEndAsync(), Err: p.StandardError.ReadToEndAsync())).ToArray();
        var clock = Stopwatch.StartNew();
        ObsTrialSession? trial = null;
        bool native = false;
        string? refusal = null;
        try
        {
            nint hwnd;
            while (true)
            {
                av.Refresh();
                Assert.True(Idle() && !Locked() && !av.HasExited && !chat.HasExited && !music.HasExited && clock.Elapsed.TotalSeconds < 20, "Fixture readiness");
                if (av.MainWindowHandle != 0 && av.MainWindowTitle == title) { hwnd = av.MainWindowHandle; break; }
                await Task.Delay(100);
            }
            Assert.True(string.Equals(av.MainModule?.FileName, fixture, StringComparison.OrdinalIgnoreCase));
            var t = ObsTargetAdmission.Describe(hwnd.ToInt64(), Win32TargetProbe.Instance) ?? throw new InvalidOperationException("Target admission refused");
            Assert.Equal((uint)av.Id, t.Pid);
            Assert.Equal(av.StartTime.ToFileTimeUtc(), t.ProcessCreated);
            var owner = new WindowOwner(hwnd, t.Window.ThreadId, t.Pid, t.ProcessCreated);
            var display = Monitors.CurrentPhysicalDisplay(Monitors.ForWindow(owner)) ?? throw new InvalidOperationException("No physical display");
            Assert.Equal(@"\\.\DISPLAY1", display.Device);
            Assert.True(GetClientRect(hwnd, out var client));
            int clientWidth = client.Right - client.Left, clientHeight = client.Bottom - client.Top;
            string? Refusal() => !Idle() ? "idle" : Locked() ? "locked" : av.HasExited || chat.HasExited || music.HasExited ? "exited" :
                ObsTargetAdmission.Describe(hwnd.ToInt64(), Win32TargetProbe.Instance) != t ? "target" :
                WindowTitle(hwnd) != title ? "title" : !GameDetector.IsObservableOwner(owner) ? "owner" :
                Monitors.CurrentPhysicalDisplay(Monitors.ForWindow(owner)) != display ? "display" :
                !GetClientRect(hwnd, out var c) || c.Right - c.Left != clientWidth || c.Bottom - c.Top != clientHeight ? "client-size" : null;
            bool Current()
            {
                if (Refusal() is not { } reason) return true;
                Interlocked.CompareExchange(ref refusal, reason, null);
                return false;
            }
            Assert.True(Current());
            Write(new { kind = "target-admitted", pid = av.Id, chatPid = chat.Id, musicPid = music.Id, clientWidth, clientHeight, elapsed = clock.Elapsed.TotalSeconds });
            if (route is "stock-off" or "stock-shmem" or "stock-bitblt")
            {
                using (var stock = new XiStockObsReference(output, Current))
                {
                    await stock.Start(av, hwnd, title, route, Width, Height, Fps);
                    Write(new { kind = "stock-ready", pid = stock.Process.Id, route });
                    var measure = Stopwatch.StartNew();
                    while (measure.Elapsed.TotalSeconds < SaveSeconds + 6)
                    {
                        Assert.True(Current() && !stock.Process.HasExited);
                        await Task.Delay(100);
                    }
                    stock.BeginSave(1);
                    var saving = Stopwatch.StartNew();
                    while (!stock.Saved(1))
                    {
                        Assert.True(Current() && !stock.Process.HasExited && saving.Elapsed.TotalSeconds < 15);
                        await Task.Delay(100);
                    }
                    await stock.Stop();
                }
                foreach (string stem in new[] { "game", "chat", "music" }) File.WriteAllText(Log(stem) + ".stop", "stop");
                foreach (var p in new[] { av, chat, music })
                {
                    Assert.True(await Task.Run(() => p.WaitForExit(15000)));
                    Assert.Equal(0, p.ExitCode);
                }
                string stockClip = Assert.Single(Directory.GetFiles(Path.Combine(output,"media"),"*.mkv",SearchOption.AllDirectories));
                await AnalyzeStockVideo(stockClip, output, Write);
                Write(new { kind = "complete", elapsed = clock.Elapsed.TotalSeconds });
                return;
            }
            admission.Dispose();
            CaptureEngine.Initialize();
            Assert.Equal(0, CaptureEngine.GetStats().Running);

            if (route == "obs-off")
            {
                int adapter = CaptureEngine.qc_obs_display_adapter(display.Device);
                Assert.True(adapter >= 0);
                trial = ObsTrialSession.StartBundled(owner, t, Current, Width, Height, Fps, adapter, false, false);
                Write(new { kind = "hook-ready", hookFrameIntervalNs = trial.HookFrameIntervalNs });
            }
            // Armed immediately before the start that consumes it (one-shot, 30 s).
            Assert.True(CaptureEngine.TestArmFixtureAudio([((uint)av.Id, av.StartTime.ToFileTimeUtc()),
                ((uint)chat.Id, chat.StartTime.ToFileTimeUtc()), ((uint)music.Id, music.StartTime.ToFileTimeUtc())]));
            CaptureEngine.StartResult start;
            try
            {
                var backend = trial == null ? CaptureEngine.MonitorBackend.GameWindowGraphics : CaptureEngine.MonitorBackend.ObsGame;
                start = CaptureEngine.StartWithStatus(display.Device, "", Fps, Width, Height, encoder, videoKbps, 192, 40,
                    false, false, false, [], false, [], new() { Backend = backend, Preset = CaptureEngine.NvencSpeed.BalancedP4, Diagnostics = 1 },
                    display.Identity, owner, null, obsTrial: trial, obsDisplays: trial == null ? null : [display]);
            }
            finally { CaptureEngine.TestArmFixtureAudio([]); }
            Assert.True(start.Error == null, "Native start failed: " + start.Error);
            native = true;
            var readiness = Stopwatch.StartNew();
            while (!CaptureEngine.HasVideoOutput())
            {
                Assert.True(Current(), "Authorization changed before first frame: " + refusal);
                Assert.True(readiness.Elapsed.TotalSeconds < 10, "No encoded frame: " + CaptureEngine.VideoDiagnostics());
                await Task.Delay(50);
            }
            Write(new { kind = "video-ready", milliseconds = readiness.Elapsed.TotalMilliseconds, diagnostics = CaptureEngine.VideoDiagnostics() });
            void Verify()
            {
                Assert.True(Current(), "Exact target or local idle authorization changed: " + refusal);
                Assert.Equal(1, CaptureEngine.GetStats().Running);
                Assert.Equal(CaptureEngine.VideoLoss.None, CaptureEngine.VideoSourceLoss());
                if (trial != null) Assert.True(trial.Current);
            }
            Assert.Equal(96, System.Runtime.InteropServices.Marshal.SizeOf<CaptureEngine.ObsContentHealth>());
            int healthReads = 0;
            bool probeCompleted = false;
            for (int i = 0; i < SaveSeconds + 6; i++)
            {
                Verify();
                var health = CaptureEngine.ReadObsContentHealth();
                if (trial == null) Assert.Null(health);
                else if (health is { } snapshot)
                {
                    Assert.InRange(snapshot.PublicationAgeUs, 0, 750_000);
                    Assert.True(snapshot.Session > 0 && snapshot.Source > 0);
                    Assert.InRange((int)snapshot.State, 0, (int)CaptureEngine.ObsContentState.DeliveryStall);
                    healthReads++;
                    Write(new { kind = "obs-health", snapshot });
                    if (!probeCompleted && Env("MUNINN_X_WGC_MOTION_PROBE") == "1" &&
                        snapshot.State == CaptureEngine.ObsContentState.SuspectStatic && snapshot.StaticUs >= 3_000_000)
                    {
                        // Product frozen-hook confirmation: bounded same-window WGC motion bracketed by two OBS readings.
                        var target = new CaptureRecoveryPolicy.Target(new(snapshot.Session, snapshot.Source, snapshot.Generation), owner, display.Identity);
                        async Task<CaptureRecoveryPolicy.Reading> ReadNow()
                        {
                            for (int attempt = 0; attempt < 10; ++attempt)
                            {
                                Verify();
                                if (CaptureEngine.ReadObsContentHealth() is { } h) return new(target, Environment.TickCount64 * 1000, h);
                                await Task.Delay(10);
                            }
                            throw new Xunit.Sdk.XunitException("No OBS health reading");
                        }
                        var wrong = target with { Owner = owner with { Started = owner.Started + 1 } };
                        Assert.Null(await Task.Run(() => CaptureEngine.ProbeWindowMotion(wrong, GameCaptureSessions.ContentProbeDurationMs)));
                        Write(new { kind = "wgc-motion-refused", wrongCreationStamp = true });
                        var before = await ReadNow();
                        var motion = await Task.Run(() => CaptureEngine.ProbeWindowMotion(target, GameCaptureSessions.ContentProbeDurationMs));
                        var after = await ReadNow();
                        Assert.True(motion.HasValue, "Product WGC motion probe refused the exact authorized window");
                        var verdict = CaptureRecoveryPolicy.Assess(target, after.ReadUs, true, true, false, after, null, before, motion);
                        Write(new { kind = "wgc-motion-comparison", before = before.Health, after = after.Health,
                            motion = motion is { } m ? new { m.StartedUs, m.FinishedUs, m.Samples, m.Changes, m.Complete } : null, verdict = verdict.ToString() });
                        Assert.True(motion.Value.Samples >= 8 && motion.Value.Changes >= 2, "Fixture window did not change during the probe");
                        Assert.Equal(CaptureRecoveryPolicy.Verdict.ConfirmedStaleContent, verdict);
                        probeCompleted = true;
                    }
                }
                Write(new { kind = "sample", elapsed = clock.Elapsed.TotalSeconds, stats = CaptureEngine.GetStats(),
                    ring = CaptureEngine.TryGetReplayMemoryStats(out var ring) ? ring : (CaptureEngine.ReplayMemoryStats?)null });
                await Task.Delay(1000);
            }
            Verify();
            if (trial != null) Assert.True(healthReads > 0, "No fresh OBS health publication");
            if (Env("MUNINN_X_WGC_MOTION_PROBE") == "1") Assert.True(probeCompleted, "No concurrent motion comparison");
            string clip = Path.Combine(output, "av-sync.mkv");
            var save = Stopwatch.StartNew();
            Assert.Null(await Task.Run(() => CaptureEngine.Save(clip, SaveSeconds, "Generated A/V sync fixture")));
            Write(new { kind = "saved", milliseconds = save.Elapsed.TotalMilliseconds, bytes = new FileInfo(clip).Length,
                stats = CaptureEngine.GetStats(), diagnostics = CaptureEngine.VideoDiagnostics() });
            if (Env("MUNINN_X_STRESS") == "1" && trial == null)
            {
                // Opt-in engine-level save stress on the same owned fixture, after the A/V-sync clip is safe on disk.
                async Task<object> Probe(string path)
                {
                    if (!File.Exists(path)) return new { exists = false };
                    var mi = await MediaInfo.ProbeAsync(path, localOnly: true);
                    var (c, _, e) = await Proc.RunAsync(Deps.FFmpeg!, ["-v", "error", "-xerror", "-i", path, "-map", "0:v:0", "-f", "null", "-"]);
                    return new { exists = true, bytes = new FileInfo(path).Length, duration = mi.Duration, video = mi.Video != null, audio = mi.Audio.Count, decodeExit = c, decodeError = e.Trim() };
                }
                // 1. Four overlapping saves of different lengths against the live ring.
                var wall = Stopwatch.StartNew();
                var specs = new[] { 5, 10, 15, 20 };
                var runs = await Task.WhenAll(specs.Select(sec => Task.Run(() =>
                {
                    string path = Path.Combine(output, $"concurrent-{sec}s.mkv");
                    var sw = Stopwatch.StartNew();
                    string? err = CaptureEngine.Save(path, sec, "Concurrent stress " + sec);
                    return (sec, path, err, ms: sw.Elapsed.TotalMilliseconds);
                })));
                Write(new { kind = "concurrent-saves", wallMs = wall.Elapsed.TotalMilliseconds, running = CaptureEngine.GetStats().Running });
                foreach (var run in runs)
                {
                    var probe = await Probe(run.path);
                    Write(new { kind = "concurrent-save", seconds = run.sec, error = run.err, ms = run.ms, probe });
                    Assert.Null(run.err);
                }
                // 2. Stop while a save is pending: either a complete decodable clip or no file, never a partial one.
                string pendingClip = Path.Combine(output, "stop-while-saving.mkv");
                var pending = Task.Run(() => CaptureEngine.Save(pendingClip, SaveSeconds, "Stop while saving"));
                int stopDelayMs = (int)EnvDouble("MUNINN_X_STOP_DELAY_MS", 3);
                await Task.Delay(stopDelayMs);
                var stopWatch = Stopwatch.StartNew();
                CaptureEngine.Stop();
                double stopMs = stopWatch.Elapsed.TotalMilliseconds;
                string? pendingError = await pending;
                native = false;
                var pendingProbe = await Probe(pendingClip);
                Write(new { kind = "stop-while-saving", stopDelayMs, stopMs, saveError = pendingError, probe = pendingProbe });
                Assert.Equal(0, CaptureEngine.GetStats().Running);
                if (pendingError == null) Assert.True(File.Exists(pendingClip)); else Assert.False(File.Exists(pendingClip), "Failed save left a file");
                // 3. Source loss: restart on the same owned window, then close it and time the engine's detection.
                Assert.True(CaptureEngine.TestArmFixtureAudio([((uint)av.Id, av.StartTime.ToFileTimeUtc()),
                    ((uint)chat.Id, chat.StartTime.ToFileTimeUtc()), ((uint)music.Id, music.StartTime.ToFileTimeUtc())]));
                CaptureEngine.StartResult again;
                try
                {
                    again = CaptureEngine.StartWithStatus(display.Device, "", Fps, Width, Height, encoder, videoKbps, 192, 40,
                        false, false, false, [], false, [], new() { Backend = CaptureEngine.MonitorBackend.GameWindowGraphics, Preset = CaptureEngine.NvencSpeed.BalancedP4, Diagnostics = 1 },
                        display.Identity, owner, null);
                }
                finally { CaptureEngine.TestArmFixtureAudio([]); }
                Assert.True(again.Error == null, "Restart failed: " + again.Error);
                native = true;
                var ready2 = Stopwatch.StartNew();
                while (!CaptureEngine.HasVideoOutput()) { Assert.True(ready2.Elapsed.TotalSeconds < 10); await Task.Delay(20); }
                Write(new { kind = "restart-ready", ms = ready2.Elapsed.TotalMilliseconds });
                await Task.Delay(4000);
                Assert.Equal(CaptureEngine.VideoLoss.None, CaptureEngine.VideoSourceLoss());
                File.WriteAllText(Log("game") + ".stop", "stop");   // the fixture closes its window gracefully
                var lossWatch = Stopwatch.StartNew();
                while (CaptureEngine.VideoSourceLoss() == CaptureEngine.VideoLoss.None && lossWatch.Elapsed.TotalSeconds < 15) await Task.Delay(5);
                var lossKind = CaptureEngine.VideoSourceLoss();
                Write(new { kind = "source-loss", ms = lossWatch.Elapsed.TotalMilliseconds, loss = lossKind.ToString(), running = CaptureEngine.GetStats().Running });
                Assert.NotEqual(CaptureEngine.VideoLoss.None, lossKind);
                string afterLoss = Path.Combine(output, "after-loss.mkv");
                string? lossSaveError = await Task.Run(() => CaptureEngine.Save(afterLoss, 3, "After source loss"));
                Write(new { kind = "save-after-loss", error = lossSaveError, probe = await Probe(afterLoss) });
                var lossStop = Stopwatch.StartNew();
                CaptureEngine.Stop();
                native = false;
                Write(new { kind = "stop-after-loss", ms = lossStop.Elapsed.TotalMilliseconds, running = CaptureEngine.GetStats().Running });
                Assert.Equal(0, CaptureEngine.GetStats().Running);
            }
            if (trial != null)
            {
                ObsTrialSession.ReleaseOrdered(trial.Revoke, CaptureEngine.Stop, trial.Dispose);
                Write(new { kind = "producer-pacing", lines = trial.ProducerPacingLines });
                trial = null;
            }
            else CaptureEngine.Stop();
            native = false;
            Assert.Null(CaptureEngine.ReadObsContentHealth());
            // Graceful fixture stop: each polls "<log>.stop" and exits 0 after closing its stream.
            foreach (string stem in new[] { "game", "chat", "music" }) File.WriteAllText(Log(stem) + ".stop", "stop");
            foreach (var p in new[] { av, chat, music })
            {
                Assert.True(await Task.Run(() => p.WaitForExit(15000)), "Fixture did not stop");
                Assert.Equal(0, p.ExitCode);
            }

            await Analyze(clip, output, Write, skewBoundMs, jitterBoundMs, stemBoundMs, leakBoundDb);
            Write(new { kind = "complete", elapsed = clock.Elapsed.TotalSeconds });
        }
        catch (Exception ex)
        {
            Write(new { kind = "failure", type = ex.GetType().Name, reason = ex.Message, authorizationRefusal = Volatile.Read(ref refusal) });
            throw;
        }
        finally
        {
            if (route is not ("stock-off" or "stock-shmem" or "stock-bitblt")) CaptureEngine.TestArmFixtureAudio([]);
            try { trial?.Revoke(); if (native) CaptureEngine.Stop(); }
            finally
            {
                trial?.Dispose();
                foreach (var p in new[] { av, chat, music })
                    if (!p.HasExited) { p.CloseMainWindow(); if (!p.WaitForExit(3000)) { p.Kill(); p.WaitForExit(); } }
                string[] tags = ["av", "chat", "music"];
                for (int i = 0; i < 3; i++)
                {
                    File.WriteAllText(Path.Combine(output, tags[i] + ".stdout.log"), await outputs[i].Out);
                    File.WriteAllText(Path.Combine(output, tags[i] + ".stderr.log"), await outputs[i].Err);
                }
                Write(new { kind = "cleanup", exits = new[] { av.ExitCode, chat.ExitCode, music.ExitCode }, localIdle = Idle() });
            }
        }
    }

    private static async Task<string> Ffmpeg(params string[] args)
    {
        var (code, stdout, stderr) = await Proc.RunAsync(Deps.FFmpeg!, ["-hide_banner", "-nostdin", "-v", "error", .. args]);
        Assert.True(code == 0, stderr);
        return stdout;
    }

    private static async Task AnalyzeStockVideo(string clip,string output,Action<object> write)
    {
        var info = await MediaInfo.ProbeAsync(clip, localOnly:true);
        Assert.NotNull(info.Video);
        Assert.Equal((Width,Height),(info.Video!.Width,info.Video.Height));
        var (code,probe,err) = await Proc.RunAsync(Deps.FFprobe!, ["-v","error","-select_streams","v:0","-show_entries","frame=best_effort_timestamp_time","-of","csv=p=0",clip]);
        Assert.True(code==0,err);
        var pts = probe.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Select(s=>double.Parse(s.TrimEnd(','),NumberStyles.Float,CultureInfo.InvariantCulture)).ToArray();
        string tiles=Path.Combine(output,"stock-tiles.gray");
        await Ffmpeg("-copyts","-i",clip,"-map","0:v:0","-vf",$"crop={AvSyncOracle.StripWidth}:{AvSyncOracle.StripHeight}:0:0,format=gray","-fps_mode","passthrough","-f","rawvideo",tiles);
        const int frameBytes=AvSyncOracle.StripWidth*AvSyncOracle.StripHeight;
        byte[] strip=await File.ReadAllBytesAsync(tiles);
        Assert.Equal((long)pts.Length*frameBytes,strip.LongLength);
        var ids=new List<int>();int repeated=0,backwards=0,undecoded=0;
        for(int i=0;i<pts.Length;i++)
        {
            if(AvSyncOracle.DecodeFrameId(strip.AsSpan(i*frameBytes,frameBytes),AvSyncOracle.StripWidth) is not {} id){undecoded++;continue;}
            if(ids.Count>0 && id==ids[^1])repeated++;
            else if(ids.Count>0 && id<ids[^1])backwards++;
            ids.Add(id);
        }
        File.Delete(tiles);
        var receipt=new {kind="stock-video",decodedFrames=pts.Length,distinct=ids.Distinct().Count(),repeated,backwards,undecoded,firstId=ids.FirstOrDefault(),lastId=ids.LastOrDefault(),clip,sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(clip))),audioComparison=false};
        File.WriteAllText(Path.Combine(output,"stock-video-receipt.json"),JsonSerializer.Serialize(receipt,new JsonSerializerOptions{WriteIndented=true}));
        write(receipt);
        Assert.Equal(0,backwards);
        Assert.True(receipt.distinct >= (SaveSeconds-1)*Fps*0.9,$"Only {receipt.distinct} distinct stock frames");
    }

    private static async Task Analyze(string clip, string output, Action<object> write,
        double skewBoundMs, double jitterBoundMs, double stemBoundMs, double leakBoundDb)
    {
        var info = await MediaInfo.ProbeAsync(clip, localOnly: true);
        Assert.NotNull(info.Video);
        Assert.Equal((Width, Height), (info.Video!.Width, info.Video.Height));
        // Stream 0 is the generated listening mix; the stems follow in fixture order.
        Assert.Equal(["Game", "Chat", "Music"], info.Audio.Skip(1).Select(a => a.DisplayName));
        Assert.True(info.Audio[0].IsPlaybackMix);

        // Video: absolute PTS per decoded frame and the ID tile strip of the same frames.
        var (code, probe, err) = await Proc.RunAsync(Deps.FFprobe!, ["-v", "error", "-select_streams", "v:0",
            "-show_entries", "frame=best_effort_timestamp_time", "-of", "csv=p=0", clip]);
        Assert.True(code == 0, err);
        var pts = probe.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => double.Parse(s.TrimEnd(','), NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
        string tiles = Path.Combine(output, "tiles.gray");
        await Ffmpeg("-copyts", "-i", clip, "-map", "0:v:0", "-vf",
            $"crop={AvSyncOracle.StripWidth}:{AvSyncOracle.StripHeight}:0:0,format=gray", "-fps_mode", "passthrough", "-f", "rawvideo", tiles);
        byte[] strips = await File.ReadAllBytesAsync(tiles);
        const int frameBytes = AvSyncOracle.StripWidth * AvSyncOracle.StripHeight;
        Assert.Equal(pts.Length, strips.Length / frameBytes);
        var video = new List<AvSyncOracle.VideoFrame>();
        int undecoded = 0, repeated = 0, backwards = 0;
        for (int i = 0; i < pts.Length; i++)
        {
            if (AvSyncOracle.DecodeFrameId(strips.AsSpan(i * frameBytes, frameBytes), AvSyncOracle.StripWidth) is not { } id) { undecoded++; continue; }
            if (video.Count > 0 && id == video[^1].Id) repeated++;
            else if (video.Count > 0 && id < video[^1].Id) backwards++;
            else video.Add(new(pts[i], id));
        }
        File.Delete(tiles);

        // Audio: each stem on the container's absolute timeline (silence-padded from t = 0).
        var pcm = new float[3][];
        for (int stem = 0; stem < 3; stem++)
        {
            string raw = Path.Combine(output, $"stem-{stem}.f32");
            await Ffmpeg("-copyts", "-i", clip, "-map", $"0:a:{stem + 1}", "-af", $"aresample={AvSyncOracle.Rate}:first_pts=0",
                "-ac", "1", "-f", "f32le", raw);
            byte[] bytes = await File.ReadAllBytesAsync(raw);
            pcm[stem] = MemoryMarshal.Cast<byte, float>(bytes).ToArray();
            File.Delete(raw);
        }
        var onsets = Enumerable.Range(0, 3).Select(stem => AvSyncOracle.FindOnsets(pcm[stem], stem)).ToArray();

        var log = new AvSyncOracle.FixtureLog();
        foreach (string stem in new[] { "game", "chat", "music" })
            AvSyncOracle.FixtureLog.Read(File.ReadLines(Path.Combine(output, "fixture-" + stem + ".jsonl")), log);
        var game = AvSyncOracle.GameSkews(log, video, onsets[0]);
        var chat = AvSyncOracle.StemOffsets(log, 1, game, onsets[1]);
        var music = AvSyncOracle.StemOffsets(log, 2, game, onsets[2]);
        var leakage = new double[3, 3];
        for (int owner = 0; owner < 3; owner++)
            for (int other = 0; other < 3; other++)
                // A burst that coincides with the other stem's own burst measures that stem, not leakage. The
                // Game marker period follows the fixture frame rate, so it drifts across the 1 s tone stems.
                leakage[owner, other] = owner == other ? 0 : AvSyncOracle.LeakageDb(pcm[owner], pcm[other],
                    onsets[owner].Where(b => !onsets[other].Any(o => Math.Abs(o.Sample - b.Sample) < AvSyncOracle.Rate / 10)).ToArray());
        var skew = AvSyncOracle.Summarize(game.Select(g => g.Skew));
        var fixtureOffset = AvSyncOracle.Summarize(game.Select(g => g.FixtureOffset));
        var chatOffset = AvSyncOracle.Summarize(chat.Select(c => c.Offset));
        var musicOffset = AvSyncOracle.Summarize(music.Select(c => c.Offset));
        var gaps = video.Zip(video.Skip(1), (a, b) => b.Pts - a.Pts).ToArray();
        var receipt = new
        {
            kind = "av-sync",
            definition = "skew = (decoded Game onset - decoded PTS of the recorded marker frame) - (fixture endpoint-clock time of the burst's first sample - fixture QPC after Present of that frame); positive = audio later than video",
            video = new { decodedFrames = pts.Length, identified = video.Count, undecoded, repeated, backwards,
                maxPtsGapMs = gaps.Length == 0 ? double.NaN : gaps.Max() * 1000, firstId = video.FirstOrDefault().Id, lastId = video.LastOrDefault().Id },
            onsets = onsets.Select((o, i) => new { stem = AvSyncOracle.StemTitles[i], count = o.Count,
                minCorrelation = o.Count == 0 ? double.NaN : o.Min(x => x.Correlation), medianAmplitude = AvSyncOracle.Summarize(o.Select(x => x.Amplitude)).Median }).ToArray(),
            gameSkewMs = Scale(skew), fixtureAudioLeadMs = Scale(fixtureOffset), chatOffsetMs = Scale(chatOffset), musicOffsetMs = Scale(musicOffset),
            leakageDb = Enumerable.Range(0, 3).Select(o => Enumerable.Range(0, 3).Select(x => leakage[o, x]).ToArray()).ToArray(),
            perMarker = game.Select(g => new { g.K, g.Frame, pts = g.Pts, onset = g.Onset, skewMs = g.Skew * 1000 }).ToArray(),
            bounds = new { skewBoundMs, jitterBoundMs, stemBoundMs, leakBoundDb },
        };
        File.WriteAllText(Path.Combine(output, "av-sync-receipt.json"), JsonSerializer.Serialize(receipt,
            new JsonSerializerOptions { WriteIndented = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals }));
        write(new { kind = "av-sync", skewMedianMs = skew.Median * 1000, skewSpreadMs = (skew.P95 - skew.P05) * 1000, markers = skew.Count,
            chatMedianMs = chatOffset.Median * 1000, musicMedianMs = musicOffset.Median * 1000 });

        // Structural truth first, then the bounded A/V claims (parent may tighten via environment).
        Assert.Equal(0, backwards);
        Assert.True(video.Count >= (SaveSeconds - 1) * Fps * 0.9, $"Only {video.Count} identified frames");
        // The Game marker is tied to a frame count, not wall time. The fixture paces with sleep_until, so under the
        // default 15.6 ms timer granularity it renders ~97 fps instead of FixtureFps and its markers are ~1.24 s apart.
        // Ground truth is therefore the marker frames the fixture logged inside the decoded frame-id range.
        int expectedGame = video.Count == 0 ? 0 : log.Markers.Count(m => m.Stem == 0 && m.Frame >= video[0].Id && m.Frame <= video[^1].Id);
        Assert.True(expectedGame >= 8, $"Fixture logged only {expectedGame} Game markers inside the decoded clip");
        int needGame = Math.Min(SaveSeconds - 3, expectedGame - 1);
        for (int stem = 0; stem < 3; stem++)
            Assert.True(onsets[stem].Count >= (stem == 0 ? needGame : SaveSeconds - 3), $"{AvSyncOracle.StemTitles[stem]} markers found: {onsets[stem].Count} (fixture logged {expectedGame} Game markers in the clip)");
        Assert.True(game.Count >= Math.Min(SaveSeconds - 4, needGame), $"Paired Game markers: {game.Count}");
        Assert.True(chat.Count >= SaveSeconds - 4 && music.Count >= SaveSeconds - 4, $"Paired Chat/Music markers: {chat.Count}/{music.Count}");
        for (int owner = 0; owner < 3; owner++)
            for (int other = 0; other < 3; other++)
                if (owner != other) Assert.True(leakage[owner, other] <= leakBoundDb, $"{AvSyncOracle.StemTitles[other]} carries {leakage[owner, other]:0.0} dB of {AvSyncOracle.StemTitles[owner]}");
        Assert.True(Math.Abs(skew.Median) * 1000 <= skewBoundMs, $"Median A/V skew {AvSyncOracle.Ms(skew.Median)} ms");
        Assert.True((skew.P95 - skew.P05) * 1000 <= jitterBoundMs, $"A/V skew spread {AvSyncOracle.Ms(skew.P95 - skew.P05)} ms");
        Assert.True(Math.Abs(chatOffset.Median) * 1000 <= stemBoundMs && Math.Abs(musicOffset.Median) * 1000 <= stemBoundMs,
            $"Stem offsets Chat {AvSyncOracle.Ms(chatOffset.Median)} ms, Music {AvSyncOracle.Ms(musicOffset.Median)} ms");
    }

    private static object Scale(AvSyncOracle.Summary s) =>
        new { s.Count, median = s.Median * 1000, p05 = s.P05 * 1000, p95 = s.P95 * 1000, min = s.Min * 1000, max = s.Max * 1000, stdDev = s.StdDev * 1000 };
}
