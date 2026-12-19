using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Muninn.NativeUi;

/// <summary>A detached, hidden or inactive owner is never a valid popup anchor.</summary>
internal static class NativePopupPlacement
{
    internal static bool TryGetAnchor(Window owner,FrameworkElement anchor,out Point point)
    {
        point=default;
        if(!owner.IsActive||!owner.IsLoaded||!owner.IsVisible||owner.WindowState==WindowState.Minimized||
            !anchor.IsLoaded||!anchor.IsVisible||anchor.ActualWidth<=0||anchor.ActualHeight<=0||
            !ReferenceEquals(Window.GetWindow(anchor),owner))return false;
        var source=PresentationSource.FromVisual(anchor);
        if(source==null||!ReferenceEquals(source,PresentationSource.FromVisual(owner)))return false;
        try
        {
            point=anchor.PointToScreen(new Point(0,0));
            if(!double.IsFinite(point.X)||!double.IsFinite(point.Y))return false;
            // While another tool is rearranging displays or focus, a window can briefly report a stale origin.
            // Opening a popup at that coordinate lands it in the screen's top-left corner; wait for a real one.
            var handle=new WindowInteropHelper(owner).Handle;
            return handle==IntPtr.Zero||!GetWindowRect(handle,out var bounds)||
                Plausible(point,new Rect(bounds.Left,bounds.Top,bounds.Right-bounds.Left,bounds.Bottom-bounds.Top));
        }
        catch(InvalidOperationException){return false;}
    }

    /// <summary>An anchor must lie inside its own window, in the same physical coordinates.</summary>
    internal static bool Plausible(Point anchor,Rect ownerBounds)
    {
        if(ownerBounds.Width<=0||ownerBounds.Height<=0)return true;
        var area=ownerBounds;area.Inflate(2,2);
        return area.Contains(anchor);
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window,out NativeRect rect);
}
