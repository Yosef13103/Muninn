namespace QuickClip.Mpv;

/// <summary>Integer source-pixel rectangle (decoded, unrotated coordinates).</summary>
internal readonly record struct AutoCropRect(int X, int Y, int W, int H)
{
    internal int Right => X + W;
    internal int Bottom => Y + H;
    internal bool Contains(AutoCropRect o) => o.X >= X && o.Y >= Y && o.Right <= Right && o.Bottom <= Bottom;
    /// <summary>Every edge of <paramref name="o"/> lies within <paramref name="tol"/> of this rectangle's edge.</summary>
    internal bool Near(AutoCropRect o, int tol) =>
        Math.Abs(X - o.X) <= tol && Math.Abs(Y - o.Y) <= tol &&
        Math.Abs(Right - o.Right) <= tol && Math.Abs(Bottom - o.Bottom) <= tol;
}

/// <summary>
/// Pure playback-only fit geometry for automatic bar removal. Detection says where baked-in bars are;
/// this decides whether removing them actually enlarges the picture in the real viewport, and builds the
/// preview-only mpv zoom/pan that does so. It never changes decoded media, committed crops or export.
/// </summary>
internal static class AutoCropGeometry
{
    /// <summary>Minimum fit-scale gain to start applying a crop (4 %: below it the change is not worth any risk).</summary>
    internal const double ApplyGain = 1.04;
    /// <summary>A crop already applied is kept until its gain falls below this (hysteresis against resize flicker).</summary>
    internal const double KeepGain = 1.015;
    /// <summary>Highest automatic zoom (log2); the manual preview range tops out at 2 as well.</summary>
    internal const double MaxZoom = VideoPreviewZoom.Max;

    internal readonly record struct Fit(double SourceScale, double ActiveScale, double Gain);

    /// <summary>
    /// Display-space fit scales. <paramref name="pixelAspect"/> is display pixel width / height (SAR); the rectangle
    /// is in decoded pixels. scale = min(Vw/W, Vh/H) for the source and for the active rectangle.
    /// </summary>
    internal static Fit Evaluate(int sourceW, int sourceH, double pixelAspect, AutoCropRect active,
        double viewportW, double viewportH)
    {
        if (sourceW <= 0 || sourceH <= 0 || active.W <= 0 || active.H <= 0 ||
            !(viewportW > 0 && viewportH > 0) || !(pixelAspect > 0) || !double.IsFinite(pixelAspect))
            return new(0, 0, 1);
        double source = FitScale(sourceW * pixelAspect, sourceH, viewportW, viewportH);
        double act = FitScale(active.W * pixelAspect, active.H, viewportW, viewportH);
        return new(source, act, source > 0 ? act / source : 1);
    }

    internal static double FitScale(double w, double h, double vw, double vh) => Math.Min(vw / w, vh / h);

    /// <summary>
    /// Should <paramref name="active"/> be shown enlarged? Only when it fits meaningfully larger than the whole
    /// source in this viewport, so a height-limited ultrawide never side-crops and a width-limited screen never
    /// top/bottom-crops without gain. <paramref name="applied"/> selects the lower keep threshold.
    /// </summary>
    internal static bool Beneficial(int sourceW, int sourceH, double pixelAspect, AutoCropRect active,
        double viewportW, double viewportH, bool applied)
    {
        if (active.X < 0 || active.Y < 0 || active.Right > sourceW || active.Bottom > sourceH) return false;
        var fit = Evaluate(sourceW, sourceH, pixelAspect, active, viewportW, viewportH);
        if (fit.SourceScale <= 0) return false;
        return fit.Gain >= (applied ? KeepGain : ApplyGain) && Math.Log2(fit.Gain) <= MaxZoom;
    }

    /// <summary>
    /// mpv view transform (video-zoom log2, video-pan fractions of the scaled image) that scales the source so
    /// <paramref name="active"/> fits the viewport and centres it. Pan sign matches <see cref="VideoPreviewZoom"/>:
    /// positive pan moves the image right/down, so centring an off-centre rectangle pans the other way.
    /// </summary>
    internal static VideoPreviewZoom.Transform ViewTransform(int sourceW, int sourceH, double pixelAspect,
        AutoCropRect active, double viewportW, double viewportH)
    {
        var fit = Evaluate(sourceW, sourceH, pixelAspect, active, viewportW, viewportH);
        if (fit.SourceScale <= 0 || fit.Gain <= 1) return default;
        double zoom = Math.Min(MaxZoom, Math.Log2(fit.Gain));
        double panX = -((active.X + active.W / 2d) - sourceW / 2d) / sourceW;
        double panY = -((active.Y + active.H / 2d) - sourceH / 2d) / sourceH;
        return new(Math.Round(zoom, 5), Math.Round(panX, 5), Math.Round(panY, 5));
    }

    /// <summary>
    /// Where the active rectangle lands in the viewport for a view transform (viewport pixels, origin top-left).
    /// Used by tests and diagnostics to prove no picture pixel is pushed outside the viewport.
    /// </summary>
    internal static (double X, double Y, double W, double H) ProjectedRect(int sourceW, int sourceH, double pixelAspect,
        AutoCropRect rect, double viewportW, double viewportH, VideoPreviewZoom.Transform t)
    {
        double fit = FitScale(sourceW * pixelAspect, sourceH, viewportW, viewportH) * Math.Pow(2, t.Zoom);
        double imageW = sourceW * pixelAspect * fit, imageH = sourceH * fit;
        double left = viewportW / 2 - imageW / 2 + t.PanX * imageW;
        double top = viewportH / 2 - imageH / 2 + t.PanY * imageH;
        return (left + rect.X * pixelAspect * fit, top + rect.Y * fit, rect.W * pixelAspect * fit, rect.H * fit);
    }
}
