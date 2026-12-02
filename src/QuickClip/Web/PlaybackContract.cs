using System.Text.Json;

namespace QuickClip.Web;

/// <summary>
/// BRIDGE-V1 playback.* wire state. Exact shape; values come only from the
/// native player's actual responses, never from the page's requests.
/// </summary>
internal sealed record PlaybackStateDto(string Id, string Status, bool Paused, double? PositionSeconds,
    double? DurationSeconds, double Volume, bool Muted, string? Error)
{
    public const string Loading = "loading", Ready = "ready", Ended = "ended", Failed = "error";

    /// <summary>Fixed, path-free error codes. Never carries native messages, paths or endpoint data.</summary>
    public const string UnsupportedSource = "unsupported_source", Unavailable = "unavailable", LoadFailed = "load_failed";
}

/// <summary>Speed is native-host only (no bridge wire name); it is never parsed from page requests.</summary>
internal enum PlaybackAction { Play, Pause, Seek, Volume, Mute, Unmute, StepForward, StepBackward, Speed }

internal readonly record struct PlaybackCommandRequest(string Id, PlaybackAction Action, double? Value);

/// <summary>CSS-pixel layout relative to the WebView2 content origin, as reported by the page.</summary>
internal readonly record struct PlaybackLayoutRequest(string Id, int X, int Y, int Width, int Height,
    int ViewportWidth, int ViewportHeight, bool Hidden);

/// <summary>
/// Strict parsing for playback.* parameters: exact key set (no extras, none
/// missing), exact types, bounded numbers. Throws <see cref="BridgeException"/>
/// with invalid_params so the dispatcher replies with the standard envelope.
/// </summary>
internal static class PlaybackContract
{
    public const double MaxVolume = 100;
    public const int MaxCssCoordinate = 32_768;
    /// <summary>State polling ceiling for the page (4 Hz).</summary>
    public const int MinPollIntervalMs = 250;

    public static readonly string[] Methods =
        ["playback.open", "playback.state", "playback.layout", "playback.command", "playback.close"];

    public static string ParseId(JsonElement p)
    {
        RequireKeys(p, "id");
        return Id(p);
    }

