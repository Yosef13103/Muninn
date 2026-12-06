using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.Json;
using System.Windows.Media;

namespace QuickClip.Themes;

internal enum ThemeHeaderPaint { Legacy, Independent, Background, Sidebar }

internal sealed record ThemeDocument(string Name, IReadOnlyDictionary<ThemeColor, Color> Palette)
{
    internal const int MaxBytes = 8192;
    internal const int MaxNameLength = 48;
    internal const int Version = 2;
    internal const int SharedSurfacesVersion = 4;
    internal const int AuthoringVersion = 5;
    internal const int MaxJsonDepth = 5;
    internal static readonly ThemeColor[] WarningSurfaces = [ThemeColor.ElevatedSurface, ThemeColor.OverlayBackground];
    internal static readonly ThemeColor[] GradientTextRoles = [.. ThemePalette.TextRoles, ThemeColor.Warning];
    internal static readonly ThemeColor[] GradientSignalRoles = [ThemeColor.Accent, ThemeColor.AccentHover, ThemeColor.Success, ThemeColor.Danger];
    internal IReadOnlyDictionary<ThemeColor, ThemeGradient> Gradients { get; init; } =
        FrozenDictionary<ThemeColor, ThemeGradient>.Empty;
    internal bool SharedBackgroundSidebar { get; init; }
    internal ThemeHeaderPaint HeaderPaint { get; init; }
    internal Color HeaderColor { get; init; } = Colors.Black;
    internal bool KeepLowContrast { get; init; }
    internal ThemeColor HeaderSource => HeaderPaint switch
    {
        ThemeHeaderPaint.Independent => ThemeColor.Header,
        ThemeHeaderPaint.Sidebar => ThemeColor.Sidebar,
        _ => ThemeColor.Background,
    };
    internal Color ColorFor(ThemeColor role) => role == ThemeColor.Header
        ? HeaderSource == ThemeColor.Header ? HeaderColor : Palette[HeaderSource]
        : Palette[role];
    internal bool CanApply => KeepLowContrast || !ReadabilityIssues().Any();

    internal static bool IsSharedSurface(ThemeColor role) => role is ThemeColor.Background or ThemeColor.Sidebar;
    internal static ThemeColor OtherSharedSurface(ThemeColor role) => role == ThemeColor.Background
        ? ThemeColor.Sidebar : ThemeColor.Background;

    internal bool SharedPaintsMatch()
    {
        var background = Gradients.GetValueOrDefault(ThemeColor.Background);
        var sidebar = Gradients.GetValueOrDefault(ThemeColor.Sidebar);
        return Palette[ThemeColor.Background] == Palette[ThemeColor.Sidebar] &&
            (background is null || sidebar is null ? background is null && sidebar is null :
                background.Angle == sidebar.Angle && background.Stops.SequenceEqual(sidebar.Stops) &&
                Enumerable.Range(0, background.Stops.Length - 1).All(i => background.MidpointAt(i) == sidebar.MidpointAt(i)));
    }

    internal ThemeDocument WithPaint(ThemeColor role, Color basis, ThemeGradient? gradient)
    {
        if (role == ThemeColor.Header)
            return this with { HeaderPaint = ThemeHeaderPaint.Independent, HeaderColor = basis, KeepLowContrast = false };
        var palette = Palette.ToDictionary();
        var gradients = Gradients.ToDictionary();
        Set(role);
        if (SharedBackgroundSidebar && IsSharedSurface(role)) Set(OtherSharedSurface(role));
        return this with { Palette = palette.ToFrozenDictionary(), Gradients = gradients.ToFrozenDictionary(), KeepLowContrast = false };

        void Set(ThemeColor target)
        {
            palette[target] = basis;
            if (gradient is null) gradients.Remove(target);
            else gradients[target] = gradient;
        }
    }

