using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QuickClip.NativeUi;
using QuickClip.Recording;
using Button = System.Windows.Controls.Button;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace QuickClip.Tests;

// The actual camera controls over fake recorder seams: no devices, capture, dialogs or HWND.
public sealed partial class NativeSettingsPresentationTests
{
    private sealed class CameraFixture
    {
        internal CameraOptions Saved = new() { DeviceId = "fixture", DeviceName = "Fixture camera" };
        internal readonly List<(CameraOptions Expected, CameraOptions Requested)> Requests = [];
        internal bool Admitted = true, Reject;
        internal int Inventory, PreviewReads, DisplayReads, Picks;
        internal MonitorInfo? Display;
        internal string? Picture;
        internal FrameworkElement Panel = null!;

        internal CameraFixture Build(NativeSettingsView view, int width = 932)
        {
            CaptureEngine.CameraDevice[] devices = [new("fixture", "Fixture camera")];
            Panel = view.CreateCameraPanel(() => Saved, () => Admitted, () => false,
                () => { Inventory++; return Task.FromResult(RecordingCameraCapabilities.Create(Saved, devices, Saved.PreferenceStatus)); },
                (expected, requested) =>
                {
                    Requests.Add((expected, requested));
                    if (Reject || expected != Saved) return Task.FromResult(RecordingPreferenceResult.Rejected("Could not apply camera settings."));
                    Saved = requested;
                    return Task.FromResult(RecordingPreferenceResult.Success);
                }, (_, _) => { PreviewReads++; return new(CameraStatus.Off); }, () => { },
                new NativeSettingsView.NativeCameraHost
                {
                    ReadDisplay = () => { DisplayReads++; return Task.FromResult(Display); },
                    PickPicture = _ => { Picks++; return Picture; },
                });
            LayOut(width);
            return this;
        }

        internal void LayOut(int width = 932)
        {
            if (Panel.Resources.MergedDictionaries.Count == 0) ApplyTheme(Panel, "Dark");
            Panel.Measure(new Size(width, double.PositiveInfinity));
            Panel.Arrange(new Rect(0, 0, width, Panel.DesiredSize.Height));
            Panel.UpdateLayout();
        }

        internal T Get<T>(string id) where T : DependencyObject => Find<T>(Panel, id);
        internal NativeCameraSample Composition => Get<NativeCameraSample>("CameraLayoutSample");
        internal Thumb Move => Get<Thumb>("CameraPipMove");
        internal Thumb Resize => Get<Thumb>("CameraPipResize");
        internal string Text(string id) => Get<TextBlock>(id).Text;
        internal bool IsError(string id) => AutomationProperties.GetItemStatus(Get<TextBlock>(id)) == "Error";
        internal void Press(string id) => Get<Button>(id).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        internal void Choose(string id) => Get<RadioButton>(id).IsChecked = true;
        internal void Type(string id, string value)
        {
            var box = Get<TextBox>(id);
            box.Text = value;
            box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
        }
        internal void Drag(Thumb thumb, bool canceled, params (double X, double Y)[] moves)
        {
            thumb.RaiseEvent(new DragStartedEventArgs(0, 0));
            // Synthetic drags must not inherit Shift/Alt from the owner's desktop.
            var drag = typeof(NativeCameraSample).GetMethod("Drag", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            foreach (var (x, y) in moves)
                drag.Invoke(Composition, new object[] { thumb, x, y, System.Windows.Input.ModifierKeys.None });
            thumb.RaiseEvent(new DragCompletedEventArgs(0, 0, canceled));
        }
        internal Size Scene => Composition.CanvasRenderSize;
    }

    private static readonly CameraCanvas ReferenceCanvas = new(1920, 1080);

    private static void PumpUntil(Func<bool> done)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        var limit = DateTime.UtcNow.AddSeconds(10);
        timer.Tick += (_, _) => { if (done() || DateTime.UtcNow > limit) frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        Assert.True(done());
    }

    [Fact]
    public Task Camera_drag_writes_once_on_drop_snaps_flush_and_reports_pixels_while_moving() => WithSettings(_ =>
    {
        var camera = new CameraFixture().Build(View());
        var scene = camera.Scene;
        Assert.InRange(scene.Width, 300, 460);
        Assert.Equal(scene.Width * 9d / 16, scene.Height, 0);
        Assert.Contains("0 px from right · 0 px from bottom · 499 × 281 px", camera.Text("CameraPlacement"));

        camera.Move.RaiseEvent(new DragStartedEventArgs(0, 0));
        camera.Move.RaiseEvent(new DragDeltaEventArgs(-scene.Width * .2, -scene.Height * .2));
        Assert.Empty(camera.Requests); // nothing is written under the pointer
        var live = camera.Composition.Placement;
        Assert.InRange(live.X * scene.Width, .54 * scene.Width - 1, .54 * scene.Width + 1);
        Assert.Contains("px from right", camera.Text("CameraPlacement"));
        Assert.DoesNotContain("0 px from right · 0 px from bottom", camera.Text("CameraPlacement"));
        camera.Move.RaiseEvent(new DragCompletedEventArgs(0, 0, false));
        var sent = Assert.Single(camera.Requests);
        Assert.Equal(sent.Requested, camera.Saved);
        Assert.Equal(live, new Rect(camera.Saved.X, camera.Saved.Y, camera.Saved.Width, camera.Saved.Height));
        // Only geometry changes: consent, device and visibility are untouched.
        Assert.Equal(sent.Expected with { X = camera.Saved.X, Y = camera.Saved.Y }, camera.Saved);
        // Offsets are whole pixels of the recording canvas.
        double right = (1 - camera.Saved.Width - camera.Saved.X) * 1920;
        Assert.Equal(Math.Round(right), right, 6);

        camera.LayOut();
        camera.Drag(camera.Move, false, (-2000, -2000));
        Assert.Equal((0d, 0d), (camera.Saved.X, camera.Saved.Y));
        Assert.Contains("0 px from left · 0 px from top", camera.Text("CameraPlacement"));
        Assert.Equal("Flush", camera.Get<Button>("CameraAnchor:Topleft").Tag);

        // A cancelled drag (Escape or lost capture) and a drag that ends where it began write nothing.
        int writes = camera.Requests.Count;
        camera.LayOut();
        camera.Drag(camera.Move, true, (120, 40));
        camera.Drag(camera.Move, false);
        Assert.Equal(writes, camera.Requests.Count);
        Assert.Equal(new Rect(0, 0, camera.Saved.Width, camera.Saved.Height), camera.Composition.Placement);
        Assert.Equal(0, camera.PreviewReads);
        Assert.Equal(0, camera.Inventory);
    });

