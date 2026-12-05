using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QuickClip.Media;
using QuickClip.Recording;
using QuickClip.Shell;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Image = System.Windows.Controls.Image;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace QuickClip.NativeUi;

internal sealed partial class NativeSettingsView
{
    private bool recordingBindingBusy;
    private event Action? RecordingBindingBusyChanged;
    private Action? recordingPageChanged;
    private void SetRecordingBindingBusy(bool value)
    {
        recordingBindingBusy = value;
        RecordingBindingBusyChanged?.Invoke();
    }

    private static ComboBox RecordingPicker(string id, string name)
    {
        var combo = new ComboBox { MinWidth = 145, MaxWidth = 340 };
        AutomationProperties.SetAutomationId(combo, id);
        AutomationProperties.SetName(combo, name);
        return combo;
    }
    private static TextBlock RecordingStatus(string id)
    {
        var status = SubText("");
        AutomationProperties.SetAutomationId(status, id);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        return status;
    }
    private static void FillRecordingPicker<T>(ComboBox combo, IEnumerable<(T Value, string Label, bool Available)> choices, T saved)
    {
        combo.Items.Clear();
        foreach (var (value, label, available) in choices)
        {
            var item = new ComboBoxItem { Tag = value, Content = label, IsEnabled = available };
            AutomationProperties.SetName(item, label);
            combo.Items.Add(item);
            if (EqualityComparer<T>.Default.Equals(value, saved)) combo.SelectedIndex = combo.Items.Count - 1;
        }
    }
    private static string EncoderLabel(string? id) => id switch
    {
        null => "Not reported",
        "" => "Automatic",
        _ => VideoEncoders.Find(id)?.Label ?? "Previously selected encoder",
    };

    private void BuildEncoderSettings(GroupUi group, AppSettings settings)
    {
        if (!NativeWindow.LiveRecorderAllowed)
        {
            var unknown = RecordingEncoderCapabilities.Create(RecordingEncoderPreferences.Read(settings), null, null);
            Unavailable(group, "Encoder", "Saved: " + EncoderLabel(unknown.Saved.EncoderId),
                "Encoders are not probed in this protected preview.");
            var preset = RecordingPicker("NVENCpreset", "Saved NVENC preset");
            FillRecordingPicker(preset, Enum.GetValues<CaptureEngine.NvencSpeed>().Select(value =>
                (value, Humanize(value.ToString()), false)), unknown.Saved.Preset);
            preset.IsEnabled = false;
            Row(group, "NVENC preset", "Requires a verified global NVENC encoder.", preset);
            Unavailable(group, "Hardware check", null, unknown.Message ?? "Hardware is not tested from this preview.", action: true);
            return;
        }

        AddRow(group, CreateEncoderPanel(() => RecordingEncoderPreferences.Read(settings),
            () => NativeWindow.LiveRecorderAllowed, () => Recorder.Instance.BufferStatus is { Available.TotalSeconds: > 0 },
            () => App.Host!.ReadRecordingEncoderCapabilitiesAsync(),
            (expected, requested) => App.Host!.RequestRecordingEncoderAsync(expected, requested),
            async () => Window.GetWindow(this) is NativeWindow window &&
                await window.ConfirmOperationOverlayAsync("Change recording encoder?",
                    "Changing the encoder or speed preset may restart an active replay buffer. Unsaved replay footage may be lost; saved clips are unaffected.",
                    "Apply change", warning: true, confirmId: "ConfirmLibraryOperation")), "Encoder and hardware check", "NVENC preset recording encoder capability active graph");
    }

    internal FrameworkElement CreateEncoderPanel(Func<RecordingEncoderPreferences> readSaved, Func<bool> admitted,
        Func<bool> masterEnabled, Func<Task<RecordingEncoderCapabilities>> read,
        Func<RecordingEncoderPreferences, RecordingEncoderPreferences, Task<RecordingPreferenceResult>> request,
        Func<Task<bool>> confirm)
    {
        var cap = RecordingEncoderCapabilities.Create(readSaved(), null, null);
        var panel = new StackPanel();
        var encoder = RecordingPicker("RecordingEncoder", "Recording encoder");
        var preset = RecordingPicker("NVENCpreset", "NVENC speed preset");
        var refresh = ActionButton("Check hardware", "RefreshRecordingEncoders");
        var applyEncoder = ActionButton("Apply encoder", "ApplyRecordingEncoder");
        var applyPreset = ActionButton("Apply preset", "ApplyNvencPreset");
        var saved = RecordingStatus("RecordingEncoderSaved");
        var effective = RecordingStatus("RecordingEncoderResolved");
        var active = RecordingStatus("RecordingEncoderActive");
        var capability = RecordingStatus("RecordingEncoderCapability");
        var result = RecordingStatus("RecordingEncoderResult");
        bool syncingChoices = false;

        panel.Children.Add(CardHeader("Recording encoder", "Hardware check uses the existing capability probe, not a test recording.", refresh));
        foreach (var status in new[] { saved, effective, active, capability }) panel.Children.Add(status);
        var grid = new NativeSettingsColumnsPanel { MinColumnWidth = 230, MaxColumns = 2, ColumnGap = 12, RowGap = 8, Margin = new Thickness(0, 8, 0, 0) };
        StackPanel Field(string title, ComboBox picker, Button action)
        {
            var body = new StackPanel();
            body.Children.Add(Text(title, "Fg1", null, FontWeights.SemiBold));
            body.Children.Add(picker);
            body.Children.Add(action);
            return body;
        }
        grid.Children.Add(Field("Encoder", encoder, applyEncoder));
        grid.Children.Add(Field("NVENC speed", preset, applyPreset));
        panel.Children.Add(grid);
        panel.Children.Add(SubText("Encoder changes can restart an active replay buffer. Saved clips are unaffected."));
        panel.Children.Add(result);

        void Enable()
        {
            bool ready = admitted() && !recordingBindingBusy;
            refresh.IsEnabled = ready;
            encoder.IsEnabled = ready && cap.Probed && cap.Choices.Any(c => c.Available);
            preset.IsEnabled = ready && cap.NvencPresetAvailable;
            applyEncoder.IsEnabled = encoder.IsEnabled && encoder.SelectedItem is ComboBoxItem { IsEnabled: true, Tag: string id } && id != cap.Saved.EncoderId;
            applyPreset.IsEnabled = preset.IsEnabled && preset.SelectedItem is ComboBoxItem { IsEnabled: true, Tag: CaptureEngine.NvencSpeed speed } && speed != cap.Saved.Preset;
        }
        void Render()
        {
            syncingChoices = true;
            try
            {
                FillRecordingPicker(encoder, cap.Choices.Select(c => (c.Id,
                    c.Label + (c.Available ? "" : cap.Probed ? " (unavailable)" : " (not checked)"), c.Available)), cap.Saved.EncoderId);
                FillRecordingPicker(preset, Enum.GetValues<CaptureEngine.NvencSpeed>().Select(p =>
                    (p, p switch { CaptureEngine.NvencSpeed.BalancedP4 => "Balanced (P4)", CaptureEngine.NvencSpeed.FasterP3 => "Faster (P3)", _ => "Fastest (P2)" }, cap.NvencPresetAvailable)), cap.Saved.Preset);
                saved.Text = "Saved: " + EncoderLabel(cap.Saved.EncoderId);
                effective.Text = "Resolved global: " + EncoderLabel(cap.ResolvedGlobalEncoder);
                active.Text = "Active graph: " + (cap.ActiveEncoder == null ? "Not reported" : EncoderLabel(cap.ActiveEncoder) + " (may use a game override)");
                capability.Text = cap.Message ?? (cap.Probed ? "Capabilities checked; this is not proof of live recording." : "Capabilities not checked.");
            }
            finally { syncingChoices = false; Enable(); }
        }
        async Task Run(RecordingEncoderPreferences? requested)
        {
            if (!admitted() || recordingBindingBusy) { Render(); return; }
            var expected = cap.Saved;
            SetRecordingBindingBusy(true);
            try
            {
                if (requested != null)
                {
                    if ((masterEnabled() || cap.ActiveEncoder != null) && !await confirm())
                    { result.Text = "Change cancelled. Saved preference retained."; return; }
                    if (!admitted()) { result.Text = "Recording settings are no longer admitted."; return; }
                    result.Text = "Applying encoder preference...";
                    var outcome = await request(expected, requested);
                    result.Text = outcome.Message ?? (outcome.Accepted ? "Encoder preference saved." : "Encoder change not confirmed.");
                }
                else result.Text = "Checking encoder capabilities...";
                cap = admitted() ? await read() : RecordingEncoderCapabilities.Create(readSaved(), null, null);
                if (requested == null) result.Text = cap.Probed ? "Hardware check complete." : "Hardware check unavailable.";
            }
            catch (Exception)
            {
                cap = RecordingEncoderCapabilities.Create(readSaved(), null, null);
                result.Text = "Encoder operation could not be confirmed. Saved preference shown; check hardware again.";
            }
            finally
            {
                try
                {
                    if (!admitted() || cap.Saved != readSaved()) cap = RecordingEncoderCapabilities.Create(readSaved(), null, null);
                }
                finally { SetRecordingBindingBusy(false); }
                Render();
            }
        }
        encoder.SelectionChanged += (_, _) => { if (!syncingChoices) Enable(); };
        preset.SelectionChanged += (_, _) => { if (!syncingChoices) Enable(); };
        refresh.Click += async (_, _) => await Run(null);
        applyEncoder.Click += async (_, _) =>
        {
            if (applyEncoder.IsEnabled && encoder.SelectedItem is ComboBoxItem { Tag: string id })
                await Run(cap.Saved with { EncoderId = id });
        };
        applyPreset.Click += async (_, _) =>
        {
            if (applyPreset.IsEnabled && preset.SelectedItem is ComboBoxItem { Tag: CaptureEngine.NvencSpeed speed })
                await Run(cap.Saved with { Preset = speed });
        };
        RecordingBindingBusyChanged += Enable;
        Present(() =>
        {
            if (!recordingBindingBusy && cap.Saved != readSaved())
            {
                cap = RecordingEncoderCapabilities.Create(readSaved(), null, null);
                Render();
            }
        });
        panel.IsVisibleChanged += (_, _) =>
        {
            if (panel.IsVisible && !recordingBindingBusy && cap.Saved != readSaved())
            {
                cap = RecordingEncoderCapabilities.Create(readSaved(), null, null);
                Render();
            }
        };
        Render();
        return panel;
    }

