using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using Path = System.Windows.Shapes.Path;

namespace Muninn.Shell;

/// <summary>Fixed colours, type and icons of the in-game feedback surfaces (V2.2).
/// In-game surfaces are always dark: no application theme is looked up.</summary>
internal static class FeedbackPalette
{
    internal static readonly SolidColorBrush Surface = Frozen(0xF0, 25, 25, 28);          // rgba(25,25,28,.94)
    internal static readonly SolidColorBrush PillInk = Frozen(0xFF, 0x13, 0x13, 0x16);        // icon on a solid circle
    internal static readonly SolidColorBrush Hairline = Frozen(0x1A, 255, 255, 255);      // rgba(255,255,255,.10)
    internal static readonly SolidColorBrush ProblemLine = Frozen(0x73, 255, 107, 107);   // rgba(255,107,107,.45)
    internal static readonly SolidColorBrush Text = Frozen(0xFF, 0xED, 0xED, 0xEF);
    internal static readonly SolidColorBrush Meta = Frozen(0xFF, 0xB4, 0xB4, 0xBB);
    internal static readonly SolidColorBrush Term = Frozen(0xFF, 0x8F, 0x8F, 0x98);
    internal static readonly SolidColorBrush Separator = Frozen(0xFF, 0x6B, 0x6B, 0x74);
    internal static readonly SolidColorBrush KeyFill = Frozen(0x14, 255, 255, 255);
    internal static readonly SolidColorBrush KeyLine = Frozen(0x1F, 255, 255, 255);
    internal static readonly SolidColorBrush Pill = Frozen(0xD1, 14, 14, 16);             // rgba(14,14,16,.82)
    internal static readonly SolidColorBrush PillLine = Frozen(0x24, 255, 255, 255);      // rgba(255,255,255,.14)
    internal static readonly SolidColorBrush WarnLine = Frozen(0x8C, 0xF0, 0xB4, 0x4C);   // rgba(240,180,76,.55)
    internal static readonly SolidColorBrush Ok = Frozen(0xFF, 0x3E, 0xCF, 0x8E);
    internal static readonly SolidColorBrush Accent = Frozen(0xFF, 0xB9, 0xA0, 0xFF);
    internal static readonly SolidColorBrush Game = Frozen(0xFF, 0x2D, 0xD4, 0xBF);
    internal static readonly SolidColorBrush Desktop = Frozen(0xFF, 0x38, 0xBD, 0xF8);
    internal static readonly SolidColorBrush Error = Frozen(0xFF, 0xFF, 0x6B, 0x6B);
    internal static readonly SolidColorBrush Warn = Frozen(0xFF, 0xF0, 0xB4, 0x4C);

    internal static readonly FontFamily Font = new("Segoe UI Variable Text, Segoe UI");

    internal static SolidColorBrush Frozen(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    internal static SolidColorBrush Tint(SolidColorBrush colour, double alpha) =>
        Frozen((byte)Math.Round(alpha * 255), colour.Color.R, colour.Color.G, colour.Color.B);
}

/// <summary>The 16 by 16 icon set of the approved design, as stroke and fill geometry.</summary>
internal static class FeedbackIcons
{
    internal sealed record Icon(string? Stroke, string? Fill = null, double Thickness = 1.5);

