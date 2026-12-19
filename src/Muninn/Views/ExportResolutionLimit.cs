namespace Muninn.Views;

/// <summary>
/// Which export resolution presets may be offered. A preset is a short-side limit, and the export engine only ever
/// scales down: <c>Math.Min(w, h) &gt; MaxShortSide</c> in <c>ExportBuilder.BuildVideoEncode</c>, where (w, h) is the crop,
/// else the part canvas, else the source frame. This resolves the same pre-resize frame, so the UI never offers a
/// preset the engine would silently ignore as an upscale.
/// </summary>
internal static class ExportResolutionLimit
{
    /// <summary>Short side of the frame that reaches the resize step. Orientation-independent, so portrait and landscape agree.</summary>
    internal static int EffectiveShortSide(int sourceWidth, int sourceHeight, (int X, int Y, int W, int H)? crop,
        (int W, int H)? partCanvas = null)
    {
        var (w, h) = crop is { } c ? (c.W, c.H) : partCanvas ?? (sourceWidth, sourceHeight);
        return Math.Max(0, Math.Min(w, h));
    }

    /// <summary>"Original" (0) is always the same size. A preset equal to the frame is same-size; only a larger one is an upscale.</summary>
    internal static bool Allowed(int preset, int effectiveShortSide) =>
        preset <= 0 || effectiveShortSide <= 0 || preset <= effectiveShortSide;

    /// <summary>A selection that no longer fits returns to the original size, never to an upscale.</summary>
    internal static int Revalidate(int selected, int effectiveShortSide) =>
        Allowed(selected, effectiveShortSide) ? selected : 0;
}