    /// <summary>The pieces of the camera page, placed into the two V2.2 cards by the host.</summary>
    internal sealed record NativeCameraRows(
        FrameworkElement Show, FrameworkElement Device,
        FrameworkElement Preview, FrameworkElement Ratio, FrameworkElement Placement, FrameworkElement Size,
        FrameworkElement Mirror, FrameworkElement Crop, FrameworkElement Exact);

    /// <summary>Everything the camera panel may reach beyond the recorder camera seams.</summary>
    internal sealed record NativeCameraHost
    {
        /// <summary>Protected preview: no device row actions, and layout edits stay in the session.</summary>
        internal Func<bool>? SessionLayout { get; init; }
        /// <summary>The display whose size the pixel values refer to. Listing it starts no capture.</summary>
        internal Func<Task<MonitorInfo?>>? ReadDisplay { get; init; }
        /// <summary>An explicit file dialog for the illustration picture.</summary>
        internal Func<FrameworkElement, string?>? PickPicture { get; init; }
        internal Func<NativeCameraRows, FrameworkElement>? Compose { get; init; }
        internal Action<Action>? Present { get; init; }
        internal Func<CameraOptions, long>? BeginPreview { get; init; }
        internal Func<long, byte[], int[], CaptureEngine.CameraPreview>? ReadPreview { get; init; }
        internal Action<long>? EndPreview { get; init; }
    }

    private static readonly (string Name, double Value)[] CameraRatios =
        [("16:9", 16d / 9), ("21:9", 64d / 27), ("16:10", 1.6), ("4:3", 4d / 3), ("9:16", 9d / 16), ("1:1", 1)];
    private static readonly (string Key, double Share)[] CameraSizes = [("S", .18), ("M", .26), ("L", .36)];