    internal static readonly Icon Check = new("M3.5,8.5 L6.5,11.5 L12.5,4.5", Thickness: 2);
    internal static readonly Icon Bolt = new("M9,1.5 L3.5,9 H8 L7,14.5 L12.5,7 H8 Z");
    internal static readonly Icon Pad = new("M4.5,5 H11.5 A3,3 0 0 1 14.4,8.7 L13.7,11.5 A1.6,1.6 0 0 1 10.9,12.1 L9.6,10 H6.4 L5.1,12.1 A1.6,1.6 0 0 1 2.3,11.5 L1.6,8.7 A3,3 0 0 1 4.5,5 Z M5,7 V9 M4,8 H6");
    internal static readonly Icon Display = new("M3,2.5 H13 A1.5,1.5 0 0 1 14.5,4 V9.5 A1.5,1.5 0 0 1 13,11 H3 A1.5,1.5 0 0 1 1.5,9.5 V4 A1.5,1.5 0 0 1 3,2.5 Z M5.5,13.5 H10.5 M8,11 V13.5");
    internal static readonly Icon Stop = new(null, "M5.2,4 H10.8 A1.2,1.2 0 0 1 12,5.2 V10.8 A1.2,1.2 0 0 1 10.8,12 H5.2 A1.2,1.2 0 0 1 4,10.8 V5.2 A1.2,1.2 0 0 1 5.2,4 Z");
    internal static readonly Icon Alert = new("M2,8 A6,6 0 1 0 14,8 A6,6 0 1 0 2,8 Z M8,4.8 V8.6 M8,11 V11.1");
    internal static readonly Icon Info = new("M2,8 A6,6 0 1 0 14,8 A6,6 0 1 0 2,8 Z M8,7.2 V11 M8,5 V5.1");
    internal static readonly Icon Refresh = new("M13.5,8 A5.5,5.5 0 1 1 3,5.5 M3,2 V5.5 H6.5");
    internal static readonly Icon Export = new("M8,10.5 V2.5 M5,5.5 L8,2.5 L11,5.5 M2.5,10 V13.5 H13.5 V10");
    internal static readonly Icon Drive = new("M3,4.5 H13 A1.5,1.5 0 0 1 14.5,6 V10 A1.5,1.5 0 0 1 13,11.5 H3 A1.5,1.5 0 0 1 1.5,10 V6 A1.5,1.5 0 0 1 3,4.5 Z M4,9 H8", "M10.8,8 A0.7,0.7 0 1 0 12.2,8 A0.7,0.7 0 1 0 10.8,8 Z");
    internal static readonly Icon Mic = new("M8,1.8 A2.2,2.2 0 0 1 10.2,4 V7.2 A2.2,2.2 0 0 1 5.8,7.2 V4 A2.2,2.2 0 0 1 8,1.8 Z M3.5,7.8 A4.5,4.5 0 0 0 12.5,7.8 M8,12.3 V14.3");
    internal static readonly Icon Camera = new("M3.6,4 H9 A1.8,1.8 0 0 1 10.8,5.8 V10.2 A1.8,1.8 0 0 1 9,12 H3.6 A1.8,1.8 0 0 1 1.8,10.2 V5.8 A1.8,1.8 0 0 1 3.6,4 Z M10.8,7 L14.2,5 V11 L10.8,9");
    internal static readonly Icon Discord = new(null, "M13,3.6 A11,11 0 0 0 10.2,2.7 L9.85,3.4 A10,10 0 0 0 6.15,3.4 L5.8,2.7 A11,11 0 0 0 3,3.6 C1.3,6.4 0.8,9 1,11.6 A11,11 0 0 0 4.4,13.3 L5.1,12.2 A7,7 0 0 1 4,11.7 L4.3,11.5 A7.9,7.9 0 0 0 11.7,11.5 L12,11.7 L10.9,12.2 L11.6,13.3 A11,11 0 0 0 15,11.6 C15.3,8.6 14.5,6 13,3.6 Z M5.8,10.1 C5.1,10.1 4.6,9.5 4.6,8.7 C4.6,7.9 5.1,7.3 5.8,7.3 C6.5,7.3 7,7.9 7,8.7 C7,9.5 6.5,10.1 5.8,10.1 Z M10.2,10.1 C9.5,10.1 9,9.5 9,8.7 C9,7.9 9.5,7.3 10.2,7.3 C10.9,7.3 11.4,7.9 11.4,8.7 C11.4,9.5 10.9,10.1 10.2,10.1 Z");

