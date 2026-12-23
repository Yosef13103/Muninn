using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Muninn.Recording.Companion;

namespace Muninn.Recording;

/// <summary>P/Invoke surface of MuninnCapture.dll (src/Muninn.Capture). Struct layouts mirror Engine.h.</summary>
internal static partial class CaptureEngine
{
    internal enum MonitorBackend { Automatic, DesktopDuplication, GraphicsCapture, MonitorOnlyDuplication, MonitorOnlyGraphics, DiscordDwmMirror, GameWindowGraphics, GameDisplayFallback, ObsGame }
    internal enum VideoLoss { None, Interrupted, WindowChanged, WindowMinimized, WindowOccluded, WindowHidden,
        DisplayChanged, FrameTimeout, FrameReadFailed, WindowPaused }
    internal readonly record struct StartResult(string? Error, bool WindowUnavailable = false,
        bool MonitorUnavailable = false, bool ObsUnavailable = false)
    {
        // Native -1/-2 mean item-only refusal and no adopted graph; neither
        // arbitrary graph errors nor a contradictory success can authorize fallback.
        internal bool WindowRefusedAndReleased => !string.IsNullOrWhiteSpace(Error) && WindowUnavailable && !MonitorUnavailable;
        internal bool MonitorRefusedAndReleased => !string.IsNullOrWhiteSpace(Error) && MonitorUnavailable && !WindowUnavailable;
        internal bool ObsRefusedAndReleased =>
            !string.IsNullOrWhiteSpace(Error) && ObsUnavailable && !WindowUnavailable && !MonitorUnavailable;
    }
    internal enum NvencSpeed { BalancedP4, FasterP3, FastestP2 }
    [StructLayout(LayoutKind.Sequential)]
    internal struct VideoOptions
    {
        public MonitorBackend Backend;
        public NvencSpeed Preset;
        public int Diagnostics;
    }
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct GameWindow(IntPtr Handle, uint Thread, uint Process, long Started, IntPtr Monitor = default);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct DiscordConfig(int MainWidth, int Flags, IntPtr ImagePath, long GrantUntil);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct DiscordLayout(long Sequence, long FrameUs, int SourceRevision,
        int DrawableMask, int DrawableCount, int MainDrawable, int Wide, int Width, int Height, int Placeholder);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct DiscordTile(int Left, int Top, int Right, int Bottom);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ObsNtGrantV1(uint ProducerPid, ulong ProducerCreated,
        GameWindow Window, uint AdapterLow, int AdapterHigh, uint Width, uint Height);

    // Native duplicates the transferred handles synchronously. The broker owns the capability
    // for the capture session and may revoke it even while startup is in progress.
    internal sealed class ObsNtCapability : IDisposable
    {
        private sealed class LeaseHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            internal LeaseHandle() : base(true) { }
            internal void Adopt(IntPtr value) => SetHandle(value);

            protected override bool ReleaseHandle()
            {
                qc_obs_nt_release_v1(handle);
                return true;
            }
        }

        private readonly LeaseHandle _lease;
        internal SafeHandle Handle => _lease;
        private ObsNtCapability(LeaseHandle lease) => _lease = lease;

        internal static ObsNtCapability? TryCreate(SafeHandle producer, uint producerPid, ulong producerCreated,
            SafeHandle source, WindowOwner window, SafeHandle resource, SafeWaitHandle revoked,
            string displayDevice, string displayIdentity, uint adapterLow, int adapterHigh, uint width, uint height,
            ulong capturedAtMs, IReadOnlyList<CaptureDisplay>? displays = null)
        {
            if (producer.IsClosed || source.IsClosed || resource.IsClosed || revoked.IsClosed ||
                producer.IsInvalid || source.IsInvalid || resource.IsInvalid || revoked.IsInvalid) return null;
            var grant = new ObsNtGrantV1(producerPid, producerCreated,
                new(window.Handle, window.ThreadId, window.ProcessId, window.Started),
                adapterLow, adapterHigh, width, height);
            // Allocate the owner before acquiring the native capability.
            var owner = new ObsNtCapability(new LeaseHandle());
            try
            {
                IntPtr value;
                if (displays is null)
                    value = qc_obs_nt_create_v2(producer, source, resource, revoked,
                        in grant, displayDevice, displayIdentity, capturedAtMs);
                else
                {
                    if (displays.Count is < 1 or > 64) return null;
                    value = qc_obs_nt_create_v3(producer, source, resource, revoked, in grant,
                        displayDevice, displayIdentity, capturedAtMs,
                        displays.SelectMany(d => new[] { d.Device, d.Identity }).ToArray(), displays.Count);
                }
                if (value == IntPtr.Zero) return null;
                owner._lease.Adopt(value);
                return owner;
            }
            catch (EntryPointNotFoundException) { return null; }
            catch (DllNotFoundException) { return null; }
            catch (ObjectDisposedException) { return null; }
        }

        internal bool Refresh(ulong capturedAtMs)
        {
            try { return qc_obs_nt_refresh_v2(_lease, capturedAtMs) != 0; }
            catch (EntryPointNotFoundException) { return false; }
            catch (ObjectDisposedException) { return false; }
        }

