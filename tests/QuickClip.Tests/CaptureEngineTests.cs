using System.Windows.Media;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.Tests;

/// <summary>
/// Records the main monitor for a few seconds through the native engine and checks the saved clip's streams (never
/// what they show). Needs a GPU encoder; on machines without one the tests pass without doing anything.
/// </summary>
[Collection("media")]
public sealed class CaptureEngineTests(MediaFixture media, Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void Authorized_replay_discards_native_packets_on_stall_or_source_loss()
    {
        if (Environment.GetEnvironmentVariable("QUICKCLIP_CI") == "1") Assert.True(CaptureEngine.IsAvailable);
        if (!CaptureEngine.IsAvailable) return;
        CaptureEngine.Initialize();
        Assert.True(CaptureEngine.TestAuthorizedVideoInvalidation(stall: true));
        Assert.True(CaptureEngine.TestAuthorizedVideoInvalidation(stall: false));
    }

    [Fact]
    public void Process_loopback_folds_7_1_to_stereo_with_BS775_weights_and_drops_LFE()
    {
        if (Environment.GetEnvironmentVariable("QUICKCLIP_CI") == "1") Assert.True(CaptureEngine.IsAvailable);
        if (!CaptureEngine.IsAvailable) return;
        //                 FL   FR   FC   LFE  BL   BR   SL   SR
        float[] surround = [0.1f, 0.2f, 0.4f, 9f, 0.3f, 0.05f, 0.2f, 0.1f,
                            0f, 0f, 0f, 1f, 0f, 0f, 0f, 0f];
        var stereo = CaptureEngine.TestDownmix71(surround);
        const float k = 0.70710677f;
        Assert.Equal(4, stereo.Length);
        Assert.Equal(0.1f + k * 0.4f + k * (0.3f + 0.2f), stereo[0], 5);
        Assert.Equal(0.2f + k * 0.4f + k * (0.05f + 0.1f), stereo[1], 5);
        Assert.Equal(0f, stereo[2]);
        Assert.Equal(0f, stereo[3]);
    }

    /// <summary>
    /// The real Windows round trip: this process plays generated noise at -80 dB and captures only its own process
    /// tree through process loopback (nothing else on the machine is captured). Proves the 19041 gate on this build.
    /// </summary>
    [OptInFact("QUICKCLIP_TEST_PROCESS_LOOPBACK")]
    public void Process_loopback_captures_this_processes_generated_audio()
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        var probe = CaptureEngine.TestProcessLoopback(0, include: true, milliseconds: 1500, amplitude: 1e-4f);
        output.WriteLine($"build {probe.Build} gate {probe.Gate} activate 0x{probe.Activate:X8} initialize 0x{probe.Initialize:X8} " +
            $"start 0x{probe.Start:X8} read 0x{probe.Read:X8} packets {probe.Packets} nonzero {probe.NonzeroPackets} peak {probe.Peak:G3}");
        Assert.True(probe.Build >= 19041);
        Assert.Equal(1, probe.Gate);
        Assert.Equal(0, probe.Activate);
        Assert.Equal(0, probe.Initialize);
        Assert.Equal(0, probe.Start);
        Assert.Equal(0, probe.Read);
        Assert.True(probe.NonzeroPackets > 0);
        Assert.InRange(probe.Peak, 1e-6f, 1e-3f);
    }

    [Theory]
    [InlineData((int)CaptureEngine.MonitorBackend.GameWindowGraphics, true)]
    [InlineData((int)CaptureEngine.MonitorBackend.GameWindowGraphics, false)]
    [InlineData((int)CaptureEngine.MonitorBackend.GameDisplayFallback, true)]
    [InlineData((int)CaptureEngine.MonitorBackend.GameDisplayFallback, false)]
    public void Authorized_game_backends_clear_synthetic_video_and_audio_on_loss(int backend, bool stall)
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        Assert.True(CaptureEngine.TestGameVideoInvalidation((CaptureEngine.MonitorBackend)backend, stall));
    }

    [Theory]
    [InlineData(unchecked((int)0x80070057), true)] // E_INVALIDARG
    [InlineData(unchecked((int)0x80004001), true)] // E_NOTIMPL
    [InlineData(unchecked((int)0x80070032), true)] // ERROR_NOT_SUPPORTED
    [InlineData(unchecked((int)0x80070005), false)] // E_ACCESSDENIED
    [InlineData(unchecked((int)0x8007000E), false)] // E_OUTOFMEMORY
    [InlineData(unchecked((int)0x80004005), false)] // E_FAIL
    [InlineData(0, false)]
    public void Only_specific_item_acquisition_refusals_allow_fallback(int hr, bool refused)
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        Assert.Equal(refused, CaptureEngine.TestWindowItemRefusal(hr));
    }

    [Fact]
    public void Display_dimensions_use_physical_source_modes_and_report_all_apis()
    {
        Assert.Equal((1920, 1080), Monitors.PhysicalSize(2400, 1350, 1920, 1080));
        Assert.Equal((3440, 1440), Monitors.PhysicalSize(3440, 1440, 0, 0));
        Assert.Equal((1080, 1920), Monitors.PhysicalSize(1350, 2400, 1080, 1920));
        if (!CaptureEngine.IsAvailable) return;
        CaptureEngine.Initialize();
        output.WriteLine(Monitors.Diagnostics());
        Assert.All(Monitors.List(), m => Assert.True(m.Width > 0 && m.Height > 0));
    }

    [Fact]
    public void Game_source_requires_a_verified_window_and_fixed_authorized_backend()
    {
        if (Environment.GetEnvironmentVariable("QUICKCLIP_CI") == "1") Assert.True(CaptureEngine.IsAvailable);
        if (!CaptureEngine.IsAvailable) return;
        CaptureEngine.Initialize();
        var owner = new WindowOwner(IntPtr.Zero, 10, 20, 30);
        CaptureEngine.StartResult Start(WindowOwner? game, CaptureEngine.MonitorBackend backend, string? identity = "fixture-identity") =>
            CaptureEngine.StartWithStatus("fixture-display", "", 30, 320, 240, "libx264", 2000,
                RecordingPresets.AudioKbps, 10, false, false, false, [], false, [],
                new() { Backend = backend }, identity, game, null);
        Assert.Equal("Authorized capture requires a named physical display and a fixed source.",
            Start(owner, CaptureEngine.MonitorBackend.MonitorOnlyGraphics).Error);
        foreach (var backend in new[] { CaptureEngine.MonitorBackend.MonitorOnlyDuplication,
            CaptureEngine.MonitorBackend.GameWindowGraphics, CaptureEngine.MonitorBackend.GameDisplayFallback })
        {
            Assert.Equal(new CaptureEngine.StartResult("The game window and its authorized display could not be verified."), Start(owner, backend));
        }
        foreach (var backend in new[] { CaptureEngine.MonitorBackend.GameWindowGraphics, CaptureEngine.MonitorBackend.GameDisplayFallback })
        {
            Assert.False(Start(null, backend).WindowUnavailable);
            Assert.NotNull(Start(null, backend).Error);
            Assert.NotNull(Start(owner with { Handle = new IntPtr(1) }, backend, identity: null).Error);
        }
    }

    [OptInFact("QUICKCLIP_TEST_CAPTURE")]
    public async Task Duplication_scales_on_GPU_and_saves_valid_video_only_clip()
    {
        CaptureEngine.Initialize();
        var monitor = Monitors.List().First(m => m.IsPrimary);
        var size = RecordingPresets.OutputSize(monitor.Width, monitor.Height, 720);
        Assert.Null(CaptureEngine.Start(monitor.DeviceName, "", 60, size.Width, size.Height, "hevc_nvenc", 6000,
            192, 5, false, false, false, [], false, [], new() { Backend = CaptureEngine.MonitorBackend.DesktopDuplication, Diagnostics = 1 }));
        var path = media.Out("gpu-scaled.mp4");
        try
        {
            await Task.Delay(5500);
            string diagnostics = CaptureEngine.VideoDiagnostics();
            output.WriteLine(diagnostics);
            Assert.Contains("Desktop Duplication", diagnostics);
            Assert.Contains("6000 kbps target", diagnostics);
            Assert.Contains("same-slot rejects", diagnostics);
            Assert.Contains("replay insertion", diagnostics);
            Assert.InRange(CaptureEngine.GetStats().Fps, 50, 65);
            Assert.Null(CaptureEngine.Save(path, 2, "GPU scaling smoke"));
        }
        finally { CaptureEngine.Stop(); }
        var info = await MediaInfo.ProbeAsync(path);
        Assert.Equal((size.Width, size.Height), (info.Video!.Width, info.Video.Height));
        Assert.Empty(info.Audio);
        Assert.InRange(info.Duration, 1.8, 3.5);
        // Decode all frames, catching invalid stream parameters and bad NVENC surfaces.
        await MediaFixture.Run(["-v", "error", "-i", path, "-f", "null", "-"]);
    }

    [Fact]
    public void Lists_both_endpoint_flows_and_rejects_duplicate_ids_before_starting_capture()
    {
        if (Environment.GetEnvironmentVariable("QUICKCLIP_CI") == "1")
            Assert.True(CaptureEngine.IsAvailable, "Strict CI requires the bundled native capture DLL.");
        if (!CaptureEngine.IsAvailable) return;
        CaptureEngine.Initialize();
        var endpoints = CaptureEngine.EnumAudioEndpoints();
        Assert.All(endpoints, endpoint =>
        {
            Assert.False(string.IsNullOrWhiteSpace(endpoint.Id));
            Assert.True(Enum.IsDefined(endpoint.Flow));
        });
        Assert.Equal(endpoints.Count, endpoints.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(CaptureEngine.EnumMicrophones().Select(e => e.Id), endpoints
            .Where(e => e.Flow == EndpointFlow.Microphone).Take(32).Select(e => e.Id));
        output.WriteLine("Windows reports {0} playback and {1} capture endpoints.",
            endpoints.Count(e => e.Flow == EndpointFlow.Playback), endpoints.Count(e => e.Flow == EndpointFlow.Microphone));

        var duplicate = new EndpointTrack(EndpointFlow.Playback, "explicit-device", "Game");
        var error = CaptureEngine.Start("missing monitor", "", 30, 0, 0, "libx264", 2000,
            RecordingPresets.AudioKbps, 10, false, false, false, [], false, [duplicate, duplicate with { Label = "Chat" }]);
        Assert.Equal("An audio endpoint can only be recorded once.", error);
    }

    [OptInFact("QUICKCLIP_TEST_CAPTURE")]
    public async Task Explicit_endpoint_tracks_are_named_ordered_and_do_not_include_desktop()
    {
        Assert.True(CaptureEngine.IsAvailable, "Native capture DLL is required.");
        CaptureEngine.Initialize();
        var encoder = RecordingPresets.DefaultEncoder(await VideoEncoders.GetAvailableAsync());
        Assert.NotNull(encoder);
        var monitor = Monitors.List().First(m => m.IsPrimary);
        var playback = CaptureEngine.EnumAudioEndpoints().First(e => e.Flow == EndpointFlow.Playback && e.IsDefault);
        EndpointTrack[] tracks =
        [
            new(EndpointFlow.Playback, playback.Id, "Game"),
            new(EndpointFlow.Playback, "test-device-is-unavailable", "Chat"),
            new(EndpointFlow.Microphone, "test-mic-is-unavailable", "Mic"),
        ];
        Assert.Null(CaptureEngine.Start(monitor.DeviceName, "", 30, 0, 0, encoder.Id, 4000,
            RecordingPresets.AudioKbps, 10, false, false, false, [], false, tracks));

        string clip = media.Out("explicit-endpoints.mp4");
        CaptureEngine.ReplaySpan span = default;
        try
        {
            await Task.Delay(1500);
            CaptureEngine.TestPlayNoise(2100, 0.07f);
            await Task.Delay(2600);
            var position = CaptureEngine.GetReplayPosition();
            Assert.NotNull(position);
            Assert.True(position.Value.Sequence > 0);
            CaptureEngine.ReplayAnchor[] anchors = [new() { Sequence = position.Value.Sequence, OffsetUs = -1 }];
            Assert.Null(await Task.Run(() => CaptureEngine.SaveReplay(clip, 2, "Endpoint test", position.Value, true, anchors, out span)));
            Assert.InRange(anchors[0].OffsetUs, 0, span.DurationUs - 1);
        }
        finally
        {
            CaptureEngine.Stop();
        }
        var info = await MediaInfo.ProbeAsync(clip);
        Assert.Equal([ExportBuilder.FullMixTitle, "Game", "Chat", "Mic"], info.Audio.Select(a => a.DisplayName));
        Assert.Equal(["Game", "Chat", "Mic"], info.Audio.Skip(1).Select(a => a.DisplayName));
        Assert.InRange(span.DurationUs, 950_000, 2_050_000);
        Assert.InRange(Math.Abs(info.Duration - span.DurationUs / 1e6), 0, 0.15);
        double game = await MediaFixture.BandLevel(clip, 1, 2000);
        double chat = await MediaFixture.BandLevel(clip, 2, 2000);
        Assert.True(game > -65 && game - chat > 20, $"Game {game:0.0} dB, unavailable Chat {chat:0.0} dB.");
    }

    [OptInFact("QUICKCLIP_TEST_CAPTURE")]
    public async Task Records_and_saves_a_clip_with_named_audio_tracks()
    {
        if (!CaptureEngine.IsAvailable) return;
        CaptureEngine.Initialize();
        var encoder = RecordingPresets.DefaultEncoder(await VideoEncoders.GetAvailableAsync());
        var monitor = Monitors.List().FirstOrDefault(m => m.IsPrimary);
        if (encoder == null || monitor == null) return; // no GPU encoder, or no screen (a disconnected remote session)

        // The 16:9 center (all of a 16:9 monitor) at its own size: Desktop Duplication, which sends frames at a steady
        // rate even when the screen doesn't change, so the clip's length doesn't depend on what's on screen.
        var area = RecordingPresets.Area(monitor.Width, monitor.Height, "16:9");
        var (w, h) = (area.Width, area.Height);
        var captureStarted = DateTimeOffset.UtcNow.AddSeconds(-1);
        string? error = CaptureEngine.Start(monitor.DeviceName, "16:9", 30, 0, 0, encoder.Id,
            RecordingPresets.VideoKbps(RecordingQuality.Low, w, h, 30, encoder.Family), RecordingPresets.AudioKbps,
            bufferSeconds: 10, cursor: true, splitChat: true, splitMusic: true, mics: [new("", "Mic")], separateMics: false);
        Assert.Null(error);
        string clip = media.Out("engine-clip.mp4");
        try
        {
            // Keyframes can be irregular for a moment after the encoder starts; keep that out of the saved 2 s.
            await Task.Delay(3000);
            // Switch Desktop to recording app by app (as with a chat and a music app running) mid-capture.
            uint self = (uint)Environment.ProcessId;
            var explorer = ProcessScan.Snapshot().FirstOrDefault(p => p.ExeName.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase));
            CaptureEngine.SetAudioProcesses(new AudioRouting.Plan(0, [self], [], explorer.Pid != 0 ? [explorer.Pid] : []));
            await Task.Delay(2000);
            var stats = CaptureEngine.GetStats();
            Assert.Equal(1, stats.Running);
            Assert.True(stats.BufferBytes > 0);
            Assert.Null(await Task.Run(() => CaptureEngine.Save(clip, 2, "Test")));
        }
        finally
        {
            CaptureEngine.Stop();
        }

        var info = await MediaInfo.ProbeAsync(clip);
        Assert.Equal(encoder.Family, info.Video!.Codec);
        Assert.Equal((w, h), (info.Video.Width, info.Video.Height));
        Assert.InRange(info.Duration, 1.9, 3.2); // starts on the keyframe before the 2 s mark
        Assert.NotNull(info.EmbeddedCreationTime);
        Assert.InRange(info.EmbeddedCreationTime.Value, captureStarted, DateTimeOffset.UtcNow);
        Assert.Equal([ExportBuilder.FullMixTitle, "Desktop", "Chat", "Music", "Mic"], info.Audio.Select(a => a.DisplayName));
        Assert.Equal(4, info.Audio.Count - 1);
        File.Delete(clip);
    }

    [CaptureTheory]
    [InlineData(true, new[] { "Desktop", "Mic (Yeti)", "Mic (Headset)" })]
    [InlineData(false, new[] { "Desktop", "Mic" })]
    public async Task Several_microphones_record_on_their_own_tracks_or_one_shared_track(bool separate, string[] tracks)
    {
        if (!CaptureEngine.IsAvailable) return;
        CaptureEngine.Initialize();
        var encoder = RecordingPresets.DefaultEncoder(await VideoEncoders.GetAvailableAsync());
        var monitor = Monitors.List().FirstOrDefault(m => m.IsPrimary);
        if (encoder == null || monitor == null) return; // no GPU encoder, or no screen (a disconnected remote session)

        // The second microphone isn't there, so its track stays silent the way an unplugged one's does.
        var area = RecordingPresets.Area(monitor.Width, monitor.Height, "16:9");
        Assert.Null(CaptureEngine.Start(monitor.DeviceName, "16:9", 30, 0, 0, encoder.Id,
            RecordingPresets.VideoKbps(RecordingQuality.Low, area.Width, area.Height, 30, encoder.Family), RecordingPresets.AudioKbps,
            bufferSeconds: 10, cursor: true, splitChat: false, splitMusic: false,
            mics: [new("", "Mic (Yeti)"), new(@"{0.0.1.00000000}.{not-a-real-microphone}", "Mic (Headset)")], separateMics: separate));
        string clip = media.Out($"engine-mics-{separate}.mp4");
        try
        {
            await Task.Delay(2500);
            Assert.Null(await Task.Run(() => CaptureEngine.Save(clip, 1, "Test")));
        }
        finally
        {
            CaptureEngine.Stop();
        }

        var info = await MediaInfo.ProbeAsync(clip);
        Assert.Equal([ExportBuilder.FullMixTitle, .. tracks], info.Audio.Select(a => a.DisplayName));
        Assert.Equal(tracks, info.Audio.Skip(1).Select(a => a.DisplayName));
        Assert.All(info.Audio, a => Assert.Equal("aac", a.Codec));
        File.Delete(clip);
    }

    /// <summary>
    /// With a chat and a music app, Desktop is everything but the chat app, less the music app's sound subtracted
    /// sample for sample. Here this test is the "music app", playing noise at -80 dB (too quiet to hear), and a
    /// sleeping process stands in for the chat app: the noise has to be on Music and gone from Desktop.
    /// </summary>
    [OptInFact("QUICKCLIP_TEST_CAPTURE")]
    public async Task Desktop_takes_an_apps_sound_out_by_subtracting_it()
    {
        if (!CaptureEngine.IsAvailable) return;
        CaptureEngine.Initialize();
        var encoder = RecordingPresets.DefaultEncoder(await VideoEncoders.GetAvailableAsync());
        var monitor = Monitors.List().FirstOrDefault(m => m.IsPrimary);
        if (encoder == null || monitor == null) return;

        using var chat = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 >nul")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        })!;
        uint self = (uint)Environment.ProcessId;
        var area = RecordingPresets.Area(monitor.Width, monitor.Height, "16:9");
        Assert.Null(CaptureEngine.Start(monitor.DeviceName, "16:9", 30, 0, 0, encoder.Id,
            RecordingPresets.VideoKbps(RecordingQuality.Low, area.Width, area.Height, 30, encoder.Family), RecordingPresets.AudioKbps,
            bufferSeconds: 10, cursor: true, splitChat: false, splitMusic: true, mics: [], separateMics: false));
        string clip = media.Out("engine-subtract.mp4");
        long? offset = null;
        try
        {
            CaptureEngine.SetAudioProcesses(new AudioRouting.Plan((uint)chat.Id, [], [], [self]) { Subtract = [self] });
            CaptureEngine.TestPlayNoise(19000, 1e-4f);
            for (int i = 0; i < 150 && offset == null; i++)
            {
                await Task.Delay(100);
                offset = CaptureEngine.TestSubtractOffset(self);
            }
            await Task.Delay(3500);
            Assert.Null(await Task.Run(() => CaptureEngine.Save(clip, 3, "Test")));
        }
        finally
        {
            CaptureEngine.Stop();
            try { chat.Kill(); } catch { }
        }
        Assert.NotNull(offset);

        // How much of Music is in Desktop, at the best match within ±50 ms (each track is timed by its own capture).
        // Changes from sample to sample are compared, which the noise is full of and most real sound isn't.
        var desktop = Changes(await Pcm(clip, 1));
        var music = Changes(await Pcm(clip, 2));
        File.Delete(clip);
        int from = 2400, length = Math.Min(desktop.Length, music.Length) - 2 * from;
        double musicEnergy = 0, desktopEnergy = 0, best = 0;
        for (int i = from; i < from + length; i++)
        {
            musicEnergy += music[i] * music[i];
            desktopEnergy += desktop[i] * desktop[i];
        }
        Assert.True(musicEnergy > 0, "the noise wasn't recorded on Music");
        for (int lag = -from; lag <= from; lag++)
        {
            double dot = 0;
            for (int i = from; i < from + length; i++) dot += desktop[i + lag] * music[i];
            best = Math.Max(best, Math.Abs(dot / musicEnergy));
        }
        // Other sound playing on this PC is in Desktop too, and blurs the measurement by about its level against the
        // app's over the square root of the samples compared; allow three times that.
        double blur = 3 * Math.Sqrt(desktopEnergy / musicEnergy / length);
        output.WriteLine($"found at offset {offset}; {best:P2} of the app's sound left on Desktop (give or take {blur:P2}); " +
                         $"Desktop's other sound {10 * Math.Log10(desktopEnergy / musicEnergy):0.0} dB against the app's");
        Assert.True(best < 0.05 + blur, $"{best:P1} of the app's sound is still on Desktop");
    }

    private async Task<float[]> Pcm(string clip, int track)
    {
        string raw = media.Out($"track{track}.f32");
        await MediaFixture.Run(["-i", clip, "-map", $"0:a:{track}", "-ac", "1", "-ar", "48000", "-f", "f32le", raw]);
        var bytes = await File.ReadAllBytesAsync(raw);
        File.Delete(raw);
        var samples = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, samples, 0, samples.Length * 4);
        return samples;
    }

    private static double[] Changes(float[] s)
    {
        var d = new double[Math.Max(0, s.Length - 1)];
        for (int i = 0; i < d.Length; i++) d[i] = s[i + 1] - s[i];
        return d;
    }

    /// <summary>
    /// The graphics card's encoder through Windows, used when the card's own route can't be: FFmpeg's NVENC needs NVIDIA
    /// driver 610, which GTX 900 and 10 series cards never get. Runs for each one this PC's card offers.
    /// </summary>
    [CaptureTheory]
    [InlineData("h264_mf")]
    [InlineData("hevc_mf")]
    [InlineData("av1_mf")]
    public async Task Records_through_the_graphics_cards_encoder_in_Windows(string encoderId)
    {
        if (!CaptureEngine.IsAvailable) return;
        CaptureEngine.Initialize();
        var monitor = Monitors.List().FirstOrDefault(m => m.IsPrimary);
        if (monitor == null || !(await VideoEncoders.GetAvailableAsync()).Contains(encoderId)) return;

        var encoder = VideoEncoders.Find(encoderId)!;
        var area = RecordingPresets.Area(monitor.Width, monitor.Height, "16:9");
        Assert.Null(CaptureEngine.Start(monitor.DeviceName, "16:9", 30, 0, 0, encoderId,
            RecordingPresets.VideoKbps(RecordingQuality.Low, area.Width, area.Height, 30, encoder.Family), RecordingPresets.AudioKbps,
            bufferSeconds: 10, cursor: true, splitChat: false, splitMusic: false, mics: [], separateMics: false));
        string clip = media.Out($"engine-{encoderId}.mp4");
        try
        {
            await Task.Delay(4000);
            Assert.Null(await Task.Run(() => CaptureEngine.Save(clip, 2, "Test")));
        }
        finally
        {
            CaptureEngine.Stop();
        }

        var info = await MediaInfo.ProbeAsync(clip);
        Assert.Equal(encoder.Family, info.Video!.Codec);
        Assert.Equal((area.Width, area.Height), (info.Video.Width, info.Video.Height));
        Assert.InRange(info.Duration, 1.9, 3.2); // starts on the keyframe before the 2 s mark
        File.Delete(clip);
    }

    /// <summary>
    /// Above 60 fps the engine records through Windows Graphics Capture: Desktop Duplication tops out around 75 fps of
    /// 120 on some PCs. A tiny window flickering on every screen refresh keeps the picture changing, as a game would.
    /// </summary>
    [OptInFact("QUICKCLIP_TEST_CAPTURE")]
    public async Task Records_120_fps_at_full_speed()
    {
        if (!CaptureEngine.IsAvailable) return;
        CaptureEngine.Initialize();
        var encoder = RecordingPresets.DefaultEncoder(await VideoEncoders.GetAvailableAsync());
        var monitor = Monitors.List().FirstOrDefault(m => m.IsPrimary);
        if (encoder == null || monitor == null) return;

        var area = RecordingPresets.Area(monitor.Width, monitor.Height, "16:9");
        using var flicker = TestWindow.Show(monitor.Left + area.X, monitor.Top + area.Y, 3, 3, Colors.Black, Colors.DimGray, topmost: true);
        string? error = CaptureEngine.Start(monitor.DeviceName, "16:9", 120, 0, 0, encoder.Id,
            RecordingPresets.VideoKbps(RecordingQuality.Low, area.Width, area.Height, 120, encoder.Family), RecordingPresets.AudioKbps,
            bufferSeconds: 10, cursor: true, splitChat: false, splitMusic: false, mics: [], separateMics: false);
        Assert.Null(error);
        string clip = media.Out("engine-120.mp4");
        try
        {
            await Task.Delay(5000);
            Assert.Null(await Task.Run(() => CaptureEngine.Save(clip, 3, "Test")));
        }
        finally
        {
            CaptureEngine.Stop();
        }

        var (code, stdout, err) = await Proc.RunAsync(Deps.FFprobe!,
            ["-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts_time", "-of", "csv=p=0", clip]);
        Assert.True(code == 0, err);
        var pts = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => double.Parse(l.Trim(), System.Globalization.CultureInfo.InvariantCulture)).Order().ToList();
        double fps = (pts.Count - 1) / (pts[^1] - pts[0]);
        Assert.True(fps > 110, $"{pts.Count} frames over {pts[^1] - pts[0]:0.00} s is {fps:0.0} fps");
        File.Delete(clip);
    }

    /// <summary>
    /// Recording a game's window records just it: a window on top of it (an overlay) isn't in the picture. Checked by
    /// colour alone: the "game" is blue, the window over a quarter of it red.
    /// </summary>
    [OptInFact("QUICKCLIP_TEST_CAPTURE")]
    public async Task A_game_window_is_recorded_without_the_windows_on_top_of_it()
    {
        if (!CaptureEngine.IsAvailable) return;
        CaptureEngine.Initialize();
        var encoder = RecordingPresets.DefaultEncoder(await VideoEncoders.GetAvailableAsync());
        var monitor = Monitors.List().FirstOrDefault(m => m.IsPrimary);
        if (encoder == null || monitor == null) return;

        using var game = TestWindow.Show(monitor.Left + 120, monitor.Top + 120, 320, 240, Colors.Blue, Colors.DarkBlue, topmost: false);
        using var overlay = TestWindow.Show(monitor.Left + 200, monitor.Top + 180, 160, 120, Colors.Red, Colors.Red, topmost: true);
        Assert.Null(CaptureEngine.Start(monitor.DeviceName, "", 30, 0, 0, encoder.Id, 2000, RecordingPresets.AudioKbps,
            bufferSeconds: 10, cursor: false, splitChat: false, splitMusic: false, mics: [], separateMics: false));
        string clip = media.Out("engine-window.mp4");
        try
        {
            CaptureEngine.SetCaptureWindow(game.Handle, 320, 240, 2000);
            await Task.Delay(3500);
            Assert.Null(await Task.Run(() => CaptureEngine.Save(clip, 2, "Test")));
        }
        finally
        {
            CaptureEngine.Stop();
        }

        var info = await MediaInfo.ProbeAsync(clip);
        Assert.Equal((320, 240), (info.Video!.Width, info.Video.Height));
        // Blues carry a lot of U (Cb) and little V (Cr); red carries lots of V. A quarter of red would lift V past 140.
        var (u, v) = await AverageChroma(clip);
        Assert.True(u > 170 && v < 135, $"average U {u:0}, V {v:0}");
        File.Delete(clip);
    }

    // A native exact-window diagnostic; not the Personal automatic game route.
    // Never start monitor capture or switch from a monitor. Endpoint mode with
    // an explicit empty list means no system mix and no microphone tracks.
    [OptInFact("QUICKCLIP_TEST_OWNED_WINDOW")]
    public async Task Owned_window_fixed_graphics_capture_saves_only_generated_pixels()
    {
        string evidence = Path.Combine(RequireOwnedWindowWorktree(), ".quickclip-local", "agent", "evidence");
        string clip = RequireOwnedWindowOutput(Environment.GetEnvironmentVariable("MUNINN_OWNED_WINDOW_OUTPUT"), evidence);
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        var monitor = Monitors.List().First(m => m.IsPrimary);
        int x = monitor.Left + 80, y = monitor.Top + 80;
        using var window = TestWindow.Show(x, y, 320, 240, Colors.Blue, Colors.DarkBlue, false, showInTaskbar: true);
        using var cover = TestWindow.Show(x + 80, y + 40, 300, 200, Colors.Red, Colors.Red, true);
        PlaceOwnedWindow(window, x, y, 320, 240);
        PlaceOwnedWindow(cover, x + 80, y + 40, 300, 200);
        var owner = GetOwnedWindowOwner(window);
        string outputDirectory = Path.GetDirectoryName(clip)!;
        var clips = new[] { clip, Path.Combine(outputDirectory, "owned-window-move.mp4"),
            Path.Combine(outputDirectory, "owned-window-resize.mp4") };

        // The native fixed source branch passes hwnd=... to gfxcapture and never
        // calls Build() (monitor capture). No legacy null endpoint list.
        try
        {
            await StartOwnedWindowAsync(owner, monitor);
            var first = await WaitForOwnedWindowFrameAsync();
            var covered = await WaitForOwnedWindowFrameAsync(first, 3_200_000);
            Assert.Null(CaptureEngine.Save(clips[0], 2, "Owned synthetic window covered"));

            var beforeMove = await WaitForOwnedWindowFrameAsync(covered);
            PlaceOwnedWindow(window, x + 36, y + 24, 320, 240);
            Assert.Equal(monitor.DeviceName, Monitors.ForWindow(owner));
            var moved = await WaitForOwnedWindowFrameAsync(beforeMove, 3_200_000);
            Assert.Null(CaptureEngine.Save(clips[1], 2, "Owned synthetic window moved"));

            var beforeResize = await WaitForOwnedWindowFrameAsync(moved);
            PlaceOwnedWindow(window, x + 36, y + 24, 448, 252);
            Assert.Equal(monitor.DeviceName, Monitors.ForWindow(owner));
            await WaitForOwnedWindowFrameAsync(beforeResize, 3_200_000);
            Assert.Null(CaptureEngine.Save(clips[2], 2, "Owned synthetic window resized"));
            string diagnostics = CaptureEngine.VideoDiagnostics();
            Assert.Contains("Windows Graphics Capture (window)", diagnostics);
            output.WriteLine(diagnostics);
        }
        finally { CaptureEngine.Stop(); }

        foreach (string phaseClip in clips)
        {
            var info = await MediaInfo.ProbeAsync(phaseClip);
            Assert.NotNull(info.Video);
            Assert.Equal((320, 240), (info.Video!.Width, info.Video.Height));
            Assert.Empty(info.Audio);
            Assert.InRange(info.Duration, 1.8, 3.5);
            // The red covering window spans the source center in all phases. Crop away resize letterboxing.
            var (u, v) = await AverageChroma(phaseClip, "crop=64:64,");
            Assert.True(u > 170 && v < 135, $"{Path.GetFileName(phaseClip)}: generated blue source chroma mismatch");
            var (code, frames, error) = await Proc.RunAsync(Deps.FFmpeg!,
                ["-v", "error", "-xerror", "-i", phaseClip, "-map", "0:v:0", "-f", "framemd5", "-"]);
            Assert.Equal(0, code);
            Assert.True(string.IsNullOrWhiteSpace(error), error);
            var distinct = frames.Split('\n').Where(line => !line.StartsWith("#") && line.Contains(','))
                .Select(line => line.Split(',')[^1].Trim()).Distinct().Count();
            Assert.True(distinct >= 2, $"Expected changing generated frames, observed {distinct} distinct hashes");
            output.WriteLine($"{Path.GetFileName(phaseClip)}: U={u:0.0}, V={v:0.0}, duration={info.Duration:0.000}, unique frames={distinct}");
        }

        // A 16:9 source on the original 4:3 canvas adds a bottom bar only after resize.
        const string bottomBand = "crop=64:12:128:220,";
        var (beforeResizeU, _) = await AverageChroma(clips[1], bottomBand);
        var (afterResizeU, afterResizeV) = await AverageChroma(clips[2], bottomBand);
        Assert.True(beforeResizeU > 170, "The pre-resize bottom band should contain the blue source.");
        Assert.InRange(afterResizeU, 120, 136);
        Assert.InRange(afterResizeV, 120, 136);
    }

    [OptInTheory("QUICKCLIP_TEST_OWNED_WINDOW")]
    [InlineData("minimize", (int)CaptureEngine.VideoLoss.WindowMinimized)]
    [InlineData("hide", (int)CaptureEngine.VideoLoss.WindowHidden)]
    [InlineData("cloak", (int)CaptureEngine.VideoLoss.WindowHidden)]
    [InlineData("close", (int)CaptureEngine.VideoLoss.WindowChanged)]
    [InlineData("display", (int)CaptureEngine.VideoLoss.WindowChanged)]
    public async Task Owned_window_fixed_graphics_capture_retires_invalid_source(string transition, int expectedLoss)
    {
        RequireOwnedWindowWorktree();
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        var displays = Monitors.List();
        var display = displays.First(m => m.IsPrimary);
        using var window = TestWindow.Show(display.Left + 80, display.Top + 80, 320, 240,
            Colors.Blue, Colors.DarkBlue, false, showInTaskbar: true);
        PlaceOwnedWindow(window, display.Left + 80, display.Top + 80, 320, 240);
        var owner = GetOwnedWindowOwner(window);
        try
        {
            await StartOwnedWindowAsync(owner, display, testRefusals: transition == "display");
            await WaitForOwnedWindowFrameAsync();
            Assert.True(CaptureEngine.GetStats().BufferBytes > 0);
            switch (transition)
            {
                case "minimize": window.Change(w => w.WindowState = System.Windows.WindowState.Minimized); break;
                case "hide": window.Change(w => w.Hide()); break;
                case "cloak":
                    int cloak = 1;
                    Assert.Equal(0, DwmSetWindowAttribute(window.Handle, 13 /* DWMWA_CLOAK */, in cloak, sizeof(int)));
                    break;
                case "close": window.Change(w => w.Close()); break;
                case "display":
                    var other = displays.FirstOrDefault(m => m.DeviceName != display.DeviceName);
                    PlaceOwnedWindow(window, other?.Left + 8 ?? CaptureEngine.EnumOutputs().Max(m => m.Right) + 64,
                        other?.Top + 8 ?? display.Top + 80, 320, 240);
                    Assert.NotEqual(display.DeviceName, Monitors.ForWindow(owner));
                    break;
            }

            var loss = CaptureEngine.VideoSourceLoss();
            for (int attempt = 0; attempt < 30 && loss == CaptureEngine.VideoLoss.None; attempt++)
            {
                await Task.Delay(100);
                loss = CaptureEngine.VideoSourceLoss();
            }
            Assert.Equal((CaptureEngine.VideoLoss)expectedLoss, loss);
            Assert.Null(CaptureEngine.GetReplayEpochStatus(out _, out _));
            Assert.Equal(0L, CaptureEngine.GetStats().BufferBytes);
            Assert.False(CaptureEngine.HasVideoOutput());
        }
        finally { CaptureEngine.Stop(); }
    }

    private const int DesktopFps = 30;
    private static readonly Color DesktopMarkerA = Color.FromRgb(112, 0, 0), DesktopMarkerB = Color.FromRgb(0, 112, 0);

    /// <summary>Full-display generated window plus authorized whole-display WGC (no cursor, owner endpoint or microphone).</summary>
    private static async Task<(TestWindow Window, MonitorInfo Display, string Encoder)> ShowOwnedDesktopAsync()
    {
        Assert.True(CaptureEngine.IsAvailable && Deps.FFmpeg != null && Deps.FFprobe != null);
        CaptureEngine.Initialize();
        var encoder = RecordingPresets.DefaultEncoder(await VideoEncoders.GetAvailableAsync());
        Assert.NotNull(encoder);
        var display = Monitors.List().First(m => m.IsPrimary);
        Assert.False(string.IsNullOrWhiteSpace(display.CaptureIdentity));
        // Dim, gentle ramp (no flashing); the window covers the whole display so only generated pixels are recorded.
        var window = TestWindow.Show(display.Left, display.Top, display.Width, display.Height,
            Color.FromRgb(0, 24, 64), Color.FromRgb(0, 64, 64), true, smooth: true);
        try { PlaceOwnedWindow(window, display.Left, display.Top, display.Width, display.Height); }
        catch { window.Dispose(); throw; }
        return (window, display, encoder.Id);
    }

    private static CaptureEngine.StartResult StartOwnedDesktop(MonitorInfo display, string encoder, int bufferSeconds) =>
        CaptureEngine.StartWithStatus(display.DeviceName, "", DesktopFps, 320, 180, encoder, 2000, 192, bufferSeconds,
            false, false, false, [], false, [], new() { Backend = CaptureEngine.MonitorBackend.MonitorOnlyGraphics, Diagnostics = 1 },
            display.CaptureIdentity, null, null);

    private static long Qpc100ns()
    {
        long t = System.Diagnostics.Stopwatch.GetTimestamp(), f = System.Diagnostics.Stopwatch.Frequency;
        return t / f * 10_000_000 + t % f * 10_000_000 / f;
    }

    // Static authorized content must keep advancing the replay timeline (repeats of the held frame on the
    // fps grid), stay saveable and stay in sync with audio. Audio is only two pinned generated tone children
    // (process-loopback INCLUDE at -80 dBFS, periods 1.0 s and 1.7 s so the absolute alignment cannot alias
    // by a whole period); marker colour steps around a 12 s still span measure video timing and A/V skew.
    [OptInFact("QUICKCLIP_TEST_OWNED_DESKTOP")]
    public async Task Stationary_authorized_display_advances_a_gapless_synchronized_replay()
    {
        string root = RequireOwnedWindowWorktree();
        string evidence = Path.GetDirectoryName(RequireOwnedWindowOutput(Environment.GetEnvironmentVariable("MUNINN_OWNED_DESKTOP_OUTPUT"),
            Path.Combine(root, ".quickclip-local", "agent", "evidence")))!;
        string fixture = Environment.GetEnvironmentVariable("MUNINN_X_AV_FIXTURE") ?? "";
        Assert.True(Path.IsPathFullyQualified(fixture), "MUNINN_X_AV_FIXTURE must name the pinned generated fixture.");
        using var pin = File.Open(fixture, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.Equal("4F34D9495DB89BA244D12352615DB1F6732785568D2E4ADA74EB9ACF6A065825",
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pin)));
        var (window, display, encoder) = await ShowOwnedDesktopAsync();
        using var ownedWindow = window;
        string clip = Path.Combine(evidence, "stationary-desktop.mkv");
        var tones = new[] { (Stem: 1, PeriodMs: 1000, PhaseMs: 250), (Stem: 2, PeriodMs: 1700, PhaseMs: 500) };
        string Log(int stem) => Path.Combine(evidence, $"fixture-tone-{stem}.jsonl");
        using var scope = new ExportProcessScope();
        var children = new List<System.Diagnostics.Process>();
        var drains = new List<Task<string>>();
        var flips = new List<(long T, int Marker)>();
        var still = new List<(long WallUs, CaptureEngine.ReplayPosition Position)>();
        string diagnostics;
        try
        {
            foreach (var (stem, period, phase) in tones)
            {
                var info = new System.Diagnostics.ProcessStartInfo(fixture)
                {
                    WorkingDirectory = evidence, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                };
                foreach (string a in new[] { "tone", $"{stem}", "120", $"{period}", $"{phase}", "0.0001", Log(stem) }) info.ArgumentList.Add(a);
                foreach (string n in new[] { "APPDATA", "LOCALAPPDATA", "TEMP", "TMP" })
                    info.Environment[n] = Directory.CreateDirectory(Path.Combine(evidence, $"tone{stem}-{n}")).FullName;
                var child = System.Diagnostics.Process.Start(info)!;
                children.Add(child);
                scope.Attach(child);
                drains.Add(child.StandardOutput.ReadToEndAsync());
                drains.Add(child.StandardError.ReadToEndAsync());
            }
            // The pinned fixture's log is CRT-buffered until exit, so readiness is "still running after startup";
            // process-loopback INCLUDE follows the armed PIDs whenever their audio starts.
            await Task.Delay(1000);
            Assert.True(children.All(c => !c.HasExited), "Tone fixture readiness");
            Assert.True(CaptureEngine.TestArmFixtureAudio(children.Select(c => ((uint)c.Id, c.StartTime.ToFileTimeUtc())).ToArray()));
            CaptureEngine.StartResult start;
            try { start = StartOwnedDesktop(display, encoder, 40); }
            finally { CaptureEngine.TestArmFixtureAudio([]); }
            Assert.Equal(new CaptureEngine.StartResult(null), start);

            await WaitForOwnedWindowFrameAsync();
            await Task.Delay(2000); // animated
            window.Paused = true;
            async Task Flip(int k)
            {
                var color = k % 2 == 0 ? DesktopMarkerA : DesktopMarkerB;
                window.Change(w => w.Background = new SolidColorBrush(color));
                flips.Add((Qpc100ns(), k % 2));
                await Task.Delay(1000);
            }
            for (int k = 0; k < 3; k++) await Flip(k);
            // 12 s without any new picture: longer than the 10 s authorized stall watchdog. Other activity on a
            // live host keeps the compositor delivering frames of the unchanged display (144 fps observed), so the
            // source is held quiet the way an idle desktop leaves it; the window is paused, so the picture holds.
            CaptureEngine.TestQuietVideo(15_000);
            var span = System.Diagnostics.Stopwatch.StartNew();
            while (span.ElapsedMilliseconds < 12_000)
            {
                Assert.Equal(CaptureEngine.VideoLoss.None, CaptureEngine.VideoSourceLoss());
                var position = CaptureEngine.GetReplayEpochStatus(out _, out _);
                Assert.NotNull(position);
                still.Add((span.ElapsedTicks * 1_000_000 / System.Diagnostics.Stopwatch.Frequency, position.Value));
                await Task.Delay(500);
            }
            CaptureEngine.TestQuietVideo(0);
            // The rolling diagnostics sample is published on a real frame: the first step after the still span
            // publishes the window that covers it.
            await Flip(3);
            diagnostics = CaptureEngine.VideoDiagnostics();
            output.WriteLine(diagnostics);
            for (int k = 4; k < 6; k++) await Flip(k);
            window.Paused = false;
            await Task.Delay(3000);
            Assert.Equal(CaptureEngine.VideoLoss.None, CaptureEngine.VideoSourceLoss());
            output.WriteLine(CaptureEngine.VideoDiagnostics());
            Assert.Null(await Task.Run(() => CaptureEngine.Save(clip, 26, "Stationary generated desktop")));
        }
        finally
        {
            CaptureEngine.TestQuietVideo(0);
            CaptureEngine.Stop();
            foreach (var (stem, _, _) in tones) File.WriteAllText(Log(stem) + ".stop", "");
            foreach (var child in children)
            {
                if (!child.WaitForExit(10_000)) child.Kill();
                child.Dispose();
            }
        }
        await Task.WhenAll(drains);

        // The replay marker clock kept pace with wall time and never stalled during the still span.
        for (int i = 1; i < still.Count; i++)
        {
            var (a, b) = (still[i - 1].Position, still[i].Position);
            Assert.Equal((a.Session, a.Source), (b.Session, b.Source));
            Assert.True(b.Sequence > a.Sequence && b.FrameUs > a.FrameUs, $"Still replay stalled at sample {i}");
        }
        long wallUs = still[^1].WallUs - still[0].WallUs, frameUs = still[^1].Position.FrameUs - still[0].Position.FrameUs;
        Assert.True(Math.Abs(frameUs - wallUs) <= 250_000, $"Still timeline advanced {frameUs} us over {wallUs} us");
        var repeats = System.Text.RegularExpressions.Regex.Match(diagnostics, @"(\d+) static repeats");
        Assert.True(repeats.Success && long.Parse(repeats.Groups[1].Value) >= 11 * DesktopFps, diagnostics);

        // Valid, gapless, constant-rate video across the still span.
        var (decode, _, decodeError) = await Proc.RunAsync(Deps.FFmpeg!, ["-v", "error", "-xerror", "-i", clip, "-f", "null", "-"]);
        Assert.True(decode == 0 && string.IsNullOrWhiteSpace(decodeError), decodeError);
        var (probeCode, probe, probeError) = await Proc.RunAsync(Deps.FFprobe!, ["-v", "error", "-select_streams", "v:0",
            "-show_entries", "frame=best_effort_timestamp_time", "-of", "csv=p=0", clip]);
        Assert.True(probeCode == 0, probeError);
        var pts = probe.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => double.Parse(s.TrimEnd(','), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture))
            .ToArray();
        double maxGap = pts.Zip(pts.Skip(1), (a, b) => b - a).Max();
        Assert.True(maxGap <= 1.5 / DesktopFps, $"Largest video gap {maxGap * 1000:0.#} ms");
        double clipLength = pts[^1] - pts[0], expectedFrames = clipLength * DesktopFps + 1;
        Assert.True(Math.Abs(pts.Length - expectedFrames) <= expectedFrames * 0.01 + 1, $"{pts.Length} frames, expected {expectedFrames:0}");

        // Marker colour steps: clip time minus the wall (QPC) time each step was requested.
        string rgb = Path.Combine(evidence, "frames.rgb");
        await MediaFixture.Run(["-copyts", "-i", clip, "-map", "0:v:0", "-vf", "scale=4:4,format=rgb24",
            "-fps_mode", "passthrough", "-f", "rawvideo", rgb]);
        byte[] pixels = await File.ReadAllBytesAsync(rgb);
        File.Delete(rgb);
        Assert.Equal(pts.Length * 48, pixels.Length);
        int Classify(int i)
        {
            double r = 0, g = 0, b = 0;
            for (int p = 0; p < 16; p++) { r += pixels[i * 48 + p * 3]; g += pixels[i * 48 + p * 3 + 1]; b += pixels[i * 48 + p * 3 + 2]; }
            (r, g, b) = (r / 16, g / 16, b / 16);
            return r > 70 && g < 40 && b < 40 ? 0 : g > 70 && r < 40 && b < 40 ? 1 : -1;
        }
        var steps = new List<(double Pts, int Marker)>();
        for (int i = 0, last = -1; i < pts.Length; i++)
            if (Classify(i) is var marker and >= 0 && marker != last) { steps.Add((pts[i], marker)); last = marker; }
        Assert.Equal(flips.Select(f => f.Marker), steps.Select(s => s.Marker));
        var videoOffsets = steps.Select((s, k) => s.Pts - flips[k].T / 1e7).ToArray();
        for (int k = 1; k < steps.Count; k++)
        {
            double clipSeconds = steps[k].Pts - steps[k - 1].Pts, wallSeconds = (flips[k].T - flips[k - 1].T) / 1e7;
            Assert.True(Math.Abs(clipSeconds - wallSeconds) <= 2.5 / DesktopFps, $"Step {k}: {clipSeconds:0.###} s in clip, {wallSeconds:0.###} s wall");
        }
        // Video continuity is qualified on its own; the full receipt below additionally requires tone sync.
        File.WriteAllText(Path.Combine(evidence, "stationary-desktop-video-receipt.json"), System.Text.Json.JsonSerializer.Serialize(new
        {
            definition = "videoOffset = clip PTS of marker step - QPC when the step was requested",
            frames = pts.Length, clipSeconds = clipLength, maxGapMs = maxGap * 1000, stillWallUs = wallUs, stillTimelineUs = frameUs,
            staticRepeats = repeats.Groups[1].Value, videoOffsetsMs = videoOffsets.Select(v => (v - videoOffsets[0]) * 1000).ToArray(),
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));

        // Generated tones: Full Mix is a:0, then one isolated track per armed child. For each tone, every
        // whole-period alignment within 8 s of the video mapping is a candidate; only the true one agrees
        // across both periods (the nearest false agreement is 0.1 s away).
        var media = await MediaInfo.ProbeAsync(clip);
        Assert.Equal(1 + tones.Length, media.Audio.Count);
        double videoPrior = AvSyncOracle.Summarize(videoOffsets).Median;
        var alignments = new List<double[][]>();
        for (int track = 0; track < tones.Length; track++)
        {
            int stem = tones[track].Stem;
            string raw = Path.Combine(evidence, $"tone{stem}.f32");
            await MediaFixture.Run(["-copyts", "-i", clip, "-map", $"0:a:{track + 1}", "-af", $"aresample={AvSyncOracle.Rate}:first_pts=0",
                "-ac", "1", "-f", "f32le", raw]);
            float[] pcm = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(await File.ReadAllBytesAsync(raw)).ToArray();
            File.Delete(raw);
            var onsets = AvSyncOracle.FindOnsets(pcm, stem).Select(o => o.Sample / (double)AvSyncOracle.Rate).ToArray();
            var markers = AvSyncOracle.FixtureLog.Read(File.ReadLines(Log(stem))).Markers.Where(m => m.Stem == stem)
                .Select(m => m.T / 1e7).ToArray();
            Assert.True(onsets.Length > 0 && markers.Length > 0, $"Tone {stem}: {onsets.Length} onsets, {markers.Length} markers");
            double[] Matched(double offset) => onsets.Select(o => o - markers.MinBy(m => Math.Abs(o - m - offset)))
                .Where(d => Math.Abs(d - offset) <= 0.015).ToArray();
            int minimum = (int)(clipLength * 1000 / tones[track].PeriodMs) - 3;
            alignments.Add(markers.Select(m => onsets[0] - m).Where(c => Math.Abs(c - videoPrior) <= 8)
                .Select(Matched).Where(m => m.Length >= minimum).ToArray());
            output.WriteLine($"Tone {stem}: alignments vs video (ms) " + string.Join(", ", alignments[^1].Select(a =>
                AvSyncOracle.Summarize(a).Median is var m ? $"{AvSyncOracle.Ms(m - videoPrior)} [{AvSyncOracle.Ms(a.Min() - m)}..{AvSyncOracle.Ms(a.Max() - m)}]" : "")));
            Assert.True(alignments[^1].Length > 0, $"Tone {stem}: no alignment matched {minimum} markers");
        }
        var pairs = alignments[0].SelectMany(x => alignments[1].Select(y =>
            (X: x, Y: y, Distance: Math.Abs(AvSyncOracle.Summarize(x).Median - AvSyncOracle.Summarize(y).Median))))
            .OrderBy(p => p.Distance).ToArray();
        Assert.True(pairs[0].Distance <= 0.010 && (pairs.Length == 1 || pairs[1].Distance >= 0.05),
            $"Tone alignments disagree: {string.Join(", ", pairs.Take(3).Select(p => AvSyncOracle.Ms(p.Distance)))} ms");
        var audio = AvSyncOracle.Summarize(pairs[0].X.Concat(pairs[0].Y));
        Assert.True(audio.P95 - audio.P05 <= 0.020, $"Tone offset spread {AvSyncOracle.Ms(audio.P95 - audio.P05)} ms");

        var skew = videoOffsets.Select(v => v - audio.Median).ToArray();
        double before = AvSyncOracle.Summarize(skew.Take(3)).Median, after = AvSyncOracle.Summarize(skew.Skip(3)).Median;
        File.WriteAllText(Path.Combine(evidence, "stationary-desktop-receipt.json"), System.Text.Json.JsonSerializer.Serialize(new
        {
            definition = "skew = (clip PTS of marker step - QPC when the step was requested) - median(tone onset - fixture endpoint-clock QPC); positive = video later",
            frames = pts.Length, clipSeconds = clipLength, maxGapMs = maxGap * 1000, stillWallUs = wallUs, stillTimelineUs = frameUs,
            staticRepeats = repeats.Groups[1].Value, toneMarkers = new[] { pairs[0].X.Length, pairs[0].Y.Length },
            toneAgreementMs = pairs[0].Distance * 1000, toneSpreadMs = (audio.P95 - audio.P05) * 1000,
            skewMs = skew.Select(s => s * 1000).ToArray(), beforeStillMs = before * 1000, afterStillMs = after * 1000,
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        output.WriteLine($"skew before {before * 1000:0.#} ms, after {after * 1000:0.#} ms, repeats {repeats.Groups[1].Value}");
        Assert.True(Math.Abs(after - before) <= 2.5 / DesktopFps, $"Still span shifted A/V by {(after - before) * 1000:0.#} ms");
        Assert.All(skew, s => Assert.InRange(s, -0.1, 0.2));
    }

    // A capture call that stops returning (no polls) is not static content: no repeats, and the
    // authorized replay is retired by the 10 s stall watchdog.
    [OptInFact("QUICKCLIP_TEST_OWNED_DESKTOP")]
    public async Task Stalled_authorized_display_capture_retires_the_replay_instead_of_repeating()
    {
        RequireOwnedWindowWorktree();
        var (window, display, encoder) = await ShowOwnedDesktopAsync();
        using var ownedWindow = window;
        try
        {
            Assert.Equal(new CaptureEngine.StartResult(null), StartOwnedDesktop(display, encoder, 8));
            var first = await WaitForOwnedWindowFrameAsync();
            await WaitForOwnedWindowFrameAsync(first, 500_000);
            Assert.True(CaptureEngine.GetStats().BufferBytes > 0);
            CaptureEngine.TestFreezeVideo(14_000);
            var stalled = System.Diagnostics.Stopwatch.StartNew();
            var loss = CaptureEngine.VideoSourceLoss();
            while (loss == CaptureEngine.VideoLoss.None && stalled.ElapsedMilliseconds < 13_000)
            {
                await Task.Delay(100);
                loss = CaptureEngine.VideoSourceLoss();
            }
            output.WriteLine($"Stall retired after {stalled.ElapsedMilliseconds} ms: {loss}");
            Assert.Equal(CaptureEngine.VideoLoss.FrameTimeout, loss);
            Assert.InRange(stalled.ElapsedMilliseconds, 9_000, 13_000);
            Assert.Null(CaptureEngine.GetReplayEpochStatus(out _, out _));
            Assert.Equal(0L, CaptureEngine.GetStats().BufferBytes);
            Assert.False(CaptureEngine.HasVideoOutput());
        }
        finally { CaptureEngine.Stop(); }
    }

    private static string RequireOwnedWindowWorktree()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "QuickClip.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        Assert.True(OwnedUtilityFixtureScope.Contained(Path.GetTempPath(), root.FullName),
            "Owned HWND qualification requires a worktree-local temporary directory.");
        return root.FullName;
    }

    private static WindowOwner GetOwnedWindowOwner(TestWindow window)
    {
        uint thread = OwnedWindowThread(window.Handle, out uint pid);
        Assert.NotEqual(0u, thread);
        Assert.Equal((uint)Environment.ProcessId, pid);
        var owner = new WindowOwner(window.Handle, thread, pid, ProcessScan.StartTime(pid));
        Assert.True(owner.Started > 0 && GameDetector.IsCurrent(owner));
        return owner;
    }

    private static async Task StartOwnedWindowAsync(WindowOwner owner, MonitorInfo display, bool testRefusals = false)
    {
        Assert.Equal(display.DeviceName, Monitors.ForWindow(owner));
        Assert.False(string.IsNullOrWhiteSpace(display.CaptureIdentity));
        var encoder = RecordingPresets.DefaultEncoder(await VideoEncoders.GetAvailableAsync());
        Assert.NotNull(encoder);
        CaptureEngine.StartResult Start(WindowOwner source, string displayIdentity) => CaptureEngine.StartWithStatus(
            display.DeviceName, "", 30, 320, 240, encoder.Id, 2000, 192, 8, false, false, false, [], false, [],
            new() { Backend = CaptureEngine.MonitorBackend.GameWindowGraphics, Diagnostics = 1 }, displayIdentity, source, null);
        if (testRefusals)
        {
            foreach (var (source, displayId) in new[]
            {
                (owner with { Started = owner.Started + 1 }, display.CaptureIdentity!),
                (owner with { ThreadId = owner.ThreadId + 1 }, display.CaptureIdentity!),
                (owner, "mismatched-owned-fixture-display")
            })
            {
                var refused = Start(source, displayId);
                Assert.NotNull(refused.Error);
                Assert.False(refused.WindowUnavailable);
                Assert.Equal(0, CaptureEngine.GetStats().Running);
            }
        }
        Assert.Equal(new CaptureEngine.StartResult(null), Start(owner, display.CaptureIdentity!));
    }

    private static async Task<CaptureEngine.ReplayPosition> WaitForOwnedWindowFrameAsync(
        CaptureEngine.ReplayPosition? before = null, long minimumAdvanceUs = 0)
    {
        long deadline = Environment.TickCount64 + 7_000;
        while (Environment.TickCount64 < deadline)
        {
            Assert.Equal(CaptureEngine.VideoLoss.None, CaptureEngine.VideoSourceLoss());
            if (CaptureEngine.GetReplayEpochStatus(out _, out _) is { } frame && frame.Sequence > 0)
            {
                if (before is not { } prior) return frame;
                Assert.Equal((prior.Session, prior.Source), (frame.Session, frame.Source));
                if (frame.Sequence > prior.Sequence && frame.FrameUs - prior.FrameUs >= minimumAdvanceUs) return frame;
            }
            await Task.Delay(100);
        }
        throw new TimeoutException("Owned WGC replay did not deliver advancing frames within seven seconds.");
    }

    private static void PlaceOwnedWindow(TestWindow window, int x, int y, int width, int height)
    {
        var previous = SetThreadDpiAwarenessContext(new IntPtr(-4)); // Per-monitor aware v2, physical coordinates
        Assert.NotEqual(IntPtr.Zero, previous);
        try
        {
            const uint NoZOrderOrActivation = 0x0014;
            Assert.True(SetWindowPos(window.Handle, IntPtr.Zero, x, y, width, height, NoZOrderOrActivation));
            Assert.True(GetWindowRect(window.Handle, out var bounds));
            Assert.Equal((x, y, width, height), (bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top));
        }
        finally { SetThreadDpiAwarenessContext(previous); }
    }

    private static string RequireOwnedWindowOutput(string? target, string evidence)
    {
        if (string.IsNullOrWhiteSpace(target) || !Directory.Exists(target) ||
            !OwnedUtilityFixtureScope.Contained(target, evidence) ||
            OwnedUtilityFixtureScope.SamePath(target, evidence) ||
            Directory.EnumerateFileSystemEntries(target).Any())
            throw new InvalidOperationException("Fresh contained owned-window evidence directory required.");
        return Path.Combine(Path.GetFullPath(target), "owned-window.mp4");
    }

    [Fact]
    public void Owned_window_output_refuses_uncontained_or_nonempty_targets()
    {
        string root = Path.Combine(Path.GetTempPath(), "owned-window-output-" + Guid.NewGuid().ToString("N"));
        string evidence = Directory.CreateDirectory(Path.Combine(root, "evidence")).FullName;
        string outputPath = Directory.CreateDirectory(Path.Combine(evidence, "capture")).FullName;
        try
        {
            Assert.Equal(Path.Combine(outputPath, "owned-window.mp4"), RequireOwnedWindowOutput(outputPath, evidence));
            Assert.Throws<InvalidOperationException>(() => RequireOwnedWindowOutput(null, evidence));
            Assert.Throws<InvalidOperationException>(() => RequireOwnedWindowOutput(root, evidence));
            Assert.Throws<InvalidOperationException>(() => RequireOwnedWindowOutput(evidence, evidence));
            Assert.Throws<InvalidOperationException>(() => RequireOwnedWindowOutput(Path.Combine(evidence, "missing"), evidence));
            File.WriteAllText(Path.Combine(outputPath, "existing.txt"), "fixture");
            Assert.Throws<InvalidOperationException>(() => RequireOwnedWindowOutput(outputPath, evidence));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")]
    private static extern uint OwnedWindowThread(IntPtr hwnd, out uint pid);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct OwnedWindowRect { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out OwnedWindowRect rect);

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, in int value, int size);

    private static async Task<(double U, double V)> AverageChroma(string clip, string prefix = "")
    {
        var (code, _, err) = await Proc.RunAsync(Deps.FFmpeg!,
            ["-hide_banner", "-nostdin", "-i", clip, "-vf", prefix + "signalstats,metadata=mode=print", "-f", "null", "-"]);
        Assert.True(code == 0, err);
        double Average(string key) => System.Text.RegularExpressions.Regex.Matches(err, $@"lavfi\.signalstats\.{key}=([\d.]+)")
            .Select(m => double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Average();
        return (Average("UAVG"), Average("VAVG"));
    }

    [OptInFact("QUICKCLIP_TEST_CAPTURE")]
    public async Task Saving_during_a_resolution_switch_never_muxes_incompatible_packets()
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        var encoder = RecordingPresets.DefaultEncoder(await VideoEncoders.GetAvailableAsync());
        Assert.NotNull(encoder);
        var monitor = Monitors.List().First(m => m.IsPrimary);
        using var first = TestWindow.Show(monitor.Left + 80, monitor.Top + 80, 320, 240, Colors.Blue, Colors.DarkBlue, false);
        using var second = TestWindow.Show(monitor.Left + 460, monitor.Top + 80, 480, 270, Colors.Green, Colors.DarkGreen, false);
        Assert.Null(CaptureEngine.Start(monitor.DeviceName, "", 30, 0, 0, encoder.Id, 2000, RecordingPresets.AudioKbps,
            10, false, false, false, [], false, []));
        try
        {
            CaptureEngine.SetCaptureWindow(first.Handle, 320, 240, 2000);
            await Task.Delay(2200);
            Assert.Equal(320, CaptureEngine.GetStats().Width);
            string during = media.Out("during-switch.mp4");
            var save = Task.Run(() => CaptureEngine.Save(during, 2, "Transition"));
            CaptureEngine.SetCaptureWindow(second.Handle, 480, 270, 2000);
            string? error = await save;
            if (error == null) await MediaFixture.Run(["-xerror", "-i", during, "-map", "0:v:0", "-f", "null", "-"]);
            else Assert.Equal("Nothing has been recorded yet.", error);

            await Task.Delay(2200);
            string after = media.Out("after-switch.mp4");
            Assert.Null(await Task.Run(() => CaptureEngine.Save(after, 2, "Transition")));
            var info = await MediaInfo.ProbeAsync(after);
            Assert.Equal((480, 270), (info.Video!.Width, info.Video.Height));
            await MediaFixture.Run(["-xerror", "-i", after, "-map", "0:v:0", "-f", "null", "-"]);
        }
        finally { CaptureEngine.Stop(); }
    }

    /// <summary>A borderless window that alternates between two colours on every screen refresh, so it always has new frames.</summary>
    private sealed class TestWindow : IDisposable
    {
        private readonly System.Windows.Threading.Dispatcher _dispatcher;
        private readonly System.Windows.Window _window;

        private TestWindow(System.Windows.Window window)
        {
            _window = window;
            _dispatcher = window.Dispatcher;
            Handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        }

        public IntPtr Handle { get; }

        private EventHandler? _render;

        /// <summary>Stops changing the picture, so a compositor source has no new frames. The per-frame handler is
        /// detached rather than skipped: while any Rendering handler is attached WPF presents every refresh.</summary>
        public bool Paused
        {
            set => _dispatcher.Invoke(() =>
            {
                CompositionTarget.Rendering -= _render;
                if (!value) CompositionTarget.Rendering += _render;
            });
        }

        /// <param name="smooth">Ramp gently between the colours instead of alternating them (no full-screen flashing).</param>
        public static TestWindow Show(int x, int y, int width, int height, Color a, Color b, bool topmost, bool showInTaskbar = false,
            bool smooth = false)
        {
            var ready = new TaskCompletionSource<TestWindow>();
            var thread = new Thread(() =>
            {
                var brushes = new[] { new SolidColorBrush(a), new SolidColorBrush(b) };
                var window = new System.Windows.Window
                {
                    WindowStyle = System.Windows.WindowStyle.None, ResizeMode = System.Windows.ResizeMode.NoResize, ShowInTaskbar = showInTaskbar,
                    Topmost = topmost, ShowActivated = false, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                    Left = x, Top = y, Width = width, Height = height, Background = brushes[0],
                };
                int n = 0;
                byte Mix(byte from, byte to, double t) => (byte)Math.Round(from + (to - from) * t);
                EventHandler render = (_, _) =>
                {
                    if (!smooth)
                    {
                        window.Background = brushes[n++ & 1];
                        return;
                    }
                    double t = n++ % 120 / 60.0;
                    if (t > 1) t = 2 - t;
                    window.Background = new SolidColorBrush(Color.FromRgb(Mix(a.R, b.R, t), Mix(a.G, b.G, t), Mix(a.B, b.B, t)));
                };
                CompositionTarget.Rendering += render;
                window.Show();
                ready.SetResult(new TestWindow(window) { _render = render });
                System.Windows.Threading.Dispatcher.Run();
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return ready.Task.GetAwaiter().GetResult();
        }

        public void Change(Action<System.Windows.Window> change) => _dispatcher.Invoke(() => change(_window));

        public void Dispose() => _dispatcher.InvokeShutdown();
    }

    [OptInFact("QUICKCLIP_TEST_CAPTURE")]
    public async Task Scaled_recordings_crop_before_scaling()
    {
        if (!CaptureEngine.IsAvailable) return;
        CaptureEngine.Initialize();
        var encoder = RecordingPresets.DefaultEncoder(await VideoEncoders.GetAvailableAsync());
        var monitor = Monitors.List().FirstOrDefault(m => m.IsPrimary);
        if (encoder == null || monitor == null) return; // no GPU encoder, or no screen (a disconnected remote session)

        // Windows Graphics Capture crops and scales; it only sends frames when the screen changes.
        var area = RecordingPresets.Area(monitor.Width, monitor.Height, "16:9");
        var (w, h) = RecordingPresets.OutputSize(area.Width, area.Height, 720);
        Assert.Null(CaptureEngine.Start(monitor.DeviceName, "16:9", 30, w, h, encoder.Id,
            RecordingPresets.VideoKbps(RecordingQuality.Low, w, h, 30, encoder.Family), RecordingPresets.AudioKbps,
            bufferSeconds: 10, cursor: true, splitChat: false, splitMusic: false, mics: [], separateMics: false));
        string clip = media.Out("engine-scaled.mp4");
        string? error;
        try
        {
            await Task.Delay(4000);
            error = await Task.Run(() => CaptureEngine.Save(clip, 3, "Test"));
        }
        finally
        {
            CaptureEngine.Stop();
        }
        if (error == "Nothing has been recorded yet.") return; // an idle screen gave it nothing to record
        Assert.Null(error);
        var info = await MediaInfo.ProbeAsync(clip);
        Assert.Equal((w, h), (info.Video!.Width, info.Video.Height));
        File.Delete(clip);
    }

    [OptInFact("QUICKCLIP_TEST_CAPTURE")]
    public async Task Records_the_center_of_the_monitor_at_full_size()
    {
        if (!CaptureEngine.IsAvailable) return;
        CaptureEngine.Initialize();
        var encoder = RecordingPresets.DefaultEncoder(await VideoEncoders.GetAvailableAsync());
        var monitor = Monitors.List().FirstOrDefault(m => m.IsPrimary);
        if (encoder == null || monitor == null) return; // no GPU encoder, or no screen (a disconnected remote session)

        // Unscaled, so Desktop Duplication copies just this rectangle. 4:3 crops any widescreen monitor.
        var area = RecordingPresets.Area(monitor.Width, monitor.Height, "4:3");
        string? error = CaptureEngine.Start(monitor.DeviceName, "4:3", 30, 0, 0, encoder.Id,
            RecordingPresets.VideoKbps(RecordingQuality.Low, area.Width, area.Height, 30, encoder.Family), RecordingPresets.AudioKbps,
            bufferSeconds: 10, cursor: true, splitChat: false, splitMusic: false, mics: [], separateMics: false);
        Assert.Null(error);
        string clip = media.Out("engine-center.mp4");
        try
        {
            await Task.Delay(2500);
            Assert.Null(await Task.Run(() => CaptureEngine.Save(clip, 1, "Test")));
        }
        finally
        {
            CaptureEngine.Stop();
        }

        var info = await MediaInfo.ProbeAsync(clip);
        Assert.Equal((area.Width, area.Height), (info.Video!.Width, info.Video.Height));
        File.Delete(clip);
    }

    [OptInFact("QUICKCLIP_TEST_CAPTURE")]
    public async Task A_stuck_capture_is_replaced_and_the_picture_comes_back()
    {
        if (await RecordAsync(async () =>
        {
            await Task.Delay(2000);
            CaptureEngine.TestFreezeVideo(4000); // hangs like a stuck capture call
            await Task.Delay(11000);
        }, saveSeconds: 12) is not var (frames, error)) return;
        Assert.Null(error);
        // The watchdog notices after 3 s and starts a new capture thread. While the frozen one still holds Desktop
        // Duplication the new one may have to start on Graphics Capture (few frames on an idle screen), then it
        // switches back. Either way the picture is back well before the end, and the frozen thread adds nothing.
        Assert.True(LargestGap(frames) < 10, $"gap of {LargestGap(frames):0.0} s");
        Assert.True(frames[^1] > 11, $"the picture didn't come back (last frame at {frames[^1]:0.0} s of 12)");
    }

    [OptInFact("QUICKCLIP_TEST_CAPTURE")]
    public async Task Capture_restarts_on_request_without_losing_the_buffer()
    {
        if (await RecordAsync(async () =>
        {
            await Task.Delay(3000);
            CaptureEngine.RestartVideo(); // as after a display change
            await Task.Delay(3000);
        }, saveSeconds: 5) is not var (frames, error)) return;
        Assert.Null(error);
        Assert.InRange(frames[0], 0, 0.5);    // the frames from before the restart are still there
        Assert.True(LargestGap(frames) < 1.5, $"gap of {LargestGap(frames):0.00} s");
    }

    [OptInFact("QUICKCLIP_TEST_CAPTURE")]
    public async Task A_flat_picture_starts_capture_again()
    {
        Log.SetEnabled(true);
        try
        {
            if (await RecordAsync(async () =>
            {
                await Task.Delay(1000);
                CaptureEngine.TestFlatBelow(int.MaxValue); // every keyframe now looks like a black screen
                await Task.Delay(7500);
            }, saveSeconds: 6) is not var (frames, error)) return;
            Assert.Null(error);
            Assert.True(LargestGap(frames) < 1.5, $"gap of {LargestGap(frames):0.00} s");

            DiagnosticCursor cursor = default;
            Assert.Contains(Log.Read(ref cursor)!.Entries, entry => entry.Category == DiagnosticCategory.Capture &&
                entry.Severity == DiagnosticSeverity.Warning && entry.Message == "Flat picture detected; restarting capture");
        }
        finally { Log.SetEnabled(false); }
    }

    /// <summary>
    /// Records the 16:9 center at 30 fps while <paramref name="during"/> runs, then saves; returns the video frame
    /// times, or null on a machine without a GPU encoder.
    /// </summary>
    private async Task<(List<double> Frames, string? Error)?> RecordAsync(Func<Task> during, int saveSeconds)
    {
        if (!CaptureEngine.IsAvailable) return null;
        CaptureEngine.Initialize();
        var encoder = RecordingPresets.DefaultEncoder(await VideoEncoders.GetAvailableAsync());
        var monitor = Monitors.List().FirstOrDefault(m => m.IsPrimary);
        if (encoder == null || monitor == null) return null;
        var area = RecordingPresets.Area(monitor.Width, monitor.Height, "16:9");
        Assert.Null(CaptureEngine.Start(monitor.DeviceName, "16:9", 30, 0, 0, encoder.Id,
            RecordingPresets.VideoKbps(RecordingQuality.Low, area.Width, area.Height, 30, encoder.Family), RecordingPresets.AudioKbps,
            bufferSeconds: 30, cursor: true, splitChat: false, splitMusic: false, mics: [], separateMics: false));
        string clip = media.Out($"engine-{Guid.NewGuid():N}.mp4");
        string? error;
        try
        {
            await during();
            error = await Task.Run(() => CaptureEngine.Save(clip, saveSeconds, "Test"));
        }
        finally
        {
            CaptureEngine.Stop();
        }
        var (_, packets, _) = await Proc.RunAsync(Deps.FFprobe!, ["-v", "error", "-select_streams", "v", "-show_entries", "packet=pts_time", "-of", "csv=p=0", clip]);
        var frames = packets.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => double.Parse(t.Trim().TrimEnd(','), System.Globalization.CultureInfo.InvariantCulture)).Order().ToList();
        File.Delete(clip);
        return (frames, error);
    }

    private static double LargestGap(List<double> frames) => frames.Zip(frames.Skip(1), (a, b) => b - a).DefaultIfEmpty(0).Max();
}
