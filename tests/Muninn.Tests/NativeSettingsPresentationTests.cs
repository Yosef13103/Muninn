using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Muninn.NativeUi;
using Muninn.Recording;
using Muninn.Themes;
using Muninn.Views;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using RadioButton = System.Windows.Controls.RadioButton;

namespace Muninn.Tests;

[Collection("Exclusive routing settings file")]
public sealed partial class NativeSettingsPresentationTests
{
    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var element in Walk(child)) yield return element;
    }

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject =>
        Walk(root).OfType<T>().Single(e => AutomationProperties.GetAutomationId(e) == id);

    private static void Click(DependencyObject root, string id) =>
        Find<Button>(root, id).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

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
        return done.Task.WaitAsync(TimeSpan.FromSeconds(60));
    }

    [Fact] public Task Theme_editor_is_built_when_Appearance_or_a_search_first_needs_it() => Sta(() =>
    {
        static bool Built(NativeSettingsView view) => Walk(view).OfType<NativeCustomThemeCard>().Any();

        var view = View(dense: true);
        Assert.False(Built(view));
        view.SelectFromShell("recording");
        Assert.False(Built(view));
        view.SelectFromShell("appearance");
        var card = Assert.Single(Walk(view).OfType<NativeCustomThemeCard>());
        view.SelectFromShell("recording");
        view.SelectFromShell("appearance");
        Assert.Same(card, Assert.Single(Walk(view).OfType<NativeCustomThemeCard>()));
        // A row added late still takes the current density.
        DependencyObject host = card;
        while (host is not Border { MinHeight: 40 or 48 or 60 }) host = LogicalTreeHelper.GetParent(host);
        Assert.Equal(40, ((Border)host).MinHeight);

        var searched = View();
        Find<TextBox>(searched, "SettingsSearch").Text = "Paste JSON";
        Assert.True(Built(searched));
    });

    private static NativeSettingsView View(string theme = "Dark", bool dense = false,
        Func<CancellationToken, Task<Muninn.Library.NativeStorageUsage>>? readStorage = null)
    {
        var model = new NativeSettingsModel(theme, dense, 1, "Watch", AppSettings.Current.RecordFps,
            RecordingPresets.FrameRates.ToArray(), "Separate", ["Separate"]);
        var view = new NativeSettingsView(model, _ => {}, _ => {}, _ => {}, _ => {},
            value => AppSettings.Current.RecordFps = value, _ => {}, readStorage: readStorage);
        ApplyTheme(view, theme);
        return view;
    }

    private static void ApplyTheme(FrameworkElement view, string theme)
    {
        view.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Muninn;component/NativeUi/Design.xaml", UriKind.Relative) });
        view.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Muninn;component/NativeUi/EditorControls.xaml", UriKind.Relative) });
        view.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Muninn;component/NativeUi/SettingsControls.xaml", UriKind.Relative) });
        var document = new ThemeDocument(theme, ThemePalette.Get(theme == "Custom" ? ThemeChoice.Slate : ThemeResources.ThemeChoiceFrom(theme)));
        var legacy = new ResourceDictionary();
        new ThemeResources().ApplyPreview(legacy, document, false);
        view.Resources.MergedDictionaries.Add(legacy);
        foreach (var (key, brush) in NativeThemePreferences.BrushesFor(document)) view.Resources[key] = brush;
        if (view is Control control) control.Background = (Brush)view.Resources["Panel"];
    }

    private static void Arrange(FrameworkElement view, int width)
    {
        for (int pass = 0; pass < 4; pass++)
        {
            view.Measure(new Size(width, 900));
            view.Arrange(new Rect(0, 0, width, 900));
            view.UpdateLayout();
        }
    }

    private static bool VisibleLayout(FrameworkElement element)
    {
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0) return false;
        for (DependencyObject? node = element; node != null; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement { Visibility: not Visibility.Visible }) return false;
        return true;
    }

    private static Rect Bounds(FrameworkElement element, Visual ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));

    private static void Render(FrameworkElement view, string name, int width, int height = 900)
    {
        string? output = Environment.GetEnvironmentVariable("MUNINN_S3_UI_EVIDENCE");
        if (output == null) return;
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(output, name + ".png"));
        png.Save(file);
    }

    // Session-only: every test runs with saves disabled and restores what it changes.
    private static Task WithSettings(Action<AppSettings> test) => Sta(() =>
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(NativeWindow.LiveRecorderAllowed);
        var settings = AppSettings.Current;
        var before = (settings.BufferSeconds, settings.RecordResolution, settings.RecordAspect, settings.RecordQuality,
            settings.RecordFps, settings.CaptureBackend, settings.CaptureCursor, settings.Camera, settings.ClipOverlay);
        bool recording = settings.RecordingEnabled;
        try
        {
            settings.BufferSeconds = 60;
            settings.RecordResolution = 0;
            settings.RecordAspect = "";
            settings.RecordQuality = RecordingQuality.High;
            settings.RecordFps = 60;
            settings.CaptureBackend = CaptureEngine.MonitorBackend.Automatic;
            settings.CaptureCursor = true;
            settings.Camera = new CameraOptions();
            test(settings);
            Assert.Equal(recording, settings.RecordingEnabled);
        }
        finally
        {
            AppSettings.SaveDisabled = true;
            (settings.BufferSeconds, settings.RecordResolution, settings.RecordAspect, settings.RecordQuality,
                settings.RecordFps, settings.CaptureBackend, settings.CaptureCursor, settings.Camera, settings.ClipOverlay) = before;
        }
    });

    [Fact]
    public Task Independent_settings_sizing_changes_real_text_controls_and_survives_disk_reload() => WithSettings(settings =>
    {
        var before=settings.NativeSettingsScale;
        var legacy=settings.InterfaceScale;double global=settings.NativeInterfaceScale;
        var path=AppSettings.FilePath;
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()),Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase);
        byte[]? original=File.Exists(path)?File.ReadAllBytes(path):null;
        try
        {
            settings.NativeSettingsScale=new(100,100);
            var view=View();
            Find<RadioButton>(view,"SettingsCategory:appearance").IsChecked=true;
            Find<ToggleButton>(view, "SettingsAdvanced:appearance").IsChecked = true;
            Arrange(view,1212);
            var text=Find<ComboBox>(view,"SettingsTextScale");
            Assert.True(VisibleLayout(text));
            var controls=Find<ComboBox>(view,"SettingsControlScale");
            var together=Find<ComboBox>(view,"SettingsScaleTogether");
            var summary=Find<TextBlock>(view,"SettingsSizingSummary");
            var density=Find<ToggleButton>(view,"Denselayout");
            double font=summary.FontSize,h=text.ActualHeight,dh=density.RenderSize.Height;
            var initialSwitch=Assert.IsType<ScaleTransform>(density.LayoutTransform);
            Assert.Equal(1,initialSwitch.ScaleX,6);
            text.SelectedItem=125;Arrange(view,1212);
            Assert.Equal(new InterfaceScale(125,100),settings.NativeSettingsScale);
            Assert.Equal(font*1.25,summary.FontSize,6);
            Assert.Equal(h,text.ActualHeight,1);
            Assert.Equal(1,Assert.IsType<ScaleTransform>(density.LayoutTransform).ScaleX,6);
            Assert.Null(together.SelectedItem);
            controls.SelectedItem=125;Arrange(view,1212);
            Assert.Equal(new InterfaceScale(125,125),settings.NativeSettingsScale);
            Assert.Equal(font*1.25,summary.FontSize,6);
            Assert.True(text.ActualHeight>h);
            Assert.Equal(1.25,Assert.IsType<ScaleTransform>(density.LayoutTransform).ScaleX,6);
            Assert.Equal(125,together.SelectedItem);
            together.SelectedItem=90;Arrange(view,832);
            Assert.Equal(new InterfaceScale(90,90),settings.NativeSettingsScale);
            Assert.Equal(font*.9,summary.FontSize,6);
            Assert.True(text.ActualHeight<h);
            Assert.Equal(.9,Assert.IsType<ScaleTransform>(density.LayoutTransform).ScaleX,6);
            Render(view,"settings-scale-90",832);
            text.SelectedItem=125;controls.SelectedItem=110;Arrange(view,1212);
            Assert.Equal(new InterfaceScale(125,110),settings.NativeSettingsScale);
            Render(view,"settings-scale-mixed",1212);
            // A rejected protected write must restore both the preference and the rendered size.
            AppSettings.SaveDisabled=false;
            text.SelectedItem=100;
            Assert.Equal(125,text.SelectedItem);
            Assert.Equal(font*1.25,summary.FontSize,6);
            Assert.True(settings.TrySave());
            var restored=AppSettings.Parse(File.ReadAllText(path));
            Assert.Equal(new InterfaceScale(125,110),restored.NativeSettingsScale);
            Assert.Equal(legacy,restored.InterfaceScale);Assert.Equal(global,restored.NativeInterfaceScale);
            byte[] saved=File.ReadAllBytes(path);
            using(var locked=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                Assert.False(NativeSettingCommit.TrySet(()=>settings.NativeSettingsScale,v=>settings.NativeSettingsScale=v,new InterfaceScale(100,100),()=>settings.TrySave()));
            Assert.Equal(new InterfaceScale(125,110),settings.NativeSettingsScale);
            Assert.Equal(saved,File.ReadAllBytes(path));
            AppSettings.SaveDisabled=true;
            var reopened=View("Light",dense:true);
            Find<RadioButton>(reopened,"SettingsCategory:appearance").IsChecked=true;
            Arrange(reopened,832);
            Assert.Equal(125,Find<ComboBox>(reopened,"SettingsTextScale").SelectedItem);
            Assert.Equal(110,Find<ComboBox>(reopened,"SettingsControlScale").SelectedItem);
            Render(reopened,"settings-scale-restored-dense",832);
            Click(reopened,"SettingsScaleReset");
            Assert.Equal(new InterfaceScale(100,100),settings.NativeSettingsScale);
            Assert.Equal(font,Find<TextBlock>(reopened,"SettingsSizingSummary").FontSize,6);
            Assert.Equal(legacy,settings.InterfaceScale);Assert.Equal(global,settings.NativeInterfaceScale);
        }
        finally
        {
            settings.NativeSettingsScale=before;AppSettings.SaveDisabled=true;
            if(original==null){if(File.Exists(path))File.Delete(path);}else File.WriteAllBytes(path,original);
        }
        Assert.Equal(new InterfaceScale(100,100),AppSettings.Parse("{}").NativeSettingsScale);
        Assert.Equal(new InterfaceScale(90,125),AppSettings.Parse("{\"NativeSettingsScale\":{\"Text\":5,\"Controls\":999}}").NativeSettingsScale);
    });

    [Fact]
    public Task Save_group_follows_record_and_preserves_notification_navigation() => WithSettings(_ =>
    {
        var view = View();
        var capture = Find<RadioButton>(view, "SettingsCategory:capture");
        var feedback = Find<RadioButton>(view, "SettingsCategory:notifications");
        var nav = Assert.IsType<StackPanel>(capture.Parent);
        Assert.Same(nav, feedback.Parent);
        Assert.Equal(new[] { "Record", "Save & share", "App", "Help" },
            nav.Children.OfType<TextBlock>().Select(header => header.Text).ToArray());
        var diagnosticsHeader = Assert.Single(nav.Children.OfType<TextBlock>().Where(header => header.Text == "Help"));
        Assert.True(nav.Children.IndexOf(Find<RadioButton>(view, "SettingsCategory:status")) > nav.Children.IndexOf(diagnosticsHeader));
        Assert.True(nav.Children.IndexOf(Find<RadioButton>(view, "SettingsCategory:diagnostics")) > nav.Children.IndexOf(diagnosticsHeader));
        var games = Find<Button>(view, "SettingsCategory:games");
        Assert.True(nav.Children.IndexOf(games) < nav.Children.IndexOf(feedback));
        feedback.IsChecked = true;
        Assert.Equal("notifications", view.RememberLocation().Category);
    });

    [Fact]
    public Task Tiles_slider_and_exact_selectors_share_one_preference_and_update_the_summary() => WithSettings(settings =>
    {
        var view = View();
        Find<ComboBox>(view, "Picturesize").SelectedIndex = Array.IndexOf(RecordingPresets.Resolutions, 1080);
        Assert.Equal(1080, settings.RecordResolution);
        Assert.Equal(Array.IndexOf(RecordingPresets.Resolutions, 1080), Find<ComboBox>(view, "Picturesize").SelectedIndex);
        Assert.Equal("1080p", Find<TextBlock>(view, "SummaryPicture").Text);

        Find<ComboBox>(view, "Picturesize").SelectedIndex = Array.IndexOf(RecordingPresets.Resolutions, 720);
        Assert.Equal(720, settings.RecordResolution);
        Assert.Equal("720p", Find<TextBlock>(view, "SummaryPicture").Text);

        Find<RadioButton>(view, "RecordingqualityChoice:Ultra").IsChecked = true;
        Assert.Equal(RecordingQuality.Ultra, settings.RecordQuality);
        Assert.Equal("Ultra", Find<TextBlock>(view, "SummaryQuality").Text);

        Find<RadioButton>(view, "CapturemethodChoice:DesktopDuplication").IsChecked = true;
        Assert.Equal(CaptureEngine.MonitorBackend.DesktopDuplication, settings.CaptureBackend);
        Assert.Equal(1, Find<ComboBox>(view, "Capturemethod").SelectedIndex);
        Assert.DoesNotContain(Walk(view), item => System.Windows.Automation.AutomationProperties.GetAutomationId(item) == "CapturemethodChoice:GraphicsCapture");
        Assert.DoesNotContain(Walk(view), e => AutomationProperties.GetAutomationId(e) == "GameCaptureMethodChoice:GameWindowOnly");
        Assert.NotNull(Find<RadioButton>(view, "GameCaptureMethodChoice:DisplayDuplication"));
        Assert.NotNull(Find<RadioButton>(view, "GameCaptureMethodChoice:ObsGameHook"));
        Assert.DoesNotContain(Walk(view), item => AutomationProperties.GetAutomationId(item).StartsWith("CaptureMethodSample:"));

        Find<RadioButton>(view, "Framerate:30").IsChecked = true;
        Assert.Equal(30, settings.RecordFps);
        Assert.Equal("30 fps", Find<TextBlock>(view, "SummaryFrameRate").Text);

        var slider = Find<Slider>(view, "CliplengthSlider");
        slider.Value = Array.IndexOf(RecordingPresets.BufferSteps, 120);
        Assert.Equal(120, settings.BufferSeconds);
        Assert.Equal("2 minutes", Find<TextBlock>(view, "SummaryLength").Text);
        Find<ComboBox>(view, "Cliplength").SelectedIndex = 0;
        Assert.Equal(10, settings.BufferSeconds);
        Assert.Equal(0, slider.Value);
        Assert.Equal("10 seconds", AutomationProperties.GetItemStatus(slider));
        Assert.Contains("MB", Find<TextBlock>(view, "ClipLengthEstimate").Text);

        Click(view, "SummaryOpenQuality");
        Assert.True(Find<RadioButton>(view, "SettingsCategory:quality").IsChecked);
    });

    [Fact]
    public Task Explore_custom_duration_commits_exact_seconds_and_estimates_planned_audio() => WithSettings(settings =>
    {
        var before = AudioRoutingPreferences.Read(settings).Copy();
        try
        {
            new AudioRoutingPreferences(true, false, false, [], []).Write(settings);
            var view = View();
            var custom = Find<TextBox>(view, "CustomClipLengthSeconds");
            var apply = Find<Button>(view, "ApplyCustomClipLength");
            foreach (string invalid in new[] { "9", "301", "999999999", "-1", "1.5", "abc" })
            {
                custom.Text = invalid;
                Assert.False(apply.IsEnabled);
                Click(view, "ApplyCustomClipLength");
                Assert.Equal(60, settings.BufferSeconds);
            }
            custom.Text = "77";
            Assert.True(apply.IsEnabled);
            Assert.Contains("0 planned audio", Find<TextBlock>(view, "CustomClipLengthStatus").Text);
            Click(view, "ApplyCustomClipLength");
            Assert.Equal(77, settings.BufferSeconds);
            Assert.Equal("1 min 17 s", Find<TextBlock>(view, "SummaryLength").Text);
            Assert.Equal(RecordingPresets.DurationLabel(77), AutomationProperties.GetItemStatus(Find<Slider>(view, "CliplengthSlider")));
            Assert.Equal(RecordingPresets.BufferSteps.Length, Find<ComboBox>(view, "Cliplength").SelectedIndex);
            var estimate = Find<TextBlock>(view, "ClipLengthEstimate");
            var zeroAudio = AutomationProperties.GetHelpText(estimate);
            Assert.Contains("0 planned audio", zeroAudio);
            new AudioRoutingPreferences(true, false, false, [], [new(EndpointFlow.Playback, "fixture-output", "Game"),
                new(EndpointFlow.Microphone, "fixture-input", "Mic")]).Write(settings);
            Find<RadioButton>(view, "SettingsCategory:audio").IsChecked = true;
            Find<RadioButton>(view, "SettingsCategory:recording").IsChecked = true;
            Assert.Contains("2 planned audio", AutomationProperties.GetHelpText(estimate));
            Assert.NotEqual(zeroAudio, AutomationProperties.GetHelpText(estimate));
            Arrange(view, 1212);
            var slider = Find<Slider>(view, "CliplengthSlider");
            slider.ApplyTemplate();
            var track = Assert.IsType<Track>(slider.Template.FindName("PART_Track", slider));
            Assert.Same(view.FindResource("EdScrubFill"), track.DecreaseRepeatButton.Style);
            Assert.True(track.DecreaseRepeatButton.ActualWidth > 0);
            Find<ComboBox>(view, "Cliplength").SelectedIndex = 0;
            Assert.Equal(10, settings.BufferSeconds);
            Assert.Equal("10", custom.Text);
            var units = Find<ComboBox>(view, "CustomClipLengthUnit");
            units.SelectedIndex = 1;
            custom.Text = "6";
            Assert.False(apply.IsEnabled);
            Click(view, "ApplyCustomClipLength");
            Assert.Equal(10, settings.BufferSeconds);
            custom.Text = "2";
            Assert.True(apply.IsEnabled);
            Click(view, "ApplyCustomClipLength");
            Assert.Equal(120, settings.BufferSeconds);
            Assert.Equal(120, AppSettings.Parse(settings.ToJson()).BufferSeconds);
            Assert.Equal("2", custom.Text);
            Find<ComboBox>(view, "Cliplength").SelectedIndex = 0;
            Assert.Equal(0, units.SelectedIndex);
            Assert.Equal("10", custom.Text);
        }
        finally { before.Write(settings); }
    });

    [Fact]
    public Task Dragging_clip_length_shows_each_value_and_saves_on_release() => WithSettings(settings =>
    {
        var view = View();
        var slider = Find<Slider>(view, "CliplengthSlider");
        var shown = Find<TextBlock>(view, "SummaryLength");
        int before = settings.BufferSeconds;
        slider.RaiseEvent(new System.Windows.Controls.Primitives.DragStartedEventArgs(0, 0));
        slider.Value = 0;
        Assert.Equal(RecordingPresets.DurationLabel(RecordingPresets.BufferSteps[0]), shown.Text);
        Assert.Equal(before, settings.BufferSeconds);
        slider.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(0, 0, false));
        Assert.Equal(RecordingPresets.BufferSteps[0], settings.BufferSeconds);
    });

    [Fact]
    public Task Rejected_and_stored_custom_values_are_shown_and_never_rewritten() => WithSettings(settings =>
    {
        var view = View();
        // The protected host rejects preference changes while disk saves are enabled.
        AppSettings.SaveDisabled = false;
        try
        {
            Find<ComboBox>(view, "Picturesize").SelectedIndex = Array.IndexOf(RecordingPresets.Resolutions, 720);
            Find<Slider>(view, "CliplengthSlider").Value = 0;
        }
        finally { AppSettings.SaveDisabled = true; }
        Assert.Equal(0, settings.RecordResolution);
        Assert.Equal(Array.IndexOf(RecordingPresets.Resolutions, 0), Find<ComboBox>(view, "Picturesize").SelectedIndex);
        Assert.Equal(60, settings.BufferSeconds);
        Assert.Equal(Array.IndexOf(RecordingPresets.BufferSteps, 60), Find<Slider>(view, "CliplengthSlider").Value);
        Assert.Contains("was not changed", Find<TextBlock>(view, "SettingsStatus").Text);

        settings.BufferSeconds = 77;
        settings.RecordResolution = 600;
        var custom = View();
        Assert.Equal(77, settings.BufferSeconds);
        Assert.Equal(600, settings.RecordResolution);
        Assert.Equal(Array.IndexOf(RecordingPresets.BufferSteps, 90), Find<Slider>(custom, "CliplengthSlider").Value);
        Assert.False(Assert.IsType<ComboBoxItem>(Find<ComboBox>(custom, "Picturesize").SelectedItem).IsEnabled);
        Assert.True(Find<ToggleButton>(custom, "CustomLengthDetails").IsChecked);
        Assert.Equal("600p", Find<TextBlock>(custom, "SummaryPicture").Text);
    });

    [Theory]
    [InlineData(8000, 0, 60, 60)]
    [InlineData(8000, 1, 60, 61.2)]
    [InlineData(8000, 2, 60, 63.6)]
    [InlineData(250000, 4, 300, 9405)]
    public void Clip_estimate_counts_audio_and_the_extra_mix_in_decimal_MB(int kbps, int stems, int seconds, double expected)
        => Assert.Equal(expected, RecordingPresets.ClipMegabytes(kbps, stems, seconds), 6);

    [Fact]
    public Task Recording_area_shows_total_size_for_the_applied_clip_length() => WithSettings(settings =>
    {
        settings.BufferSeconds = 60;
        var view = View();
        var sample = Find<NativeRecordingAreaSample>(view, "RecordingAreaSample");
        var rate = NativeSettingsView.ReferenceOutput(settings, 3440, 1440).Kbps;
        double size = RecordingPresets.ClipMegabytes(rate, RecordingPresets.AudioTrackCount(settings), 60);
        Assert.Contains($"{size:N0} MB for 1 minute", sample.Caption);
        Find<ComboBox>(view, "Cliplength").SelectedIndex = Array.IndexOf(RecordingPresets.BufferSteps, 120);
        Assert.Equal(120, settings.BufferSeconds);
        Assert.Contains($"{size * 2:N0} MB for 2 minutes", sample.Caption);
    });

    [Fact]
    public Task Illustrations_use_recorder_geometry_and_stored_options_without_capability_changes() => WithSettings(settings =>
    {
        var view = View();
        var sample = Find<NativeRecordingAreaSample>(view, "RecordingAreaSample");
        Assert.Contains("your displays are not read", string.Join(' ', Walk(sample).OfType<TextBlock>().Select(t => t.Text)));
        Find<ComboBox>(view, "Aspectratio").SelectedIndex = Array.IndexOf(RecordingPresets.Aspects, "16:9");
        Find<ComboBox>(view, "Picturesize").SelectedIndex = Array.IndexOf(RecordingPresets.Resolutions, 1080);
        foreach (var (width, height) in NativeRecordingAreaSample.Examples)
        {
            Find<RadioButton>(view, $"AreaExample:{width}x{height}").IsChecked = true;
            var area = RecordingPresets.Area(width, height, "16:9");
            Assert.Equal(area, sample.Area);
            Assert.Equal(RecordingPresets.OutputSize(area.Width, area.Height, 1080), sample.Output);
        }
        Assert.Contains("centred 16:9", sample.Caption);
        Assert.Contains("–", sample.Caption);
        Assert.Contains("Mbps (target to peak)", sample.Caption);

        Assert.DoesNotContain(Walk(view), item => AutomationProperties.GetAutomationId(item) == "PointerSample:Pointer");
        Find<ToggleButton>(view, "Capturecursor").IsChecked = false;
        Assert.False(settings.CaptureCursor);

        settings.Camera = new CameraOptions { X = .1, Y = .2, Width = .4, Height = .3 };
        Find<ToggleButton>(view, "Mirrorcamera").IsChecked = true;
        Find<ToggleButton>(view, "Cropcameratoframe").IsChecked = true;
        var camera = Find<NativeCameraSample>(view, "CameraLayoutSample");
        var subject = Find<Viewbox>(view, "CameraLayoutSample:Subject");
        Assert.Equal(new Rect(.1, .2, .4, .3), camera.Placement);
        Assert.Equal(-1, Assert.IsType<ScaleTransform>(subject.RenderTransform).ScaleX);
        Assert.Equal(Stretch.UniformToFill, subject.Stretch);
        Assert.False(settings.Camera.Enabled);
        Assert.Contains("Camera recording is off", camera.Caption);
        // Gated capabilities stay visibly unavailable.
        foreach (string id in new[] { "SettingsUnavailable:Recordcamerawithclips", "SettingsUnavailable:Cameradevice",
            "SettingsUnavailable:Alloweddisplays", "SettingsUnavailable:Encoder" })
            Assert.Equal("Unavailable", Find<TextBlock>(view, id).Text);
        Assert.False(Find<Button>(view, "SettingsUnavailable:Hardwarecheck").IsEnabled);
        Assert.False(Find<ToggleButton>(view, "Instantreplay").IsEnabled);
        view.SelectFromShell("desktop");
        Arrange(view, 1280);
        Assert.True(Find<RadioButton>(view, "SettingsCategory:capture").IsChecked);
        var desktop = Find<ToggleButton>(view, "Desktoprecording");
        Assert.True(VisibleLayout(desktop));
        Assert.False(desktop.IsEnabled);
        Assert.Equal(settings.PersistentDesktopEnabled, desktop.IsChecked == true);
        Assert.Contains("Read-only", AutomationProperties.GetHelpText(desktop));
    });

    [Fact]
    public Task Category_transitions_filter_once_even_when_leaving_search() => WithSettings(_ =>
    {
        var view = View();
        var search = Find<TextBox>(view, "SettingsSearch");
        var recording = Find<RadioButton>(view, "SettingsCategory:recording");
        var field = typeof(NativeSettingsView).GetField("recordingPageChanged",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        int refreshes = 0;
        field.SetValue(view, (Action?)field.GetValue(view) + (Action)(() => refreshes++));

        search.Text = "banner";
        refreshes = 0;
        view.SelectFromShell("notifications");
        Assert.Empty(search.Text);
        Assert.True(Find<RadioButton>(view, "SettingsCategory:notifications").IsChecked);
        Assert.Equal(1, refreshes);

        // A WPF radio button raises Checked before Click on a change.
        refreshes = 0;
        recording.IsChecked = true;
        recording.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.Equal(1, refreshes);

        // Clicking the checked category still exits search, without another Checked event.
        search.Text = "banner";
        refreshes = 0;
        recording.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.Empty(search.Text);
        Assert.Equal(1, refreshes);
    });


    [Fact]
    public Task Settings_show_real_motion_state_and_preview_safety_without_placeholder_controls() => WithSettings(_ =>
    {
        var view = View();
        var notice = Find<Border>(view, "SettingsPreviewNotice");
        Assert.Equal(UiText.Get("settings.preview.notice"), Assert.IsType<TextBlock>(notice.Child).Text);
        Assert.DoesNotContain(Walk(view), item => AutomationProperties.GetAutomationId(item) is
            "SettingsUnavailable:Preset:Balanced" or "SettingsUnavailable:Reducemotion" or "SettingsUnavailable:Logfolder");
        Assert.Equal(SystemParameters.ClientAreaAnimation ? "Off" : "On", Find<TextBlock>(view, "SettingsReducedMotion").Text);
        view.SelectFromShell("notifications");
        Assert.Equal(UiText.Get("settings.alerts.interruptions"),
            Find<TextBlock>(view, "SettingsUnavailable:Alertmeifrecordingstops").Text);
    });

    [Fact]
    public Task Banner_sample_plays_in_page_while_live_previews_stay_gated() => WithSettings(settings =>
    {
        var view = View();
        view.SelectFromShell("notifications");
        var overlay = settings.ClipOverlay;
        var motion = Find<TextBlock>(view, "BannerSampleMotion");
        string before = motion.Text;
        Click(view, "PlayBannerSample");
        Assert.NotEqual(before, motion.Text);
        Assert.NotEqual("", motion.Text);
        Assert.Equal(overlay, settings.ClipOverlay);
        foreach (string id in new[] { "PreviewCompactBanner", "PreviewSavedBanner", "PreviewSavedImage",
            "PreviewRecordingIcons", "PreviewCaptureHealthWarning", "PreviewConfiguredSaveFeedback" })
            Assert.False(Find<Button>(view, id).IsEnabled);
        var search = Find<TextBox>(view, "SettingsSearch");
        search.Text = "Preview compact banner";
        Arrange(view, 1212);
        Assert.True(VisibleLayout(Find<Button>(view, "PreviewCompactBanner")));
        search.Text = "Preview capture health warning";
        Arrange(view, 1212);
        Assert.True(VisibleLayout(Find<Button>(view, "PreviewCaptureHealthWarning")));
    });

    [Fact]
    public Task Category_layouts_fit_reference_widths_in_every_theme_and_density() => WithSettings(settings =>
    {
        var categories = new Dictionary<string, string[]>
        {
            ["essentials"] = ["CliplengthSlider", "SummaryPicture", "SummaryOpenQuality", "SummaryOpenCapture", "SummaryOpenAudio", "HotkeyAssign:SaveClip", "CheckRecommendedQuality"],
            ["recording"] = ["CliplengthSlider", "OpenDiscordRecordingSettings", "Overlapmode:Separate"],
            ["quality"] = ["RecordingAreaSample", "Aspectratio", "Picturesize", "Framerate:240", "RecordingqualityChoice:Indistinguishable", "NVENCpreset"],
            ["capture"] = ["SettingsUnavailable:Alloweddisplays", "CapturemethodChoice:DesktopDuplication", "GameCaptureMethodChoice:ObsGameHook", "GameCaptureMethodChoice:DisplayDuplication", "Capturecursor"],
            ["camera"] = ["CameraLayoutSample", "Mirrorcamera", "Cropcameratoframe", "CameraPlacement"],
            ["notifications"] = ["NotificationStage", "LocalBannerAppearance", "PlayBannerSample", "PreviewSavedBanner"],
            ["audio"] = [ "AudioRouteChoice:Simple", "AudioRouteChoice:Exact", "AudioRefreshDevices"],
            ["hotkeys"] = ["HotkeyAssign:SaveClip", "HotkeyClear:ToggleMaster", "HotkeyReset:ToggleCameraVisibility", "KeysSearch", "KeysResults"],
            ["storage"] = ["MeasureStorage", "ClipStorageLimitGB", "ClipStorageWarningPercent", "StorageBreakdown", "Trashretention"],
            ["sharing"] = ["ShareProfileName", "ShareProfileLimit", "ShareProfileNew", "ShareProfileOrder", "ShareProfileEdit", "ShareProfileDestination", "ChooseShareFolder", "ResetShareFolder", "Motionblurwhensharing"],
            ["appearance"] = ["ImportThemeJson", "ExportThemeJson", "NewThemeJson", "CopyThemePrompt", "Theme:Onyx", "ThemeAdvancedJson",
                "SavedCustomThemes", "ThemeColorHex", "SaveCustomTheme", "Denselayout", "Interfacescale:1"],
            ["general"] = ["Startintray", "Openmode:Watch", "DefaulteditormodeChoice:Advanced",
                "DefaultexportactionChoice:New clip", "ExternalPlayerPreferences", "SettingsVersion", "SettingsBrandTagline"],
            ["diagnostics"] = ["DiagnosticsStatus:Capture", "DiagnosticsStatus:Capabilities", "SettingsUnavailable:Diagnosticbundle"],
        };
        foreach (string theme in new[] { "Dark", "Light", "Onyx", "Custom" })
        {
            var view = View(theme, dense: theme == "Onyx");
            var page = Find<StackPanel>(view, "SettingsPage");
            foreach (int window in new[] { 900, 1280, 1600 })
            {
                int width = window - (window <= 950 ? 56 : 68);
                foreach (var (category, ids) in categories)
                {
                    Find<RadioButton>(view, "SettingsCategory:" + category).IsChecked = true;
                    if (category == "appearance") Find<ToggleButton>(view, "CustomThemeExpansion").IsChecked = true;
                    if (category == "quality")
                    {
                        Find<ToggleButton>(view, "AdvancedEncodingExpansion").IsChecked = true;
                        Find<ToggleButton>(view, "AreaPreviewDetails").IsChecked = true;
                    }
                    if (category == "capture") Find<ToggleButton>(view, "SettingsAdvanced:capture").IsChecked = true;
                    if (category == "notifications") Find<ToggleButton>(view, "NotificationSection:Banner").IsChecked = true;
                    Arrange(view, width);
                    foreach (string id in ids)
                    {
                        var element = Find<FrameworkElement>(view, id);
                        Assert.True(VisibleLayout(element), $"{theme}/{window}/{category}/{id}");
                        var bounds = Bounds(element, page);
                        Assert.True(bounds.Left >= -1 && bounds.Right <= page.ActualWidth + 1, $"{theme}/{window}/{id}: {bounds}");
                    }
                    Render(view, $"{category}-{theme}-{window}", width);
                }
            }
        }
    });

    [Fact]
    public Task Split_layout_reflows_and_search_leaves_no_dead_column() => WithSettings(settings =>
    {
        var view = View();
        var page = Find<StackPanel>(view, "SettingsPage");
        var sample = Find<NativeCameraSample>(view, "CameraLayoutSample");
        var mirror = Find<ToggleButton>(view, "Mirrorcamera");
        Find<RadioButton>(view, "SettingsCategory:camera").IsChecked = true;
        Arrange(view, 1212);
        Assert.True(Bounds(sample, page).Right <= Bounds(mirror, page).Left);
        Arrange(view, 600);
        Assert.True(Bounds(sample, page).Bottom <= Bounds(mirror, page).Top);

        Find<TextBox>(view, "SettingsSearch").Text = "Mirror camera";
        Arrange(view, 1212);
        Assert.False(VisibleLayout(sample));
        Assert.True(VisibleLayout(mirror));
        Assert.False(VisibleLayout(Find<ToggleButton>(view, "Cropcameratoframe")));
        Assert.True(Bounds(mirror, page).Right > page.ActualWidth * .8);
    });

    [Fact]
    public Task Audio_route_cards_and_selector_share_one_automatic_save() => WithSettings(settings =>
    {
        var before = AudioRoutingPreferences.Read(settings).Copy();
        try
        {
            new AudioRoutingPreferences(false, true, false, ["", "fixture-mic"],
                [new(EndpointFlow.Playback, "fixture-render", "Fixture playback"),
                 new(EndpointFlow.Microphone, "fixture-mic", "Fixture input", false, 80)]).Write(settings);
            var view = View();
            Assert.True(Find<RadioButton>(view, "AudioRouteChoice:Simple").IsChecked);
            Find<RadioButton>(view, "AudioRouteChoice:Exact").IsChecked = true;
            Assert.Equal(1, Find<ComboBox>(view, "AudioRoutingMode").SelectedIndex);
            Assert.True(settings.UseAudioEndpoints);
            Assert.DoesNotContain(Walk(view), e => AutomationProperties.GetAutomationId(e) == "AudioApplyRouting");
            Assert.False(Find<ToggleButton>(view, "AudioTrackEnabled:1").IsChecked);
            Assert.Equal(80, Find<Slider>(view, "AudioTrackMix:1").Value);
            Assert.Contains("not checked", Find<TextBlock>(view, "AudioTrackAvailability:0").Text);
            Find<RadioButton>(view, "SettingsCategory:audio").IsChecked = true;
            Arrange(view, 1212);
            Render(view, "audio-exact-Dark-1280", 1212);
            // Effective content width for a 900px window at 130% interface scale.
            var page = Find<StackPanel>(view, "SettingsPage");
            foreach (int width in new[] { 640, 1212 })
            {
                Arrange(view, width);
                foreach (string id in new[] { "AudioTrackMix:0", "AudioTrackEnabled:0", "AudioTrackLabel:0",
                    "AudioTrackUp:0", "AudioTrackDown:0", "AudioRemoveTrack:0", "AudioTrackAvailability:0" })
                {
                    var element = Find<FrameworkElement>(view, id);
                    var bounds = Bounds(element, page);
                    Assert.True(VisibleLayout(element) && bounds.Width > 12 && bounds.Left >= -1 && bounds.Right <= page.ActualWidth + 1,
                        $"{width}/{id}: {bounds} / {page.ActualWidth}");
                }
                Render(view, $"audio-exact-effective-{width}", width);
            }
            Find<RadioButton>(view, "AudioRouteChoice:Simple").IsChecked = true;
            Assert.False(settings.UseAudioEndpoints);
            Assert.Equal(0, Find<ComboBox>(view, "AudioRoutingMode").SelectedIndex);
            Assert.True(Find<RadioButton>(view, "AudioRouteChoice:Simple").IsChecked);
            Find<ComboBox>(view, "AudioRoutingMode").SelectedIndex = 1;
            Assert.True(Find<RadioButton>(view, "AudioRouteChoice:Exact").IsChecked);
        }
        finally { before.Write(settings); }
    });

    [Fact]
    public Task Hrimthur_only_appears_on_supported_Windows_builds() => WithSettings(_ =>
    {
        if (!AppProfile.IsPersonal) return;
        var view = View();
        view.SelectFromShell("capture");
        Arrange(view, 640);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            Assert.DoesNotContain(Walk(view), x => AutomationProperties.GetAutomationId(x)?.StartsWith("Hrimthur") == true);
            Assert.DoesNotContain(Walk(view).OfType<TextBlock>(), x => x.Text == UiText.Get("border.title"));
            return;
        }
        // The add-on is in plain sight on the Displays page, no Advanced disclosure to open.
        var install = Find<Button>(view, "HrimthurInstall");
        Assert.True(VisibleLayout(install));
        Assert.False(install.IsEnabled);
        Assert.Equal(Visibility.Collapsed, Find<Button>(view, "HrimthurRemove").Visibility);
        Assert.Equal(UiText.Get(Hrimthur.BlockedReason(false)!), Find<TextBlock>(view, "HrimthurStatus").Text);
    });

    [Fact]
    public Task Essentials_sentence_chips_show_their_whole_label() => WithSettings(_ =>
    {
        foreach (string theme in new[] { "Dark", "Onyx" })
        {
            var view = View(theme);
            // The app window draws in Display mode, whose text is wider than the default.
            var window = new Window { Content = view, Width = 850, Height = 900, ShowInTaskbar = false, ShowActivated = false };
            TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
            // The font, size and rounding the app window hands down.
            window.FontFamily = (FontFamily)view.FindResource("UiFont");
            window.FontSize = (double)view.FindResource("FontBody");
            window.UseLayoutRounding = window.SnapsToDevicePixels = true;
            window.Show();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Render(view, $"essentials-chips-{theme}", 832);
            var chips = Walk(view).OfType<Button>()
                .Where(b => AutomationProperties.GetAutomationId(b).StartsWith("EssentialToken:")).ToArray();
            Assert.NotEmpty(chips);
            foreach (var chip in chips)
            {
                double shown = chip.ActualWidth;
                chip.InvalidateMeasure();
                chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Assert.True(shown + chip.Margin.Left + chip.Margin.Right >= chip.DesiredSize.Width - .5,
                    $"{theme} '{chip.Content}' shown {shown}, needs {chip.DesiredSize.Width}");
            }
            window.Close();
        }
    });

    [Fact]
    public Task General_shows_the_same_creator_as_the_distributed_assembly() => WithSettings(_ =>
    {
        var view = View();
        view.SelectFromShell("general");
        Arrange(view, 640);
        var creator = Find<TextBlock>(view, "SettingsCreator");
        Assert.True(VisibleLayout(creator));
        Assert.Equal("Yosef13103", creator.Text);
        var company = Assert.Single(typeof(AppSettings).Assembly.GetCustomAttributes(
            typeof(System.Reflection.AssemblyCompanyAttribute), false).Cast<System.Reflection.AssemblyCompanyAttribute>());
        Assert.Equal(creator.Text, company.Company);
        var metadata = typeof(AppSettings).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>();
        Assert.DoesNotContain(metadata, a => a.Key is "Muninn.Tag" or "Muninn.Creator");
    });

    [Fact]
    public Task Hotkeys_show_searchable_workspace_shortcuts_inline() => WithSettings(_ =>
    {
        var view = View();
        Find<RadioButton>(view, "SettingsCategory:hotkeys").IsChecked = true;
        Arrange(view, 640);
        var guide = Find<DockPanel>(view, "KeysWorkspace");
        var search = Find<TextBox>(guide, "KeysSearch");
        Assert.True(VisibleLayout(search) && search.IsEnabled && search.IsTabStop);
        Assert.Empty(Walk(guide).OfType<ScrollViewer>());
        Assert.DoesNotContain(Walk(view), e => AutomationProperties.GetAutomationId(e) == "OpenKeysWorkspace");
        bool Shows(string text) => Walk(guide).OfType<TextBlock>().Any(t => t.Text == text);
        var results = Find<StackPanel>(guide, "KeysResults");
        TextBlock[] Lines() => Walk(results).OfType<TextBlock>().ToArray();
        var original = Lines();
        var summary = AutomationProperties.GetName(results);
        Assert.True(Shows("Rename selected clip"));
        search.Text = "  LiBrArY  ";
        Assert.True(Shows("Rename selected clip"));
        Assert.False(Shows("Toggle fullscreen"));
        search.Text = "F2";
        Assert.True(Shows("Rename selected clip"));
        Assert.True(Shows("Edit clip details"));
        Assert.False(Shows("Timeline"));
        Assert.Equal(UiText.Plural("settings.shortcuts.matches", 2), AutomationProperties.GetName(results));
        search.Text = "fullscreen";
        Assert.True(Shows("Toggle fullscreen"));
        Assert.False(Shows("Rename selected clip"));
        search.Text = "__unknown__";
        Assert.True(Shows("No shortcuts match."));
        search.Text = "__still_unknown__";
        Assert.Single(Lines());
        search.Text = "Ctrl";
        Assert.False(Shows("No shortcuts match."));
        Assert.True(Shows("Focus search"));
        Assert.False(Shows("Rename selected clip"));
        search.Clear();
        Assert.True(Shows("Rename selected clip"));
        Assert.Equal(original, Lines());
        Assert.Equal(summary, AutomationProperties.GetName(results));
    });

    [Fact]
    public Task Hotkey_buttons_show_the_actual_binding_as_keycaps() => WithSettings(settings =>
    {
        var before = (settings.HotkeyModifiers, settings.HotkeyKey, settings.MasterHotkey);
        try
        {
            (settings.HotkeyModifiers, settings.HotkeyKey) = (Muninn.Shell.Hotkey.Control | Muninn.Shell.Hotkey.Alt, 0x79);
            settings.MasterHotkey = default;
            var view = View();
            var save = Find<Button>(view, "HotkeyAssign:SaveClip");
            Assert.Equal("Change Save clip shortcut", AutomationProperties.GetName(save));
            Assert.Equal("Ctrl + Alt + F10", AutomationProperties.GetItemStatus(save));
            Assert.Equal(["Ctrl", "Alt", "F10"], Walk(save).OfType<Border>().Select(cap => ((TextBlock)cap.Child).Text));
            Assert.True(Find<Button>(view, "HotkeyClear:SaveClip").IsEnabled);
            var master = Find<Button>(view, "HotkeyAssign:ToggleMaster");
            Assert.Equal("Not assigned", AutomationProperties.GetItemStatus(master));
            Assert.False(Find<Button>(view, "HotkeyClear:ToggleMaster").IsEnabled);
        }
        finally { (settings.HotkeyModifiers, settings.HotkeyKey, settings.MasterHotkey) = before; }
    });

    [Fact]
    public Task Storage_cards_show_only_measured_lengths_and_clear_on_failure_or_cancellation() => WithSettings(settings =>
    {
        var usage = new Muninn.Library.NativeStorageUsage(4096, 8192, 10240, 512, 3, 5, 2, false, 1024) { TrashRetainedBytes = 2048 };
        Func<Task<Muninn.Library.NativeStorageUsage>> next = () => Task.FromResult(usage);
        var view = View(readStorage: _ => next());
        string Value(string id) => Find<TextBlock>(view, id).Text;
        Assert.Equal("Not measured", Value("StorageUnique"));
        Find<RadioButton>(view, "SettingsCategory:storage").IsChecked = true;
        Click(view, "MeasureStorage");
        Assert.Equal(Fmt.Size(10240), Value("StorageUnique"));
        Assert.Equal(Fmt.Size(4096), Value("StorageIndexed"));
        Assert.Equal(Fmt.Size(8192), Value("StoragePool"));
        Assert.Equal(Fmt.Size(1024), Value("StorageRecovery"));
        Assert.Equal(Fmt.Size(2048), Value("StorageTrash"));
        Assert.Equal(Visibility.Visible, Find<TextBlock>(view, "StorageUsagePartial").Visibility);
        Assert.DoesNotContain("Unique verified total", Value("StorageUsageResult"));
        Assert.Contains("Partial: 2 unavailable", Value("StorageUsageResult"));
        Arrange(view, 1212);
        Render(view, "storage-measured-Dark-1280", 1212);

        next = () => Task.FromException<Muninn.Library.NativeStorageUsage>(new IOException("fixture"));
        Click(view, "MeasureStorage");
        Assert.Equal("Not measured", Value("StorageUnique"));
        Assert.Contains("unavailable", Value("StorageUsageResult"));
        next = () => Task.FromCanceled<Muninn.Library.NativeStorageUsage>(new CancellationToken(true));
        Click(view, "MeasureStorage");
        Assert.Equal("Measurement cancelled.", Value("StorageUsageResult"));
        Assert.Equal(Visibility.Collapsed, Find<TextBlock>(view, "StorageUsagePartial").Visibility);
        Assert.True(Find<Button>(view, "MeasureStorage").IsEnabled);

        int days = settings.TrashRetentionDays;
        try
        {
            var retention = Find<ComboBox>(view, "Trashretention");
            Assert.Equal(25, retention.Items.Count);
            retention.SelectedIndex = 8;
            Assert.Equal(14, settings.TrashRetentionDays);
            Find<ComboBox>(view, "Trashretention").SelectedIndex = 2;
            Assert.Equal(8, settings.TrashRetentionDays);
            Assert.Equal("8 days", Assert.IsType<ComboBoxItem>(retention.SelectedItem).Content);
        }
        finally { settings.TrashRetentionDays = days; }
    });

    [Fact]
    public Task Theme_disclosures_and_share_rows_have_distinct_automation_ids() => WithSettings(settings =>
    {
        var previous = settings.ShareProfiles;
        try
        {
            var first = new SharingProfile(Guid.NewGuid(), "First fixture", 10);
            var second = new SharingProfile(Guid.NewGuid(), "Second fixture", 20);
            settings.ShareProfiles = [first, second];
            var view = View();
            Find<RadioButton>(view, "SettingsCategory:appearance").IsChecked = true;
            Arrange(view, 1212);
            var disclosure = Find<Expander>(view, "ThemePromptDisclosure");
            var toggle = Assert.IsType<ToggleButton>(disclosure.Template.FindName("DisclosureToggle", disclosure));
            Assert.Equal("ThemePromptDisclosureToggle", AutomationProperties.GetAutomationId(toggle));
            toggle.IsChecked = true;
            Assert.True(disclosure.IsExpanded);

            Find<RadioButton>(view, "SettingsCategory:sharing").IsChecked = true;
            Arrange(view, 1212);
            var list = Find<System.Windows.Controls.ListBox>(view, "ShareProfileOrder");
            foreach (var profile in new[] { first, second })
            {
                var item = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromItem(profile));
                Assert.Equal($"ShareProfileItem:{profile.Id:N}", AutomationProperties.GetAutomationId(item));
                var surface = Assert.IsType<Border>(item.Template.FindName("Surface", item));
                var presenter = Assert.IsType<ContentPresenter>(surface.Child);
                var grip = Assert.IsType<NativeLiveReorder.Grip>(list.ItemTemplate.FindName("ReorderGrip", presenter));
                Assert.Equal($"ShareProfileGrip:{profile.Id:N}", AutomationProperties.GetAutomationId(grip));
            }
        }
        finally { settings.ShareProfiles = previous; }
    });

    [Fact]
    public Task Share_priority_migrates_saved_default_and_requires_explicit_default_change() => WithSettings(settings =>
    {
        var before=(settings.ShareProfiles,settings.DefaultShareProfile,settings.ShareSizeMB,settings.RecordingEnabled);
        try
        {
            var a=new SharingProfile(Guid.NewGuid(),"First fixture",10);
            var b=new SharingProfile(Guid.NewGuid(),"Second fixture",42.5);
            settings.RecordingEnabled=false;
            settings.ShareProfiles=[a,b];settings.DefaultShareProfile=b.Id.ToString();settings.ShareSizeMB=42.5;
            var view=View();
            var list=Find<System.Windows.Controls.ListBox>(view,"ShareProfileOrder");
            Assert.Equal(new[]{b,a},list.Items.Cast<SharingProfile>());
            Assert.Equal(new[]{a,b},SharingProfiles.Get(settings)); // no save on construction
            list.SelectedIndex=1;
            Assert.Equal(b.Id,SharingProfiles.Default(settings).Id); // selection is editing only
            Assert.False(Find<Button>(view,"ShareProfileUp").IsEnabled);
            Click(view,"ShareProfileUp");
            Assert.Equal(new[]{a,b},SharingProfiles.Get(settings));
            Assert.Equal(b.Id,SharingProfiles.Default(settings).Id);
            Click(view,"ShareProfileSetDefault");
            Assert.Equal(a.Id,SharingProfiles.Default(settings).Id);
            Assert.Equal(a.Id,((SharingProfile)list.SelectedItem).Id);
            var cap=Find<TextBox>(view,"ShareProfileLimit");
            cap.Text="25";Click(view,"ShareProfileEdit");
            Assert.Equal(25,SharingProfiles.Default(settings).LimitMB);
            Assert.Equal(a.Id,SharingProfiles.Default(settings).Id);
            AppSettings.SaveDisabled=false;
            try{list.SelectedIndex=1;Click(view,"ShareProfileUp");}
            finally{AppSettings.SaveDisabled=true;}
            Assert.Equal(a.Id,SharingProfiles.Default(settings).Id);
            Assert.Equal(new[]{a.Id,b.Id},SharingProfiles.Get(settings).Select(p=>p.Id));
        }
        finally
        {
            AppSettings.SaveDisabled=true;
            (settings.ShareProfiles,settings.DefaultShareProfile,settings.ShareSizeMB,settings.RecordingEnabled)=before;
        }
    });

    [Fact]
    public Task VII03_Share_controls_do_not_select_first_custom_and_support_explicit_default_and_cancel() => WithSettings(settings =>
    {
        var before = (settings.ShareProfiles, settings.DefaultShareProfile, settings.ShareSizeMB, settings.RecordingEnabled);
        try
        {
            settings.RecordingEnabled = false;
            settings.ShareProfiles = null;
            settings.DefaultShareProfile = null;
            settings.ShareSizeMB = 19;
            var view = View();
            var list = Find<ListBox>(view, "ShareProfileOrder");
            var name = Find<TextBox>(view, "ShareProfileName");
            var cap = Find<TextBox>(view, "ShareProfileLimit");
            Click(view, "ShareProfileNew");
            var destination = Find<System.Windows.Controls.ComboBox>(view, "ShareProfileDestination");
            destination.SelectedValue = Muninn.Media.ShareDestination.Phone;
            name.Text = "First custom"; cap.Text = "40"; Click(view, "ShareProfileAdd");
            var first = Assert.IsType<SharingProfile>(list.SelectedItem);
            Assert.Equal("First custom", first.Name);
            Assert.Null(settings.DefaultShareProfile);
            Assert.Contains("No selected default", Find<TextBlock>(view, "ShareProfileDefaultStatus").Text);
            Assert.Equal(19, settings.ShareSizeMB);
            Assert.Equal(Muninn.Media.ShareDestination.Phone, SharingProfiles.Get(settings).Last().Destination);
            Click(view, "ShareProfileNew");
            Assert.Equal(Muninn.Media.ShareDestination.Clipboard, destination.SelectedValue);
            name.Text = "Copy of first"; cap.Text = "40"; Click(view, "ShareProfileAdd");
            var copy = Assert.IsType<SharingProfile>(list.SelectedItem);
            Assert.NotEqual(first.Id, copy.Id);
            Assert.Null(settings.DefaultShareProfile);
            Click(view, "ShareProfileUp");
            Click(view, "ShareProfileUp");
            Assert.Null(settings.DefaultShareProfile);
            Assert.Equal(copy.Id, SharingProfiles.Get(settings)[0].Id);
            Click(view, "ShareProfileSetDefault");
            Assert.Equal(copy.Id, SharingProfiles.SelectedDefaultId(settings));
            name.Text = "Unsaved edit"; cap.Text = "55";
            var reopened = View(); // leaving without Save changes discards inline form draft
            Assert.Equal("Copy of first", SharingProfiles.Default(settings).Name);
            Assert.Equal(40, SharingProfiles.Default(settings).LimitMB);
            Click(reopened, "ShareProfileClearDefault");
            Assert.Null(settings.DefaultShareProfile);
            Assert.Contains("No selected default", Find<TextBlock>(reopened, "ShareProfileDefaultStatus").Text);
            Assert.Null(SharingProfiles.SelectedDefaultId(AppSettings.Parse(settings.ToJson())));
        }
        finally
        {
            (settings.ShareProfiles, settings.DefaultShareProfile, settings.ShareSizeMB, settings.RecordingEnabled) = before;
        }
    });

    [Fact]
    public Task ED05_Sharing_settings_real_crud_and_priority_project_to_actual_share_menu()=>WithSettings(settings=>
    {
        var before=(settings.ShareProfiles,settings.DefaultShareProfile,settings.ShareSizeMB,settings.RecordingEnabled);
        var window=new NativeWindow();
        try
        {
            settings.RecordingEnabled=false;
            var rows=Enumerable.Range(1,6).Select(i=>new SharingProfile(Guid.NewGuid(),"Profile "+i,10+i)).ToArray();
            settings.ShareProfiles=rows;settings.DefaultShareProfile=rows[0].Id.ToString();settings.ShareSizeMB=rows[0].LimitMB;
            var view=View();
            var order=Find<System.Windows.Controls.ListBox>(view,"ShareProfileOrder");
            var name=Find<TextBox>(view,"ShareProfileName");var cap=Find<TextBox>(view,"ShareProfileLimit");
            Click(view,"ShareProfileNew");name.Text="New seventh";cap.Text="40";Click(view,"ShareProfileAdd");
            var created=SharingProfiles.Get(settings).Last();Assert.Equal("New seventh",created.Name);
            Assert.Equal(created.Id,((SharingProfile)order.SelectedItem).Id);
            name.Text="Profile 1";Click(view,"ShareProfileEdit");Assert.Equal("New seventh",SharingProfiles.Get(settings).Last().Name);
            name.Text="Renamed seventh";cap.Text="35";Click(view,"ShareProfileEdit");
            Assert.Equal(created.Id,SharingProfiles.Get(settings).Last().Id);
            Assert.Equal(35,SharingProfiles.Get(settings).Last().LimitMB);
            for(int i=0;i<3;i++)Click(view,"ShareProfileUp");
            Assert.Equal(created.Id,SharingProfiles.Get(settings)[3].Id);
            Assert.Equal(rows[0].Id,SharingProfiles.Default(settings).Id);
            var menu=window.BuildShareMenuItems(settings).OfType<MenuItem>().ToArray();
            var more=menu.Single(m=>AutomationProperties.GetAutomationId(m)=="ShareMoreProfiles");
            Assert.Equal(SharingProfiles.Get(settings).Take(5).Select(p=>p.Name),menu.Take(5).Select(AutomationProperties.GetName));
            Assert.Equal(SharingProfiles.Get(settings).Skip(5).Select(p=>p.Name),more.Items.OfType<MenuItem>().Select(AutomationProperties.GetName));
            Assert.Contains(menu,m=>AutomationProperties.GetAutomationId(m)=="ShareCustomSize");
            Assert.DoesNotContain(menu,m=>AutomationProperties.GetAutomationId(m)=="SaveExportNew");
            order.SelectedIndex=0;Click(view,"ShareProfileDelete");
            Assert.Null(SharingProfiles.SelectedDefaultId(settings));
            Assert.NotEqual(rows[1].Id,SharingProfiles.Default(settings).Id);
            for(int remaining=order.Items.Count;remaining>1;remaining--)
            {
                order.SelectedIndex=remaining-1;Click(view,"ShareProfileDelete");
                Assert.Equal(remaining-1,order.Items.Count);
            }
            Assert.False(Find<Button>(view,"ShareProfileDelete").IsEnabled);
            menu=window.BuildShareMenuItems(settings).OfType<MenuItem>().ToArray();
            Assert.DoesNotContain(menu,m=>AutomationProperties.GetAutomationId(m)=="ShareMoreProfiles");
            Assert.Equal(4, menu.Length); // One real profile, Send to and custom size. Also direct clipboard sharing.
            Assert.Single(menu,m=>AutomationProperties.GetAutomationId(m)=="ShareClipboard");
            var send = menu.Single(m => AutomationProperties.GetAutomationId(m) == "ShareSendTo");
            Assert.Equal(new[] { "Clipboard", "X / Twitter", "TikTok", "Instagram", "YouTube", "YouTube Shorts", "Phone" },
                send.Items.OfType<MenuItem>().Select(AutomationProperties.GetName));
            var reopened=AppSettings.Parse(settings.ToJson());
            Assert.Equal(SharingProfiles.Get(settings),SharingProfiles.Get(reopened));
        }
        finally
        {
            (settings.ShareProfiles,settings.DefaultShareProfile,settings.ShareSizeMB,settings.RecordingEnabled)=before;
            typeof(NativeWindow).GetMethod("DisposeWindow",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(window,null);
        }
    });

    [Fact]
    public Task Theme_file_general_and_diagnostics_cards_use_real_state() => WithSettings(settings =>
    {
        var before = (settings.NativeDefaultEditorMode, settings.NativeDefaultExportAction,settings.GalleryEditorAutoplay);
        try
        {
            settings.GalleryEditorAutoplay=false;
            settings.NativeDefaultEditorMode = AppSettings.QuickEditDefault;
            settings.NativeDefaultExportAction = AppSettings.NewClipExport;
            var view = View();
            Find<RadioButton>(view, "DefaulteditormodeChoice:Advanced").IsChecked = true;
            Assert.Equal(AppSettings.AdvancedEditorMode, settings.NativeDefaultEditorMode);
            Find<ComboBox>(view, "Defaultexportaction").SelectedIndex = 1;
            Assert.Equal(AppSettings.ReplaceOriginalExport, settings.NativeDefaultExportAction);
            Assert.True(Find<RadioButton>(view, "DefaultexportactionChoice:Replace original").IsChecked);
            var autoplay=Find<ToggleButton>(view,"Autoplayeditorclips");
            Assert.False(autoplay.IsChecked);
            autoplay.IsChecked=true;Assert.True(settings.GalleryEditorAutoplay);
            autoplay.IsChecked=false;Assert.False(settings.GalleryEditorAutoplay);

            Assert.Equal(settings.RecordingEnabled ? "Enabled in settings" : "Off in settings",
                Find<TextBlock>(view, "DiagnosticsStatus:Capture").Text);
            Assert.Equal("Session-only settings", Find<TextBlock>(view, "DiagnosticsStatus:Capabilities").Text);

            string? theme = settings.Theme;
            Find<RadioButton>(view, "SettingsCategory:appearance").IsChecked = true;
            Arrange(view, 1212);
            var page = Find<StackPanel>(view, "SettingsPage");
            Assert.True(Bounds(Find<RadioButton>(view, "Theme:Dark"), page).Bottom <= Bounds(Find<Button>(view, "ImportThemeJson"), page).Top + 1);
            var expansion = Find<System.Windows.Controls.Primitives.ToggleButton>(view, "CustomThemeExpansion");
            Assert.False(expansion.IsChecked == true);
            expansion.IsChecked = true;
            view.ThemeFileAccess = new NativeThemeFileAccess(_ => {}, () => null, () => null, () => false, (_, _, _) => Task.FromResult(true));
            Find<TextBox>(view, "CustomThemeJson").Text = "{}";
            Click(view, "NewThemeJson");
            Assert.Contains("My theme", Find<TextBox>(view, "CustomThemeJson").Text);
            Assert.Equal(Visibility.Visible, Find<TextBlock>(view, "ThemeDraftStatus").Visibility);
            Assert.Equal(theme, settings.Theme);
            Arrange(view, 1212);
            Assert.True(Bounds(Find<Border>(view, "ThemeDraftPreview"), page).Bottom <= Bounds(Find<System.Windows.Controls.Primitives.ToggleButton>(view, "Denselayout"), page).Top + 1);
            Assert.False(Find<Expander>(view, "ThemeAdvancedJson").IsExpanded);
        }
        finally { (settings.NativeDefaultEditorMode, settings.NativeDefaultExportAction,settings.GalleryEditorAutoplay) = before; }
    });

    [Fact]
    public Task FB1203_actual_sharing_cards_render_while_held_and_reversed() => WithSettings(settings =>
    {
        var saved=(settings.ShareProfiles,settings.DefaultShareProfile,settings.ShareSizeMB,settings.RecordingEnabled);
        try
        {
            var a=new SharingProfile(Guid.NewGuid(),"Discord - 10 MB",10);
            var b=new SharingProfile(Guid.NewGuid(),"High quality - 50 MB",50);
            var c=new SharingProfile(Guid.NewGuid(),"Archive - 100 MB",100);
            settings.RecordingEnabled=false;
            settings.ShareProfiles=[a,b,c];settings.DefaultShareProfile=a.Id.ToString();settings.ShareSizeMB=10;
            var view=View();
            Find<RadioButton>(view,"SettingsCategory:sharing").IsChecked=true;
            var root=new System.Windows.Documents.AdornerDecorator{Child=view};
            using var source=new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Disposable sharing cards",1212,900){WindowStyle=0});
            source.RootVisual=root;
            Arrange(root,1212);
            var list=Find<ListBox>(view,"ShareProfileOrder");
            var rows=Enumerable.Range(0,3).Select(i=>(Row:(FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(i)!,Index:i)).ToArray();
            Assert.All(rows,row=>Assert.NotNull(row.Row));
            Rect card=Bounds(rows[1].Row,list), top=Bounds(rows[0].Row,list), bottom=Bounds(rows[2].Row,list);
            var grab=new Point(card.Right-14,card.Top+card.Height/2);
            void Frame(string phase)
            {
                string? dir=Environment.GetEnvironmentVariable("MUNINN_REORDER_EVIDENCE");
                if(string.IsNullOrEmpty(dir))return;
                Arrange(root,1212);
                var image=new RenderTargetBitmap(1212,900,96,96,PixelFormats.Pbgra32);
                image.Render(root);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
                using var file=File.Create(Path.Combine(dir,"sharing-"+phase+".png"));png.Save(file);
            }
            Frame("before");
            using var preview=new NativeLiveReorder.ReorderPreview(list,rows[1].Row,1,grab,animate:false);
            preview.Update(grab+new Vector(-12,5),rows);Frame("held-between");
            Assert.Equal(new Rect(card.Location+new Vector(0,5),card.Size),preview.LiftedBounds); Assert.Equal(preview.LiftedBounds,Bounds(rows[1].Row,list)); Assert.Equal(1d,rows[1].Row.Opacity);
            preview.Update(new Point(grab.X-8,bottom.Top+bottom.Height/2+1),rows);Frame("held-down");
            Assert.Equal(2,preview.Target);
            preview.Update(new Point(grab.X-8,top.Top+top.Height/2-1),rows.Skip(1));Frame("held-up");
            Assert.Equal(1,preview.Target);
            Assert.Equal(new[]{a,b,c},SharingProfiles.Get(settings));
            preview.Complete(NativeLiveReorder.EndReason.Escape,(_,_)=>throw new InvalidOperationException("Canceled drag persisted"),_=>{});
            Frame("canceled");
            Assert.Equal(new[]{a,b,c},SharingProfiles.GetPriorityOrder(settings));
        }
        finally{(settings.ShareProfiles,settings.DefaultShareProfile,settings.ShareSizeMB,settings.RecordingEnabled)=saved;}
    });

    [Fact]
    public Task Search_finds_rows_in_the_remaining_cards() => WithSettings(settings =>
    {
        var view = View();
        var search = Find<TextBox>(view, "SettingsSearch");
        foreach (var (query, id) in new[]
        {
            ("Audio routing", "AudioRouteChoice:Simple"), ("Keep deleted clips", "Trashretention"), ("Default profile", "ShareProfileOrder"),
            ("Export JSON", "ExportThemeJson"), ("External player", "ExternalPlayerPreferences"), ("Shortcut guide", "KeysSearch"),
        })
        {
            search.Text = query;
            Arrange(view, 1212);
            Assert.True(VisibleLayout(Find<FrameworkElement>(view, id)), query);
            Assert.False(VisibleLayout(Find<TextBlock>(view, "DiagnosticsStatus:Protocol")), query);
        }
    });

    [Fact]
    public void Columns_reflow_without_orphans()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var panel = new NativeSettingsColumnsPanel { MinColumnWidth = 100, MaxColumns = 6, ColumnGap = 8 };
                Assert.Equal(6, panel.Columns(900, 6));
                Assert.Equal(1, panel.Columns(80, 6));
                Assert.Equal(2, panel.Columns(900, 2));
                Assert.Equal(3, panel.Columns(424, 9)); // four columns would leave one orphan
                Assert.Equal(6, panel.Columns(double.PositiveInfinity, 9));
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public Task Setup_card_presents_the_nine_persisted_stages_without_changing_them() => Sta(() =>
    {
        Assert.Equal(9, SettingsView.GuideSteps.Length);
        var settings = new AppSettings { GuidedSetupStep = 2, BufferSeconds = 120, RecordFps = 60, ClipsFolder = @"X:\fixture" };
        var card = new NativeSettingsView.SetupGuideCard();
        string Text(string id) => Find<TextBlock>(card, id).Text;
        var progress = Find<UniformGrid>(card, "NativeSetupProgress");
        var review = Find<NativeSettingsColumnsPanel>(card, "NativeSetupReview");
        Assert.Equal(NativeSettingsView.NativeGuideStages.Length, progress.Children.Count);

        card.Show(settings, 2, active: false, busy: false);
        Assert.Equal("Recording setup", Text("NativeSetupTitle"));
        Assert.Equal("Resume setup", card.Start.Content);
        Assert.Equal(Visibility.Collapsed, card.Next.Visibility);
        Assert.Equal(Visibility.Collapsed, progress.Visibility);

        Assert.Equal(new[] { 6, 5, 9, 0, 10, 11, 4, 3, 2, 8 }, NativeSettingsView.NativeGuideStages);
        int count = NativeSettingsView.NativeGuideStages.Length;
        for (int index = 0; index < count; index++)
        {
            int step=NativeSettingsView.NativeGuideStages[index];
            card.Show(settings, step, active: true, busy: false);
            Assert.Equal($"Step {index + 1} of {count}", Text("NativeSetupPosition"));
            Assert.Equal(NativeSettingsView.GuideWords(step).Title, Text("NativeSetupTitle"));
            Assert.Equal(index > 0, card.Back.IsEnabled);
            Assert.Equal(Visibility.Collapsed, review.Visibility);
            Assert.Equal(step == 8 ? "Review and finish" : $"Next: {NativeSettingsView.GuideWords(NativeSettingsView.NativeGuideStages[index + 1]).Title}", card.Next.Content);
            Assert.Equal(Visibility.Collapsed, card.Start.Visibility);
        }
        card.Show(settings, 8, active: true, busy: false, summary: true);
        Assert.Equal(Visibility.Visible, review.Visibility);
        Assert.Equal("Enable recording and finish", card.Next.Content);
        Assert.True(card.Back.IsEnabled);
        var values = Walk(review).OfType<TextBlock>().Select(t => t.Text).ToArray();
        Assert.Contains(@"X:\fixture", values);
        Assert.Contains("2 minutes", values);

        Assert.Contains("Desktop audio", values);
        settings.UseAudioEndpoints = true;
        var firstTile = review.Children[0];
        settings.BufferSeconds = 60;
        card.Show(settings, 8, active: true, busy: true, summary: true);
        Assert.Same(firstTile, review.Children[0]);
        Assert.Contains("Video only", Walk(review).OfType<TextBlock>().Select(t => t.Text));
        Assert.Contains("1 minute", Walk(review).OfType<TextBlock>().Select(t => t.Text));
        Assert.False(card.Next.IsEnabled || card.Back.IsEnabled || card.Pause.IsEnabled);
        Assert.Equal(2, settings.GuidedSetupStep);
        Assert.False(settings.ReplayOnboardingCompleted);
        foreach (string theme in new[] { "Dark", "Light" })
        {
            var styled = new NativeSettingsView.SetupGuideCard();
            ApplyTheme(styled, theme);
            styled.Show(settings, 8, active: true, busy: false, summary: true);
            foreach (int width in new[] { 520, 780 })
            {
                styled.Measure(new Size(width, 900));
                styled.Arrange(new Rect(0, 0, width, styled.DesiredSize.Height));
                styled.UpdateLayout();
                Assert.True(styled.DesiredSize.Height is > 80 and < 520, styled.DesiredSize.ToString());
                Assert.True(Bounds(styled.Back, styled).Right <= Bounds(styled.Next, styled).Left);
                Render(styled, $"setup-final-{theme}-{width}", width, (int)Math.Ceiling(styled.DesiredSize.Height));
            }
        }
    });
}
