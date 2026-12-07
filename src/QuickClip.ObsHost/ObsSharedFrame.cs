using System.Runtime.InteropServices;
using System.Diagnostics;

namespace QuickClip.ObsHost;

// GPU-only handoff: OBS renders the game scene, our existing native engine owns
// encoding, audio, replay retention and muxing. One keyed BGRA slot, never waits
// for the consumer and never reads gameplay pixels back to the CPU.
internal sealed unsafe class ObsSharedFrame : IDisposable
{
    private readonly IntPtr _obs;
    private readonly ObsGameScene _scene;
    private readonly IntPtr _hwnd;
    private readonly ObsSceneNtPublisher? _nt;
    private readonly ObsHookTarget? _hook;
    private readonly EventWaitHandle? _revoked;
    private readonly ObsProducerPacing? _pacing;
    private readonly Action<string>? _emitPacing;
    private readonly TaskCompletionSource<bool> _firstGameFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly delegate* unmanaged[Cdecl]<IntPtr, IntPtr> _textureObject;
    private ObsGamePlaceholder? _placeholder;
    private bool _hadGameFrame;
    private long _gameSignalAt;
    private readonly uint _width, _height;
    private IntPtr _texture, _render, _callbackParam;
    private GCHandle _self;
    private bool _registered, _first = true, _disposed;
    private volatile bool _failed;
    // Fixed startup-stage codes only; never export target metadata or pixels.
    private int _startupStage;
    private enum FrameStage { NoCallback, AdmissionLost, Minimized, SourceSizeZero, MainTextureMissing, WrongCanvas, CopyFailed, Published }
    private void StartupStage(FrameStage stage)
    {
        if (!_hadGameFrame) Volatile.Write(ref _startupStage, (int)stage);
    }
    internal string StartupStageCode => ((FrameStage)Volatile.Read(ref _startupStage)) switch
    {
        FrameStage.AdmissionLost => "admission-lost",
        FrameStage.Minimized => "minimized",
        FrameStage.SourceSizeZero => "source-size-zero",
        FrameStage.MainTextureMissing => "main-texture-missing",
        FrameStage.WrongCanvas => "wrong-canvas",
        FrameStage.CopyFailed => "copy-failed",
        FrameStage.Published => "published",
        _ => "no-callback",
    };
    internal uint Handle { get; private set; }
    internal long? ObservedHookFrameIntervalNs { get; private set; }
    internal bool IsValid => !_failed && !_disposed && (_nt?.IsValid ?? true);
    private readonly delegate* unmanaged[Cdecl]<IntPtr> _mainTexture;
    private readonly delegate* unmanaged[Cdecl]<IntPtr, int> _format;
    private readonly delegate* unmanaged[Cdecl]<IntPtr, uint> _texWidth, _texHeight;
    private readonly delegate* unmanaged[Cdecl]<IntPtr, ulong, uint, int> _acquire;
    private readonly delegate* unmanaged[Cdecl]<IntPtr, ulong, int> _release;
    private readonly delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> _copy;
    private readonly delegate* unmanaged[Cdecl]<void> _flush, _draw;
    private readonly delegate* unmanaged[Cdecl]<IntPtr, void> _resetRender, _endRender;
    private readonly delegate* unmanaged[Cdecl]<IntPtr, uint, uint, byte> _beginRender;
    private readonly delegate* unmanaged[Cdecl]<IntPtr, IntPtr> _renderTexture;
    private readonly delegate* unmanaged[Cdecl]<uint, Vec4*, float, byte, void> _clear;
    private readonly delegate* unmanaged[Cdecl]<float, float, float, float, float, float, void> _ortho;
    private readonly delegate* unmanaged[Cdecl]<void> _pushBlend, _popBlend;
    private readonly delegate* unmanaged[Cdecl]<int, int, void> _blend;

    [StructLayout(LayoutKind.Sequential)]
    private struct Vec4 { public float X, Y, Z, W; }

    private IntPtr Export(string name) => NativeLibrary.GetExport(_obs, name);

