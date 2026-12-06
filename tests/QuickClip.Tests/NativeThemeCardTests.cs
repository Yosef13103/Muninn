using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using QuickClip.NativeUi;
using QuickClip.Themes;
using Button = System.Windows.Controls.Button;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace QuickClip.Tests;

public sealed partial class NativeSettingsPresentationTests
{
    [Fact]
    public Task Theme_card_reflows_and_releases_sample_while_preserving_draft() => WithSettings(settings =>
    {
        var before = (settings.Theme, settings.CustomThemeJson, settings.SavedCustomThemes);
        try
        {
            settings.Theme = "Dark";
            settings.CustomThemeJson = null;
            settings.SavedCustomThemes = [];
            var view = View();
            Find<RadioButton>(view, "SettingsCategory:appearance").IsChecked = true;
            var expansion = Find<ToggleButton>(view, "CustomThemeExpansion");
            Arrange(view, 1212);
            Assert.All(new[] { "ImportThemeJson", "ExportThemeJson", "PasteThemeJson", "CopyThemeJson", "CopyThemePrompt" },
                id => Assert.True(VisibleLayout(Find<Button>(view, id))));
            Assert.DoesNotContain(Walk(view), node => node is NativeThemeSample);
            expansion.IsChecked = true;
            Arrange(view, 1212);
            var sample = Find<NativeThemeSample>(view, "ThemeDraftPreview");
            var layout = Find<FrameworkElement>(view, "ThemeWorkbench");
            var role = Find<System.Windows.Controls.ComboBox>(view, "ThemeColorRole");
            Assert.InRange(sample.ActualWidth, 344, 346);
            Assert.InRange(sample.ActualHeight, 225, 231);
            Assert.Equal(16, role.Items.Count);
            Assert.False(VisibleLayout(Find<NativeThemeGradientSurface>(view, "ThemeGradientSurface")));
            foreach (var color in ThemePalette.Colors.Append(ThemeColor.Header))
            {
                sample.Activate(color, false);
                Assert.Equal(color, role.SelectedItem);
                Assert.Equal(color, Assert.Single(sample.SelectedRoles));
            }
            var compare = Find<ToggleButton>(view, "ThemeCompareActive");
            compare.IsChecked = true;
            Assert.Empty(sample.SelectedRoles);
            compare.IsChecked = false;
            sample.Activate(ThemeColor.Background, false);
            var name = Find<TextBox>(view, "ThemeDraftName");
            name.Text = "Preserved draft";
            Assert.Same(sample, Find<NativeThemeSample>(view, "ThemeDraftPreview"));
            Assert.True(Bounds(sample, layout).Right < Bounds(role, layout).Left);
            Arrange(view, 800);
            Assert.True(Bounds(sample, layout).Bottom < Bounds(role, layout).Top);
            expansion.IsChecked = false;
            Assert.DoesNotContain(Walk(view), node => node is NativeThemeSample);
            Arrange(view, 800);
            Assert.All(new[] { "CopyThemeJson", "CopyThemePrompt" }, id => Assert.True(VisibleLayout(Find<Button>(view, id))));
            expansion.IsChecked = true;
            Assert.NotSame(sample, Find<NativeThemeSample>(view, "ThemeDraftPreview"));
            Assert.Equal("Preserved draft", name.Text);
            Assert.False(Find<Expander>(view, "ThemeAdvancedJson").IsExpanded);

            var section = Find<FrameworkElement>(view, "ThemeGradientFields");
            var surface = Find<NativeThemeGradientSurface>(view, "ThemeGradientSurface");
            var stop = Find<FrameworkElement>(view, "ThemeStopPicker");
            var angle = Find<FrameworkElement>(view, "ThemeGradientAngle");
            Find<ToggleButton>(view, "AddThemeGradient").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            foreach (int width in new[] { 1212, 800, 620 })
            {
                Arrange(view, width);
                Assert.True(VisibleLayout(surface));
                Assert.InRange(surface.ActualWidth, layout.ActualWidth - 1, layout.ActualWidth + 1);
                var bounds = Bounds(surface, view);
                var workbench = Bounds(layout, view);
                Assert.InRange(bounds.Left, workbench.Left - 1, workbench.Left + 1);
                Assert.True(bounds.Top >= workbench.Bottom - 1);
                if (width == 620)
                    Assert.True(Bounds(angle, section).Top > Bounds(stop, section).Bottom);
                else
                    Assert.True(Bounds(angle, section).Left > Bounds(stop, section).Right);
            }
            Find<ToggleButton>(view, "RemoveThemeGradient").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Arrange(view, 1212);
            Assert.False(VisibleLayout(surface));
        }
        finally { (settings.Theme, settings.CustomThemeJson, settings.SavedCustomThemes) = before; }
    });

