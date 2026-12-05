using System.Buffers.Binary;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickClip.Recording;
using QuickClip.Shell;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Image = System.Windows.Controls.Image;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Panel = System.Windows.Controls.Panel;
using Path = System.Windows.Shapes.Path;
using RadioButton = System.Windows.Controls.RadioButton;

namespace QuickClip.NativeUi;

// All samples are local WPF visuals: no live source, window, audio device or capture.
internal sealed class NativeFeedbackSample : Border
{
    private readonly TextBlock caption = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap };
    private readonly Grid canvas = new() { ClipToBounds = true };
    private readonly Viewbox fit = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };

    internal NativeFeedbackSample(string id, string name, double height, Brush? backdrop = null)
    {
        AutomationProperties.SetAutomationId(this, id);
        AutomationProperties.SetName(this, name);
        caption.SetResourceReference(TextBlock.ForegroundProperty, "Fg3");
        caption.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        AutomationProperties.SetAutomationId(caption, id + ":Caption");
        canvas.Children.Add(fit);
        var frame = new Border { Child = canvas, Height = height, CornerRadius = new CornerRadius(8), Padding = new Thickness(10) };
        if (backdrop != null) frame.Background = backdrop;
        else frame.SetResourceReference(BackgroundProperty, "Sunken");
        var root = new StackPanel();
        root.Children.Add(frame);
        caption.Margin = new Thickness(0, 6, 0, 0);
        root.Children.Add(caption);
        Child = root;
    }

    internal string Caption => caption.Text;

    /// <summary>A thumbnail beside its own facts keeps the caption for assistive technology only.</summary>
    internal void HideCaption()
    {
        caption.Visibility = Visibility.Collapsed;
        caption.Margin = new Thickness();
    }

    internal void Present(FrameworkElement child, OverlayAnchor anchor, string description)
    {
        AutomationProperties.SetHelpText(this, description);
        fit.Child = child;
        bool fills = fit.Stretch == Stretch.Fill;
        fit.HorizontalAlignment = fills ? HorizontalAlignment.Stretch : Horizontal(anchor);
        fit.VerticalAlignment = fills ? VerticalAlignment.Stretch : Vertical(anchor);
        caption.Text = description;
    }

    /// <summary>A drawn night skyline for the status icon example.</summary>
    internal static Brush Skyline()
    {
        var scene = new DrawingGroup();
        void Add(string data, Brush fill) => scene.Children.Add(new GeometryDrawing(fill, null, Geometry.Parse(data)));
        var sky = new LinearGradientBrush(Color.FromRgb(0x16, 0x0B, 0x33), Color.FromRgb(0x5A, 0x18, 0x70), 90);
        Add("M0,0 H160 V90 H0 Z", sky);
        Add("M0,44 H10 V50 H20 V32 H28 V46 H40 V38 H50 V54 H64 V36 H72 V24 H79 V44 H90 V50 H100 V34 H110 V48 H122 V40 H134 V54 H146 V36 H160 V62 H0 Z",
            FeedbackPalette.Frozen(255, 0x12, 0x09, 0x1E));
        Add("M0,60 H160 V90 H0 Z", FeedbackPalette.Frozen(255, 0x14, 0x08, 0x24));
        Add("M0,66 H160 V66.8 H0 Z", FeedbackPalette.Frozen(150, 0x2D, 0xD4, 0xBF));
        var brush = new DrawingBrush(scene) { Stretch = Stretch.UniformToFill };
        brush.Freeze();
        return brush;
    }

    internal static HorizontalAlignment Horizontal(OverlayAnchor anchor) => ((int)anchor % 3) switch
    {
        0 => HorizontalAlignment.Left, 1 => HorizontalAlignment.Center, _ => HorizontalAlignment.Right
    };

    internal static VerticalAlignment Vertical(OverlayAnchor anchor) => ((int)anchor / 3) switch
    {
        0 => VerticalAlignment.Top, 1 => VerticalAlignment.Center, _ => VerticalAlignment.Bottom
    };

    /// <summary>"BottomRight" reads "Bottom right".</summary>
    internal static string AnchorWords(string anchor)
    {
        var words = new System.Text.StringBuilder(anchor.Length + 2);
        for (int i = 0; i < anchor.Length; i++)
        {
            if (i > 0 && char.IsUpper(anchor[i])) words.Append(' ').Append(char.ToLowerInvariant(anchor[i]));
            else words.Append(anchor[i]);
        }
        return words.ToString();
    }

    internal static BitmapSource SyntheticImage()
    {
        // Deliberately asymmetric 2:3 pixels: contain and cover have visibly different results.
        const int width = 48, height = 72;
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int i = (y * width + x) * 4;
            bool stripe = (x / 8 + y / 12) % 2 == 0;
            pixels[i] = (byte)(stripe ? 200 : 70);
            pixels[i + 1] = (byte)(y < height / 2 ? 175 : 90);
            pixels[i + 2] = (byte)(stripe ? 145 : 235);
            pixels[i + 3] = 255;
        }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>The saved image with its real fit and footprint. <paramref name="decoded"/> is the
    /// selected asset's own frame; without one a labelled stand-in is drawn.</summary>
    internal Image UpdateImage(ClipOverlayOptions requested, bool visualMaster, BitmapSource? decoded = null)
    {
        var options = requested.Image();
        var image = ClipNotificationOverlay.CreateOverlayImage(decoded ?? SyntheticImage(), options);
        image.Opacity = options.Opacity;
        AutomationProperties.SetAutomationId(image, "SavedImageSamplePixels");
        Present(image, OverlayAnchor.Center,
            $"{(decoded == null ? "Stand-in drawing" : "Decoded frame")} • {options.ImageFit} • {options.Size:0.##} DIP • " +
            $"{options.Opacity:P0} • {options.Animation} • {options.Seconds:0.##} s" +
            (!visualMaster || !requested.WantsImage ? " • channel off" : "") +
            (decoded == null && !string.IsNullOrWhiteSpace(requested.ImagePath) ? " • custom asset not opened here" : ""));
        return image;
    }

    internal static RecordingHudView Hud(AppSettings settings, bool warning, bool quiet, out OverlayAnchor anchor,
        bool waiting = false, CameraStatus camera = CameraStatus.Off)
    {
        anchor = settings.GameRecordingIndicatorAnchor;
        if (!Enum.IsDefined(anchor) || anchor == OverlayAnchor.Center) anchor = OverlayAnchor.TopRight;
        var icons = new RecordingHudView(anchor, settings.ShowRecordingMicrophoneIndicator, null, RecordingMode.GameTriggered, settings.GameRecordingIndicatorOpacity);
        icons.SetHealth(warning ? CaptureHealthState.MissingFrames : CaptureHealthState.Healthy);
        icons.SetMicrophone(waiting ? MicrophoneIndicatorState.Checking : quiet ? MicrophoneIndicatorState.Quiet : MicrophoneIndicatorState.Active);
        icons.SetWebcam(camera);
        return icons;
    }

    internal static string HudDescription(AppSettings settings, bool warning, bool quiet, bool waiting, CameraStatus camera) =>
        "Synthetic HUD • " + (warning ? "missed frames (static warning)" : "healthy recording") +
        (settings.ShowRecordingMicrophoneIndicator ? waiting ? " • mic waiting" : quiet ? " • mic not heard" : " • mic confirmed" : " • mic hidden") +
        (!RecordingIndicator.IsEnabled(settings) ? " • HUD disabled" : "") +
        $" • {ClipNotificationOverlay.WebcamLabel(camera)} • {settings.GameRecordingIndicatorOpacity:P0}";

    internal void UpdateHud(AppSettings settings, bool warning = false, bool quiet = false, bool waiting = false,
        CameraStatus camera = CameraStatus.Off)
    {
        var icons = Hud(settings, warning, quiet, out var anchor, waiting, camera);
        Present(icons, anchor, HudDescription(settings, warning, quiet, waiting, camera));
    }

    internal const int WaveformBins = 64;

    internal static double[] SoundPeaks(byte[] wav, int volume, int bins = 48)
    {
        // Same canonical PCM layout and scaling as ClipSoundOutput.Render.
        if (wav.Length < 46 || bins < 1 || bins > 128) return [];
        var scaled = ClipSoundOutput.ScalePcm(wav, volume);
        int samples = (scaled.Length - 44) / 2;
        var peaks = new double[bins];
        for (int i = 0; i < bins; i++)
        for (int n = i * samples / bins; n < (i + 1) * samples / bins; n++)
            peaks[i] = Math.Max(peaks[i], Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(scaled.AsSpan(44 + n * 2, 2))) / 32768d);
        return peaks;
    }

    internal void UpdateSound(AppSettings settings, byte[] bundled,byte[]? decoded=null,
        NativeSoundWaveform.State state=NativeSoundWaveform.State.NotOpened)
    {
        bool custom = !string.IsNullOrWhiteSpace(settings.ClipSoundFilePath);
        bool muted = !settings.ClipSound || settings.ClipSoundVolume == 0;
        var plot = new Grid { Width = 640, Height = 36, ClipToBounds=true };
        byte[]? wav=custom?(state==NativeSoundWaveform.State.Ready?decoded:null):bundled;
        var peaks=wav==null?Array.Empty<double>():SoundPeaks(wav,settings.ClipSoundVolume,WaveformBins);
        string detail;
        if(peaks.Length>0)
        {
            // Actual peak amplitudes. No fabricated nonzero bars for silence.
            var geometry=new StreamGeometry();
            using(var ctx=geometry.Open())
                for(int i=0;i<peaks.Length;i++)
                {
                    double half=Math.Clamp(peaks[i],0,1)*18;
                    if(half<=0)continue;
                    double x=(i+.5)*640/peaks.Length;
                    ctx.BeginFigure(new Point(x,18-half),false,false);
                    ctx.LineTo(new Point(x,18+half),true,false);
                }
            geometry.Freeze();
            var waveform=new Path{Data=geometry,StrokeThickness=3,Stretch=Stretch.None,Opacity=muted?.4:.85};
            waveform.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,muted?"Fg3":"AccentFg");
            AutomationProperties.SetAutomationId(waveform,"NotificationSoundWaveform");
            plot.Children.Add(waveform);
            detail=custom?"Selected sound PCM":"Muninn default PCM";
            if(peaks.All(p=>p==0))detail+=" - silent at this volume";
        }
        else
        {
            detail=state switch
            {
                NativeSoundWaveform.State.Reading=>"Decoding selected sound...",
                NativeSoundWaveform.State.Failed=>"Waveform unavailable - file missing or could not be decoded",
                _=>custom?"Custom sound not opened here":"Muninn default waveform unavailable",
            };
            var note=new TextBlock{Text=detail,FontSize=12,TextWrapping=TextWrapping.Wrap,
                VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
            note.SetResourceReference(TextBlock.ForegroundProperty,state==NativeSoundWaveform.State.Failed?"Err":"Fg2");
            AutomationProperties.SetAutomationId(note,"NotificationSoundWaveformStatus");
            AutomationProperties.SetItemStatus(note,state==NativeSoundWaveform.State.Failed?"Error":"");
            plot.Children.Add(note);
        }
        fit.Stretch=peaks.Length>0?Stretch.Fill:Stretch.Uniform;
        fit.StretchDirection=peaks.Length>0?StretchDirection.Both:StretchDirection.DownOnly;
        Present(plot,OverlayAnchor.Center,(settings.ClipSound?$"Volume {settings.ClipSoundVolume}%":"Sound off")+" - "+detail+" - silent sample");
    }

    internal static bool PlacementOverlap(AppSettings settings, IReadOnlyList<ClipNotificationOverlay.Display>? displays)
    {
        var feedback = ClipFeedback.From(settings, ClipEvent.Saved, "Example") with { ImageOverlay = ClipFeedback.From(settings, ClipEvent.SaveAccepted, "Example").ImageOverlay };
        if (feedback.BannerOverlay is not { } banner || feedback.ImageOverlay is not { } image) return false;
        return displays == null
            ? banner.Anchor == image.Anchor && StringComparer.OrdinalIgnoreCase.Equals(
                string.IsNullOrWhiteSpace(banner.Display) ? null : banner.Display,
                string.IsNullOrWhiteSpace(image.Display) ? null : image.Display)
            : ClipOverlayOptions.SamePlacement(banner, image, displays);
    }
}