    // Settings > Notifications.
    internal static readonly Icon Eye = new("M1.5,8 C1.5,8 4,3.5 8,3.5 C12,3.5 14.5,8 14.5,8 C14.5,8 12,12.5 8,12.5 C4,12.5 1.5,8 1.5,8 Z M6,8 A2,2 0 1 0 10,8 A2,2 0 1 0 6,8 Z");
    internal static readonly Icon Picture = new("M3.5,3 H12.5 A1.5,1.5 0 0 1 14,4.5 V11.5 A1.5,1.5 0 0 1 12.5,13 H3.5 A1.5,1.5 0 0 1 2,11.5 V4.5 A1.5,1.5 0 0 1 3.5,3 Z M4.8,6.5 A1.2,1.2 0 1 0 7.2,6.5 A1.2,1.2 0 1 0 4.8,6.5 Z M2.5,12 L6,8.5 L8.5,11 L10.5,9 L13.5,12");
    internal static readonly Icon Volume = new("M2.5,6 H4.8 L8,3.3 V12.7 L4.8,10 H2.5 Z M10.5,5.8 A3,3 0 0 1 10.5,10.2 M12.4,4 A5.6,5.6 0 0 1 12.4,12");
    internal static readonly Icon Record = new("M2.5,8 A5.5,5.5 0 1 0 13.5,8 A5.5,5.5 0 1 0 2.5,8 Z", "M5.5,8 A2.5,2.5 0 1 0 10.5,8 A2.5,2.5 0 1 0 5.5,8 Z");
    internal static readonly Icon BannerFrame = new("M3,2.5 H13 A1.5,1.5 0 0 1 14.5,4 V12 A1.5,1.5 0 0 1 13,13.5 H3 A1.5,1.5 0 0 1 1.5,12 V4 A1.5,1.5 0 0 1 3,2.5 Z", "M8,9 H12 A1,1 0 0 1 13,10 V11 A1,1 0 0 1 12,12 H8 A1,1 0 0 1 7,11 V10 A1,1 0 0 1 8,9 Z");
    internal static readonly Icon WindowsNotice = new("M3.5,2.5 H12.5 A1.5,1.5 0 0 1 14,4 V12 A1.5,1.5 0 0 1 12.5,13.5 H3.5 A1.5,1.5 0 0 1 2,12 V4 A1.5,1.5 0 0 1 3.5,2.5 Z M8.5,9.5 H12 M8.5,11.5 H11 M9,5 H11.5 A0.5,0.5 0 0 1 12,5.5 V7 A0.5,0.5 0 0 1 11.5,7.5 H9 A0.5,0.5 0 0 1 8.5,7 V5.5 A0.5,0.5 0 0 1 9,5 Z");
    internal static readonly Icon Bell = new("M4,11 V7 A4,4 0 0 1 12,7 V11 L13.2,12.5 H2.8 Z M6.5,14 H9.5");
    internal static readonly Icon Play = new(null, "M4.8,3.2 V12.8 L12.8,8 Z");
    internal static readonly Icon Open = new("M9.5,2.5 H13.5 V6.5 M13.5,2.5 L8,8 M12,9.5 V13.5 H2.5 V4 H6.5");
    internal static readonly Icon Folder = new("M1.8,4.2 C1.8,3.6 2.2,3.2 2.8,3.2 H6.1 L7.6,4.8 H13.2 C13.8,4.8 14.2,5.2 14.2,5.8 V12.7 C14.2,13.3 13.8,13.7 13.2,13.7 H2.8 C2.2,13.7 1.8,13.3 1.8,12.7 Z");