    internal ObsSharedFrame(IntPtr obs, ObsGameScene scene, uint width, uint height, IntPtr hwnd,
        ObsSceneNtPublisher? nt = null, ObsHookTarget? hook = null, EventWaitHandle? revoked = null,
        Action<string>? emitPacing = null)
    {
        (_obs, _scene, _width, _height, _hwnd, _nt) = (obs, scene, width, height, hwnd, nt);
        _hook = hook;
        _revoked = revoked;
        _emitPacing = emitPacing;
        _pacing = emitPacing is null ? null : new ObsProducerPacing();
        if (nt is not null) _textureObject = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Export("gs_texture_get_obj");
        _mainTexture = (delegate* unmanaged[Cdecl]<IntPtr>)Export("obs_get_main_texture");
        _format = (delegate* unmanaged[Cdecl]<IntPtr,int>)Export("gs_texture_get_color_format");
        _texWidth = (delegate* unmanaged[Cdecl]<IntPtr,uint>)Export("gs_texture_get_width");
        _texHeight = (delegate* unmanaged[Cdecl]<IntPtr,uint>)Export("gs_texture_get_height");
        _acquire = (delegate* unmanaged[Cdecl]<IntPtr,ulong,uint,int>)Export("gs_texture_acquire_sync");
        _release = (delegate* unmanaged[Cdecl]<IntPtr,ulong,int>)Export("gs_texture_release_sync");
        _copy = (delegate* unmanaged[Cdecl]<IntPtr,IntPtr,void>)Export("gs_copy_texture");
        _flush = (delegate* unmanaged[Cdecl]<void>)Export("gs_flush");
        _draw = (delegate* unmanaged[Cdecl]<void>)Export("obs_render_main_texture");
        _resetRender = (delegate* unmanaged[Cdecl]<IntPtr,void>)Export("gs_texrender_reset");
        _beginRender = (delegate* unmanaged[Cdecl]<IntPtr,uint,uint,byte>)Export("gs_texrender_begin");
        _endRender = (delegate* unmanaged[Cdecl]<IntPtr,void>)Export("gs_texrender_end");
        _renderTexture = (delegate* unmanaged[Cdecl]<IntPtr,IntPtr>)Export("gs_texrender_get_texture");
        _clear = (delegate* unmanaged[Cdecl]<uint,Vec4*,float,byte,void>)Export("gs_clear");
        _ortho = (delegate* unmanaged[Cdecl]<float,float,float,float,float,float,void>)Export("gs_ortho");
        _pushBlend = (delegate* unmanaged[Cdecl]<void>)Export("gs_blend_state_push");
        _popBlend = (delegate* unmanaged[Cdecl]<void>)Export("gs_blend_state_pop");
        _blend = (delegate* unmanaged[Cdecl]<int,int,void>)Export("gs_blend_function");
        try
        {
            Graphics(() =>
            {
                _texture = ((delegate* unmanaged[Cdecl]<uint,uint,int,uint,IntPtr,uint,IntPtr>)Export("gs_texture_create"))
                    (width,height,5,1,IntPtr.Zero,(1u<<2)|(nt is null ? (1u<<6) : 0u)); // Stable BGRA render target; NT path has no KMT slot
                _render = ((delegate* unmanaged[Cdecl]<int,int,IntPtr>)Export("gs_texrender_create"))(5,0);
                if (_texture == IntPtr.Zero || _render == IntPtr.Zero)
                    throw new InvalidOperationException("OBS shared texture allocation failed");
                _placeholder=new ObsGamePlaceholder(obs);
                if (nt is null)
                {
                    Handle = ((delegate* unmanaged[Cdecl]<IntPtr,uint>)Export("gs_texture_get_shared_handle"))(_texture);
                    if (Handle is 0 or uint.MaxValue) throw new InvalidOperationException("OBS shared texture export failed");
                }
            });
            _self = GCHandle.Alloc(this);
            _callbackParam = GCHandle.ToIntPtr(_self);
            ((delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<IntPtr,void>,IntPtr,void>)Export("obs_add_main_rendered_callback"))(&OnRendered,_callbackParam);
            _registered = true;
        }
        catch { Dispose(); throw; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnRendered(IntPtr param)
    {
        var self = (ObsSharedFrame)GCHandle.FromIntPtr(param).Target!;
        var pacing = self._pacing;
        long begin = pacing is null ? 0 : Stopwatch.GetTimestamp();
        try { self.Publish(); }
        catch { self.Fail(); }
        finally { if (pacing is not null) pacing.Callback(Stopwatch.GetTimestamp()-begin); }
    }

    internal bool WaitForGameFrame(TimeSpan timeout) =>
        _firstGameFrame.Task.Wait(timeout) && _firstGameFrame.Task.Result;

    private void Fail()
    {
        _failed = true;
        _revoked?.Set();
        _firstGameFrame.TrySetResult(false);
        _nt?.Fail();
    }

    private bool SceneCurrent()
    {
        if (_pacing is null) return _scene.IsValid;
        long begin = Stopwatch.GetTimestamp();
        try { return _scene.IsValid; }
        finally { _pacing.Admission(Stopwatch.GetTimestamp()-begin); }
    }

    private void Publish()
    {
        if (_failed || _disposed) return;
        if (!SceneCurrent()) { StartupStage(FrameStage.AdmissionLost); Fail(); return; }
        bool minimized=IsIconic(_hwnd);
        var main = _mainTexture();
        bool noSize = !minimized && (_scene.Size is (0, _) or (_, 0));
        bool placeholder = minimized || noSize || main == IntPtr.Zero;
        if (!_hadGameFrame)
            StartupStage(minimized ? FrameStage.Minimized : noSize ? FrameStage.SourceSizeZero :
                main == IntPtr.Zero ? FrameStage.MainTextureMissing : FrameStage.CopyFailed);
        // Do not report a successful first hook merely by producing a placeholder.
        if (placeholder && !_hadGameFrame) { _pacing?.InitialUnavailable(); return; }
        long now = Environment.TickCount64;
        if (!placeholder || minimized) _gameSignalAt = now;
        if (placeholder && !minimized && now - _gameSignalAt >= 5_000) { Fail(); return; }
        if (!placeholder && (_texWidth(main) != _width || _texHeight(main) != _height)) { StartupStage(FrameStage.WrongCanvas); Fail(); return; }
        // Creation holds key zero. Later publications are strictly non-blocking.
        if (_nt is null && !_first && _acquire(_texture,0,0) != 0) { _pacing?.SlotUnavailable(); return; }
        long holdStart = _pacing is null ? 0 : Stopwatch.GetTimestamp();
        _first = false;
        bool copied = false;
        long? hookIntervalNs = null;
        try
        {
            uint map = placeholder ? 0 : _hook?.VerifyGpuSurface() ?? 0;
            if (!placeholder && _format(main) == 5) { _copy(_texture,main); copied = true; }
            else
            {
                _resetRender(_render);
                if (!_beginRender(_render,_width,_height).Equals((byte)0))
                {
                    try
                    {
                        var clear = new Vec4 { W=1 };
                        _clear(1,&clear,0,0);
                        _ortho(0,_width,0,_height,-100,100);
                        _pushBlend();
                        try { _blend(1,0); if(placeholder)_placeholder!.Draw(minimized,_width,_height); else _draw(); }
                        finally { _popBlend(); }
                    }
                    finally { _endRender(_render); }
                    var rendered = _renderTexture(_render);
                    if (rendered != IntPtr.Zero) { _copy(_texture,rendered); copied = true; }
                }
            }
            _flush();
            if (copied && !SceneCurrent()) copied = false;
            if (copied && map != 0)
            {
                if (!_hadGameFrame) hookIntervalNs = _hook!.ReadFrameIntervalNs();
                if (_hook!.VerifyGpuSurface() != map) copied = false;
            }
            if (copied && _nt is not null) copied = _nt.Publish(_textureObject(_texture));
        }
        catch
        {
            copied = false;
            throw;
        }
        finally
        {
            // Do not publish a failed render. Mark the entire lease unusable.
            bool released = _nt is not null || _release(_texture,copied?1UL:0UL)==0;
            if (_pacing is not null) _pacing.Hold(Stopwatch.GetTimestamp()-holdStart);
            if (!released || !copied) { _pacing?.FailedPublication(); Fail(); }
            else
            {
                _pacing?.Published(placeholder);
                if (!placeholder && !_hadGameFrame)
                {
                    StartupStage(FrameStage.Published);
                    ObservedHookFrameIntervalNs = hookIntervalNs;
                    _hadGameFrame = true;
                    _firstGameFrame.TrySetResult(true);
                }
            }
        }
    }

    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);

    private void Graphics(Action action)
    {
        ((delegate* unmanaged[Cdecl]<void>)Export("obs_enter_graphics"))();
        try { action(); }
        finally { ((delegate* unmanaged[Cdecl]<void>)Export("obs_leave_graphics"))(); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_registered)
        {
            ((delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<IntPtr,void>,IntPtr,void>)Export("obs_remove_main_rendered_callback"))(&OnRendered,_callbackParam);
            _registered=false;
            // Removal synchronizes with the render callback. Never write per frame.
            if (_pacing is not null && _emitPacing is not null)
            {
                try { _emitPacing(_pacing.Counts()); _emitPacing(_pacing.Timing(Stopwatch.GetTimestamp())); }
                catch { /* Optional diagnostics must not prevent resource teardown. */ }
            }
        }
        Graphics(() =>
        {
            _nt?.Dispose();
            if (_self.IsAllocated) _self.Free();
            _placeholder?.Dispose(); _placeholder=null;
            if (_render != IntPtr.Zero) ((delegate* unmanaged[Cdecl]<IntPtr,void>)Export("gs_texrender_destroy"))(_render);
            if (_texture != IntPtr.Zero) ((delegate* unmanaged[Cdecl]<IntPtr,void>)Export("gs_texture_destroy"))(_texture);
            _texture=_render=IntPtr.Zero;
        });
    }
}
