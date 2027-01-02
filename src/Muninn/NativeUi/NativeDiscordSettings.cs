using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Muninn.Recording;
using Muninn.Recording.Companion;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;

namespace Muninn.NativeUi;

/// <summary>One native in-window Discord settings surface for Games and Recording.
/// No capture, probe or private asset read on construction.</summary>
internal static class NativeDiscordSettings
{
    internal static Task<bool?> OpenAsync(NativeWindow owner, FrameworkElement anchor) =>
        owner.ShowInWindowOverlayAsync("Discord clips", 760, overlay =>
        {
            bool live = NativeWindow.LiveRecorderAllowed;
            var done = Action("Done", "DiscordSettingsDone");
            var content = Create(AppSettings.Current,
                live ? (expected, requested) => NativeWindow.LiveRecorderAllowed
                    ? App.Host!.RequestDiscordConfigurationAsync(expected, requested) : Task.FromResult(false) : null,
                live ? requested => NativeWindow.LiveRecorderAllowed
                    ? App.Host!.RequestManualDiscordAsync(requested) : Task.FromResult(false) : null,
                live ? () => NativeWindow.LiveRecorderAllowed
                    ? (Recorder.Instance.DiscordStatus, Recorder.Instance.ManualDiscordRequested)
                    : ("Recorder unavailable", false) : null,
                live ? () =>
                {
                    if (!NativeWindow.LiveRecorderAllowed) return null;
                    var dialog = new Microsoft.Win32.OpenFileDialog
                    {
                        Title = "Choose a Discord placeholder image",
                        Filter = "Placeholder images|*.png;*.jpg;*.jpeg;*.webp",
                        CheckFileExists = true, Multiselect = false, RestoreDirectory = true
                    };
                    return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
                } : null,
                live ? path => NativeWindow.LiveRecorderAllowed ? DiscordPlaceholderImage.TryLoad(path) : null : null,
                Environment.OSVersion.Version.Build, busy => { overlay.Busy = busy; done.IsEnabled = !busy; }, overlay, done,
                live ? App.Host!.RequestDiscordBorderPermissionAsync : null);
            done.HorizontalAlignment = HorizontalAlignment.Right;
            done.Click += (_, _) => overlay.RequestDismiss(false);

            overlay.InitialFocus = done;

            return content;
        }, returnFocus: anchor);

    internal static string DescribeCaptureBorder(bool show, CaptureEngine.DiscordBorderPermission? permission) =>
        show ? "Muninn will ask Windows to show the capture border." : permission switch
        {
            CaptureEngine.DiscordBorderPermission.Granted => "Windows allows Muninn to hide its capture border. Another app recording the same window can still show a border.",
            CaptureEngine.DiscordBorderPermission.ConsentRequired => "Allow hiding the capture border in the Windows prompt.",
            CaptureEngine.DiscordBorderPermission.Denied => "Windows permission was denied. The capture border stays visible.",
            CaptureEngine.DiscordBorderPermission.PackageRequired => "Windows requires a packaged app with capture border permission. This build keeps the border visible.",
            CaptureEngine.DiscordBorderPermission.SystemDenied => "Windows did not grant permission to hide the capture border.",
            CaptureEngine.DiscordBorderPermission.Unsupported => "Hiding the capture border is unavailable on this Windows version or build.",
            _ => "Windows may show the capture border until permission is verified."
        };

