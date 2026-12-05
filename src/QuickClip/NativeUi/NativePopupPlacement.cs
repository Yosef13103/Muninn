using System.Windows;

namespace QuickClip.NativeUi;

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
            return double.IsFinite(point.X)&&double.IsFinite(point.Y);
        }
        catch(InvalidOperationException){return false;}
    }
}
