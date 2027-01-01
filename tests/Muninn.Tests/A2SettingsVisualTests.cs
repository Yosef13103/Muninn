using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Muninn.NativeUi;
using Muninn.Themes;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Control = System.Windows.Controls.Control;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace Muninn.Tests;

// Lays out every category and both setup cards across themes, densities, sizes and widths. Controls must stay inside the
// page. Set A2_RENDER to a folder to also write one picture per page (settings-*.png, setup-*.png) for review by eye.
[Collection("Exclusive routing settings file")]
public sealed class A2SettingsVisualTests
{
    private const int Height = 1900;

    // These pages have their own composed layouts and tests; they are drawn here but not measured.
    private static readonly string[] Composed = ["audio", "camera", "notifications"];
    private static readonly string[] Categories =
        ["essentials", "recording", "quality", "capture", "audio", "camera", "notifications", "hotkeys", "storage", "sharing",
         "appearance", "general", "labs", "status", "diagnostics"];

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var element in Walk(child)) yield return element;
    }

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject =>
        Walk(root).OfType<T>().Single(e => AutomationProperties.GetAutomationId(e) == id);

    private static void ApplyTheme(FrameworkElement view, string theme)
    {
        foreach (string file in new[] { "Design", "EditorControls", "SettingsControls" })
            view.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/Muninn;component/NativeUi/{file}.xaml", UriKind.Relative) });
        var document = new ThemeDocument(theme, ThemePalette.Get(ThemeResources.ThemeChoiceFrom(theme)));
        var legacy = new ResourceDictionary();
        new ThemeResources().ApplyPreview(legacy, document, false);
        view.Resources.MergedDictionaries.Add(legacy);
        foreach (var (key, brush) in NativeThemePreferences.BrushesFor(document)) view.Resources[key] = brush;
    }

    private static void Arrange(FrameworkElement view, double width, double height)
    {
        for (int pass = 0; pass < 4; pass++)
        {
            view.Measure(new Size(width, height));
            view.Arrange(new Rect(0, 0, width, height));
            view.UpdateLayout();
        }
    }

    private static void Save(FrameworkElement view, string name)
    {
        string? output = Environment.GetEnvironmentVariable("A2_RENDER");
        if (string.IsNullOrEmpty(output)) return;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(output, name + ".png"));
        png.Save(file);
    }

    private static bool LaidOut(FrameworkElement element, Visual host)
    {
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0 || !host.IsAncestorOf(element)) return false;
        for (DependencyObject? node = element; node != null && node != host; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement { Visibility: not Visibility.Visible }) return false;
        return true;
    }

    private static void AssertControlsInside(FrameworkElement host, string where, bool readOnly = false)
    {
        var controls = Walk(host).OfType<Control>().Where(c => c is ButtonBase or ComboBox or TextBox).Where(c => LaidOut(c, host)).ToArray();
        if (!readOnly) Assert.NotEmpty(controls);
        foreach (var control in controls)
        {
            var bounds = control.TransformToAncestor(host).TransformBounds(new Rect(control.RenderSize));
            Assert.True(bounds.Left >= -1 && bounds.Right <= host.ActualWidth + 1,
                $"{where}: {AutomationProperties.GetAutomationId(control)} spans {bounds.Left:0}-{bounds.Right:0} of {host.ActualWidth:0}");
        }
    }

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
        return done.Task.WaitAsync(TimeSpan.FromSeconds(120));
    }

    [Theory]
    [InlineData("Dark", false, 100, 1212)]
    [InlineData("Dark", true, 100, 1212)]
    [InlineData("Dark", false, 125, 832)]
    [InlineData("Light", false, 100, 1212)]
    [InlineData("Light", true, 100, 740)]
    [InlineData("Onyx", false, 100, 1212)]
    [InlineData("Slate", false, 100, 1212)]
    public Task Every_category_fits_with_advanced_open(string theme, bool dense, int scale, int width) => Sta(() =>
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(NativeWindow.LiveRecorderAllowed);
        var settings = AppSettings.Current;
        var before = settings.NativeSettingsScale;
        try
        {
            settings.NativeSettingsScale = new(scale, scale);
            var model = new NativeSettingsModel(theme, dense, 1, "Watch", 60, [30, 60], "Separate", ["Separate"]);
            var view = new NativeSettingsView(model, _ => {}, _ => {}, _ => {}, _ => {}, _ => {}, _ => {}, () => {});
            ApplyTheme(view, theme);
            view.Background = (Brush)view.Resources["Panel"];
            foreach (string category in Categories)
            {
                var item = Find<RadioButton>(view, "SettingsCategory:" + category);
                item.IsChecked = false;
                item.IsChecked = true;
                string id = category == "quality" ? "AdvancedEncodingExpansion" : "SettingsAdvanced:" + category;
                var advanced = Walk(view).OfType<ToggleButton>().SingleOrDefault(t => AutomationProperties.GetAutomationId(t) == id);
                string name = $"settings-{theme}-{(dense ? "dense" : "default")}-{scale}-{width}-{category}";
                Arrange(view, width, Height);
                if (advanced != null)
                {
                    Save(view, name + "-closed");
                    advanced.IsChecked = true;
                    Arrange(view, width, Height);
                }
                Save(view, name);
                if (!Composed.Contains(category))
                    AssertControlsInside(Find<ScrollViewer>(view, "SettingsContentScroll"), name, readOnly: category == "status"); // Status only reports
                if (advanced != null) advanced.IsChecked = false;
            }
        }
        finally { settings.NativeSettingsScale = before; }
    });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    [InlineData("Onyx")]
    [InlineData("Slate")]
    public Task Setup_sentence_fits_the_guide_card(string theme) => Sta(() =>
    {
        // Synthetic choices, with a folder name long enough to wrap.
        var settings = new AppSettings { RecordingEnabled = false, ClipsFolder = @"X:\Fixture\Saved game clips for review" };
        foreach (bool summary in new[] { false, true })
        {
            var card = new NativeSettingsView.SetupGuideCard();
            var host = new Border { Child = card, Padding = new Thickness(20), Width = NativeTourCoach.MaxCardWidth };
            ApplyTheme(host, theme);
            host.Background = (Brush)host.Resources["Panel"];
            var stages = NativeSettingsView.NativeGuideStages;
            card.Show(settings, summary ? stages[^1] : stages[0], active: true, busy: false, summary: summary);
            host.Measure(new Size(NativeTourCoach.MaxCardWidth, double.PositiveInfinity));
            Arrange(host, NativeTourCoach.MaxCardWidth, host.DesiredSize.Height);
            Save(host, $"setup-{theme}-{(summary ? "summary" : "first")}");
            AssertControlsInside(host, theme);
            Assert.True(LaidOut(Find<TextBlock>(card, "NativeSetupSentence"), host));
            Assert.True(LaidOut(Find<Button>(card, "NativeSetupNext"), host));
        }
    });
}
