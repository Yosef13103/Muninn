using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Muninn.NativeUi;
using Muninn.Recording;
using Muninn.Recording.Companion;
using Muninn.Themes;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;

namespace Muninn.Tests;

[Collection("Exclusive routing settings file")]
public sealed class NativeDiscordSettingsFinishTests
{
    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var descendant in Walk(child)) yield return descendant;
    }

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject =>
        Walk(root).OfType<T>().Single(e => AutomationProperties.GetAutomationId(e) == id);
    private static void Click(DependencyObject root, string id) =>
        Find<Button>(root, id).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    private static void Toggle(DependencyObject root, string id, bool value) =>
        Find<ToggleButton>(root, id).IsChecked = value;
    private static void Select(DependencyObject root, string id, int index) =>
        Find<ComboBox>(root, id).SelectedIndex = index;
    private static string Result(DependencyObject root) => Find<TextBlock>(root, "DiscordConfigurationStatus").Text;
    private static AppSettings Load() =>
        AppSettings.Load(AppSettings.FilePath);

    private static Task Sta(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); done.SetResult(); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public void Combined_configuration_validates_exact_values_saves_once_and_rolls_back_every_field()
    {
        var settings = new AppSettings();
        var before = DiscordConfiguration.FromSettings(settings);
        var request = new DiscordConfiguration(true, DiscordCaptureMode.WhileOpen, "DiscordCanary", true,
            new(false, true, 67, "16:9", "CustomImage", Path.Combine(Path.GetTempPath(), "missing-fixture.png")));
        int calls = 0;
        Assert.False(Recorder.TryUpdateDiscordConfiguration(settings, request, s =>
        {
            calls++;
            Assert.Equal(request, DiscordConfiguration.FromSettings(s));
            return false;
        }));
        Assert.Equal(before, DiscordConfiguration.FromSettings(settings));
        Assert.Throws<IOException>(() => Recorder.TryUpdateDiscordConfiguration(settings, request, _ => throw new IOException()));
        Assert.Equal(before, DiscordConfiguration.FromSettings(settings));
        foreach (var invalid in new[] {
            request with { Edition = "DiscordDevelopment" },
            request with { Edition = "" },
            request with { Mode = (DiscordCaptureMode)999 },
            request with { Composition = request.Composition with { DiscordMainWindowWidthPercent = 59 } },
            request with { Composition = request.Composition with { DiscordMaxLayoutAspectRatio = "32:9" } },
            request with { Composition = request.Composition with { DiscordPlaceholderMode = "Video" } },
            request with { Composition = request.Composition with { DiscordPlaceholderImagePath = "https://example.invalid/private.png" } }
        })
        {
            Assert.False(Recorder.TryUpdateDiscordConfiguration(settings, invalid, _ => throw new InvalidOperationException("Invalid request must not save")));
            Assert.Equal(before, DiscordConfiguration.FromSettings(settings));
        }
        Assert.True(Recorder.TryUpdateDiscordConfiguration(settings, request, _ => { calls++; return true; }));
        Assert.Equal(2, calls);
        Assert.Equal(request, DiscordConfiguration.FromSettings(settings));
        Assert.True(Recorder.TryUpdateDiscordConfiguration(settings, request, _ => throw new InvalidOperationException("No-op must not save")));
        Assert.True(Recorder.TryUpdateDiscordPolicy(settings, false, DiscordCaptureMode.Disabled, "DiscordPTB", _ => true));
        Assert.Equal(request.Composition, DiscordConfiguration.FromSettings(settings).Composition);
        Assert.True(settings.DiscordCloakedMirror);

        // Migrated unsupported edition must still be safely revocable, without
        // substituting a default installation or automatically enabling anything.
        var migrated = AppSettings.Parse("""{"DiscordEdition":"DiscordDevelopment","DiscordCaptureEnabled":true}""");
        Assert.False(Recorder.TryUpdateDiscordPolicy(migrated, true, DiscordCaptureMode.Manual, "", _ => true));
        Assert.True(Recorder.TryUpdateDiscordPolicy(migrated, false, DiscordCaptureMode.Disabled, "", _ => true));
        Assert.Empty(migrated.DiscordEdition);
        Assert.False(migrated.DiscordCaptureEnabled);
    }

    [Fact]
    public void Manual_request_requires_master_opt_in_exact_edition_and_manual_policy()
    {
        var s = new AppSettings { RecordingEnabled = false, DiscordCaptureEnabled = true, DiscordCaptureMode = DiscordCaptureMode.Manual };
        Assert.False(Recorder.CanRequestManualDiscord(s));
        s.RecordingEnabled = true;
        Assert.True(Recorder.CanRequestManualDiscord(s));
        foreach (var mode in new[] { DiscordCaptureMode.DuringCalls, DiscordCaptureMode.WhileOpen, DiscordCaptureMode.Disabled, (DiscordCaptureMode)999 })
        {
            s.DiscordCaptureMode = mode;
            Assert.False(Recorder.CanRequestManualDiscord(s));
        }
        s.DiscordCaptureMode = DiscordCaptureMode.Manual;
        s.DiscordEdition = "DiscordDevelopment";
        Assert.False(Recorder.CanRequestManualDiscord(s));
        s.DiscordEdition = "DiscordPTB";
        s.DiscordCaptureEnabled = false;
        Assert.False(Recorder.CanRequestManualDiscord(s));
        s.DiscordCaptureEnabled = true;
        Assert.True(Recorder.CanRequestManualDiscord(s));
    }

    [Fact]
    public async Task Popup_controls_commit_real_preferences_and_use_actual_layout_planner_and_image_decoder()
    {
        await Sta(() =>
        {
            Assert.True(AppSettings.SaveDisabled);
            Assert.False(NativeWindow.LiveRecorderAllowed);
            string path = Path.GetFullPath(AppSettings.FilePath);
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), path, StringComparison.OrdinalIgnoreCase);
            byte[]? old = File.Exists(path) ? File.ReadAllBytes(path) : null;
            var fixture = Directory.CreateTempSubdirectory("discord-finish-");
            string pngPath = Path.Combine(fixture.FullName, "placeholder.png");
            var pixels = Enumerable.Repeat((byte)123, 4 * 32 * 16).ToArray();
            var bitmap = BitmapSource.Create(32, 16, 96, 96, PixelFormats.Bgra32, null, pixels, 32 * 4);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(pngPath)) png.Save(file);
            var settings = new AppSettings { RecordingEnabled = false };
            bool manual = false;
            int writes = 0, decoded = 0, requests = 0;
            string? selected = pngPath;
            var root = NativeDiscordSettings.Create(settings,
                (expected, requested) => Task.FromResult(
                    Recorder.TryUpdateDiscordConfiguration(settings, expected, requested, next => { writes++; return next.TrySave(); })),
                requested => { requests++; manual = requested; return Task.FromResult(true); },
                () => (manual ? "Fixture manual request active" : "Fixture status", manual),
                () => selected,
                source => { decoded++; return DiscordPlaceholderImage.TryLoad(source); }, 19045);
            try
            {
                Assert.Equal(0, writes + decoded + requests);
                Assert.False(Find<Button>(root, "ApplyDiscordPolicy").IsEnabled);
                Assert.False(Find<Button>(root, "ManualDiscordCapture").IsEnabled);
                var canvas = Find<Canvas>(root, "DiscordLayoutCanvas");
                Assert.Equal(2, canvas.Children.OfType<Border>().Count());
                Select(root, "DiscordLayoutScenario", 2);
                Assert.Equal(4, canvas.Children.OfType<Border>().Count());
                Select(root, "DiscordLayoutScenario", 3);
                Assert.Equal(4, canvas.Children.OfType<Border>().Count());
                Assert.Equal(1920, canvas.Width);
                Select(root, "DiscordLayoutScenario", 1);
                Toggle(root, "DiscordIncludeMainWindow", false);
                Assert.Single(canvas.Children.OfType<Border>());
                Toggle(root, "DiscordIncludePopouts", false);
                Assert.Empty(canvas.Children.OfType<Border>());
                Toggle(root, "DiscordIncludePopouts", true);
                Toggle(root, "DiscordIncludeMainWindow", true);
                Toggle(root, "DiscordCaptureEnabled", true);
                Select(root, "DiscordEdition", 2);
                Select(root, "DiscordCaptureMode", 2);
                Select(root, "DiscordMaxLayoutAspectRatio", 0);
                Find<Slider>(root, "DiscordMainWindowWidthPercent").Value = 68;
                Select(root, "DiscordPlaceholderMode", 1);
                Click(root, "DiscordChooseImage");
                Assert.Equal(1, decoded);
                Assert.Contains("placeholder.png", Find<TextBlock>(root, "DiscordPlaceholderImageStatus").Text);
                Toggle(root, "DiscordCloakedMirror", true);
                Assert.False(settings.DiscordCaptureEnabled);
                Assert.Equal(0, writes);
                AppSettings.SaveDisabled = false;
                Click(root, "ApplyDiscordPolicy");
                Assert.Contains("saved", Result(root));
                Assert.Equal(1, writes);
                var saved = DiscordConfiguration.FromSettings(Load());
                Assert.Equal(DiscordConfiguration.FromSettings(settings), saved);
                Assert.True(saved.Enabled && saved.CloakedMirror);
                Assert.Equal("DiscordCanary", saved.Edition);
                Assert.Equal(DiscordCaptureMode.Manual, saved.Mode);
                Assert.Equal(68, saved.Composition.MainWidth);
                Assert.False(saved.Composition.AllowWide);
                Assert.Equal(pngPath, saved.Composition.DiscordPlaceholderImagePath);
                Assert.False(Find<Button>(root, "ManualDiscordCapture").IsEnabled);
                byte[] bytes = File.ReadAllBytes(path);

                // Simulated actual master eligibility, not a live capture action.
                settings.RecordingEnabled = true;
                Select(root, "DiscordLayoutScenario", 0);
                Assert.True(Find<Button>(root, "ManualDiscordCapture").IsEnabled);
                Click(root, "ManualDiscordCapture");
                Assert.True(manual);
                Assert.Equal("Stop Discord capture", Find<Button>(root, "ManualDiscordCapture").Content);
                Click(root, "ManualDiscordCapture");
                Assert.False(manual);
                Assert.Equal(2, requests);
                settings.RecordingEnabled = false;

                Select(root, "DiscordCaptureMode", 1);
                Toggle(root, "DiscordIncludeMainWindow", false);
                Click(root, "DiscordRemoveImage");
                using (var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Click(root, "ApplyDiscordPolicy");
                    Assert.Contains("Could not confirm", Result(root));
                }
                Assert.Equal(2, writes);
                Assert.Equal(saved, DiscordConfiguration.FromSettings(settings));
                Assert.Equal(bytes, File.ReadAllBytes(path));
                Assert.Equal(2, Find<ComboBox>(root, "DiscordCaptureMode").SelectedIndex);
                Assert.True(Find<ToggleButton>(root, "DiscordIncludeMainWindow").IsChecked);
                Click(root, "DiscordPreviewImage");
                Assert.Equal(2, decoded);
                selected = Path.Combine(fixture.FullName, "missing.png");
                Click(root, "DiscordChooseImage");
                Assert.Equal(3, decoded);
                Assert.Contains("previous selection retained", Result(root));
                Assert.Equal(saved, DiscordConfiguration.FromSettings(settings));

                // Stale popup must not undo a newer disable.
                Select(root, "DiscordEdition", 1);
                settings.DiscordCaptureEnabled = false;
                Click(root, "ApplyDiscordPolicy");
                Assert.Contains("Could not confirm", Result(root));
                Assert.Equal(2, writes);
                Assert.False(settings.DiscordCaptureEnabled);
                Assert.False(Find<ToggleButton>(root, "DiscordCaptureEnabled").IsChecked);
                Assert.Equal(2, Find<ComboBox>(root, "DiscordEdition").SelectedIndex);
                // Every supported policy is represented by actual saved controls.
                foreach (int mode in new[] { 0, 1, 3, 2 })
                {
                    Select(root, "DiscordCaptureMode", mode);
                    Click(root, "ApplyDiscordPolicy");
                    Assert.Equal(new[] { DiscordCaptureMode.DuringCalls, DiscordCaptureMode.WhileOpen, DiscordCaptureMode.Manual, DiscordCaptureMode.Disabled }[mode],
                        Load().DiscordCaptureMode);
                }
                Assert.Equal(6, writes);
            }
            finally
            {
                AppSettings.SaveDisabled = true;
                if (old == null) { if (File.Exists(path)) File.Delete(path); }
                else File.WriteAllBytes(path, old);
                fixture.Delete(recursive: true);
            }
        });
    }

    [Theory]
    [InlineData(19045, false)]
    [InlineData(26100, true)]
    public async Task First_enable_uses_the_mirror_by_default_on_both_windows_versions(int windowsBuild, bool supportsBorderConsent)
    {
        await Sta(() =>
        {
            var settings = new AppSettings { RecordingEnabled = false };
            DiscordConfiguration? committed = null;
            int permissionChecks = 0;
            var root = NativeDiscordSettings.Create(settings,
                (_, request) => { committed = request; return Task.FromResult(true); },
                null, null, null, null, windowsBuild,
                borderPermission: _ =>
                {
                    permissionChecks++;
                    return Task.FromResult(CaptureEngine.DiscordBorderPermission.ConsentRequired);
                });

            root.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.Equal(supportsBorderConsent ? 1 : 0, permissionChecks);
            Assert.Equal(supportsBorderConsent, Find<Button>(root, "DiscordAllowHiddenCaptureBorder").IsEnabled);
            Assert.False(Find<Button>(root, "ApplyDiscordPolicy").IsEnabled);
            Assert.True(Find<ToggleButton>(root, "DiscordCloakedMirror").IsChecked == true);
            Assert.False(Find<ToggleButton>(root, "DiscordCaptureEnabled").IsChecked == true);
            Toggle(root, "DiscordCaptureEnabled", true);
            Assert.True(Find<Button>(root, "ApplyDiscordPolicy").IsEnabled);
            Click(root, "ApplyDiscordPolicy");
            Assert.NotNull(committed);
            Assert.True(committed.Enabled && committed.CloakedMirror);
        });
    }

    [Fact]
    public async Task Protected_popup_preview_does_not_mutate_settings_or_open_devices_or_assets()
    {
        await Sta(() =>
        {
            Assert.True(AppSettings.SaveDisabled);
            Assert.False(NativeWindow.LiveRecorderAllowed);
            var settings = new AppSettings { DiscordCaptureEnabled = true, DiscordCaptureMode = DiscordCaptureMode.Manual,
                DiscordPlaceholderMode = "CustomImage", DiscordPlaceholderImagePath = Path.Combine(Path.GetTempPath(), "unopened-fixture.png") };
            var before = DiscordConfiguration.FromSettings(settings);
            string? evidence = Environment.GetEnvironmentVariable("MUNINN_DISCORD_FINISH_EVIDENCE");
            foreach (string theme in new[] { "Dark", "Light", "Onyx", "Custom" })
            {
                var root = NativeDiscordSettings.Create(settings, null, null, null, null, null, 19045);
                root.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Muninn;component/NativeUi/Design.xaml", UriKind.Relative) });
                root.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Muninn;component/NativeUi/SettingsControls.xaml", UriKind.Relative) });
                var document = new ThemeDocument(theme, ThemePalette.Get(theme == "Custom" ? ThemeChoice.Slate : ThemeResources.ThemeChoiceFrom(theme)));
                var legacy = new ResourceDictionary();
                new ThemeResources().ApplyPreview(legacy, document, false);
                root.Resources.MergedDictionaries.Add(legacy);
                foreach (var (key, brush) in NativeThemePreferences.BrushesFor(document)) root.Resources[key] = brush;
                root.Background = (Brush)root.Resources["Panel"];
                foreach (string id in new[] { "ApplyDiscordPolicy", "ManualDiscordCapture", "DiscordChooseImage", "DiscordPreviewImage", "DiscordRemoveImage" })
                {
                    Assert.False(Find<Button>(root, id).IsEnabled);
                    Click(root, id);
                }
                Assert.Equal(before, DiscordConfiguration.FromSettings(settings));
                Select(root, "DiscordLayoutScenario", 2);
                Assert.Equal(4, Find<Canvas>(root, "DiscordLayoutCanvas").Children.OfType<Border>().Count());
                foreach (int width in new[] { 690, 430 })
                {
                    root.Measure(new Size(width, double.PositiveInfinity));
                    int height = (int)Math.Ceiling(root.DesiredSize.Height);
                    root.Arrange(new Rect(0, 0, width, height)); root.UpdateLayout();
                    Assert.True(height > 500 && height < 2600);
                    foreach (var button in Walk(root).OfType<Button>().Where(b => b.Visibility == Visibility.Visible && b.ActualWidth > 0))
                    {
                        var bounds = button.TransformToAncestor(root).TransformBounds(new Rect(button.RenderSize));
                        Assert.True(bounds.Left >= -1 && bounds.Right <= width + 1);
                    }
                    if (evidence != null)
                    {
                        var rendered = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                        rendered.Render(root);
                        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(rendered));
                        using var output = File.Create(Path.Combine(evidence, $"{theme}-{width}.png"));
                        encoder.Save(output);
                    }
                }
            }
        });
    }
}
