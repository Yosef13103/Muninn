using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Muninn.Shell;

internal sealed partial class ClipNotificationOverlay
{
    // Both banners and the live pill are HWNDs placed in physical monitor pixels, not WPF DIPs.
    // WPF or a capture overlay can propose the original Left/Top again on a focus or DPI change.
    private (int X, int Y, int Width, int Height)? _anchorRect;
    private bool _anchorRestoreQueued;
    private const uint NoSize = 0x0001, NoMove = 0x0002, NoZOrder = 0x0004, NoActivate = 0x0010,
        HideWindow = 0x0080, NoOwnerZOrder = 0x0200;

    private bool ShowAnchored(Rect frame)
    {
        var want = ((int)Math.Round(frame.X), (int)Math.Round(frame.Y), (int)Math.Round(frame.Width), (int)Math.Round(frame.Height));
        _anchorRect = want;
        // Put the HWND in place while still hidden; never flash on the previous or primary monitor.
        if (!SetWindowPos(_handle, new IntPtr(-1), want.Item1, want.Item2, want.Item3, want.Item4, NoActivate | NoOwnerZOrder))
            return false;
        _window!.Show();
        return SetWindowPos(_handle, IntPtr.Zero, want.Item1, want.Item2, want.Item3, want.Item4, NoZOrder | NoActivate | NoOwnerZOrder);
    }

    private IntPtr ObserveAnchor(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_disposed || _anchorRect is not { } want) return IntPtr.Zero;
        if (message == 0x0046 && lParam != IntPtr.Zero) // WM_WINDOWPOSCHANGING
        {
            var position = Marshal.PtrToStructure<NativePosition>(lParam);
            if ((position.Flags & HideWindow) != 0) return IntPtr.Zero;
            bool moving = (position.Flags & NoMove) == 0;
            bool sizing = (position.Flags & NoSize) == 0;
            if (moving && (position.X != want.X || position.Y != want.Y) ||
                sizing && (position.Width != want.Width || position.Height != want.Height))
            {
                if (moving) { position.X = want.X; position.Y = want.Y; }
                if (sizing) { position.Width = want.Width; position.Height = want.Height; }
                Marshal.StructureToPtr(position, lParam, false);
            }
        }
        else if (message == 0x0047 && !_anchorRestoreQueued && _window is { } window) // WM_WINDOWPOSCHANGED
        {
            // Some Win32 moves suppress WM_WINDOWPOSCHANGING. This backup also catches
            // a late WPF correction without fighting other topmost windows.
            _anchorRestoreQueued = true;
            window.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
            {
                _anchorRestoreQueued = false;
                RestoreOverlayPlacement();
            }));
        }
        return IntPtr.Zero;
    }

    internal bool RestoreOverlayPlacement()
    {
        if (_disposed || !IsVisible || _anchorRect is not { } want || _handle == IntPtr.Zero) return false;
        var prior = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try
        {
            if (!GetWindowRect(_handle, out var now)) return false;
            if (now.Left == want.X && now.Top == want.Y && now.Right - now.Left == want.Width && now.Bottom - now.Top == want.Height)
                return false;
            bool repaired = SetWindowPos(_handle, IntPtr.Zero, want.X, want.Y, want.Width, want.Height, NoZOrder | NoActivate | NoOwnerZOrder);
            if (repaired) PlaceDesktopDisplayPicker(null, EventArgs.Empty);
            return repaired;
        }
        finally { if (prior != IntPtr.Zero) SetThreadDpiAwarenessContext(prior); }
    }

    private static double DisplayScale(Display display) =>
        double.IsFinite(display.DpiScale) && display.DpiScale > 0 ? display.DpiScale : 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePosition
    {
        public IntPtr Window, InsertAfter;
        public int X, Y, Width, Height;
        public uint Flags;
    }
}
