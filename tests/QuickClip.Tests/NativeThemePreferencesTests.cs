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
            var fixture = Sample("Disk fixture").WithPaint(ThemeColor.Header, Colors.White, null);
            Assert.Contains(fixture.ReadabilityIssues(), issue =>
                issue.Surface == ThemeColor.Header && issue.Ink == ThemeColor.PrimaryText);
            Assert.Throws<InvalidDataException>(() => NativeThemePreferences.SaveAndSelect(settings, fixture, () => settings.TrySave()));
            fixture = fixture with { KeepLowContrast = true };
            Assert.True(NativeThemePreferences.SaveAndSelect(settings, fixture, () => settings.TrySave()));
            var loaded = AppSettings.Parse(File.ReadAllText(path));
            var (choice, active) = ThemeResources.ResolveSavedTheme(loaded);
            Assert.Equal(ThemeChoice.Custom, choice);
            Assert.NotNull(active);
            Assert.Equal("Disk fixture", active.Name);
            Assert.True(active.KeepLowContrast);
            Assert.Equal(Colors.White, active.ColorFor(ThemeColor.Header));
            Assert.Equal(loaded.CustomThemeJson, Assert.Single(loaded.SavedCustomThemes));
            Assert.True(NativeThemePreferences.Rename(loaded, "Disk fixture", "Renamed fixture", () => loaded.TrySave()));
            loaded = AppSettings.Parse(File.ReadAllText(path));
            Assert.True(NativeThemePreferences.Select(loaded, "Renamed fixture", () => loaded.TrySave()));
            Assert.True(ThemeResources.ReadSaved(loaded.CustomThemeJson)!.KeepLowContrast);
            Assert.True(NativeThemePreferences.Delete(loaded, "Renamed fixture", () => loaded.TrySave()));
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
    public void Header_paint_roundtrips_with_strict_validation_and_matches_native_shell_roles()
    {
        var legacy = Sample("Legacy");
        var depth = new ThemeGradient(35, [new(0, Colors.Black, 25), new(100, Colors.Black, 75)]).WithMidpoint(0, 36);
        var sidebar = legacy.WithPaint(ThemeColor.Sidebar, Colors.Purple, depth);
        var document = sidebar.WithPaint(ThemeColor.Header, Colors.Navy, null);
        var encoded = SavedThemes.Encode(document);
        Assert.Contains("\"version\": 5", encoded);
        var restored = NativeThemePreferences.Parse(encoded);
        var brushes = NativeThemePreferences.BrushesFor(restored);
        Assert.Equal(Colors.Navy, Assert.IsType<SolidColorBrush>(brushes["Frame"]).Color);
        Assert.Equal(restored.Palette[ThemeColor.Background], Assert.IsType<SolidColorBrush>(brushes["WorkspaceCanvas"]).Color);
        Assert.IsType<LinearGradientBrush>(brushes["WorkspaceSidebar"]);
        Assert.Equal(encoded, SavedThemes.Encode(restored));
        Assert.Throws<InvalidDataException>(() => NativeThemePreferences.Parse(encoded.Replace("Independent", "Unknown")));
        Assert.Throws<InvalidDataException>(() => NativeThemePreferences.Parse(encoded.Replace("\"color\":", "\"unknown\":")));
        Assert.Throws<InvalidDataException>(() => NativeThemePreferences.Parse(encoded.Replace("\"keepLowContrast\": false", "\"keepLowContrast\": 0")));

        var linkedToSidebar = NativeThemePreferences.Parse(SavedThemes.Encode(restored with { HeaderPaint = ThemeHeaderPaint.Sidebar }));
        brushes = NativeThemePreferences.BrushesFor(linkedToSidebar);
        Assert.Equal(ThemeColor.Sidebar, linkedToSidebar.HeaderSource);
        Assert.Equal(36, linkedToSidebar.Gradients[linkedToSidebar.HeaderSource].MidpointAt(0));
        Assert.IsType<LinearGradientBrush>(brushes["Frame"]);
        var linkedToBackground = linkedToSidebar with { HeaderPaint = ThemeHeaderPaint.Background };
        Assert.Equal(linkedToBackground.Palette[ThemeColor.Background],
            Assert.IsType<SolidColorBrush>(NativeThemePreferences.BrushesFor(linkedToBackground)["Frame"]).Color);

        var original = NativeThemePreferences.Parse(SavedThemes.Encode(legacy));
        Assert.Equal(ThemeHeaderPaint.Legacy, original.HeaderPaint);
        var legacyBrushes = NativeThemePreferences.BrushesFor(original);
        Assert.Same(legacyBrushes["Panel"], legacyBrushes["WorkspaceCanvas"]);
        var linked = (restored with { SharedBackgroundSidebar = true }).WithPaint(ThemeColor.Background, Colors.Black, depth);
        var shared = NativeThemePreferences.BrushesFor(linked);
        Assert.IsType<LinearGradientBrush>(shared["WorkspaceSharedPaint"]);
        Assert.Same(Brushes.Transparent, shared["WorkspaceCanvas"]);
        Assert.Same(Brushes.Transparent, shared["WorkspaceSidebar"]);
        Assert.Equal(Colors.Navy, Assert.IsType<SolidColorBrush>(shared["Frame"]).Color);
    }

    [Fact]
    public void Readability_repair_keeps_compatible_pink_and_repairs_conflicting_gradient_ranges()
    {
        var original = Sample("Theme").WithPaint(ThemeColor.Background, Color.FromRgb(108, 41, 97), null)
            .WithPaint(ThemeColor.PrimaryText, Color.FromRgb(108, 41, 97), null);
        var repaired = ThemeReadability.Repair(original);
        Assert.Empty(repaired.ReadabilityIssues());
        Assert.Equal(original.Palette[ThemeColor.Background], repaired.Palette[ThemeColor.Background]);
        Assert.False(repaired.KeepLowContrast);

        var gradient = new ThemeGradient(22, [new(0, Colors.Black, 100), new(100, Colors.White, 100)]).WithMidpoint(0, 68);
        var conflict = original.WithPaint(ThemeColor.Background, Colors.Black, gradient) with { SharedBackgroundSidebar = true };
        conflict = conflict.WithPaint(ThemeColor.Background, Colors.Black, gradient);
        var fixedConflict = ThemeReadability.Repair(conflict);
        Assert.Empty(fixedConflict.ReadabilityIssues());
        Assert.True(fixedConflict.SharedPaintsMatch());
        var fixedGradient = fixedConflict.Gradients[ThemeColor.Background];
        Assert.Equal(gradient.Angle, fixedGradient.Angle);
        Assert.Equal(68, fixedGradient.MidpointAt(0));
        Assert.Equal(gradient.Stops.Select(stop => (stop.Position, stop.Opacity)),
            fixedGradient.Stops.Select(stop => (stop.Position, stop.Opacity)));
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
    public void Prompt_exposes_current_authoring_schema_with_readable_serializer_template()
    {
        string prompt = NativeThemePreferences.BuildGenerationPrompt("  Warm sunrise  ");
        Assert.StartsWith("Requested aesthetic:\nWarm sunrise\n\n", prompt);
        Assert.StartsWith("Requested aesthetic:\n[Describe your desired theme here]\n\n", NativeThemePreferences.BuildGenerationPrompt(" "));
        int brace = prompt.IndexOf('{');
        Assert.True(brace > prompt.IndexOf("keepLowContrast must be false", StringComparison.Ordinal), "prose must not contain braces");
        Assert.EndsWith("}", prompt);
        string template = prompt[brace..];
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(template) < ThemeDocument.MaxBytes);
        // Indented (readable) serializer output, not a single minified line.
        Assert.True(template.Split('\n').Length > 40);
        Assert.Contains("  \"colors\": {", template);

        using (var json = System.Text.Json.JsonDocument.Parse(template))
        {
            var root = json.RootElement;
            Assert.Equal(["version", "name", "colors", "gradients", "sharedBackgroundSidebar", "header", "keepLowContrast"],
                root.EnumerateObject().Select(p => p.Name));
            Assert.Equal(ThemeDocument.AuthoringVersion, root.GetProperty("version").GetInt32());
            Assert.Equal(ThemePalette.Colors.Select(c => c.ToString()), root.GetProperty("colors").EnumerateObject().Select(p => p.Name));
            Assert.False(root.GetProperty("keepLowContrast").GetBoolean());
            Assert.False(root.GetProperty("sharedBackgroundSidebar").GetBoolean());
            Assert.Equal("Background", root.GetProperty("header").GetProperty("paint").GetString());
            Assert.Equal(["paint", "color"], root.GetProperty("header").EnumerateObject().Select(p => p.Name));
            var background = root.GetProperty("gradients").GetProperty("Background");
            Assert.Equal(["angle", "stops", "midpoints"], background.EnumerateObject().Select(p => p.Name));
            Assert.Equal(60, background.GetProperty("midpoints")[0].GetInt32());
        }

        var document = NativeThemePreferences.Parse(template);
        Assert.Equal(ThemeHeaderPaint.Background, document.HeaderPaint);
        Assert.False(document.KeepLowContrast);
        Assert.True(document.CanApply);
        Assert.Empty(document.ReadabilityIssues());
        Assert.Equal(template, SavedThemes.Encode(document));

        foreach (string expected in new[] { "downloadable UTF-8 .json file", "fenced json code block", "unknown or duplicate keys",
            "Never request or rely on a low-contrast override", "sharedBackgroundSidebar links Background and Sidebar",
            "Legacy, Independent, Background, Sidebar", "midpoints has exactly one integer 1 to 99", "2 to 6 stops",
            $"maximum {ThemeDocument.MaxBytes} bytes", $"maximum JSON depth {ThemeDocument.MaxJsonDepth}",
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{ThemePalette.TextContrastMinimum}:1"),
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{ThemePalette.SignalContrastMinimum}:1") })
            Assert.Contains(expected, prompt);
        Assert.Equal(NativeThemePreferences.GenerationPrompt, NativeThemePreferences.BuildGenerationPrompt(""));
        Assert.Equal(prompt[prompt.IndexOf('{')..], NativeThemePreferences.GenerationPrompt[NativeThemePreferences.GenerationPrompt.IndexOf('{')..]);
    }

    [Fact]
    public void Template_schema_is_strict_and_all_prior_versions_remain_readable()
    {
        string prompt = NativeThemePreferences.GenerationPrompt;
        string template = prompt[prompt.IndexOf('{')..];
        foreach (string bad in new[]
        {
            template.Replace("\"version\": 5", "\"version\": 5, \"version\": 5"),
            template.Replace("\"version\": 5", "\"version\": 5, \"extra\": 1"),
            template.Replace("\"paint\": \"Background\"", "\"paint\": \"background\""),
            template.Replace("\"paint\": \"Background\"", "\"paint\": \"Background\", \"paint\": \"Sidebar\""),
            template.Replace("\"midpoints\": [", "\"midpoints\": [1, "),
            template.Replace("\"keepLowContrast\": false", "\"keepLowContrast\": \"no\""),
            template.Replace("\"version\": 5", "\"version\": 6"),
            template.Replace("\"gradients\": {", "\"gradients\": {\"Bogus\": {\"angle\": 0, \"stops\": [], \"midpoints\": []}, "),
            template.Replace("\"sharedBackgroundSidebar\": false", "\"sharedBackgroundSidebar\": true"),
            template[..^1] + new string(' ', ThemeDocument.MaxBytes) + "}",
        })
            Assert.Throws<InvalidDataException>(() => NativeThemePreferences.Parse(bad));
    }

    [Fact]
    public void Low_contrast_template_parses_but_cannot_apply_and_legacy_versions_roundtrip()
    {
        string prompt = NativeThemePreferences.GenerationPrompt;
        var template = NativeThemePreferences.Parse(prompt[prompt.IndexOf('{')..]);
        var palette = template.Palette.ToDictionary(p => p.Key, p => p.Value);
        palette[ThemeColor.PrimaryText] = palette[ThemeColor.Background];
        var unreadable = NativeThemePreferences.Parse(SavedThemes.Encode(template with { Palette = palette }));
        Assert.False(unreadable.KeepLowContrast);
        Assert.False(unreadable.CanApply);
        Assert.NotEmpty(unreadable.ReadabilityIssues());

        var dark = ThemePalette.Get(ThemeChoice.Dark);
        var plain = Sample("Plain");
        var gradient = new ThemeGradient(30, [new(0, dark[ThemeColor.Background], 100), new(100, Colors.Black, 25)]);
        var cases = new (int Version, ThemeDocument Document)[]
        {
            (2, plain),
            (2, plain.WithPaint(ThemeColor.Background, dark[ThemeColor.Background], gradient)),
            (3, plain.WithPaint(ThemeColor.Background, dark[ThemeColor.Background], gradient.WithMidpoint(0, 70))),
            (4, (plain with { SharedBackgroundSidebar = true }).WithPaint(ThemeColor.Background, dark[ThemeColor.Background], gradient)),
            (5, plain with { HeaderPaint = ThemeHeaderPaint.Independent, HeaderColor = Color.FromRgb(1, 2, 3) }),
            (5, plain with { KeepLowContrast = true }),
        };
        foreach (var (version, document) in cases)
        {
            string encoded = SavedThemes.Encode(document);
            Assert.Contains($"\"version\": {version}", encoded);
            var parsed = NativeThemePreferences.Parse(encoded);
            Assert.Equal(encoded, SavedThemes.Encode(parsed));
            Assert.Equal(document.KeepLowContrast, parsed.KeepLowContrast);
            Assert.Equal(document.SharedBackgroundSidebar, parsed.SharedBackgroundSidebar);
            Assert.Equal(document.HeaderPaint, parsed.HeaderPaint);
        }

        var v1 = System.Text.Json.Nodes.JsonNode.Parse(SavedThemes.Encode(plain))!.AsObject();
        v1["version"] = 1;
        v1.Remove("gradients");
        var legacy = NativeThemePreferences.Parse(v1.ToJsonString());
        Assert.Empty(legacy.Gradients);
        Assert.Equal(ThemeHeaderPaint.Legacy, legacy.HeaderPaint);
        Assert.Contains("\"version\": 2", SavedThemes.Encode(legacy));
    }

    [Fact]
    public void Explicit_recovery_preserves_valid_values_and_refuses_ambiguous_or_invalid_themes()
    {
        var document = Sample("Literal &#x20; & quote \" and slash \\");
        var raw = SavedThemes.Encode(document);
        string unescapedEntity = raw.Replace("\\u0026", "&");
        Assert.Equal(raw, SavedThemes.Encode(NativeThemePreferences.RecoverDraft(unescapedEntity, out bool recovered)));
        Assert.False(recovered);
        string damaged = string.Join("\\\r\n", unescapedEntity.Split('\n').Select(line =>
            line.StartsWith("  ", StringComparison.Ordinal) ? "&#x20;&#x20;" + line[2..] : line));
        foreach (string transport in new[] { damaged, "```json\n" + raw + "\n```",
            System.Text.Json.JsonSerializer.Serialize(raw), System.Net.WebUtility.HtmlEncode(raw) })
        {
            Assert.Equal(raw, SavedThemes.Encode(NativeThemePreferences.RecoverDraft(transport, out recovered)));
            Assert.True(recovered);
        }
        Assert.Throws<InvalidDataException>(() => NativeThemePreferences.Parse(damaged));
        foreach (string invalid in new[] { "Explanation:\n" + raw, raw + "\n" + raw,
            raw.Replace("\"version\": 2", "\"version\": 99"),
            raw.Replace("#181A1F", "#bad"),
            raw.Replace("\"gradients\": {}", "\"gradients\": {\"Background\":{\"angle\":360,\"stops\":[]}}"),
            raw.Replace("\"gradients\": {}", "\"gradients\": null"),
            raw.Replace("\"version\": 2", "\"version\": 2, \"version\": 2"),
            raw.Replace("\"version\": 2", "\"version\": 2, // comment"),
            raw.Replace("\"version\": 2", "\"version\": 2, \"extra\": 3") })
            Assert.Throws<InvalidDataException>(() => NativeThemePreferences.RecoverDraft(invalid, out _));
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
                Control<System.Windows.Controls.Primitives.ToggleButton>("CustomThemeExpansion").IsChecked = true;
                Control<System.Windows.Controls.Expander>("ThemeAdvancedJson").IsExpanded = true;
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
                Control<System.Windows.Controls.Primitives.ToggleButton>("SavedCustomThemes").IsChecked = true;
                Click("SelectSavedTheme");
                Assert.Equal("Custom", settings.Theme);
                Assert.True(window.Resources.Contains("Accent"));
                var basis = Sample("Linked workspace");
                var gradient = new ThemeGradient(35, [new(0, Colors.Black, 0), new(100, Colors.Black, 60)]).WithMidpoint(0, 65);
                var linked = (basis with { SharedBackgroundSidebar = true })
                    .WithPaint(ThemeColor.Background, basis.Palette[ThemeColor.Background], gradient);
                box.Text = SavedThemes.Encode(linked);
                Click("PreviewThemeJson");
                Click("SaveCustomTheme");
                Assert.True(ThemeResources.ReadSaved(settings.CustomThemeJson)!.SharedBackgroundSidebar);
                var root = (System.Windows.Controls.Grid)window.FindName("Root");
                var body = (System.Windows.Controls.Grid)window.FindName("Body");
                var sidebar = (System.Windows.Controls.Border)window.FindName("Sidebar");
                var content = (System.Windows.Controls.Border)window.FindName("ContentPanel");
                Assert.Same(window.Resources["Frame"], Assert.IsType<LinearGradientBrush>(root.Background));
                Assert.Same(Brushes.Transparent, sidebar.Background);
                Assert.Same(Brushes.Transparent, content.Background);
                Assert.Null(body.Background);
                Assert.Same(root, System.Windows.Media.VisualTreeHelper.GetParent(body));
                Assert.Same(body, System.Windows.Media.VisualTreeHelper.GetParent(sidebar));
                Assert.Same(body, System.Windows.Media.VisualTreeHelper.GetParent(content));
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
    public void Linked_theme_v4_requires_identical_paints_and_preserves_legacy_output()
    {
        var basis = Sample("Linked codec");
        var gradient = new ThemeGradient(35, [new(0, Colors.Black, 0), new(100, Colors.Black, 60)]).WithMidpoint(0, 65);
        var linked = (basis with { SharedBackgroundSidebar = true }).WithPaint(ThemeColor.Background, Colors.Black, gradient);
        string encoded = SavedThemes.Encode(linked);
        Assert.Contains("\"version\": 4", encoded);
        Assert.Equal(encoded, SavedThemes.Encode(NativeThemePreferences.Parse(encoded)));
        Assert.Throws<InvalidDataException>(() => NativeThemePreferences.Parse(encoded.Replace(
            "\"sharedBackgroundSidebar\": true", "\"sharedBackgroundSidebar\": false")));
        Assert.Throws<InvalidDataException>(() => NativeThemePreferences.Parse(encoded.Replace(
            "\"Sidebar\": \"#000000\"", "\"Sidebar\": \"#010101\"")));
        int other = encoded.LastIndexOf("\"angle\": 35", StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => NativeThemePreferences.Parse(encoded[..other] +
            encoded[other..].Replace("\"angle\": 35", "\"angle\": 36")));
        Assert.Contains("\"version\": 3", SavedThemes.Encode(linked with { SharedBackgroundSidebar = false }));
        Assert.Contains("\"version\": 2", SavedThemes.Encode(basis));
        var highContrast = NativeThemePreferences.BrushesFor(linked, highContrast: true);
        Assert.IsType<SolidColorBrush>(highContrast["Frame"]);
        Assert.True(Assert.IsType<SolidColorBrush>(highContrast["WorkspaceSidebar"]).Color.A == 255);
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
