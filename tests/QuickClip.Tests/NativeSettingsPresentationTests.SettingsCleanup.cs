using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using QuickClip.NativeUi;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using RadioButton = System.Windows.Controls.RadioButton;
using Panel = System.Windows.Controls.Panel;
using TextBox = System.Windows.Controls.TextBox;

namespace QuickClip.Tests;

public sealed partial class NativeSettingsPresentationTests
{
    [Fact]
    public Task Settings_cleanup_real_layout_at_normal_and_reduced_widths() => WithSettings(settings =>
    {
        var report = new System.Text.StringBuilder();
        foreach (int width in new[] { 1212, 832 })
        {
            var view = View();
            Find<RadioButton>(view, "SettingsCategory:audio").IsChecked = true;
            Find<TextBox>(view, "SettingsSearch").Text = "Microphone check";
            Arrange(view, width);
            var body = Find<StackPanel>(view, "SettingsMicrophoneCheck");
            var level = Find<ProgressBar>(view, "SettingsMicLevel");
            var picker = Find<ComboBox>(view, "SettingsMicDevice");
            var refresh = Find<Button>(view, "SettingsMicRefresh");
            Assert.True(VisibleLayout(body));
            Assert.True(level.ActualWidth >= body.ActualWidth - 2);
            Assert.True(Bounds(picker, body).Right <= Bounds(refresh, body).Left);
            foreach (string id in new[] { "SettingsMicTest", "SettingsMicFinish", "SettingsMicCancel" })
                Assert.False(Find<Button>(view, id).IsEnabled);
            Assert.False(picker.IsEnabled);
            Assert.False(refresh.IsEnabled);
            Assert.Contains("not admitted", Find<TextBlock>(view, "SettingsMicStatus").Text);
            Assert.Contains("Nothing is saved", AutomationProperties.GetHelpText(Find<NativeSettingsInfoButton>(view, "SettingsMicHelp")));
            Assert.Equal(0, level.Value);
            level.Value = .5;
            Arrange(view, width);
            var track = (FrameworkElement)level.Template.FindName("PART_Track", level);
            var fill = (FrameworkElement)level.Template.FindName("PART_Indicator", level);
            Assert.InRange(fill.ActualWidth / track.ActualWidth, .48, .52);
            level.Value = 0;
            Arrange(view, width);
            Render(view, $"settings-cleanup-mic-{width}", width);

            Find<TextBox>(view, "SettingsSearch").Text = "";
            Find<RadioButton>(view, "SettingsCategory:camera").IsChecked = true;
            Arrange(view, width);
            // The combined camera layout owns the panel choice. Measure the rendered
            // contract, not the implementation type (WrapPanel vs UniformGrid).
            var ratios = new (string Name, double Aspect)[]
            {
                ("16:9", 16d / 9), ("21:9", 64d / 27), ("16:10", 1.6),
                ("4:3", 4d / 3), ("9:16", 9d / 16), ("1:1", 1)
            };
            var buttons = ratios.Select(r => Find<RadioButton>(view, "CameraRatio:" + r.Name)).ToArray();
            var panel = Assert.IsAssignableFrom<Panel>(buttons[0].Parent);
            var host = Assert.IsType<Border>(panel.Parent);
            var page = Find<StackPanel>(view, "SettingsPage");
            var composition = Find<NativeCameraSample>(view, "CameraLayoutSample");
            var actual = Find<Button>(view, "CameraRatio:Actual");
            var initialAspect = composition.PreviewAspect;
            var saved = settings.Camera;
            string recordingAspect = settings.RecordAspect;
            var initialHost = Bounds(host, page);

            void CheckTargets()
            {
                var outer = Bounds(host, page);
                Assert.True(outer.Left >= -1 && outer.Right <= page.ActualWidth + 1,
                    $"{width}: host {outer} outside page {page.ActualWidth}");
                Assert.Equal(6, panel.Children.Count);
                var bounds = buttons.Select(button => Bounds(button, panel)).ToArray();
                var inner = Bounds(panel, host);
                Assert.InRange(inner.Left, 0, host.Padding.Left + host.BorderThickness.Left + 1);
                Assert.InRange(host.ActualWidth - inner.Right, 0, host.Padding.Right + host.BorderThickness.Right + 1);
                for (int i = 0; i < buttons.Length; i++)
                {
                    var button = buttons[i];
                    var rect = bounds[i];
                    Assert.Same(panel, button.Parent);
                    Assert.True(VisibleLayout(button) && button.IsEnabled, $"{width}: {ratios[i].Name}");
                    Assert.True(rect.Left >= -1 && rect.Top >= -1 && rect.Right <= panel.ActualWidth + 1 &&
                        rect.Bottom <= panel.ActualHeight + 1, $"{width}: {ratios[i].Name} {rect} clipped by panel");
                    Assert.True(rect.Width >= 28 && rect.Height >= 24, $"{width}: {ratios[i].Name} target {rect}");
                    var label = new FormattedText(ratios[i].Name, CultureInfo.CurrentCulture, button.FlowDirection,
                        new Typeface(button.FontFamily, button.FontStyle, button.FontWeight, button.FontStretch),
                        button.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(button).PixelsPerDip);
                    Assert.True(rect.Width + 1 >= label.WidthIncludingTrailingWhitespace + button.Padding.Left + button.Padding.Right,
                        $"{width}: {ratios[i].Name} label clipped ({rect.Width} vs {label.Width})");
                    // Real WPF hit-testing on the arranged button template, not physical input.
                    var hit = VisualTreeHelper.HitTest(panel, new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2))?.VisualHit;
                    while (hit != null && !ReferenceEquals(hit, button)) hit = VisualTreeHelper.GetParent(hit) as Visual;
                    Assert.Same(button, hit);
                    if (i > 0)
                    {
                        Assert.True(rect.Left >= bounds[i - 1].Right - 1, $"{width}: overlapping ratio targets");
                        Assert.InRange(rect.Left - bounds[i - 1].Right, -1, 6);
                    }
                    report.AppendLine($"{width}\t{ratios[i].Name}\t{rect.X:F1}\t{rect.Width:F1}\t{rect.Height:F1}\t{panel.ActualWidth:F1}\t{host.ActualWidth:F1}");
                }
                Assert.InRange(bounds[0].Left, -1, 6);
                Assert.InRange(panel.ActualWidth - bounds[^1].Right, -1, 6);
                Assert.InRange(bounds.Max(r => r.Width) - bounds.Min(r => r.Width), 0, 10);
            }

            CheckTargets();
            for (int i = 0; i < buttons.Length; i++)
            {
                var peer = new RadioButtonAutomationPeer(buttons[i]);
                var selection = Assert.IsAssignableFrom<ISelectionItemProvider>(peer.GetPattern(PatternInterface.SelectionItem));
                selection.Select();
                Arrange(view, width);
                Assert.True(buttons[i].IsChecked);
                Assert.Single(buttons.Where(b => b.IsChecked == true));
                Assert.Equal(ratios[i].Aspect, composition.PreviewAspect, 9);
                Assert.Equal(saved, settings.Camera);
                Assert.Equal(recordingAspect, settings.RecordAspect);
                CheckTargets();
            }
            Assert.True(VisibleLayout(actual) && actual.IsEnabled);
            var reset = Bounds(actual, page);
            Assert.True(reset.Left >= -1 && reset.Right <= page.ActualWidth + 1);
            Click(view, "CameraRatio:Actual");
            Arrange(view, width);
            Assert.Equal(initialAspect, composition.PreviewAspect, 9);
            Assert.Equal(Visibility.Collapsed, actual.Visibility);
            Assert.Equal(saved, settings.Camera);
            Assert.Equal(recordingAspect, settings.RecordAspect);
            Assert.Equal(initialHost.Width, Bounds(host, page).Width, 1);
            Render(view, $"settings-cleanup-ratio-{width}", width);

            Find<RadioButton>(view, "SettingsCategory:notifications").IsChecked = true;
            Find<TextBox>(view, "SettingsSearch").Text = "Saved banner appearance";
            Arrange(view, width);
            var local = Find<NativeBannerSample>(view, "LocalBannerAppearance");
            Assert.True(VisibleLayout(local));
            Assert.NotNull(local.Banner);
            Assert.Same(Find<Button>(view, "PlayBannerSample"), Find<Button>(local, "PlayBannerSample"));
            var image = Find<NativeBannerSample>(view, "LocalImageAppearance");
            foreach (var (sample, id, statusId) in new[]
            {
                (local, "PlayBannerSample", "BannerSampleMotion"),
                (image, "PlayImageSample", "ImageSampleMotion")
            })
            {
                var replay = Find<Button>(sample, id);
                Assert.Same(Find<Button>(view, id), replay);
                Assert.IsType<Viewbox>(replay.Content);
                Assert.StartsWith("Replay ", AutomationProperties.GetName(replay));
                var stage = Find<NativeBannerSample>(view, "SavedBannerSample");
                var previous = stage.Content;
                var overlay = settings.ClipOverlay;
                Click(view, id);
                Assert.Same(previous, stage.Content);
                Assert.Equal(overlay, settings.ClipOverlay);
                Assert.NotEmpty(Find<TextBlock>(view, statusId).Text);
            }
            var retired = new[] { "Test selected sound", "Play banner sample", "Play sample" };
            Assert.DoesNotContain(Walk(view).OfType<TextBlock>(), t => retired.Contains(t.Text));
            Assert.DoesNotContain(Walk(view).OfType<Button>(), b => b.Content is string text && retired.Contains(text));

            Assert.DoesNotContain(Walk(view).OfType<Button>(), b => AutomationProperties.GetAutomationId(b) == "TestClipSound");
            Assert.DoesNotContain(Walk(view).OfType<TextBlock>(), t => t.Text.Contains("(i)"));
            Render(view, $"settings-cleanup-banner-{width}", width);
        }
        if (Environment.GetEnvironmentVariable("MUNINN_S3_UI_EVIDENCE") is { } output)
            File.WriteAllText(Path.Combine(output, "settings-ratio-geometry.tsv"), "width\tratio\tx\ttargetWidth\ttargetHeight\tpanelWidth\thostWidth\n" + report);
    });
}