    internal static ThemeDocument Read(Stream stream)
    {
        // Read at most one byte beyond the limit, including on non-seekable streams.
        var bytes = new byte[MaxBytes + 1];
        int size = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        if (size > MaxBytes) throw new InvalidDataException("Theme files must be 8 KiB or smaller.");
        try
        {
            int offset = size >= 3 && bytes.AsSpan(0, 3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }) ? 3 : 0;
            using var json = JsonDocument.Parse(bytes.AsMemory(offset, size - offset), new JsonDocumentOptions { MaxDepth = MaxJsonDepth });
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("version", out var versionField) ||
                versionField.ValueKind != JsonValueKind.Number || !versionField.TryGetInt32(out int version) ||
                version is not (1 or Version or ThemeGradient.MidpointDocumentVersion or SharedSurfacesVersion or AuthoringVersion))
                throw new InvalidDataException("Unsupported theme version.");
            var fields = Fields(json.RootElement, version switch
            {
                1 => ["version", "name", "colors"],
                AuthoringVersion => ["version", "name", "colors", "gradients", "sharedBackgroundSidebar", "header", "keepLowContrast"],
                SharedSurfacesVersion => ["version", "name", "colors", "gradients", "sharedBackgroundSidebar"],
                _ => ["version", "name", "colors", "gradients"],
            });
            bool shared = version == AuthoringVersion
                ? ReadBoolean(fields["sharedBackgroundSidebar"]) : version == SharedSurfacesVersion;
            if (version == SharedSurfacesVersion && fields["sharedBackgroundSidebar"].ValueKind != JsonValueKind.True)
                throw new InvalidDataException("Version 4 requires linked background and sidebar.");
            string name = ValidateName(fields["name"].ValueKind == JsonValueKind.String ? fields["name"].GetString() : null);
            var colors = Fields(fields["colors"], ThemePalette.Colors.Select(key => key.ToString()).ToArray());
            var palette = new Dictionary<ThemeColor, Color>();
            foreach (var key in ThemePalette.Colors)
                palette.Add(key, ReadColor(colors[key.ToString()], key.ToString()));
            var document = new ThemeDocument(name, palette.ToFrozenDictionary())
            {
                Gradients = version == 1 ? FrozenDictionary<ThemeColor, ThemeGradient>.Empty : ReadGradients(fields["gradients"], version),
                SharedBackgroundSidebar = shared,
            };
            if (version == AuthoringVersion)
            {
                var header = Fields(fields["header"], ["paint", "color"]);
                var mode = (header["paint"].ValueKind == JsonValueKind.String ? header["paint"].GetString() : null) switch
                {
                    "Legacy" => ThemeHeaderPaint.Legacy,
                    "Independent" => ThemeHeaderPaint.Independent,
                    "Background" => ThemeHeaderPaint.Background,
                    "Sidebar" => ThemeHeaderPaint.Sidebar,
                    _ => throw new InvalidDataException("Choose a valid header paint source."),
                };
                document = document with
                {
                    HeaderPaint = mode,
                    HeaderColor = ReadColor(header["color"], "Header"),
                    KeepLowContrast = ReadBoolean(fields["keepLowContrast"]),
                };
            }
            document.Validate();
            return document;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException("The theme file is invalid JSON.", ex);
        }
    }

    internal string Validate()
    {
        string name = ValidateName(Name);
        if (Palette.Count != ThemePalette.Colors.Length ||
            ThemePalette.Colors.Any(role => !Palette.TryGetValue(role, out var color) || color.A != 255))
            throw new InvalidDataException("Every theme role needs an opaque #RRGGBB color.");
        if (!Enum.IsDefined(HeaderPaint) || HeaderColor.A != 255)
            throw new InvalidDataException("The header needs a valid paint source and opaque color.");
        foreach (var (role, gradient) in Gradients) gradient.Validate(role);
        if (SharedBackgroundSidebar && !SharedPaintsMatch())
            throw new InvalidDataException("Linked background and sidebar must have identical colors and gradients.");
        return name;
    }

    internal IEnumerable<string> ReadabilityWarnings() => ReadabilityIssues().Select(rule => rule.Diagnostic);
    internal IEnumerable<ThemeReadabilityRule> ReadabilityIssues() => ReadabilityRules()
        .Where(rule => !rule.Passes(Palette[rule.Ink]));

    internal IEnumerable<ThemeReadabilityRule> ReadabilityRules()
    {
        foreach (var surface in ThemePalette.TextSurfaces)
        {
            var range = Range(surface, false);
            foreach (var ink in ThemePalette.TextRoles)
                yield return new(ink, surface, ThemePalette.TextContrastMinimum, range, false);
        }
        var panel = Range(ThemeColor.Surface, false);
        foreach (var ink in ThemePalette.SurfaceSignals)
            yield return new(ink, ThemeColor.Surface, ThemePalette.SignalContrastMinimum, panel, false);
        foreach (var surface in WarningSurfaces.Where(role => !Gradients.ContainsKey(role)))
            yield return new(ThemeColor.Warning, surface, ThemePalette.TextContrastMinimum, Range(surface, false), false);
        foreach (var surface in Gradients.Keys.Append(ThemeColor.Header))
        {
            if (surface == ThemeColor.Header && HeaderPaint == ThemeHeaderPaint.Legacy) continue;
            bool gradient = Gradients.ContainsKey(surface == ThemeColor.Header ? HeaderSource : surface);
            var range = Range(surface, true);
            foreach (var ink in GradientTextRoles)
                yield return new(ink, surface, ThemePalette.TextContrastMinimum, range, gradient);
            foreach (var ink in GradientSignalRoles)
                yield return new(ink, surface, ThemePalette.SignalContrastMinimum, range, gradient);
        }
    }

    private (double Darkest, double Lightest) Range(ThemeColor surface, bool includeGradient)
    {
        var basis = ColorFor(surface);
        var source = surface == ThemeColor.Header ? HeaderSource : surface;
        if (includeGradient && Gradients.TryGetValue(source, out var gradient))
        {
            var values = gradient.Stops.Select(stop => ThemePalette.Luminance(stop.CompositeOver(basis))).ToArray();
            return (values.Min(), values.Max());
        }
        var luminance = ThemePalette.Luminance(basis);
        return (luminance, luminance);
    }

    internal void Write(Stream stream)
    {
        string name = Validate();
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        int version = HeaderPaint != ThemeHeaderPaint.Legacy || KeepLowContrast ? AuthoringVersion :
            SharedBackgroundSidebar ? SharedSurfacesVersion :
            Gradients.Values.Any(g => g.HasCustomMidpoints) ? ThemeGradient.MidpointDocumentVersion : Version;
        writer.WriteNumber("version", version);
        writer.WriteString("name", name);
        writer.WriteStartObject("colors");
        foreach (var key in ThemePalette.Colors) writer.WriteString(key.ToString(), ThemePalette.Hex(Palette[key]));
        writer.WriteEndObject();
        writer.WriteStartObject("gradients");
        foreach (var role in ThemePalette.Colors)
        {
            if (!Gradients.TryGetValue(role, out var gradient)) continue;
            writer.WriteStartObject(role.ToString());
            writer.WriteNumber("angle", gradient.Angle);
            writer.WriteStartArray("stops");
            foreach (var stop in gradient.Stops)
            {
                writer.WriteStartObject();
                writer.WriteNumber("position", stop.Position);
                writer.WriteString("color", ThemePalette.Hex(stop.Color));
                writer.WriteNumber("opacity", stop.Opacity);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            if (version >= ThemeGradient.MidpointDocumentVersion)
            {
                writer.WriteStartArray("midpoints");
                for (int i = 0; i < gradient.Stops.Length - 1; i++) writer.WriteNumberValue(gradient.MidpointAt(i));
                writer.WriteEndArray();
            }
            writer.WriteEndObject();
        }
        writer.WriteEndObject();
        if (version == AuthoringVersion)
        {
            writer.WriteBoolean("sharedBackgroundSidebar", SharedBackgroundSidebar);
            writer.WriteStartObject("header");
            writer.WriteString("paint", HeaderPaint.ToString());
            writer.WriteString("color", ThemePalette.Hex(HeaderColor));
            writer.WriteEndObject();
            writer.WriteBoolean("keepLowContrast", KeepLowContrast);
        }
        else if (SharedBackgroundSidebar) writer.WriteBoolean("sharedBackgroundSidebar", true);
        writer.WriteEndObject();
    }

    private static FrozenDictionary<ThemeColor, ThemeGradient> ReadGradients(JsonElement value, int version)
    {
        var roles = ThemePalette.Colors.Where(ThemeGradient.Supports).Select(role => role.ToString()).ToArray();
        var gradients = new Dictionary<ThemeColor, ThemeGradient>();
        foreach (var (key, element) in Fields(value, roles, requireAll: false))
        {
            var role = Enum.Parse<ThemeColor>(key);
            var fields = Fields(element, version >= ThemeGradient.MidpointDocumentVersion ?
                ["angle", "stops", "midpoints"] : ["angle", "stops"]);
            var values = fields["stops"];
            if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() is < ThemeGradient.MinStops or > ThemeGradient.MaxStops)
                throw new InvalidDataException($"Use {ThemeGradient.MinStops} to {ThemeGradient.MaxStops} gradient stops.");
            var stops = ImmutableArray.CreateBuilder<ThemeGradientStop>(values.GetArrayLength());
            foreach (var stop in values.EnumerateArray())
            {
                var properties = Fields(stop, ["position", "color", "opacity"]);
                stops.Add(new(ReadInteger(properties["position"]), ReadColor(properties["color"], role.ToString()),
                    ReadInteger(properties["opacity"])));
            }
            var gradient = new ThemeGradient(ReadInteger(fields["angle"]), stops.MoveToImmutable());
            if (version >= ThemeGradient.MidpointDocumentVersion)
            {
                var midpoints = fields["midpoints"];
                if (midpoints.ValueKind != JsonValueKind.Array || midpoints.GetArrayLength() != gradient.Stops.Length - 1)
                    throw new InvalidDataException("Use one transition midpoint per adjacent pair of stops.");
                gradient = gradient with { Midpoints = midpoints.EnumerateArray().Select(ReadInteger).ToImmutableArray() };
            }
            gradient.Validate(role);
            gradients.Add(role, gradient);
        }
        return gradients.ToFrozenDictionary();
    }

    private static bool ReadBoolean(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw new InvalidDataException("Theme switches must be true or false."),
    };

    private static int ReadInteger(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int result) ? result :
            throw new InvalidDataException("Use whole numbers for gradient angles, positions and opacity.");

    private static Color ReadColor(JsonElement value, string role) =>
        value.ValueKind == JsonValueKind.String && ThemePalette.TryParseColor(value.GetString(), out var color) ? color :
            throw new InvalidDataException($"Use #RRGGBB for {role}.");

    private static string ValidateName(string? value)
    {
        string name = value?.Trim() ?? "";
        if (name.Length is 0 or > MaxNameLength || name.Any(char.IsControl))
            throw new InvalidDataException($"Enter a theme name from 1 to {MaxNameLength} characters.");
        return name;
    }

    private static Dictionary<string, JsonElement> Fields(JsonElement element, string[] allowed, bool requireAll = true)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Expected a JSON object.");
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var field in element.EnumerateObject())
            if (!allowed.Contains(field.Name, StringComparer.Ordinal) || !result.TryAdd(field.Name, field.Value))
                throw new InvalidDataException("The theme has an unknown or duplicate field.");
        if (requireAll && result.Count != allowed.Length) throw new InvalidDataException("The theme is missing required fields.");
        return result;
    }
}


