using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuickClip.Shell;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace QuickClip.NativeUi;

/// <summary>The "Actual size" panel: the real feedback drawing at 100 percent, scaled down only
/// when the panel is narrower than it. No desktop, capture, audio, custom asset or window
/// access; real previews remain explicit actions.</summary>
internal sealed class NativeBannerSample : Border
{
    private const string Footer = "100% scale on a 100%-DPI display. Sample only — nothing is recorded or played.";
    private readonly Viewbox fit = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private readonly Border card = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly DockPanel heading = new();
    private readonly TextBlock caption = Words(11, "Fg3");
    private readonly TextBlock note = Words(12, "Fg3");
    private ClipOverlayOptions shown = new();
    private bool playable;
    private System.Windows.Threading.DispatcherTimer? settle;

    internal NativeBannerSample(string id = "SavedBannerSample", string name = "Saved banner appearance example")
    {
        CornerRadius = new CornerRadius(10);
        Padding = new Thickness(12);
        BorderThickness = new Thickness(1);
        SetResourceReference(BackgroundProperty, "Sunken");
        SetResourceReference(BorderBrushProperty, "Line");
        AutomationProperties.SetAutomationId(this, id);
        AutomationProperties.SetName(this, name);
        var layout = new StackPanel();
        var title = Words(12, "Fg2");
        title.Text = "Actual size";
        title.FontWeight = FontWeights.SemiBold;
        heading.Children.Add(title);
        layout.Children.Add(heading);
        AutomationProperties.SetAutomationId(caption, id + ":Caption");
        layout.Children.Add(caption);
        fit.Child = card;
        var zone = new Border
        {
            Child = fit, MinHeight = 120, CornerRadius = new CornerRadius(8), Padding = new Thickness(8),
            Margin = new Thickness(0, 10, 0, 10), Background = Checker(), ClipToBounds = true,
        };
        fit.VerticalAlignment = VerticalAlignment.Center;
        layout.Children.Add(zone);
        note.Text = Footer;
        layout.Children.Add(note);
        Child = layout;
        Unloaded += (_, _) => Stop();
        IsVisibleChanged += (_, _) => { if (!IsVisible) Stop(); };
        fit.SizeChanged += (_, _) => UpdateNote();
        card.SizeChanged += (_, _) => UpdateNote();
    }

    internal void AddEntranceAction(System.Windows.Controls.Button button)
    {
        DockPanel.SetDock(button, Dock.Right);
        heading.Children.Insert(0, button);
    }

    /// <summary>The banner currently drawn; null while another channel is shown.</summary>
    internal NotificationBanner? Banner => card.Child as NotificationBanner;
    internal FrameworkElement? Content => card.Child as FrameworkElement;
    internal string Caption => caption.Text;
    internal string Note => note.Text;

    internal static ClipNotificationDetails ExampleDetails =>
        new("Example game", "Example clip", "Game capture", "00:30", "1920 × 1080", "60 fps", "Alt+F10");

    /// <summary>Draws one banner design with the configured size, opacity and details.</summary>
    internal void Update(ClipOverlayOptions requested, BannerKind kind = BannerKind.Saved, string title = "Clip Saved",
        ClipNotificationDetails? details = null, string? message = null)
    {
        Stop();
        shown = requested.Banner(requested.Style == OverlayStyle.Detailed && kind == BannerKind.Saved);
        playable = true;
        card.Opacity = shown.Opacity;
        ClipNotificationOverlay.PopulateBanner(card, shown, title, true,
            details ?? (message == null ? ExampleDetails : null), message, kind);
        caption.Text = $"{(Banner!.Detailed ? "Detailed" : "Compact")} · {Words(shown.Anchor.ToString())} · {shown.Animation} · " +
            $"{shown.Seconds:0.##} s · {Math.Round(shown.Opacity * 100)}%";
        UpdateNote();
    }

    /// <summary>Shows the saved image or the status icons at their own size. Pass
    /// <paramref name="motion"/> to let Play use that channel's entrance.</summary>
    internal void Present(FrameworkElement element, double opacity, string description, ClipOverlayOptions? motion = null)
    {
        Stop();
        playable = motion != null;
        if (motion != null) shown = motion;
        card.Opacity = opacity;
        card.Child = element;
        caption.Text = description;
        UpdateNote();
    }

    private void UpdateNote()
    {
        double natural = card.ActualWidth, available = fit.ActualWidth;
        double scale = natural > 0 && available > 0 ? Math.Min(1, available / natural) : 1;
        note.Text = (scale < .995 ? $"Shown at {Math.Round(scale * 100)}% to fit this panel. " : "") + Footer;
    }

    private void Stop()
    {
        settle?.Stop();
        settle = null;
        card.BeginAnimation(OpacityProperty, null);
        card.RenderTransform = null;
        Banner?.StartTimer(TimeSpan.Zero, false);
    }

    /// <summary>Plays the configured entrance on this drawing only. Returns what was shown.</summary>
    internal string Play(bool windowsAnimations)
    {
        var animation = shown.Animation;
        if (!playable) return "";
        var banner = Banner;
        Stop();
        card.Opacity = shown.Opacity;
        if (!ClipNotificationOverlay.MotionEnabled(windowsAnimations, animation))
            return animation == OverlayAnimation.None
                ? $"Animation is None: the {Subject} appears immediately."
                : $"Windows animation effects are off: the {Subject} appears immediately.";
        double seconds = Math.Min(shown.Seconds, 4);
        FeedbackMotion.Play(card, animation, shown.Anchor, shown.Opacity, seconds);
        banner?.StartTimer(TimeSpan.FromSeconds(seconds), true);
        // The sample stays visible afterwards; only the on-screen banner disappears.
        settle = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        settle.Tick += (_, _) =>
        {
            Stop();
            card.Opacity = shown.Opacity;
        };
        settle.Start();
        return animation == OverlayAnimation.Ripple
            ? "Played the fade in this sample. The ripple ring appears only in the live preview."
            : $"Played the {animation} animation in this sample only.";
    }

    private string Subject => Banner == null ? "image" : "banner";

    private static string Words(string anchor) => NativeFeedbackSample.AnchorWords(anchor);

    private static TextBlock Words(double size, string brush)
    {
        var text = new TextBlock { FontSize = size, TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        text.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return text;
    }

    // Transparency checkerboard, 16 DIP, legible on light and dark pages.
    private static Brush Checker()
    {
        var fill = new SolidColorBrush(Color.FromArgb(16, 128, 128, 128));
        var squares = new GeometryGroup();
        squares.Children.Add(new RectangleGeometry(new Rect(0, 0, 8, 8)));
        squares.Children.Add(new RectangleGeometry(new Rect(8, 8, 8, 8)));
        var brush = new DrawingBrush(new GeometryDrawing(fill, null, squares))
        {
            TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 16, 16), ViewportUnits = BrushMappingMode.Absolute,
        };
        brush.Freeze();
        return brush;
    }
}