    [Fact]
    public Task Theme_card_previews_repairs_reauthorizes_imports_and_uses_the_settings_card_surface() => WithSettings(settings =>
    {
        var before = (settings.Theme, settings.CustomThemeJson, settings.SavedCustomThemes);
        try
        {
            settings.Theme = "Dark";
            settings.CustomThemeJson = null;
            settings.SavedCustomThemes = [];
            var original = NativeThemeDraft.Default().WithPaint(ThemeColor.Header, Colors.White, null);
            var imported = SavedThemes.Encode(original with { KeepLowContrast = true });
            bool consent = false;
            int confirmations = 0;
            var view = View();
            view.ThemeFileAccess = new NativeThemeFileAccess(_ => { }, () => null, () => null, () => true,
                (_, _, _) => { confirmations++; return Task.FromResult(consent); }, ReadText: () => imported);
            Find<RadioButton>(view, "SettingsCategory:appearance").IsChecked = true;
            var raised = new SolidColorBrush(Colors.DarkSlateBlue);
            view.Resources["Raised"] = raised;
            var liveFrame = new SolidColorBrush(Colors.MidnightBlue);
            view.Resources["Frame"] = liveFrame;
            Click(view, "PasteThemeJson");
            var raw = Find<TextBox>(view, "CustomThemeJson");
            var save = Find<Button>(view, "SaveCustomTheme");
            Assert.False(NativeThemePreferences.Parse(raw.Text).KeepLowContrast);
            Assert.False(save.IsEnabled);
            Click(view, "ThemeOverrideReadability");
            Assert.False(save.IsEnabled);
            Assert.Equal(1, confirmations);

            var sample = Find<NativeThemeSample>(view, "ThemeDraftPreview");
            var compare = Find<ToggleButton>(view, "ThemeCompareActive");
            var band = Find<Border>(sample, "ThemePreviewRole:Header");
            var sidebar = Find<Border>(sample, "ThemePreviewRole:Sidebar");
            var canvas = Find<Border>(sample, "ThemePreviewRole:Background");
            Arrange(view, 1212);
            Assert.Equal(Colors.White, Assert.IsType<SolidColorBrush>(sample.Background).Color);
            Assert.True(Bounds(band, sample).Bottom <= Bounds(sidebar, sample).Top);
            Assert.True(Bounds(sidebar, sample).Left > Bounds(band, sample).Left);
            // Independently rounded adjacent borders may share a single physical pixel.
            double pixel = 1 / VisualTreeHelper.GetDpi(sample).DpiScaleX;
            Assert.InRange(Bounds(canvas, sample).Left - Bounds(sidebar, sample).Right, -pixel - 1e-6, pixel + 1e-6);
            Assert.True(sidebar.ClipToBounds && canvas.ClipToBounds);
            Assert.Equal(new Thickness(1, 1, 0, 0), sidebar.BorderThickness);
            Assert.Equal(sidebar.BorderThickness, canvas.BorderThickness);
            compare.IsChecked = true;
            Assert.Same(liveFrame, sample.Background);
            compare.IsChecked = false;
            Assert.Equal(Colors.White, Assert.IsType<SolidColorBrush>(sample.Background).Color);

            Click(view, "ThemeRepairReadability");
            Assert.True(save.IsEnabled);
            Assert.Empty(NativeThemePreferences.Parse(raw.Text).ReadabilityIssues());
            Assert.Equal("Dark", settings.Theme);
            Click(view, "ThemeUndoReadabilityFix");
            Assert.False(save.IsEnabled);
            Assert.Equal(SavedThemes.Encode(original), raw.Text);

            consent = true;
            Click(view, "ThemeOverrideReadability");
            Assert.True(save.IsEnabled);
            Click(view, "SaveCustomTheme");
            Assert.Equal("Custom", settings.Theme);
            Assert.True(ThemeResources.ReadSaved(settings.CustomThemeJson)!.KeepLowContrast);

            var customCard = Find<NativeCustomThemeCard>(view, "CustomThemeDropArea");
            var disclosure = Find<ToggleButton>(view, "SavedCustomThemes");
            disclosure.IsChecked = true;
            Arrange(view, 1212);
            Assert.Contains(Walk(view), item => item is Border card && ReferenceEquals(raised, card.Background)
                && card.Child is FrameworkElement content && Walk(content).Contains(customCard));
            var details = Find<Border>(view, "SavedThemeDetails");
            Assert.InRange(details.ActualWidth, customCard.ActualWidth - 1, customCard.ActualWidth + 1);
            Assert.DoesNotContain(Walk(details), item => System.Windows.Automation.AutomationProperties
                .GetAutomationId(item).StartsWith("SavedPreset", StringComparison.Ordinal));
        }
        finally { (settings.Theme, settings.CustomThemeJson, settings.SavedCustomThemes) = before; }
    });