internal enum FeedbackLayer { Banner, Image, Hud }

/// <summary>One channel as drawn on the stage. <paramref name="Scale"/> turns the stage's
/// pixels-per-display-pixel factor into this element's layout scale.</summary>
internal sealed record StageItem(FeedbackLayer Layer, FrameworkElement Element, OverlayAnchor Anchor, double Opacity,
    bool Active, Func<double, double> Scale);

/// <summary>A drawn display at the chosen display's true aspect, with the enabled channels where
/// they would appear and thick placement zones for the active one. Reads no screen.</summary>
internal sealed class NativeFeedbackStage : Border
{
    internal const double Dimmed = .35, MaximumHeight = 428;
    private readonly AspectHost host;
    private readonly Grid root = new() { ClipToBounds = true };
    private readonly Grid layers = new() { IsHitTestVisible = false };
    private readonly System.Windows.Controls.Primitives.UniformGrid zones = new() { Rows = 3, Columns = 3 };
    private readonly TextBlock status = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Dictionary<OverlayAnchor, RadioButton> cells = new();
    private readonly List<(StageItem Item, Decorator Scaled)> shown = new();
    private double displayWidth = 1920;
    private double displayDpiScale = 1;
    private bool placing;

    internal NativeFeedbackStage(Style? zoneStyle, Action<OverlayAnchor> choose)
    {
        AutomationProperties.SetAutomationId(this, "NotificationStage");
        AutomationProperties.SetName(this, "Notification preview stage");
        root.Children.Add(Backdrop());
        root.Children.Add(layers);
        string group = "NotificationStage" + Guid.NewGuid().ToString("N");
        foreach (var anchor in Enum.GetValues<OverlayAnchor>())
        {
            var cell = new RadioButton { Style = zoneStyle, GroupName = group };
            AutomationProperties.SetAutomationId(cell, "NotificationStage:" + anchor);
            AutomationProperties.SetName(cell, "Place at " + AnchorName(anchor));
            cell.ToolTip = AnchorName(anchor);
            ToolTipService.SetShowOnDisabled(cell, true);
            cell.Click += (_, _) => { if (!placing) choose(anchor); };
            cells[anchor] = cell;
            zones.Children.Add(cell);
        }
        root.Children.Add(zones);
        // Words stay off the drawing: they would cover the positions being previewed.
        status.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        status.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        AutomationProperties.SetAutomationId(status, "NotificationStage:Status");
        host = new AspectHost { Child = root };
        Child = host;
        root.SizeChanged += (_, e) =>
        {
            root.Clip = new RectangleGeometry(new Rect(e.NewSize), 10, 10);
            Rescale(e.NewSize.Width);
        };

        static string AnchorName(OverlayAnchor anchor) => NativeFeedbackSample.AnchorWords(anchor.ToString());
    }