    /// <summary>A fixed-colour icon scaled from the 16-unit artboard. Pass a null brush to
    /// inherit nothing and bind the paths yourself.</summary>
    internal static Viewbox Create(Icon icon, Brush? brush, double size, List<Path>? paths = null)
    {
        var canvas = new Canvas { Width = 16, Height = 16 };
        void Add(string? data, bool fill)
        {
            if (data is null) return;
            var geometry = Geometry.Parse(data);
            geometry.Freeze();
            var path = new Path { Data = geometry };
            if (fill)
            {
                if (brush != null) path.Fill = brush;
                path.Tag = "fill";
            }
            else
            {
                if (brush != null) path.Stroke = brush;
                path.StrokeThickness = icon.Thickness;
                path.StrokeLineJoin = PenLineJoin.Round;
                path.StrokeStartLineCap = path.StrokeEndLineCap = PenLineCap.Round;
            }
            canvas.Children.Add(path);
            paths?.Add(path);
        }
        Add(icon.Stroke, false);
        Add(icon.Fill, true);
        return new Viewbox { Width = size, Height = size, Child = canvas };
    }
}

/// <summary>Recorder and in-app job/storage banner designs. Historical proposed identifiers
/// are retained for source compatibility; job/storage notices are driven by the live shell.</summary>
internal enum BannerKind
{
    Saved, ReplayEnabled, GameStarted, DesktopStarted, DesktopStopped, Failed, Inactive,
    Interrupted, Recovered, ProposedJobDone, ProposedJobFailed, ProposedLowSpace,
    JobProgress, JobCancelled, JobAttention, CriticalSpace, SaveAccepted
}

// Non-save event examples for the explicit display preview. Canonical titles select the real renderer;
// wording identifies the sample rather than alleging a recorder state change.
internal sealed record FeedbackEventPreview(string Title,string Message,bool Success=true,bool Critical=false)
{
    internal static FeedbackEventPreview? For(BannerKind kind)=>kind switch
    {
        BannerKind.GameStarted=>new("Game recording started","Preview only: example game, 1920 x 1080, 60 fps"),
        BannerKind.DesktopStarted=>new("Desktop recording started","Preview only: example display, manual desktop capture"),
        BannerKind.DesktopStopped=>new("Desktop recording stopped","Preview only: manual desktop capture has ended"),
        BannerKind.Failed=>new("Clip not saved","Preview only: the replay buffer is unavailable",false),
        BannerKind.Inactive=>new("No active recording","Preview only: turn instant replay on, then save a clip",false),
        BannerKind.Interrupted=>new($"{AppProfile.Name} recording interrupted","Preview only: capture interruption and retry",false,true),
        BannerKind.Recovered=>new($"{AppProfile.Name} recording restored","Preview only: capture resumed on an authorized display",true,true),
        _=>null,
    };
}

internal sealed record BannerStyle(SolidColorBrush Colour, FeedbackIcons.Icon Icon, string? Source = null,
    SolidColorBrush? SourceColour = null, bool Problem = false)
{
    internal static BannerStyle For(BannerKind kind) => kind switch
    {
        BannerKind.Saved => new(FeedbackPalette.Ok, FeedbackIcons.Check),
        BannerKind.SaveAccepted => new(FeedbackPalette.Accent, FeedbackIcons.Bolt),
        BannerKind.ReplayEnabled => new(FeedbackPalette.Accent, FeedbackIcons.Bolt),
        BannerKind.GameStarted => new(FeedbackPalette.Game, FeedbackIcons.Pad, "Game", FeedbackPalette.Game),
        BannerKind.DesktopStarted => new(FeedbackPalette.Desktop, FeedbackIcons.Display, "Desktop", FeedbackPalette.Desktop),
        BannerKind.DesktopStopped => new(FeedbackPalette.Term, FeedbackIcons.Stop, "Desktop", FeedbackPalette.Desktop),
        BannerKind.Failed or BannerKind.Interrupted => new(FeedbackPalette.Error, FeedbackIcons.Alert, Problem: true),
        BannerKind.Inactive => new(FeedbackPalette.Warn, FeedbackIcons.Info),
        BannerKind.Recovered => new(FeedbackPalette.Ok, FeedbackIcons.Refresh),
        BannerKind.ProposedJobDone => new(FeedbackPalette.Ok, FeedbackIcons.Export),
        BannerKind.ProposedJobFailed => new(FeedbackPalette.Error, FeedbackIcons.Export, Problem: true),
        BannerKind.ProposedLowSpace => new(FeedbackPalette.Warn, FeedbackIcons.Drive),
        BannerKind.JobProgress => new(FeedbackPalette.Accent, FeedbackIcons.Export),
        BannerKind.JobCancelled => new(FeedbackPalette.Term, FeedbackIcons.Stop),
        BannerKind.JobAttention => new(FeedbackPalette.Warn, FeedbackIcons.Alert),
        BannerKind.CriticalSpace => new(FeedbackPalette.Error, FeedbackIcons.Drive, Problem: true),
        _ => new(FeedbackPalette.Accent, FeedbackIcons.Info),
    };

    /// <summary>The recorder host passes titles, not event values, to the renderer. These are the
    /// complete sets produced by ClipFeedback.From, the capture alerts and the settings previews.</summary>
    internal static BannerKind KindFor(string title, bool success) => title switch
    {
        "Clip Saved" or "Clip Saved (preview)" or "Clip saved" or "Clip saved (preview)" => BannerKind.Saved,
        "Saving clip" => BannerKind.SaveAccepted,
        "Instant replay enabled" => BannerKind.ReplayEnabled,
        "Game recording started" => BannerKind.GameStarted,
        "Desktop recording started" => BannerKind.DesktopStarted,
        "Desktop recording stopped" => BannerKind.DesktopStopped,
        "Clip not saved" => BannerKind.Failed,
        "No active recording" => BannerKind.Inactive,
        "QuickClip recording interrupted" or "Muninn recording interrupted" => BannerKind.Interrupted,
        "QuickClip recording restored" or "Muninn recording restored" => BannerKind.Recovered,
        _ => success ? BannerKind.ReplayEnabled : BannerKind.Failed,
    };
}

/// <summary>The V2.2 banner at its 72-DIP reference size. Callers apply size/72 as a layout
/// scale and own opacity. Local drawing only: opens no window, file, device or capture.</summary>
internal sealed class NotificationBanner : Grid
{
    internal const double MaximumWidth = 380;
    private readonly ScaleTransform _remaining = new(1, 1);
    private readonly Border _surface = new();
    private readonly Border _timer = new();
    private readonly Border _shadow = new();

