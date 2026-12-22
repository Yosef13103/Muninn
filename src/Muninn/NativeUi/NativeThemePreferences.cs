using System.IO;
using System.Text;
using System.Text.Json;
using System.Net;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Muninn.Themes;

namespace Muninn.NativeUi;

/// <summary>Native adapter for the original versioned theme document and saved library.</summary>
internal static class NativeThemePreferences
{
    internal static ThemeDocument Parse(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > ThemeDocument.MaxBytes)
            throw new InvalidDataException("Theme files must be 8 KiB or smaller.");
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return ThemeDocument.Read(stream);
    }

    internal static string GenerationPrompt => BuildGenerationPrompt("");

    internal static string BuildGenerationPrompt(string aesthetic)
    {
        static string Roles(IEnumerable<ThemeColor> roles) => string.Join(", ", roles);
        string textContrast = ThemePalette.TextContrastMinimum.ToString(CultureInfo.InvariantCulture);
        string signalContrast = ThemePalette.SignalContrastMinimum.ToString(CultureInfo.InvariantCulture);
        var palette = ThemePalette.Get(ThemeChoice.Dark);
        // Serializer-generated current-format template: continuous header, one gradient and a custom midpoint.
        var template = new ThemeDocument("My theme", palette)
        {
            HeaderPaint = ThemeHeaderPaint.Background,
            HeaderColor = palette[ThemeColor.Background],
            Gradients = new Dictionary<ThemeColor, ThemeGradient>
            {
                [ThemeColor.Background] = new ThemeGradient(45, [new(0, palette[ThemeColor.Background], 100),
                    new(100, Colors.Black, 25)]).WithMidpoint(0, 60)
            }
        };
        return $"Requested aesthetic:\n{(string.IsNullOrWhiteSpace(aesthetic) ? "[Describe your desired theme here]" : aesthetic.Trim())}\n\n" +
        $"Generate a Muninn custom theme conforming exactly to schema version {ThemeDocument.AuthoringVersion}, the current format. " +
        "Provide BOTH a downloadable UTF-8 .json file when supported AND the same complete raw JSON in a copyable fenced json code block. " +
        "The file must contain only the JSON object; the code block must contain exactly the same object. " +
        "No explanatory prose, comments, trailing commas, HTML entities, escaped Markdown or backslashes before line endings inside the JSON. " +
        "Use ordinary JSON double quotes and normal line breaks, not a JSON-encoded string.\n\n" +
        "STRUCTURE\n" +
        $"Use the exact case-sensitive structure below with exactly these top-level keys: version ({ThemeDocument.AuthoringVersion}), name, colors, gradients, sharedBackgroundSidebar, header, keepLowContrast. " +
        $"All {ThemePalette.Colors.Length} color roles are required, with opaque #RRGGBB values, and unknown or duplicate keys are rejected at every level. " +
        $"Name: 1 to {ThemeDocument.MaxNameLength} characters after trimming, without control characters. UTF-8, maximum {ThemeDocument.MaxBytes} bytes, maximum JSON depth {ThemeDocument.MaxJsonDepth}.\n" +
        "keepLowContrast must be false. Never request or rely on a low-contrast override; the theme must pass every contrast rule below on its own.\n" +
        "sharedBackgroundSidebar links Background and Sidebar. Use true only when both have identical colors and identical gradients (angle, stops and midpoints); otherwise use false.\n" +
        $"header has exactly paint and color. paint is one of {string.Join(", ", Enum.GetNames<ThemeHeaderPaint>())} (case-sensitive): " +
        "Legacy is the original look; Independent paints the header with its own solid color; Background or Sidebar continues that role's color and gradient behind the header. " +
        "color is always required: it is the header color for Independent, otherwise repeat the Background color. The header cannot have its own gradient. " +
        "Unless paint is Legacy, the header surface must also satisfy the gradient contrast rules below.\n\n" +
        "CONTRAST\n" +
        $"{Roles(ThemePalette.TextRoles)} must each contrast at least {textContrast}:1 against each of {Roles(ThemePalette.TextSurfaces)}. " +
        $"{Roles(ThemePalette.SurfaceSignals)} must each contrast at least {signalContrast}:1 against Surface. " +
        $"Warning needs {textContrast}:1 on {Roles(ThemeDocument.WarningSurfaces)} without a gradient.\n\n" +
        "GRADIENTS\n" +
        "The gradients object is required; use an empty object for a simple theme. Optional gradient entries only on " +
        $"{string.Join(", ", ThemePalette.Colors.Where(ThemeGradient.Supports))}: each has exactly angle, stops and midpoints. Angle is an integer 0 to {ThemeGradient.MaxAngle}. " +
        $"stops has {ThemeGradient.MinStops} to {ThemeGradient.MaxStops} stops, each with exactly position, color, opacity; strictly increasing integer position 0 to 100, opaque #RRGGBB color, integer opacity 0 to 100. " +
        $"midpoints has exactly one integer 1 to 99 per adjacent pair of stops (stops minus one entries); {ThemeGradient.DefaultMidpoint} is the even default; it sets where the halfway blend falls between those two stops. " +
        $"Across the entire composited gradient require {textContrast}:1 for {Roles(ThemeDocument.GradientTextRoles)} and {signalContrast}:1 for {Roles(ThemeDocument.GradientSignalRoles)}. " +
        "Composite each stop over its role's base color using opacity, then interpolate in linear light, honoring midpoints; use WCAG relative luminance and contrast. Base colors must also satisfy the rules above.\n\n" +
        "Validate the completed JSON before returning it. The serializer-generated template below demonstrates a continuous Background header, one gradient and a custom midpoint; " +
        "remove the gradient entry and use an empty gradients object if a solid theme is wanted. Adapt the aesthetic:\n" +
        SavedThemes.Encode(template);
    }

    // Recovery is draft-only and deliberately does not relax ThemeDocument.Read.
    internal const int MaxClipboardCharacters = ThemeDocument.MaxBytes * 8;

    internal static ThemeDocument RecoverDraft(string text, out bool recovered)
    {
        recovered = false;
        if (text.Length > MaxClipboardCharacters)
            throw new InvalidDataException("Clipboard text is too large. Import a theme JSON file of 8 KiB or less.");
        try { return Parse(text); }
        catch (InvalidDataException original)
        {
            string candidate = text.Trim().TrimStart('\uFEFF').Trim();
            // Unwrap only an entire fenced block, never extract JSON from prose.
            if (candidate.StartsWith("```json\r\n", StringComparison.OrdinalIgnoreCase) ||
                candidate.StartsWith("```json\n", StringComparison.OrdinalIgnoreCase) ||
                candidate.StartsWith("```\r\n", StringComparison.Ordinal) ||
                candidate.StartsWith("```\n", StringComparison.Ordinal))
            {
                int firstLine = candidate.IndexOf('\n');
                int lastLine = candidate.LastIndexOf('\n');
                if (lastLine <= firstLine || candidate[(lastLine + 1)..] != "```") throw original;
                candidate = candidate[(firstLine + 1)..lastLine].Trim();
            }
            // A complete JSON-encoded string is reversible. Do not reinterpret a
            // syntactically valid object with bad schema values as transport damage.
            try
            {
                using var json = JsonDocument.Parse(candidate);
                if (json.RootElement.ValueKind == JsonValueKind.String)
                    candidate = json.RootElement.GetString() ?? "";
                else if (candidate == text.Trim())
                    throw original;
            }
            catch (JsonException) { }

            // A completely entity-escaped JSON object has no literal quote delimiters.
            // Decode a single layer only, never HTML markup or partially encoded string values.
            if (!candidate.Contains('"') && candidate.Contains('&'))
            {
                string decoded = WebUtility.HtmlDecode(candidate).Trim();
                if (decoded.StartsWith('{') && decoded.EndsWith('}') && decoded.Contains('"'))
                    candidate = decoded;
            }

            // Only repair formatting outside quoted JSON strings. Literal entity
            // text and valid escapes in names/values must survive unchanged.
            var cleaned = new StringBuilder(candidate.Length);
            bool quoted = false, escaped = false;
            for (int i = 0; i < candidate.Length; i++)
            {
                char c = candidate[i];
                if (quoted)
                {
                    cleaned.Append(c);
                    if (escaped) escaped = false;
                    else if (c == '\\') escaped = true;
                    else if (c == '"') quoted = false;
                    continue;
                }
                if (c == '"') { quoted = true; cleaned.Append(c); continue; }
                if (c == '\\' && i + 1 < candidate.Length && candidate[i + 1] is '\r' or '\n')
                    continue;
                if (c == '&')
                {
                    int end = candidate.IndexOf(';', i + 1, Math.Min(12, candidate.Length - i - 1));
                    if (end > i && end - i <= 12)
                    {
                        string decoded = WebUtility.HtmlDecode(candidate[i..(end + 1)]);
                        if (decoded.Length == 1 && decoded[0] is ' ' or '\t' or '\r' or '\n' or '\u00A0')
                        {
                            cleaned.Append(' '); i = end; continue;
                        }
                    }
                }
                cleaned.Append(c);
            }
            string normalized = cleaned.ToString();
            if (normalized == text) throw original;
            try
            {
                var document = Parse(normalized);
                recovered = true;
                return document;
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException(ex.Message + " Could not recover a valid theme. Try the .json file or manually select and copy the JSON code block.", ex);
            }
        }
    }

    internal static void Export(string path, ThemeDocument document)
    {
        if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a .json file for the theme.");
        path = Path.GetFullPath(path);
        string? staged = null;
        try
        {
            var candidate = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                staged = candidate;
                document.Write(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(staged, path, overwrite: true);
            staged = null;
        }
        finally
        {
            if (staged != null)
                try { File.Delete(staged); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
        }
    }

    internal static bool SaveAndSelect(AppSettings settings, ThemeDocument theme, Func<bool> save)
    {
        var library = SavedThemes.Put(SavedThemes.Normalize(settings.SavedCustomThemes, settings.CustomThemeJson), theme);
        return Change(settings, "Custom", SavedThemes.Encode(theme), library, save);
    }

    internal static bool Select(AppSettings settings, string name, Func<bool> save)
    {
        var library = SavedThemes.Normalize(settings.SavedCustomThemes, settings.CustomThemeJson);
        var selected = library.FirstOrDefault(json => string.Equals(ThemeResources.ReadSaved(json)?.Name, name, StringComparison.OrdinalIgnoreCase));
        return selected != null && Change(settings, "Custom", selected, library, save);
    }

    internal static bool Rename(AppSettings settings, string oldName, string newName, Func<bool> save)
    {
        var library=SavedThemes.Normalize(settings.SavedCustomThemes,settings.CustomThemeJson);
        bool Matches(string? json)=>string.Equals(ThemeResources.ReadSaved(json)?.Name,oldName,StringComparison.OrdinalIgnoreCase);
        int index=Array.FindIndex(library,Matches);
        if(index<0)return false;
        var renamed=ThemeResources.ReadSaved(library[index])! with { Name=newName.Trim() };
        string name=renamed.Validate();
        if(library.Where((_,i)=>i!=index).Any(json=>string.Equals(ThemeResources.ReadSaved(json)?.Name,name,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("A saved theme already uses that name.");
        string encoded=SavedThemes.Encode(renamed);
        if(encoded==library[index])return true;
        library[index]=encoded;
        return Change(settings,settings.Theme,Matches(settings.CustomThemeJson)?encoded:settings.CustomThemeJson,library,save);
    }

    internal static bool Delete(AppSettings settings, string name, Func<bool> save)
    {
        var library = SavedThemes.Normalize(settings.SavedCustomThemes, settings.CustomThemeJson);
        bool Matches(string? json) => string.Equals(ThemeResources.ReadSaved(json)?.Name, name, StringComparison.OrdinalIgnoreCase);
        var remaining = library.Where(json => !Matches(json)).ToArray();
        if (remaining.Length == library.Length) return false;
        bool active = Matches(settings.CustomThemeJson);
        return Change(settings, active && settings.Theme == "Custom" ? "Dark" : settings.Theme,
            active ? null : settings.CustomThemeJson, remaining, save);
    }

    private static bool Change(AppSettings settings, string? choice, string? json, string[] library, Func<bool> save) =>
        NativeSettingCommit.TrySet(
            () => (settings.Theme, settings.CustomThemeJson, settings.SavedCustomThemes),
            value => (settings.Theme, settings.CustomThemeJson, settings.SavedCustomThemes) = value,
            (choice, json, library), save);

    // Native controls share the original palette roles. Keep video black;
    // selection and control states remain solid, while surface gradients retain their original interpolation.
    internal static Dictionary<string, Brush> BrushesFor(ThemeDocument theme, bool highContrast = false)
    {
        var p = theme.Palette;
        Color ColorFor(ThemeColor role) => highContrast
            ? role switch
            {
                ThemeColor.PrimaryText or ThemeColor.SecondaryText or ThemeColor.Border or ThemeColor.Accent or
                ThemeColor.AccentHover or ThemeColor.Success or ThemeColor.Warning or ThemeColor.Danger => SystemColors.WindowTextColor,
                ThemeColor.Disabled => SystemColors.GrayTextColor,
                _ => SystemColors.WindowColor
            } : theme.ColorFor(role);
        Brush Solid(ThemeColor role) => ThemeResources.Frozen(ColorFor(role));
        Brush Surface(ThemeColor role) => !highContrast && theme.Gradients.TryGetValue(role, out var gradient)
            ? gradient.CreateBrush(p[role]) : Solid(role);
        Brush On(Color c) => ThemePalette.Contrast(c, Colors.Black) >= ThemePalette.Contrast(c, Colors.White) ? Brushes.Black : Brushes.White;
        var accent = ColorFor(ThemeColor.Accent);
        var ink = ThemePalette.Contrast(accent, Colors.Black) >= ThemePalette.Contrast(accent, Colors.White) ? Colors.Black : Colors.White;
        var hover = ColorFor(ThemeColor.AccentHover);
        // Native button templates share OnAccent for all interaction states.
        if (ThemePalette.Contrast(hover, ink) < 4.5) hover = accent;
        bool shared = theme.SharedBackgroundSidebar && !highContrast;
        bool continuous = shared && theme.HeaderPaint != ThemeHeaderPaint.Independent;
        bool legacy = theme.HeaderPaint == ThemeHeaderPaint.Legacy;
        var side = Surface(ThemeColor.Sidebar);
        var panel = Surface(ThemeColor.Surface);
        return new()
        {
            ["Frame"] = Surface(theme.HeaderSource), ["Side"] = side,
            ["Panel"] = panel, ["Raised"] = Surface(ThemeColor.ElevatedSurface),
            // The window root paints Frame once. Only the adjoining workspace surfaces reveal it.
            ["WorkspaceSharedPaint"] = shared && !continuous ? Surface(ThemeColor.Background) : Brushes.Transparent,
            ["WorkspaceCanvas"] = shared ? Brushes.Transparent : legacy ? panel : Surface(ThemeColor.Background),
            ["WorkspaceSidebar"] = shared ? Brushes.Transparent : side,
            ["WorkspaceDrawer"] = shared ? Solid(ThemeColor.Sidebar) : side,
            ["Raised2"] = Solid(ThemeColor.Selection), ["Press"] = Solid(ThemeColor.Selection),
            ["Sunken"] = Solid(ThemeColor.Background), ["Skel"] = Solid(ThemeColor.ElevatedSurface),
            ["Line"] = Solid(ThemeColor.Border), ["Line2"] = Solid(ThemeColor.Border),
            ["Fg1"] = Solid(ThemeColor.PrimaryText), ["Fg2"] = Solid(ThemeColor.SecondaryText),
            ["Fg3"] = Solid(ThemeColor.SecondaryText), ["AccentFg"] = Solid(ThemeColor.Accent),
            ["Accent"] = Solid(ThemeColor.Accent), ["AccentHover"] = ThemeResources.Frozen(hover),
            ["AccentPressed"] = ThemeResources.Frozen(hover), ["AccentLine"] = Solid(ThemeColor.Accent),
            ["AccentTint"] = Solid(ThemeColor.Selection), ["OnAccent"] = On(ColorFor(ThemeColor.Accent)),
            ["Ok"] = Solid(ThemeColor.Success), ["Warn"] = Solid(ThemeColor.Warning), ["Err"] = Solid(ThemeColor.Danger),
            // The manual recording signal has its own hue. Keep system contrast overrides.
            ["Rec"] = highContrast ? Solid(ThemeColor.PrimaryText) : ThemeResources.Frozen(
                ThemePalette.Contrast(Shell.RecordingStatusIcon.ColorFor(Shell.RecordingBadge.Manual), ColorFor(ThemeColor.ElevatedSurface)) >= 4.5
                    ? Shell.RecordingStatusIcon.ColorFor(Shell.RecordingBadge.Manual) : Colors.Teal),
            // Editor lane Mute / Solo: the theme's warning and accent colours, each with computed readable text.
            ["LaneMute"] = Solid(ThemeColor.Warning), ["LaneMuteFg"] = On(ColorFor(ThemeColor.Warning)),
            ["LaneSolo"] = Solid(ThemeColor.Accent), ["LaneSoloFg"] = On(ColorFor(ThemeColor.Accent)),
            ["OverlayBackground"] = Surface(ThemeColor.OverlayBackground), ["Disabled"] = Solid(ThemeColor.Disabled),
            ["Viewer"] = Brushes.Black, ["DialogScrim"] = ThemeResources.Frozen(Color.FromArgb(153, 0, 0, 0))
        };
    }
}