    internal double Aspect => host.Aspect;
    /// <summary>The display the drawing stands for. Shown beside the stage, never on it.</summary>
    internal string Label => AutomationProperties.GetHelpText(this);
    /// <summary>Why the drawn notice would not appear. The page places it below the stage.</summary>
    internal TextBlock StatusLine => status;
    internal string Status => status.Visibility == Visibility.Visible ? status.Text : "";
    internal IReadOnlyList<(StageItem Item, double Scale)> Layers => shown.Select(entry =>
        (entry.Item, ((ScaleTransform)entry.Scaled.LayoutTransform).ScaleX)).ToArray();

    internal void Update(int pixelWidth, int pixelHeight, string description, IEnumerable<StageItem> items,
        OverlayAnchor chosen, bool centreAllowed, string? message, double dpiScale = 1)
    {
        host.Aspect = pixelWidth / (double)Math.Max(1, pixelHeight);
        displayWidth = Math.Max(1, pixelWidth);
        displayDpiScale = double.IsFinite(dpiScale) && dpiScale > 0 ? dpiScale : 1;
        AutomationProperties.SetHelpText(this, description);
        foreach (var entry in shown) entry.Scaled.Child = null;
        shown.Clear();
        layers.Children.Clear();
        foreach (var item in items)
        {
            var scaled = new Decorator { Child = item.Element, LayoutTransform = new ScaleTransform(1, 1) };
            var ring = new Border
            {
                // Configured size, shrunk only when it would not fit the drawn display.
                Child = new Viewbox { Child = scaled, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly },
                BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(6), Padding = new Thickness(1),
                HorizontalAlignment = NativeFeedbackSample.Horizontal(item.Anchor), VerticalAlignment = NativeFeedbackSample.Vertical(item.Anchor),
                Margin = new Thickness(item.Layer == FeedbackLayer.Hud ? 7 : 11), Opacity = item.Active ? 1 : Dimmed,
            };
            if (item.Active) ring.SetResourceReference(BorderBrushProperty, "AccentFg");
            else ring.BorderBrush = Brushes.Transparent;
            Panel.SetZIndex(ring, item.Active ? 1 : 0);
            item.Element.Opacity = item.Opacity;
            layers.Children.Add(ring);
            shown.Add((item, scaled));
        }
        placing = true;
        try
        {
            foreach (var (anchor, cell) in cells)
            {
                cell.IsEnabled = centreAllowed || anchor != OverlayAnchor.Center;
                cell.IsChecked = anchor == chosen;
                if (anchor == OverlayAnchor.Center)
                    cell.ToolTip = centreAllowed ? "Center" : "Center is available for the saved image only";
            }
        }
        finally { placing = false; }
        status.Text = message ?? "";
        status.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        // The drawing can be narrower than its host when its height is bounded.
        Rescale(root.ActualWidth);
    }