    public static PlaybackCommandRequest ParseCommand(JsonElement p)
    {
        RequireKeys(p, "id", "action", "value");
        string id = Id(p);
        var actionElement = p.GetProperty("action");
        if (actionElement.ValueKind != JsonValueKind.String) throw Invalid("Invalid action.");
        PlaybackAction action = actionElement.GetString() switch
        {
            "play" => PlaybackAction.Play,
            "pause" => PlaybackAction.Pause,
            "seek" => PlaybackAction.Seek,
            "volume" => PlaybackAction.Volume,
            "mute" => PlaybackAction.Mute,
            "unmute" => PlaybackAction.Unmute,
            "stepForward" => PlaybackAction.StepForward,
            "stepBackward" => PlaybackAction.StepBackward,
            _ => throw Invalid("Invalid action."),
        };
        var valueElement = p.GetProperty("value");
        double? value = valueElement.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.Number when valueElement.TryGetDouble(out double d) && double.IsFinite(d) => d,
            _ => throw Invalid("Invalid value."),
        };
        bool numeric = action is PlaybackAction.Seek or PlaybackAction.Volume;
        if (numeric != value.HasValue) throw Invalid(numeric ? "A numeric value is required." : "Value must be null.");
        if (action == PlaybackAction.Volume && (value < 0 || value > MaxVolume)) throw Invalid("Volume is out of range.");
        if (action == PlaybackAction.Seek && value < 0) throw Invalid("Seek position is out of range.");
        return new(id, action, value);
    }

    public static PlaybackLayoutRequest ParseLayout(JsonElement p)
    {
        RequireKeys(p, "id", "x", "y", "width", "height", "viewportWidth", "viewportHeight", "hidden");
        string id = Id(p);
        int x = Int(p, "x", 0), y = Int(p, "y", 0), width = Int(p, "width", 0), height = Int(p, "height", 0);
        int vw = Int(p, "viewportWidth", 0), vh = Int(p, "viewportHeight", 0);
        var hiddenElement = p.GetProperty("hidden");
        if (hiddenElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Invalid("Invalid hidden.");
        bool hidden = hiddenElement.GetBoolean();
        // Geometry is validated by the controller after the id is matched, so a
        // stale id cannot hide the current surface and invalid geometry hides it.
        return new PlaybackLayoutRequest(id, x, y, width, height, vw, vh, hidden);
    }

    /// <summary>
    /// A visible rect is positive and entirely inside the reported viewport.
    /// A zero rect is allowed only when hidden (checked by the caller).
    /// </summary>
    public static bool IsVisibleGeometryValid(PlaybackLayoutRequest l) =>
        l.Width > 0 && l.Height > 0 && l.ViewportWidth > 0 && l.ViewportHeight > 0 &&
        (long)l.X + l.Width <= l.ViewportWidth && (long)l.Y + l.Height <= l.ViewportHeight;

    /// <summary>
    /// Converts a page rect to device pixels relative to the native host
    /// client area. The native side never trusts the page's viewport: the
    /// reported viewport must match the actual WebView2 viewport (in CSS px,
    /// ±1 for rounding) and the result must fit the WebView2 device bounds.
    /// </summary>
    /// <param name="contentOrigin">WebView2 content origin in device pixels relative to the host client area (accounts for root padding).</param>
    /// <param name="viewSize">Actual WebView2 control size in device pixels.</param>
    /// <param name="dpiScale">Host window DPI / 96.</param>
    /// <param name="zoom">Actual WebView2 ZoomFactor.</param>
    public static bool TryMapToClient(PlaybackLayoutRequest l, (int X, int Y) contentOrigin, (int Width, int Height) viewSize,
        double dpiScale, double zoom, (int Width, int Height) clientSize, out DeviceRect rect)
    {
        rect = default;
        if (l.Hidden || !IsVisibleGeometryValid(l)) return false;
        if (contentOrigin.X < 0 || contentOrigin.Y < 0 || viewSize.Width <= 0 || viewSize.Height <= 0) return false;
        double scale = dpiScale * zoom;
        if (!double.IsFinite(scale) || scale <= 0) return false;
        double actualCssWidth = viewSize.Width / scale, actualCssHeight = viewSize.Height / scale;
        if (Math.Abs(actualCssWidth - l.ViewportWidth) > 1.5 || Math.Abs(actualCssHeight - l.ViewportHeight) > 1.5) return false;
        if (!NativeSurfaceLayout.TryConvert(l.X, l.Y, l.Width, l.Height, dpiScale, zoom, viewSize.Width, viewSize.Height, out var inView))
            return false;
        var mapped = new DeviceRect(inView.X + contentOrigin.X, inView.Y + contentOrigin.Y, inView.Width, inView.Height);
        if (mapped.Right > (long)contentOrigin.X + viewSize.Width || mapped.Bottom > (long)contentOrigin.Y + viewSize.Height) return false;
        if (mapped.Right > clientSize.Width || mapped.Bottom > clientSize.Height) return false;
        rect = mapped;
        return true;
    }

    /// <summary>Seek target must be finite and inside the known duration; unknown duration rejects seeking.</summary>
    public static bool IsSeekAllowed(double target, double? duration) =>
        double.IsFinite(target) && target >= 0 && duration is { } d && double.IsFinite(d) && d > 0 && target <= d;

    private static string Id(JsonElement p)
    {
        var e = p.GetProperty("id");
        if (e.ValueKind != JsonValueKind.String) throw Invalid("Invalid id.");
        string id = e.GetString()!;
        if (!BridgeProtocol.IsValidId(id)) throw Invalid("Invalid id.");
        return id;
    }

    private static int Int(JsonElement p, string name, int min)
    {
        var e = p.GetProperty(name);
        if (e.ValueKind != JsonValueKind.Number || !e.TryGetInt32(out int v) || v < min || v > MaxCssCoordinate)
            throw Invalid($"Invalid {name}.");
        return v;
    }

    private static void RequireKeys(JsonElement p, params string[] keys)
    {
        if (p.ValueKind != JsonValueKind.Object) throw Invalid("Parameters must be an object.");
        int count = 0;
        foreach (var property in p.EnumerateObject())
        {
            if (Array.IndexOf(keys, property.Name) < 0) throw Invalid("Unknown parameter.");
            count++;
        }
        // Duplicate keys inflate the count; missing keys deflate it. Both are rejected.
        if (count != keys.Length) throw Invalid("Missing or duplicate parameter.");
        foreach (string key in keys)
            if (!p.TryGetProperty(key, out _)) throw Invalid("Missing parameter.");
    }

    private static BridgeException Invalid(string message) => new(BridgeError.InvalidParams(message));
}
