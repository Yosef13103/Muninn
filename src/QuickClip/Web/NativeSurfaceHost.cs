using System.Runtime.InteropServices;

namespace QuickClip.Web;

/// <summary>
/// Reusable native sibling surface: a hidden child HWND of the web host's
/// top-level window, positioned above the WebView2 child only while
/// <see cref="NativeSurfaceState"/> says it may show. It is the intended
/// <c>wid</c> for the existing native renderer (MpvPlayer), so frames are
/// never serialized to the page. Created lazily by the web host only for the
/// opt-in native playback preview; the player is disposed before this HWND.
/// Physical/runtime acceptance is still pending parent-run fixture testing.
/// </summary>
internal sealed class NativeSurfaceHost : IDisposable
{
    private const int WS_CHILD = 0x40000000, WS_CLIPSIBLINGS = 0x04000000, WS_CLIPCHILDREN = 0x02000000;
    private const uint SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040, SWP_HIDEWINDOW = 0x0080;
    private const uint SWP_NOSIZE=1,SWP_NOMOVE=2,SWP_NOZORDER=4;
    private const int GWL_STYLE=-16,WS_VISIBLE=0x10000000;
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;

    private readonly NativeSurfaceState _state;
    private readonly IntPtr _parent;
    private IntPtr _hwnd;
    private DeviceRect? _appliedRect;
    internal int ShowTransitions { get; private set; }
    internal int HideTransitions { get; private set; }
    internal bool PlacementVisible => _hwnd!=IntPtr.Zero&&(GetWindowLong(_hwnd,GWL_STYLE)&WS_VISIBLE)!=0;
    internal bool ActuallyVisible => _hwnd!=IntPtr.Zero&&IsWindowVisible(_hwnd);
    internal void RetryPlacement()=>Apply();
    internal bool TryReadPlacement(out DeviceRect rect)
    {
        rect=default;
        if(_hwnd==IntPtr.Zero||!GetWindowRect(_hwnd,out var bounds))return false;
        var a=new Point{X=bounds.Left,Y=bounds.Top};var b=new Point{X=bounds.Right,Y=bounds.Bottom};
        if(!ScreenToClient(_parent,ref a)||!ScreenToClient(_parent,ref b)||b.X<=a.X||b.Y<=a.Y)return false;
        rect=new(a.X,a.Y,b.X-a.X,b.Y-a.Y);return true;
    }
    private readonly SubclassProc _proc;
    private bool _panning, _cropping;
    internal Func<int,int,bool>? CropStart { get; set; }
    internal Action<int,int>? CropMove { get; set; }
    internal Action<bool>? CropEnd { get; set; }
    internal Func<int,int,int?>? CropCursor { get; set; }
    internal Action? FocusRequested { get; set; }
    internal Action<int,int,int>? Zoom { get; set; }
    internal Func<int,int,bool>? PanStart { get; set; }
    internal Action<int,int>? PanMove { get; set; }
    internal Action? PanEnd { get; set; }
    internal Action? ResetZoom { get; set; }
    internal long InputCount { get; private set; }

    public NativeSurfaceHost(IntPtr parent, NativeSurfaceState state)
    {
        if (parent == IntPtr.Zero) throw new ArgumentException("A parent window is required.", nameof(parent));
        _state = state;_parent=parent;
        _proc = InputProc;
        _hwnd = CreateWindowEx(0, "STATIC", null, WS_CHILD | WS_CLIPSIBLINGS | WS_CLIPCHILDREN | 0x0100,
            0, 0, 1, 1, parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) throw new InvalidOperationException("Could not create the native surface.");
        if (!SetWindowSubclass(_hwnd, _proc, UIntPtr.Zero, IntPtr.Zero))
        { DestroyWindow(_hwnd); _hwnd=IntPtr.Zero; throw new InvalidOperationException("Could not install native input handler."); }
        _state.Changed += Apply;
        Apply();
    }

    /// <summary>Child window handle for the native renderer; zero after disposal.</summary>
    public IntPtr Handle => _hwnd;

    private void Apply()
    {
        if (_hwnd == IntPtr.Zero) return;
        bool wasVisible=PlacementVisible;
        if (_state.Visible && _state.Bounds is { } r)
        {
            if(wasVisible&&_appliedRect==r)return;
            // Keep the same child/decoder and resize in place. Do not send a
            // show flag on every placement; never collapse the native video to 0x0.
            if(SetWindowPos(_hwnd, HWND_TOP, r.X, r.Y, r.Width, r.Height,
                SWP_NOACTIVATE | (wasVisible?0:SWP_SHOWWINDOW)))
            {
                _appliedRect=r;
                if(!wasVisible&&PlacementVisible)ShowTransitions++;
                RefreshInput();return;
            }
            // Failed placement must not leave a stale HWND covering controls.
            Log.Event(DiagnosticCategory.Editor,"Native preview positioning failed",DiagnosticSeverity.Warning);
        }
        FinishPan();CancelCropInput();
        if(wasVisible||PlacementVisible)
        {
            SetWindowPos(_hwnd, HWND_TOP, 0, 0, 0, 0, SWP_NOACTIVATE|SWP_HIDEWINDOW|SWP_NOSIZE|SWP_NOMOVE|SWP_NOZORDER);
            if(PlacementVisible)ShowWindow(_hwnd,0);
            if(!PlacementVisible)HideTransitions++;
        }
        _appliedRect=null;
    }

