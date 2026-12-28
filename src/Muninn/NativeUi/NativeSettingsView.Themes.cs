using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Muninn.NativeUi;

// Test fixture seam for explicit file/clipboard actions and persistence. The
// production view still uses the native dialogs and existing save gate.
internal sealed record NativeThemeFileAccess(
    Action<string> CopyText, Func<string?> ImportPath, Func<string?> ExportPath,
    Func<bool> Persist, Func<string, string, string, Task<bool>> Confirm,
    Func<Color,Color?>? PickColor = null, Func<string?>? ReadText = null,
    Func<string, string?>? RenameText = null);

internal sealed partial class NativeSettingsView
{
    private Action? refreshThemeTiles;
    internal NativeThemeFileAccess? ThemeFileAccess { get; set; }

    private void BuildCustomThemes(GroupUi group, Action<string> apply)
    {
        var card = new NativeCustomThemeCard(() => ThemeFileAccess, apply, () => refreshThemeTiles?.Invoke(),
            accepted => Report("Custom theme", accepted));
        if (group.Root is Grid { Children.Count: > 0 } host && host.Children[0] is Border chrome)
        {
            chrome.SetResourceReference(Border.BackgroundProperty, "ThemeCardPanel");
            chrome.SetResourceReference(Border.BorderBrushProperty, "ThemeCardLine");
            card.BindDropTarget(chrome);
            card.ChromeResourcesChanged += () => NativeThemeCardLayout.ApplyColors(chrome, AppSettings.Current.Theme, AppSettings.Current.CustomThemeJson);
            NativeThemeCardLayout.ApplyColors(chrome, AppSettings.Current.Theme, AppSettings.Current.CustomThemeJson);
        }
        var refreshBuiltIns = refreshThemeTiles;
        refreshThemeTiles = () => { refreshBuiltIns?.Invoke(); card.RefreshActive(); };
        group.Expansion = card.Expansion;
        AddRow(group, card, "Custom theme editor",
            "Import JSON Export JSON Paste JSON Copy JSON Copy AI prompt Draft JSON Validate Preview Save and use Saved themes Load JSON Use saved theme Delete saved theme Rename saved theme Draft theme name Color role Opaque hex Choose color Reset color Reset entire draft Gradient angle Stops Position Opacity");
    }
}
