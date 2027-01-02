using System.Runtime.InteropServices;
using System.Windows;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    // Root.Margin only moves WPF content. Bound the actual borderless HWND to the
    // shell work area so maximizing never paints behind a reserved taskbar.
    private nint MaximizeBounds(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int WM_GETMINMAXINFO = 0x0024;
        if (message != WM_GETMINMAXINFO || lParam == 0 || fullscreen != null) return 0;
        var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref monitor)) return 0;
        var area = monitor.Work;
        var bounds = MaximizeArea(monitor.Monitor.Left, monitor.Monitor.Top,
            area.Left, area.Top, area.Right, area.Bottom);
        if (bounds.IsEmpty) return 0;
        var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        info.MaxPosition = new NativePoint { X = bounds.X, Y = bounds.Y };
        info.MaxSize = new NativePoint { X = bounds.Width, Y = bounds.Height };
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        info.MinTrackSize = new NativePoint
        {
            X = MinimumTrack(MinWidth, dpi.DpiScaleX, bounds.Width),
            Y = MinimumTrack(MinHeight, dpi.DpiScaleY, bounds.Height)
        };
        Marshal.StructureToPtr(info, lParam, false);
        handled = true;
        return 0;
    }

    // Centred in the area the taskbar leaves free, and no larger than it.
    internal static Rect StartBounds(Rect work, Size wanted)
    {
        double width = Math.Min(wanted.Width, work.Width), height = Math.Min(wanted.Height, work.Height);
        return new(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height);
    }

    internal static int MinimumTrack(double minimum, double scale, int available) =>
        (int)Math.Min(available, Math.Ceiling(minimum * scale));

    // Monitor and shell coordinates are already physical pixels, including mixed DPI.
    internal static Int32Rect MaximizeArea(int x, int y, int left, int top, int right, int bottom) =>
        left < x || top < y || right <= left || bottom <= top ? Int32Rect.Empty :
            new Int32Rect(left - x, top - y, right - left, bottom - top);
}
