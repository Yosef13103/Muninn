using QuickClip.NativeUi;
using QuickClip.Themes;
using System.Windows.Media;

namespace QuickClip.Tests;

[Collection("Exclusive routing settings file")]
public sealed class NativeThemePreferencesTests
{
    private static ThemeDocument Sample(string name) => new(name, ThemePalette.Get(ThemeChoice.Dark));

    [Fact]
    public void Save_select_delete_roundtrip_and_failed_save_rollback()
    {
        var settings = new AppSettings { Theme = "Dark" };
        Assert.True(NativeThemePreferences.SaveAndSelect(settings, Sample("First"), () => true));
        Assert.True(NativeThemePreferences.SaveAndSelect(settings, Sample("Second"), () => true));
        settings = AppSettings.Parse(settings.ToJson());
        Assert.Equal("Custom", settings.Theme);
        Assert.Equal("Second", ThemeResources.ReadSaved(settings.CustomThemeJson)!.Name);
        Assert.Equal(2, settings.SavedCustomThemes.Length);
        var original = settings.ToJson();
        Assert.False(NativeThemePreferences.Select(settings, "First", () => false));
        Assert.Equal(original, settings.ToJson());
        Assert.False(NativeThemePreferences.Delete(settings, "Second", () => false));
        Assert.Equal(original, settings.ToJson());
        Assert.Throws<IOException>(() => NativeThemePreferences.SaveAndSelect(settings, Sample("Third"), () => throw new IOException()));
        Assert.Equal(original, settings.ToJson());
        Assert.True(NativeThemePreferences.Select(settings, "first", () => true));
        Assert.Equal("First", ThemeResources.ReadSaved(settings.CustomThemeJson)!.Name);
        Assert.True(NativeThemePreferences.Delete(settings, "First", () => true));
        settings = AppSettings.Parse(settings.ToJson());
        Assert.Equal("Dark", settings.Theme);
        Assert.Null(settings.CustomThemeJson);
        Assert.Single(settings.SavedCustomThemes);
        Assert.Equal("Second", ThemeResources.ReadSaved(settings.SavedCustomThemes[0])!.Name);
    }