    private readonly StackPanel words = new();
    internal void AddContent(UIElement element) => words.Children.Add(element);
    internal BannerKind Kind { get; }
    internal bool Detailed { get; }

    internal NotificationBanner(BannerKind kind, ClipOverlayOptions options, string title,
        ClipNotificationDetails? details, string? error, bool themed = false)
    {
        Kind = kind;
        var style = BannerStyle.For(kind);
        // Detail rows describe a saved clip; every other event is the compact line.
        Detailed = options.Style == OverlayStyle.Detailed && error == null && details != null && kind == BannerKind.Saved;
        bool compact = !Detailed;
        // The everyday banner is a pill; the Detailed style keeps its card and table.
        double radius = compact ? PillRadius : 12;
        MinWidth = compact ? 180 : 260;
        MaxWidth = MaximumWidth;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
        System.Windows.Documents.TextElement.SetFontFamily(this, FeedbackPalette.Font);
        System.Windows.Automation.AutomationProperties.SetName(this, title);

        // Outer shadow only. Clipping out the interior keeps the translucent surface at .94.
        _shadow.CornerRadius = new CornerRadius(radius);
        _shadow.Background = Brushes.Black;
        _shadow.IsHitTestVisible = false;
        _shadow.Effect = new DropShadowEffect { BlurRadius = 32, ShadowDepth = 12, Direction = 270, Opacity = .45, Color = Colors.Black };
        Children.Add(_shadow);

        _surface.CornerRadius = new CornerRadius(radius);
        _surface.BorderThickness = new Thickness(1);
        _surface.Background = FeedbackPalette.Surface;
        _surface.BorderBrush = style.Problem ? FeedbackPalette.ProblemLine : FeedbackPalette.Hairline;
        // The hairline is inside the design's padding, so one DIP of it comes out of each side.
        _surface.Padding = compact ? new Thickness(7, 7, 23, 7) : new Thickness(11, 11, 13, 11);
        Children.Add(_surface);

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _surface.Child = content;
        // A warning turns the circle amber, so a short or untransferred clip is seen at a glance.
        bool warned = kind == BannerKind.Saved && details is { } saved &&
            (saved.Partial != null || saved.Pending || saved.StorageWarning != null);
        var colour = warned && compact ? FeedbackPalette.Warn : style.Colour;
        var ink = compact ? FeedbackPalette.PillInk : style.Colour;
        double tile = compact ? 40 : 32;
        var iconPaths = new List<Path>();
        var icon = new Border
        {
            Width = tile, Height = tile, CornerRadius = new CornerRadius(compact ? tile / 2 : 9),
            Background = compact ? colour : FeedbackPalette.Tint(colour, .18), Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = compact ? VerticalAlignment.Center : VerticalAlignment.Top,
            Child = FeedbackIcons.Create(style.Icon, ink, compact ? 22 : 18, iconPaths),
        };
        content.Children.Add(icon);

        SetColumn(words, 1);
        content.Children.Add(words);
        if (compact) words.VerticalAlignment = VerticalAlignment.Center;
        // Short headings; the live titles still name the event to Windows and assistive tools.
        string shown = kind == BannerKind.Saved && title == "Clip Saved" ? "Clip saved"
            : kind == BannerKind.GameStarted && details?.Game != null ? "Recording" : title;
        var heading = Line(shown, compact ? 16 : 14, FeedbackPalette.Text, compact ? 20 : 18, FontWeights.SemiBold);
        if (!compact && style.Source is { } source)
        {
            var row = new DockPanel { HorizontalAlignment = HorizontalAlignment.Left };
            var tag = Line(source.ToUpperInvariant(), 10, style.SourceColour ?? FeedbackPalette.Meta, 18, FontWeights.Bold);
            tag.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(tag, Dock.Right);
            row.Children.Add(tag);
            row.Children.Add(heading);
            words.Children.Add(row);
        }
        else words.Children.Add(heading);

        if (themed)
        {
            _surface.SetResourceReference(Border.BackgroundProperty,"Raised");
            _surface.SetResourceReference(Border.BorderBrushProperty,style.Problem?"Err":
                kind is BannerKind.ProposedLowSpace or BannerKind.JobAttention?"Warn":"Line2");
            heading.SetResourceReference(TextBlock.ForegroundProperty,"Fg1");
            string themeInk=kind switch
            {
                BannerKind.ProposedJobDone=>"Ok",
                BannerKind.ProposedJobFailed or BannerKind.CriticalSpace=>"Err",
                BannerKind.ProposedLowSpace or BannerKind.JobAttention=>"Warn",
                BannerKind.JobCancelled=>"Fg2",
                _=>"AccentFg"
            };
            foreach(var path in iconPaths)
                path.SetResourceReference(Equals(path.Tag,"fill")?Path.FillProperty:Path.StrokeProperty,themeInk);
            if (compact) icon.Background = System.Windows.Media.Brushes.Transparent;
        }
        if (error != null)
        {
            var message=Meta(error);
            if(compact&&style.Problem)message.Foreground=FeedbackPalette.Error;
            if(themed)message.SetResourceReference(TextBlock.ForegroundProperty,"Fg2");
            words.Children.Add(message);
        }
        else if (details != null && Detailed)
            AddDetails(words, options, details);
        else if (details != null && !(warned && compact) && PillLines(details, options) is { Length: > 0 } lines)
        {
            // The shortcut is drawn as a key only when it is the shown hotkey segment.
            var summary = Segments(lines, options.ShowHotkey ? details.Hotkey : null);
            summary.MaxHeight = 51;
            words.Children.Add(summary);
        }
        if (kind == BannerKind.Saved && details != null)
        {
            AddWarning(details.Partial);
            if (details.Pending) AddWarning(CopyText.Get("Pending"));
            AddWarning(details.StorageWarning);
        }

        void AddWarning(string? warning)
        {
            if (warning == null) return;
            var message = Meta(warning);
            message.Foreground = FeedbackPalette.Warn;
            words.Children.Add(message);
        }

        _timer.Height = 2;
        _timer.Background = style.Colour;
        // Keep the countdown on the pill's straight edge.
        if (compact) _timer.Margin = new Thickness(PillRadius, 0, PillRadius, 0);
        _timer.Opacity = .75;
        _timer.Visibility = Visibility.Collapsed;
        _timer.VerticalAlignment = VerticalAlignment.Bottom;
        _timer.RenderTransform = _remaining;
        var track = new Grid { IsHitTestVisible = false };
        track.Children.Add(_timer);
        Children.Add(track);

        SizeChanged += (_, e) =>
        {
            var bounds = new Rect(e.NewSize);
            double corner = Math.Min(radius, bounds.Height / 2);
            var inner = new RectangleGeometry(bounds, corner, corner);
            track.Clip = inner;
            var outer = new RectangleGeometry(new Rect(-64, -64, bounds.Width + 128, bounds.Height + 128));
            _shadow.Clip = new CombinedGeometry(GeometryCombineMode.Exclude, outer, inner);
        };
    }