        internal void Revoke()
        {
            if (_lease.IsClosed) return;
            try { qc_obs_nt_revoke_v1(_lease); }
            catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            Revoke();
            _lease.Dispose();
        }
    }

    private const string Dll = "MuninnCapture.dll";

    internal enum DiscordBorderPermission { Unsupported, PackageRequired, ConsentRequired, Denied, Granted, SystemDenied }

    [DllImport(Dll)]
    private static extern DiscordBorderPermission qc_discord_border_access(int request);

    internal static DiscordBorderPermission ReadDiscordBorderPermission(bool request = false)
    {
        if (!IsAvailable) return DiscordBorderPermission.Unsupported;
        try { return qc_discord_border_access(request ? 1 : 0); }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException)
        {
            return DiscordBorderPermission.Unsupported;
        }
    }

    internal static int DiscordCaptureFlags(bool allowWide, bool showBorder, DiscordBorderPermission permission) =>
        (allowWide ? 1 : 0) | (!showBorder && permission == DiscordBorderPermission.Granted ? 2 : 0);

    [StructLayout(LayoutKind.Sequential)]
    public struct Config
    {
        public IntPtr MonitorDevice;
        public int Fps;
        public int OutWidth;
        public int OutHeight;
        public int AspectWidth, AspectHeight;
        public IntPtr Encoder;
        public int VideoKbps;
        public int AudioKbps;
        public int BufferSeconds;
        public int CaptureCursor;
        public int SplitChat;
        public int SplitMusic;
        public int MicCount;
        public IntPtr MicDeviceIds;
        public IntPtr MicTitles;
        public int MicSeparate;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Stats
    {
        public int Running;
        public int Width;
        public int Height;
        public double Fps;
        public long BufferBytes;
        public double BufferSeconds;
        public long DroppedFrames;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ReplayMemoryStats
    {
        public long VideoPayloadBytes, AudioPayloadBytes, VideoPackets, AudioPackets;
        public long RetainedSpanUs, VideoSpanUs, ReferencedBufferBytes, SideDataBytes;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct Output
    {
        public int Adapter;
        public int OutputIndex;
        public int Left, Top, Right, Bottom;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string AdapterName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct AudioDevice
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Name;
        public int IsDefault;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EndpointConfig
    {
        public int Flow;
        public IntPtr DeviceId;
        public IntPtr Title;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void LogCallback(DiagnosticCategory category, DiagnosticSeverity severity, IntPtr message, int code);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    internal delegate void EndpointCallback(int flow, [MarshalAs(UnmanagedType.LPWStr)] string id,
        [MarshalAs(UnmanagedType.LPWStr)] string name, int isDefault);

    private static class DiagnosticCallback
    {
        internal static readonly LogCallback Handle = (category, severity, message, code) =>
        {
            if (!Log.Enabled) return;
            if (Marshal.PtrToStringUTF8(message) is { } summary)
                Log.Native(category, severity, summary, code == 0 ? null : code);
        };
    }
    private static readonly object InitializationGate = new();
    private static bool _initialized;
    private static bool _diagnosticLogging;

    public static bool IsAvailable => File.Exists(Path.Combine(AppContext.BaseDirectory, Dll));

    /// <summary>Connect native diagnostics before starting a capture session.</summary>
    public static void Initialize()
    {
        lock (InitializationGate)
        {
            if (_initialized) return;
            _diagnosticLogging = Log.Enabled;
            qc_set_diagnostic_log(_diagnosticLogging ? DiagnosticCallback.Handle : null);
            Volatile.Write(ref _initialized, true);
        }
    }

    internal static void UpdateDiagnosticLogging()
    {
        lock (InitializationGate)
        {
            bool enabled = Log.Enabled;
            if (!_initialized || _diagnosticLogging == enabled) return;
            qc_set_diagnostic_log(enabled ? DiagnosticCallback.Handle : null);
            _diagnosticLogging = enabled;
        }
    }

    public static IReadOnlyList<Output> EnumOutputs()
    {
        var buffer = new Output[16];
        int n = qc_enum_outputs(buffer, buffer.Length);
        return buffer.Take(Math.Min(n, buffer.Length)).ToList();
    }

    public static IReadOnlyList<AudioDevice> EnumMicrophones()
    {
        var buffer = new AudioDevice[32];
        int n = qc_enum_microphones(buffer, buffer.Length);
        return buffer.Take(Math.Min(n, buffer.Length)).ToList();
    }

    public static IReadOnlyList<AudioEndpoint> EnumAudioEndpoints()
    {
        var endpoints = new List<AudioEndpoint>();
        qc_enum_audio_endpoints((flow, id, name, isDefault) => endpoints.Add(new AudioEndpoint((EndpointFlow)flow, id, name, isDefault != 0)));
        return endpoints;
    }

    internal static IReadOnlyList<AudioEndpoint> ReadAudioInventory(Func<EndpointCallback, int>? enumerate = null)
    {
        var endpoints = new List<AudioEndpoint>();
        enumerate ??= qc_try_enum_audio_endpoints;
        int complete = enumerate((flow, id, name, isDefault) =>
            endpoints.Add(new AudioEndpoint((EndpointFlow)flow, id, name, isDefault != 0)));
        if (complete != 1 || endpoints.Any(e => !Enum.IsDefined(e.Flow) || string.IsNullOrWhiteSpace(e.Id)))
            throw new InvalidOperationException("Audio endpoint inventory incomplete.");
        return endpoints;
    }

    /// <param name="aspect">Record only the centered part of the monitor with this shape ("16:9"), or "" for all of it.
    /// The engine works the area out itself, again after a display change.</param>
    /// <param name="outWidth">Size to scale the area to, or 0 for its native size.</param>
    /// <param name="mics">Microphones to record (see <see cref="Microphones.Plan"/>).</param>
    /// <param name="separateMics">Each microphone on its own track, named by its title, instead of all on one Mic track.</param>
    public static string? Start(string monitorDevice, string aspect, int fps, int outWidth, int outHeight, string encoder, int videoKbps,
        int audioKbps, int bufferSeconds, bool cursor, bool splitChat, bool splitMusic, IReadOnlyList<Microphones.Input> mics,
        bool separateMics, IReadOnlyList<EndpointTrack>? endpointTracks = null, VideoOptions video = default, string? displayIdentity = null, WindowOwner? game = null,
        DiscordGroupDecision? companion = null, DiscordCompositionOptions? composition = null, long discordGrantUntil = 0) =>
        StartWithStatus(monitorDevice, aspect, fps, outWidth, outHeight, encoder, videoKbps, audioKbps,
            bufferSeconds, cursor, splitChat, splitMusic, mics, separateMics, endpointTracks, video,
            displayIdentity, game, companion, composition, discordGrantUntil).Error;

    internal static StartResult StartWithStatus(string monitorDevice, string aspect, int fps, int outWidth, int outHeight,
        string encoder, int videoKbps, int audioKbps, int bufferSeconds, bool cursor, bool splitChat, bool splitMusic,
        IReadOnlyList<Microphones.Input> mics, bool separateMics, IReadOnlyList<EndpointTrack>? endpointTracks,
        VideoOptions video, string? displayIdentity, WindowOwner? game, DiscordGroupDecision? companion,
        DiscordCompositionOptions? composition = null, long discordGrantUntil = 0,
        Func<WindowOwner, IntPtr>? discordMonitor = null, Obs.ObsTrialSession? obsTrial = null,
        IReadOnlyList<CaptureDisplay>? obsDisplays = null, ObsNtCapability? obsNt = null, bool showDiscordBorder = true,
        AppAudioSelection? appAudio = null)
    {
        var strings = new List<IntPtr>();
        IntPtr Uni(string? s) { var p = s == null ? IntPtr.Zero : Marshal.StringToHGlobalUni(s); strings.Add(p); return p; }
        IntPtr UniArray(IEnumerable<string> items)
        {
            var pointers = items.Select(Uni).ToList();
            var array = Marshal.AllocHGlobal(IntPtr.Size * Math.Max(1, pointers.Count));
            strings.Add(array);
            for (int i = 0; i < pointers.Count; i++) Marshal.WriteIntPtr(array, i * IntPtr.Size, pointers[i]);
            return array;
        }
        try
        {
            var config = new Config
            {
                MonitorDevice = Uni(monitorDevice),
                Fps = fps,
                OutWidth = outWidth,
                OutHeight = outHeight,
                AspectWidth = RecordingPresets.ParseAspect(aspect).Width,
                AspectHeight = RecordingPresets.ParseAspect(aspect).Height,
                Encoder = Marshal.StringToHGlobalAnsi(encoder),
                VideoKbps = videoKbps,
                AudioKbps = audioKbps,
                BufferSeconds = bufferSeconds,
                CaptureCursor = cursor ? 1 : 0,
                SplitChat = splitChat ? 1 : 0,
                SplitMusic = splitMusic ? 1 : 0,
                MicCount = mics.Count,
                MicDeviceIds = UniArray(mics.Select(m => m.DeviceId)),
                MicTitles = UniArray(mics.Select(m => m.Title)),
                MicSeparate = separateMics ? 1 : 0,
            };
            strings.Add(config.Encoder);
            var error = new char[1024];
            var tracks = (endpointTracks ?? []).Select(t => new EndpointConfig
                {
                    Flow = (int)t.Flow,
                    DeviceId = Uni(t.DeviceId),
                    Title = Uni(t.Label),
                }).ToArray();
            int count = endpointTracks == null ? -1 : tracks.Length;
            if (video.Backend == MonitorBackend.DiscordDwmMirror && companion == null)
                return new("Discord window mirroring requires authorized companion windows.");
            if (companion != null && (game != null || displayIdentity != null || discordMonitor == null || !ValidDiscordGroup(companion)))
                return new("The authorized companion window group is unavailable.");
            composition ??= DiscordCompositionOptions.Default;
            bool hasObs = obsTrial is not null || obsNt is not null;
            if ((video.Backend == MonitorBackend.ObsGame) != hasObs || (obsTrial is not null && obsNt is not null) ||
                (hasObs && (game is null || companion is not null || displayIdentity is null)))
                return new("Invalid private OBS game capture authorization.");
            CaptureDisplay[] grants = obsTrial is null ? [] : obsDisplays?.ToArray() ?? [new CaptureDisplay(monitorDevice, displayIdentity!)];
            if (obsTrial is not null && (grants.Length is < 1 or > 64 || !grants.Any(g =>
                string.Equals(g.Device, monitorDevice, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(g.Identity, displayIdentity, StringComparison.OrdinalIgnoreCase))))
                return new("The OBS game's initial display is not authorized.");
            AppSourceV1[]? apps = null;
            if (appAudio != null)
            {
                if (splitChat || splitMusic || separateMics || mics.Count != 0 || endpointTracks == null ||
                    !endpointTracks.SequenceEqual(AudioSourcePlan.ForApps(appAudio).Endpoints!) || !appAudio.IsCurrent())
                    return new("A selected audio source changed. Choose the running apps again in Audio settings.");
                // Explicitly cleared selections stay on the exact endpoint path
                // with zero playback sources, even when there's no mic either.
                if (!appAudio.Empty)
                {
                    if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, AudioRouting.AppAudioMinimumBuild))
                        return new("Application audio requires Windows build 20348 or later.");
                    apps = appAudio.Mixer is { Enabled:true } mixer ? PrepareMixer(mixer) : AppSources(appAudio);
                    if (apps.Length == 0)
                        return new("A selected audio source changed. Choose the running apps again in Audio settings.");
                }
            }
            var window = game is { } owner ? new GameWindow(owner.Handle, owner.ThreadId, owner.ProcessId, owner.Started) : default;
            int started;
            if (obsNt != null)
                started = apps == null
                    ? qc_start_obs_nt_v1(ref config, tracks, count, ref video, displayIdentity!, window, obsNt.Handle, error, error.Length)
                    : qc_start_obs_nt_apps_v1(ref config, tracks, count, apps, apps.Length, ref video, displayIdentity!, window,
                        obsNt.Handle, error, error.Length);
            else if (obsTrial != null)
            {
                var displays = UniArray(grants.SelectMany(g => new[] { g.Device, g.Identity }));
                started = apps == null
                    ? qc_start_obs_game_v3(ref config, tracks, count, ref video, displayIdentity!, window, obsTrial.TextureHandle,
                        obsTrial.HostProcess, obsTrial.HostCreated, obsTrial.Revocation, displays, grants.Length, error, error.Length)
                    : qc_start_obs_game_apps_v1(ref config, tracks, count, apps, apps.Length, ref video, displayIdentity!, window,
                        obsTrial.TextureHandle, obsTrial.HostProcess, obsTrial.HostCreated, obsTrial.Revocation, displays, grants.Length, error, error.Length);
            }
            else if (companion != null)
            {
                var windows = DiscordWindows(companion, discordMonitor!);
                var main = companion.Main?.Handle ?? IntPtr.Zero;
                var options = new DiscordConfig(composition.MainWidth, DiscordCaptureFlags(composition.AllowWide, showDiscordBorder,
                    showDiscordBorder ? DiscordBorderPermission.Unsupported : ReadDiscordBorderPermission()),
                    Uni(composition.ImagePath), discordGrantUntil);
                started = apps == null
                    ? qc_start_discord_group(ref config, tracks, count, ref video, windows, windows.Length, main, options, error, error.Length)
                    : qc_start_discord_group_apps_v1(ref config, tracks, count, apps, apps.Length, ref video,
                        windows, windows.Length, main, options, error, error.Length);
            }
            else if (game != null)
                started = apps == null
                    ? qc_start_with_source(ref config, tracks, count, ref video, displayIdentity, window, error, error.Length)
                    : qc_start_with_source_apps_v1(ref config, tracks, count, apps, apps.Length, ref video, displayIdentity, window, error, error.Length);
            else
                started = apps == null
                    ? qc_start_with_display(ref config, tracks, count, ref video, displayIdentity, error, error.Length)
                    : qc_start_with_source_apps_v1(ref config, tracks, count, apps, apps.Length, ref video,
                        displayIdentity, IntPtr.Zero, error, error.Length);
            return started > 0 ? default : new(new string(error).TrimEnd('\0'), started == -1, started == -2);
        }
        catch (ObjectDisposedException) when (obsNt is not null)
        {
            return new("OBS NT texture authorization was revoked.");
        }
        finally
        {
            foreach (var p in strings) if (p != IntPtr.Zero) Marshal.FreeHGlobal(p);
        }
    }

    private static bool ValidDiscordGroup(DiscordGroupDecision group, bool allowPlaceholder = false) =>
        group.Status == DiscordGroupStatus.Eligible &&
        ((allowPlaceholder && group.PlaceholderOnly && group.Targets.Count == 0 && group.Main == null) ||
         (!group.PlaceholderOnly && group.Targets.Count >= 1 && group.Targets.Count <= (group.Main == null
            ? DiscordGroupPolicy.MaxPopouts : DiscordGroupPolicy.MaxWindows))) &&
        (group.Main == null || group.Targets.Contains(group.Main.Value)) &&
        group.Targets.Select(owner => owner.Handle).Distinct().Count() == group.Targets.Count &&
        group.Targets.All(GameDetector.IsCurrent);

    private static GameWindow[] DiscordWindows(DiscordGroupDecision group, Func<WindowOwner, IntPtr> monitor) =>
        group.Targets.Select(owner => new GameWindow(owner.Handle, owner.ThreadId, owner.ProcessId, owner.Started, monitor(owner))).ToArray();

    internal static bool UpdateCompanionWindows(DiscordGroupDecision group, Func<WindowOwner, IntPtr> monitor) =>
        ValidDiscordGroup(group, allowPlaceholder: true) &&
        qc_update_discord_group(DiscordWindows(group, monitor), group.Targets.Count, group.Main?.Handle ?? IntPtr.Zero) != 0;

    internal static DiscordLayout? GetDiscordLayout() =>
        qc_get_discord_layout(out var layout) != 0 ? layout : null;

    internal static int PlanDiscordPreview(int width, int height, bool allowWide, int mainWidth,
        int mainSlot, int mask, DiscordTile[] tiles)
    {
        if (!IsAvailable || tiles.Length != DiscordGroupPolicy.MaxWindows) return 0;
        // Settings can be the first consumer of the engine on a fresh, disarmed profile.
        Initialize();
        return qc_plan_discord_layout(width, height, allowWide ? 1 : 0, mainWidth, mainSlot, mask, tiles);
    }

    public static void Stop() => qc_stop();

    internal static bool VideoSourceLost() => qc_video_source_lost() != 0;
    internal static VideoLoss VideoSourceLoss() => (VideoLoss)qc_video_source_lost();
    internal static void SetGameWindowGrace(int seconds)
    {
        try { qc_set_game_window_grace(seconds); }
        catch (EntryPointNotFoundException) { } // Older engines still retire on minimize.
    }
    internal static bool HasVideoOutput() => qc_has_video_output() != 0;
    internal static bool TestAuthorizedVideoInvalidation(bool stall) => qc_test_authorized_video_invalidation(stall ? 1 : 0) != 0;
    internal static bool TestWindowItemRefusal(int hr) => qc_test_window_item_refusal(hr) != 0;
    internal static bool TestGameVideoInvalidation(MonitorBackend backend, bool stall) => qc_test_game_video_invalidation((int)backend, stall ? 1 : 0) != 0;

    /// <summary>Starts screen capture again (the display changed, so the running capture may have gone stale).</summary>
    public static void RestartVideo() => qc_restart_video();

    /// <summary>Records <paramref name="window"/> (a game's) instead of the monitor at this size and bitrate; zero goes back to the monitor.</summary>
    public static void SetCaptureWindow(IntPtr window, int width, int height, int videoKbps) =>
        qc_set_capture_window((ulong)window.ToInt64(), width, height, videoKbps);

    /// <summary>Tests: makes the capture thread hang, the way a stuck capture call would.</summary>
    internal static void TestFreezeVideo(int milliseconds) => qc_test_freeze_video(milliseconds);

    /// <summary>Tests: for this long the source yields no new frames (0 ends it), as an unchanging display would.</summary>
    internal static void TestQuietVideo(int milliseconds) => qc_test_quiet_video(milliseconds);

    /// <summary>Tests: counts keyframes smaller than this many bytes as a flat (black) picture.</summary>
    internal static void TestFlatBelow(int bytes) => qc_test_flat_below(bytes);

    /// <summary>Tests: where a process's sound was found in Desktop's capture to take it out, or null while it isn't.</summary>
    internal static long? TestSubtractOffset(uint pid) => qc_test_subtract_offset(pid) is var offset && offset != long.MinValue ? offset : null;

    /// <summary>Tests: plays quiet noise from this process for a while (returns at once).</summary>
    internal static void TestPlayNoise(int milliseconds, float amplitude) => qc_test_play_noise(milliseconds, amplitude);

    /// <summary>Mirrors qc::ProcessLoopbackProbe.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessLoopbackProbe
    {
        public int Build, Gate, Activate, Initialize, Start, Read;
        public long Packets, NonzeroPackets;
        public float Peak;
    }

    /// <summary>Tests: plays generated noise from this process and captures it through process loopback,
    /// including <paramref name="pid"/>'s tree (0 = this process) or everything but it. Blocks for the duration.</summary>
    internal static ProcessLoopbackProbe TestProcessLoopback(uint pid, bool include, int milliseconds, float amplitude)
    {
        qc_test_process_loopback(pid, include ? 1 : 0, milliseconds, amplitude, out var probe);
        return probe;
    }

    /// <summary>Tests only: arms the next start (endpoint mode with no endpoints) to record "Game", "Chat" and
    /// "Music" stems as strict process-loopback INCLUDE captures of these generated child processes, bound to their
    /// creation stamps. Never a system, endpoint or microphone capture; one-shot, stale after 30 s; empty disarms.</summary>
    internal static bool TestArmFixtureAudio(IReadOnlyList<(uint Pid, long Started)> stems)
    {
        uint[] pids = [.. stems.Select(s => s.Pid)];
        long[] started = [.. stems.Select(s => s.Started)];
        return qc_test_arm_fixture_audio_v1(pids, started, pids.Length) == 1;
    }

    /// <summary>Tests: source-free arming rules (validation, one-shot consumption, expiry).</summary>
    internal static bool TestFixtureAudioArming() => qc_test_fixture_audio_arming() == 1;

    /// <summary>Tests: folds interleaved 7.1 float frames to stereo as process loopback capture does.</summary>
    internal static float[] TestDownmix71(float[] surround)
    {
        var stereo = new float[surround.Length / 8 * 2];
        qc_test_downmix71(surround, surround.Length / 8, stereo);
        return stereo;
    }

    /// <summary>Which apps each track records; see <see cref="AudioRouting"/>.</summary>
    public static void SetAudioProcesses(AudioRouting.Plan plan) =>
        qc_set_audio_processes(plan.Exclude, [.. plan.Desktop], plan.Desktop.Count, [.. plan.Chat], plan.Chat.Count, [.. plan.Music], plan.Music.Count,
            [.. plan.Subtract], plan.Subtract.Count);

    // Explicit call-local ABI value; profile is a compile-time app identity.
    private static int RecordingMetadataProfile => AppProfile.IsPersonal ? 1 : 0;

    public static string? Save(string path, int seconds, string title)
    {
        var error = new char[1024];
        return qc_save_metadata_v1(path, seconds, title, error, error.Length, RecordingMetadataProfile) != 0 ? null : new string(error).TrimEnd('\0');
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ReplayPosition
    {
        public long Session, EventUs, FrameUs, Sequence, FirstSequence, Source;
    }

    // Fixed-window Graphics Capture status; mirrors QcWindowCaptureStatus in Engine.h.
    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowCaptureStatus
    {
        public long Session, Source, Frames, QuietUs, RetainedUs;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ReplaySpan
    {
        public long FirstUs, LastUs, AvailableUs, DurationUs, FirstSource, LastSource;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ReplayAnchor
    {
        public long Sequence, OffsetUs;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ReplayVideo
    {
        public int Width, Height, FpsNumerator, FpsDenominator;
    }

    internal static ReplayPosition? GetReplayPosition() =>
        qc_get_replay_position(out var position) != 0 ? position : null;

    internal static ReplayPosition? GetReplayEpochPosition(out long sourceStartUs) =>
        qc_get_replay_epoch_position(out var position, out sourceStartUs) != 0 ? position : null;

    internal static bool IsDesktopPublicationEpochCurrent(ReplayPosition position) =>
        qc_is_desktop_publication_epoch_current(position.Session, position.Source) != 0;

    internal static bool IsDiscordReplayEpochCurrent(ReplayPosition position) =>
        qc_is_discord_replay_epoch_current(position.Session, position.Source) != 0;

    internal static ReplayPosition? GetReplayEpochPositionAt(long requestClockUs, out long sourceStartUs) =>
        qc_get_replay_epoch_position_at(requestClockUs, out var position, out sourceStartUs) != 0 ? position : null;

    internal static ReplayPosition? GetReplayEpochStatus(out long sourceStartUs, out long retainedStartUs) =>
        qc_get_replay_epoch_status(out var position, out sourceStartUs, out retainedStartUs) != 0 ? position : null;

    internal static WindowCaptureStatus? ReadWindowCaptureStatus()
    {
        try { return qc_get_window_capture_status_v1(out var status) != 0 ? status : null; }
        catch (EntryPointNotFoundException) { return null; }
    }

    internal static string? SaveReplay(string path, int seconds, string title, ReplayPosition position, bool bounded,
        ReplayAnchor[] anchors, out ReplaySpan span) =>
        SaveReplay(path, seconds, title, position, bounded, anchors, out span, out _);

    internal static string? SaveReplay(string path, int seconds, string title, ReplayPosition position, bool bounded,
        ReplayAnchor[] anchors, out ReplaySpan span, out ReplayVideo video)
    {
        var error = new char[1024];
        return qc_save_replay_with_video_metadata_v1(path, seconds, title, position.Session, bounded ? position.EventUs : -1, out span,
            anchors, anchors.Length, out video, error, error.Length, RecordingMetadataProfile) != 0 ? null : new string(error).TrimEnd('\0');
    }

    /// <summary>Save the minimal decodable MKV source covering a session-relative
    /// interval. The returned first keyframe may predate fromUs: trim only the
    /// logical manifest interval, never assume frame-aligned file boundaries.</summary>
    internal static string? SaveReplayRange(string path, long fromUs, long toUs,
        string title, ReplayPosition position, out ReplaySpan span, out ReplayVideo video,
        out bool shortenedAtSessionStart, ReplayAnchor[]? standaloneAnchors = null, string? packetProof = null,
        bool roundStartForward = true)
    {
        if (position.Session == 0 || position.Source <= 0 || fromUs < 0 || toUs <= fromUs ||
            toUs > position.EventUs || Path.GetExtension(path) != ".mkv")
            throw new ArgumentOutOfRangeException(nameof(fromUs), "Invalid shared source interval.");
        var error = new char[1024];
        int status = qc_save_replay_epoch_range_with_video_metadata_v1(path, fromUs, toUs, title, position.Session, position.Source,
            out span, out video, standaloneAnchors, standaloneAnchors?.Length ?? 0,
            standaloneAnchors != null && roundStartForward ? 1 : 0, error, error.Length, packetProof, RecordingMetadataProfile);
        shortenedAtSessionStart = status == 2;
        return status != 0 ? null : new string(error).TrimEnd('\0');
    }

    /// <summary>Native packet-proof ownership. Mirrors QcProofOwnership (40 bytes).</summary>
    internal enum ProofOwnershipStatus { None = 0, Created = 1, Refused = 2, Discarded = 3, Orphaned = 4 }

    /// <summary>Identity of the proof file the native CREATE_NEW handle created. Ownership is
    /// this identity, never the later existence of a file at the proof path.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ProofOwnership
    {
        public int Status;
        public uint Reserved;
        public ulong VolumeSerial;
        public ulong FileIdLow;
        public ulong FileIdHigh;
        public long Bytes;

        public readonly ProofOwnershipStatus Kind => Status is >= 0 and <= 4 ? (ProofOwnershipStatus)Status : ProofOwnershipStatus.None;
        public readonly bool HasIdentity => FileIdLow != 0 || FileIdHigh != 0;
        /// <summary>A complete, flushed proof this save created and may publish.</summary>
        public readonly bool Created => Kind == ProofOwnershipStatus.Created && HasIdentity && Bytes > 0;
        /// <summary>This save created the file (complete or not) and may remove that exact file.</summary>
        public readonly bool Owned => (Kind is ProofOwnershipStatus.Created or ProofOwnershipStatus.Orphaned) && HasIdentity && Bytes >= 0;
    }

    /// <summary>As <see cref="SaveReplayRange"/>, also reporting exact native proof ownership.
    /// A null result with an owned proof means media failed and native already tried exact
    /// removal; callers clean up only through <paramref name="proofOwnership"/>.</summary>
    internal static string? SaveReplayRangeWithProof(string path, long fromUs, long toUs,
        string title, ReplayPosition position, out ReplaySpan span, out ReplayVideo video,
        out bool shortenedAtSessionStart, string? packetProof, out ProofOwnership proofOwnership,
        ReplayAnchor[]? standaloneAnchors = null, bool roundStartForward = true)
    {
        // Null saves the media without packet evidence; an empty path is still a caller error.
        if (packetProof != null) ArgumentException.ThrowIfNullOrEmpty(packetProof);
        if (position.Session == 0 || position.Source <= 0 || fromUs < 0 || toUs <= fromUs ||
            toUs > position.EventUs || Path.GetExtension(path) != ".mkv")
            throw new ArgumentOutOfRangeException(nameof(fromUs), "Invalid shared source interval.");
        var error = new char[1024];
        int status = qc_save_replay_epoch_range_with_proof_metadata_v1(path, fromUs, toUs, title, position.Session, position.Source,
            out span, out video, standaloneAnchors, standaloneAnchors?.Length ?? 0,
            standaloneAnchors != null && roundStartForward ? 1 : 0, error, error.Length, packetProof, out proofOwnership, RecordingMetadataProfile);
        shortenedAtSessionStart = status == 2;
        return status != 0 ? null : new string(error).TrimEnd('\0');
    }

    public static Stats GetStats()
    {
        qc_get_stats(out var stats);
        return stats;
    }

    internal static bool TryGetReplayMemoryStats(out ReplayMemoryStats stats)
    {
        stats = default;
        return Volatile.Read(ref _initialized) && qc_try_get_replay_memory_stats(out stats) != 0;
    }

    // Mirrors the 96-byte versioned native ABI. A snapshot is diagnostic
    // evidence, never permission to capture or change scope.
    internal enum ObsContentState { Waiting, Unavailable, Sampling, SuspectStatic, DeliveryStall }
    [StructLayout(LayoutKind.Sequential)]
    internal struct ObsContentHealth
    {
        public ObsContentState State;
        public int Generation;
        public long Session, Source, PublicationAgeUs, CopyAgeUs, SampleAgeUs, StaticUs;
        public ulong Copies, MissingSlots, Samples, Changes, Misses;
    }

    internal static ObsContentHealth? ReadObsContentHealth()
    {
        if (!Volatile.Read(ref _initialized)) return null;
        try { return qc_try_get_obs_content_health_v1(out var health) != 0 ? health : null; }
        catch (EntryPointNotFoundException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowMotionResult { public int Samples, Changes, Misses; public long StartedUs, FinishedUs; }

    /// <summary>Bounded same-window Windows Graphics Capture motion sample (no pixels leave native code). The caller must
    /// hold current authorization for window capture of this owner; native code refuses changed, hidden, minimized,
    /// cloaked or display-affinity-protected windows. Times share the GetTickCount64 clock in microseconds.</summary>
    internal static CaptureRecoveryPolicy.Motion? ProbeWindowMotion(CaptureRecoveryPolicy.Target target, int durationMs, bool quietWindow = false)
    {
        var owner = target.Owner;
        try
        {
            WindowMotionResult r;
            int complete = quietWindow
                ? qc_probe_quiet_window_v1(owner.Handle, owner.ProcessId, owner.ThreadId, (ulong)owner.Started,
                    durationMs, target.Epoch.Session, target.Epoch.Source, out r)
                : qc_probe_window_motion_v1(owner.Handle, owner.ProcessId, owner.ThreadId, (ulong)owner.Started,
                    durationMs, out r);
            return complete != 0
                ? new(target, r.StartedUs, r.FinishedUs, r.Samples, r.Changes, true) : null;
        }
        catch (EntryPointNotFoundException) { return null; }
    }

    public static string VideoDiagnostics()
    {
        var text = new char[8192];
        qc_video_diagnostics(text, text.Length);
        return new string(text).TrimEnd('\0');
    }

    public static string DisplayDiagnostics()
    {
        var text = new char[8192];
        qc_display_diagnostics(text, text.Length);
        return new string(text).TrimEnd('\0');
    }

    [DllImport(Dll)] private static extern void qc_set_diagnostic_log(LogCallback? callback);
    [DllImport(Dll)] private static extern int qc_enum_outputs([Out] Output[] outputs, int max);
    [DllImport(Dll)] private static extern int qc_enum_microphones([Out] AudioDevice[] devices, int max);
    [DllImport(Dll)] private static extern void qc_enum_audio_endpoints(EndpointCallback callback);
    [DllImport(Dll)] private static extern int qc_try_enum_audio_endpoints(EndpointCallback callback);
    [DllImport(Dll, CharSet = CharSet.Unicode)] private static extern int qc_start(ref Config config, [Out] char[] error, int errorLength);
    [DllImport(Dll, CharSet = CharSet.Unicode)] private static extern int qc_start_endpoints(ref Config config, [In] EndpointConfig[] endpoints,
        int count, [Out] char[] error, int errorLength);
    [DllImport(Dll, CharSet = CharSet.Unicode)] private static extern int qc_start_with_display(ref Config config, [In] EndpointConfig[] endpoints,
        int count, ref VideoOptions video, string? displayIdentity, [Out] char[] error, int errorLength);
    [DllImport(Dll, CharSet = CharSet.Unicode)] private static extern void qc_video_diagnostics([Out] char[] text, int length);
    [DllImport(Dll, CharSet = CharSet.Unicode)] private static extern void qc_display_diagnostics([Out] char[] text, int length);
    [DllImport(Dll, CharSet = CharSet.Unicode)]
    private static extern int qc_start_discord_group(ref Config config,
        [In] EndpointConfig[] endpoints, int count, ref VideoOptions video,
        [In] GameWindow[] windows, int windowCount, IntPtr main, in DiscordConfig composition,
        [Out] char[] error, int errorLength);
    [DllImport(Dll)]
    private static extern int qc_update_discord_group([In] GameWindow[] windows, int count, IntPtr main);
    [DllImport(Dll)]
    private static extern int qc_get_discord_layout(out DiscordLayout layout);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int qc_plan_discord_layout(int width, int height, int allowWide, int mainWidth,
        int mainSlot, int mask, [Out] DiscordTile[] tiles);
    [DllImport(Dll)] private static extern void qc_stop();
    [DllImport(Dll)] private static extern void qc_restart_video();
    [DllImport(Dll)] private static extern void qc_set_capture_window(ulong window, int width, int height, int videoKbps);
    [DllImport(Dll)] private static extern void qc_test_freeze_video(int milliseconds);
    [DllImport(Dll)] private static extern void qc_test_quiet_video(int milliseconds);
    [DllImport(Dll)] private static extern void qc_test_flat_below(int bytes);
    [DllImport(Dll)] private static extern int qc_test_arm_fixture_audio_v1(uint[] pids, long[] started, int count);
    [DllImport(Dll)] private static extern int qc_test_fixture_audio_arming();
    [DllImport(Dll)] private static extern void qc_set_audio_processes(uint desktopExclude, uint[] desktopInclude, int desktopCount,
        uint[] chat, int chatCount, uint[] music, int musicCount, uint[] subtract, int subtractCount);
    [DllImport(Dll)] private static extern long qc_test_subtract_offset(uint pid);
    [DllImport(Dll)] private static extern void qc_test_process_loopback(uint pid, int include, int milliseconds, float amplitude,
        out ProcessLoopbackProbe probe);
    [DllImport(Dll)] private static extern void qc_test_downmix71(float[] surround, int frames, [Out] float[] stereo);
    [DllImport(Dll)] private static extern void qc_test_play_noise(int milliseconds, float amplitude);
    [DllImport(Dll, CharSet = CharSet.Unicode)] private static extern int qc_start_with_source(ref Config config,
        [In] EndpointConfig[] endpoints, int count, ref VideoOptions video, string? displayIdentity, in GameWindow game,
        [Out] char[] error, int errorLength);
    [DllImport(Dll, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr qc_obs_nt_create_v2(SafeHandle producer, SafeHandle source, SafeHandle resource,
        SafeWaitHandle revoked, in ObsNtGrantV1 grant, string displayDevice, string displayIdentity, ulong capturedAtMs);

    [DllImport(Dll, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr qc_obs_nt_create_v3(SafeHandle producer, SafeHandle source, SafeHandle resource,
        SafeWaitHandle revoked, in ObsNtGrantV1 grant, string displayDevice, string displayIdentity, ulong capturedAtMs,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] displays, int displayCount);

    [DllImport(Dll, ExactSpelling = true)]
    private static extern int qc_obs_nt_refresh_v2(SafeHandle capability, ulong capturedAtMs);

    [DllImport(Dll, ExactSpelling = true)]
    private static extern void qc_obs_nt_revoke_v1(SafeHandle capability);

    [DllImport(Dll, ExactSpelling = true)]
    private static extern void qc_obs_nt_release_v1(IntPtr capability);

    [DllImport(Dll, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int qc_start_obs_nt_v1(ref Config config, [In] EndpointConfig[] endpoints, int count,
        ref VideoOptions video, string displayIdentity, in GameWindow game, SafeHandle capability,
        [Out] char[] error, int errorLength);

    [DllImport(Dll, CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int qc_obs_display_adapter(string monitorDevice);
    [DllImport(Dll, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int qc_start_obs_game_v3(ref Config config,
        [In] EndpointConfig[] endpoints,int count,ref VideoOptions video,string displayIdentity,in GameWindow game,
        uint texture, SafeHandle host, ulong hostCreated, SafeHandle revoked, IntPtr displays, int displayCount,
        [Out] char[] error, int errorLength);
    [DllImport(Dll)] private static extern int qc_video_source_lost();
    [DllImport(Dll)] private static extern void qc_set_game_window_grace(int seconds);
    [DllImport(Dll)] private static extern int qc_has_video_output();
    [DllImport(Dll)] private static extern int qc_test_authorized_video_invalidation(int stall);
    [DllImport(Dll)] private static extern int qc_test_window_item_refusal(int hr);
    [DllImport(Dll)] private static extern int qc_test_game_video_invalidation(int backend, int stall);
    [DllImport(Dll, CharSet = CharSet.Unicode)] private static extern int qc_save_metadata_v1(string path, int seconds, string title, [Out] char[] error, int errorLength, int profile);
    [DllImport(Dll)] private static extern int qc_get_stats(out Stats stats);
    [DllImport(Dll)] private static extern int qc_try_get_replay_memory_stats(out ReplayMemoryStats stats);
    [DllImport(Dll)] private static extern int qc_try_get_obs_content_health_v1(out ObsContentHealth health);
    [DllImport(Dll)] private static extern int qc_probe_window_motion_v1(IntPtr window, uint processId, uint threadId,
        ulong processCreated, int durationMs, out WindowMotionResult result);
    [DllImport(Dll)] private static extern int qc_get_window_capture_status_v1(out WindowCaptureStatus status);
    [DllImport(Dll)] private static extern int qc_probe_quiet_window_v1(IntPtr window, uint processId, uint threadId,
        ulong processCreated, int durationMs, long session, long source, out WindowMotionResult result);
    [DllImport(Dll)] private static extern int qc_get_replay_position(out ReplayPosition position);
    [DllImport(Dll)] private static extern int qc_get_replay_epoch_position(out ReplayPosition position, out long sourceStartUs);
    [DllImport(Dll)] private static extern int qc_get_replay_epoch_position_at(long requestClockUs, out ReplayPosition position, out long sourceStartUs);
    [DllImport(Dll)] private static extern int qc_is_discord_replay_epoch_current(long session, long source);
    [DllImport(Dll)] private static extern int qc_is_desktop_publication_epoch_current(long session, long source);
    [DllImport(Dll)] private static extern int qc_get_replay_epoch_status(out ReplayPosition position, out long sourceStartUs, out long retainedStartUs);
    [DllImport(Dll, CharSet = CharSet.Unicode)] private static extern int qc_save_replay_epoch_range_with_video_metadata_v1(
        string path, long fromUs, long toUs, string title, long session, long source,
        out ReplaySpan span, out ReplayVideo video, [In, Out] ReplayAnchor[]? anchors, int count, int roundStartForward,
        [Out] char[] error, int errorLength, string? packetProof, int profile);
    [DllImport(Dll, CharSet = CharSet.Unicode)] private static extern int qc_save_replay_epoch_range_with_proof_metadata_v1(
        string path, long fromUs, long toUs, string title, long session, long source,
        out ReplaySpan span, out ReplayVideo video, [In, Out] ReplayAnchor[]? anchors, int count, int roundStartForward,
        [Out] char[] error, int errorLength, string? packetProof, out ProofOwnership proofOwnership, int profile);
    [DllImport(Dll, CharSet = CharSet.Unicode)] private static extern int qc_save_replay_with_video_metadata_v1(string path, int seconds, string title,
        long session, long requestUs, out ReplaySpan span, [In, Out] ReplayAnchor[] anchors, int count, out ReplayVideo video,
        [Out] char[] error, int errorLength, int profile);
}