    // Same routing strategy as the established WPF VideoHost. Disable only
    // the owned renderer's child HWNDs; never touch browser or other windows.
    internal void RefreshInput()
    {
        if (_hwnd == IntPtr.Zero) return;
        EnumChildWindows(_hwnd, (child,_) => { if (IsWindowEnabled(child)) EnableWindow(child,false); return true; },IntPtr.Zero);
    }

    private void FinishPan()
    {
        if (!_panning) return;
        _panning=false;
        PanEnd?.Invoke();
        if (GetCapture()==_hwnd) ReleaseCapture();
    }

    internal void CancelCropInput() => FinishCrop(false);
    private void FinishCrop(bool commit)
    {
        if (!_cropping) return;
        _cropping=false;
        try { CropEnd?.Invoke(commit); }
        finally { if(GetCapture()==_hwnd) ReleaseCapture(); }
    }

    private IntPtr InputProc(IntPtr hwnd,uint msg,IntPtr wp,IntPtr lp,UIntPtr _,IntPtr __)
    {
        try
        {
            int x=unchecked((short)(lp.ToInt64()&65535)),y=unchecked((short)((lp.ToInt64()>>16)&65535));
            bool ctrl=(wp.ToInt64()&8)!=0;
            switch(msg)
            {
                case 0x0084: return new IntPtr(1); // HTCLIENT
                case 0x0021: return new IntPtr(3); // MA_NOACTIVATE, keep web keyboard focus
                case 0x020A when ctrl:
                    var pt=new Point { X=x,Y=y };
                    if(ScreenToClient(hwnd,ref pt)) { InputCount++; Zoom?.Invoke(pt.X,pt.Y,unchecked((short)((wp.ToInt64()>>16)&65535))); }
                    return IntPtr.Zero;
                case 0x0020:
                    if(CropCursor!=null && (GetKeyState(0x11)&0x8000)==0)
                    {
                        if(GetCursorPos(out var cursor)&&ScreenToClient(hwnd,ref cursor)&&CropCursor(cursor.X,cursor.Y) is int shape)
                        {SetCursor(LoadCursor(IntPtr.Zero,new IntPtr(shape)));return new IntPtr(1);}
                    }
                    break;
                case 0x0201:
                    InputCount++;
                    FocusRequested?.Invoke();
                    if(ctrl && PanStart?.Invoke(x,y)==true) { _panning=true; SetCapture(hwnd); }
                    else if(!ctrl && CropStart?.Invoke(x,y)==true) { _cropping=true; SetCapture(hwnd); if(GetCapture()!=hwnd)FinishCrop(false); }
                    return IntPtr.Zero;
                case 0x0200 when _panning:
                    if((wp.ToInt64()&1)==0)FinishPan();else PanMove?.Invoke(x,y);
                    return IntPtr.Zero;
                case 0x0200 when _cropping:
                    if((wp.ToInt64()&1)==0)FinishCrop(false);else CropMove?.Invoke(x,y);
                    return IntPtr.Zero;
                case 0x0202:
                    if(_cropping){try{CropMove?.Invoke(x,y);}finally{FinishCrop(true);}}
                    FinishPan(); return IntPtr.Zero;
                case 0x0215:
                case 0x001F: FinishPan(); CancelCropInput(); break;
                case 0x0100 when (wp.ToInt64()==0x30 || wp.ToInt64()==0x60) && (GetKeyState(0x11)&0x8000)!=0:
                    ResetZoom?.Invoke();return IntPtr.Zero;
            }
        }
        catch(Exception ex) { Log.Failure(DiagnosticCategory.Editor,"Native preview input failed",ex); }
        return DefSubclassProc(hwnd,msg,wp,lp);
    }

    public void Dispose()
    {
        _state.Changed -= Apply;
        _state.Hold(SurfaceHideReason.Closing);
        FinishPan(); CancelCropInput();
        if (_hwnd != IntPtr.Zero) { RemoveWindowSubclass(_hwnd,_proc,UIntPtr.Zero);DestroyWindow(_hwnd); }
        _hwnd = IntPtr.Zero;
    }

    private delegate IntPtr SubclassProc(IntPtr hwnd,uint msg,IntPtr wp,IntPtr lp,UIntPtr id,IntPtr data);
    private delegate bool EnumProc(IntPtr child,IntPtr data);
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X,Y; }
    [StructLayout(LayoutKind.Sequential)] private struct WindowRect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd,out WindowRect rect);
    [DllImport("comctl32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowSubclass(IntPtr hwnd,SubclassProc proc,UIntPtr id,IntPtr data);
    [DllImport("comctl32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool RemoveWindowSubclass(IntPtr hwnd,SubclassProc proc,UIntPtr id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd,uint msg,IntPtr wp,IntPtr lp);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr hwnd,EnumProc proc,IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool EnableWindow(IntPtr hwnd,bool enabled);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hwnd,ref Point point);
    [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetCapture();
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern short GetKeyState(int key);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd,int command);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern IntPtr SetCursor(IntPtr cursor);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursor(IntPtr instance,IntPtr name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string? windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hwnd);
}