    [Fact]
    public Task Theme_card_links_and_unlinks_with_undo_and_preserves_rejected_draft_replacement() => WithSettings(settings =>
    {
        var before = (settings.Theme, settings.CustomThemeJson, settings.SavedCustomThemes);
        try
        {
            settings.Theme = "Dark";
            settings.CustomThemeJson = null;
            settings.SavedCustomThemes = [];
            var initial = new ThemeDocument("Link fixture", ThemePalette.Get(ThemeChoice.Dark));
            var gradient = new ThemeGradient(55, [new(0, Colors.Black, 15), new(100, Colors.Black, 55)]).WithMidpoint(0, 35);
            var input = SavedThemes.Encode(initial.WithPaint(ThemeColor.Background, initial.Palette[ThemeColor.Background], gradient));
            bool consent = true;
            int confirms = 0;
            string? copied = null;
            var view = View();
            view.ThemeFileAccess = new NativeThemeFileAccess(text => copied = text, () => null, () => null, () => false,
                (_, _, _) => { confirms++; return Task.FromResult(consent); }, _ => Colors.Black, () => input);
            Find<RadioButton>(view, "SettingsCategory:appearance").IsChecked = true;
            Click(view, "PasteThemeJson");
            var raw = Find<TextBox>(view, "CustomThemeJson");
            var sample = Find<NativeThemeSample>(view, "ThemeDraftPreview");
            ThemeDocument Current() => NativeThemePreferences.Parse(raw.Text);
            consent = false;
            sample.Activate(ThemeColor.Sidebar, true);
            Assert.False(Current().SharedBackgroundSidebar);
            Assert.Equal(1, confirms);
            consent = true;
            sample.Activate(ThemeColor.Sidebar, true);
            var linked = Current();
            Assert.True(linked.SharedBackgroundSidebar && linked.SharedPaintsMatch());
            Assert.Contains("\"version\": 4", raw.Text);
            Assert.Equal(new[] { ThemeColor.Background, ThemeColor.Sidebar }, sample.SelectedRoles.OrderBy(role => role));
            var canvas = Find<Border>(sample, "ThemePreviewRole:Background");
            var sidebar = Find<Border>(sample, "ThemePreviewRole:Sidebar");
            Assert.Same(Brushes.Transparent, canvas.Background);
            Assert.Same(Brushes.Transparent, sidebar.Background);
            Assert.IsType<LinearGradientBrush>(sample.Background);
            CommitThemeField(Find<TextBox>(view, "ThemeStopMidpoint"), "67");
            Assert.True(Current().SharedPaintsMatch());
            Assert.Equal(67, Current().Gradients[ThemeColor.Sidebar].MidpointAt(0));
            Click(view, "UndoThemeGradientEdit");
            Assert.Equal(35, Current().Gradients[ThemeColor.Sidebar].MidpointAt(0));
            var stops = Find<TextBox>(view, "ThemeGradientStops");
            stops.Text = "0 #171717 15\n100 #050505 55";
            Click(view, "UpdateThemeGradient");
            Assert.True(Current().SharedPaintsMatch());
            Assert.Equal(Color.FromRgb(23, 23, 23), Current().Gradients[ThemeColor.Sidebar].Stops[0].Color);
            Click(view, "ResetThemeColor");
            Assert.True(Current().SharedBackgroundSidebar && Current().SharedPaintsMatch());
            Assert.Empty(Current().Gradients);
            Click(view, "UndoThemeSolidEdit");
            Assert.Equal(35, Current().Gradients[ThemeColor.Sidebar].MidpointAt(0));
            Assert.True(Current().SharedPaintsMatch());
            sample.Activate(ThemeColor.Sidebar, true);
            Assert.False(Current().SharedBackgroundSidebar);
            Assert.True(Current().SharedPaintsMatch());
            Assert.Contains("\"version\": 3", raw.Text);
            var unlinked = raw.Text;
            raw.Text = "unapplied";
            Click(view, "CopyThemeJson");
            // Unapplied raw text must never be replaced by stale draft JSON on the clipboard.
            Assert.Null(copied);
            Assert.Equal("unapplied", raw.Text);
            Assert.Contains("unapplied raw", Find<TextBlock>(view, "ThemeFileStatus").Text);
            raw.Text = unlinked;
            Click(view, "CopyThemeJson");
            Assert.Equal(unlinked, copied);
            raw.Text = "unapplied";
            consent = false;
            input = SavedThemes.Encode(initial with { Name = "Replacement" });
            Click(view, "PasteThemeJson");
            Assert.Equal("unapplied", raw.Text);
            Click(view, "ResetThemeDraft");
            Assert.Equal("unapplied", raw.Text);
            consent = true;
            Click(view, "DiscardThemeDraft");
            Assert.Equal(gradient.Angle, Current().Gradients[ThemeColor.Background].Angle);
            Assert.False(Current().SharedBackgroundSidebar);
            Assert.Equal("Dark", settings.Theme);
            Assert.Empty(settings.SavedCustomThemes);
        }
        finally { (settings.Theme, settings.CustomThemeJson, settings.SavedCustomThemes) = before; }
    });