    private void BuildCameraSettings(SectionUi section, AppSettings settings)
    {
        bool preview = !NativeWindow.LiveRecorderAllowed;
        var host = new NativeCameraHost
        {
            SessionLayout = preview ? () => !NativeWindow.LiveRecorderAllowed : null,
            ReadDisplay = async () =>
            {
                var displays = await Task.Run(Monitors.List);
                return QuickClip.Shell.AppHost.ResolveManualTarget(AppSettings.Current, displays) ??
                    displays.FirstOrDefault(display => display.IsPrimary) ?? displays.FirstOrDefault();
            },
            PickPicture = owner =>
            {
                if (!NativeWindow.LiveRecorderAllowed) return null;
                var dialog = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Illustration picture", CheckFileExists = true, Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp",
                };
                return dialog.ShowDialog(Window.GetWindow(owner)) == true ? dialog.FileName : null;
            },
            Present = Present,
            BeginPreview = expected => App.Host!.BeginSettingsCameraPreview(expected),
            ReadPreview = (token, pixels, info) => App.Host!.ReadSettingsCameraPreview(token, pixels, info),
            EndPreview = token => App.Host!.EndSettingsCameraPreview(token),
            Compose = rows =>
            {
                var choose = Group(section, "Camera in recordings");
                CameraRow(choose, rows.Show, "Show camera in recordings record camera with clips visibility shortcut");
                CameraRow(choose, rows.Device, "Camera device refresh");
                foreach (var row in choose.Rows) row.Root.Margin = new Thickness(16, 0, 16, 0);
                var composition = Group(section, "Composition");
                CameraRow(composition, rows.Preview, "Camera layout preview drag position picture live preview", visual: true);
                CameraRow(composition, rows.Ratio, "Recording ratio aspect canvas size pixels");
                CameraRow(composition, rows.Placement, "Placement corner overlay position");
                CameraRow(composition, rows.Size, "Size width height custom pixels");
                CameraRow(composition, rows.Mirror, "Mirror camera");
                CameraRow(composition, rows.Crop, "Crop camera to frame");
                CameraRow(composition, rows.Exact, "Exact position offset pixels overlay placement");
                var split = new NativeCameraSplitPanel { Margin = new Thickness(16, 10, 16, 8) };
                foreach (var row in composition.Rows)
                {
                    composition.Body.Children.Remove(row.Root);
                    split.Children.Add(row.Root);
                }
                composition.Body.Children.Add(split);
                return section.Root;
            },
        };
        CreateCameraPanel(() => settings.Camera, () => NativeWindow.LiveRecorderAllowed,
            () => selected == "camera" && search.Text.Length == 0,
            () => App.Host!.ReadRecordingCameraCapabilitiesAsync(),
            (expected, requested) => NativeWindow.LiveRecorderAllowed
                ? App.Host!.RequestRecordingCameraAsync(expected, requested)
                : Task.FromResult(SessionCameraLayout(settings, expected, requested)),
            (pixels, info) => App.Host!.ReadRecordingCameraPreview(pixels, info),
            RefreshPresentation, host);
    }

    private void CameraRow(GroupUi group, FrameworkElement content, string search, bool visual = false)
    {
        AddRow(group, content, search, null, visual);
        var row = group.Rows[^1].Root;
        rowBorders.Remove(row);
        row.MinHeight = 0;
        row.Padding = visual ? new Thickness(0, 0, 0, 8) : new Thickness(0, 7, 0, 7);
    }

    /// <summary>Preview-only write: layout fields, never the device, consent or visibility.</summary>
    internal static RecordingPreferenceResult SessionCameraLayout(AppSettings settings, CameraOptions expected,
        CameraOptions requested)
    {
        var layoutOnly = requested with
        {
            X = expected.X, Y = expected.Y, Width = expected.Width, Height = expected.Height,
            Crop = expected.Crop, Mirror = expected.Mirror,
        };
        if (settings.Camera != expected || layoutOnly != expected || requested != requested.Normalized())
            return RecordingPreferenceResult.Rejected("Camera layout was not changed.");
        return NativeSettingCommit.Change(() => settings.Camera, value => settings.Camera = value, requested, reconfigure: true)
            ? RecordingPreferenceResult.Success : RecordingPreferenceResult.Rejected("Camera layout was not changed.");
    }

    internal FrameworkElement CreateCameraPanel(Func<CameraOptions> readSaved, Func<bool> admitted, Func<bool> pageSelected,
        Func<Task<RecordingCameraCapabilities>> readInventory,
        Func<CameraOptions, CameraOptions, Task<RecordingPreferenceResult>> request,
        Func<byte[]?, int[]?, CaptureEngine.CameraPreview> readPreview, Action preferenceChanged, NativeCameraHost? host = null)
    {
        host ??= new NativeCameraHost();
        bool protectedPage = host.SessionLayout?.Invoke() == true;
        var cap = RecordingCameraCapabilities.Create(readSaved(), null, readSaved().PreferenceStatus);
        bool suspended = false, syncingChoices = false, inventoryEntered = false, inventoryFailed = false;
        bool customSize = false, exact = false;
        CameraAnchor? chosen = null;
        MonitorInfo? display = null;
        int displayRead = 0, pictureRead = 0;
        string? ratioOverride = null;
        Window? previewWindow = null;
        FrameworkElement panel = null!;
        bool SessionOnly() => !admitted() && host.SessionLayout?.Invoke() == true;

        // ---- Camera in recordings
        var status = new NativeCameraNotice("RecordingCameraStatus");
        var inventory = new NativeCameraNotice("RecordingCameraInventory");
        var result = new NativeCameraNotice("RecordingCameraResult");
        // Placement problems appear beside the composition, where the edit was made.
        var layoutResult = new NativeCameraNotice("CameraLayoutResult");
        var enable = Toggle("Show camera in recordings", "Recordcamerawithclips",
            "The camera is opened only during an authorized recording.", cap.Saved.Enabled && cap.Saved.Visible);
        // Only shown when an earlier privacy fence failed while the preference is already off.
        var retryOff = ActionButton("Retry turning camera off", "RecordingCameraRetryOff");
        retryOff.HorizontalAlignment = HorizontalAlignment.Left;
        var shortcut = ActionButton("Camera shortcut", "CameraHotkeySettings");
        shortcut.SetResourceReference(StyleProperty, "SmallGhostButton");
        shortcut.HorizontalAlignment = HorizontalAlignment.Left;
        shortcut.Margin = new Thickness(0, 2, 0, 0);
        shortcut.Padding = new Thickness(0);
        shortcut.Click += (_, _) => OpenCategory("hotkeys");
        var showWords = CameraWords("Show camera in recordings",
            "When on, the camera is opened during an authorized recording and composited into new clips. Off releases the camera.",
            CameraInfo("CameraInfo:Recording", "About camera recording",
                "Choosing a device does not open it. Turn on camera for authorized recordings only; off releases it."));
        showWords.Children.Add(shortcut);
        var show = new StackPanel();
        show.Children.Add(CameraLine(showWords, protectedPage
            ? CameraUnavailable("Record camera with clips", "Camera recording cannot be enabled in this preview.") : enable));
        if (!protectedPage) show.Children.Add(retryOff);
        show.Children.Add(status);

        var device = RecordingPicker("RecordingCameraDevice", "Camera device");
        device.MinWidth = 190;
        device.MaxWidth = 280;
        var refresh = ActionButton("Refresh", "RefreshRecordingCameras");
        AutomationProperties.SetName(refresh, "Refresh cameras");
        var deviceBlock = new StackPanel();
        var deviceWords = CameraWords("Camera", protectedPage
            ? (cap.Saved.DeviceName is { Length: > 0 } saved ? "Saved: " + saved + ". " : "") + "No camera device is listed or opened in this preview."
            : "Listed when this page opens. Picking one saves that exact device.", null);
        deviceBlock.Children.Add(protectedPage
            ? CameraLine(deviceWords, CameraUnavailable("Camera device", "No camera device is listed or opened in this preview."))
            : CameraLine(deviceWords, device, refresh));
        deviceBlock.Children.Add(inventory);
        deviceBlock.Children.Add(result);

        // ---- Composition: preview column
        var composition = new NativeCameraSample();
        var previewToggle = ActionButton("Show live preview", "RecordingCameraPreviewToggle");
        var previewLabel = new TextBlock { Text = "Show live preview" };
        var previewContent = new StackPanel { Orientation = Orientation.Horizontal };
        var cameraGlyph = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(IconData("camera")), Width = 14, Height = 12, Stretch = Stretch.Uniform,
            StrokeThickness = 1.3, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        cameraGlyph.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Fg1");
        previewContent.Children.Add(cameraGlyph);
        previewContent.Children.Add(previewLabel);
        previewToggle.Content = previewContent;
        ToolTipService.SetShowOnDisabled(previewToggle, true);
        previewToggle.ToolTip = "Open only the selected camera for this page, or reuse its authorized recording stream. Does not start recording.";
        AutomationProperties.SetHelpText(previewToggle, previewToggle.ToolTip.ToString()!);
        var choosePicture = ActionButton("Choose picture…", "CameraSamplePicture");
        ToolTipService.SetShowOnDisabled(choosePicture, true);
        choosePicture.ToolTip = protectedPage ? "Picking a file is not available in this preview."
            : "Use a picture from this PC in the illustration only. It is not saved or recorded.";
        AutomationProperties.SetHelpText(choosePicture, choosePicture.ToolTip.ToString()!);
        var removePicture = ActionButton("Remove picture", "CameraSamplePictureClear");
        removePicture.Visibility = Visibility.Collapsed;
        var previewActions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        previewActions.Children.Add(previewToggle);
        previewActions.Children.Add(choosePicture);
        previewActions.Children.Add(removePicture);
        previewActions.Children.Add(CameraInfo("CameraInfo:Preview", "About live preview",
            "Explicit video-only preview of the selected device. Leaving this page stops it. No preview media is saved. A display recording may include this preview."));
        var previewStatus = new NativeCameraNotice("RecordingCameraPreviewStatus");
        var pictureStatus = new NativeCameraNotice("CameraSamplePictureStatus");
        long previewToken = 0;
        CameraCanvas? liveCanvas = null;
        bool explicitSession = host.BeginPreview != null && host.ReadPreview != null && host.EndPreview != null;
        var preview = new NativeRecordingCameraPreview(
            (pixels, info) => explicitSession && previewToken != 0 && pixels != null && info != null
                ? host.ReadPreview!(previewToken, pixels, info) : readPreview(pixels, info),
            explicitSession, () => Canvas());
        var matchCamera = ActionButton("Match camera aspect", "CameraRatio:Device");
        matchCamera.HorizontalAlignment = HorizontalAlignment.Left;
        matchCamera.Visibility = Visibility.Collapsed;
        matchCamera.ToolTip = "Resize the overlay to match the live camera format, keeping its anchored edges where possible.";
        preview.Image.HorizontalAlignment = HorizontalAlignment.Left;
        preview.Image.Margin = new Thickness(0, 6, 0, 0);
        var previewColumn = new StackPanel();
        previewColumn.Children.Add(composition);
        previewColumn.Children.Add(layoutResult);
        previewColumn.Children.Add(previewActions);
        previewColumn.Children.Add(pictureStatus);
        previewColumn.Children.Add(previewStatus);
        previewColumn.Children.Add(matchCamera);

        // ---- Composition: controls column
        var ratioButtons = new List<RadioButton>();
        var ratioHost = CameraSegments(CameraRatios.Select(r => (r.Name, r.Name, "Preview ratio " + r.Name)),
            "CameraRatio:", ratioButtons, compact: true);
        var canvasSize = SubText("");
        AutomationProperties.SetAutomationId(canvasSize, "CameraCanvasSize");
        var ratio = new StackPanel();
        ratio.Children.Add(CameraWords("Recording ratio", "Edit on any preview ratio. Overlay pixel size is preserved where it fits; placement follows available space. Recording ratio is unchanged.", null));
        ratioHost.Margin = new Thickness(0, 6, 0, 0);
        ratioHost.HorizontalAlignment = HorizontalAlignment.Left;
        ratio.Children.Add(ratioHost);
        var actualRatio=ActionButton("Use recording ratio","CameraRatio:Actual");
        actualRatio.HorizontalAlignment=HorizontalAlignment.Left;actualRatio.Visibility=Visibility.Collapsed;
        actualRatio.ToolTip="Return the illustration to the actual recording aspect. This does not change recording settings.";
        AutomationProperties.SetHelpText(actualRatio,actualRatio.ToolTip.ToString()!);
        ratio.Children.Add(actualRatio);
        // Under the preview, which has the spare height, so the controls keep the approved row positions.
        previewColumn.Children.Add(canvasSize);

        var anchorButtons = new List<(CameraAnchor Anchor, Button Button)>();
        var anchorGrid = new UniformGrid { Rows = 3, Columns = 3 };
        var anchorStyle = CameraAnchorTemplate();
        foreach (var (name, x, y) in new[]
        {
            ("Top left", CameraEdge.Start, CameraEdge.Start), ("Top center", CameraEdge.Center, CameraEdge.Start),
            ("Top right", CameraEdge.End, CameraEdge.Start), ("Middle left", CameraEdge.Start, CameraEdge.Center),
            ("Center", CameraEdge.Center, CameraEdge.Center), ("Middle right", CameraEdge.End, CameraEdge.Center),
            ("Bottom left", CameraEdge.Start, CameraEdge.End), ("Bottom center", CameraEdge.Center, CameraEdge.End),
            ("Bottom right", CameraEdge.End, CameraEdge.End),
        })
        {
            var button = new Button { Template = anchorStyle, Width = 44, Height = 30, Margin = new Thickness(2), ToolTip = name };
            button.SetResourceReference(BackgroundProperty, "Raised2");
            button.SetResourceReference(BorderBrushProperty, "Line2");
            AutomationProperties.SetAutomationId(button, "CameraAnchor:" + name.Replace(" ", ""));
            AutomationProperties.SetName(button, name);
            anchorGrid.Children.Add(button);
            anchorButtons.Add((new CameraAnchor(x, y), button));
        }
        var anchorHost = new Border
        {
            Child = anchorGrid, Padding = new Thickness(3), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
        };
        anchorHost.SetResourceReference(Border.BackgroundProperty, "Sunken");
        anchorHost.SetResourceReference(Border.BorderBrushProperty, "Line2");
        var placementRow = CameraLine(CameraWords("Placement", null, null), anchorHost);

        var sizeButtons = new List<RadioButton>();
        var sizeHost = CameraSegments(CameraSizes
                .Select(s => (s.Key, $"{s.Key} · {s.Share * 100:0}%", $"{s.Key} size, {s.Share * 100:0} percent of the width"))
                .Append(("Custom", "Custom", "Custom size in pixels")), "CameraSize:", sizeButtons);
        var sizeText = SubText("");
        AutomationProperties.SetAutomationId(sizeText, "CameraSizeText");
        var widthBox = CameraPixelBox("CameraLayoutWidth", "Camera width in pixels");
        var heightBox = CameraPixelBox("CameraLayoutHeight", "Camera height in pixels");
        var customFields = CameraFields(("Width (px)", widthBox), ("Height (px)", heightBox));
        var sizeWords = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sizeWords.Children.Add(Text("Size", "Fg1", 13, FontWeights.Medium));
        sizeWords.Children.Add(sizeText);
        var size = new StackPanel();
        size.Children.Add(CameraLine(sizeWords, sizeHost));
        size.Children.Add(customFields.Panel);
        var aspectLock = Toggle("Lock camera aspect ratio for size fields", "CameraAspectLock", "Preserve the frame shape for presets and numeric size edits. Drag corners proportionally by default; Shift frees them.", false);
        previewColumn.Children.Add(CameraLine(CameraWords("Lock aspect for sizes", null, null), aspectLock));
        aspectLock.Checked += (_, _) => composition.LockAspect = true;
        aspectLock.Unchecked += (_, _) => composition.LockAspect = false;

        var mirror = Toggle("Mirror camera", "Mirrorcamera", "", cap.Saved.Mirror);
        var mirrorRow = CameraLine(CameraWords("Mirror", null, null), mirror);
        var crop = Toggle("Crop camera to frame", "Cropcameratoframe",
            "Fills the frame and crops the edges. Off fits the whole picture inside the frame.", cap.Saved.Crop);
        var cropRow = CameraLine(CameraWords("Crop camera to frame", null, null), crop);

        var exactSwitch = Toggle("Use exact position", "CameraExactPosition", "Enter pixel offsets from the chosen edges.", false);
        var placementText = SubText("");
        AutomationProperties.SetAutomationId(placementText, "CameraPlacement");
        var exactWords = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var exactTitle = new StackPanel { Orientation = Orientation.Horizontal };
        exactTitle.Children.Add(Text("Exact position", "Fg1", 13, FontWeights.Medium));
        exactTitle.Children.Add(CameraInfo("CameraInfo:Position", "About exact position",
            "Offsets are pixels inward from the selected edges. Drag the frame or corner; arrow keys move 1 px (Shift: 10). With crop off, the full camera fits inside the frame."));
        exactWords.Children.Add(exactTitle);
        exactWords.Children.Add(placementText);
        var xBox = CameraPixelBox("CameraLayoutX", "Horizontal offset in pixels");
        var yBox = CameraPixelBox("CameraLayoutY", "Vertical offset in pixels");
        var offsetFields = CameraFields(("From right (px)", xBox), ("From bottom (px)", yBox));
        var exactRow = new StackPanel();
        exactRow.Children.Add(CameraLine(exactWords, exactSwitch));
        exactRow.Children.Add(offsetFields.Panel);

        var rows = new NativeCameraRows(show, deviceBlock, previewColumn, ratio, placementRow, size, mirrorRow, cropRow, exactRow);

        CameraCanvas Canvas() => liveCanvas ?? CameraCanvas.From(display?.Width ?? CameraCanvas.Reference.Width,
            display?.Height ?? CameraCanvas.Reference.Height, AppSettings.Current.RecordAspect, AppSettings.Current.RecordResolution);
        CameraAnchor AnchorFor(CameraOptions options, CameraCanvas canvas) => chosen ?? CameraPlacement.Anchor(options, canvas);
        string? SizeKey(CameraOptions options, CameraCanvas canvas) => customSize ? null :
            CameraSizes.Where(s => CameraPlacement.MatchesPreset(options, canvas, s.Share)).Select(s => s.Key).FirstOrDefault();

        bool OnPage() => admitted() && panel.IsLoaded && panel.IsVisible && panel.IsEnabled &&
            pageSelected() && previewWindow is { IsActive: true, IsVisible: true } &&
            previewWindow.WindowState != WindowState.Minimized;
        bool VerifiedDevice() => cap.Probed && cap.Saved.DeviceId != null && cap.Choices.Any(c => c.Id == cap.Saved.DeviceId && c.Available);
        bool LayoutReady() => !recordingBindingBusy && (SessionOnly() ||
            admitted() && (!suspended || cap.Saved.PreferenceStatus != CameraStatus.Waiting));
        void ClearPreview()
        {
            preview.StopRequest();
            composition.SetLivePicture(null, 0, 0);
            var token = previewToken;
            previewToken = 0;
            if (token != 0) host.EndPreview?.Invoke(token);
            matchCamera.Visibility = Visibility.Collapsed;
            if (previewLabel.Text != "Show live preview") previewLabel.Text = "Show live preview";
            previewStatus.Show("");
            if (liveCanvas != null) { liveCanvas = null; RenderLayout(); }
        }
        void Enable()
        {
            bool ready = admitted() && !recordingBindingBusy;
            refresh.IsEnabled = ready;
            device.IsEnabled = ready && cap.Probed && !suspended;
            bool showing = cap.Saved.Enabled && cap.Saved.Visible;
            enable.IsEnabled = ready && (showing || (!suspended && VerifiedDevice()));
            retryOff.Visibility = suspended && !showing ? Visibility.Visible : Visibility.Collapsed;
            retryOff.IsEnabled = ready && suspended && !showing;
            bool layout = LayoutReady();
            mirror.IsEnabled = crop.IsEnabled = aspectLock.IsEnabled = layout;
            composition.Editable = layout;
            widthBox.IsEnabled = heightBox.IsEnabled = xBox.IsEnabled = yBox.IsEnabled = layout;
            foreach (var (cell, button) in anchorButtons)
                button.IsEnabled = layout && cell != new CameraAnchor(CameraEdge.Center, CameraEdge.Center);
            foreach (var button in sizeButtons) button.IsEnabled = layout;
            choosePicture.IsEnabled = ready;
            previewToggle.IsEnabled = OnPage() && ready && !suspended && (explicitSession ? VerifiedDevice() : cap.Saved.PreferenceStatus == CameraStatus.Waiting);
            if (!OnPage() || suspended || (explicitSession && !VerifiedDevice())) ClearPreview();
        }
        // Pixel wording and fields for one rectangle: the saved one, or the one under the pointer.
        void Readout(CameraOptions options)
        {
            var canvas = Canvas();
            var from = AnchorFor(options, canvas);
            var pixels = CameraPlacement.Pixels(options, canvas);
            int x = CameraPlacement.OffsetX(options, canvas, from.Horizontal), y = CameraPlacement.OffsetY(options, canvas, from.Vertical);
            sizeText.Text = $"{pixels.Width} × {pixels.Height} px";
            placementText.Text = $"{CameraOffsetText(from.Horizontal, x, true)} · {CameraOffsetText(from.Vertical, y, false)} · {pixels.Width} × {pixels.Height} px";
            offsetFields.Labels[0].Text = from.Horizontal switch { CameraEdge.Start => "From left (px)", CameraEdge.End => "From right (px)", _ => "From centre, right + (px)" };
            offsetFields.Labels[1].Text = from.Vertical switch { CameraEdge.Start => "From top (px)", CameraEdge.End => "From bottom (px)", _ => "From centre, down + (px)" };
            CameraFill(widthBox, pixels.Width);
            CameraFill(heightBox, pixels.Height);
            CameraFill(xBox, x);
            CameraFill(yBox, y);
        }
        void RenderLayout()
        {
            bool nested = syncingChoices;
            syncingChoices = true;
            try
            {
                var options = cap.Saved;
                var canvas = Canvas();
                var from = AnchorFor(options, canvas);
                double actual = canvas.Width / (double)canvas.Height;
                string? matching = CameraRatios.Where(r => Math.Abs(actual / r.Value - 1) < .01).Select(r => r.Name).FirstOrDefault();
                string recording = matching ?? $"{canvas.Width}×{canvas.Height}";
                if (ratioOverride == matching) ratioOverride = null;
                double previewAspect = ratioOverride == null ? actual : CameraRatios.First(r => r.Name == ratioOverride).Value;
                int shortSide = Math.Min(canvas.Width, canvas.Height);
                CameraCanvas Alternate(double a) => new((int)Math.Round(shortSide * Math.Max(1, a)), (int)Math.Round(shortSide / Math.Min(1, a)));
                var displayed = ratioOverride == null ? canvas : Alternate(previewAspect);
                var possible = CameraRatios.Select(r => Alternate(r.Value)).Append(canvas).ToArray();
                var envelope = new CameraCanvas(possible.Max(c => c.Width), possible.Max(c => c.Height));
                var illustrated = CameraPlacement.ProjectEditable(options, canvas, displayed);
                bool adjusted = ratioOverride != null && (CameraPlacement.Pixels(illustrated, displayed).Width != CameraPlacement.Pixels(options, canvas).Width || CameraPlacement.Pixels(illustrated, displayed).Height != CameraPlacement.Pixels(options, canvas).Height || CameraPlacement.OffsetX(illustrated, displayed, from.Horizontal) != CameraPlacement.OffsetX(options, canvas, from.Horizontal) || CameraPlacement.OffsetY(illustrated, displayed, from.Vertical) != CameraPlacement.OffsetY(options, canvas, from.Vertical));
                composition.Editable = LayoutReady();
                composition.Show(options, canvas, from, previewAspect, ratioOverride == null
                    ? $"Recording {recording} · illustration" : $"Preview {ratioOverride} · recording is {recording}", displayed, envelope);
                for (int i = 0; i < ratioButtons.Count; i++)
                    ratioButtons[i].IsChecked = CameraRatios[i].Name == (ratioOverride ?? matching);
                actualRatio.Visibility=ratioOverride!=null?Visibility.Visible:Visibility.Collapsed;
                canvasSize.Text = display == null
                    ? $"Pixels: {canvas.Width} × {canvas.Height} reference canvas (display not read)"
                    : $"Pixels: {canvas.Width} × {canvas.Height} canvas of display {QuickClip.Views.SettingsView.DisplayNumber(display.DeviceName, 1)} ({display.Width} × {display.Height})";
                if (liveCanvas != null) canvasSize.Text = $"Pixels: {canvas.Width} x {canvas.Height} actual recording output";
                if (adjusted) canvasSize.Text += " | Alternate preview projection; readouts are recording pixels.";
                string? key = SizeKey(options, canvas);
                for (int i = 0; i < sizeButtons.Count; i++)
                    sizeButtons[i].IsChecked = i < CameraSizes.Length ? CameraSizes[i].Key == key : key == null;
                customFields.Panel.Visibility = key == null ? Visibility.Visible : Visibility.Collapsed;
                offsetFields.Panel.Visibility = exact ? Visibility.Visible : Visibility.Collapsed;
                exactSwitch.IsChecked = exact;
                bool flush = CameraPlacement.OffsetX(options, canvas, from.Horizontal) == 0 &&
                    CameraPlacement.OffsetY(options, canvas, from.Vertical) == 0;
                foreach (var (cell, button) in anchorButtons)
                {
                    string state = cell != from ? "" : flush ? "Flush" : "Offset";
                    button.Tag = state;
                    AutomationProperties.SetItemStatus(button, state switch
                    {
                        "Flush" => "Current position", "Offset" => "Offsets are measured from here", _ => "",
                    });
                }
                Readout(options);
            }
            finally { syncingChoices = nested; }
        }
        void ShowStatus(CameraStatus reported, bool? awaitingRecording = null)
        {
            if (protectedPage) { status.Show(""); return; }
            status.Show(CameraStatusMessage(reported, suspended, awaitingRecording, VerifiedDevice()),
                suspended || reported is CameraStatus.Unavailable or CameraStatus.Unsupported,
                warning:reported == CameraStatus.ChooseDevice);
        }
        void ShowInventory()
        {
            if (protectedPage) { inventory.Show(""); return; }
            if (cap.Message != null)
                // "Not checked yet" is information; a failed listing or a suspension is an error.
                inventory.Show(cap.Message, inventoryFailed || cap.Message.Contains("suspended", StringComparison.OrdinalIgnoreCase));
            else if (cap.Saved.DeviceId != null && !VerifiedDevice())
                inventory.Show("Saved camera is disconnected. The selection is kept; reconnect it or choose another.", true);
            else inventory.Show(cap.Choices.Count <= 1 ? "No camera found. Connect one, then refresh." : "",warning:cap.Choices.Count<=1);
        }
        void Render()
        {
            syncingChoices = true;
            try
            {
                FillRecordingPicker(device, cap.Choices.Select(c => (c.Id, c.Label +
                    (c.Available ? "" : cap.Probed ? " (disconnected; kept)" : " (availability unknown)"), c.Available)), cap.Saved.DeviceId);
                enable.IsChecked = cap.Saved.Enabled && cap.Saved.Visible;
                mirror.IsChecked = cap.Saved.Mirror;
                crop.IsChecked = cap.Saved.Crop;
                ShowInventory();
                ShowStatus(cap.Status);
                RenderLayout();
            }
            finally { syncingChoices = false; Enable(); }
        }
        void SyncSaved(bool retainInventory)
        {
            var actual = readSaved();
            if (actual != cap.Saved) chosen = null;
            if (retainInventory && cap.Probed)
            {
                var choices = cap.Choices.Where(c => c.Available || c.Id == actual.DeviceId).ToList();
                if (actual.DeviceId != null && choices.All(c => c.Id != actual.DeviceId))
                    choices.Add(new(actual.DeviceId, actual.DeviceName ?? "Selected camera", false));
                cap = cap with { Saved = actual, Choices = choices, Status = actual.PreferenceStatus };
            }
            else cap = RecordingCameraCapabilities.Create(actual, null, actual.PreferenceStatus);
        }
        async Task Apply(CameraOptions requested, bool layoutOnly = false)
        {
            bool session = SessionOnly();
            if ((!session && !admitted()) || recordingBindingBusy) { Render(); return; }
            var expected = cap.Saved;
            var keep = chosen;
            bool accepted = false;
            var report = layoutOnly ? layoutResult : result;
            // Editors disable while the write is pending; return keyboard focus to the same one.
            var focused = Keyboard.FocusedElement as UIElement;
            if (!layoutOnly || !explicitSession) ClearPreview();
            result.Show("");
            layoutResult.Show("");
            SetRecordingBindingBusy(true);
            try
            {
                if (!layoutOnly) result.Show("Applying camera preference...");
                var outcome = await request(expected, requested.Normalized());
                accepted = outcome.Accepted;
                if (session)
                    report.Show(outcome.Accepted ? "" : outcome.Message ?? "Camera layout was not changed.", !outcome.Accepted);
                else
                {
                    report.Show(outcome.Message ?? (!outcome.Accepted ? "Camera change not confirmed."
                        : layoutOnly ? "" : "Camera preference saved; check status for live availability."), !outcome.Accepted);
                    // A refused edit suspends the whole camera, so the first card says why as well.
                    if (layoutOnly && !outcome.Accepted) result.Show(outcome.Message ?? "Camera change not confirmed.", true);
                    if (!outcome.Accepted || !admitted()) suspended = true;
                    else if (requested.PreferenceStatus != CameraStatus.Waiting) suspended = false;
                }
                SyncSaved(!session && admitted() && cap.Probed);
                preferenceChanged();
            }
            catch (Exception)
            {
                suspended = true;
                SyncSaved(false);
                report.Show("Camera change not confirmed. Turn camera off before showing again.", true);
                if (layoutOnly) result.Show("Camera change not confirmed. Turn camera off before showing again.", true);
            }
            finally
            {
                // Offsets are only measured from a newly picked corner once the move was saved.
                chosen = accepted ? keep : null;
                SetRecordingBindingBusy(false);
                Render();
                if (focused is { IsEnabled: true, IsVisible: true } && Keyboard.FocusedElement is null or Window)
                    focused.Focus();
            }
        }
        async Task Layout(Func<CameraOptions, CameraOptions> change)
        {
            if (!LayoutReady()) { Render(); return; }
            if (SessionOnly() && cap.Saved != readSaved()) SyncSaved(false);
            var next = change(cap.Saved).Normalized();
            if (next == cap.Saved) { layoutResult.Show(""); Render(); return; }
            await Apply(next, layoutOnly: true);
        }
        async Task CommitBox(TextBox box, int minimum, int maximum, Func<CameraOptions, CameraCanvas, CameraAnchor, int, CameraOptions> change)
        {
            if (syncingChoices || !box.IsEnabled || box.Text == (string?)box.Tag) return;
            if (!int.TryParse(box.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value) ||
                value < minimum || value > maximum)
            {
                layoutResult.Show($"{AutomationProperties.GetName(box)}: enter a whole number from {minimum} to {maximum}. Nothing was changed.", true);
                box.Text = (string?)box.Tag ?? "";
                return;
            }
            var canvas = Canvas();
            var from = AnchorFor(cap.Saved, canvas);
            chosen = from;
            await Layout(options => change(options, canvas, from, value));
        }
        void Boxes(TextBox box, Func<(int Minimum, int Maximum)> range, Func<CameraOptions, CameraCanvas, CameraAnchor, int, CameraOptions> change)
        {
            async Task Commit() { var (minimum, maximum) = range(); await CommitBox(box, minimum, maximum, change); }
            box.LostFocus += async (_, _) => await Commit();
            box.KeyDown += async (_, e) =>
            {
                if (e.Key == Key.Enter) { e.Handled = true; await Commit(); }
                else if (e.Key == Key.Escape) { e.Handled = true; box.Text = (string?)box.Tag ?? ""; }
            };
        }
        Boxes(widthBox, () => (CameraPlacement.MinimumPixels(Canvas().Width), Canvas().Width),
            (options, canvas, from, value) => composition.LockAspect ? CameraPlacement.ScaleLocked(options, from, value / (canvas.Width * options.Width)) : CameraPlacement.Resize(options, canvas, from, value, null));
        Boxes(heightBox, () => (CameraPlacement.MinimumPixels(Canvas().Height), Canvas().Height),
            (options, canvas, from, value) => composition.LockAspect ? CameraPlacement.ScaleLocked(options, from, value / (canvas.Height * options.Height)) : CameraPlacement.Resize(options, canvas, from, null, value));
        Boxes(xBox, () => CameraPlacement.OffsetRange(cap.Saved.Width, Canvas().Width, AnchorFor(cap.Saved, Canvas()).Horizontal),
            (options, canvas, from, value) => CameraPlacement.Place(options, canvas, from, value,
                CameraPlacement.OffsetY(options, canvas, from.Vertical)) with { Y = options.Y });
        Boxes(yBox, () => CameraPlacement.OffsetRange(cap.Saved.Height, Canvas().Height, AnchorFor(cap.Saved, Canvas()).Vertical),
            (options, canvas, from, value) => CameraPlacement.Place(options, canvas, from,
                CameraPlacement.OffsetX(options, canvas, from.Horizontal), value) with { X = options.X });
        async Task ReadDisplay()
        {
            if (host.ReadDisplay == null || !admitted()) return;
            int expected = ++displayRead;
            MonitorInfo? read;
            try { read = await host.ReadDisplay(); }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Reading the camera canvas display failed", ex);
                read = null;
            }
            if (expected != displayRead || !admitted()) return;
            display = read;
            RenderLayout();
        }
        async Task Refresh()
        {
            if (!admitted() || recordingBindingBusy) return;
            ClearPreview();
            SetRecordingBindingBusy(true);
            try
            {
                result.Show("Refreshing camera inventory...");
                cap = await readInventory();
                inventoryFailed = !cap.Probed;
                if (!admitted() || cap.Saved != readSaved()) SyncSaved(false);
                if (cap.Message?.Contains("authorization is suspended", StringComparison.OrdinalIgnoreCase) == true)
                    suspended = true;
                result.Show(cap.Probed ? "" : "Camera inventory unavailable.", !cap.Probed);
            }
            catch (Exception)
            {
                inventoryFailed = true;
                SyncSaved(false);
                result.Show("Camera inventory could not be checked. Saved selection retained.", true);
            }
            finally { SetRecordingBindingBusy(false); Render(); }
            await ReadDisplay();
        }
        void Tick()
        {
            if (!OnPage()) { ClearPreview(); return; }
            if (recordingBindingBusy) { if (!cap.Saved.SameConsent(readSaved())) ClearPreview(); return; }
            if (cap.Saved != readSaved())
            {
                ClearPreview();
                SyncSaved(false);
                preferenceChanged();
                Render();
            }
            try
            {
                // At most one native preview read per tick. Status-only reads never allocate pixels.
                CameraStatus reported;
                bool awaitingRecording;
                if (preview.Requested && !suspended && (explicitSession ? cap.Saved.CanPreview : cap.Saved.PreferenceStatus == CameraStatus.Waiting))
                {
                    bool live = preview.PollRequested(() => OnPage() && !recordingBindingBusy && !suspended && cap.Saved == readSaved(), cap.Saved, Environment.TickCount64);
                    var recordingPreview = explicitSession ? readPreview(null, null) : preview.Frame;
                    reported = explicitSession ? recordingPreview.Status : preview.LastStatus;
                    awaitingRecording = explicitSession ? recordingPreview.AwaitingRecording : preview.AwaitingRecording;
                    var frame = preview.Frame;
                    if (live && !frame.SettingsOnly && liveCanvas != new CameraCanvas(frame.CanvasWidth, frame.CanvasHeight))
                    {
                        liveCanvas = new(frame.CanvasWidth, frame.CanvasHeight);
                        RenderLayout();
                    }
                    composition.SetLivePicture(live ? preview.Image.Source : null, frame.FormatWidth, frame.FormatHeight);
                    matchCamera.Visibility = live && frame.FormatWidth > 0 && frame.FormatHeight > 0
                        ? Visibility.Visible : Visibility.Collapsed;
                    if (live) previewStatus.Show(preview.Description);
                    else if(preview.Requested)
                        previewStatus.Show("Opening the selected camera or waiting for a fresh frame...", warning:true);
                    else
                    {
                        var failure = preview.LastStatus;
                        ClearPreview();
                        previewStatus.Show(failure switch
                        {
                            CameraStatus.Unsupported => "Preview unavailable for this recording or engine. Stop recording or enable its selected camera first.",
                            CameraStatus.Unavailable => "Camera unavailable: check device connection, Windows camera permissions or another app using it.",
                            CameraStatus.Waiting => "No fresh camera frame within five seconds. Try again.",
                            _ => "Live preview stopped."
                        }, error: failure is CameraStatus.Unavailable or CameraStatus.Unsupported, warning: failure == CameraStatus.Waiting);
                    }
                }
                else
                {
                    if (preview.Requested) ClearPreview();
                    var recordingPreview = readPreview(null, null);
                    reported = recordingPreview.Status;
                    awaitingRecording = recordingPreview.AwaitingRecording;
                }
                if (cap.Probed && cap.Saved.DeviceId != null && !VerifiedDevice() && reported == CameraStatus.Waiting)
                    reported = CameraStatus.Unavailable;
                ShowStatus(reported, awaitingRecording);
            }
            catch (Exception)
            {
                ClearPreview();
                status.Show("Camera status unavailable.", true);
            }
        }

        panel = host.Compose?.Invoke(rows) ?? CameraCards(rows);
        // Avoid repeatedly polling at the same phase of a 24/30/60 FPS encoder.
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(137) };
        timer.Tick += (_, _) => { if (!OnPage()) { timer.Stop(); ClearPreview(); Enable(); } else { AutoInventory(); Tick(); } };
        void AutoInventory()
        {
            if (!OnPage() || inventoryEntered || recordingBindingBusy) return;
            inventoryEntered = true;
            _ = Refresh();
        }
        void PageChanged()
        {
            if (!panel.IsLoaded || !panel.IsVisible || !pageSelected()) inventoryEntered = false;
            // Leaving the page, a modal or a hidden window ends a drag without writing it.
            if (!panel.IsVisible || !panel.IsEnabled || !pageSelected()) composition.CancelDrag();
            if (!OnPage()) { timer.Stop(); ClearPreview(); }
            else { if (!timer.IsEnabled) timer.Start(); AutoInventory(); }
            Enable();
        }
        void WindowChanged(object? sender, EventArgs args) => PageChanged();
        void WindowDeactivated(object? sender, EventArgs args) { composition.CancelDrag(); PageChanged(); }
        void WindowVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args) => PageChanged();
        void DetachWindow()
        {
            if (previewWindow == null) return;
            previewWindow.Activated -= WindowChanged;
            previewWindow.Deactivated -= WindowDeactivated;
            previewWindow.StateChanged -= WindowChanged;
            previewWindow.IsVisibleChanged -= WindowVisibilityChanged;
            previewWindow = null;
        }
        panel.Loaded += (_, _) =>
        {
            DetachWindow();
            previewWindow = Window.GetWindow(panel);
            if (previewWindow != null)
            {
                previewWindow.Activated += WindowChanged;
                previewWindow.Deactivated += WindowDeactivated;
                previewWindow.StateChanged += WindowChanged;
                previewWindow.IsVisibleChanged += WindowVisibilityChanged;
            }
            PageChanged();
        };
        panel.Unloaded += (_, _) =>
        {
            timer.Stop();
            composition.CancelDrag();
            ClearPreview();
            pictureRead++;
            composition.SetPicture(null);
            removePicture.Visibility = Visibility.Collapsed;
            DetachWindow();
        };
        panel.IsVisibleChanged += (_, _) => PageChanged();
        // The shell disables Body while an in-window modal is present.
        panel.IsEnabledChanged += (_, _) => PageChanged();
        recordingPageChanged += PageChanged;
        RecordingBindingBusyChanged += Enable;
        refresh.Click += async (_, _) => await Refresh();
        device.SelectionChanged += async (_, _) =>
        {
            if (!syncingChoices && device.IsEnabled && device.SelectedItem is ComboBoxItem { IsEnabled: true } item && !Equals(item.Tag, cap.Saved.DeviceId))
                await Apply(cap.Saved with { DeviceId = item.Tag as string, DeviceName = null });
        };
        // Checked/Unchecked also covers assistive toggle actions, which raise no click.
        void Switched(ToggleButton toggle, Func<bool, Task> apply)
        {
            async void Changed(object sender, RoutedEventArgs args)
            {
                if (syncingChoices) return;
                if (!toggle.IsEnabled) { Render(); return; }
                await apply(toggle.IsChecked == true);
            }
            toggle.Checked += Changed;
            toggle.Unchecked += Changed;
        }
        Switched(enable, on => Apply(on ? cap.Saved with { Enabled = true, Visible = true } : cap.Saved with { Enabled = false }));
        Switched(mirror, on => Layout(options => options with { Mirror = on }));
        Switched(crop, on => Layout(options => options with { Crop = on }));
        retryOff.Click += async (_, _) => { if (retryOff.IsEnabled) await Apply(cap.Saved with { Enabled = false }); };
        exactSwitch.Checked += (_, _) => { if (!syncingChoices) { exact = true; RenderLayout(); } };
        exactSwitch.Unchecked += (_, _) => { if (!syncingChoices) { exact = false; RenderLayout(); } };
        actualRatio.Click+=(_,_)=>{ratioOverride=null;RenderLayout();};
        for (int i = 0; i < ratioButtons.Count; i++)
        {
            string name = CameraRatios[i].Name;
            // Preview canvas only: the recording aspect is set under Video quality.
            ratioButtons[i].Checked += (_, _) => { if (!syncingChoices) { ratioOverride = name; RenderLayout(); } };
        }
        for (int i = 0; i < sizeButtons.Count; i++)
        {
            var button = sizeButtons[i];
            double? share = i < CameraSizes.Length ? CameraSizes[i].Share : null;
            button.Checked += async (_, _) =>
            {
                if (syncingChoices) return;
                if (!button.IsEnabled) { Render(); return; }
                customSize = share == null;
                if (share is not { } value) { RenderLayout(); return; }
                var canvas = Canvas();
                var from = AnchorFor(cap.Saved, canvas);
                chosen = from;
                await Layout(options => composition.LockAspect ? CameraPlacement.ScaleLocked(options, from, value / options.Width) : CameraPlacement.Preset(options, from, value));
            };
        }
        foreach (var (cell, button) in anchorButtons)
        {
            // A cell is the flush position in that corner or edge.
            button.Click += async (_, _) =>
            {
                if (!button.IsEnabled) return;
                chosen = cell;
                await Layout(options => CameraPlacement.Place(options, Canvas(), cell, 0, 0));
            };
        }
        composition.NativeFormatUnavailable += () => layoutResult.Show("Show live preview to restore the negotiated camera size.", warning: true);
        composition.Dragging += options =>
        {
            // A moved overlay is described from its nearest edges, also while it is still moving.
            if (!composition.IsResizing) chosen = null;
            Readout(options);
        };
        composition.Proposed += async proposed =>
        {
            if (!LayoutReady()) { Render(); return; }
            if (!SessionOnly() && cap.Saved != readSaved())
            {
                SyncSaved(false);
                layoutResult.Show("Camera settings changed during the drag. Nothing was moved.", true);
                Render();
                return;
            }
            await Layout(options => options with { X = proposed.X, Y = proposed.Y, Width = proposed.Width, Height = proposed.Height });
        };
        choosePicture.Click += async (_, _) =>
        {
            if (!choosePicture.IsEnabled || host.PickPicture == null || !admitted()) return;
            string? path = host.PickPicture(panel);
            if (path == null || !admitted()) return;
            int expected = ++pictureRead;
            pictureStatus.Show("");
            try
            {
                var image = await Task.Run(() => NativeCameraSample.LoadPicture(path));
                if (expected != pictureRead || !admitted()) return;
                composition.SetPicture(image);
                removePicture.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                if (expected != pictureRead) return;
                pictureStatus.Show(ex is System.IO.InvalidDataException ? ex.Message : "That picture could not be opened.", true);
            }
        };
        removePicture.Click += (_, _) =>
        {
            pictureRead++;
            composition.SetPicture(null);
            removePicture.Visibility = Visibility.Collapsed;
            pictureStatus.Show("");
        };
        previewToggle.Click += (_, _) =>
        {
            if (!previewToggle.IsEnabled) return;
            if (preview.Requested) ClearPreview();
            else
            {
                if (explicitSession)
                {
                    previewToken = host.BeginPreview!(cap.Saved);
                    if (previewToken == 0) { previewStatus.Show("Camera preview is not authorized.", error: true); return; }
                }
                preview.BeginRequest(cap.Saved,Environment.TickCount64);
                previewLabel.Text = "Stop live preview";
                Tick();
            }
        };
        matchCamera.Click += async (_, _) =>
        {
            var frame = preview.Frame;
            if (!OnPage() || frame.FormatWidth <= 0 || frame.FormatHeight <= 0 || cap.Saved != readSaved()) return;
            var canvas = Canvas();
            aspectLock.IsChecked = true;
            await Layout(options => CameraPlacement.MatchFormat(options, canvas, AnchorFor(options, canvas),
                frame.FormatWidth, frame.FormatHeight));
        };
        Render();
        host.Present?.Invoke(() =>
        {
            // The preview session has no recorder to notify, so saved values are followed here.
            if (SessionOnly() && !recordingBindingBusy && cap.Saved != readSaved()) { SyncSaved(false); Render(); }
            else RenderLayout();
        });
        return panel;
    }

    private static string CameraOffsetText(CameraEdge edge, int offset, bool horizontal) => edge switch
    {
        CameraEdge.Start => $"{offset} px from {(horizontal ? "left" : "top")}",
        CameraEdge.End => $"{offset} px from {(horizontal ? "right" : "bottom")}",
        _ when offset == 0 => horizontal ? "centred across" : "centred down",
        _ => $"{offset:+0;-0} px from {(horizontal ? "horizontal" : "vertical")} centre",
    };

    internal static string CameraStatusMessage(CameraStatus status, bool suspended, bool? awaitingRecording = null, bool deviceVerified = false) => suspended
        ? "Camera access is suspended. Turn the camera off, then on again."
        : status switch
        {
            CameraStatus.Off => "Camera off.",
            CameraStatus.Hidden => "Camera hidden.",
            CameraStatus.ChooseDevice => "Choose a camera.",
            CameraStatus.Unavailable => "Camera unavailable or disconnected.",
            CameraStatus.Unsupported => "Camera PiP is unsupported by the active engine or encoder.",
            CameraStatus.Live => "Camera is live in your recording.",
            CameraStatus.Waiting when awaitingRecording != false => deviceVerified ? "Camera ready. It will appear when recording starts." : "Camera configured. It will appear when recording starts.",
            _ => "Waiting for camera video. You can check it using live preview.",
        };

    // ---------------------------------------------------------------- camera presentation blocks

    private static Border CameraCards(NativeCameraRows rows)
    {
        var cards = new StackPanel();
        void Card(string title, params UIElement[] body)
        {
            var content = new StackPanel();
            content.Children.Add(Text(title, "Fg1", null, FontWeights.SemiBold));
            foreach (var element in body) content.Children.Add(element);
            cards.Children.Add(CardSurface(content));
        }
        Card("Camera in recordings", rows.Show, rows.Device);
        var split = new NativeCameraSplitPanel();
        foreach (var element in new[] { rows.Preview, rows.Ratio, rows.Placement, rows.Size, rows.Mirror, rows.Crop, rows.Exact })
            split.Children.Add(element);
        Card("Composition", split);
        return new Border { Child = cards };
    }

    private static StackPanel CameraWords(string title, string? detail, FrameworkElement? info)
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var heading = new StackPanel { Orientation = Orientation.Horizontal };
        heading.Children.Add(Text(title, "Fg1", 13, FontWeights.Medium));
        if (info != null) heading.Children.Add(info);
        words.Children.Add(heading);
        if (detail != null) words.Children.Add(SubText(detail));
        return words;
    }

    // Wording on the left, controls on the right, at the design's 40 DIP row height.
    private static DockPanel CameraLine(FrameworkElement words, params FrameworkElement[] trailing)
    {
        var line = new DockPanel { MinHeight = 36 };
        foreach (var control in Enumerable.Reverse(trailing))
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            control.Margin = new Thickness(12, 0, 0, 0);
            DockPanel.SetDock(control, Dock.Right);
            line.Children.Add(control);
        }
        line.Children.Add(words);
        return line;
    }

    private static Border CameraUnavailable(string label, string reason)
    {
        var words = Text("Unavailable", "Fg3", 11, FontWeights.SemiBold);
        AutomationProperties.SetName(words, label + ", unavailable");
        AutomationProperties.SetHelpText(words, reason);
        AutomationProperties.SetAutomationId(words, "SettingsUnavailable:" + label.Replace(" ", ""));
        var pill = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 8, 3), Child = words, ToolTip = reason };
        pill.SetResourceReference(Border.BackgroundProperty, "Panel");
        return pill;
    }

    // Compact help: hover, or focus and press, for the longer explanation.
    private static Button CameraInfo(string id, string name, string text)
    {
        UIElement? illustration = null;
        if (id == "CameraInfo:Position")
        {
            // A miniature recording canvas and inset camera rectangle: geometry, not camera pixels.
            var diagram = new Grid { Width = 144, Height = 80, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6) };
            var frame = new System.Windows.Shapes.Path { Data = Geometry.Parse("M2,2 H142 V78 H2 Z M84,39 H128 V65 H84 Z"), StrokeThickness = 1.5, Stretch = Stretch.None };
            frame.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Fg2");
            var offsets = new System.Windows.Shapes.Path { Data = Geometry.Parse("M128,52 H142 M132,48 L128,52 L132,56 M138,48 L142,52 L138,56 M106,65 V78 M102,69 L106,65 L110,69 M102,74 L106,78 L110,74"), StrokeThickness = 1.5, Stretch = Stretch.None };
            offsets.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentFg");
            diagram.Children.Add(frame); diagram.Children.Add(offsets);
            AutomationProperties.SetName(diagram, "Illustration of camera offsets from the right and bottom edges");
            illustration = diagram;
        }
        return new NativeSettingsInfoButton(id, name, text, illustration);
    }

    private static Border CameraSegments(IEnumerable<(string Key, string Label, string Name)> choices, string id,
        List<RadioButton> buttons, bool compact = false)
    {
        Panel panel = compact ? new UniformGrid { Rows = 1 } : new WrapPanel();
        KeyboardNavigation.SetDirectionalNavigation(panel, KeyboardNavigationMode.Contained);
        foreach (var (key, label, name) in choices)
        {
            var button = SegmentButton(label);
            button.Padding = new Thickness(compact ? 2 : 8, 0, compact ? 2 : 8, 0);
            if (compact) button.MinWidth = 0;
            AutomationProperties.SetAutomationId(button, id + key);
            AutomationProperties.SetName(button, name);
            panel.Children.Add(button);
            buttons.Add(button);
        }
        return SegmentHost(panel);
    }

    private static TextBox CameraPixelBox(string id, string name)
    {
        var box = new TextBox { Width = 84, MaxLength = 6, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetAutomationId(box, id);
        AutomationProperties.SetName(box, name);
        return box;
    }

    // The tag remembers the saved value, so leaving an unchanged field writes nothing.
    private static void CameraFill(TextBox box, int value)
    {
        var text = value.ToString(CultureInfo.InvariantCulture);
        box.Tag = text;
        if (box.Text != text) box.Text = text;
    }

    private static (WrapPanel Panel, TextBlock[] Labels) CameraFields(params (string Label, TextBox Box)[] fields)
    {
        var panel = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        var labels = new TextBlock[fields.Length];
        for (int i = 0; i < fields.Length; i++)
        {
            var field = new StackPanel { Margin = new Thickness(12, 0, 0, 0), MinWidth = 100 };
            labels[i] = SubText(fields[i].Label);
            labels[i].Margin = new Thickness(0, 0, 0, 3);
            field.Children.Add(labels[i]);
            field.Children.Add(fields[i].Box);
            panel.Children.Add(field);
        }
        return (panel, labels);
    }

    // The design's 3 x 3 placement cells: filled when flush there, outlined when offsets start there.
    private static ControlTemplate CameraAnchorTemplate()
    {
        var surface = new FrameworkElementFactory(typeof(Border), "surface");
        surface.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        surface.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        surface.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(System.Windows.Controls.Control.BackgroundProperty));
        surface.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(System.Windows.Controls.Control.BorderBrushProperty));
        var template = new ControlTemplate(typeof(Button)) { VisualTree = surface };
        void When(DependencyProperty property, object value, params (DependencyProperty Property, object Value)[] setters)
        {
            var trigger = new Trigger { Property = property, Value = value };
            foreach (var setter in setters) trigger.Setters.Add(new Setter(setter.Property, setter.Value, "surface"));
            template.Triggers.Add(trigger);
        }
        When(UIElement.IsMouseOverProperty, true, (Border.BackgroundProperty, new DynamicResourceExtension("Press")));
        When(UIElement.IsEnabledProperty, false, (UIElement.OpacityProperty, .45));
        When(FrameworkElement.TagProperty, "Flush", (Border.BackgroundProperty, new DynamicResourceExtension("Accent")),
            (Border.BorderBrushProperty, new DynamicResourceExtension("Accent")));
        When(FrameworkElement.TagProperty, "Offset", (Border.BorderBrushProperty, new DynamicResourceExtension("AccentFg")),
            (Border.BorderThicknessProperty, new Thickness(2)));
        When(UIElement.IsKeyboardFocusedProperty, true, (Border.BorderBrushProperty, new DynamicResourceExtension("Fg1")),
            (Border.BorderThicknessProperty, new Thickness(2)));
        return template;
    }
}