    private void Rescale(double width)
    {
        double stage = (width > 0 ? width : 538) / displayWidth * displayDpiScale;
        foreach (var (item, scaled) in shown)
        {
            double scale = item.Scale(stage);
            scaled.LayoutTransform = new ScaleTransform(scale, scale);
        }
    }

    // A drawn scene, never a screenshot: pale sky, two tree lines and a shape in the middle.
    private static Viewbox Backdrop()
    {
        var canvas = new Canvas
        {
            Width = 1600, Height = 900,
            Background = new LinearGradientBrush(Color.FromRgb(0xCB, 0xE8, 0xB6), Color.FromRgb(0x12, 0x2C, 0x1C), 90),
        };
        void Add(string data, Color colour) => canvas.Children.Add(new Path { Data = Geometry.Parse(data), Fill = new SolidColorBrush(colour) });
        var dark = Color.FromRgb(0x0E, 0x22, 0x16);
        Add("M0,190 L70,380 L130,125 L195,360 L260,235 L340,465 L385,900 L0,900 Z", dark);
        Add("M1260,900 L1295,430 L1355,215 L1420,390 L1485,110 L1545,340 L1600,185 L1600,900 Z", dark);
        Add("M765,650 A135,168 0 1 0 1035,650 A135,168 0 1 0 765,650 Z", Color.FromRgb(0x10, 0x0A, 0x14));
        return new Viewbox { Child = canvas, Stretch = Stretch.Fill, IsHitTestVisible = false };
    }

