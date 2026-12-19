using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;

namespace Muninn.Shell;

internal sealed partial class ClipNotificationOverlay
{
    // The original layered HUD stays click-through. Only the display icon gets an
    // owned, non-activating hit target; the camera, mic and other modes stay passive.
    private Window? _desktopPickerWindow;
    private Border? _desktopPickerTarget;
    private FrameworkElement? _desktopPickerPill;
    private Func<ContextMenu?>? _desktopDisplayMenu;
    internal IntPtr VisibleDesktopPickerHandle => _desktopPickerWindow is { IsVisible: true } window
        ? new WindowInteropHelper(window).Handle : IntPtr.Zero;
    private Rect _desktopPickerBounds = Rect.Empty;

    private void SetDesktopDisplayPicker(Func<ContextMenu?>? menu)
    {
        if (menu == null || _hud == null || _window?.IsVisible != true)
        {
            ClearDesktopDisplayPicker();
            return;
        }
        _desktopDisplayMenu = menu;
        if (_desktopPickerPill == _hud.SourcePill) return;
        _desktopPickerPill = _hud.SourcePill;
        _desktopPickerPill.LayoutUpdated += PlaceDesktopDisplayPicker;
        PlaceDesktopDisplayPicker(null, EventArgs.Empty);
    }

    private void ClearDesktopDisplayPicker()
    {
        if (_desktopPickerPill != null) _desktopPickerPill.LayoutUpdated -= PlaceDesktopDisplayPicker;
        _desktopPickerPill = null;
        _desktopDisplayMenu = null;
        _desktopPickerBounds = Rect.Empty;
        if (_desktopPickerTarget?.ContextMenu is { } menu) menu.IsOpen = false;
        if (_desktopPickerTarget != null) _desktopPickerTarget.ContextMenu = null;
        _desktopPickerWindow?.Hide();
    }

    private void PlaceDesktopDisplayPicker(object? sender, EventArgs e)
    {
        if (_desktopPickerPill is not { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0 } pill ||
            PresentationSource.FromVisual(pill) == null || _window?.IsVisible != true) return;
        var prior = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try
        {
            // WPF's screen origin can lag behind a native anchor repair on another DPI
            // monitor. Map the actual arranged pill into the current HUD client pixels.
            if (_surface is not { ActualWidth: > 0, ActualHeight: > 0 } surface ||
                !GetClientRect(_handle, out var client)) return;
            var origin = new PickerPoint();
            if (!ClientToScreen(_handle, ref origin)) return;
            var inside = pill.TransformToAncestor(surface).TransformBounds(
                new Rect(0, 0, pill.ActualWidth, pill.ActualHeight));
            if (!GetWindowRect(_handle, out var hud)) return;
            var clientPixels = new Rect(origin.X, origin.Y, client.Right - client.Left, client.Bottom - client.Top);
            var bounds = PickerPixels(inside, new Size(surface.ActualWidth, surface.ActualHeight), clientPixels);
            // On mixed DPI, client and outer bounds can round one pixel apart. Keep the
            // independent hit HWND inside this exact outer frame, with a pixel of tolerance.
            bounds.Intersect(new Rect(hud.Left, hud.Top, Math.Max(0, hud.Right - hud.Left - 1),
                Math.Max(0, hud.Bottom - hud.Top - 1)));
            if (bounds.IsEmpty) return;
            if (bounds == _desktopPickerBounds && VisibleDesktopPickerHandle is var current && current != IntPtr.Zero &&
                GetWindowRect(current, out var currentBounds) && currentBounds.Left == bounds.Left &&
                currentBounds.Top == bounds.Top && currentBounds.Right == bounds.Right && currentBounds.Bottom == bounds.Bottom) return;
            if (_desktopPickerWindow == null)
            {
                _desktopPickerTarget = new Border
                {
                    // A zero-alpha pixel in a layered window is not hit-testable.
                    // Reuse the pill's rounded footprint, not a rectangular blocker.
                    Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                    CornerRadius = new CornerRadius(7),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = "Switch recording display",
                };
                AutomationProperties.SetName(_desktopPickerTarget, "Switch recording display");
                _desktopPickerTarget.MouseLeftButtonUp += (_, args) =>
                {
                    if (_desktopDisplayMenu?.Invoke() is not { } menu) return;
                    args.Handled = true;
                    menu.PlacementTarget = _desktopPickerTarget;
                    var anchor = _indicatorPlacement?.Anchor;
                    menu.Placement = anchor.HasValue && (int)anchor.Value / 3 >= 1
                        ? PlacementMode.Top : PlacementMode.Bottom;
                    _desktopPickerTarget.ContextMenu = menu;
                    menu.IsOpen = true;
                };
                _desktopPickerWindow = new Window
                {
                    Owner = _window, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false, ShowActivated = false, Topmost = true, Focusable = false,
                    AllowsTransparency = true, Background = Brushes.Transparent, Content = _desktopPickerTarget,
                };
            }
            var hwnd = new WindowInteropHelper(_desktopPickerWindow).EnsureHandle();
            const int exStyle = -20, flags = 0x08000080; // no-activate and tool window
            SetWindowLong(hwnd, exStyle, GetWindowLong(hwnd, exStyle) | flags);
            if ((GetWindowLong(hwnd, exStyle) & flags) != flags) return;
            int x = (int)Math.Round(bounds.X), y = (int)Math.Round(bounds.Y);
            int width = Math.Max(1, (int)Math.Round(bounds.Right) - x);
            int height = Math.Max(1, (int)Math.Round(bounds.Bottom) - y);
            if (!SetWindowPos(hwnd, new IntPtr(-1), x, y, width, height, 0x0210)) return;
            _desktopPickerBounds = bounds;
            if (!_desktopPickerWindow.IsVisible) _desktopPickerWindow.Show();
            if (SetWindowPos(hwnd, new IntPtr(-1), x, y, width, height, 0x0210)) return;
            _desktopPickerWindow.Hide();
            _desktopPickerBounds = Rect.Empty;
        }
        finally { if (prior != IntPtr.Zero) SetThreadDpiAwarenessContext(prior); }
    }

    internal static Rect PickerPixels(Rect pill, Size surface, Rect client)
    {
        if (surface.Width <= 0 || surface.Height <= 0 || client.Width < 1 || client.Height < 1) return Rect.Empty;
        double scaleX = client.Width / surface.Width, scaleY = client.Height / surface.Height;
        double left = Math.Clamp(Math.Round(client.Left + pill.Left * scaleX), client.Left, client.Right);
        double top = Math.Clamp(Math.Round(client.Top + pill.Top * scaleY), client.Top, client.Bottom);
        double right = Math.Clamp(Math.Round(client.Left + pill.Right * scaleX), client.Left, client.Right);
        double bottom = Math.Clamp(Math.Round(client.Top + pill.Bottom * scaleY), client.Top, client.Bottom);
        return right > left && bottom > top ? new Rect(left, top, right - left, bottom - top) : Rect.Empty;
    }

    [StructLayout(LayoutKind.Sequential)] private struct PickerPoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref PickerPoint point);
}