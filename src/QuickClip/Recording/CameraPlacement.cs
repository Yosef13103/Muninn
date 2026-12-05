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

    internal static CameraOptions MatchFormat(CameraOptions options, CameraCanvas canvas, CameraAnchor anchor,
        int formatWidth, int formatHeight)
    {
        if (formatWidth <= 0 || formatHeight <= 0) return options;
        double ratio = (double)formatWidth * canvas.Height / ((double)formatHeight * canvas.Width);
        double minimum = CameraOptions.MinimumSize;
        double minWidth = Math.Max(minimum, minimum * ratio);
        double maxWidth = Math.Min(1, ratio);
        if (minWidth > maxWidth) return options;
        double width = Math.Clamp(options.Width, minWidth, maxWidth);
        return ResizeFraction(options, anchor, width, width / ratio);
    }

    /// <summary>Illustrate the same output-pixel size and edge offsets on another canvas, fitting if needed.</summary>
    internal static CameraOptions Illustrate(CameraOptions options,
        CameraCanvas recording, CameraCanvas illustration, CameraAnchor anchor)
    {
        var pixels = Pixels(options, recording);
        double scale = Math.Min(1, Math.Min(illustration.Width / (double)pixels.Width,
            illustration.Height / (double)pixels.Height));
        double width = pixels.Width * scale / illustration.Width;
        double height = pixels.Height * scale / illustration.Height;
        return (options with
        {
            X = Math.Clamp(Position(anchor.Horizontal, OffsetX(options, recording, anchor.Horizontal), width, illustration.Width), 0, Math.Max(0, 1 - width)),
            Y = Math.Clamp(Position(anchor.Vertical, OffsetY(options, recording, anchor.Vertical), height, illustration.Height), 0, Math.Max(0, 1 - height)),
            Width = width,
            Height = height,
        });
    }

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
        double width, double height, bool lockAspect = false)
    {
        if (lockAspect)
        {
            double sx = width / options.Width, sy = height / options.Height;
            double scale = Math.Abs(sx - 1) >= Math.Abs(sy - 1) ? sx : sy;
            return ScaleLocked(options, anchor, scale);
        }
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

    // Transform handles use signs (-1 left/top, +1 right/bottom, 0 untouched).
    // Work in the real recording's fractions, even when a different preview is shown.
    internal static CameraOptions Transform(CameraOptions start, int horizontal, int vertical,
        double dx, double dy, bool proportional, bool centered)
    {
        if (!double.IsFinite(dx) || !double.IsFinite(dy)) return start;
        double Max(double position, double size, int direction) => direction == 0 ? size :
            centered ? 2 * Math.Min(position + size / 2, 1 - position - size / 2) :
            direction < 0 ? position + size : 1 - position;
        double maxW = Math.Max(start.Width, Max(start.X, start.Width, horizontal));
        double maxH = Math.Max(start.Height, Max(start.Y, start.Height, vertical));
        double factor = centered ? 2 : 1;
        double w = start.Width + dx * horizontal * factor;
        double h = start.Height + dy * vertical * factor;
        if (proportional && horizontal != 0 && vertical != 0)
        {
            double sx = w / start.Width, sy = h / start.Height;
            double scale = Math.Abs(sx - 1) >= Math.Abs(sy - 1) ? sx : sy;
            scale = Math.Clamp(scale, Math.Max(CameraOptions.MinimumSize / start.Width,
                CameraOptions.MinimumSize / start.Height), Math.Min(maxW / start.Width, maxH / start.Height));
            w = start.Width * scale;
            h = start.Height * scale;
        }
        else
        {
            w = Math.Clamp(w, CameraOptions.MinimumSize, maxW);
            h = Math.Clamp(h, CameraOptions.MinimumSize, maxH);
        }
        double Place(double position, double before, double after, int direction) =>
            direction == 0 ? position : centered ? position + (before - after) / 2 :
                direction < 0 ? position + before - after : position;
        return (start with { X = Place(start.X, start.Width, w, horizontal),
            Y = Place(start.Y, start.Height, h, vertical), Width = w, Height = h }).Normalized();
    }

    // Keep the pixel dimensions (uniformly fit if necessary), and map the available
    // travel interval continuously. A flush edge or centered placement stays exact.
    // Unlike an edge-offset projection, this is invertible for movement across center.
    internal static CameraOptions ProjectEditable(CameraOptions options, CameraCanvas recording, CameraCanvas preview)
    {
        if (recording == preview) return options;
        double width = options.Width * recording.Width, height = options.Height * recording.Height;
        double fit = Math.Min(1, Math.Min(preview.Width / width, preview.Height / height));
        double w = width * fit / preview.Width, h = height * fit / preview.Height;
        return options with { X = MapTravel(options.X, options.Width, w),
            Y = MapTravel(options.Y, options.Height, h), Width = w, Height = h };
    }

    // Apply resize in output geometry, then keep the active preview's opposing
    // handle (or center) stationary where it fits. The inverse travel mapping
    // makes the committed recording rectangle project to that same location.
    internal static CameraOptions TransformPreview(CameraOptions start, CameraCanvas recording,
        CameraCanvas preview, int horizontal, int vertical, double dx, double dy,
        bool proportional, bool centered)
    {
        var projected = ProjectEditable(start, recording, preview);
        double fit = projected.Width * preview.Width / (start.Width * recording.Width);
        var result = Transform(start, horizontal, vertical,
            dx * preview.Width / (recording.Width * fit),
            dy * preview.Height / (recording.Height * fit), proportional, centered);
        if (recording == preview || result == start) return result;
        var next = ProjectEditable(result, recording, preview);
        double Position(double position, double before, double after, int direction) =>
            direction == 0 ? position : centered ? position + (before - after) / 2 :
                direction < 0 ? position + before - after : position;
        return (result with
        {
            X = horizontal == 0 || next.Width >= 1 ? result.X :
                MapTravel(Position(projected.X, projected.Width, next.Width, horizontal), next.Width, result.Width),
            Y = vertical == 0 || next.Height >= 1 ? result.Y :
                MapTravel(Position(projected.Y, projected.Height, next.Height, vertical), next.Height, result.Height),
        }).Normalized();
    }

    internal static double MapTravel(double position, double fromSize, double toSize) =>
        fromSize >= 1 ? 0 : Math.Clamp(position / (1 - fromSize), 0, 1) * Math.Max(0, 1 - toSize);

    internal static CameraOptions NaturalSize(CameraOptions options, CameraCanvas canvas, int formatWidth, int formatHeight)
    {
        if (formatWidth <= 0 || formatHeight <= 0) return options;
        double w = formatWidth / (double)canvas.Width, h = formatHeight / (double)canvas.Height;
        double maximum = Math.Min(1 / w, 1 / h);
        double minimum = Math.Max(CameraOptions.MinimumSize / w, CameraOptions.MinimumSize / h);
        if (minimum > maximum) return options;
        double fit = Math.Clamp(1, minimum, maximum);
        return ResizeFraction(options, new(CameraEdge.Center, CameraEdge.Center), w * fit, h * fit);
    }

    internal static CameraOptions ScaleLocked(CameraOptions options, CameraAnchor anchor, double scale)
    {
        double min = Math.Max(CameraOptions.MinimumSize / options.Width, CameraOptions.MinimumSize / options.Height);
        double max = Math.Min(1 / options.Width, 1 / options.Height);
        scale = Math.Clamp(scale, min, max);
        return ResizeFraction(options, anchor, options.Width * scale, options.Height * scale);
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
