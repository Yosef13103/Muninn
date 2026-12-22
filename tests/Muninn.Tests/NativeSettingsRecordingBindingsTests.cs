using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Muninn.NativeUi;
using Muninn.Recording;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;

namespace Muninn.Tests;

public sealed partial class NativeSettingsPresentationTests
{
    [Fact]
    public Task Window_permission_updates_the_existing_tiles_without_changing_capture_source() => WithSettings(_ =>
    {
        var view = View();
        var choices = NativeSettingsView.GameMethods(true);
        Assert.Equal(new[] { "Automatic", "OBS", "WGC", "DXGI" }, choices.Select(c => c.Label));
        Assert.Equal("Window only", choices[2].Hint);
        Assert.Equal(new[] { "Automatic", "OBS", "DXGI" }, NativeSettingsView.GameMethods(false).Select(c => c.Label));
        var picker = new ComboBox();
        foreach (var c in choices) picker.Items.Add(new ComboBoxItem { Tag = c.Value, Content = c.Label });
        picker.SelectedIndex = 3;
        var tiles = view.ChoiceTiles(picker, "GameCaptureMethodChoice", "Game capture",
            choices.Select(c => (c.Value.ToString(), c.Label, c.Hint)).ToArray(), 155, 4);
        var wgc = (System.Windows.Controls.RadioButton)tiles.Children[2];
        int changes = 0;
        picker.SelectionChanged += (_, _) => changes++;
        NativeSettingsView.SetWindowCaptureAvailable(picker, tiles, false);
        Assert.Equal(Visibility.Collapsed, wgc.Visibility);
        Assert.False(wgc.IsEnabled);
        NativeSettingsView.SetWindowCaptureAvailable(picker, tiles, true);
        Assert.Equal(Visibility.Visible, wgc.Visibility);
        Assert.True(wgc.IsEnabled);
        Assert.Equal(3, picker.SelectedIndex);
        Assert.Equal(0, changes);
        wgc.IsChecked = true;
        Assert.Equal(AutomaticGameCaptureSource.GameWindowOnly, ((ComboBoxItem)picker.SelectedItem).Tag);
        NativeSettingsView.SetWindowCaptureAvailable(picker, tiles, false);
        Assert.False(wgc.IsEnabled);
        Assert.Equal(1, changes);
    });

    [Fact]
    public Task Encoder_panel_reads_automatically_and_only_rechecks_on_request() => WithSettings(_ =>
    {
        var saved = new RecordingEncoderPreferences("", CaptureEngine.NvencSpeed.BalancedP4);
        int reads = 0, checks = 0;
        var cap = RecordingEncoderCapabilities.Create(saved, new HashSet<string> { "hevc_qsv" }, null);
        var panel = View().CreateEncoderPanel(() => saved, () => true, () => false,
            () => { reads++; return Task.FromResult(cap); }, (_, _) => throw new InvalidOperationException(),
            () => throw new InvalidOperationException(), () => { checks++; return Task.FromResult(cap); });
        panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Assert.True(Find<ComboBox>(panel, "RecordingEncoder").IsEnabled);
        Assert.Equal("hevc_qsv", cap.ResolvedGlobalEncoder);
        Assert.Equal((1, 0), (reads, checks));
        Click(panel, "RefreshRecordingEncoders");
        Assert.Equal((1, 1), (reads, checks));
    });

