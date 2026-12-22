using System.Collections.Immutable;

namespace Muninn.Recording;

internal enum DisplayLayoutMode { Separate, Native, UpscaleSmaller, DownscaleLarger }
internal readonly record struct DisplayLayoutLimits(int Width, int Height, long PixelsPerOutput, int Sessions);
internal sealed record DisplayLayoutTile(MonitorInfo Source, int X, int Y, int Width, int Height);

// Clear the entire canvas to black, then draw only the listed upright sources.
// Desktop bounds and cursor are physical pixels after rotation, never DPI-scaled DIPs.
internal sealed record DisplayLayoutCanvas(int Width, int Height, ImmutableArray<DisplayLayoutTile> Tiles);

internal sealed class DisplayLayout
{
    public long Generation { get; }
    public ImmutableArray<DisplayLayoutCanvas> Outputs { get; }

    private DisplayLayout(long generation, ImmutableArray<DisplayLayoutCanvas> outputs) =>
        (Generation, Outputs) = (generation, outputs);

    // Caller advances generation on topology, rotation, route or permission changes.
    // A false result ends the entire recording generation, including separate outputs.
    public bool IsCurrent(long generation, AppSettings settings, IReadOnlyList<MonitorInfo> connected) =>
        Generation == generation && Outputs.All(output => output.Tiles.All(tile =>
            Resolve(settings, connected, tile.Source.CaptureIdentity) == tile.Source));

    private static MonitorInfo? Resolve(AppSettings settings, IReadOnlyList<MonitorInfo> connected, string? identity) =>
        Monitors.FindPhysicalDisplay(connected, identity) is { Width: > 0, Height: > 0 } source &&
        CaptureSourcePolicy.HasExplicitDisplayPermission(settings, source.CaptureIdentity!) ? source : null;

    // Supplying a cursor explicitly opts into a single start-time hit test. Never
    // choose the nearest display, skip a denied hit or fall back to a saved pick.
    public static DisplayLayout? Create(long generation, AppSettings settings, IReadOnlyList<MonitorInfo> connected,
        IReadOnlyList<string> identities, DisplayLayoutMode mode, DisplayLayoutLimits limits,
        (int X, int Y)? cursor = null)
    {
        if (!Enum.IsDefined(mode)) return null;
        if (cursor is { } point)
        {
            if (identities.Count != 0) return null;
            var hits = connected.Where(m => point.X >= m.Left && point.X < (long)m.Left + m.Width &&
                point.Y >= m.Top && point.Y < (long)m.Top + m.Height).Take(2).ToArray();
            if (hits.Length != 1 || hits[0].CaptureIdentity is not { } id) return null;
            identities = [id];
        }

        bool separate = mode == DisplayLayoutMode.Separate;
        if (identities.Count == 0 || (separate ? identities.Count : 1) > limits.Sessions) return null;
        var sources = new List<MonitorInfo>();
        foreach (var id in identities)
        {
            if (Resolve(settings, connected, id) is not { } source || sources.Contains(source)) return null;
            if (!separate && sources.Any(other =>
                source.Left < (long)other.Left + other.Width && other.Left < (long)source.Left + source.Width &&
                source.Top < (long)other.Top + other.Height && other.Top < (long)source.Top + source.Height))
                return null; // Mirrored or ambiguous composition.
            sources.Add(source);
        }

        // Match heights in rows, widths in columns, short edges in mixed layouts.
        bool row = sources.Max(m => m.Top) < sources.Min(m => (long)m.Top + m.Height);
        bool column = sources.Max(m => m.Left) < sources.Min(m => (long)m.Left + m.Width);
        int Reference(MonitorInfo m) => row ? m.Height : column ? m.Width : Math.Min(m.Width, m.Height);
        int target = mode switch
        {
            DisplayLayoutMode.UpscaleSmaller => sources.Max(Reference),
            DisplayLayoutMode.DownscaleLarger => sources.Min(Reference),
            _ => 0
        };
        long Scale(MonitorInfo m, int length) => target == 0 ? length :
            ((long)length * target + Reference(m) / 2) / Reference(m);

        var tiles = new List<DisplayLayoutTile>();
        foreach (var m in sources)
        {
            long width = Scale(m, m.Width), height = Scale(m, m.Height);
            if (width < 1 || width > limits.Width || height < 1 || height > limits.Height) return null;
            tiles.Add(new(m, 0, 0, (int)width, (int)height));
        }

        if (separate)
        {
            var outputs = ImmutableArray.CreateBuilder<DisplayLayoutCanvas>();
            foreach (var tile in tiles)
            {
                if (Canvas([tile], limits) is not { } output) return null;
                outputs.Add(output);
            }
            return new(generation, outputs.ToImmutable());
        }

        var x = Positions(tiles, t => t.Source.Left, t => t.Source.Width, t => t.Width);
        var y = Positions(tiles, t => t.Source.Top, t => t.Source.Height, t => t.Height);
        for (int i = 0; i < tiles.Count; i++)
        {
            var tile = tiles[i];
            long left = x[tile.Source.Left], top = y[tile.Source.Top];
            if (left > limits.Width || top > limits.Height) return null;
            tiles[i] = tile with { X = (int)left, Y = (int)top };
        }
        return Canvas([.. tiles], limits) is { } composite ? new(generation, [composite]) : null;
    }

    // Keep aligned origins together. Reflow each axis independently, retaining
    // physical gaps after the nearest preceding edge and never crossing a resized tile.
    private static Dictionary<int, long> Positions(List<DisplayLayoutTile> tiles,
        Func<DisplayLayoutTile, int> start, Func<DisplayLayoutTile, int> length, Func<DisplayLayoutTile, int> scaled)
    {
        var positions = new Dictionary<int, long>();
        int origin = tiles.Min(start);
        long previous = -1;
        foreach (int at in tiles.Select(start).Distinct().Order())
        {
            long edge = origin, resized = 0;
            foreach (var tile in tiles)
            {
                long end = (long)start(tile) + length(tile);
                if (end > at) continue;
                edge = Math.Max(edge, end);
                resized = Math.Max(resized, positions[start(tile)] + scaled(tile));
            }
            // A shrunken edge must not overtake a staggered origin in another row or column.
            previous = Math.Max(previous + 1, resized + (at - edge));
            positions[at] = previous;
        }
        return positions;
    }

    private static DisplayLayoutCanvas? Canvas(ImmutableArray<DisplayLayoutTile> tiles, DisplayLayoutLimits limits)
    {
        // Pad right/bottom for even encoder dimensions. Never crop or silently rescale.
        long width = (tiles.Max(t => (long)t.X + t.Width) + 1) & ~1L;
        long height = (tiles.Max(t => (long)t.Y + t.Height) + 1) & ~1L;
        return width <= limits.Width && height <= limits.Height && width * height <= limits.PixelsPerOutput
            ? new((int)width, (int)height, tiles) : null;
    }
}