    [Fact]
    public Task Pending_gradient_stops_block_outputs_until_applied_or_discarded() => WithSettings(settings =>
    {
        var before=(settings.Theme,settings.CustomThemeJson,settings.SavedCustomThemes);
        var folder=System.IO.Directory.CreateTempSubdirectory("x5-theme-stops-");
        string export=System.IO.Path.Combine(folder.FullName,"export.json");
        string persisted=System.IO.Path.Combine(folder.FullName,"settings.json");
        try
        {
            settings.Theme="Dark";settings.CustomThemeJson=null;settings.SavedCustomThemes=[];
            var initial=new ThemeDocument("Stops fixture",ThemePalette.Get(ThemeChoice.Dark));
            var gradient=new ThemeGradient(45,[new(0,Colors.Black,15),new(100,Colors.Black,55)]).WithMidpoint(0,35);
            initial=initial.WithPaint(ThemeColor.Background,initial.Palette[ThemeColor.Background],gradient);
            string input=SavedThemes.Encode(initial);
            string? copied=null;int copies=0,exports=0,saves=0;bool consent=false;
            var view=View();
            view.ThemeFileAccess=new NativeThemeFileAccess(text=>{copied=text;copies++;},()=>null,
                ()=>{exports++;return export;},()=>{saves++;System.IO.File.WriteAllText(persisted,settings.ToJson());return true;},
                (_,_,_)=>Task.FromResult(consent),ReadText:()=>input);
            Find<RadioButton>(view,"SettingsCategory:appearance").IsChecked=true;
            Click(view,"PasteThemeJson");
            var raw=Find<TextBox>(view,"CustomThemeJson");
            var stops=Find<TextBox>(view,"ThemeGradientStops");
            var role=Find<System.Windows.Controls.ComboBox>(view,"ThemeColorRole");
            var status=Find<TextBlock>(view,"ThemeFileStatus");
            var original=raw.Text;
            string originalStops=stops.Text;
            Assert.Equal(input,original);
            Assert.Contains("0 #000000 15",originalStops);
            System.IO.File.WriteAllText(export,"previous destination");

            void RefusesOutput()
            {
                int previousCopies=copies,previousExports=exports;
                byte[] previousFile=System.IO.File.ReadAllBytes(export);
                Click(view,"CopyThemeJson");
                Assert.Contains("before copying",status.Text);
                Click(view,"ExportThemeJson");
                Assert.Contains("before exporting",status.Text);
                Assert.Equal(previousCopies,copies);
                Assert.Equal(previousExports,exports);
                Assert.Equal(previousFile,System.IO.File.ReadAllBytes(export));
                Assert.False(Find<Button>(view,"SaveCustomTheme").IsEnabled);
            }

            stops.Text="not a valid stop";
            RefusesOutput();
            Click(view,"UpdateThemeGradient");
            Assert.Equal("not a valid stop",stops.Text);
            Assert.Equal(original,raw.Text);
            role.SelectedItem=ThemeColor.Surface;
            RefusesOutput();
            role.SelectedItem=ThemeColor.Background;
            Assert.Equal("not a valid stop",stops.Text);
            var expansion=Find<ToggleButton>(view,"CustomThemeExpansion");
            expansion.IsChecked=false;expansion.IsChecked=true;
            Assert.Equal("not a valid stop",stops.Text);
            Click(view,"PasteThemeJson"); // reject replacement
            Assert.Equal("not a valid stop",stops.Text);
            Assert.Equal(0,saves);
            Click(view,"DiscardThemeRawStops");
            Assert.Equal(originalStops,stops.Text);
            Click(view,"CopyThemeJson");Click(view,"ExportThemeJson");
            Assert.Equal(original,copied);
            Assert.Equal(original,System.IO.File.ReadAllText(export));

            string pending="0 #101010 20\n100 #020202 60";
            stops.Text=pending;
            RefusesOutput();
            Click(view,"UpdateThemeGradient");
            var applied=NativeThemePreferences.Parse(raw.Text);
            Assert.Equal(35,applied.Gradients[ThemeColor.Background].MidpointAt(0));
            Assert.Equal(20,applied.Gradients[ThemeColor.Background].Stops[0].Opacity);
            Assert.Equal(Color.FromRgb(16,16,16),applied.Gradients[ThemeColor.Background].Stops[0].Color);
            Assert.True(Find<Button>(view,"SaveCustomTheme").IsEnabled);
            Click(view,"CopyThemeJson");Click(view,"ExportThemeJson");
            Assert.Equal(raw.Text,copied);
            Assert.Equal(raw.Text,System.IO.File.ReadAllText(export));
            Click(view,"SaveCustomTheme");
            Assert.Equal(1,saves);
            var reloaded=AppSettings.Parse(System.IO.File.ReadAllText(persisted));
            Assert.Equal("Custom",reloaded.Theme);
            Assert.Equal(raw.Text,reloaded.CustomThemeJson);
            Assert.Contains(reloaded.SavedCustomThemes,json=>json==raw.Text);
        }
        finally
        {
            (settings.Theme,settings.CustomThemeJson,settings.SavedCustomThemes)=before;
            folder.Delete(recursive:true);
        }
    });