    private static void Pick<T>(DependencyObject root, string id, T value)
    {
        var picker = Find<ComboBox>(root, id);
        picker.SelectedIndex = picker.Items.Cast<ComboBoxItem>().ToList().FindIndex(item => Equals(item.Tag, value));
        Assert.True(picker.SelectedIndex >= 0, id);
    }
    private static string Status(DependencyObject root, string id) => Find<TextBlock>(root, id).Text;
    private static void ToggleClick(DependencyObject root, string id, bool value)
    {
        var toggle = Find<ToggleButton>(root, id);
        Assert.True(toggle.IsEnabled, id);
        toggle.IsChecked = value;
        toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    // Exercise the actual binding controls in a native, themed card without a
    // visible HWND, owner profile, or an actual recorder.
    private static void RenderRecordingCard(FrameworkElement panel, string theme, string name, int width, params string[] ids)
    {
        var card = new Border { Child = panel, Margin = new Thickness(16), Padding = new Thickness(16, 12, 16, 12),
            CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1) };
        var root = new Border { Child = card };
        ApplyTheme(root, theme);
        root.SetResourceReference(Border.BackgroundProperty, "Panel");
        card.SetResourceReference(Border.BackgroundProperty, "Raised");
        card.SetResourceReference(Border.BorderBrushProperty, "Line");
        root.Measure(new Size(width, double.PositiveInfinity));
        int height = Math.Max(1, (int)Math.Ceiling(root.DesiredSize.Height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
        foreach (string id in ids)
        {
            var control = Find<FrameworkElement>(panel, id);
            var bounds = Bounds(control, root);
            Assert.True(VisibleLayout(control) && bounds.Left >= 0 && bounds.Right <= width + 1 && bounds.Bottom <= height + 1,
                $"{name}/{id}: {bounds}, {width} x {height}");
        }
        Render(root, name, width, height);
        card.Child = null;
    }

    [Fact]
    public Task Encoder_binding_checks_capabilities_warns_and_reads_back_exact_preference() => WithSettings(_ =>
    {
        var saved = new RecordingEncoderPreferences("unsupported-old", CaptureEngine.NvencSpeed.BalancedP4);
        HashSet<string> supported = ["h264_nvenc", "h264_qsv"];
        int reads = 0, requests = 0, confirmations = 0;
        bool admitted = true, confirm = false, active = true;
        RecordingEncoderPreferences? sentExpected = null, sentRequested = null;
        var view = View();
        var panel = view.CreateEncoderPanel(() => saved, () => admitted, () => active,
            () => { reads++; return Task.FromResult(RecordingEncoderCapabilities.Create(saved, supported, active ? "h264_qsv" : null)); },
            (expected, requested) =>
            {
                requests++;
                sentExpected = expected; sentRequested = requested;
                if (expected != saved) return Task.FromResult(RecordingPreferenceResult.Rejected("Settings changed; refresh before applying."));
                saved = requested;
                return Task.FromResult(RecordingPreferenceResult.Success);
            }, () => { confirmations++; return Task.FromResult(confirm); });

        Assert.Equal(0, reads);
        Assert.False(Find<ComboBox>(panel, "RecordingEncoder").IsEnabled);
        Assert.False(Find<ComboBox>(panel, "NVENCpreset").IsEnabled);
        Click(panel, "RefreshRecordingEncoders");
        Assert.Equal(1, reads);
        Assert.Contains("fallback", Status(panel, "RecordingEncoderCapability"));
        Assert.False(((ComboBoxItem)Find<ComboBox>(panel, "RecordingEncoder").SelectedItem).IsEnabled);
        Assert.Contains("game override", Status(panel, "RecordingEncoderActive"));
        Assert.False(Find<ComboBox>(panel, "NVENCpreset").IsEnabled);
        RenderRecordingCard(panel, "Onyx", "w04-encoder-fallback-onyx", 720,
            "RecordingEncoder", "NVENCpreset", "RecordingEncoderCapability");
        Pick(panel, "RecordingEncoder", "h264_nvenc");
        Click(panel, "ApplyRecordingEncoder");
        Assert.Equal(1, confirmations);
        Assert.Equal(0, requests);
        Assert.Equal("unsupported-old", saved.EncoderId);
        Assert.Contains("cancelled", Status(panel, "RecordingEncoderResult"));
        Pick(panel, "RecordingEncoder", "h264_nvenc");
        confirm = true;
        Click(panel, "ApplyRecordingEncoder");
        Assert.Equal("unsupported-old", sentExpected!.EncoderId);
        Assert.Equal("h264_nvenc", sentRequested!.EncoderId);
        Assert.Equal(CaptureEngine.NvencSpeed.BalancedP4, sentRequested.Preset);
        Assert.Equal(2, reads);
        Assert.True(Find<ComboBox>(panel, "NVENCpreset").IsEnabled);
        Pick(panel, "NVENCpreset", CaptureEngine.NvencSpeed.FasterP3);
        saved = saved with { EncoderId = "h264_qsv" }; // external preference changes after selection
        Click(panel, "ApplyNvencPreset");
        Assert.Equal("h264_nvenc", sentExpected!.EncoderId);
        Assert.Equal("h264_qsv", saved.EncoderId);
        Assert.Equal(CaptureEngine.NvencSpeed.BalancedP4, saved.Preset);
        Assert.Contains("Settings changed", Status(panel, "RecordingEncoderResult"));
        Assert.False(Find<ComboBox>(panel, "NVENCpreset").IsEnabled);
        Assert.Equal("h264_qsv", ((ComboBoxItem)Find<ComboBox>(panel, "RecordingEncoder").SelectedItem).Tag);
        RenderRecordingCard(panel, "Dark", "w04-encoder-rejected-dark", 720,
            "RecordingEncoder", "NVENCpreset", "RefreshRecordingEncoders", "ApplyRecordingEncoder", "ApplyNvencPreset");
        RenderRecordingCard(panel, "Light", "w04-encoder-rejected-light-narrow", 480,
            "RecordingEncoder", "NVENCpreset", "RefreshRecordingEncoders", "ApplyRecordingEncoder", "ApplyNvencPreset");
        admitted = false;
        Click(panel, "RefreshRecordingEncoders");
        Assert.Equal(3, reads);
        Assert.Equal(2, requests);
    });

    [Fact]
    public Task Camera_binding_uses_exact_identity_and_requires_hide_after_rejected_change() => WithSettings(_ =>
    {
        var saved = new CameraOptions { DeviceId = "missing", DeviceName = "Saved camera", Enabled = false };
        CaptureEngine.CameraDevice[] devices = [new("fixture-a", "Fixture Camera"), new("fixture-b", "Fixture Camera")];
        int reads = 0, requests = 0, previewReads = 0;
        bool admitted = true, reject = false;
        CameraOptions? sentExpected = null, sentRequested = null;
        var view = View();
        var panel = view.CreateCameraPanel(() => saved, () => admitted, () => false,
            () => { reads++; return Task.FromResult(RecordingCameraCapabilities.Create(saved, devices, saved.PreferenceStatus)); },
            (expected, requested) =>
            {
                requests++; sentExpected = expected; sentRequested = requested;
                if (reject || expected != saved) return Task.FromResult(RecordingPreferenceResult.Rejected("Camera settings changed; refresh before applying."));
                var selected = devices.FirstOrDefault(d => d.Id == requested.DeviceId);
                saved = requested with { DeviceName = requested.DeviceId == null ? null : selected.Name ?? saved.DeviceName };
                return Task.FromResult(RecordingPreferenceResult.Success);
            }, (_, _) => { previewReads++; return new(CameraStatus.Off); }, () => {});

        Assert.Equal(0, reads);
        Assert.DoesNotContain(Walk(panel),e=>AutomationProperties.GetAutomationId(e) is "ApplyRecordingCameraDevice" or "RecordingCameraVisible" or "RecordingCameraHide" or "RecordingCameraOff");
        Assert.False(Find<ComboBox>(panel, "RecordingCameraDevice").IsEnabled);
        Assert.False(Find<ToggleButton>(panel, "Recordcamerawithclips").IsEnabled);
        Assert.False(Find<Button>(panel, "RecordingCameraPreviewToggle").IsEnabled);
        Assert.Contains("availability unknown", ((ComboBoxItem)Find<ComboBox>(panel, "RecordingCameraDevice").SelectedItem).Content.ToString());
        Click(panel, "RefreshRecordingCameras");
        Assert.Equal(1, reads);
        Assert.Contains("disconnected", ((ComboBoxItem)Find<ComboBox>(panel, "RecordingCameraDevice").SelectedItem).Content.ToString());
        RenderRecordingCard(panel, "Custom", "w04-camera-disconnected-custom", 720,
            "RecordingCameraDevice", "Recordcamerawithclips", "RecordingCameraInventory");
        Pick(panel, "RecordingCameraDevice", "fixture-b");
        Assert.Contains("(2)", ((ComboBoxItem)Find<ComboBox>(panel, "RecordingCameraDevice").SelectedItem).Content.ToString());
        Assert.Equal("missing", sentExpected!.DeviceId);
        Assert.Equal("fixture-b", sentRequested!.DeviceId);
        Assert.Null(sentRequested.DeviceName);
        Assert.Equal("Fixture Camera", saved.DeviceName);
        Assert.False(saved.Enabled);
        ToggleClick(panel, "Recordcamerawithclips", true);
        Assert.True(saved.Enabled);
        Assert.True(saved.Visible);
        Assert.Equal("fixture-b", saved.DeviceId);
        Assert.Equal(1, reads); // transaction readback is not a hidden enumeration
        var width = Find<System.Windows.Controls.TextBox>(panel, "CameraLayoutWidth");
        width.Text = "960"; // half of the 1920 px reference canvas
        width.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
        Assert.Equal(.5, saved.Width);
        Assert.True(saved.X + saved.Width <= 1);
        reject = true;
        ToggleClick(panel, "Mirrorcamera", true);
        Assert.False(saved.Mirror);
        Assert.False(Find<ToggleButton>(panel, "Mirrorcamera").IsChecked);
        Assert.Contains("suspended", Status(panel, "RecordingCameraStatus"));
        Assert.Contains("Camera settings changed", Status(panel, "RecordingCameraResult"));
        Assert.False(Find<ComboBox>(panel, "RecordingCameraDevice").IsEnabled);
        Assert.True(Find<ToggleButton>(panel, "Recordcamerawithclips").IsEnabled);
        reject = false;
        ToggleClick(panel, "Recordcamerawithclips", false);
        Assert.False(saved.Enabled);
        Assert.Contains("off", Status(panel, "RecordingCameraStatus"));
        Click(panel, "RefreshRecordingCameras");
        Assert.True(Find<ToggleButton>(panel, "Recordcamerawithclips").IsEnabled);
        ToggleClick(panel, "Recordcamerawithclips", true);
        Assert.True(saved.Visible);
        RenderRecordingCard(panel, "Dark", "w04-camera-verified-dark", 720,
            "RecordingCameraDevice", "Recordcamerawithclips", "RecordingCameraPreviewToggle");
        RenderRecordingCard(panel, "Light", "w04-camera-verified-light-narrow", 480,
            "RecordingCameraDevice", "Recordcamerawithclips", "RecordingCameraPreviewToggle");
        Assert.Equal(0, previewReads);
        admitted = false;
        Click(panel, "RefreshRecordingCameras");
        Assert.Equal(2, reads);
        Assert.Equal(6, requests);
    });

    [Fact]
    public Task Camera_preview_reuses_only_bounded_synthetic_buffers_and_revokes_pixels() => Sta(() =>
    {
        bool admitted = true;
        CameraStatus status = CameraStatus.Live;
        byte[]? previous = null;
        int calls = 0;
        var preview = new NativeRecordingCameraPreview((pixels, info) =>
        {
            Assert.NotNull(pixels); Assert.NotNull(info);
            Assert.Equal(CaptureEngine.CameraPreviewCapacity, pixels.Length);
            Assert.Equal(4, info.Length);
            if (calls == 1) Assert.Same(previous, pixels);
            calls++;
            previous = pixels;
            Array.Fill(pixels, (byte)42);
            return new(status, 160, 120, 1920, 1080);
        });
        var options = new CameraOptions { Enabled = true, Visible = true, DeviceId = "fixture", Width = .3, Height = .2, Crop = true, Mirror = true };
        Assert.True(preview.Poll(() => admitted, options));
        var bitmap = preview.Image.Source;
        Assert.NotNull(bitmap);
        Assert.True(preview.Poll(() => admitted, options));
        Assert.Same(bitmap, preview.Image.Source);
        Assert.Equal(Stretch.UniformToFill, preview.Image.Stretch);
        Assert.Equal(-1, ((ScaleTransform)preview.Image.RenderTransform).ScaleX);
        Assert.Equal(1920d * .3 / (1080d * .2), preview.Image.Width / preview.Image.Height, 8);
        status = CameraStatus.Waiting;
        Assert.False(preview.Poll(() => admitted, options));
        Assert.Null(preview.Image.Source);
        Assert.Equal(Visibility.Collapsed, preview.Image.Visibility);
        Assert.All(previous!, b => Assert.Equal((byte)0, b));
        admitted = false;
        Assert.False(preview.Poll(() => admitted, options));
        Assert.Equal(3, calls);
        admitted = true;
        status = CameraStatus.Live;
        Assert.False(preview.Poll(() => admitted, options with { Enabled = false }));
        Assert.Equal(3, calls);
        int checks = 0;
        Assert.False(preview.Poll(() => ++checks == 1, options)); // revoked during the native read
        Assert.Equal(4, calls);
        Assert.Equal(CameraStatus.Off, preview.LastStatus);
        Assert.Null(preview.Image.Source);
        Assert.All(previous!, b => Assert.Equal((byte)0, b));
    });
    [Fact]
    public Task Camera_preview_format_is_available_only_with_an_admitted_live_frame() => Sta(() =>
    {
        var options = new CameraOptions { Enabled = true, DeviceId = "fixture" };
        bool waiting = true;
        var preview = new NativeRecordingCameraPreview((_, _) => waiting
            ? new(CameraStatus.Waiting, AwaitingRecording: true)
            : new(CameraStatus.Live, 320, 179, 1920, 1080, 641, 360));
        preview.BeginRequest(options, 0);
        Assert.False(preview.PollRequested(() => true, options, 1));
        Assert.True(preview.AwaitingRecording);
        Assert.Equal(0, preview.Frame.FormatWidth);

        waiting = false;
        Assert.True(preview.PollRequested(() => true, options, 2));
        Assert.False(preview.AwaitingRecording);
        Assert.Equal((641, 360), (preview.Frame.FormatWidth, preview.Frame.FormatHeight));
        Assert.Contains("641 × 360", preview.Description);

        Assert.False(preview.PollRequested(() => false, options, 3));
        Assert.False(preview.Requested);
        Assert.Equal(0, preview.Frame.FormatWidth);
        Assert.Null(preview.Image.Source);
    });

    [Fact]
    public Task Camera_explicit_preview_waits_for_fresh_frames_and_never_retains_stale_pixels()=>Sta(()=>
    {
        var options=new CameraOptions{Enabled=true,Visible=true,DeviceId="fixture",Width=.3,Height=.2};
        var status=CameraStatus.Waiting;bool admitted=true;byte[]? scratch=null;int reads=0;
        var preview=new NativeRecordingCameraPreview((pixels,info)=>
        {
            scratch=pixels;reads++;
            Assert.NotNull(pixels);Array.Fill(pixels,(byte)0);
            for(int i=0;i<32*16*4;i+=4){pixels[i]=12;pixels[i+1]=88;pixels[i+2]=222;pixels[i+3]=255;}
            return new(status,32,16,1920,1080);
        });
        preview.BeginRequest(options,100);
        Assert.False(preview.PollRequested(()=>admitted,options,100));
        Assert.True(preview.Requested);Assert.Null(preview.Image.Source);
        Assert.All(scratch!,b=>Assert.Equal((byte)0,b));
        status=CameraStatus.Live;
        Assert.True(preview.PollRequested(()=>admitted,options,225));
        var bmp=Assert.IsType<System.Windows.Media.Imaging.WriteableBitmap>(preview.Image.Source);
        var copied=new byte[32*16*4];bmp.CopyPixels(copied,32*4,0);
        Assert.Equal(new byte[]{12,88,222,255},copied.Take(4));
        var original=preview.Image.Source;
        status=CameraStatus.Waiting;
        Assert.False(preview.PollRequested(()=>admitted,options,350));
        Assert.True(preview.Requested);Assert.Null(preview.Image.Source);
        Assert.All(scratch!,b=>Assert.Equal((byte)0,b));
        status=CameraStatus.Live;
        Assert.True(preview.PollRequested(()=>admitted,options,475));
        Assert.NotSame(original,preview.Image.Source);
        status=CameraStatus.Waiting;
        Assert.False(preview.PollRequested(()=>admitted,options,475+NativeRecordingCameraPreview.WaitLimitMs));
        Assert.False(preview.Requested);Assert.Null(preview.Image.Source);
        var before=reads;status=CameraStatus.Live;
        Assert.False(preview.PollRequested(()=>admitted,options,6000));Assert.Equal(before,reads);
        preview.BeginRequest(options,6100);
        Assert.False(preview.PollRequested(()=>admitted,options with{DeviceId="replacement"},6200));
        Assert.False(preview.Requested);Assert.Equal(before,reads);
        preview.BeginRequest(options,6300);
        int admission=0;
        Assert.False(preview.PollRequested(()=>++admission<3,options,6400)); // revoked during read
        Assert.False(preview.Requested);Assert.Null(preview.Image.Source);Assert.All(scratch!,b=>Assert.Equal((byte)0,b));
        preview.BeginRequest(options,6500);status=CameraStatus.Unavailable;
        Assert.False(preview.PollRequested(()=>true,options,6600));Assert.False(preview.Requested);
    });

    [Fact]
    public Task Camera_semantic_warning_and_error_use_theme_ink_and_distinct_vector_marks()=>Sta(()=>
    {
        foreach(string theme in new[]{"Dark","Light","Onyx","Custom"})
        {
            var warning=new NativeCameraNotice("BetaCameraWarning");var error=new NativeCameraNotice("BetaCameraError");
            var panel=new StackPanel();panel.Children.Add(warning);panel.Children.Add(error);
            ApplyTheme(panel,theme);warning.Show("Waiting for camera frame",warning:true);error.Show("Camera unavailable",error:true);
            var wt=Find<TextBlock>(warning,"BetaCameraWarning");var et=Find<TextBlock>(error,"BetaCameraError");
            Assert.Equal("Warning",AutomationProperties.GetItemStatus(wt));Assert.Equal("Error",AutomationProperties.GetItemStatus(et));
            Assert.Equal(((SolidColorBrush)panel.FindResource("Warn")).Color,((SolidColorBrush)wt.Foreground).Color);
            Assert.Equal(((SolidColorBrush)panel.FindResource("Err")).Color,((SolidColorBrush)et.Foreground).Color);
            var wm=Walk(warning).OfType<System.Windows.Shapes.Path>().Single();var em=Walk(error).OfType<System.Windows.Shapes.Path>().Single();
            Assert.NotEqual(wm.Data.ToString(),em.Data.ToString());
            panel.Measure(new Size(440,300));panel.Arrange(new Rect(0,0,440,panel.DesiredSize.Height));panel.UpdateLayout();
            Render(panel,"beta-camera-notices-"+theme,440,(int)Math.Ceiling(panel.DesiredSize.Height));
            warning.Show("");Assert.Equal(Visibility.Collapsed,warning.Visibility);
        }
    });

    [Fact]
    public Task Protected_recording_settings_are_static_and_do_not_write_encoder_or_probe_camera() => WithSettings(settings =>
    {
        var oldEncoder = settings.RecordEncoder;
        var oldPreset = settings.NvencPreset;
        try
        {
            settings.RecordEncoder = "h264_nvenc";
            settings.NvencPreset = CaptureEngine.NvencSpeed.FasterP3;
            settings.Camera = new CameraOptions { DeviceId = "fixture-only", DeviceName = "Fixture camera" };
            var view = View();
            Assert.False(Find<ComboBox>(view, "NVENCpreset").IsEnabled);
            Assert.False(Find<Button>(view, "SettingsUnavailable:Hardwarecheck").IsEnabled);
            Assert.DoesNotContain(Walk(view).OfType<Button>(), b => AutomationProperties.GetAutomationId(b) == "RefreshRecordingCameras");
            Assert.DoesNotContain(Walk(view).OfType<Button>(), b => AutomationProperties.GetAutomationId(b) == "RefreshRecordingEncoders");
            Pick(view, "NVENCpreset", CaptureEngine.NvencSpeed.BalancedP4);
            Assert.Equal("h264_nvenc", settings.RecordEncoder);
            Assert.Equal(CaptureEngine.NvencSpeed.FasterP3, settings.NvencPreset);
            Assert.False(settings.Camera.Enabled);
        }
        finally
        {
            settings.RecordEncoder = oldEncoder;
            settings.NvencPreset = oldPreset;
        }
    });

    [Fact]
    public Task Pending_recording_operation_blocks_other_binding_and_releases_after_failure() => WithSettings(_ =>
    {
        var oldContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            var encoderSaved = new RecordingEncoderPreferences("h264_nvenc", CaptureEngine.NvencSpeed.BalancedP4);
            var cameraSaved = new CameraOptions();
            var check = new TaskCompletionSource<RecordingEncoderCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);
            int cameraReads = 0, cameraWrites = 0;
            var view = View();
            var encoder = view.CreateEncoderPanel(() => encoderSaved, () => true, () => false, () => check.Task,
                (_, _) => throw new InvalidOperationException("Unexpected encoder write"), () => Task.FromResult(true));
            var camera = view.CreateCameraPanel(() => cameraSaved, () => true, () => false,
                () => { cameraReads++; return Task.FromResult(RecordingCameraCapabilities.Create(cameraSaved, [], cameraSaved.PreferenceStatus)); },
                (_, _) => { cameraWrites++; return Task.FromResult(RecordingPreferenceResult.Success); },
                (_, _) => throw new InvalidOperationException("Unexpected preview read"), () => {});
            Click(encoder, "RefreshRecordingEncoders");
            Assert.False(Find<Button>(encoder, "RefreshRecordingEncoders").IsEnabled);
            Assert.False(Find<Button>(camera, "RefreshRecordingCameras").IsEnabled);
            Assert.False(Find<ToggleButton>(camera, "Recordcamerawithclips").IsEnabled);
            Click(camera, "RefreshRecordingCameras");
            Find<ToggleButton>(camera, "Recordcamerawithclips").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal(0, cameraReads);
            Assert.Equal(0, cameraWrites);
            check.SetException(new InvalidOperationException("Synthetic capability failure"));
            var frame = new DispatcherFrame();
            var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            timeout.Tick += (_, _) => { timeout.Stop(); frame.Continue = false; };
            var refresh = Find<Button>(encoder, "RefreshRecordingEncoders");
            refresh.IsEnabledChanged += (_, _) => { if (refresh.IsEnabled) frame.Continue = false; };
            timeout.Start();
            if (!refresh.IsEnabled) Dispatcher.PushFrame(frame);
            timeout.Stop();
            Assert.True(refresh.IsEnabled);
            Assert.True(Find<Button>(camera, "RefreshRecordingCameras").IsEnabled);
            Assert.Contains("could not be confirmed", Status(encoder, "RecordingEncoderResult"));
            Click(camera, "RefreshRecordingCameras");
            Assert.Equal(1, cameraReads);
            Assert.Equal(0, cameraWrites);
        }
        finally { SynchronizationContext.SetSynchronizationContext(oldContext); }
    });

    [Fact]
    public Task Settings_camera_preview_uses_selected_canvas_without_recording_consent() => Sta(() =>
    {
        var options = new CameraOptions { DeviceId = "selected", Enabled = false };
        int reads = 0;
        var preview = new NativeRecordingCameraPreview((pixels, info) =>
        {
            reads++;
            return new(CameraStatus.Live, 320, 180, FormatWidth: 1280, FormatHeight: 720, SettingsOnly: true);
        }, true, () => new CameraCanvas(1920, 1080));
        preview.BeginRequest(options, 0);
        Assert.True(preview.PollRequested(() => true, options, 1));
        Assert.Equal(1920, preview.Frame.CanvasWidth);
        Assert.Equal(1280, preview.Frame.FormatWidth);
        Assert.True(preview.PollRequested(() => true, options with { Crop = true }, 2));
        Assert.False(preview.PollRequested(() => true, options with { DeviceId = "other" }, 3));
        Assert.False(preview.Requested);
        Assert.Null(preview.Image.Source);
        Assert.Equal(2, reads);
    });
}
