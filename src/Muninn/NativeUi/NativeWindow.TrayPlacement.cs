using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    // X releases the window and its media resources. Only the placement survives in the tray process.
    internal sealed class TrayPlacement
    {
        private const int RestoreToMaximized = 2;
        private Placement? saved;
        private bool maximized;

        internal void Attach(NativeWindow window)
        {
            // The first Closing is canceled while the editor drains. Capture only the approved close,
            // after leaving video fullscreen and before WPF destroys the HWND.
            window.Closing += (_, e) =>
            {
                if (e.Cancel) return;
                var placement = new Placement { Length = Marshal.SizeOf<Placement>() };
                if (!GetWindowPlacement(new WindowInteropHelper(window).Handle, ref placement)) return;
                maximized = window.WindowState == WindowState.Maximized ||
                    (window.WindowState == WindowState.Minimized && (placement.Flags & RestoreToMaximized) != 0);
                placement.Flags = 0;
                placement.ShowCommand = 0; // SW_HIDE until WPF shows the new window.
                saved = placement;
            };

            if (saved is not { } previous) return;
            window.SourceInitialized += (_, _) =>
            {
                // Round-trip Windows workspace coordinates, including negative monitor origins.
                // SetWindowPlacement also brings fully off-screen bounds back onto a connected display.
                if (SetWindowPlacement(new WindowInteropHelper(window).Handle, ref previous) && maximized)
                    window.WindowState = WindowState.Maximized;
            };
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Placement
        {
            public int Length, Flags, ShowCommand;
            public NativePoint Minimum, Maximum;
            public NativeRect Normal;
        }

        [DllImport("user32.dll")]
        private static extern bool GetWindowPlacement(IntPtr window, ref Placement placement);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPlacement(IntPtr window, ref Placement placement);
    }
}
