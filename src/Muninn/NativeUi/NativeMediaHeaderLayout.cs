using System.Windows;
using System.Windows.Controls;

namespace Muninn.NativeUi;

/// <summary>Three fixed header lanes. Center the selector in the whole header when
/// possible; if the actions need more than half the remaining width, move it just
/// far enough left to avoid overlap. Identity text yields first, not the actions.</summary>
public sealed class NativeMediaHeaderLayout : Panel
{
    private const double MinimumIdentity=32;
    private (double Left,double Middle,double Right) Slots(double width,double height)
    {
        var identity=InternalChildren[0];var modes=InternalChildren[1];var actions=InternalChildren[2];
        actions.Measure(new Size(double.PositiveInfinity,height));
        modes.Measure(new Size(double.PositiveInfinity,height));
        double right=Math.Min(width,actions.DesiredSize.Width);
        double middle=Math.Min(modes.DesiredSize.Width,Math.Max(0,width-right));
        double maxLeft=Math.Max(0,width-right-middle);
        double minLeft=Math.Min(MinimumIdentity,maxLeft);
        double left=Math.Clamp((width-middle)/2,minLeft,maxLeft);
        identity.Measure(new Size(left,height));
        modes.Measure(new Size(middle,height));
        // Keep the unconstrained measurement. A second measure at the previous width
        // can mask the Export buttons appearing and prevent the parent from resizing.
        return (left,middle,right);
    }
    protected override Size MeasureOverride(Size available)
    {
        if(InternalChildren.Count!=3)return new Size();
        double width=available.Width,height=available.Height;
        if(!double.IsFinite(width))
        {
            foreach(UIElement child in InternalChildren)child.Measure(available);
            width=InternalChildren.Cast<UIElement>().Sum(c=>c.DesiredSize.Width);
        }
        Slots(width,height);
        return new Size(width,InternalChildren.Cast<UIElement>().Max(c=>c.DesiredSize.Height));
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        if(InternalChildren.Count!=3)return finalSize;
        var (left,middle,right)=Slots(finalSize.Width,finalSize.Height);
        InternalChildren[0].Arrange(new Rect(0,0,left,finalSize.Height));
        InternalChildren[1].Arrange(new Rect(left,0,middle,finalSize.Height));
        InternalChildren[2].Arrange(new Rect(finalSize.Width-right,0,right,finalSize.Height));
        return finalSize;
    }
}