    internal const double PillRadius = 28;

    // "1:00 · 1080p · 60 fps": the recorder's fuller wording, shortened for a glance.
    private static string[] PillLines(ClipNotificationDetails details, ClipOverlayOptions options) => (details with
    {
        Duration = details.Duration is ['0', _, ':', ..] padded ? padded[1..] : details.Duration,
        Resolution = details.Resolution?.Split('×') is [_, var height] ? height.Trim() + "p" : details.Resolution,
        Fps = details.Fps?.Replace("FPS", "fps", StringComparison.Ordinal),
    }).Lines(options);

    // As in the design, a banner that has to wrap takes the full maximum width instead of
    // shrinking to its widest wrapped line.
    protected override Size MeasureOverride(Size constraint)
    {
        double natural = base.MeasureOverride(new Size(double.PositiveInfinity, double.PositiveInfinity)).Width;
        double width = Math.Min(Math.Clamp(natural, MinWidth, MaxWidth), constraint.Width);
        var size = base.MeasureOverride(new Size(width, constraint.Height));
        return new Size(width, size.Height);
    }

    internal Brush AccentColour => _timer.Background;
    internal Brush Outline => _surface.BorderBrush;
    internal double Remaining => _remaining.ScaleX;
    internal bool TimerRunning => _remaining.HasAnimatedProperties;
    internal bool TimerShown => _timer.Visibility == Visibility.Visible;

