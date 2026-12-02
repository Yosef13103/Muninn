using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using QuickClip.Recording;

namespace QuickClip.Shell;

/// <summary>One reusable no-activate overlay. It is hidden between save events.</summary>
internal sealed class ClipNotificationOverlay : IDisposable
{
    internal const string RecordingGlyphGeometry = "M2,3 H14 V12 H2 Z M5,14 H11 M8,12 V14 M9.5,7.5 A1.5,1.5 0 1 1 6.5,7.5 A1.5,1.5 0 1 1 9.5,7.5";
    internal const string CameraGlyphGeometry = "M8,2 A4,4 0 1 1 8,10 A4,4 0 1 1 8,2 M9,6 A1,1 0 1 1 7,6 A1,1 0 1 1 9,6 M6,10 V13 H10 V10 M4,14 H12";
    internal const string MicrophoneGlyphGeometry = "M6,3 A2,2 0 0 1 10,3 V8 A2,2 0 0 1 6,8 Z M4,7 V8 A4,4 0 0 0 12,8 V7 M8,12 V14 M5.5,14 H10.5";
    private const double RippleReserve = 14;
    private Window? _window;
    private Grid? _surface;
    private Grid? _stage;
    private NotificationBanner? _banner;
    private Border? _ring;
    private Border? _card;
    private string? _imagePath;
    private ClipOverlayImage.Asset? _image;
    private Image? _imageView;
    private DispatcherTimer? _frameTimer;
    private int _frame;
    private System.Diagnostics.Stopwatch? _imageClock;
    private TimeSpan[] _frameEnds = [];
    private TimeSpan _imageCycle;
    private int _showRevision;
    private Task<ClipOverlayImage.Asset?>? _imageLoad;
    private bool _disposed;
    private DispatcherTimer? _timer;
    private DispatcherTimer? _indicatorZOrderTimer;
    private IntPtr _handle;
    private (string Device, OverlayAnchor Anchor, Rect Bounds, Rect WorkArea, uint Dpi, bool HasMicrophone, string? SourceLabel, RecordingMode Mode)? _indicatorPlacement;
    private RecordingHudView? _hud;

    /// <summary>Displays the renderer may use. Tests substitute off-screen rectangles.</summary>
    internal Func<IReadOnlyList<Display>> DisplaySource { get; init; } = Displays;
    internal NotificationBanner? ShownBanner => _banner;
    internal RecordingHudView? ShownHud => _hud;
    internal string? IndicatorFailure { get; private set; }
    internal IntPtr WindowHandle => _handle;
    internal bool IsVisible => _window?.IsVisible == true;
    internal bool IsAnimatingImage => _frameTimer?.IsEnabled == true;