    [Fact]
    public Task Theme_copy_and_export_refuse_unapplied_raw_json_without_touching_clipboard_or_file() => WithSettings(settings =>
    {
        var before = (settings.Theme, settings.CustomThemeJson, settings.SavedCustomThemes);
        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "s07-theme-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(folder);
        string export = System.IO.Path.Combine(folder, "export.json");
        try
        {
            settings.Theme = "Dark";
            settings.CustomThemeJson = null;
            settings.SavedCustomThemes = [];
            string? copied = null;
            int copies = 0, exportDialogs = 0;
            var view = View();
            view.ThemeFileAccess = new NativeThemeFileAccess(text => { copied = text; copies++; },
                () => null, () => { exportDialogs++; return export; }, () => false, (_, _, _) => Task.FromResult(true));
            Find<RadioButton>(view, "SettingsCategory:appearance").IsChecked = true;
            var raw = Find<TextBox>(view, "CustomThemeJson");
            var status = Find<TextBlock>(view, "ThemeFileStatus");
            string applied = raw.Text;
            System.IO.File.WriteAllText(export, "previous destination");

            raw.Text = "{ \"version\": 2, \"unapplied\": true }";
            string typed = raw.Text;
            Click(view, "CopyThemeJson");
            Click(view, "ExportThemeJson");
            Assert.Equal(0, copies);
            Assert.Null(copied);
            Assert.Equal(0, exportDialogs);
            Assert.Equal("previous destination", System.IO.File.ReadAllText(export));
            Assert.Empty(System.IO.Directory.GetFiles(folder, "*.tmp"));
            Assert.Equal(typed, raw.Text);
            Assert.Contains("Load or discard unapplied raw edits before exporting", status.Text);
            Click(view, "CopyThemeJson");
            Assert.Contains("before copying", status.Text);

            // Discarding restores the previous draft; only then do outputs reflect it.
            Click(view, "DiscardThemeRaw");
            Assert.Equal(applied, raw.Text);
            Click(view, "CopyThemeJson");
            Assert.Equal(applied, copied);
            Click(view, "ExportThemeJson");
            Assert.Equal(1, exportDialogs);
            Assert.Equal(applied, System.IO.File.ReadAllText(export));

            // Loading valid raw JSON makes the loaded document the exported one.
            var loaded = SavedThemes.Encode(new ThemeDocument("Loaded raw", ThemePalette.Get(ThemeChoice.Dark)));
            raw.Text = loaded;
            Click(view, "CopyThemeJson");
            Assert.Equal(applied, copied);
            Click(view, "PreviewThemeJson");
            Click(view, "CopyThemeJson");
            Assert.Equal(loaded, copied);
        }
        finally
        {
            (settings.Theme, settings.CustomThemeJson, settings.SavedCustomThemes) = before;
            try { System.IO.Directory.Delete(folder, true); } catch (System.IO.IOException) { }
        }
    });
}
