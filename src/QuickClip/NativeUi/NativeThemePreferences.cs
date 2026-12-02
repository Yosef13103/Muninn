using System.IO;
using System.Text;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows;
using System.Windows.Media;
using QuickClip.Themes;

namespace QuickClip.NativeUi;

// Same Windows color chooser contract as the legacy theme designer. No HWND is created by this helper.
internal static class NativeThemeColorPicker
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ChooseColor
    {
        public int Size;
        public IntPtr Owner,Instance;
        public int RgbResult;
        public IntPtr CustomColors;
        public int Flags;
        public IntPtr CustomData,Hook,Template;
    }
    [DllImport("comdlg32.dll",EntryPoint="ChooseColorW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChooseColorDialog(ref ChooseColor color);
    internal static Color? Pick(Window? owner,Color current)
    {
        if(owner is null||!owner.IsVisible)return null;
        var hwnd=new WindowInteropHelper(owner).Handle;
        if(hwnd==IntPtr.Zero)return null;
        var swatches=new int[16];Array.Fill(swatches,0xFFFFFF);
        var pin=GCHandle.Alloc(swatches,GCHandleType.Pinned);
        try
        {
            var picker=new ChooseColor{Size=Marshal.SizeOf<ChooseColor>(),Owner=hwnd,
                RgbResult=current.R|(current.G<<8)|(current.B<<16),CustomColors=pin.AddrOfPinnedObject(),Flags=3};
            return ChooseColorDialog(ref picker)?Color.FromRgb((byte)picker.RgbResult,(byte)(picker.RgbResult>>8),(byte)(picker.RgbResult>>16)):null;
        }
        finally{pin.Free();}
    }
}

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

    internal static string BuildGenerationPrompt(string aesthetic) =>
        $"Requested aesthetic:\n{(string.IsNullOrWhiteSpace(aesthetic) ? "[Describe your desired theme here]" : aesthetic.Trim())}\n\n" +
        "Generate a QuickClip/Muninn custom theme as JSON only. Use this exact version-2 structure and every color role. " +
        "Change the name and opaque #RRGGBB colors to suit the requested aesthetic. Name: 1 to 48 characters after trimming, without control characters. " +
        "Use exact case-sensitive keys; no unknown or duplicate keys. UTF-8, maximum 8192 bytes. PrimaryText and SecondaryText must contrast at least 4.5:1 " +
        "against Background, Surface, ElevatedSurface, Sidebar, Selection and OverlayBackground. Accent, Success, Warning and Danger " +
        "must contrast at least 3:1 against Surface; Warning needs 4.5:1 on ElevatedSurface and OverlayBackground. " +
        "Keep gradients empty for a simple theme. Optional gradients only on Background, Surface, ElevatedSurface and Sidebar: " +
        "each has integer angle 0 to 359 and 2 to 6 stops with strictly increasing integer position 0 to 100, opaque color, integer opacity 0 to 100. " +
        "Across composited gradient stops and interpolation require 4.5:1 for PrimaryText, SecondaryText and Warning; " +
        "3:1 for Accent, AccentHover, Success and Danger. Return no Markdown.\n" +
        SavedThemes.Encode(new ThemeDocument("My theme", ThemePalette.Get(ThemeChoice.Dark)));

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
            } : p[role];
        Brush Solid(ThemeColor role) => ThemeResources.Frozen(ColorFor(role));
        Brush Surface(ThemeColor role) => !highContrast && theme.Gradients.TryGetValue(role, out var gradient)
            ? gradient.CreateBrush(p[role]) : Solid(role);
        Brush On(Color c) => ThemePalette.Contrast(c, Colors.Black) >= ThemePalette.Contrast(c, Colors.White) ? Brushes.Black : Brushes.White;
        var accent = ColorFor(ThemeColor.Accent);
        var ink = ThemePalette.Contrast(accent, Colors.Black) >= ThemePalette.Contrast(accent, Colors.White) ? Colors.Black : Colors.White;
        var hover = ColorFor(ThemeColor.AccentHover);
        // Native button templates share OnAccent for all interaction states.
        if (ThemePalette.Contrast(hover, ink) < 4.5) hover = accent;
        return new()
        {
            ["Frame"] = Surface(ThemeColor.Background), ["Side"] = Surface(ThemeColor.Sidebar),
            ["Panel"] = Surface(ThemeColor.Surface), ["Raised"] = Surface(ThemeColor.ElevatedSurface),
            ["Raised2"] = Solid(ThemeColor.Selection), ["Press"] = Solid(ThemeColor.Selection),
            ["Sunken"] = Solid(ThemeColor.Background), ["Skel"] = Solid(ThemeColor.ElevatedSurface),
            ["Line"] = Solid(ThemeColor.Border), ["Line2"] = Solid(ThemeColor.Border),
            ["Fg1"] = Solid(ThemeColor.PrimaryText), ["Fg2"] = Solid(ThemeColor.SecondaryText),
            ["Fg3"] = Solid(ThemeColor.SecondaryText), ["AccentFg"] = Solid(ThemeColor.Accent),
            ["Accent"] = Solid(ThemeColor.Accent), ["AccentHover"] = ThemeResources.Frozen(hover),
            ["AccentPressed"] = ThemeResources.Frozen(hover), ["AccentLine"] = Solid(ThemeColor.Accent),
            ["AccentTint"] = Solid(ThemeColor.Selection), ["OnAccent"] = On(ColorFor(ThemeColor.Accent)),
            ["Ok"] = Solid(ThemeColor.Success), ["Warn"] = Solid(ThemeColor.Warning), ["Err"] = Solid(ThemeColor.Danger),
            ["Viewer"] = Brushes.Black, ["DialogScrim"] = ThemeResources.Frozen(Color.FromArgb(153, 0, 0, 0))
        };
    }
}