    [Fact]
    public Task Camera_corner_drag_resizes_from_the_free_corner_and_keeps_flush_edges() => WithSettings(_ =>
    {
        var camera = new CameraFixture().Build(View());
        // Bottom-right overlay: the handle is on the free, top-left corner.
        Assert.Equal(HorizontalAlignment.Left, camera.Resize.HorizontalAlignment);
        Assert.Equal(VerticalAlignment.Top, camera.Resize.VerticalAlignment);
        camera.Drag(camera.Resize, false, (-camera.Scene.Width * .1, -camera.Scene.Height * .1));
        Assert.Single(camera.Requests);
        Assert.Equal(.36, camera.Saved.Width, 2);
        Assert.Equal(.36, camera.Saved.Height, 2);
        Assert.Equal((1 - camera.Saved.Width, 1 - camera.Saved.Height), (camera.Saved.X, camera.Saved.Y));
        camera.LayOut();
        camera.Drag(camera.Resize, false, (5000, 5000));
        Assert.Equal((CameraOptions.MinimumSize, CameraOptions.MinimumSize), (camera.Saved.Width, camera.Saved.Height));
        Assert.Equal((1 - camera.Saved.Width, 1 - camera.Saved.Height), (camera.Saved.X, camera.Saved.Y));
    });

    [Fact]
    public Task Camera_corners_presets_custom_size_and_offsets_commit_exact_pixels() => WithSettings(_ =>
    {
        var camera = new CameraFixture().Build(View());
        Assert.False(camera.Get<Button>("CameraAnchor:Center").IsEnabled);
        Assert.True(camera.Get<RadioButton>("CameraSize:M").IsChecked);
        camera.Press("CameraAnchor:Topright");
        Assert.Equal((1 - camera.Saved.Width, 0d), (camera.Saved.X, camera.Saved.Y));

        camera.Choose("CameraSize:S");
        Assert.Equal(.18, camera.Saved.Width, 12);
        Assert.Equal(.18, camera.Saved.Height, 12);
        Assert.Equal((1 - camera.Saved.Width, 0d), (camera.Saved.X, camera.Saved.Y));
        Assert.True(camera.Get<RadioButton>("CameraSize:S").IsChecked);

        var width = camera.Get<TextBox>("CameraLayoutWidth");
        int writes = camera.Requests.Count;
        camera.Choose("CameraSize:Custom");
        camera.LayOut();
        Assert.Equal(writes, camera.Requests.Count);
        Assert.True(VisibleLayout(width));
        camera.Type("CameraLayoutWidth", "500");
        camera.Type("CameraLayoutHeight", "375");
        var pixels = CameraPlacement.Pixels(camera.Saved, ReferenceCanvas);
        Assert.Equal((500, 375), (pixels.Width, pixels.Height));
        Assert.Equal((1 - camera.Saved.Width, 0d), (camera.Saved.X, camera.Saved.Y));
        Assert.True(camera.Get<RadioButton>("CameraSize:Custom").IsChecked);

        var offset = camera.Get<TextBox>("CameraLayoutX");
        camera.LayOut();
        Assert.False(VisibleLayout(offset));
        camera.Get<ToggleButton>("CameraExactPosition").IsChecked = true;
        camera.LayOut();
        Assert.True(VisibleLayout(offset));
        camera.Type("CameraLayoutX", "24");
        camera.Type("CameraLayoutY", "16");
        pixels = CameraPlacement.Pixels(camera.Saved, ReferenceCanvas);
        Assert.Equal(new CameraPixels(1920 - 500 - 24, 16, 500, 375), pixels);
        Assert.Contains("24 px from right · 16 px from top · 500 × 375 px", camera.Text("CameraPlacement"));
        Assert.Equal("Offset", camera.Get<Button>("CameraAnchor:Topright").Tag);

        writes = camera.Requests.Count;
        foreach (var (id, bad) in new[]
        {
            ("CameraLayoutX", "-1"), ("CameraLayoutX", "99999"), ("CameraLayoutY", "1.5"), ("CameraLayoutY", ""),
            ("CameraLayoutWidth", "95"), ("CameraLayoutHeight", "1081"), ("CameraLayoutWidth", "12%"),
        })
        {
            string before = camera.Get<TextBox>(id).Text;
            camera.Type(id, bad);
            Assert.Equal(before, camera.Get<TextBox>(id).Text);
            Assert.True(camera.IsError("CameraLayoutResult"), id + "=" + bad);
            Assert.Contains("whole number", camera.Text("CameraLayoutResult"));
        }
        Assert.Equal(writes, camera.Requests.Count);
        camera.Type("CameraLayoutX", "24"); // unchanged
        Assert.Equal(writes, camera.Requests.Count);
        camera.Type("CameraLayoutX", "0");
        Assert.False(camera.IsError("CameraLayoutResult"));
        Assert.Equal(1 - camera.Saved.Width, camera.Saved.X);

        // The ratio segment changes the illustration only.
        writes = camera.Requests.Count;
        var saved = camera.Saved;
        camera.Choose("CameraRatio:4:3");
        Assert.Equal(4d / 3, camera.Composition.PreviewAspect, 9);
        Assert.Equal(500d / 1440, camera.Composition.Placement.Width, 9);
        Assert.Equal(375d / 1080, camera.Composition.Placement.Height, 9);
        Assert.True(camera.Move.IsEnabled);
        Assert.Contains("Preview 4:3 · recording is 16:9", camera.Text("CameraCompositionLabel"));
        camera.Choose("CameraRatio:16:9");
        Assert.True(camera.Move.IsEnabled);
        Assert.Contains("Recording 16:9", camera.Text("CameraCompositionLabel"));
        camera.LayOut();
        var beforeSize = camera.Scene;
        camera.Choose("CameraRatio:4:3");
        camera.LayOut();
        Assert.Equal(beforeSize.Width / 1920, camera.Scene.Width / 1440, 6);
        Assert.Equal(beforeSize.Height / 1080, camera.Scene.Height / 1080, 6);
        camera.Choose("CameraRatio:16:9");
        camera.LayOut(700);
        Assert.Equal(camera.Scene.Width / 1920, camera.Scene.Height / 1080, 6);
        Assert.Equal(writes, camera.Requests.Count);
        Assert.Equal(saved, camera.Saved);

        Assert.All(camera.Requests, request =>
        {
            Assert.Equal(request.Requested.Normalized(), request.Requested);
            Assert.Equal((request.Expected.Enabled, request.Expected.DeviceId, request.Expected.Visible),
                (request.Requested.Enabled, request.Requested.DeviceId, request.Requested.Visible));
        });
        Assert.Equal(camera.Saved, AppSettings.Parse(new AppSettings { Camera = camera.Saved }.ToJson()).Camera);
    });