    [Fact]
    public void Theme_library_survives_real_disposable_settings_save_and_reload()
    {
        var path = AppSettings.FilePath;
        Assert.StartsWith(Path.GetTempPath(), path, StringComparison.OrdinalIgnoreCase);
        var previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
        var saveDisabled = AppSettings.SaveDisabled;
        try
        {
            AppSettings.SaveDisabled = false;
            var settings = new AppSettings { Theme = "Dark" };
            Assert.True(NativeThemePreferences.SaveAndSelect(settings, Sample("Disk fixture"), () => settings.TrySave()));
            var loaded = AppSettings.Parse(File.ReadAllText(path));
            Assert.Equal("Custom", loaded.Theme);
            Assert.Equal("Disk fixture", ThemeResources.ReadSaved(loaded.CustomThemeJson)!.Name);
            Assert.Single(loaded.SavedCustomThemes);
            Assert.True(NativeThemePreferences.Delete(loaded, "Disk fixture", () => loaded.TrySave()));
            loaded = AppSettings.Parse(File.ReadAllText(path));
            Assert.Equal("Dark", loaded.Theme);
            Assert.Empty(loaded.SavedCustomThemes);
        }
        finally
        {
            AppSettings.SaveDisabled = saveDisabled;
            if (previous != null) File.WriteAllBytes(path, previous);
            else if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Prompt_uses_actual_schema_and_import_rejects_invalid_or_unreadable_documents()
    {
        var prompt = NativeThemePreferences.GenerationPrompt;
        var document = NativeThemePreferences.Parse(prompt[prompt.IndexOf('{')..]);
        Assert.Empty(document.ReadabilityWarnings());
        Assert.Throws<InvalidDataException>(() => NativeThemePreferences.Parse(new string('é', ThemeDocument.MaxBytes)));
        Assert.Throws<InvalidDataException>(() => NativeThemePreferences.Parse("{\"version\":2}"));
        var settings = new AppSettings { Theme = "Dark" };
        var palette = document.Palette.ToDictionary(pair => pair.Key, pair => pair.Value);
        palette[ThemeColor.PrimaryText] = palette[ThemeColor.Background];
        var invalid = document with { Palette = palette };
        Assert.Throws<InvalidDataException>(() => NativeThemePreferences.SaveAndSelect(settings, invalid, () => throw new Exception("must not save")));
        Assert.Equal("Dark", settings.Theme);
    }

    [Fact]
    public async Task Headless_native_settings_validates_applies_and_switches_real_window_resources()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            NativeWindow? window = null;
            var settings = AppSettings.Current;
            var before = (settings.Theme, settings.CustomThemeJson, settings.SavedCustomThemes, settings.RecordingEnabled);
            try
            {
                Assert.True(AppSettings.SaveDisabled);
                settings.Theme = "Dark"; settings.CustomThemeJson = null; settings.SavedCustomThemes = [];
                settings.RecordingEnabled = false;
                window = new NativeWindow();
                var type = typeof(NativeWindow);
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var open = (Task)type.GetMethod("ShowNativeWorkspaceAsync", flags)!.Invoke(window, ["Settings"])!;
                Assert.True(open.IsCompletedSuccessfully);
                var workspace = (System.Windows.FrameworkElement)window.FindName("OtherWorkspace");
                IEnumerable<System.Windows.DependencyObject> Tree(System.Windows.DependencyObject node)
                {
                    yield return node;
                    foreach (var child in System.Windows.LogicalTreeHelper.GetChildren(node).OfType<System.Windows.DependencyObject>())
                        foreach (var item in Tree(child)) yield return item;
                }
                T Control<T>(string id) where T : System.Windows.DependencyObject =>
                    Tree(workspace).OfType<T>().Single(e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == id);
                void Click(string id) => Control<System.Windows.Controls.Button>(id).RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Control<System.Windows.Controls.RadioButton>("SettingsCategory:appearance").IsChecked = true;
                var box = Control<System.Windows.Controls.TextBox>("CustomThemeJson");
                box.Text = "{}";
                Click("SaveCustomTheme");
                Assert.Equal("Dark", settings.Theme);
                Assert.Empty(settings.SavedCustomThemes);
                box.Text = SavedThemes.Encode(Sample("Native fixture"));
                Click("PreviewThemeJson");
                Assert.Equal("Dark", settings.Theme);
                Click("SaveCustomTheme");
                Assert.Equal("Custom", settings.Theme);
                Assert.Single(settings.SavedCustomThemes);
                Assert.Equal("Native fixture", ThemeResources.ReadSaved(settings.CustomThemeJson)!.Name);
                Assert.Equal(Sample("Native fixture").Palette[ThemeColor.Background], Assert.IsType<SolidColorBrush>(window.Resources["Frame"]).Color);
                Assert.False(Control<System.Windows.Controls.RadioButton>("Theme:Dark").IsChecked == true);
                Control<System.Windows.Controls.RadioButton>("Theme:Light").IsChecked = true;
                Assert.Equal("Light", settings.Theme);
                Assert.Equal(Color.FromRgb(0x7C, 0x3A, 0xED), Assert.IsType<SolidColorBrush>(window.FindResource("Accent")).Color);
                Click("SelectSavedTheme");
                Assert.Equal("Custom", settings.Theme);
                Assert.True(window.Resources.Contains("Accent"));
                Assert.False(settings.RecordingEnabled);
                done.SetResult();
            }
            catch (Exception ex) { done.SetException(ex); }
            finally
            {
                (settings.Theme, settings.CustomThemeJson, settings.SavedCustomThemes, settings.RecordingEnabled) = before;
                if (window != null) typeof(NativeWindow).GetMethod("DisposeWindow", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(window, null);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(25));
    }

    [Fact]
    public void Native_palette_uses_original_colors_and_gradients_without_changing_video_background()
    {
        var theme = Sample("Gradient") with
        {
            Gradients = new Dictionary<ThemeColor, ThemeGradient>
            {
                [ThemeColor.Background] = new(45, [new(0, Colors.Black, 0), new(100, Colors.Black, 50)])
            }
        };
        Assert.Empty(theme.ReadabilityWarnings());
        var brushes = NativeThemePreferences.BrushesFor(theme);
        Assert.IsType<LinearGradientBrush>(brushes["Frame"]);
        Assert.Equal(theme.Palette[ThemeColor.PrimaryText], Assert.IsType<SolidColorBrush>(brushes["Fg1"]).Color);
        Assert.Equal(Colors.Black, Assert.IsType<SolidColorBrush>(brushes["Viewer"]).Color);
        Assert.All(brushes.Values, brush => Assert.True(brush.IsFrozen));
        Assert.IsType<SolidColorBrush>(NativeThemePreferences.BrushesFor(theme, true)["Frame"]);
    }
}