    internal async Task ShowAsync(ClipOverlayOptions options, string title, bool success, ClipNotificationDetails? details = null, string? error = null, ClipOverlayOptions? missingImageFallback = null,
        bool saved = false)
    {
        if (_disposed) return;
        Hide();
        int revision = _showRevision;
        options = options.Normalize();
        bool imageOnly = options.Style == OverlayStyle.ImageOnly || options.ImageOnly;
        // The renderer never loads custom media for a banner.
        if (!imageOnly) options = options with { ImagePath = null, ImageOnly = false, Style = options.Style == OverlayStyle.Detailed ? OverlayStyle.Detailed : OverlayStyle.Compact, Anchor = options.Anchor == OverlayAnchor.Center ? OverlayAnchor.BottomRight : options.Anchor };
        if (imageOnly && (!string.Equals(_imagePath, options.ImagePath, StringComparison.OrdinalIgnoreCase) || (_image == null && _imageLoad == null)))
        {
            _imagePath = options.ImagePath;
            _image = null;
            string? path = options.ImagePath;
            _imageLoad = ClipOverlayImage.LoadTightOverlayAsync(path);
        }
        if (imageOnly && _imageLoad != null)
        {
            var asset = await _imageLoad;
            if (revision != _showRevision || _disposed) return;
            _image = asset;
            _imageLoad = null;
            if (asset == null) _imagePath = null; // Retry an unavailable file on a later notification.
        }
        if (imageOnly && _image == null)
        {
            if (missingImageFallback == null) return;
            imageOnly = false;
            options = missingImageFallback.Banner();
        }
        if (saved && !imageOnly && options.HideSavedBannerFromCapture) return;
        var display = SelectDisplay(DisplaySource(), options.Display);
        if (display == null)
        {
            if (saved) Log.Event(DiagnosticCategory.General, "Saved overlay skipped: display unavailable");
            return;
        }
        if (saved)
        {
            if (imageOnly) Log.Event(DiagnosticCategory.General, "Saved overlay rendering image");
            else Log.Event(DiagnosticCategory.General, "Saved overlay rendering banner");
        }
        EnsureWindow();
        GetDpiForMonitor(display.Handle, 0, out uint monitorDpi, out _);
        double monitorScale = monitorDpi == 0 ? 1 : monitorDpi / 96d;
        _timer!.Stop();
        ResetStage();
        _card!.ClearValue(Border.BackgroundProperty);
        _card.ClearValue(Border.BorderBrushProperty);
        _card.Padding = new Thickness(0);
        _card.BorderThickness = new Thickness(0);
        _card.Child = null;
        _imageView = null;
        _banner = null;
        double width, height;
        double factor = options.Size / 72;
        SolidColorBrush accent = BannerStyle.For(BannerStyle.KindFor(title, success)).Colour;
        if (imageOnly)
        {
            _imageView = CreateOverlayImage(_image!.First, options);
            width = _imageView.Width;
            height = _imageView.Height;
            _card.Background = Brushes.Transparent;
            _card.Child = _imageView;
        }
        else
        {
            _banner = PopulateBanner(_card, options, title, success, details, error);
            _banner.Measure(new Size(Math.Max(120, (display.Bounds.Width - 8) / monitorScale), double.PositiveInfinity));
            width = Math.Ceiling(_banner.DesiredSize.Width);
            height = Math.Ceiling(_banner.DesiredSize.Height);
        }
        // Reserve actual transparent space for the expanding wave, rather than
        // scaling a hidden icon inside a clipped content column.
        // GIF/WebM playback still uses the usual frame animation below.
        bool animateWindow = MotionEnabled(SystemParameters.ClientAreaAnimation, options.Animation);
        bool ripple = animateWindow && options.Animation == OverlayAnimation.Ripple;
        double waveSpace = ripple ? RippleReserve : 0;
        _card.Margin = new Thickness(waveSpace);
        _ring!.Margin = new Thickness(waveSpace);
        _ring.CornerRadius = new CornerRadius(imageOnly ? 8 : 12 * factor);
        _ring.BorderBrush = accent;
        double contentWidth = width, contentHeight = height;
        width += 2 * waveSpace;
        height += 2 * waveSpace;
        _stage!.Width = width;
        _stage.Height = height;
        // Fit even oversized custom notification sizes on a small or high-DPI monitor.
        double fit = Math.Min(1, Math.Min((display.Bounds.Width - 8) / monitorScale / width,
            (display.Bounds.Height - 8) / monitorScale / height));
        if (fit > 0 && fit < 1)
        {
            _stage.LayoutTransform = new ScaleTransform(fit, fit);
            width *= fit;
            height *= fit;
        }
        else fit = 1;
        var prior = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try
        {
            GetDpiForMonitor(display.Handle, 0, out uint dpi, out _);
            double scale = dpi == 0 ? 1 : dpi / 96d;
            var pixels = new Size(Math.Round(width * scale), Math.Round(height * scale));
            // Images sit four physical pixels from the edge; banners sit two. The
            // ripple reserve stays inside the window so the wave cannot be cut off.
            Rect bounds = imageOnly ? display.Bounds : BannerBounds(display.Bounds, display.WorkArea ?? display.Bounds, options.Anchor, scale, pixels.Height);
            Point position = ClipOverlayOptions.Place(bounds, pixels, imageOnly ? 4 : 2, options.Anchor);
            var content = new Rect(Math.Round(position.X), Math.Round(position.Y), pixels.Width, pixels.Height);
            // Shadow and travel space surround that rectangle without moving it, and never
            // leave the chosen display.
            Thickness reserve = SurroundReserve(imageOnly, animateWindow, factor * fit);
            Rect frame = FrameWithin(display.Bounds, content, new Thickness(Math.Ceiling(reserve.Left * scale),
                Math.Ceiling(reserve.Top * scale), Math.Ceiling(reserve.Right * scale), Math.Ceiling(reserve.Bottom * scale)));
            _stage.Margin = new Thickness((content.Left - frame.Left) / scale, (content.Top - frame.Top) / scale,
                (frame.Right - content.Right) / scale, (frame.Bottom - content.Bottom) / scale);
            _window!.Width = frame.Width / scale;
            _window.Height = frame.Height / scale;
            int pixelWidth = (int)frame.Width, pixelHeight = (int)frame.Height;
            int x = (int)frame.X, y = (int)frame.Y;
            _stage.Opacity = animateWindow ? 0 : options.Opacity;
            _window.Show();
            SetWindowPos(_handle, new IntPtr(-1), x, y, pixelWidth, pixelHeight, 0x0210);
            if (saved) Log.Event(DiagnosticCategory.General, "Saved overlay show requested");
        }
        finally { if (prior != IntPtr.Zero) SetThreadDpiAwarenessContext(prior); }
        if (animateWindow)
        {
            // Centre has no edge to slide from; Normalize() already selected Grow for it.
            FeedbackMotion.Play(_stage, options.Animation, options.Anchor, options.Opacity, options.Seconds);
            if (ripple)
            {
                var duration = TimeSpan.FromSeconds(Math.Min(FeedbackMotion.RippleSeconds, options.Seconds * .8));
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var wave = new ScaleTransform(1, 1);
                _ring.RenderTransformOrigin = new Point(.5, .5);
                _ring.RenderTransform = wave;
                wave.BeginAnimation(ScaleTransform.ScaleXProperty,
                    new DoubleAnimation(1, 1 + 2 * FeedbackMotion.RippleSpread / contentWidth, duration) { EasingFunction = ease });
                wave.BeginAnimation(ScaleTransform.ScaleYProperty,
                    new DoubleAnimation(1, 1 + 2 * FeedbackMotion.RippleSpread / contentHeight, duration) { EasingFunction = ease });
                _ring.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(.85, 0, duration));
            }
        }
        _banner?.StartTimer(TimeSpan.FromSeconds(options.Seconds), SystemParameters.ClientAreaAnimation);
        if (imageOnly && SystemParameters.ClientAreaAnimation && _image?.Frames.Length > 1)
        {
            // GIF/WebM frame playback is independent of the banner entrance effect.
            // Absolute elapsed-time lookup prevents timer catch-up storms and drift on
            // every subsequent loop (especially 29 x 40 ms frames at 100% CPU).
            _frame = 0;
            _frameEnds = new TimeSpan[_image.Frames.Length];
            TimeSpan cumulative = TimeSpan.Zero;
            for (int i = 0; i < _image.Frames.Length; i++)
            {
                cumulative += _image.Frames[i].Delay;
                _frameEnds[i] = cumulative;
            }
            _imageCycle = cumulative;
            _imageClock = System.Diagnostics.Stopwatch.StartNew();
            _frameTimer!.Interval = SafeFrameInterval(_frameEnds[0]);
            _frameTimer.Start();
        }
        _timer.Interval = TimeSpan.FromSeconds(options.Seconds);
        _timer.Start();
    }

    // Shared with the in-page settings sample; no display or capture access here.
    internal static NotificationBanner PopulateBanner(Border card, ClipOverlayOptions options, string title,
        bool success, ClipNotificationDetails? details, string? error, BannerKind? kind = null)
    {
        var banner = new NotificationBanner(kind ?? BannerStyle.KindFor(title, success), options, title, details, error);
        double factor = options.Size / 72;
        banner.LayoutTransform = new ScaleTransform(factor, factor);
        card.Background = Brushes.Transparent;
        card.BorderThickness = new Thickness(0);
        card.Padding = new Thickness(0);
        card.Child = banner;
        return banner;
    }

    /// <summary>DIP of transparent space around the placed rectangle for the banner shadow and
    /// for entrance travel. <paramref name="factor"/> is the on-screen banner scale.</summary>
    internal static Thickness SurroundReserve(bool imageOnly, bool animated, double factor)
    {
        double travel = animated ? FeedbackMotion.MaximumTravel : 0;
        if (imageOnly) return new Thickness(travel);
        double side = Math.Max(travel, 24 * factor);
        return new Thickness(side, Math.Max(travel, 12 * factor), side, Math.Max(travel, 36 * factor));
    }

    /// <summary>The window rectangle: the placed content grown by its reserve, clipped to the
    /// display. The content rectangle itself never moves.</summary>
    internal static Rect FrameWithin(Rect display, Rect content, Thickness reserve)
    {
        double left = Math.Max(content.Left - reserve.Left, Math.Min(display.Left, content.Left));
        double top = Math.Max(content.Top - reserve.Top, Math.Min(display.Top, content.Top));
        double right = Math.Min(content.Right + reserve.Right, Math.Max(display.Right, content.Right));
        double bottom = Math.Min(content.Bottom + reserve.Bottom, Math.Max(display.Bottom, content.Bottom));
        return new Rect(left, top, right - left, bottom - top);
    }

    // The reused window returns to a neutral surface before a banner, image or HUD.
    private void ResetStage()
    {
        _stage!.BeginAnimation(UIElement.OpacityProperty, null);
        _stage.RenderTransform = null;
        _stage.LayoutTransform = Transform.Identity;
        _stage.Margin = new Thickness(0);
        _stage.Width = double.NaN;
        _stage.Height = double.NaN;
        _stage.Opacity = 1;
        _ring!.BeginAnimation(UIElement.OpacityProperty, null);
        _ring.RenderTransform = null;
        _ring.Margin = new Thickness(0);
        _ring.Opacity = 0;
    }

    private void EnsureWindow()
    {
        if (_window != null) return;
        _surface = new Grid { IsHitTestVisible = false };
        _stage = new Grid { HorizontalAlignment = System.Windows.HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _ring = new Border { BorderThickness = new Thickness(1.5), RenderTransformOrigin = new Point(.5, .5), Opacity = 0 };
        _card = new Border { CornerRadius = new CornerRadius(12) };
        _stage.Children.Add(_ring);
        _stage.Children.Add(_card);
        _surface.Children.Add(_stage);
        _window = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            ShowActivated = false, Topmost = true, Focusable = false, AllowsTransparency = true,
            Background = Brushes.Transparent, Content = _surface, Width = 72, Height = 72,
        };
        _handle = new WindowInteropHelper(_window).EnsureHandle();
        const int exStyle = -20;
        // WS_EX_TRANSPARENT on a layered window lets mouse events reach windows underneath.
        const int transparent = 0x20, toolWindow = 0x80, layered = 0x00080000, noActivate = 0x08000000;
        const int windowFlags = transparent | toolWindow | noActivate;
        SetWindowLong(_handle, exStyle, GetWindowLong(_handle, exStyle) | windowFlags);
        const int required = windowFlags | layered;
        if ((GetWindowLong(_handle, exStyle) & required) != required)
        {
            CloseWindow();
            throw new InvalidOperationException("Could not make the notification window click-through.");
        }
        _timer = new DispatcherTimer(DispatcherPriority.Background);
        _timer.Tick += (_, _) => Hide();
        _frameTimer = new DispatcherTimer(DispatcherPriority.Render);
        _frameTimer.Tick += (_, _) =>
        {
            if (_imageView == null || _image == null || _imageClock == null || _frameEnds.Length == 0) return;
            var (current, untilNext) = FrameAtElapsed(_imageClock.Elapsed, _frameEnds, _imageCycle);
            if (current != _frame)
            {
                _frame = current;
                _imageView.Source = _image.Frames[current].Bitmap;
            }
            _frameTimer.Interval = SafeFrameInterval(untilNext);
        };
    }

    internal static Image CreateOverlayImage(System.Windows.Media.Imaging.BitmapSource bitmap, ClipOverlayOptions options)
    {
        var size = ImageCanvasSize(bitmap.PixelWidth, bitmap.PixelHeight, options.Size, options.ImageFit);
        return new Image { Source = bitmap, Width = size.Width, Height = size.Height,
            Stretch = options.ImageFit == OverlayImageFit.Cover ? Stretch.UniformToFill : Stretch.Uniform,
            ClipToBounds = true };
    }

    internal static Size ImageCanvasSize(int pixelWidth, int pixelHeight, double size, OverlayImageFit fit)
    {
        // Preserve the existing maximum footprint. Contain uses only the space
        // the asset needs; explicit Cover still fills the requested 2:1 area.
        if (fit == OverlayImageFit.Cover) return new Size(size * 2, size);
        double scale = Math.Min(2 * size / Math.Max(1, pixelWidth), size / Math.Max(1, pixelHeight));
        return new Size(Math.Max(1, pixelWidth * scale), Math.Max(1, pixelHeight * scale));
    }

    internal static bool MotionEnabled(bool windowsAnimations, OverlayAnimation animation) =>
        windowsAnimations && animation != OverlayAnimation.None;

    // Pure, clock-based frame scheduling. No accumulation from previous dispatcher ticks.
    internal static (int Frame, TimeSpan UntilNext) FrameAtElapsed(TimeSpan elapsed,
        IReadOnlyList<TimeSpan> cumulativeEnds, TimeSpan cycle)
    {
        if (cumulativeEnds.Count == 0 || cycle.Ticks <= 0)
            return (0, TimeSpan.FromMilliseconds(100));
        long position = Math.Max(0, elapsed.Ticks) % cycle.Ticks;
        for (int i = 0; i < cumulativeEnds.Count; i++)
            if (position < cumulativeEnds[i].Ticks)
                return (i, TimeSpan.FromTicks(cumulativeEnds[i].Ticks - position));
        return (0, cumulativeEnds[0]);
    }

    private static TimeSpan SafeFrameInterval(TimeSpan due) =>
        TimeSpan.FromMilliseconds(Math.Max(16, Math.Ceiling(due.TotalMilliseconds)));

    internal void Hide()
    {
        _indicatorZOrderTimer?.Stop();
        _indicatorPlacement = null;
        _hud = null;
        _showRevision++;
        _timer?.Stop();
        _frameTimer?.Stop();
        _imageClock = null;
        _frameEnds = [];
        _imageCycle = TimeSpan.Zero;
        _imageView = null;
        _window?.Hide();
        _banner?.StartTimer(TimeSpan.Zero, false);
        _banner = null;
        if (_stage != null) ResetStage();
        if (_card != null) _card.Child = null;
    }

    public void Dispose()
    {
        _disposed = true;
        Hide();
        _image = null;
        _imageLoad = null;
        CloseWindow();
    }

    private void CloseWindow()
    {
        _window?.Close();
        _window = null;
    }

    internal static Display? SelectDisplay(IEnumerable<Display> displays, string? preferred)
    {
        var available = displays as IReadOnlyList<Display> ?? displays.ToArray();
        return available.FirstOrDefault(d => string.Equals(d.Device, preferred, StringComparison.OrdinalIgnoreCase))
            ?? available.FirstOrDefault(d => d.Primary) ?? available.FirstOrDefault();
    }

    // Separate status surface: no animation, theme lookup or fallback to another monitor.
    internal void ShowRecordingIndicator(string device, OverlayAnchor anchor, MicrophoneIndicatorState microphone,
        CaptureHealthState recordingHealth = CaptureHealthState.Healthy, string? sourceLabel = null,
        CameraStatus webcam = CameraStatus.Off, RecordingMode mode = RecordingMode.GameTriggered, double opacity = 1)
    {
        if (_disposed) return;
        var display = DisplaySource().FirstOrDefault(d => string.Equals(d.Device, device, StringComparison.OrdinalIgnoreCase));
        if (display == null || !Enum.IsDefined(anchor) || anchor == OverlayAnchor.Center)
        {
            Hide();
            IndicatorFailure = "The capture display or icon position is unavailable.";
            return;
        }
        bool hasMicrophone = microphone != MicrophoneIndicatorState.Hidden;
        GetDpiForMonitor(display.Handle, 0, out uint monitorDpi, out _);
        var workArea = display.WorkArea ?? display.Bounds;
        var placement = (display.Device, anchor, display.Bounds, workArea, monitorDpi, hasMicrophone, sourceLabel, mode);
        if (IsVisible && _indicatorPlacement == placement)
        {
            _hud?.SetConfiguredOpacity(opacity);
            UpdateRecordingIndicatorMicrophone(microphone);
            UpdateRecordingIndicatorHealth(recordingHealth);
            UpdateRecordingIndicatorWebcam(webcam);
            return;
        }
        Hide();
        IndicatorFailure = null;
        try { EnsureWindow(); }
        catch (InvalidOperationException ex)
        {
            Log.Failure(DiagnosticCategory.Capture, "Could not create a click-through HUD", ex);
            IndicatorFailure = "Could not create click-through recording icons.";
            return;
        }
        ResetStage();
        _card!.Margin = new Thickness(0);
        _card.Background = Brushes.Transparent;
        _card.Padding = new Thickness(0);
        _card.BorderThickness = new Thickness(0);
        // Each icon reflects its own source state. The fixed-size surface stays click-through.
        _hud = new RecordingHudView(anchor, hasMicrophone, sourceLabel, mode, opacity, animateWarnings: true);
        _card.Child = _hud;
        UpdateRecordingIndicatorMicrophone(microphone);
        UpdateRecordingIndicatorHealth(recordingHealth);
        UpdateRecordingIndicatorWebcam(webcam);
        _hud.Measure(new Size(double.PositiveInfinity, 28));
        _window!.Width = Math.Ceiling(_hud.DesiredSize.Width);
        _window.Height = 28;
        var prior = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try
        {
            GetDpiForMonitor(display.Handle, 0, out uint dpi, out _);
            double scale = dpi == 0 ? 1 : dpi / 96d;
            var size = new Size(Math.Round(_window.Width * scale), Math.Round(_window.Height * scale));
            // HUD follows the physical screen corner, not the taskbar work area.
            Point p = ClipOverlayOptions.Place(display.Bounds, size, 4, anchor);
            if (!SetWindowPos(_handle, new IntPtr(-1), (int)Math.Round(p.X), (int)Math.Round(p.Y), (int)size.Width, (int)size.Height, 0x0210))
            {
                IndicatorFailure = $"Could not position the recording icons (Win32 {Marshal.GetLastWin32Error()}).";
                return;
            }
            _window.Show();
            if (!SetWindowPos(_handle, new IntPtr(-1), (int)Math.Round(p.X), (int)Math.Round(p.Y), (int)size.Width, (int)size.Height, 0x0210))
            {
                int positionError = Marshal.GetLastWin32Error();
                Hide();
                IndicatorFailure = $"Windows could not position the recording icons (Win32 {positionError}).";
                return;
            }
            IndicatorFailure = null;
            _indicatorPlacement = placement;
            // Explorer can raise its taskbar above other topmost windows when clicked.
            // Keep the intended physical corner; do not activate or move the HUD.
            if (_indicatorZOrderTimer == null)
            {
                _indicatorZOrderTimer = new DispatcherTimer(DispatcherPriority.Background)
                    { Interval = TimeSpan.FromMilliseconds(500) };
                _indicatorZOrderTimer.Tick += (_, _) => MaintainIndicatorZOrder();
            }
            _indicatorZOrderTimer.Start();
        }
        finally { if (prior != IntPtr.Zero) SetThreadDpiAwarenessContext(prior); }
    }

    private void MaintainIndicatorZOrder()
    {
        if (!IsVisible || _indicatorPlacement == null || _handle == IntPtr.Zero) return;
        var prior = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try
        {
            if (!GetWindowRect(_handle, out var hud)) return;
            // Only check windows above us; only an overlapping Explorer taskbar
            // justifies raising the HUD. Avoid competing with other topmost apps.
            var name = new System.Text.StringBuilder(64);
            var above = GetWindow(_handle, 3); // GW_HWNDPREV
            for (int i = 0; above != IntPtr.Zero && i < 128; i++, above = GetWindow(above, 3))
            {
                name.Clear();
                if (GetClassName(above, name, name.Capacity) == 0 ||
                    name.ToString() is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd") ||
                    !IsWindowVisible(above) || !GetWindowRect(above, out var taskbar)) continue;
                if (hud.Left < taskbar.Right && taskbar.Left < hud.Right &&
                    hud.Top < taskbar.Bottom && taskbar.Top < hud.Bottom)
                {
                    SetWindowPos(_handle, new IntPtr(-1), 0, 0, 0, 0, 0x0213); // no size/move/activate/owner reorder
                    break;
                }
            }
        }
        finally { if (prior != IntPtr.Zero) SetThreadDpiAwarenessContext(prior); }
    }

    // Shared with onboarding's non-capturing example so both use the same pill artwork.
    internal static Border StatusGlyph(string geometry, out System.Windows.Shapes.Path foreground)
    {
        var data = Geometry.Parse(geometry);
        data.Freeze();
        foreground = new System.Windows.Shapes.Path
        {
            Data = data, Stroke = FeedbackPalette.Text, StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Width = 16, Height = 16,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
        };
        return RecordingHudView.Shell(foreground);
    }

    /// <summary>The source icon reflects actual frame health; unknown is not a success state.</summary>
    internal void UpdateRecordingIndicatorHealth(CaptureHealthState state)
    {
        if (_hud == null) return;
        _hud.SetHealth(state);
    }

    internal static string RecordingLabel(CaptureHealthState state) => state switch
    {
        CaptureHealthState.Healthy => "healthy",
        CaptureHealthState.MissingFrames => "missed frames",
        _ => "signal unavailable or awaiting sample",
    };

    internal static string WebcamLabel(CameraStatus status) => status switch
    {
        CameraStatus.Off => "Webcam off",
        CameraStatus.Hidden => "Webcam hidden",
        CameraStatus.Live => "Webcam live",
        CameraStatus.Waiting => "Webcam waiting",
        CameraStatus.ChooseDevice => "Webcam device not selected",
        CameraStatus.Unsupported => "Webcam status unsupported",
        _ => "Webcam unavailable",
    };

    /// <summary>Webcam icon reflects the recorder's actual camera status only.</summary>
    internal void UpdateRecordingIndicatorWebcam(CameraStatus status) => _hud?.SetWebcam(status);

    internal static FrameworkElement LabeledStatusGlyph(string geometry, string label, double labelWidth,
        out System.Windows.Shapes.Path stroke, out TextBlock text)
    {
        // Fixed width: live status text changes never resize or move the HUD.
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(StatusGlyph(geometry, out stroke));
        text = new TextBlock
        {
            Text = label, FontSize = 11, FontWeight = FontWeights.Bold, Foreground = FeedbackPalette.Text,
            FontFamily = FeedbackPalette.Font, Width = labelWidth,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 3, 0),
        };
        row.Children.Add(RecordingHudView.Shell(text));
        return row;
    }

    internal void UpdateRecordingIndicatorMicrophone(MicrophoneIndicatorState state) => _hud?.SetMicrophone(state);

    internal static SolidColorBrush MicrophoneStatusBrush(MicrophoneIndicatorState state) => state switch
    {
        MicrophoneIndicatorState.Active => RecordingHudView.HealthyBrush,
        MicrophoneIndicatorState.Checking => FeedbackPalette.Warn,
        MicrophoneIndicatorState.Quiet => FeedbackPalette.Error,
        _ => FeedbackPalette.Term,
    };

    internal static Rect BannerBounds(Rect display, Rect work, OverlayAnchor anchor, double scale, double height)
    {
        if ((int)anchor / 3 != 2) return display;
        // Reserve at least a normal taskbar height, including on auto-hide/secondary screens.
        double inset = Math.Max(40 * scale, display.Bottom - work.Bottom);
        inset = Math.Clamp(inset, 0, Math.Max(0, display.Height - height - 4));
        return new Rect(display.X, display.Y, display.Width, display.Height - inset);
    }

    internal sealed record Display(IntPtr Handle, string Device, Rect Bounds, bool Primary, Rect? WorkArea = null)
    {
        internal double DpiScale { get; init; } = 1;
        public string Label => $"{Device.Replace(@"\\.\", "")} · {Bounds.Width:0} × {Bounds.Height:0}";
    }

    internal static List<Display> Displays()
    {
        var result = new List<Display>();
        var prior = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
            {
                var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>(), Device = "" };
                if (GetMonitorInfo(monitor, ref info))
                {
                    int resultCode = GetDpiForMonitor(monitor, 0, out uint dpi, out _);
                    result.Add(new Display(monitor, info.Device, new Rect(info.Monitor.Left, info.Monitor.Top,
                        info.Monitor.Right - info.Monitor.Left, info.Monitor.Bottom - info.Monitor.Top), (info.Flags & 1) != 0,
                        new Rect(info.Work.Left, info.Work.Top, info.Work.Right - info.Work.Left, info.Work.Bottom - info.Work.Top))
                        { DpiScale = resultCode == 0 && dpi > 0 ? dpi / 96d : 1 });
                }
                return true;
            }, IntPtr.Zero);
        }
        finally { if (prior != IntPtr.Zero) SetThreadDpiAwarenessContext(prior); }
        return result;
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, Work;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    private delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr rect, MonitorCallback callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int capacity);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr window, IntPtr order, int x, int y, int width, int height, uint flags);
}
