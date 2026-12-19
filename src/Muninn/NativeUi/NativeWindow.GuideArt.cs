using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Muninn.NativeUi;

/// <summary>
/// Places children along a time span: each child has a start and end fraction (0..1). A child whose end is not after
/// its start is a point (an axis label or gridline) and is centred on its start, kept inside the panel.
/// </summary>
internal sealed class GuideTimePanel : Panel
{
    internal static readonly DependencyProperty StartProperty = DependencyProperty.RegisterAttached("Start", typeof(double),
        typeof(GuideTimePanel), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsParentArrange));
    internal static readonly DependencyProperty EndProperty = DependencyProperty.RegisterAttached("End", typeof(double),
        typeof(GuideTimePanel), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsParentArrange));

    internal static T At<T>(T element, double start, double end = double.NaN) where T : UIElement
    {
        element.SetValue(StartProperty, Math.Clamp(start, 0, 1));
        element.SetValue(EndProperty, double.IsNaN(end) ? 0.0 : Math.Clamp(end, 0, 1));
        return element;
    }

    private static (double Start, double End) Span(UIElement child) =>
        ((double)child.GetValue(StartProperty), (double)child.GetValue(EndProperty));

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? 600 : available.Width, height = 0;
        foreach (UIElement child in InternalChildren)
        {
            var (start, end) = Span(child);
            child.Measure(new Size(end > start ? (end - start) * width : double.PositiveInfinity, available.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(double.IsInfinity(available.Width) ? 0 : available.Width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        foreach (UIElement child in InternalChildren)
        {
            var (start, end) = Span(child);
            if (end > start)
            {
                child.Arrange(new Rect(start * final.Width, 0, (end - start) * final.Width, final.Height));
                continue;
            }
            double w = Math.Min(child.DesiredSize.Width, final.Width);
            double x = Math.Clamp(start * final.Width - w / 2, 0, Math.Max(0, final.Width - w));
            child.Arrange(new Rect(x, 0, w, final.Height));
        }
        return final;
    }
}

/// <summary>
/// Tiles joined by arrows, left to right while every tile fits its minimum width, otherwise stacked top to bottom
/// with downward arrows. Tiles without arrows form a balanced grid instead (four tiles become two by two), so
/// 200% text and narrow windows never clip or scroll sideways.
/// </summary>
internal sealed class GuideFlowPanel : Panel
{
    internal double MinTileWidth { get; init; } = 150;
    internal bool Arrows { get; init; } = true;
    private const double Gap = 8;
    private int columns = 1;

    private UIElement[] TileChildren => InternalChildren.Cast<UIElement>().Where(c => c is not GuideArrow).ToArray();
    private GuideArrow[] ArrowChildren => InternalChildren.OfType<GuideArrow>().ToArray();
    private double ArrowSlot => GuideArrow.Length + 2 * Gap;

    private int Columns(double width, int tiles)
    {
        if (Arrows) return (width - (tiles - 1) * ArrowSlot) / tiles >= MinTileWidth ? tiles : 1;
        int fit = Math.Clamp((int)((width + Gap) / (MinTileWidth + Gap)), 1, tiles);
        while (fit > 1 && tiles % fit != 0 && fit != tiles) fit--;
        return fit;
    }

    private double TileWidth(double width, int tiles) => Arrows
        ? (columns == 1 ? width : (width - (tiles - 1) * ArrowSlot) / tiles)
        : (width - (columns - 1) * Gap) / columns;

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? 900 : available.Width;
        var tiles = TileChildren;
        columns = Columns(width, Math.Max(1, tiles.Length));
        double tileWidth = TileWidth(width, Math.Max(1, tiles.Length));
        foreach (var tile in tiles) tile.Measure(new Size(tileWidth, double.PositiveInfinity));
        foreach (var arrow in ArrowChildren)
        {
            arrow.Down = columns == 1;
            arrow.Visibility = Arrows ? Visibility.Visible : Visibility.Collapsed;
            arrow.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        }
        double height = 0;
        if (Arrows && columns > 1) height = tiles.Max(t => t.DesiredSize.Height);
        else if (Arrows) height = tiles.Sum(t => t.DesiredSize.Height) + ArrowChildren.Sum(a => a.DesiredSize.Height + 2 * Gap);
        else
            for (int row = 0; row * columns < tiles.Length; row++)
                height += tiles.Skip(row * columns).Take(columns).Max(t => t.DesiredSize.Height) + (row > 0 ? Gap : 0);
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var tiles = TileChildren;
        double tileWidth = TileWidth(final.Width, Math.Max(1, tiles.Length));
        if (!Arrows)
        {
            double top = 0;
            for (int row = 0; row * columns < tiles.Length; row++)
            {
                var line = tiles.Skip(row * columns).Take(columns).ToArray();
                double h = line.Max(t => t.DesiredSize.Height);
                for (int i = 0; i < line.Length; i++) line[i].Arrange(new Rect(i * (tileWidth + Gap), top, tileWidth, h));
                top += h + Gap;
            }
            return final;
        }
        double x = 0, y = 0;
        foreach (UIElement child in InternalChildren)
        {
            bool arrow = child is GuideArrow;
            if (columns > 1)
            {
                double w = arrow ? ArrowSlot : tileWidth;
                child.Arrange(new Rect(x, 0, w, final.Height));
                x += w;
            }
            else
            {
                double h = child.DesiredSize.Height + (arrow ? 2 * Gap : 0);
                child.Arrange(new Rect(0, y, final.Width, h));
                y += h;
            }
        }
        return final;
    }
}

/// <summary>A decorative flow arrow drawn in a theme ink; it points down when its flow is stacked.</summary>
internal sealed class GuideArrow : FrameworkElement
{
    internal const double Length = 26;
    internal static readonly DependencyProperty InkProperty = DependencyProperty.Register(nameof(Ink), typeof(Brush), typeof(GuideArrow),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    private bool down;

    internal GuideArrow()
    {
        IsHitTestVisible = false;
        Focusable = false;
        SetResourceReference(InkProperty, "Fg3");
    }

    internal Brush? Ink { get => (Brush?)GetValue(InkProperty); set => SetValue(InkProperty, value); }

    internal bool Down
    {
        get => down;
        set { if (down != value) { down = value; InvalidateMeasure(); InvalidateVisual(); } }
    }

    protected override Size MeasureOverride(Size available) => down ? new Size(14, Length) : new Size(Length, 14);

    protected override void OnRender(DrawingContext dc)
    {
        if (Ink == null) return;
        var pen = new Pen(Ink, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        double cx = ActualWidth / 2, cy = ActualHeight / 2, half = Length / 2 - 2;
        if (down)
        {
            dc.DrawLine(pen, new Point(cx, cy - half), new Point(cx, cy + half));
            dc.DrawLine(pen, new Point(cx - 5, cy + half - 5), new Point(cx, cy + half));
            dc.DrawLine(pen, new Point(cx + 5, cy + half - 5), new Point(cx, cy + half));
        }
        else
        {
            dc.DrawLine(pen, new Point(cx - half, cy), new Point(cx + half, cy));
            dc.DrawLine(pen, new Point(cx + half - 5, cy - 5), new Point(cx + half, cy));
            dc.DrawLine(pen, new Point(cx + half - 5, cy + 5), new Point(cx + half, cy));
        }
    }
}

/// <summary>One labelled row of a guide timeline.</summary>
internal sealed record GuideLane(string Label, string LabelInk, params GuideSegment[] Segments);

/// <summary>A span on a guide timeline, as fractions of the whole. Solid segments are filled; others are tinted.</summary>
internal sealed record GuideSegment(double Start, double End, string Text, string Ink, bool Solid, string? Detail = null);

/// <summary>
/// The guides' illustration kit, in the style of the README art: rounded panels, uppercase eyebrows, a time axis with
/// dashed gridlines, filled or tinted spans, and outlined tiles joined by arrows. Every colour is a theme token, so
/// light, dark, custom and high-contrast themes restyle the art with the rest of the app.
/// </summary>
public partial class NativeWindow
{
    /// <summary>Text on a filled span: the accent has its own foreground; other fills use the page colour.</summary>
    private static string OnFill(string ink) => ink == "Accent" ? "OnAccent" : "Sunken";

    private static TextBlock GuideEyebrow(string text, string ink = "Fg3")
    {
        var block = T(text.ToUpper(GuideText.Ui), 11, ink, true);
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }

    private static TextBlock GuideCaption(string text, string ink = "Fg3", double size = 12)
    {
        var block = T(text, size, ink);
        block.TextWrapping = TextWrapping.Wrap;
        block.TextTrimming = TextTrimming.None;
        return block;
    }

    /// <summary>The rounded illustration panel with an eyebrow on the left and an optional coloured note on the right.</summary>
    private static Border GuideArt(string eyebrow, string? note, string noteInk, params UIElement[] content)
    {
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        if (note != null)
        {
            var right = GuideEyebrow(note, noteInk);
            right.Margin = new Thickness(12, 0, 0, 0);
            right.TextAlignment = TextAlignment.Right;
            DockPanel.SetDock(right, Dock.Right);
            head.Children.Add(right);
        }
        head.Children.Add(GuideEyebrow(eyebrow));
        var stack = new StackPanel();
        stack.Children.Add(head);
        foreach (var part in content) stack.Children.Add(part);
        var art = new Border
        {
            Child = stack, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 16, 18, 18), Margin = new Thickness(0, 10, 0, 12),
        };
        Res(art, Border.BackgroundProperty, "Sunken");
        Res(art, Border.BorderBrushProperty, "Line");
        return art;
    }

    /// <summary>An outlined tile: icon, coloured title, one strong line and an optional quiet detail.</summary>
    private static Border GuideTile(string icon, string title, string line, string? detail, string ink)
    {
        var stack = new StackPanel();
        var glyph = new VIcon(icon, 26) { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) };
        glyph.SetResourceReference(VIcon.InkProperty, ink);
        stack.Children.Add(glyph);
        stack.Children.Add(GuideCaption(title, ink, 16));
        ((TextBlock)stack.Children[^1]).FontWeight = FontWeights.SemiBold;
        var main = GuideCaption(line, "Fg1", 13);
        main.FontWeight = FontWeights.SemiBold;
        main.Margin = new Thickness(0, 2, 0, 0);
        stack.Children.Add(main);
        if (detail != null) stack.Children.Add(GuideCaption(detail));
        var tile = new Border
        {
            Child = stack, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1.2), Padding = new Thickness(14, 12, 14, 14),
        };
        Res(tile, Border.BackgroundProperty, "Raised");
        Res(tile, Border.BorderBrushProperty, ink);
        return tile;
    }

    private static GuideFlowPanel GuideFlow(params FrameworkElement[] tiles) => GuideFlow(150, tiles);

    private static GuideFlowPanel GuideFlow(double minTile, params FrameworkElement[] tiles) => GuideTiles(minTile, true, tiles);

    /// <summary>Independent tiles side by side: the same responsive layout as a flow, with a gap instead of arrows.</summary>
    private static GuideFlowPanel GuideSideBySide(params FrameworkElement[] tiles) => GuideTiles(150, false, tiles);

    private static GuideFlowPanel GuideSideBySide(double minTile, params FrameworkElement[] tiles) => GuideTiles(minTile, false, tiles);

    private static GuideFlowPanel GuideTiles(double minTile, bool arrows, FrameworkElement[] tiles)
    {
        var flow = new GuideFlowPanel { MinTileWidth = minTile, Arrows = arrows };
        for (int i = 0; i < tiles.Length; i++)
        {
            if (i > 0 && arrows) flow.Children.Add(new GuideArrow());
            flow.Children.Add(tiles[i]);
        }
        return flow;
    }

    /// <summary>A filled or tinted span with its label inside, as on the README timelines.</summary>
    private static FrameworkElement GuidePill(string text, string ink, bool solid, string? detail = null)
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var label = GuideCaption(text, solid ? OnFill(ink) : "Fg1", 12.5);
        label.FontWeight = FontWeights.SemiBold;
        label.TextAlignment = TextAlignment.Center;
        words.Children.Add(label);
        if (detail != null)
        {
            var quiet = GuideCaption(detail, solid ? OnFill(ink) : ink, 11.5);
            quiet.TextAlignment = TextAlignment.Center;
            words.Children.Add(quiet);
        }
        var face = new Border
        {
            Child = words, CornerRadius = new CornerRadius(7), MinHeight = 30, Padding = new Thickness(8, 4, 8, 4),
            BorderThickness = new Thickness(solid ? 0 : 1.5),
        };
        AutomationProperties.SetName(face, detail == null ? text : GuideText.Format("guide.art.pill", text, detail));
        if (solid)
        {
            Res(face, Border.BackgroundProperty, ink);
            return face;
        }
        Res(face, Border.BorderBrushProperty, ink);
        // A tint of the same token keeps the span readable in every theme and collapses to the system colour in high contrast.
        var tint = new Border { CornerRadius = new CornerRadius(7), Opacity = 0.18 };
        Res(tint, Border.BackgroundProperty, ink);
        var layered = new Grid();
        layered.Children.Add(tint);
        layered.Children.Add(face);
        return layered;
    }

    /// <summary>
    /// A labelled time axis with dashed gridlines and lanes of spans. Wide layouts put lane labels on the left like the
    /// README; narrow layouts put each label above its lane so the spans keep their width.
    /// </summary>
    private static FrameworkElement GuideTimeline((double At, string Label)[] ticks, params GuideLane[] lanes)
    {
        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var axis = new GuideTimePanel { Margin = new Thickness(0, 0, 0, 6) };
        var grid = new GuideTimePanel();
        foreach (var (at, label) in ticks)
        {
            axis.Children.Add(GuideTimePanel.At(GuideCaption(label, "Fg3", 11.5), at));
            var line = new Line { Y1 = 0, Y2 = 1, Stretch = Stretch.Fill, StrokeThickness = 1, StrokeDashArray = [3, 3], Width = 1 };
            Res(line, Shape.StrokeProperty, "Line");
            grid.Children.Add(GuideTimePanel.At(line, at));
        }
        var labels = new List<TextBlock>();
        var tracks = new List<GuideTimePanel>();
        foreach (var lane in lanes)
        {
            var name = GuideCaption(lane.Label, lane.LabelInk, 13);
            name.FontWeight = FontWeights.SemiBold;
            name.VerticalAlignment = VerticalAlignment.Center;
            name.MaxWidth = 120;
            labels.Add(name);
            var track = new GuideTimePanel { Margin = new Thickness(0, 4, 0, 4) };
            foreach (var segment in lane.Segments)
            {
                var span = GuidePill(segment.Text, segment.Ink, segment.Solid, segment.Detail);
                span.MinHeight = 44; // every lane is one height, with or without a detail line
                track.Children.Add(GuideTimePanel.At(span, segment.Start, segment.End));
            }
            tracks.Add(track);
        }
        bool? wide = null;
        void Layout(bool asWide)
        {
            if (wide == asWide) return;
            wide = asWide;
            root.Children.Clear();
            root.RowDefinitions.Clear();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(axis, 1);
            root.Children.Add(axis);
            int row = 1;
            for (int i = 0; i < lanes.Length; i++)
            {
                labels[i].Margin = asWide ? new Thickness(0, 0, 14, 0) : new Thickness(0, 6, 0, 0);
                if (!asWide)
                {
                    root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    Grid.SetRow(labels[i], row++);
                    Grid.SetColumn(labels[i], 1);
                }
                root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                if (asWide) { Grid.SetRow(labels[i], row); Grid.SetColumn(labels[i], 0); }
                Grid.SetRow(tracks[i], row++);
                Grid.SetColumn(tracks[i], 1);
                root.Children.Add(labels[i]);
                root.Children.Add(tracks[i]);
            }
            Grid.SetRow(grid, 1);
            Grid.SetRowSpan(grid, Math.Max(1, row - 1));
            Grid.SetColumn(grid, 1);
            Panel.SetZIndex(grid, -1);
            root.Children.Add(grid);
        }
        Layout(true);
        root.SizeChanged += (_, e) => { if (e.WidthChanged) Layout(e.NewSize.Width >= 420); };
        return root;
    }

    /// <summary>Keycaps for a shortcut, in the shell keycap style at guide size.</summary>
    private static WrapPanel GuideKeycaps(string shortcut, string ink = "Line2")
    {
        var keys = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetName(keys, shortcut);
        var parts = shortcut.Split(" + ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0)
            {
                var plus = T("+", 18, "Fg3", true);
                plus.Margin = new Thickness(8, 0, 8, 0);
                plus.VerticalAlignment = VerticalAlignment.Center;
                keys.Children.Add(plus);
            }
            var cap = new Border { Child = T(parts[i], 18, "Fg1", true), Margin = new Thickness(0, 4, 0, 4) };
            Res(cap, StyleProperty, "ShellKeycap");
            (cap.Height, cap.MinWidth, cap.Padding, cap.CornerRadius) = (46, 46, new Thickness(14, 0, 14, 2), new CornerRadius(8));
            cap.BorderThickness = new Thickness(1, 1, 1, 3);
            Res(cap, Border.BorderBrushProperty, ink);
            ((TextBlock)cap.Child).HorizontalAlignment = HorizontalAlignment.Center;
            ((TextBlock)cap.Child).VerticalAlignment = VerticalAlignment.Center;
            keys.Children.Add(cap);
        }
        return keys;
    }

    /// <summary>A small drawn monitor in the display's real aspect ratio, filled when it is the chosen one.</summary>
    private static FrameworkElement GuideMonitor(double width, double height, bool chosen)
    {
        double aspect = width > 0 && height > 0 ? width / height : 16.0 / 9;
        double h = 64, w = Math.Clamp(h * aspect, 64, 168);
        var screen = new Border { Width = w, Height = h, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(2) };
        Res(screen, Border.BorderBrushProperty, chosen ? "Accent" : "Line2");
        Res(screen, Border.BackgroundProperty, chosen ? "AccentTint" : "Raised2");
        if (chosen)
        {
            var check = new VIcon("check", 22) { HorizontalAlignment = HorizontalAlignment.Center };
            check.SetResourceReference(VIcon.InkProperty, "Accent");
            screen.Child = check;
        }
        var neck = new Rectangle { Width = 6, Height = 7 };
        Res(neck, Shape.FillProperty, chosen ? "Accent" : "Line2");
        var foot = new Rectangle { Width = 34, Height = 3, RadiusX = 1.5, RadiusY = 1.5 };
        Res(foot, Shape.FillProperty, chosen ? "Accent" : "Line2");
        var stand = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var part in new UIElement[] { screen, neck, foot }) stand.Children.Add(part);
        neck.HorizontalAlignment = foot.HorizontalAlignment = HorizontalAlignment.Center;
        return stand;
    }

    /// <summary>A control template that shows only the content, so a tile can be a real radio button or button.</summary>
    private static ControlTemplate GuideBareTemplate(Type control)
    {
        var template = new ControlTemplate(control) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        template.Seal();
        return template;
    }
}