    internal static StackPanel Create(AppSettings settings,
        Func<DiscordConfiguration, DiscordConfiguration, Task<bool>>? commit,
        Func<bool, Task<bool>>? manual,
        Func<(string Status, bool Manual)>? readStatus,
        Func<string?>? chooseImage,
        Func<string?, BitmapSource?>? decodeImage,
        int windowsBuild, Action<bool>? busyChanged = null, NativeOverlaySession? overlay = null, Button? done = null,
        Func<bool, Task<CaptureEngine.DiscordBorderPermission>>? borderPermission = null)
    {
        bool supportsBorderConsent = CaptureSourcePolicy.DiscordBorderControlsAvailable && CaptureSourcePolicy.SupportsWgcBorderConsent(windowsBuild);
        var root = new StackPanel();
        AutomationProperties.SetAutomationId(root, "DiscordSettingsContent");
        var heading=Word("Discord clips", "Fg1", 20, true);
        if(overlay==null)root.Children.Add(heading);else overlay.FixedHeader=heading;
        root.Children.Add(Word("Record the Discord windows you pick. Games and the desktop come first.", "Fg2", 13));
        root.Children.Add(Word(InterfaceText.Get("discord.privacy"), "Fg3"));
        if (commit == null) root.Children.Add(Word("Protected preview: synthetic composition only. No preferences, devices, images or recording are changed.", "Warn"));

        var policy = Section(root, "Capture");
        string[] editions = ["Discord", "DiscordPTB", "DiscordCanary"];
        DiscordCaptureMode[] modes = [DiscordCaptureMode.DuringCalls, DiscordCaptureMode.WhileOpen, DiscordCaptureMode.Manual, DiscordCaptureMode.Disabled];
        var enabled = Switch(policy, "Record Discord windows", "DiscordCaptureEnabled");
        var mode = Choice(policy, "When to capture", "DiscordCaptureMode", ["During verified voice/video calls", "While open", "Manual (Start/Stop below)", "Disabled"]);
        var edition = Choice(policy, "Discord edition", "DiscordEdition", ["Stable", "PTB", "Canary"], "One installation is recorded at a time.");
        var status = Word("", "Fg2");
        AutomationProperties.SetAutomationId(status, "DiscordStatus");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var manualButton = Action("Start Discord capture", "ManualDiscordCapture");
        manualButton.Margin = new Thickness(12, 0, 0, 0);
        status.VerticalAlignment = VerticalAlignment.Center;
        var manualLine = new DockPanel();
        DockPanel.SetDock(manualButton, Dock.Right);
        manualLine.Children.Add(manualButton);
        var manualHelp = Help("DiscordCaptureStatus", "About manual capture", InterfaceText.Get("discord.manual.help"));
        DockPanel.SetDock(manualHelp, Dock.Right);
        manualLine.Children.Add(manualHelp);
        manualLine.Children.Add(status);
        Line(policy, manualLine);

        var appearance = Section(root, "Appearance");
        var mirror = Switch(appearance, "Mirror Discord windows", "DiscordCloakedMirror", InterfaceText.Get("discord.composition.help"));

        var border = new StackPanel();
        var borderRow = Line(appearance, border);
        borderRow.Padding = new Thickness(0);
        var showCaptureBorder = Switch(border, "Show capture border", "DiscordShowCaptureBorder");
        var allowBorderless = Action("Allow hiding capture border", "DiscordAllowHiddenCaptureBorder");
        var windowsSettings = Action("Open Windows settings", "DiscordBorderWindowsSettings");
        var borderStatus = Word("", "Fg3");
        AutomationProperties.SetLiveSetting(borderStatus, AutomationLiveSetting.Polite);
        var borderDetail = new StackPanel { Margin = new Thickness(16, 0, 16, 10) };
        borderDetail.Children.Add(borderStatus);
        var borderButtons = new WrapPanel();
        borderButtons.Children.Add(allowBorderless);
        borderButtons.Children.Add(windowsSettings);
        borderDetail.Children.Add(borderButtons);
        border.Children.Add(borderDetail);
        if (!supportsBorderConsent)
        {
            borderRow.Visibility = Visibility.Collapsed;
            borderRow.IsEnabled = false;
        }
        CaptureEngine.DiscordBorderPermission? permission = null;
        bool checkingBorder = false;

        var layout = Section(root, "Windows and layout");
        var main = Switch(layout, "Capture main window", "DiscordIncludeMainWindow");
        var popouts = Switch(layout, "Capture pop-outs", "DiscordIncludePopouts", InterfaceText.Get("discord.popouts.help"));
        var aspect = Choice(layout, "Widest canvas", "DiscordMaxLayoutAspectRatio", ["16:9", "Up to 21:9"]);
        var widthLabel = Word("", "AccentFg", 14, true);
        widthLabel.MinWidth = 44;
        widthLabel.TextAlignment = TextAlignment.Right;
        widthLabel.VerticalAlignment = VerticalAlignment.Center;
        var width = new Slider { Minimum = AppSettings.DiscordMainWidthMinimum, Maximum = AppSettings.DiscordMainWidthMaximum, TickFrequency = 1,
            IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Width = 220, VerticalAlignment = VerticalAlignment.Center };
        width.SetResourceReference(FrameworkElement.StyleProperty, "EdScrub");
        Auto(width, "DiscordMainWindowWidthPercent", "Main Discord window width percent");
        var widthControls = new StackPanel { Orientation = Orientation.Horizontal };
        widthControls.Children.Add(width);
        widthControls.Children.Add(widthLabel);
        Setting(layout, "Main window width", widthControls);
        var scenario = Choice(layout, "Preview", "DiscordLayoutScenario", ["Main window only", "Main + one pop-out", "Main + three pop-outs", "Four pop-outs, main minimized", "Main minimized, no pop-outs"], "A made-up layout. No Discord window or live frames are shown.");
        scenario.SelectedIndex = 1;
        var previewAspect = new Slider { Minimum = 16d / 9, Maximum = 2560d / 1080, Value = 2560d / 1080, IsMoveToPointEnabled = true,
            Margin = new Thickness(0, 0, 0, 6) };
        previewAspect.SetResourceReference(FrameworkElement.StyleProperty, "EdScrub");
        Auto(previewAspect, "DiscordPreviewMainAspect", "Preview main window aspect ratio");
        var previewArea = new StackPanel();
        previewArea.Children.Add(previewAspect);
        var canvas = new Canvas { Background = Brushes.Black, Width = 1920, Height = 1080, ClipToBounds = true };
        AutomationProperties.SetAutomationId(canvas, "DiscordLayoutCanvas");
        var divider = new Thumb { Width = 56, Focusable = false, Cursor = System.Windows.Input.Cursors.SizeWE, Background = Brushes.LightSteelBlue };
        Auto(divider, "DiscordPreviewDivider", "Drag main window width");
        var thumbTemplate = new ControlTemplate(typeof(Thumb));
        var hitArea = new FrameworkElementFactory(typeof(Border));
        hitArea.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var line = new FrameworkElementFactory(typeof(Border));
        line.SetValue(Border.WidthProperty, 16d);
        line.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        line.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(144,150,255)));
        line.SetValue(Border.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        hitArea.AppendChild(line);
        thumbTemplate.VisualTree = hitArea;
        divider.Template = thumbTemplate;
        var viewbox = new Viewbox { Child = canvas, MaxHeight = 170, Stretch = Stretch.Uniform };
        previewArea.Children.Add(viewbox);
        var dimensions = Word("", "Fg3");
        dimensions.HorizontalAlignment = HorizontalAlignment.Center;
        Auto(dimensions, "DiscordCanvasPreviewSize", "Preview canvas dimensions");
        previewArea.Children.Add(dimensions);
        Line(layout, previewArea);

        var placeholder = Section(root, "When no windows are open");
        var placeholderMode = Choice(placeholder, "Placeholder", "DiscordPlaceholderMode", ["Discord is Minimized", "Custom image"]);
        var imageActions = new WrapPanel();
        var browse = Action("Choose image…", "DiscordChooseImage");
        var show = Action("Preview selected image", "DiscordPreviewImage");
        var remove = Action("Remove image", "DiscordRemoveImage");
        foreach (var button in new[] { browse, show, remove }) imageActions.Children.Add(button);
        var imageDetail = new StackPanel();
        imageDetail.Children.Add(imageActions);
        var imageStatus = Word("", "Fg2");
        Auto(imageStatus, "DiscordPlaceholderImageStatus", "Placeholder image status");
        imageDetail.Children.Add(imageStatus);
        var image = new Image { MaxHeight = 112, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
        var graphic = new Border { Background = new SolidColorBrush(Color.FromRgb(27,29,47)), CornerRadius = new CornerRadius(8), Padding = new Thickness(16),
            Child = new TextBlock { Text = DiscordCompositionOptions.PlaceholderTitle, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center } };
        var preview = new Grid { Background = Brushes.Black, MinHeight = 88 };
        preview.Children.Add(graphic); preview.Children.Add(image);
        imageDetail.Children.Add(preview);
        imageDetail.Children.Add(Word("PNG, JPEG or WebP, up to 8 MiB and 4096 × 4096 pixels. A missing image uses the default.", "Fg3"));
        var imageRow = Line(placeholder, imageDetail);

        var feedback = Word("", "Fg2");
        Auto(feedback, "DiscordConfigurationStatus", "Discord settings result");
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);

        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var discard = Action("Discard changes", "DiscordDiscardConfiguration");
        var apply = Action("Apply settings", "ApplyDiscordPolicy");
        apply.SetResourceReference(Control.StyleProperty, "PrimaryButton");
        actions.Children.Add(discard); actions.Children.Add(apply);
        if(done!=null)actions.Children.Add(done);
        var footer=new StackPanel();
        footer.Children.Add(feedback);
        footer.Children.Add(Word(InterfaceText.Get("discord.apply.help"), "Fg3"));
        footer.Children.Add(actions);
        if(overlay==null)root.Children.Add(footer);else overlay.FixedActions=footer;

        DiscordConfiguration baseline = DiscordConfiguration.FromSettings(settings);
        string imagePath = baseline.Composition.DiscordPlaceholderImagePath;
        bool updating = false, busy = false;
        DiscordConfiguration Draft() => new(enabled.IsChecked == true,
            mode.SelectedIndex >= 0 ? modes[mode.SelectedIndex] : baseline.Mode,
            edition.SelectedIndex >= 0 ? editions[edition.SelectedIndex] : "",
            mirror.IsChecked == true,
            new(main.IsChecked == true, popouts.IsChecked == true, (int)Math.Round(width.Value),
                aspect.SelectedIndex == 0 ? AppSettings.DiscordStandardLayoutAspectRatio : AppSettings.DiscordDefaultLayoutAspectRatio,
                placeholderMode.SelectedIndex == 1 ? AppSettings.DiscordImagePlaceholder : AppSettings.DiscordMessagePlaceholder, imagePath)) { ShowCaptureBorder = showCaptureBorder.IsChecked == true };

        void RefreshStatus()
        {
            var state = readStatus?.Invoke() ?? ("Protected preview — no live status", false);
            status.Text = state.Status;
            manualButton.Content = state.Manual ? "Stop Discord capture" : "Start Discord capture";
            var saved = DiscordConfiguration.FromSettings(settings);
            manualButton.IsEnabled = !busy && manual != null && Draft() == saved &&
                (state.Manual || Recorder.CanRequestManualDiscord(settings));
            manualButton.Visibility = saved.Mode == DiscordCaptureMode.Manual || state.Manual || mode.SelectedIndex==2 ? Visibility.Visible : Visibility.Collapsed;
        }

        void Draw()
        {
            var draft = Draft().Composition;
            widthLabel.Text = $"{draft.MainWidth}%";
            bool hasMain = draft.DiscordIncludeMainWindow && scenario.SelectedIndex < 3;
            int count = draft.DiscordIncludePopouts ? scenario.SelectedIndex switch { 1 => 1, 2 => 3, 3 => 4, _ => 0 } : 0;
            bool vary = hasMain && count == 0 && draft.AllowWide;
            previewAspect.Visibility = vary ? Visibility.Visible : Visibility.Collapsed;
            const int h = 1080;
            int w = draft.AllowWide && hasMain
                ? count > 0 ? 2560 : (int)Math.Round(h * previewAspect.Value / 8) * 8 : 1920;
            canvas.Width = w;
            canvas.Children.Clear();
            int mask = (hasMain ? 1 : 0) | (((1 << count) - 1) << 1);
            if (mask == 0)
            {
                var fallback = new Grid { Width = w, Height = h, Background = new SolidColorBrush(Color.FromRgb(27,29,47)) };
                bool custom = placeholderMode.SelectedIndex == 1;
                bool loaded = custom && image.Source is BitmapSource && image.Visibility == Visibility.Visible;
                Auto(fallback, "DiscordPreviewPlaceholder", loaded ? "Selected placeholder image" : DiscordCompositionOptions.PlaceholderTitle);
                if (loaded)
                {
                    var picture = new Image { Source = image.Source, Stretch = Stretch.Uniform };
                    Auto(picture, "DiscordPreviewPlaceholderImage", "Explicitly loaded placeholder image");
                    fallback.Children.Add(picture);
                }
                else fallback.Children.Add(new TextBlock { Text = DiscordCompositionOptions.PlaceholderTitle,
                    Foreground = Brushes.White, FontSize = 72, HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center });
                canvas.Children.Add(fallback);
                dimensions.Text = $"{w} x {h} - synthetic placeholder" +
                    (custom && !loaded && imagePath.Length != 0 ? " (default example; select Preview selected image)" : "");
                return;
            }
            var tiles = new CaptureEngine.DiscordTile[DiscordGroupPolicy.MaxWindows];
            int result;
            try { result = CaptureEngine.PlanDiscordPreview(w, h, draft.AllowWide, draft.MainWidth, hasMain ? 0 : -1, mask, tiles); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                dimensions.Text = UiText.Get("discord.preview.engine.unavailable");
                return;
            }
            for (int i = 0; i < tiles.Length; i++)
            {
                if ((result & (1 << i)) == 0) continue;
                var tile = tiles[i];
                double tw = tile.Right - tile.Left, th = tile.Bottom - tile.Top;
                double ratio = i == 0 && vary ? previewAspect.Value : 16d / 9;
                double fitW = Math.Min(tw, th * ratio), fitH = fitW / ratio;
                var box = new Border { Width = fitW, Height = fitH, BorderThickness = new Thickness(7), BorderBrush = Brushes.Black,
                    Background = new SolidColorBrush(i == 0 ? Color.FromRgb(43,48,89) : Color.FromRgb(64,69,130)),
                    Child = new TextBlock { Text = i == 0 ? "Main window" : $"Pop-out {i}", Foreground = Brushes.White,
                        FontSize = i == 0 ? 68 : 56, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
                Auto(box, $"DiscordPreviewTile:{i}", i == 0 ? "Main window" : $"Pop-out {i}");
                Canvas.SetLeft(box, tile.Left + (tw - fitW) / 2);
                Canvas.SetTop(box, tile.Top + (th - fitH) / 2);
                canvas.Children.Add(box);
            }
            // Keep the actual native divider geometry, but defer rebuilding during its drag.
            if (hasMain && count > 0 && (result & 1) != 0)
            {
                Canvas.SetLeft(divider, tiles[0].Right - divider.Width / 2);
                Canvas.SetTop(divider, tiles[0].Top); divider.Height = tiles[0].Bottom - tiles[0].Top;
                divider.IsEnabled = width.IsEnabled; canvas.Children.Add(divider);
            }
            dimensions.Text = mask == 0 ? "No selected windows — placeholder" : result == 0 ? "Native layout preview unavailable" : $"{w} × {h}";
        }

        void RefreshActions()
        {
            var draft = Draft();
            bool editing = !busy && commit != null;
            if(done!=null)
            {
                var label=draft==baseline?"Done":"Cancel";
                done.Content=label;AutomationProperties.SetName(done,label);
            }
            foreach (var control in new Control[] { enabled, edition, mode, main, popouts, aspect, width, placeholderMode, mirror, showCaptureBorder })
                control.IsEnabled = editing;
            bool custom = placeholderMode.SelectedIndex == 1;
            imageActions.Visibility = imageRow.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
            browse.IsEnabled = editing && custom && chooseImage != null && decodeImage != null;
            show.IsEnabled = !busy && custom && decodeImage != null && imagePath.Length != 0;
            remove.IsEnabled = editing && custom && imagePath.Length != 0;
            apply.IsEnabled = editing && draft != baseline;
            discard.IsEnabled = editing && draft != baseline;
            allowBorderless.IsEnabled = editing && !checkingBorder && !draft.ShowCaptureBorder && borderPermission != null &&
                permission is CaptureEngine.DiscordBorderPermission.ConsentRequired or CaptureEngine.DiscordBorderPermission.Denied;
            allowBorderless.Visibility = allowBorderless.IsEnabled || checkingBorder && !draft.ShowCaptureBorder
                ? Visibility.Visible : Visibility.Collapsed;
            windowsSettings.Visibility = editing && !draft.ShowCaptureBorder &&
                windowsBuild >= 22000 && permission == CaptureEngine.DiscordBorderPermission.Denied
                    ? Visibility.Visible : Visibility.Collapsed;
            borderStatus.Text = DescribeCaptureBorder(draft.ShowCaptureBorder, permission);
            divider.IsEnabled = editing; RefreshStatus();
        }

        void SetImage(BitmapSource? source, string description)
        {
            image.Source = source;
            image.Visibility = source != null && placeholderMode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            graphic.Visibility = image.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            imageStatus.Text = description; if (!updating) Draw();
        }

        void LoadSaved()
        {
            updating = true;
            baseline = DiscordConfiguration.FromSettings(settings);
            var c = baseline.Composition;
            enabled.IsChecked = baseline.Enabled;
            edition.SelectedIndex = Array.IndexOf(editions, baseline.Edition);
            mode.SelectedIndex = Array.IndexOf(modes, baseline.Mode);
            mirror.IsChecked = baseline.CloakedMirror;
            showCaptureBorder.IsChecked = baseline.ShowCaptureBorder;
            main.IsChecked = c.DiscordIncludeMainWindow;
            popouts.IsChecked = c.DiscordIncludePopouts;
            aspect.SelectedIndex = c.AllowWide ? 1 : 0;
            width.Value = c.MainWidth;
            placeholderMode.SelectedIndex = c.DiscordPlaceholderMode == AppSettings.DiscordImagePlaceholder ? 1 : 0;
            imagePath = c.DiscordPlaceholderImagePath;
            SetImage(null, imagePath.Length == 0 ? "No image selected." : "Saved image retained. Select Preview selected image to load it.");
            updating = false;
            Draw(); RefreshActions();
        }

        void Change()
        {
            if (updating) return;
            if (placeholderMode.SelectedIndex != 1) SetImage(null, imageStatus.Text);
            Draw(); RefreshActions();
        }
        mirror.Checked += (_, _) => Change();
        mirror.Unchecked += (_, _) => Change();
        async Task CheckBorderAsync(bool request)
        {
            if (!supportsBorderConsent || checkingBorder || borderPermission == null) return;
            checkingBorder = true;
            if (request) busyChanged?.Invoke(true);
            RefreshActions();
            try { permission = await borderPermission(request); }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Capture, "Discord capture border permission check failed", ex);
                permission = CaptureEngine.DiscordBorderPermission.SystemDenied;
            }
            finally
            {
                checkingBorder = false;
                if (request) busyChanged?.Invoke(false);
                RefreshActions();
            }
        }
        root.Loaded += async (_, _) => await CheckBorderAsync(false);
        allowBorderless.Click += async (_, _) => await CheckBorderAsync(true);
        windowsSettings.Click += (_, _) =>
        {
            try
            {
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "ms-settings:privacy-graphicscapturewithoutborder") { UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                borderStatus.Text = "Could not open Windows settings. The capture border stays visible.";
            }
        };
        foreach (var toggle in new[] { enabled, main, popouts, showCaptureBorder })
        { toggle.Checked += (_, _) => Change(); toggle.Unchecked += (_, _) => Change(); }
        foreach (var combo in new[] { edition, mode, aspect, placeholderMode, scenario }) combo.SelectionChanged += (_, _) => Change();
        width.ValueChanged += (_, _) => Change();
        previewAspect.ValueChanged += (_, _) => Change();
        double draggedWidth = 0;
        divider.DragStarted += (_, _) => draggedWidth = width.Value;
        divider.DragDelta += (_, e) =>
        {
            if (!width.IsEnabled || canvas.Width <= 0) return;
            draggedWidth = Math.Clamp(draggedWidth + 100 * e.HorizontalChange / canvas.Width, width.Minimum, width.Maximum);
            Canvas.SetLeft(divider, canvas.Width * draggedWidth / 100 - divider.Width / 2);
        };
        divider.DragCompleted += (_, e) =>
        {
            if (!width.IsEnabled) return;
            if (!e.Canceled) width.Value = Math.Round(draggedWidth);
            Draw();
        };
        discard.Click += (_, _) => { if (discard.IsEnabled) { LoadSaved(); feedback.Text = "Unapplied changes discarded."; } };
        browse.Click += (_, _) =>
        {
            if (!browse.IsEnabled) return;
            var expected = Draft();
            var path = chooseImage?.Invoke();
            if (path == null) return;
            if (Draft() != expected || !browse.IsEnabled)
            { feedback.Text = "Settings changed while choosing the image. Choose again."; return; }
            var decoded = decodeImage?.Invoke(path);
            var local = DiscordPlaceholderImage.LocalImagePath(path);
            if (decoded == null || local == null) { feedback.Text = "Could not load this local image; previous selection retained."; return; }
            imagePath = local; SetImage(decoded, System.IO.Path.GetFileName(local)); RefreshActions();
        };
        show.Click += (_, _) =>
        {
            if (!show.IsEnabled) return;
            var decoded = decodeImage?.Invoke(imagePath);
            SetImage(decoded, decoded == null ? "Image unavailable. Default graphic will be used." : System.IO.Path.GetFileName(imagePath));
        };
        remove.Click += (_, _) => { if (remove.IsEnabled) { imagePath = ""; SetImage(null, "No image selected."); RefreshActions(); } };
        apply.Click += async (_, _) =>
        {
            if (!apply.IsEnabled || commit == null) return;
            var requested = Draft();
            if (requested.Enabled && !ActivityProbe.IsSupportedEdition(requested.Edition))
            { feedback.Text = "Select one supported Discord edition before enabling."; return; }
            busy = true; busyChanged?.Invoke(true); RefreshActions();
            bool accepted = false;
            try { accepted = await commit(baseline, requested); }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Settings, "Discord configuration rejected", ex); }
            finally
            {
                busy = false; busyChanged?.Invoke(false); LoadSaved();
                feedback.Text = accepted ? "Discord settings saved." : "Could not confirm change. Showing current saved settings.";
            }
        };
        manualButton.Click += async (_, _) =>
        {
            if (!manualButton.IsEnabled || manual == null || readStatus == null) return;
            bool request = !readStatus().Manual;
            busy = true; busyChanged?.Invoke(true); RefreshActions();
            bool accepted = false;
            try { accepted = await manual(request); }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Settings, "Manual Discord request rejected", ex); }
            finally
            {
                busy = false; busyChanged?.Invoke(false); RefreshActions();
                feedback.Text = accepted ? "Manual request updated. See recording status." : "Manual request not confirmed.";
            }
        };
        if (readStatus != null)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) =>
            {
                if (busy) return;
                if (Draft() == baseline && DiscordConfiguration.FromSettings(settings) != baseline)
                { LoadSaved(); feedback.Text = "Settings changed elsewhere; saved values refreshed."; }
                else RefreshStatus();
            };
            root.Loaded += (_, _) => { RefreshStatus(); timer.Start(); };
            root.Unloaded += (_, _) => timer.Stop();
        }
        if(overlay!=null)overlay.AllowOutsideDismiss=()=>!busy&&Draft()==baseline;
        LoadSaved();
        return root;
    }

    private static void Auto(DependencyObject item, string id, string name)
    { AutomationProperties.SetAutomationId(item, id); AutomationProperties.SetName(item, name); }
    private static TextBlock Word(string value, string brush, double size = 12, bool bold = false)
    {
        var t = new TextBlock { Text = value, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3) };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }
    // A captioned card of rows, matching the Settings pages.
    private static StackPanel Section(StackPanel root, string caption)
    {
        var heading = Word(caption, "Fg2", 12, true);
        heading.Margin = new Thickness(2, 14, 0, 6);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level3);
        root.Children.Add(heading);
        var rows = new StackPanel();
        var card = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Child = rows };
        card.SetResourceReference(Border.BackgroundProperty, "Raised");
        card.SetResourceReference(Border.BorderBrushProperty, "Line");
        root.Children.Add(card);
        return rows;
    }
    private static Border Line(StackPanel rows, UIElement content)
    {
        var line = new Border { Child = content, Padding = new Thickness(16, 10, 16, 10),
            BorderThickness = new Thickness(0, rows.Children.Count == 0 ? 0 : 1, 0, 0) };
        line.SetResourceReference(Border.BorderBrushProperty, "Line");
        rows.Children.Add(line);
        return line;
    }
    private static NativeSettingsInfoButton Help(string id, string name, string text) => new("SettingHelp:discord:" + id, name, text);
    private static void Setting(StackPanel rows, string name, FrameworkElement control, string? help = null, string? id = null)
    {
        var line = new DockPanel { MinHeight = 32 };
        DockPanel.SetDock(control, Dock.Right);
        control.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(control);
        var title = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        title.Children.Add(Word(name, "Fg1", 13, true));
        if (help != null) title.Children.Add(Help(id ?? name, "About " + name, help));
        line.Children.Add(title);
        Line(rows, line);
    }
    private static ToggleButton Switch(StackPanel rows, string name, string id, string? help = null)
    {
        var toggle = new ToggleButton { Width = 36, Height = 20 };
        toggle.SetResourceReference(Control.StyleProperty, "MuninnSettingsSwitch");
        Auto(toggle, id, name);
        Setting(rows, name, toggle, help, id);
        return toggle;
    }
    private static ComboBox Choice(StackPanel rows, string name, string id, string[] values, string? help = null)
    {
        var combo = new ComboBox { ItemsSource = values, Width = 240 };
        Auto(combo, id, name);
        Setting(rows, name, combo, help, id);
        return combo;
    }
    private static Button Action(string label, string id)
    {
        var button = new Button { Content = label, MinHeight = 30, Margin = new Thickness(0, 4, 8, 4), Padding = new Thickness(10, 4, 10, 4) };
        button.SetResourceReference(Control.StyleProperty, "StandardButton"); Auto(button, id, label); return button;
    }
}
