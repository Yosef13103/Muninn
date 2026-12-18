using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuickClip.NativeUi;
using QuickClip.Shell;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class NativeBannerSampleTests
{
    private static IEnumerable<string> Words(DependencyObject root)
    {
        if (root is TextBlock { Text.Length: > 0 } text) yield return text.Text;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var word in Words(child)) yield return word;
    }

    [Fact]
    public Task Actual_size_sample_reuses_the_real_banner_and_reports_when_it_is_shrunk() => NativeOverlayTests.Sta(() =>
    {
        var sample = new NativeBannerSample();
        var options = new ClipOverlayOptions
        {
            Enabled = true, Style = OverlayStyle.Detailed, Anchor = OverlayAnchor.TopLeft,
            Size = 144, Opacity = .5, ShowGame = true, ShowTitle = false,
            ShowSource = false, ShowDuration = false, ShowFps = false, ShowResolution = false,
            ShowHotkey = false
        };
        sample.Update(options);
        var banner = Assert.IsType<NotificationBanner>(sample.Banner);
        Assert.True(banner.Detailed);
        Assert.Equal(260, banner.MinWidth);
        Assert.Equal(380, banner.MaxWidth);
        Assert.Equal(2, Assert.IsType<ScaleTransform>(banner.LayoutTransform).ScaleX);
        Assert.Equal(.5, ((FrameworkElement)banner.Parent).Opacity);
        Assert.Equal(new[] { "Clip Saved", "Game", "Example game" }, Words(banner));
        Assert.Equal("Detailed · Top left · Slide · 1.5 s · 50%", sample.Caption);

        // Twice the reference size cannot fit a 320-DIP panel: shrunk, and said so.
        foreach (double width in new[] { 320d, 700d })
        {
            for (int pass = 0; pass < 3; pass++)
            {
                sample.Measure(new Size(width, double.PositiveInfinity));
                sample.Arrange(new Rect(0, 0, width, sample.DesiredSize.Height));
                sample.UpdateLayout();
            }
            var viewbox = (Viewbox)((FrameworkElement)banner.Parent).Parent;
            Assert.True(viewbox.ActualWidth <= width - 26 + .5, $"{width}: {viewbox.ActualWidth}");
            if (width < 400) Assert.Matches("^Shown at [0-9]+% to fit this panel\\.", sample.Note);
            else Assert.StartsWith("100% scale", sample.Note);
        }

        sample.Update(options with { Style = OverlayStyle.Compact, Size = 72, ShowGame = false });
        var compact = Assert.IsType<NotificationBanner>(sample.Banner);
        Assert.False(compact.Detailed);
        Assert.Equal(220, compact.MinWidth);
        Assert.Equal(1, Assert.IsType<ScaleTransform>(compact.LayoutTransform).ScaleX);
        Assert.Equal(new[] { "Clip Saved" }, Words(compact));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Reduced_motion_and_the_None_animation_leave_the_sample_still() => NativeOverlayTests.Sta(() =>
    {
        var sample = new NativeBannerSample();
        var options = new ClipOverlayOptions { Enabled = true, Opacity = .7 };
        sample.Update(options);
        var host = (UIElement)sample.Banner!.Parent;
        Assert.Equal("Windows animation effects are off: the banner appears immediately.", sample.Play(false));
        Assert.False(host.HasAnimatedProperties);
        Assert.False(sample.Banner.TimerRunning);
        Assert.False(sample.Banner.TimerShown);
        Assert.Equal(.7, host.Opacity);
        sample.Update(options with { Animation = OverlayAnimation.None });
        Assert.Equal("Animation is None: the banner appears immediately.", sample.Play(true));
        Assert.False(((UIElement)sample.Banner!.Parent).HasAnimatedProperties);
        sample.Update(options);
        Assert.Equal("Played the Slide animation in this sample only.", sample.Play(true));
        Assert.True(sample.Banner!.TimerRunning);
        Assert.True(((UIElement)sample.Banner.Parent).HasAnimatedProperties);
        // A new drawing stops the previous motion.
        sample.Update(options);
        Assert.False(((UIElement)sample.Banner!.Parent).HasAnimatedProperties);
        Assert.False(sample.Banner.TimerShown);
        return Task.CompletedTask;
    });

    [Fact]
    public async Task Visual_placement_and_dropdown_share_the_actual_session_preference()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var settings = AppSettings.Current;
            var prior = settings.ClipOverlay;
            try
            {
                Assert.True(AppSettings.SaveDisabled);
                settings.ClipOverlay = new ClipOverlayOptions { Enabled = true, Anchor = OverlayAnchor.BottomRight,
                    ImageAppearance = new() { Anchor = OverlayAnchor.TopRight } };
                var model = new NativeSettingsModel("Dark", false, 1, "Watch", 60, [30,60], "Separate", ["Separate"]);
                var view = new NativeSettingsView(model, _=>{}, _=>{}, _=>{}, _=>{}, _=>{}, _=>{});
                static IEnumerable<DependencyObject> Walk(DependencyObject root)
                {
                    yield return root;
                    foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                        foreach (var node in Walk(child)) yield return node;
                }
                T Find<T>(string id) where T:DependencyObject => Walk(view).OfType<T>().Single(x =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(x) == id);
                var topLeft = Find<RadioButton>("Bannerplacement:TopLeft");
                var bottomRight = Find<RadioButton>("Bannerplacement:BottomRight");
                Assert.True(bottomRight.IsChecked);
                topLeft.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(OverlayAnchor.TopLeft, settings.ClipOverlay.Anchor);
                Assert.True(topLeft.IsChecked);
                Assert.False(bottomRight.IsChecked);
                Assert.Equal(OverlayAnchor.TopRight, settings.ClipOverlay.Image().Anchor);
                var combo = Find<ComboBox>("Bannerplacement");
                Assert.Equal("TopLeft", combo.SelectedItem);
                combo.SelectedItem = "BottomRight";
                Assert.Equal(OverlayAnchor.BottomRight, settings.ClipOverlay.Anchor);
                Assert.True(bottomRight.IsChecked);
                Assert.False(topLeft.IsChecked);
                // The thick stage zones are a third way to write the same preference.
                Assert.True(Find<RadioButton>("NotificationStage:BottomRight").IsChecked);
                Assert.False(Find<RadioButton>("NotificationStage:Center").IsEnabled);
                Assert.False(Find<RadioButton>("Bannerplacement:Center").IsEnabled);
                Find<RadioButton>("NotificationStage:MiddleLeft")
                    .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(OverlayAnchor.MiddleLeft, settings.ClipOverlay.Anchor);
                Assert.Equal("MiddleLeft", combo.SelectedItem);
                Assert.True(Find<RadioButton>("Bannerplacement:MiddleLeft").IsChecked);
                done.SetResult();
            }
            catch (Exception ex) { done.SetException(ex); }
            finally { settings.ClipOverlay = prior; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }
}
