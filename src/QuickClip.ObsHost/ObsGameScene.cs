using System.Runtime.InteropServices;
using QuickClip.Recording.Obs;

namespace QuickClip.ObsHost;

// Adapted from Kairos 1.1.2 (2df7237c), Engine/CapturePipeline.cs CreateSource,
// AddToScene and Teardown, Native/Obs.cs. GPL-2.0-or-later, used under GPL-3.0.
// One game-only scene on the host's exclusive output channel. No fallback or audio.
// The caller must own exact-target admission and revocation: an OBS selector is not
// a PID/HWND authorization token. Do not expose this primitive to arbitrary targets.
internal sealed unsafe class ObsGameScene : IObsTargetCapture
{
    private readonly IntPtr _obs;
    private readonly Func<bool> _stillAdmitted;
    private readonly ObsHookSignals? _signals;
    private IntPtr _scene, _source, _signalHandler;
    private GCHandle _signalTarget;
    private bool _attached, _disposed;

    private ObsGameScene(IntPtr obs, Func<bool> stillAdmitted, ObsHookSignals? signals) =>
        (_obs, _stillAdmitted, _signals) = (obs, stillAdmitted, signals);

    public bool IsValid => !_disposed && _attached && _stillAdmitted();
    private IntPtr Export(string name) => NativeLibrary.GetExport(_obs, name);

    [StructLayout(LayoutKind.Sequential)]
    private struct Vec2(float x, float y) { public float X = x, Y = y; }

    internal static ObsGameScene Start(IntPtr obs, string selector, uint canvasWidth,
        uint canvasHeight, Func<bool> stillAdmitted, Func<bool> hookFree, bool cursor, bool limitHookFramerate,
        ObsHookSignals? signals = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(selector);
        if (canvasWidth == 0 || canvasHeight == 0)
            throw new ArgumentOutOfRangeException(nameof(canvasWidth));
        if (!stillAdmitted()) throw new InvalidOperationException("Target no longer admitted");
        var capture = new ObsGameScene(obs, stillAdmitted, signals);
        try
        {
            capture.Create(selector, canvasWidth, canvasHeight, stillAdmitted, hookFree, cursor, limitHookFramerate);
            return capture;
        }
        catch { capture.Dispose(); throw; }
    }

    internal (uint Width, uint Height) Size => _source == IntPtr.Zero ? (0u, 0u) :
        (((delegate* unmanaged[Cdecl]<IntPtr, uint>)Export("obs_source_get_width"))(_source),
         ((delegate* unmanaged[Cdecl]<IntPtr, uint>)Export("obs_source_get_height"))(_source));