/// <summary>One compact status line. Errors are red on a red tint; an empty message takes no space.</summary>
internal sealed class NativeCameraNotice : Grid
{
    private readonly System.Windows.Shapes.Rectangle tint = new() { RadiusX = 8, RadiusY = 8, Opacity = .12 };
    private readonly TextBlock text = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly System.Windows.Shapes.Path mark = new(){Width=14,Height=14,StrokeThickness=1.5,Stretch=Stretch.Uniform,Margin=new Thickness(10,7,7,0),VerticalAlignment=VerticalAlignment.Top};

    internal NativeCameraNotice(string id)
    {
        AutomationProperties.SetAutomationId(text, id);
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        text.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        tint.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Err");
        Children.Add(tint);
        var row=new DockPanel();DockPanel.SetDock(mark,Dock.Left);row.Children.Add(mark);row.Children.Add(text);Children.Add(row);
        Show("");
    }

    private static Geometry FrozenMark(string data){var geometry=Geometry.Parse(data);geometry.Freeze();return geometry;}
    private static readonly Geometry ErrorMark=FrozenMark("M12,2 A10,10 0 1 1 11.99,2 M8,8 L16,16 M16,8 L8,16");
    private static readonly Geometry WarningMark=FrozenMark("M12,2 L23,22 H1 Z M12,8 V15 M12,18 V19");
    internal bool IsError { get; private set; }