/// <summary>Validated, profile-local theme collection; never depends on imported file paths.</summary>
internal static class SavedThemes
{
    internal const int MaxThemes = 128;

    internal static string Encode(ThemeDocument theme)
    {
        using var stream = new MemoryStream();
        theme.Write(stream);
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    internal static string[] Normalize(IEnumerable<string>? themes, string? active)
    {
        var result = new List<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Preserve the most recently active legacy palette even at the capacity limit.
        foreach (var json in new[] { active }.Concat(themes ?? []))
        {
            if (ThemeResources.ReadSaved(json) is not { } theme ||
                !theme.CanApply || !names.Add(theme.Name)) continue;
            if (result.Count >= MaxThemes) break;
            result.Add(Encode(theme));
        }
        return [.. result];
    }

    internal static string[] Put(IEnumerable<string>? themes, ThemeDocument theme)
    {
        string name = theme.Validate();
        if (!theme.CanApply) throw new InvalidDataException("Review the theme readability issues before saving.");
        var result = Normalize(themes, null).ToList();
        int index = result.FindIndex(json => string.Equals(ThemeResources.ReadSaved(json)?.Name, name,
            StringComparison.OrdinalIgnoreCase));
        if (index >= 0) result[index] = Encode(theme);
        else
        {
            if (result.Count >= MaxThemes) throw new InvalidDataException("The saved theme library is full (128 themes). Remove a theme first.");
            result.Add(Encode(theme));
        }
        return [.. result];
    }
}