    private void Create(string selector, uint w, uint h, Func<bool> stillAdmitted, Func<bool> hookFree, bool cursor, bool limitHookFramerate)
    {
        var data = ((delegate* unmanaged[Cdecl]<IntPtr>)Export("obs_data_create"))();
        if (data == IntPtr.Zero) throw new InvalidOperationException("OBS settings creation failed");
        try
        {
            void SetString(string key, string value) => WithUtf8(key, k => WithUtf8(value, v =>
                ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)Export("obs_data_set_string"))(data, k, v)));
            void SetBool(string key, bool value) => WithUtf8(key, k =>
                ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, byte, void>)Export("obs_data_set_bool"))(data, k, value ? (byte)1 : (byte)0));
            SetString("capture_mode", "window");
            SetString("window", selector);
            WithUtf8("priority", k => ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, long, void>)Export("obs_data_set_int"))(data, k, 1));
            SetBool("capture_cursor", cursor);
            SetBool("capture_audio", false);
            SetBool("capture_overlays", false);
            // OBS 33.0.3 stock defaults to off (half output-frame interval).
            // Only the hook copy cadence changes; output video FPS and admission do not.
            SetBool("limit_framerate", limitHookFramerate);
            // Keep all other stock hook defaults; no protected-process override.
            if (!stillAdmitted()) throw new InvalidOperationException("Target no longer admitted");
            WithUtf8("game_capture", id => WithUtf8("QuickClip game", name =>
                _source = ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr>)Export("obs_source_create"))(id, name, data, IntPtr.Zero)));
            if (_source == IntPtr.Zero) throw new InvalidOperationException("OBS game source creation failed");
        }
        finally { ((delegate* unmanaged[Cdecl]<IntPtr, void>)Export("obs_data_release"))(data); }
        ConnectHookSignals();

        WithUtf8("QuickClip game scene", name =>
            _scene = ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Export("obs_scene_create"))(name));
        if (_scene == IntPtr.Zero) throw new InvalidOperationException("OBS game scene creation failed");
        var item = ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)Export("obs_scene_add"))(_scene, _source);
        if (item == IntPtr.Zero) throw new InvalidOperationException("OBS scene item creation failed");
        ((delegate* unmanaged[Cdecl]<IntPtr, int, void>)Export("obs_sceneitem_set_bounds_type"))(item, 2); // scale inner
        ((delegate* unmanaged[Cdecl]<IntPtr, uint, void>)Export("obs_sceneitem_set_bounds_alignment"))(item, 0); // center
        var bounds = new Vec2(w, h);
        var pos = new Vec2(0, 0);
        ((delegate* unmanaged[Cdecl]<IntPtr, Vec2*, void>)Export("obs_sceneitem_set_bounds"))(item, &bounds);
        ((delegate* unmanaged[Cdecl]<IntPtr, Vec2*, void>)Export("obs_sceneitem_set_pos"))(item, &pos);
        if (!stillAdmitted()) throw new InvalidOperationException("Target no longer admitted");
        if (!hookFree()) throw new InvalidOperationException("The OBS game hook is busy.");
        ((delegate* unmanaged[Cdecl]<uint, IntPtr, void>)Export("obs_set_output_source"))(0, SceneSource());
        _attached = true;
    }

    private IntPtr SceneSource() =>
        ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Export("obs_scene_get_source"))(_scene);

    // Pinned 33.0.3 game_capture_create registers "hooked" and "unhooked" on the
    // source's own signal handler. Connected before the source is shown, so no
    // hook epoch can be missed; never global and never altering the hook.
    private void ConnectHookSignals()
    {
        if (_signals is null) return;
        _signalHandler = ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Export("obs_source_get_signal_handler"))(_source);
        if (_signalHandler == IntPtr.Zero) throw new InvalidOperationException("OBS game source signals unavailable");
        _signalTarget = GCHandle.Alloc(_signals);
        IntPtr param = GCHandle.ToIntPtr(_signalTarget);
        HookSignal("signal_handler_connect", "unhooked", &OnUnhookedSignal, param);
        HookSignal("signal_handler_connect", "hooked", &OnHookedSignal, param);
    }

    // signal_handler_disconnect takes the signal's mutex, which signal_handler_signal
    // holds while invoking callbacks: after it returns no callback is running.
    private void DisconnectHookSignals()
    {
        if (_signalHandler == IntPtr.Zero || !_signalTarget.IsAllocated) return;
        IntPtr param = GCHandle.ToIntPtr(_signalTarget);
        try
        {
            HookSignal("signal_handler_disconnect", "unhooked", &OnUnhookedSignal, param);
            HookSignal("signal_handler_disconnect", "hooked", &OnHookedSignal, param);
        }
        finally
        {
            _signalHandler = IntPtr.Zero;
            _signalTarget.Free();
        }
    }

    private void HookSignal(string export, string signal, delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> callback, IntPtr param)
    {
        var function = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>, IntPtr, void>)
            Export(export);
        IntPtr name = Marshal.StringToCoTaskMemUTF8(signal);
        try { function(_signalHandler, name, callback, param); }
        finally { Marshal.FreeCoTaskMem(name); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnUnhookedSignal(IntPtr data, IntPtr calldata)
    {
        try { (GCHandle.FromIntPtr(data).Target as ObsHookSignals)?.Unhooked(); }
        catch { /* Never unwind into libobs. The epoch stays unproven only by its own state. */ }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnHookedSignal(IntPtr data, IntPtr calldata)
    {
        try { (GCHandle.FromIntPtr(data).Target as ObsHookSignals)?.Hooked(); }
        catch { /* Never unwind into libobs. */ }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // Before detaching: teardown's own stop_capture must not reach the epoch.
        DisconnectHookSignals();
        if (_attached)
            ((delegate* unmanaged[Cdecl]<uint, IntPtr, void>)Export("obs_set_output_source"))(0, IntPtr.Zero);
        if (_source != IntPtr.Zero)
        {
            ((delegate* unmanaged[Cdecl]<IntPtr, void>)Export("obs_source_remove"))(_source);
            ((delegate* unmanaged[Cdecl]<IntPtr, void>)Export("obs_source_release"))(_source);
            _source = IntPtr.Zero;
        }
        if (_scene != IntPtr.Zero)
        {
            ((delegate* unmanaged[Cdecl]<IntPtr, void>)Export("obs_source_remove"))(SceneSource());
            ((delegate* unmanaged[Cdecl]<IntPtr, void>)Export("obs_scene_release"))(_scene);
            _scene = IntPtr.Zero;
        }
        var wait = (delegate* unmanaged[Cdecl]<byte>)Export("obs_wait_for_destroy_queue");
        for (int i = 0; i < 10 && wait() != 0; i++) { }
    }

    private static void WithUtf8(string value, Action<IntPtr> action)
    {
        var p = Marshal.StringToCoTaskMemUTF8(value);
        try { action(p); }
        finally { Marshal.FreeCoTaskMem(p); }
    }
}

// Receiver for one game source's "unhooked"/"hooked" signals (OBS graphics
// thread). Records the hook epoch only; no logging, I/O or window walks.
internal sealed class ObsHookSignals(ObsHookEpoch epoch, ObsHookTarget hook)
{
    internal void Unhooked() => epoch.Unhooked(hook.PeekMap());
    internal void Hooked() => epoch.Hooked();
}