    internal void Show(string message, bool error = false,bool warning=false)
    {
        IsError = error && message.Length > 0;
        bool warn=!IsError&&warning&&message.Length>0, emphasized=IsError||warn;
        if (text.Text != message) text.Text = message;
        string tone=IsError?"Err":warn?"Warn":"Fg3";
        text.SetResourceReference(TextBlock.ForegroundProperty,tone);
        mark.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,tone);
        tint.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,tone);
        mark.Data=IsError?ErrorMark:WarningMark;
        mark.Visibility=tint.Visibility=emphasized?Visibility.Visible:Visibility.Collapsed;
        text.FontWeight = emphasized ? FontWeights.SemiBold : FontWeights.Normal;
        text.Margin = emphasized ? new Thickness(0, 6, 10, 7) : new Thickness(0);
        Margin = new Thickness(0, emphasized ? 6 : 3, 0, 0);
        Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(text, IsError ? "Error" : warn?"Warning":"");
    }
}

// Reusable bounded buffers; no capture ownership.
internal sealed class NativeRecordingCameraPreview(Func<byte[]?, int[]?, CaptureEngine.CameraPreview> read,
    bool explicitSession = false, Func<CameraCanvas>? selectedCanvas = null)
{
    private byte[]? pixels;
    private int[]? info;
    private WriteableBitmap? bitmap;
    internal Image Image { get; } = new() { Height = 180, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed, ClipToBounds = true };
    internal string Description { get; private set; } = "";
    internal CameraStatus LastStatus { get; private set; } = CameraStatus.Off;
    internal CaptureEngine.CameraPreview Frame { get; private set; }
    internal bool AwaitingRecording { get; private set; }
    private CameraOptions? requestedOptions;
    private long lastFresh;
    internal bool Requested=>requestedOptions!=null;
    internal const long WaitLimitMs=5000;
    internal void BeginRequest(CameraOptions options,long now)
    {
        StopRequest();
        if(explicitSession ? options.CanPreview : options.PreferenceStatus==CameraStatus.Waiting){requestedOptions=options;lastFresh=now;}
    }
    internal void StopRequest(){requestedOptions=null;Clear();}
    // Waiting includes nonblocking native lock contention and a not-yet-fresh frame.
    // Never keep old pixels, but do not drop an explicit request on one busy read.
    internal bool PollRequested(Func<bool> admitted,CameraOptions options,long now)
    {
        if(requestedOptions==null || (explicitSession ? !requestedOptions.SameConsent(options) : requestedOptions!=options)||!admitted()){LastStatus=CameraStatus.Off;StopRequest();return false;}
        try
        {
            bool live=Poll(admitted,options);
            if(live){lastFresh=now;return true;}
            if(LastStatus!=CameraStatus.Waiting||now<lastFresh||now-lastFresh>=WaitLimitMs)StopRequest();
            return false;
        }
        catch{StopRequest();throw;}
    }
    internal bool Poll(Func<bool> admitted, CameraOptions options)
    {
        if (!admitted() || (explicitSession ? !options.CanPreview : options.PreferenceStatus != CameraStatus.Waiting)) { LastStatus = CameraStatus.Off; Clear(); return false; }
        pixels ??= new byte[CaptureEngine.CameraPreviewCapacity];
        info ??= new int[4];
        CaptureEngine.CameraPreview frame;
        try { frame = read(pixels, info); }
        catch { LastStatus = CameraStatus.Unavailable; Clear(); throw; }
        if (frame.SettingsOnly && selectedCanvas != null)
        {
            var canvas = selectedCanvas();
            frame = frame with { CanvasWidth = canvas.Width, CanvasHeight = canvas.Height };
        }
        LastStatus = admitted() ? frame.Status : CameraStatus.Off;
        AwaitingRecording = LastStatus == CameraStatus.Waiting && frame.AwaitingRecording;
        if (LastStatus != CameraStatus.Live || frame.Width is <= 0 or > 320 ||
            frame.Height is <= 0 or > 320 || frame.CanvasWidth <= 0 || frame.CanvasHeight <= 0)
        {
            if (LastStatus == CameraStatus.Live) LastStatus = CameraStatus.Unavailable;
            Clear();
            return false;
        }
        if (bitmap == null || bitmap.PixelWidth != frame.Width || bitmap.PixelHeight != frame.Height)
        {
            Image.Source = null;
            bitmap = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr32, null);
            Image.Source = bitmap;
        }
        bitmap.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), pixels, frame.Width * 4, 0);
        // Match the old QuickClip PiP guide: raw camera pixels are fit/cropped
        // inside the actual graph canvas-relative overlay aspect.
        double aspect = (double)frame.CanvasWidth * options.Width / (frame.CanvasHeight * options.Height);
        if (!double.IsFinite(aspect) || aspect <= 0) { LastStatus = CameraStatus.Unavailable; Clear(); return false; }
        double width = Math.Min(360, 180 * aspect);
        double height = width / aspect;
        if (Image.Width != width) Image.Width = width;
        if (Image.Height != height) Image.Height = height;
        Image.Stretch = options.Crop ? Stretch.UniformToFill : Stretch.Uniform;
        Image.RenderTransformOrigin = new Point(.5, .5);
        if (Image.RenderTransform is not ScaleTransform transform || transform.ScaleX != (options.Mirror ? -1 : 1))
            Image.RenderTransform = new ScaleTransform(options.Mirror ? -1 : 1, 1);
        Image.Visibility = Visibility.Visible;
        Frame = frame;
        Description = frame.SettingsOnly ? $"Live camera {frame.FormatWidth} x {frame.FormatHeight} (preview only)" : frame.FormatWidth > 0 && frame.FormatHeight > 0
            ? $"Camera {frame.FormatWidth} × {frame.FormatHeight} · recording {frame.CanvasWidth} × {frame.CanvasHeight}"
            : $"Live PiP · recording {frame.CanvasWidth} × {frame.CanvasHeight}";
        return true;
    }
    internal void Clear()
    {
        Frame = default;
        Image.Source = null;
        bitmap = null;
        if (pixels != null) Array.Clear(pixels);
        if (info != null) Array.Clear(info);
        // Reuse zeroed bounded scratch only during an explicitly requested wait.
        if(!Requested){pixels = null;info = null;}
        Image.Visibility = Visibility.Collapsed;
        Description = "";
    }
}
