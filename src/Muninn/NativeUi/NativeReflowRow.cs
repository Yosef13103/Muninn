using System.Windows;
using System.Windows.Controls;

namespace Muninn.NativeUi;

/// <summary>
/// A line of content with its actions or status on the right. When the content would be squeezed below
/// <see cref="MinLead"/>, the second child moves under the first instead. Children keep their parent, order and
/// focus, so a resize never rebuilds anything.
/// </summary>
internal sealed class NativeReflowRow : Panel
{
    internal double MinLead { get; init; } = 220;
    internal double Gap { get; init; } = 12;
    internal double RowGap { get; init; } = 8;
    internal bool Stacked { get; private set; }

    protected override Size MeasureOverride(Size available)
    {
        Stacked = false;
        if (InternalChildren.Count == 0) return new Size();
        var lead = InternalChildren[0];
        if (InternalChildren.Count == 1) { lead.Measure(available); return lead.DesiredSize; }
        var trail = InternalChildren[1];
        var open = new Size(double.PositiveInfinity, available.Height);
        trail.Measure(open);
        if (!double.IsFinite(available.Width))
        {
            lead.Measure(open);
            return new Size(lead.DesiredSize.Width + Reserved(trail), Math.Max(lead.DesiredSize.Height, trail.DesiredSize.Height));
        }

        // Content shorter than MinLead never needs more room than it asks for.
        lead.Measure(open);
        double room = available.Width - Reserved(trail);
        Stacked = trail.DesiredSize.Width > 0 && room < Math.Min(MinLead, lead.DesiredSize.Width);
        if (!Stacked)
        {
            lead.Measure(new Size(Math.Max(0, room), available.Height));
            return new Size(lead.DesiredSize.Width + Reserved(trail), Math.Max(lead.DesiredSize.Height, trail.DesiredSize.Height));
        }
        lead.Measure(new Size(available.Width, double.PositiveInfinity));
        trail.Measure(new Size(available.Width, double.PositiveInfinity));
        return new Size(Math.Max(lead.DesiredSize.Width, trail.DesiredSize.Width),
            lead.DesiredSize.Height + RowGap + trail.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (InternalChildren.Count == 0) return final;
        var lead = InternalChildren[0];
        if (InternalChildren.Count == 1) { lead.Arrange(new Rect(final)); return final; }
        var trail = InternalChildren[1];
        if (Stacked)
        {
            lead.Arrange(new Rect(0, 0, final.Width, lead.DesiredSize.Height));
            trail.Arrange(new Rect(0, lead.DesiredSize.Height + RowGap, final.Width, trail.DesiredSize.Height));
            return final;
        }
        double width = Math.Min(final.Width, trail.DesiredSize.Width);
        lead.Arrange(new Rect(0, 0, Math.Max(0, final.Width - Reserved(trail)), final.Height));
        trail.Arrange(new Rect(final.Width - width, 0, width, final.Height));
        return final;
    }

    private double Reserved(UIElement trail) => trail.DesiredSize.Width > 0 ? trail.DesiredSize.Width + Gap : 0;
}
