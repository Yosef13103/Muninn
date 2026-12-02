namespace QuickClip.Recording;

/// <summary>Which edge of the recording canvas a pixel offset is measured from, on one axis.</summary>
internal enum CameraEdge { Start, Center, End }

internal readonly record struct CameraAnchor(CameraEdge Horizontal, CameraEdge Vertical);

/// <summary>The saved camera rectangle in the pixels of one recording canvas.</summary>
internal readonly record struct CameraPixels(int X, int Y, int Width, int Height);

/// <summary>The encoded picture the overlay is composed on.</summary>
internal readonly record struct CameraCanvas(int Width, int Height)
{
    internal static readonly CameraCanvas Reference = new(1920, 1080);

    /// <summary>The recorder's own area and output-size arithmetic for a display recording.</summary>
    internal static CameraCanvas From(int sourceWidth, int sourceHeight, string? aspect, int shortSide)
    {
        var area = RecordingPresets.Area(sourceWidth, sourceHeight, aspect ?? "");
        var (width, height) = RecordingPresets.OutputSize(area.Width, area.Height, shortSide);
        return width < 16 || height < 16 ? Reference : new(width, height);
    }
}

/// <summary>
/// Pixel editing of the camera overlay. Settings keep the fractions the capture engine consumes;
/// every pixel value here is derived from, or converted into, those fractions for one canvas.
/// Offsets are measured inward from the anchored edge, so zero is exactly flush on any canvas.
/// </summary>
internal static class CameraPlacement
{
    internal static CameraPixels Pixels(CameraOptions options, CameraCanvas canvas) => new(
        Round(options.X * canvas.Width), Round(options.Y * canvas.Height),
        Round(options.Width * canvas.Width), Round(options.Height * canvas.Height));

    /// <summary>The centre when exactly centred, otherwise the nearer edge.</summary>
    internal static CameraAnchor Anchor(CameraOptions options, CameraCanvas canvas) => new(
        Edge(options.X, options.Width, canvas.Width), Edge(options.Y, options.Height, canvas.Height));

    internal static int OffsetX(CameraOptions options, CameraCanvas canvas, CameraEdge edge) =>
        Offset(options.X, options.Width, canvas.Width, edge);

    internal static int OffsetY(CameraOptions options, CameraCanvas canvas, CameraEdge edge) =>
        Offset(options.Y, options.Height, canvas.Height, edge);

    /// <summary>Whole-pixel offsets that keep the rectangle inside the canvas.</summary>
    internal static (int Minimum, int Maximum) OffsetRange(double size, int canvas, CameraEdge edge)
    {
        double free = Math.Max(0, (1 - size) * canvas);
        if (edge != CameraEdge.Center) return (0, (int)Math.Floor(free + 1e-6));
        int half = (int)Math.Floor(free / 2 + 1e-6);
        return (-half, half);
    }

    internal static int MinimumPixels(int canvas) => (int)Math.Ceiling(CameraOptions.MinimumSize * canvas - 1e-6);

    internal static CameraOptions Place(CameraOptions options, CameraCanvas canvas, CameraAnchor anchor,
        int offsetX, int offsetY) => (options with
        {
            X = Position(anchor.Horizontal, offsetX, options.Width, canvas.Width),
            Y = Position(anchor.Vertical, offsetY, options.Height, canvas.Height),
        }).Normalized();

    /// <summary>
    /// Changes the size and keeps the offsets from the anchored edges where they still fit. An axis
    /// given no pixel value keeps its exact stored size.
    /// </summary>
    internal static CameraOptions Resize(CameraOptions options, CameraCanvas canvas, CameraAnchor anchor,
        int? widthPixels, int? heightPixels) => ResizeFraction(options, anchor,
            widthPixels is { } width ? width / (double)canvas.Width : options.Width,
            heightPixels is { } height ? height / (double)canvas.Height : options.Height);

    /// <summary>A preset is a share of the canvas width; the frame keeps its present shape.</summary>
    internal static CameraOptions Preset(CameraOptions options, CameraAnchor anchor, double share)
    {
        double width = Math.Clamp(share, CameraOptions.MinimumSize, 1);
        double height = Math.Clamp(options.Height * (width / options.Width), CameraOptions.MinimumSize, 1);
        return ResizeFraction(options, anchor, width, height);
    }

