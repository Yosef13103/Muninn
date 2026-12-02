using System;

namespace QuickClip.NativeUi;

internal static class TimelineViewport
{
    private const double MaxZoomLimit = 64.0;
    private const double MinVisibleDurationSeconds = 0.05;

    internal static (double Zoom, double Origin) ZoomAt(
        double duration,
        double zoom,
        double origin,
        double factor,
        double anchorFraction)
    {
        (double normZoom, double normOrigin) = Normalize(duration, zoom, origin);

        if (!IsValidDuration(duration) ||
            !IsValidZoom(zoom) ||
            !double.IsFinite(origin) ||
            !double.IsFinite(factor) || factor <= 0.0 ||
            !double.IsFinite(anchorFraction) || anchorFraction < 0.0 || anchorFraction > 1.0)
        {
            return (normZoom, normOrigin);
        }

        double maxZoom = MaxZoom(duration);
        double newZoom = Math.Clamp(normZoom * factor, 1.0, maxZoom);
        double oldSpan = duration / normZoom;
        double newSpan = duration / newZoom;
        double rawOrigin = normOrigin + anchorFraction * (oldSpan - newSpan);
        double newOrigin = Math.Clamp(rawOrigin, 0.0, MaxOrigin(duration, newZoom));
        return (newZoom, NormalizeZero(newOrigin));
    }

    internal static double Pan(double duration, double zoom, double origin, double deltaSeconds)
    {
        (double normZoom, double normOrigin) = Normalize(duration, zoom, origin);

        if (!IsValidDuration(duration) ||
            !IsValidZoom(zoom) ||
            !double.IsFinite(origin) ||
            !double.IsFinite(deltaSeconds))
        {
            return normOrigin;
        }

        double maxOrigin = MaxOrigin(duration, normZoom);
        double newOrigin = Math.Clamp(normOrigin + deltaSeconds, 0.0, maxOrigin);
        return NormalizeZero(newOrigin);
    }

    private static (double Zoom, double Origin) Normalize(double duration, double zoom, double origin)
    {
        if (!IsValidDuration(duration))
        {
            return (1.0, 0.0);
        }

        double maxZoom = MaxZoom(duration);
        double normZoom = IsValidZoom(zoom)
            ? Math.Clamp(zoom, 1.0, maxZoom)
            : 1.0;

        double maxOrigin = MaxOrigin(duration, normZoom);
        double normOrigin = double.IsFinite(origin)
            ? Math.Clamp(origin, 0.0, maxOrigin)
            : 0.0;

        return (normZoom, NormalizeZero(normOrigin));
    }

    private static bool IsValidDuration(double duration) => double.IsFinite(duration) && duration > 0.0;

    private static bool IsValidZoom(double zoom) => double.IsFinite(zoom) && zoom > 0.0;

    private static double MaxZoom(double duration) => Math.Max(1.0, Math.Min(MaxZoomLimit, duration / MinVisibleDurationSeconds));

    private static double MaxOrigin(double duration, double zoom) => Math.Max(0.0, duration - duration / zoom);

    private static double NormalizeZero(double value) => value == 0.0 ? 0.0 : value;
}