    /// <summary>Remaining on-screen time, shown only while the banner is timed. With Windows
    /// animations off the bar stays full and still. A zero duration removes it.</summary>
    internal void StartTimer(TimeSpan duration, bool animate)
    {
        _remaining.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _remaining.ScaleX = 1;
        _timer.Visibility = duration > TimeSpan.Zero ? Visibility.Visible : Visibility.Collapsed;
        if (!animate || duration <= TimeSpan.Zero) return;
        var drain = new DoubleAnimation(1, 0, duration);
        // A two-DIP bar over a game does not need display-rate composition.
        Timeline.SetDesiredFrameRate(drain, 30);
        _remaining.BeginAnimation(ScaleTransform.ScaleXProperty, drain);
    }

    private static TextBlock Line(string value, double size, Brush brush, double height, FontWeight? weight = null) => new()
    {
        Text = value, FontSize = size, Foreground = brush, FontWeight = weight ?? FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
        LineHeight = height, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
    };

    private static TextBlock Meta(string value)
    {
        var text = Line(value, 12, FeedbackPalette.Meta, 17);
        text.Margin = new Thickness(0, 2, 0, 0);
        return text;
    }

    private static TextBlock Segments(string[] segments, string? key)
    {
        var text = Meta("");
        // A key chip is a hair taller than a text line.
        text.LineStackingStrategy = LineStackingStrategy.MaxHeight;
        for (int i = 0; i < segments.Length; i++)
        {
            if (i > 0)
            {
                text.Inlines.Add(new Run(" "));
                text.Inlines.Add(new Run("·") { Foreground = FeedbackPalette.Separator });
                text.Inlines.Add(new Run(" "));
            }
            if (key != null && string.Equals(segments[i], key, StringComparison.OrdinalIgnoreCase))
                text.Inlines.Add(new InlineUIContainer(Key(segments[i])) { BaselineAlignment = BaselineAlignment.Center });
            else text.Inlines.Add(new Run(segments[i]));
        }
        System.Windows.Automation.AutomationProperties.SetName(text, string.Join(" · ", segments));
        return text;
    }

    private static Border Key(string value) => new()
    {
        Height = 17, CornerRadius = new CornerRadius(4), Background = FeedbackPalette.KeyFill,
        BorderBrush = FeedbackPalette.KeyLine, BorderThickness = new Thickness(1), Padding = new Thickness(4, 0, 4, 0),
        HorizontalAlignment = HorizontalAlignment.Left,
        Child = new TextBlock
        {
            Text = value, FontSize = 11, Foreground = FeedbackPalette.Text, VerticalAlignment = VerticalAlignment.Center,
        },
    };

    private static void AddDetails(Panel words, ClipOverlayOptions options, ClipNotificationDetails details)
    {
        if (options.ShowTitle && !string.IsNullOrWhiteSpace(details.Title)) words.Children.Add(Meta(details.Title));
        var fields = new (string Label, string? Value, bool Key)[]
        {
            ("Game", options.ShowGame ? details.Game : null, false),
            ("Source", options.ShowSource ? details.Source : null, false),
            ("Duration", options.ShowDuration ? details.Duration : null, false),
            ("Resolution", options.ShowResolution ? details.Resolution : null, false),
            ("Frame rate", options.ShowFps ? details.Fps : null, false),
            ("Shortcut", options.ShowHotkey ? details.Hotkey : null, true),
        }.Where(field => !string.IsNullOrWhiteSpace(field.Value)).ToArray();
        if (fields.Length == 0) return;
        var table = new Grid { Margin = new Thickness(0, 9, 0, 0) };
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < fields.Length; i++)
        {
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var term = Line(fields[i].Label, 12, FeedbackPalette.Term, 17);
            term.Margin = new Thickness(0, i > 0 ? 3 : 0, 14, 0);
            SetRow(term, i);
            table.Children.Add(term);
            FrameworkElement value = fields[i].Key ? Key(fields[i].Value!) : Line(fields[i].Value!, 12, FeedbackPalette.Text, 17);
            value.Margin = new Thickness(0, i > 0 ? 3 : 0, 0, 0);
            SetRow(value, i);
            SetColumn(value, 1);
            table.Children.Add(value);
        }
        words.Children.Add(table);
    }
}