    internal static bool MatchesPreset(CameraOptions options, CameraCanvas canvas, double share) =>
        Math.Abs(Pixels(options, canvas).Width - share * canvas.Width) <= 1;

    /// <summary>
    /// A dragged top-left corner, as fractions. Near an edge or the middle it snaps there exactly;
    /// elsewhere it settles on whole pixels from the nearer edge.
    /// </summary>
    internal static CameraOptions MoveTo(CameraOptions options, CameraCanvas canvas, double x, double y,
        double snapX, double snapY) => (options with
        {
            X = Settle(x, options.Width, canvas.Width, snapX),
            Y = Settle(y, options.Height, canvas.Height, snapY),
        }).Normalized();

    /// <summary>
    /// A dragged free corner. The anchored edges stay where they are: the change in width and height
    /// is measured outward from them, and a centred axis grows on both sides.
    /// </summary>
    internal static CameraOptions SizeTo(CameraOptions options, CameraCanvas canvas, CameraAnchor anchor,
        double width, double height)
    {
        double Fit(double size, double position, double current, CameraEdge edge, int pixels)
        {
            double largest = edge switch
            {
                CameraEdge.Start => 1 - position,
                CameraEdge.End => position + current,
                _ => 1 - 2 * Math.Abs(position - (1 - current) / 2),
            };
            double whole = Round(size * pixels) / (double)pixels;
            return Math.Clamp(whole, CameraOptions.MinimumSize, Math.Max(CameraOptions.MinimumSize, largest));
        }
        return ResizeFraction(options, anchor,
            Fit(width, options.X, options.Width, anchor.Horizontal, canvas.Width),
            Fit(height, options.Y, options.Height, anchor.Vertical, canvas.Height));
    }

    private static CameraOptions ResizeFraction(CameraOptions options, CameraAnchor anchor, double width, double height)
    {
        width = Math.Clamp(width, CameraOptions.MinimumSize, 1);
        height = Math.Clamp(height, CameraOptions.MinimumSize, 1);
        return (options with
        {
            Width = width,
            Height = height,
            X = Keep(options.X, options.Width, width, anchor.Horizontal),
            Y = Keep(options.Y, options.Height, height, anchor.Vertical),
        }).Normalized();
    }

    // Written as "new anchor plus old distance", so a flush edge stays bit-for-bit flush.
    private static double Keep(double position, double before, double after, CameraEdge edge) => edge switch
    {
        CameraEdge.Start => position,
        CameraEdge.End => (1 - after) - ((1 - before) - position),
        _ => (1 - after) / 2 + (position - (1 - before) / 2),
    };

    private static CameraEdge Edge(double position, double size, int canvas)
    {
        double fromCentre = (position - (1 - size) / 2) * canvas;
        return Math.Abs(fromCentre) < .5 ? CameraEdge.Center : fromCentre < 0 ? CameraEdge.Start : CameraEdge.End;
    }

    private static int Offset(double position, double size, int canvas, CameraEdge edge) => Round(edge switch
    {
        CameraEdge.Start => position * canvas,
        CameraEdge.End => (1 - size - position) * canvas,
        _ => (position - (1 - size) / 2) * canvas,
    });

    private static double Position(CameraEdge edge, int offset, double size, int canvas) => edge switch
    {
        CameraEdge.Start => offset / (double)canvas,
        CameraEdge.End => 1 - size - offset / (double)canvas,
        _ => (1 - size) / 2 + offset / (double)canvas,
    };

    private static double Settle(double position, double size, int canvas, double snap)
    {
        double end = Math.Max(0, 1 - size), centre = end / 2;
        position = Math.Clamp(double.IsFinite(position) ? position : 0, 0, end);
        if (position <= snap) return 0;
        if (end - position <= snap) return end;
        if (Math.Abs(position - centre) <= snap) return centre;
        var edge = position < centre ? CameraEdge.Start : CameraEdge.End;
        return Math.Clamp(Position(edge, Offset(position, size, canvas, edge), size, canvas), 0, end);
    }

    private static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
}
