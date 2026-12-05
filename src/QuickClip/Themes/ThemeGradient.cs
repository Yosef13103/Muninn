using System.Collections.Immutable;
using System.Windows;
using System.Windows.Media;

namespace QuickClip.Themes;

internal readonly record struct ThemeGradientStop(int Position, Color Color, int Opacity)
{
    internal Color CompositeOver(Color background)
    {
        int opacity = Opacity;
        byte Blend(byte foreground, byte basis) =>
            (byte)((foreground * opacity + basis * (100 - opacity) + 50) / 100);
        return Color.FromRgb(Blend(Color.R, background.R), Blend(Color.G, background.G), Blend(Color.B, background.B));
    }
}

internal sealed record ThemeGradient(int Angle, ImmutableArray<ThemeGradientStop> Stops)
{
    internal const int MinStops = 2;
    internal const int MaxStops = 6;
    internal const int MaxAngle = 359;
    internal const int MidpointDocumentVersion = 3;
    internal const int DefaultMidpoint = 50;

    // One midpoint per interval between adjacent authored stops. Empty means the
    // original v2 straight, linear-light interpolation. Midpoints are not extra stops.
    internal ImmutableArray<int> Midpoints { get; init; } = [];
    internal bool HasCustomMidpoints => !Midpoints.IsDefaultOrEmpty && Midpoints.Any(p => p != DefaultMidpoint);
    internal int MidpointAt(int index) => Midpoints.IsDefaultOrEmpty ? DefaultMidpoint : Midpoints[index];

    internal ThemeGradient WithMidpoint(int index, int midpoint)
    {
        if (index < 0 || index >= Stops.Length - 1 || midpoint is < 1 or > 99)
            throw new InvalidDataException("Transition midpoint must be 1 to 99% of the selected interval.");
        var values = Enumerable.Range(0, Stops.Length - 1)
            .Select(i => i == index ? midpoint : MidpointAt(i)).ToImmutableArray();
        return this with { Midpoints = values.All(p => p == DefaultMidpoint) ? [] : values };
    }

    // Preserve every unaffected pair when adding/removing/reordering stops. A
    // newly formed interval starts at its neutral midpoint (50%).
    internal ThemeGradient WithStops(ImmutableArray<ThemeGradientStop> stops, IReadOnlyList<int> oldIndices)
    {
        if (oldIndices.Count != stops.Length) throw new ArgumentException("Stop identity map does not match.");
        var values = Enumerable.Range(0, Math.Max(0, stops.Length - 1)).Select(i =>
            oldIndices[i] >= 0 && oldIndices[i] < Stops.Length - 1 &&
            oldIndices[i + 1] == oldIndices[i] + 1 ? MidpointAt(oldIndices[i]) : DefaultMidpoint).ToImmutableArray();
        return this with { Stops = stops, Midpoints = values.All(p => p == DefaultMidpoint) ? [] : values };
    }

    internal static Color Interpolate(Color a, Color b, double t) => Color.FromScRgb(1,
        a.ScR + (b.ScR - a.ScR) * (float)t,
        a.ScG + (b.ScG - a.ScG) * (float)t,
        a.ScB + (b.ScB - a.ScB) * (float)t);

    internal Color Sample(double position, Color background)
    {
        if (position <= Stops[0].Position) return Stops[0].CompositeOver(background);
        for (int i = 0; i < Stops.Length - 1; i++)
        {
            var left = Stops[i]; var right = Stops[i + 1];
            if (position > right.Position) continue;
            double t = (position - left.Position) / (right.Position - left.Position);
            double midpoint = MidpointAt(i) / 100d;
            double adjusted = t <= midpoint ? .5 * t / midpoint : .5 + .5 * (t - midpoint) / (1 - midpoint);
            return Interpolate(left.CompositeOver(background), right.CompositeOver(background), adjusted);
        }
        return Stops[^1].CompositeOver(background);
    }

    internal static bool Supports(ThemeColor role) =>
        role is ThemeColor.Background or ThemeColor.Surface or ThemeColor.ElevatedSurface or ThemeColor.Sidebar;

    internal void Validate(ThemeColor role)
    {
        if (!Supports(role)) throw new InvalidDataException($"{role} must use a solid color.");
        if (Angle is < 0 or > MaxAngle) throw new InvalidDataException("Gradient angle must be 0 to 359 degrees.");
        if (Stops.IsDefault || Stops.Length is < MinStops or > MaxStops)
            throw new InvalidDataException($"Use {MinStops} to {MaxStops} gradient stops.");
        if (!Midpoints.IsDefaultOrEmpty && (Midpoints.Length != Stops.Length - 1 || Midpoints.Any(p => p is < 1 or > 99)))
            throw new InvalidDataException("Use one transition midpoint (1 to 99%) between each pair of gradient stops.");
        int previous = -1;
        foreach (var stop in Stops)
        {
            if (stop.Position <= previous || stop.Position > 100)
                throw new InvalidDataException("Gradient positions must increase from 0 to 100%.");
            if (stop.Opacity is < 0 or > 100 || stop.Color.A != 255)
                throw new InvalidDataException("Use #RRGGBB and 0 to 100% opacity for gradient stops.");
            previous = stop.Position;
        }
    }

    internal LinearGradientBrush CreateBrush(Color background)
    {
        double radians = Angle * Math.PI / 180;
        double x = Math.Cos(radians), y = Math.Sin(radians);
        // Project the full relative bounds, including the corners at diagonal angles.
        double halfSpan = (Math.Abs(x) + Math.Abs(y)) / 2;
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(.5 - x * halfSpan, .5 - y * halfSpan),
            EndPoint = new Point(.5 + x * halfSpan, .5 + y * halfSpan),
            ColorInterpolationMode = ColorInterpolationMode.ScRgbLinearInterpolation,
        };
        for (int i = 0; i < Stops.Length; i++)
        {
            var stop = Stops[i];
            var color = stop.CompositeOver(background);
            brush.GradientStops.Add(new GradientStop(color, stop.Position / 100d));
            if (i == Stops.Length - 1 || MidpointAt(i) == DefaultMidpoint) continue;
            var next = Stops[i + 1];
            double position = stop.Position + (next.Position - stop.Position) * MidpointAt(i) / 100d;
            brush.GradientStops.Add(new GradientStop(Interpolate(color, next.CompositeOver(background), .5), position / 100d));
        }
        brush.Freeze();
        return brush;
    }
}
