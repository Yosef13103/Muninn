using System.Collections.Immutable;
using System.Windows.Media;

namespace QuickClip.Themes;

internal readonly record struct ThemeReadabilityRule(ThemeColor Ink, ThemeColor Surface, double Minimum,
    (double Darkest, double Lightest) Range, bool IsGradient)
{
    internal bool Passes(Color color)
    {
        double ink = ThemePalette.Luminance(color);
        double closest = Math.Clamp(ink, Range.Darkest, Range.Lightest);
        return (Math.Max(ink, closest) + .05) / (Math.Min(ink, closest) + .05) >= Minimum;
    }

    internal string Diagnostic => IsGradient
        ? FormattableString.Invariant($"{Ink} needs {Minimum:0.#}:1 contrast across the {Surface} gradient.")
        : FormattableString.Invariant($"{Ink} on {Surface} is below {Minimum:0.#}:1.");
}

internal static class ThemeReadability
{
    internal static ThemeDocument Repair(ThemeDocument document)
    {
        var foregroundOnly = RepairInk(document);
        if (!foregroundOnly.ReadabilityIssues().Any()) return foregroundOnly;

        // Mixed light and dark surfaces can make shared ink impossible. Retain the
        // gradient geometry and choose the direction that moves the paints least.
        var surfaces = document.ReadabilityRules().Select(rule => rule.Surface == ThemeColor.Header
            ? document.HeaderSource : rule.Surface).Distinct().ToArray();
        var dark = RepairSurfaces(Colors.Black, .10, out int darkCost);
        var light = RepairSurfaces(Colors.White, .30, out int lightCost);
        return RepairInk(darkCost <= lightCost ? dark : light);

        ThemeDocument RepairSurfaces(Color target, double threshold, out int cost)
        {
            cost = 0;
            var result = document;
            foreach (var role in surfaces)
            {
                var basis = result.ColorFor(role);
                var gradient = result.Gradients.GetValueOrDefault(role);
                for (int amount = 0; amount <= 255; amount++)
                {
                    var next = Blend(basis, target, amount);
                    var adjusted = gradient is null ? null : gradient with
                    {
                        Stops = gradient.Stops.Select(stop => stop with { Color = Blend(stop.Color, target, amount) })
                            .ToImmutableArray(),
                    };
                    bool Readable(Color color) => target == Colors.Black
                        ? ThemePalette.Luminance(color) <= threshold : ThemePalette.Luminance(color) >= threshold;
                    if (!Readable(next) || adjusted is not null &&
                        adjusted.Stops.Any(stop => !Readable(stop.CompositeOver(next)))) continue;
                    if (amount > 0) result = result.WithPaint(role, next, adjusted);
                    cost += amount;
                    break;
                }
            }
            return result;
        }
    }

    private static ThemeDocument RepairInk(ThemeDocument document)
    {
        var result = document with { KeepLowContrast = false };
        foreach (var group in document.ReadabilityRules().GroupBy(rule => rule.Ink))
        {
            var original = document.Palette[group.Key];
            for (int amount = 0; amount <= 255; amount++)
            {
                var darker = Blend(original, Colors.Black, amount);
                var lighter = Blend(original, Colors.White, amount);
                if (group.All(rule => rule.Passes(darker)))
                {
                    if (amount > 0) result = result.WithPaint(group.Key, darker, null);
                    break;
                }
                if (group.All(rule => rule.Passes(lighter)))
                {
                    result = result.WithPaint(group.Key, lighter, null);
                    break;
                }
            }
        }
        return result;
    }

    private static Color Blend(Color source, Color target, int amount)
    {
        byte Channel(byte start, byte end) => (byte)((start * (255 - amount) + end * amount + 127) / 255);
        return Color.FromRgb(Channel(source.R, target.R), Channel(source.G, target.G), Channel(source.B, target.B));
    }
}