    private sealed class AspectHost : Decorator
    {
        private double aspect = 16d / 9;
        internal double Aspect
        {
            get => aspect;
            set { aspect = value > 0 && double.IsFinite(value) ? value : 16d / 9; InvalidateMeasure(); }
        }

        private Size Fit(double width)
        {
            // A portrait display must not push the rest of the page out of view.
            double used = Math.Min(double.IsFinite(width) ? Math.Min(width, 760) : 538, MaximumHeight * aspect);
            return new Size(used, used / aspect);
        }

        protected override Size MeasureOverride(Size available)
        {
            var size = Fit(available.Width);
            Child?.Measure(size);
            return size;
        }

        protected override Size ArrangeOverride(Size final)
        {
            var size = Fit(final.Width);
            Child?.Arrange(new Rect(Math.Max(0, (final.Width - size.Width) / 2), 0, size.Width, size.Height));
            return new Size(final.Width, size.Height);
        }
    }
}

/// <summary>The stage beside the actual-size panel, stacked when narrow. A hidden side leaves
/// no dead column.</summary>
internal sealed class NativeFeedbackSplitPanel : Panel
{
    internal const double Breakpoint = 800, Gap = 14;

    // At the page's full width the default 72-DIP banner (380 wide) fits the side panel unscaled.
    internal static double Aside(double width) => Math.Max(320, Math.Ceiling(width * .4875));