    [Fact]
    public Task Camera_inventory_errors_are_red_only_after_a_failed_or_suspended_listing() => WithSettings(_ =>
    {
        var saved = new CameraOptions { DeviceId = "fixture", DeviceName = "Fixture camera" };
        bool fail = false;
        var panel = View().CreateCameraPanel(() => saved, () => true, () => false,
            () => fail ? throw new InvalidOperationException("Synthetic listing failure")
                : Task.FromResult(RecordingCameraCapabilities.Create(saved, [], saved.PreferenceStatus)),
            (_, _) => Task.FromResult(RecordingPreferenceResult.Success), (_, _) => new(CameraStatus.Off), () => { });
        bool Error(string id) => AutomationProperties.GetItemStatus(Find<TextBlock>(panel, id)) == "Error";
        Assert.False(Error("RecordingCameraInventory")); // not checked yet
        Click(panel, "RefreshRecordingCameras");
        Assert.True(Error("RecordingCameraInventory"));
        Assert.Contains("disconnected", Status(panel, "RecordingCameraInventory"));
        fail = true;
        Click(panel, "RefreshRecordingCameras");
        Assert.True(Error("RecordingCameraResult"));
        Assert.True(Error("RecordingCameraInventory"));
        Assert.Contains("retained", Status(panel, "RecordingCameraResult"));
        Assert.Equal("fixture", saved.DeviceId);
    });

    [Fact]
    public Task Camera_single_size_edit_leaves_the_other_axis_and_flush_edges_exact() => WithSettings(_ =>
    {
        var camera = new CameraFixture().Build(View());
        camera.Choose("CameraSize:Custom");
        camera.Type("CameraLayoutWidth", "640");
        Assert.Equal((640 / 1920d, .26), (camera.Saved.Width, camera.Saved.Height));
        Assert.Equal((1 - camera.Saved.Width, 1 - camera.Saved.Height), (camera.Saved.X, camera.Saved.Y));
        camera.Type("CameraLayoutHeight", "360");
        Assert.Equal((640 / 1920d, 360 / 1080d), (camera.Saved.Width, camera.Saved.Height));
        Assert.Equal((1 - camera.Saved.Width, 1 - camera.Saved.Height), (camera.Saved.X, camera.Saved.Y));
    });

    [Fact]
    public Task Camera_overlay_arrow_keys_move_and_resize_by_one_recording_pixel() => WithSettings(_ =>
    {
        var camera = new CameraFixture().Build(View());
        // A message-only style source gives synthetic key events a target; nothing is shown or focused.
        using var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Camera keys")
            { Width = 960, Height = 900, PositionX = -16000, PositionY = -16000, WindowStyle = unchecked((int)0x80000000) });
        source.RootVisual = camera.Panel;
        camera.LayOut();
        void Key(Thumb thumb, System.Windows.Input.Key key) => thumb.RaiseEvent(new System.Windows.Input.KeyEventArgs(
            System.Windows.Input.Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = UIElement.PreviewKeyDownEvent });
        CameraPixels Pixels() => CameraPlacement.Pixels(camera.Saved, ReferenceCanvas);
        int Right() => CameraPlacement.OffsetX(camera.Saved, ReferenceCanvas, CameraEdge.End);
        int Bottom() => CameraPlacement.OffsetY(camera.Saved, ReferenceCanvas, CameraEdge.End);
        var height = camera.Saved.Height;
        Key(camera.Move, System.Windows.Input.Key.Left);
        Assert.Equal((1, 0), (Right(), Bottom()));
        Key(camera.Move, System.Windows.Input.Key.Up);
        Assert.Equal((1, 1), (Right(), Bottom()));
        Key(camera.Move, System.Windows.Input.Key.Right);
        Key(camera.Move, System.Windows.Input.Key.Right); // already flush: nothing further to write
        Assert.Equal((0, 1), (Right(), Bottom()));
        Assert.Equal(3, camera.Requests.Count);
        Assert.Equal(height, camera.Saved.Height);
        int width = Pixels().Width, tall = Pixels().Height;
        Key(camera.Resize, System.Windows.Input.Key.Left); // the free corner is on the left
        Assert.Equal((width + 1, tall), (Pixels().Width, Pixels().Height));
        Assert.Equal((0, 1), (Right(), Bottom()));
        camera.Admitted = false;
        Key(camera.Move, System.Windows.Input.Key.Left);
        Assert.Equal(4, camera.Requests.Count);
        source.RootVisual = null;
    });

