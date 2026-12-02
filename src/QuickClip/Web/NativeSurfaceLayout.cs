namespace QuickClip.Web;

/// <summary>Device-pixel rectangle relative to the host window's client area.</summary>
internal readonly record struct DeviceRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IntersectsWith(DeviceRect other) =>
        X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;
}

/// <summary>Why the native playback surface is hidden. Any reason hides it; none means it may show.</summary>
[Flags]
internal enum SurfaceHideReason
{
    None = 0,
    NoLayout = 1,
    Modal = 2,
    Scrolling = 4,
    Navigating = 8,
    Minimized = 16,
    Closing = 32,
    InvalidLayout = 64,
    OverlapsControls = 128,
}

/// <summary>
/// Deterministic CSS-pixel → device-pixel conversion and validation for the
/// native sibling surface. The page reports layout in CSS pixels of the top
/// document; the host converts with the window's current DPI scale and page
/// zoom. Anything non-finite, empty, out of the client area or overlapping a
/// reported HTML control rectangle is rejected so the HWND never covers controls.
/// </summary>
internal static class NativeSurfaceLayout
{
    public const double MinScale = 0.5;
    public const double MaxScale = 8.0;
    public const int MinSideDevicePixels = 16;
    public const int MaxControlRects = 32;

    /// <param name="dpiScale">Monitor DPI / 96 for the host window.</param>
    /// <param name="zoom">WebView2 ZoomFactor (1.0 when not zoomed).</param>
    public static bool TryConvert(double x, double y, double width, double height, double dpiScale, double zoom,
        int clientWidth, int clientHeight, out DeviceRect rect)
    {
        rect = default;
        double scale = dpiScale * zoom;
        if (!double.IsFinite(scale) || scale < MinScale || scale > MaxScale) return false;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || !double.IsFinite(height)) return false;
        if (width <= 0 || height <= 0 || x < 0 || y < 0) return false;
        if (clientWidth <= 0 || clientHeight <= 0) return false;

        // Snap outward edges inward: the surface must never exceed the reported box.
        double left = Math.Ceiling(x * scale), top = Math.Ceiling(y * scale);
        double right = Math.Floor((x + width) * scale), bottom = Math.Floor((y + height) * scale);
        if (right > clientWidth || bottom > clientHeight) return false;
        if (right - left < MinSideDevicePixels || bottom - top < MinSideDevicePixels) return false;
        rect = new((int)left, (int)top, (int)(right - left), (int)(bottom - top));
        return true;
    }

    // WPF has trusted arranged slot/ancestor geometry, unlike untrusted web
    // layout. Clip only to these actual bounds; never relax the web admission.
    internal static bool TryClipNativeSlot(DeviceRect slot,DeviceRect videoRow,DeviceRect stage,int clientWidth,int clientHeight,out DeviceRect rect)
    {
        rect=default;
        if(clientWidth<=0||clientHeight<=0||slot.Width<=0||slot.Height<=0||videoRow.Width<=0||videoRow.Height<=0||stage.Width<=0||stage.Height<=0)return false;
        long left=Math.Max(0,Math.Max(slot.X,Math.Max(videoRow.X,stage.X)));
        long top=Math.Max(0,Math.Max(slot.Y,Math.Max(videoRow.Y,stage.Y)));
        long right=Math.Min(clientWidth,Math.Min((long)slot.X+slot.Width,Math.Min((long)videoRow.X+videoRow.Width,(long)stage.X+stage.Width)));
        long bottom=Math.Min(clientHeight,Math.Min((long)slot.Y+slot.Height,Math.Min((long)videoRow.Y+videoRow.Height,(long)stage.Y+stage.Height)));
        if(right-left<MinSideDevicePixels||bottom-top<MinSideDevicePixels)return false;
        rect=new((int)left,(int)top,(int)(right-left),(int)(bottom-top));return true;
    }

    /// <summary>Converts a control rectangle conservatively (outward) so overlap tests err toward hiding.</summary>
    public static DeviceRect? ConvertControl(double x, double y, double width, double height, double scale)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || !double.IsFinite(height) ||
            !double.IsFinite(scale) || width <= 0 || height <= 0) return null;
        double left = Math.Floor(x * scale), top = Math.Floor(y * scale);
        double right = Math.Ceiling((x + width) * scale), bottom = Math.Ceiling((y + height) * scale);
        if (Math.Abs(left) > int.MaxValue / 4 || Math.Abs(top) > int.MaxValue / 4 ||
            Math.Abs(right) > int.MaxValue / 4 || Math.Abs(bottom) > int.MaxValue / 4) return null;
        return new((int)left, (int)top, (int)(right - left), (int)(bottom - top));
    }

    public static SurfaceHideReason Validate(DeviceRect? surface, IReadOnlyList<DeviceRect?> controls)
    {
        if (surface is not { } rect) return SurfaceHideReason.NoLayout;
        if (controls.Count > MaxControlRects) return SurfaceHideReason.InvalidLayout;
        foreach (var control in controls)
        {
            if (control is not { } c) return SurfaceHideReason.InvalidLayout;
            if (c.IntersectsWith(rect)) return SurfaceHideReason.OverlapsControls;
        }
        return SurfaceHideReason.None;
    }

    /// <summary>Largest rectangle with the media's original aspect ratio centred inside the surface (letterbox, no stretch).</summary>
    public static DeviceRect FitAspect(DeviceRect surface, int mediaWidth, int mediaHeight)
    {
        if (mediaWidth <= 0 || mediaHeight <= 0 || surface.Width <= 0 || surface.Height <= 0) return surface;
        // Integer math: deterministic across DPI and never larger than the surface.
        bool widthLimited = (long)mediaWidth * surface.Height >= (long)mediaHeight * surface.Width;
        int width = widthLimited ? surface.Width : (int)Math.Max(1, (long)surface.Height * mediaWidth / mediaHeight);
        int height = widthLimited ? (int)Math.Max(1, (long)surface.Width * mediaHeight / mediaWidth) : surface.Height;
        return new(surface.X + (surface.Width - width) / 2, surface.Y + (surface.Height - height) / 2, width, height);
    }
}

/// <summary>
/// Visibility state for the native sibling surface. Hide reasons are sticky
/// until explicitly cleared; a new layout only shows the surface when no
/// other reason holds. Pure state, so the host can apply it to any HWND.
/// </summary>
internal sealed class NativeSurfaceState
{
    private SurfaceHideReason _held = SurfaceHideReason.NoLayout;

    public DeviceRect? Bounds { get; private set; }
    public SurfaceHideReason Reasons => _held;
    public bool Visible => _held == SurfaceHideReason.None && Bounds != null;
    public event Action? Changed;

    public void Hold(SurfaceHideReason reason) => Update(_held | reason, Bounds);
    public void Release(SurfaceHideReason reason) =>
        Update(_held & ~reason, Bounds);

    public void ApplyLayout(DeviceRect? surface, IReadOnlyList<DeviceRect?> controls)
    {
        var verdict = NativeSurfaceLayout.Validate(surface, controls);
        const SurfaceHideReason layoutReasons = SurfaceHideReason.NoLayout | SurfaceHideReason.InvalidLayout | SurfaceHideReason.OverlapsControls;
        Update((_held & ~layoutReasons) | verdict, verdict == SurfaceHideReason.None ? surface : null);
    }

    private void Update(SurfaceHideReason held, DeviceRect? bounds)
    {
        if (held == _held && bounds == Bounds) return;
        _held = held;
        Bounds = bounds;
        Changed?.Invoke();
    }
}
