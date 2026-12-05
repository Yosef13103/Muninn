using System.Runtime.InteropServices;

namespace QuickClip.Shell;

/// <summary>
/// QuickClip's entry in the Windows volume mixer: this process's audio session on the default output device.
/// The editor's preview volume is this level, so the slider and the mixer always agree.
/// </summary>
internal static class AppVolume
{
    private static readonly Guid OwnChange = Guid.NewGuid();
    private static readonly object Gate = new();
    private static string? _deviceId;
    private static ISimpleAudioVolume? _volume;
    private static IAudioSessionControl? _control;
    private static SessionEvents? _events;

    /// <summary>Raised off the WASAPI callback thread; read the current session after notification.</summary>
    public static event Action? ChangedElsewhere;

    // A temporary STA (for example a closed editor or a hidden test window) must
    // not own the cached COM subscription. MTA operations share one apartment and
    // are serialized. COM notifications themselves never wait for this gate.
    private static T OnMta<T>(Func<T> operation)
    {
        T Run() { lock (Gate) return operation(); }
        return Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA
            ? Run() : Task.Run(Run).GetAwaiter().GetResult();
    }

    public static (float Level, bool Muted)? Read() => OnMta<(float, bool)?>(() =>
    {
        if (Session() is not { } volume) return null;
        try
        {
            volume.GetMasterVolume(out float level);
            volume.GetMute(out bool muted);
            return (level, muted);
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Audio, "Reading the app volume failed", ex);
            Forget();
            return null;
        }
    });

    public static void SetLevel(float level) => OnMta(() =>
    {
        try
        {
            var context = OwnChange;
            Session()?.SetMasterVolume(Math.Clamp(level, 0f, 1f), ref context);
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Audio, "Setting the app volume failed", ex);
            Forget();
        }
        return true;
    });

    public static void SetMuted(bool muted) => OnMta(() =>
    {
        try
        {
            var context = OwnChange;
            Session()?.SetMute(muted, ref context);
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Audio, "Muting the app failed", ex);
            Forget();
        }
        return true;
    });

    public static void Refresh() => OnMta(() =>
    {
        try
        {
            using var device = DefaultDevice();
            if (_events?.Disconnected == true || device?.Id != _deviceId) Forget();
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Audio, "Checking the output device failed", ex);
            Forget();
        }
        return true;
    });

    internal static void ReleaseSession() => OnMta(() => { Forget(); return true; });

    private static ISimpleAudioVolume? Session()
    {
        if (_events?.Disconnected == true) Forget();
        if (_volume != null) return _volume;
        try
        {
            if (OpenSession() is not { } session) return null;
            var events = new SessionEvents();
            session.Control.RegisterAudioSessionNotification(events);
            (_deviceId, _control, _volume) = (session.DeviceId, session.Control, session.Volume);
            Volatile.Write(ref _events, events);
            return session.Volume;
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Audio, "Opening the app's audio session failed", ex);
            Forget();
            return null;
        }
    }

    /// <summary>This process's default audio session on the default output device, or null when there's no device.</summary>
    internal static (string? DeviceId, IAudioSessionControl Control, ISimpleAudioVolume Volume)? OpenSession()
    {
        using var device = DefaultDevice();
        if (device == null) return null;
        var iid = typeof(IAudioSessionManager).GUID;
        device.Com.Activate(ref iid, CoreAudio.ClsctxAll, IntPtr.Zero, out object o);
        var manager = (IAudioSessionManager)o;
        manager.GetAudioSessionControl(IntPtr.Zero, 0, out var control);
        manager.GetSimpleAudioVolume(IntPtr.Zero, 0, out var volume);
        return (device.Id, control, volume);
    }

    private static void Forget()
    {
        // Retire the generation before unregistering. A late callback cannot
        // disconnect or report a change on a newer default-device session.
        var events = Interlocked.Exchange(ref _events, null);
        try
        {
            if (_control != null && events != null) _control.UnregisterAudioSessionNotification(events);
        }
        catch { }
        (_deviceId, _control, _volume) = (null, null, null);
    }

    private sealed class Device(IMMDevice com) : IDisposable
    {
        public IMMDevice Com { get; } = com;
        public string? Id
        {
            get
            {
                if (Com.GetId(out IntPtr p) < 0) return null;
                try { return Marshal.PtrToStringUni(p); }
                finally { Marshal.FreeCoTaskMem(p); }
            }
        }
        public void Dispose() => Marshal.ReleaseComObject(Com);
    }

    private static Device? DefaultDevice()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            return enumerator.GetDefaultAudioEndpoint(CoreAudio.DataFlowRender, CoreAudio.RoleMultimedia, out var device) < 0 ? null : new Device(device);
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    private sealed class SessionEvents : IAudioSessionEvents
    {
        internal volatile bool Disconnected;
        public int OnDisplayNameChanged(IntPtr name, IntPtr context) => 0;
        public int OnIconPathChanged(IntPtr path, IntPtr context) => 0;
        public int OnChannelVolumeChanged(uint count, IntPtr volumes, uint changed, IntPtr context) => 0;
        public int OnGroupingParamChanged(IntPtr param, IntPtr context) => 0;
        public int OnStateChanged(int state) => 0;

        private void Notify()
        {
            if (!ReferenceEquals(Volatile.Read(ref _events), this)) return;
            ThreadPool.UnsafeQueueUserWorkItem(static (SessionEvents sender) =>
            {
                if (!ReferenceEquals(Volatile.Read(ref _events), sender)) return;
                var handlers = ChangedElsewhere;
                if (handlers == null) return;
                foreach (Action handler in handlers.GetInvocationList())
                    try { handler(); }
                    catch (Exception ex) { Log.Failure(DiagnosticCategory.Audio, "Volume notification subscriber failed", ex); }
            }, this, preferLocal: false);
        }

        public int OnSimpleVolumeChanged(float level, int muted, IntPtr context)
        {
            if (context == IntPtr.Zero || Marshal.PtrToStructure<Guid>(context) != OwnChange) Notify();
            return 0;
        }

        public int OnSessionDisconnected(int reason)
        {
            Disconnected = true;
            Notify();
            return 0;
        }
    }
}