/// <summary>Entrance and exit of the on-screen feedback: 180 ms in on cubic-bezier(.2,.8,.2,1),
/// 160 ms out, never more than 12 DIP of travel. Pure timing plus the animations built from it.
/// Image frame playback is a separate clock.</summary>
internal static class FeedbackMotion
{
    internal const double EnterSeconds = .18, ExitSeconds = .16, MaximumTravel = 12, ExitTravel = 4;
    internal const double GrowFrom = .92, SoftPopFrom = .85, LiftTravel = 10, RippleSeconds = .6, RippleSpread = 10;

    internal static (double EnterEnd, double ExitStart, double End) Timing(double seconds)
    {
        double enter = Math.Min(EnterSeconds, seconds / 3);
        return (enter, Math.Max(enter, seconds - ExitSeconds), seconds);
    }

    internal static KeySpline Entrance => new(.2, .8, .2, 1);
    internal static KeySpline Exit => new(.42, 0, 1, 1);

    /// <summary>Where a sliding surface starts, relative to rest: from its anchored edge.</summary>
    internal static Vector SlideVector(OverlayAnchor anchor)
    {
        int column = (int)anchor % 3, row = (int)anchor / 3;
        if (column == 0) return new(-MaximumTravel, 0);
        if (column == 2) return new(MaximumTravel, 0);
        return row switch
        {
            0 => new(0, -MaximumTravel),
            2 => new(0, MaximumTravel),
            _ => new(0, 0), // Centre has no edge; Normalize() selects Grow.
        };
    }

    internal static Vector EnterOffset(OverlayAnimation animation, OverlayAnchor anchor) => animation switch
    {
        OverlayAnimation.Slide => SlideVector(anchor),
        OverlayAnimation.Lift => new(0, LiftTravel),
        _ => new(0, 0),
    };

    internal static double EnterScale(OverlayAnimation animation) => animation switch
    {
        OverlayAnimation.Grow => GrowFrom,
        OverlayAnimation.SoftPop => SoftPopFrom,
        _ => 1,
    };

    /// <summary>One value over the whole on-screen life: enter, hold, leave.</summary>
    internal static DoubleAnimationUsingKeyFrames Life(double from, double rest, double leave, double seconds,
        KeySpline? entrance = null)
    {
        var (enterEnd, exitStart, end) = Timing(seconds);
        var motion = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(end) };
        motion.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        motion.KeyFrames.Add(new SplineDoubleKeyFrame(rest, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(enterEnd)), entrance ?? Entrance));
        motion.KeyFrames.Add(new DiscreteDoubleKeyFrame(rest, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(exitStart))));
        motion.KeyFrames.Add(new SplineDoubleKeyFrame(leave, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(end)), Exit));
        return motion;
    }

    /// <summary>Applies the configured motion to one surface. SoftPop overshoots slightly; Ripple
    /// fades in here and its ring is the caller's.</summary>
    internal static void Play(FrameworkElement surface, OverlayAnimation animation, OverlayAnchor anchor,
        double opacity, double seconds)
    {
        var scale = new ScaleTransform(1, 1);
        var enter = new TranslateTransform();
        var leave = new TranslateTransform();
        var transforms = new TransformGroup();
        transforms.Children.Add(scale);
        transforms.Children.Add(enter);
        transforms.Children.Add(leave);
        surface.RenderTransformOrigin = new Point(.5, .5);
        surface.RenderTransform = transforms;
        surface.BeginAnimation(UIElement.OpacityProperty, Life(0, opacity, 0, seconds));
        var offset = EnterOffset(animation, anchor);
        if (offset.X != 0) enter.BeginAnimation(TranslateTransform.XProperty, Life(offset.X, 0, 0, seconds));
        if (offset.Y != 0) enter.BeginAnimation(TranslateTransform.YProperty, Life(offset.Y, 0, 0, seconds));
        double from = EnterScale(animation);
        if (from != 1)
        {
            var grow = Life(from, 1, 1, seconds, animation == OverlayAnimation.SoftPop ? new KeySpline(.3, .9, .4, 1) : null);
            if (animation == OverlayAnimation.SoftPop)
            {
                var (enterEnd, _, _) = Timing(seconds);
                grow.KeyFrames.Insert(1, new SplineDoubleKeyFrame(1.025,
                    KeyTime.FromTimeSpan(TimeSpan.FromSeconds(enterEnd * .7)), Entrance));
            }
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        }
        leave.BeginAnimation(TranslateTransform.YProperty, Life(0, 0, ExitTravel, seconds));
    }
}