    [Fact]
    public Task Camera_pixels_follow_the_actual_display_aspect_and_only_when_admitted() => WithSettings(settings =>
    {
        settings.RecordAspect = "";
        settings.RecordResolution = 0;
        var camera = new CameraFixture { Display = new MonitorInfo(@"\\.\DISPLAY2", "Fixture", 0, 0, 3440, 1440) }.Build(View());
        Assert.Equal(0, camera.DisplayReads);
        Assert.Contains("1920 × 1080 reference canvas", camera.Text("CameraCanvasSize"));
        Assert.Contains("display not read", camera.Text("CameraCanvasSize"));
        camera.Press("RefreshRecordingCameras");
        camera.LayOut();
        Assert.Equal(1, camera.DisplayReads);
        Assert.Contains("3440 × 1440 canvas of display 2", camera.Text("CameraCanvasSize"));
        Assert.Contains("894 × 374 px", camera.Text("CameraPlacement"));
        Assert.Equal(3440d / 1440, camera.Composition.PreviewAspect, 9);
        Assert.Equal(3440d / 1440, camera.Scene.Width / camera.Scene.Height, 2);
        Assert.True(camera.Get<RadioButton>("CameraRatio:21:9").IsChecked);
        camera.Get<ToggleButton>("CameraExactPosition").IsChecked = true;
        camera.Type("CameraLayoutX", "100");
        Assert.Equal(3440 - 894 - 100, camera.Saved.X * 3440, 0);
        Assert.Equal(100, (1 - camera.Saved.Width - camera.Saved.X) * 3440, 6);

        var denied = new CameraFixture { Display = camera.Display, Admitted = false }.Build(View());
        denied.Press("RefreshRecordingCameras");
        Assert.Equal((0, 0), (denied.DisplayReads, denied.Inventory));
    });

    [Fact]
    public Task Camera_illustration_can_return_to_nonstandard_actual_ratio_without_preference_write()=>WithSettings(settings=>
    {
        settings.RecordAspect="";settings.RecordResolution=0;
        var camera=new CameraFixture{Display=new MonitorInfo(@"\\.\DISPLAY2","Fixture",0,0,3000,2000)}.Build(View());
        camera.Press("RefreshRecordingCameras");camera.LayOut();
        Assert.Equal(1.5,camera.Composition.PreviewAspect,9);
        var saved=camera.Saved;int writes=camera.Requests.Count;
        camera.Choose("CameraRatio:4:3");Assert.Equal(4d/3,camera.Composition.PreviewAspect,9);
        Assert.Equal(Visibility.Visible,camera.Get<Button>("CameraRatio:Actual").Visibility);
        camera.Press("CameraRatio:Actual");
        Assert.Equal(1.5,camera.Composition.PreviewAspect,9);
        Assert.Equal(Visibility.Collapsed,camera.Get<Button>("CameraRatio:Actual").Visibility);
        Assert.Equal(saved,camera.Saved);Assert.Equal(writes,camera.Requests.Count);
        Assert.Equal(0,camera.PreviewReads);
    });

    [Fact]
    public Task Camera_layout_fails_closed_without_admission_on_rejection_and_on_changed_settings() => WithSettings(_ =>
    {
        var denied = new CameraFixture { Admitted = false }.Build(View());
        var initial = denied.Saved;
        Assert.False(denied.Move.IsEnabled);
        Assert.False(denied.Resize.IsEnabled);
        denied.Drag(denied.Move, false, (-200, -80));
        denied.Press("CameraAnchor:Topleft");
        denied.Type("CameraLayoutX", "10");
        denied.Get<ToggleButton>("Mirrorcamera").IsChecked = true;
        Assert.Empty(denied.Requests);
        Assert.Equal(initial, denied.Saved);
        Assert.False(denied.Get<ToggleButton>("Mirrorcamera").IsChecked);

        // Admission withdrawn under the pointer: the drop is discarded.
        var revoked = new CameraFixture().Build(View());
        revoked.Move.RaiseEvent(new DragStartedEventArgs(0, 0));
        revoked.Move.RaiseEvent(new DragDeltaEventArgs(-200, -80));
        revoked.Admitted = false;
        revoked.Move.RaiseEvent(new DragCompletedEventArgs(0, 0, false));
        Assert.Empty(revoked.Requests);
        Assert.Equal(new Rect(.74, .74, .26, .26), revoked.Composition.Placement);

        // A preference changed elsewhere (visibility hotkey) during a drag is never overwritten.
        var changed = new CameraFixture().Build(View());
        changed.Move.RaiseEvent(new DragStartedEventArgs(0, 0));
        changed.Move.RaiseEvent(new DragDeltaEventArgs(-200, -80));
        changed.Saved = changed.Saved with { Mirror = true };
        changed.Move.RaiseEvent(new DragCompletedEventArgs(0, 0, false));
        Assert.Empty(changed.Requests);
        Assert.True(changed.IsError("CameraLayoutResult"));
        Assert.Equal(new Rect(.74, .74, .26, .26), changed.Composition.Placement);

        // A rejected write on a live camera suspends every editor until the camera is turned off.
        var camera = new CameraFixture
        {
            Saved = new CameraOptions { Enabled = true, DeviceId = "fixture", DeviceName = "Fixture camera" },
        }.Build(View());
        camera.Press("RefreshRecordingCameras");
        camera.LayOut();
        camera.Reject = true;
        var kept = camera.Saved;
        camera.Drag(camera.Move, false, (-200, -80));
        Assert.Single(camera.Requests);
        Assert.Equal(kept, camera.Saved);
        Assert.Equal(new Rect(.74, .74, .26, .26), camera.Composition.Placement);
        Assert.True(camera.IsError("CameraLayoutResult"));
        Assert.True(camera.IsError("RecordingCameraStatus"));
        Assert.Contains("suspended", camera.Text("RecordingCameraStatus"));
        Assert.False(camera.Move.IsEnabled);
        Assert.False(camera.Resize.IsEnabled);
        Assert.False(camera.Get<ToggleButton>("Mirrorcamera").IsEnabled);
        Assert.False(camera.Get<RadioButton>("CameraSize:L").IsEnabled);
        Assert.False(camera.Get<TextBox>("CameraLayoutX").IsEnabled);
        Assert.False(camera.Get<Button>("CameraAnchor:Topleft").IsEnabled);
        Assert.False(camera.Get<Button>("RecordingCameraPreviewToggle").IsEnabled);
        camera.Drag(camera.Move, false, (-100, -40));
        camera.Press("CameraAnchor:Topleft");
        Assert.Single(camera.Requests);
        // The refused corner is not shown as chosen: readouts still describe the saved rectangle.
        camera.Reject = false;
        var refused = new CameraFixture { Reject = true }.Build(View());
        refused.Press("CameraAnchor:Topleft");
        Assert.Contains("0 px from right · 0 px from bottom", refused.Text("CameraPlacement"));
        Assert.Equal("Flush", refused.Get<Button>("CameraAnchor:Bottomright").Tag);
        Assert.Equal("", refused.Get<Button>("CameraAnchor:Topleft").Tag);
        camera.Get<ToggleButton>("Recordcamerawithclips").IsChecked = false;
        Assert.False(camera.Saved.Enabled);
        Assert.True(camera.Move.IsEnabled);
        Assert.False(camera.IsError("RecordingCameraStatus"));
        Assert.Equal(0, camera.PreviewReads);
    });