    private UIElement[] Shown() => InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToArray();

    protected override Size MeasureOverride(Size available)
    {
        var children = Shown();
        if (children.Length == 0) return new Size();
        double width = double.IsFinite(available.Width) ? available.Width : Breakpoint;
        if (children.Length == 2 && width >= Breakpoint)
        {
            double aside = Aside(width);
            children[0].Measure(new Size(width - aside - Gap, double.PositiveInfinity));
            children[1].Measure(new Size(aside, double.PositiveInfinity));
            return new Size(width, Math.Max(children[0].DesiredSize.Height, children[1].DesiredSize.Height));
        }
        double height = 0;
        foreach (var child in children)
        {
            child.Measure(new Size(width, double.PositiveInfinity));
            height += child.DesiredSize.Height + (height > 0 ? Gap : 0);
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var children = Shown();
        if (children.Length == 2 && final.Width >= Breakpoint)
        {
            double aside = Aside(final.Width), main = final.Width - aside - Gap;
            double height = Math.Max(children[0].DesiredSize.Height, children[1].DesiredSize.Height);
            children[0].Arrange(new Rect(0, 0, main, height));
            children[1].Arrange(new Rect(main + Gap, 0, aside, height));
            return final;
        }
        double y = 0;
        foreach (var child in children)
        {
            child.Arrange(new Rect(0, y, final.Width, child.DesiredSize.Height));
            y += child.DesiredSize.Height + Gap;
        }
        return final;
    }
}

// Retained: the shared settings filter recognises rows hosted in this panel.
internal sealed class NativeFeedbackPairPanel : Panel
{
    internal const double Breakpoint = 820, Gap = 12;
    internal double ColumnBreakpoint { get; init; } = Breakpoint;
    internal double ColumnGap { get; init; } = Gap;
    private int Columns(double width) => double.IsFinite(width) && width >= ColumnBreakpoint ? 2 : 1;

    protected override Size MeasureOverride(Size available)
    {
        var children = InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToArray();
        int columns = Math.Min(Math.Max(1, children.Length), Columns(available.Width));
        double width = columns == 2 ? Math.Max(0, (available.Width - ColumnGap) / 2) : available.Width;
        double height = 0, desiredWidth = 0;
        for (int i = 0; i < children.Length; i += columns)
        {
            double rowHeight = 0;
            foreach (var child in children.Skip(i).Take(columns))
            {
                child.Measure(new Size(width, double.PositiveInfinity));
                rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
                desiredWidth = Math.Max(desiredWidth, child.DesiredSize.Width);
            }
            height += rowHeight;
        }
        return new Size(double.IsFinite(available.Width) ? available.Width :
            columns * desiredWidth + (columns - 1) * ColumnGap, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var children = InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToArray();
        int columns = Math.Min(Math.Max(1, children.Length), Columns(final.Width));
        double width = columns == 2 ? Math.Max(0, (final.Width - ColumnGap) / 2) : final.Width;
        double y = 0;
        for (int i = 0; i < children.Length; i += columns)
        {
            double rowHeight = 0;
            for (int column = 0; column < columns && i + column < children.Length; column++)
            {
                var child = children[i + column];
                child.Arrange(new Rect(column * (width + ColumnGap), y, width, child.DesiredSize.Height));
                rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            }
            y += rowHeight;
        }
        return final;
    }
}