    [Fact]
    public Task Camera_illustration_picture_is_explicit_bounded_and_never_saved() => WithSettings(settings =>
    {
        var oldContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        // The workspace script points this at a root-contained, per-run fixture directory.
        string parent = Environment.GetEnvironmentVariable("QUICKCLIP_PERSONAL_DATA_DIR") is { Length: > 0 } fixture
            ? fixture : Path.GetTempPath();
        var folder = Directory.CreateDirectory(Path.Combine(parent, "cam-" + Guid.NewGuid().ToString("N")[..8]));
        try
        {
            // Generated fixtures only.
            string good = Path.Combine(folder.FullName, "figure.png");
            var source = BitmapSource.Create(1600, 900, 96, 96, PixelFormats.Bgr32, null, new byte[1600 * 900 * 4], 1600 * 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using (var file = File.Create(good)) encoder.Save(file);
            string bad = Path.Combine(folder.FullName, "broken.png");
            File.WriteAllText(bad, "not a picture");

            var decoded = NativeCameraSample.LoadPicture(good);
            Assert.Equal((640, 360), (decoded.PixelWidth, decoded.PixelHeight));
            Assert.True(decoded.IsFrozen);
            Assert.Throws<InvalidDataException>(() => NativeCameraSample.LoadPicture(@"\\server\share\figure.png"));
            Assert.Throws<InvalidDataException>(() => NativeCameraSample.LoadPicture("figure.png"));
            Assert.Throws<InvalidDataException>(() => NativeCameraSample.LoadPicture(Path.Combine(folder.FullName, "missing.png")));
            string huge = Path.Combine(folder.FullName, "huge.png");
            using (var file = File.Create(huge)) file.SetLength(NativeCameraSample.MaximumPictureBytes + 1);
            Assert.Throws<InvalidDataException>(() => NativeCameraSample.LoadPicture(huge));

            var camera = new CameraFixture { Picture = good }.Build(View());
            var saved = camera.Saved;
            Assert.Equal(0, camera.Picks); // never opened without a press
            var remove = camera.Get<Button>("CameraSamplePictureClear");
            camera.Press("CameraSamplePicture");
            PumpUntil(() => camera.Composition.HasPicture);
            Assert.Equal(1, camera.Picks);
            Assert.Equal(Visibility.Visible, remove.Visibility);
            File.Delete(good); // decoded in memory; the file is not held
            camera.Press("CameraSamplePictureClear");
            Assert.False(camera.Composition.HasPicture);
            camera.Picture = bad;
            camera.Press("CameraSamplePicture");
            PumpUntil(() => camera.Text("CameraSamplePictureStatus").Length > 0);
            Assert.True(camera.IsError("CameraSamplePictureStatus"));
            Assert.False(camera.Composition.HasPicture);
            camera.Picture = null;
            camera.Press("CameraSamplePicture");
            Assert.False(camera.Composition.HasPicture);
            Assert.Empty(camera.Requests);
            Assert.Equal(saved, camera.Saved);

            var denied = new CameraFixture { Picture = bad, Admitted = false }.Build(View());
            denied.Press("CameraSamplePicture");
            Assert.Equal(0, denied.Picks);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(oldContext);
            folder.Delete(recursive: true);
        }
    });

    [Fact]
    public Task Protected_camera_page_edits_layout_in_session_without_listing_or_opening_anything() => WithSettings(settings =>
    {
        settings.Camera = new CameraOptions { DeviceId = "fixture-only", DeviceName = "Fixture camera" };
        var view = View();
        Find<RadioButton>(view, "SettingsCategory:camera").IsChecked = true;
        Arrange(view, 1532);
        Assert.DoesNotContain(Walk(view), e => AutomationProperties.GetAutomationId(e) is
            "RecordingCameraDevice" or "RefreshRecordingCameras" or "Recordcamerawithclips" or "RecordingCameraRetryOff");
        Assert.False(Find<Button>(view, "RecordingCameraPreviewToggle").IsEnabled);
        Assert.False(Find<Button>(view, "CameraSamplePicture").IsEnabled);
        var move = Find<Thumb>(view, "CameraPipMove");
        Assert.True(move.IsEnabled);
        move.RaiseEvent(new DragStartedEventArgs(0, 0));
        move.RaiseEvent(new DragDeltaEventArgs(-3000, -3000));
        move.RaiseEvent(new DragCompletedEventArgs(0, 0, false));
        Assert.Equal((0d, 0d), (settings.Camera.X, settings.Camera.Y));
        Find<RadioButton>(view, "CameraSize:L").IsChecked = true;
        Assert.Equal(.36, settings.Camera.Width, 12);
        Assert.False(settings.Camera.Enabled);
        Assert.Equal("fixture-only", settings.Camera.DeviceId);

        // The session writer accepts layout only: never consent, device or visibility.
        var current = settings.Camera;
        foreach (var forbidden in new[]
        {
            current with { Enabled = true }, current with { DeviceId = "another" }, current with { Visible = false },
            current with { DeviceName = "another" }, current with { X = 5 },
        })
            Assert.False(NativeSettingsView.SessionCameraLayout(settings, current, forbidden).Accepted);
        Assert.False(NativeSettingsView.SessionCameraLayout(settings, current with { Mirror = true }, current).Accepted);
        Assert.Equal(current, settings.Camera);
        // A saving host that has not admitted the recorder cannot persist anything.
        AppSettings.SaveDisabled = false;
        try { Assert.False(NativeSettingsView.SessionCameraLayout(settings, current, current with { Mirror = true }).Accepted); }
        finally { AppSettings.SaveDisabled = true; }
        Assert.Equal(current, settings.Camera);
    });

    [Fact]
    public Task Camera_page_matches_the_approved_compact_composition_geometry() => WithSettings(settings =>
    {
        var report = new System.Text.StringBuilder();
        foreach (var (theme, width) in new[] { ("Dark", 1532), ("Light", 1212), ("Onyx", 832), ("Custom", 1532), ("Dark", 620) })
        {
            var view = View(theme);
            Find<RadioButton>(view, "SettingsCategory:camera").IsChecked = true;
            Arrange(view, width);
            var page = Find<StackPanel>(view, "SettingsPage");
            Rect Of(string id) => Bounds(Find<FrameworkElement>(view, id), page);
            var preview = Of("CameraLayoutSample");
            var ratio = Of("CameraRatio:16:9");
            var corner = Of("CameraAnchor:Bottomright");
            var first = Of("CameraAnchor:Topleft");
            var exact = Of("CameraExactPosition");
            foreach (var id in new[] { "CameraLayoutSample", "CameraRatio:16:9", "CameraRatio:1:1", "CameraAnchor:Topleft",
                "CameraAnchor:Bottomright", "CameraSize:S", "CameraSize:Custom", "Mirrorcamera", "Cropcameratoframe",
                "CameraExactPosition", "CameraPlacement", "RecordingCameraPreviewToggle", "CameraSamplePicture", "CameraInfo:Position" })
            {
                var bounds = Of(id);
                Assert.True(VisibleLayout(Find<FrameworkElement>(view, id)) && bounds.Left >= -1 && bounds.Right <= page.ActualWidth + 1,
                    $"{theme}/{width}/{id}: {bounds}");
                report.AppendLine($"{theme}\t{width}\t{id}\t{bounds.X:0.#}\t{bounds.Y:0.#}\t{bounds.Width:0.#}\t{bounds.Height:0.#}");
            }
            report.AppendLine($"{theme}\t{width}\tPage\t0\t0\t{page.ActualWidth:0.#}\t{page.ActualHeight:0.#}");
            DependencyObject node = Find<NativeCameraSample>(view, "CameraLayoutSample");
            while (node is not Border { CornerRadius.TopLeft: 12 }) node = VisualTreeHelper.GetParent(node)!;
            var card = Bounds((Border)node, page);
            report.AppendLine($"{theme}\t{width}\tCompositionCard\t{card.X:0.#}\t{card.Y:0.#}\t{card.Width:0.#}\t{card.Height:0.#}");
            Assert.Equal(22, Of("CameraInfo:Position").Width, 0);
            Assert.Equal(44, corner.Width, 0);
            Assert.Equal(30, corner.Height, 0);
            Assert.Equal(96, corner.Left - first.Left, 0);
            if (width >= 1212)
            {
                // Approved V2.2: 900 card, 460 x 259 preview beside a 358 controls column.
                Assert.Equal(900, page.ActualWidth, 0);
                Assert.Equal(460, preview.Width, 0);
                Assert.InRange(preview.Height, 300, 345);
                Assert.True(preview.Right < ratio.Left, $"{preview} / {ratio}");
                Assert.InRange(exact.Right - ratio.Left, 345, 360);
                Assert.True(exact.Bottom - preview.Top < 440, $"composition height {exact.Bottom - preview.Top}");
                // Within a few DIP of the reference: preview at 44 and a 466 DIP card.
                Assert.InRange(preview.Top - card.Top, 40, 48);
                Assert.InRange(card.Height, 440, 580);
            }
            // Like the reference at its 900 window, the columns stay side by side while both fit.
            else if (width >= 832) Assert.True(preview.Right < ratio.Left, $"{preview} / {ratio}");
            else Assert.True(preview.Bottom <= ratio.Top, $"stacked: {preview} / {ratio}");
            Render(view, $"camera-compare-{theme}-{width}", width, 960);
        }
        if (Environment.GetEnvironmentVariable("MUNINN_S3_UI_EVIDENCE") is { } output)
            File.WriteAllText(Path.Combine(output, "camera-native-geometry.tsv"), report.ToString());
    });

    [Fact]
    public Task Camera_error_and_exact_states_render_readably_in_each_theme() => WithSettings(_ =>
    {
        foreach (var theme in new[] { "Dark", "Light", "Onyx", "Custom" })
        {
            var camera = new CameraFixture
            {
                Saved = new CameraOptions { Enabled = true, DeviceId = "fixture", DeviceName = "Fixture camera" },
            };
            camera.Build(View(theme));
            camera.Panel.Resources.MergedDictionaries.Clear();
            ApplyTheme(camera.Panel, theme);
            camera.Press("RefreshRecordingCameras");
            camera.Get<ToggleButton>("CameraExactPosition").IsChecked = true;
            camera.Choose("CameraSize:Custom");
            camera.Reject = true;
            camera.Press("CameraAnchor:Topleft");
            var root = new Border { Child = camera.Panel, Padding = new Thickness(16) };
            ApplyTheme(root, theme);
            root.SetResourceReference(Border.BackgroundProperty, "Panel");
            int height = 0;
            for (int pass = 0; pass < 4; pass++)
            {
                root.InvalidateMeasure();
                root.Measure(new Size(964, double.PositiveInfinity));
                height = (int)Math.Ceiling(root.DesiredSize.Height);
                root.Arrange(new Rect(0, 0, 964, height));
                root.UpdateLayout();
            }
            var error = camera.Get<TextBlock>("CameraLayoutResult");
            foreach (var id in new[] { "CameraLayoutX", "CameraLayoutY", "CameraLayoutWidth", "CameraExactPosition" })
            {
                var field = camera.Get<FrameworkElement>(id);
                Assert.True(VisibleLayout(field) && Bounds(field, root).Bottom <= height + 1, $"{theme}/{id}");
            }
            Assert.True(VisibleLayout(error));
            Assert.Equal(((SolidColorBrush)root.FindResource("Err")).Color, ((SolidColorBrush)error.Foreground).Color);
            var ink = ((SolidColorBrush)error.Foreground).Color;
            var back = ((SolidColorBrush)root.FindResource("Raised")).Color;
            Assert.True(Contrast(ink, back) >= 3.5, $"{theme} error contrast {Contrast(ink, back):0.00}");
            Render(root, $"camera-error-exact-{theme}", 964, height);
            root.Child = null;
        }
    });

    [Fact]
    public Task Camera_transforms_are_editable_on_every_preview_ratio_and_reopen() => WithSettings(settings =>
    {
        settings.RecordAspect = "";
        settings.RecordResolution = 0;
        foreach (var ratio in new[] { "16:9", "21:9", "16:10", "4:3", "9:16", "1:1" })
        foreach (int width in new[] { 932, 620 })
        {
            var camera = new CameraFixture { Display = new MonitorInfo(@"\\.\DISPLAY2", "Fixture", 0, 0, 3440, 1440) }.Build(View(), width);
            camera.Press("RefreshRecordingCameras");
            camera.Choose("CameraRatio:" + ratio);
            camera.LayOut(width);
            var scene = camera.Scene;
            Assert.True(scene.Width > 0 && scene.Height > 0, ratio);
            Assert.True(camera.Move.IsEnabled && camera.Resize.IsEnabled, ratio);
            Assert.Empty(camera.Requests);
            var before = camera.Saved;
            camera.Drag(camera.Move, false, (-scene.Width * .15, -scene.Height * .15));
            Assert.Single(camera.Requests);
            Assert.True(camera.Saved.X < before.X && camera.Saved.Y < before.Y, ratio);
            Assert.Equal((before.Width, before.Height), (camera.Saved.Width, camera.Saved.Height));
            camera.LayOut(width);
            before = camera.Saved;
            camera.Drag(camera.Resize, false, (-scene.Width * .03, -scene.Height * .03));
            Assert.Equal(2, camera.Requests.Count);
            Assert.True(camera.Saved.Width > before.Width, ratio);
            Assert.Equal(before.Width / before.Height, camera.Saved.Width / camera.Saved.Height, 9);
            camera.LayOut(width);
            before = camera.Saved;
            var side = camera.Get<Thumb>("CameraPipResize:1:0");
            camera.Drag(side, false, (-scene.Width * .02, scene.Height * .2));
            Assert.True(camera.Saved.Width < before.Width, ratio);
            Assert.Equal(before.Height, camera.Saved.Height);
            Assert.Equal(before.Y, camera.Saved.Y);
            camera.LayOut(width);
            camera.Drag(camera.Move, false, (-5000, -5000));
            Assert.Equal((0d, 0d), (camera.Saved.X, camera.Saved.Y));
            var saved = camera.Saved;
            int writes = camera.Requests.Count;
            camera.Press("CameraRatio:Actual");
            camera.LayOut(width);
            Assert.Equal(writes, camera.Requests.Count);
            Assert.Equal(saved, camera.Saved);
            var restored = AppSettings.Parse(new AppSettings { Camera = saved }.ToJson()).Camera;
            var reopened = new CameraFixture { Saved = restored, Display = camera.Display }.Build(View(), width);
            reopened.Press("RefreshRecordingCameras");
            reopened.LayOut(width);
            Assert.Equal(saved, reopened.Saved);
            Assert.Equal(new Rect(saved.X, saved.Y, saved.Width, saved.Height), reopened.Composition.Placement);
            Assert.Equal(0, camera.PreviewReads);
        }
    });

    [Fact]
    public Task Camera_transform_commit_survives_isolated_settings_disk_reload() => WithSettings(settings =>
    {
        var path = AppSettings.FilePath;
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
        byte[]? original = File.Exists(path) ? File.ReadAllBytes(path) : null;
        var before = settings.Camera;
        try
        {
            var camera = new CameraFixture().Build(View(), 620);
            camera.Choose("CameraRatio:9:16");
            camera.LayOut(620);
            settings.Camera = camera.Saved;
            camera.Drag(camera.Resize, false, (-camera.Scene.Width * .04, -camera.Scene.Height * .04));
            var request = Assert.Single(camera.Requests);
            AppSettings.SaveDisabled = false;
            Assert.True(Recorder.ChangeCameraPreferences(settings, request.Expected, request.Requested, null,
                value => { settings.Camera = value; return settings.TrySave(); }).Accepted);
            var restored = AppSettings.Parse(File.ReadAllText(path)).Camera;
            Assert.Equal(camera.Saved, restored);
            AppSettings.SaveDisabled = true;
            var reopened = new CameraFixture { Saved = restored }.Build(View(), 620);
            Assert.Equal(restored, reopened.Saved);
            Assert.Equal(new Rect(restored.X, restored.Y, restored.Width, restored.Height), reopened.Composition.Placement);
            Assert.Empty(reopened.Requests);
            Assert.Equal(0, reopened.PreviewReads);
        }
        finally
        {
            AppSettings.SaveDisabled = true;
            settings.Camera = before;
            if (original == null) { if (File.Exists(path)) File.Delete(path); }
            else File.WriteAllBytes(path, original);
        }
    });

    [Fact]
    public Task Camera_native_size_reset_uses_negotiated_dimensions_not_preview_bitmap() => WithSettings(_ =>
    {
        var camera = new CameraFixture().Build(View());
        Assert.False(camera.Composition.ResetNatural());
        Assert.Empty(camera.Requests);
        var bitmap = BitmapSource.Create(64, 36, 96, 96, PixelFormats.Bgr32, null, new byte[64 * 36 * 4], 64 * 4);
        camera.Composition.SetLivePicture(bitmap, 1280, 960);
        Assert.True(camera.Composition.ResetNatural());
        Assert.Equal((1280, 960), (CameraPlacement.Pixels(camera.Saved, ReferenceCanvas).Width,
            CameraPlacement.Pixels(camera.Saved, ReferenceCanvas).Height));
        Assert.Single(camera.Requests);
    });

    [Fact]
    public Task Camera_handles_hit_test_at_scaled_narrow_layouts_and_modifier_transitions_do_not_jump() => WithSettings(_ =>
    {
        foreach (double scale in new[] { .9, 1d, 1.25, 1.5 })
        foreach (var ratio in new[] { "16:9", "21:9", "16:10", "4:3", "9:16", "1:1" })
        {
            var camera = new CameraFixture().Build(View(), 620);
            camera.Panel.LayoutTransform = new ScaleTransform(scale, scale);
            camera.Choose("CameraRatio:" + ratio);
            camera.LayOut(620);
            camera.LayOut(620);
            void Hit(Thumb thumb)
            {
                var b = Bounds(thumb, camera.Composition);
                Assert.True(b.Width > 0 && b.Height > 0, $"{scale}/{ratio}/{AutomationProperties.GetAutomationId(thumb)}: {b}");
                // Disconnected WPF trees have IsVisible=false; use visual hit testing with input visibility filtering.
                DependencyObject? at = null;
                VisualTreeHelper.HitTest(camera.Composition,
                    v => v is UIElement u && (!u.IsHitTestVisible || u.Visibility != Visibility.Visible)
                        ? HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue,
                    result => { at = result.VisualHit; return HitTestResultBehavior.Stop; },
                    new PointHitTestParameters(new Point(b.X + b.Width / 2, b.Y + b.Height / 2)));
                Assert.True(at is DependencyObject hit && (ReferenceEquals(thumb, hit) || thumb.IsAncestorOf(hit)),
                    $"{scale}/{ratio}/{AutomationProperties.GetAutomationId(thumb)} hit {at}");
            }
            Hit(camera.Move);
            foreach (int y in new[] { -1, 0, 1 })
            foreach (int x in new[] { -1, 0, 1 })
            {
                if (x == 0 && y == 0) continue;
                Hit(x == -1 && y == -1 ? camera.Resize : camera.Get<Thumb>($"CameraPipResize:{x}:{y}"));
            }

            // The real drag handler accepts the modifier state separately from WPF's global
            // keyboard state. Exercise the same code with no physical desktop input.
            var drag = typeof(NativeCameraSample).GetMethod("Drag", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var handle = camera.Resize;
            handle.RaiseEvent(new DragStartedEventArgs(0, 0));
            void Step(double x, double y, System.Windows.Input.ModifierKeys mods) =>
                drag.Invoke(camera.Composition, new object[] { handle, x, y, mods });
            var scene = camera.Scene;
            Step(-scene.Width * .04, -scene.Height * .04, System.Windows.Input.ModifierKeys.None);
            var locked = camera.Composition.Placement;
            var shift = System.Windows.Input.ModifierKeys.Shift;
            Step(0, 0, shift);
            Assert.Equal(locked, camera.Composition.Placement);
            Step(scene.Width * .02, 0, shift);
            var free = camera.Composition.Placement;
            Assert.True(free.Width < locked.Width);
            Assert.Equal(locked.Height, free.Height, 9);
            Step(0, 0, shift | System.Windows.Input.ModifierKeys.Alt);
            Assert.Equal(free, camera.Composition.Placement);
            Step(scene.Width * .02, scene.Height * .01, shift | System.Windows.Input.ModifierKeys.Alt);
            var centered = camera.Composition.Placement;
            Assert.Equal(free.X + free.Width / 2, centered.X + centered.Width / 2, 8);
            Assert.Equal(free.Y + free.Height / 2, centered.Y + centered.Height / 2, 8);
            Step(0, 0, System.Windows.Input.ModifierKeys.None);
            Assert.Equal(centered, camera.Composition.Placement);
            Assert.Empty(camera.Requests);
            handle.RaiseEvent(new DragCompletedEventArgs(0, 0, false));
            Assert.Single(camera.Requests);
        }
    });

    private static double Contrast(Color first, Color second)
    {
        static double Light(Color colour)
        {
            static double Channel(byte value)
            {
                double c = value / 255d;
                return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
            }
            return .2126 * Channel(colour.R) + .7152 * Channel(colour.G) + .0722 * Channel(colour.B);
        }
        double a = Light(first), b = Light(second);
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    }
}
