using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace Muninn.NativeUi;

/// <summary>One numbered marker: a real control and what it is.</summary>
internal sealed record TourCallout(FrameworkElement Target, string Term, string Text);

/// <summary>
/// The guided-tour overlay. It dims everything but the step's targets, rings them, pins numbered markers on the
/// controls a step explains and floats the card beside them with a notch. Nothing in the page moves to make room,
/// and the overlay never takes input: the targets and the rest of the page stay usable while it is shown.
/// </summary>
internal sealed class NativeTourCoach : Grid
{
    internal const double Pad = 8, Gap = 14, Edge = 16, MaxCardWidth = 460, Marker = 22;
    private static readonly Duration Move = TimeSpan.FromMilliseconds(320);
    private readonly IEasingFunction ease = new CubicEase { EasingMode = EasingMode.EaseOut };

    private readonly Canvas layer = new() { ClipToBounds = true };
    private readonly RectangleGeometry whole = new(), hole = new(Rect.Empty, 12, 12);
    private readonly Path scrim = new() { IsHitTestVisible = false }, ring = new() { IsHitTestVisible = false, StrokeThickness = 2 };
    private readonly Path notch = new() { IsHitTestVisible = false, Data = Geometry.Parse("M0,8 L8,0 16,8"), StrokeThickness = 1 };
    private readonly Canvas markers = new() { IsHitTestVisible = false };
    private readonly Border card = new()
    {
        CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Padding = new Thickness(18, 16, 18, 16),
    };
    private readonly ScrollViewer cardScroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = false
    };
    private Panel? legend;
    private readonly List<(FrameworkElement Target, FrameworkElement Marker, UIElement Halo)> pins = new();
    private IReadOnlyList<FrameworkElement> targets = [];
    // Everything the step lights: its targets and every numbered anchor.
    private FrameworkElement[] lit = [];
    private ScrollViewer? scroller;
    private bool pill, placedOnce;
    private Rect placedSpot = Rect.Empty;
    private Rect?[] placedPins = [];

    private static bool SameRect(Rect a, Rect b) => a.IsEmpty ? b.IsEmpty : !b.IsEmpty &&
        Math.Abs(a.X - b.X) < .5 && Math.Abs(a.Y - b.Y) < .5 && Math.Abs(a.Width - b.Width) < .5 && Math.Abs(a.Height - b.Height) < .5;

    private bool PinsMoved()
    {
        if (placedPins.Length != pins.Count) return true;
        for (int i = 0; i < pins.Count; i++)
            if (!SameRect(Bounds(pins[i].Target) ?? Rect.Empty, placedPins[i] ?? Rect.Empty)) return true;
        return false;
    }

    /// <summary>Raised for Escape inside the card.</summary>
    internal event Action? PauseRequested;

    internal NativeTourCoach()
    {
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(this, "TourCoach");
        scrim.Data = new CombinedGeometry(GeometryCombineMode.Exclude, whole, hole);
        scrim.SetResourceReference(Shape.FillProperty, "Viewer");
        scrim.Opacity = .62;
        ring.Data = hole;
        ring.SetResourceReference(Shape.StrokeProperty, "AccentFg");
        foreach (var (shape, fill, stroke) in new[] { (notch, "Raised", "Line2") })
        {
            shape.SetResourceReference(Shape.FillProperty, fill);
            shape.SetResourceReference(Shape.StrokeProperty, stroke);
        }
        notch.RenderTransformOrigin = new Point(.5, .5);
        card.Child = cardScroll;
        card.SizeChanged += (_, _) => Place(false);
        card.SetResourceReference(Border.BackgroundProperty, "Raised");
        card.SetResourceReference(Border.BorderBrushProperty, "Line2");
        card.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            PauseRequested?.Invoke();
        };
        layer.Children.Add(scrim);
        layer.Children.Add(ring);
        layer.Children.Add(markers);
        layer.Children.Add(card);
        layer.Children.Add(notch);
        Children.Add(layer);
        SizeChanged += (_, _) => Place(false);
        // Targets can move without resizing, as when a workspace finishes its layout; follow them.
        LayoutUpdated += (_, _) =>
        {
            if (Visibility != Visibility.Visible || pill || targets.Count + pins.Count == 0) return;
            // A marker's target can move inside an unchanged spotlight, so compare each pin as well.
            if (!SameRect(TargetRect(), placedSpot) || PinsMoved()) Place(false);
        };
        Unloaded += (_, _) => Watch(null);
    }

    internal Border Card => card;
    internal object HostedContent => cardScroll.Content;

    /// <summary>Shows <paramref name="content"/> in the card; its <paramref name="legendHost"/> lists the markers.</summary>
    internal void Host(FrameworkElement content, Panel legendHost)
    {
        if (ReferenceEquals(cardScroll.Content, content)) return;
        if (content.Parent is ScrollViewer previous) previous.Content = null;
        cardScroll.Content = content;
        legend = legendHost;
    }
    internal Rect Spotlight => hole.Rect;
    internal int MarkerCount => pins.Count;
    internal bool IsPill => pill && Visibility == Visibility.Visible;

    /// <summary>Spotlights <paramref name="stepTargets"/>, numbers <paramref name="callouts"/> and scrolls them into view.</summary>
    internal void Show(IReadOnlyList<FrameworkElement> stepTargets, IReadOnlyList<TourCallout> callouts)
    {
        bool moved = pill || !SameTargets(stepTargets);
        pill = false;
        targets = stepTargets;
        if (moved) cardScroll.ScrollToTop();
        Visibility = Visibility.Visible;
        scrim.Visibility = ring.Visibility = markers.Visibility = Visibility.Visible;
        BuildPins(callouts);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            if (!IsLoaded || Visibility != Visibility.Visible || pill) return;
            // After layout, so the page that now holds the targets reports what it can scroll.
            Watch(lit.Select(ScrollerOf).FirstOrDefault(s => s != null));
            if (moved) ScrollIntoView();
            Place(moved && placedOnce);
            if (moved) Pulse();
            placedOnce = true;
        }));
    }

    /// <summary>Collapses to a card at the bottom right with no dimming, as for a paused or offered tour.</summary>
    internal void ShowPill()
    {
        pill = true;
        cardScroll.ScrollToTop();
        targets = [];
        BuildPins([]);
        Watch(null);
        Visibility = Visibility.Visible;
        scrim.Visibility = ring.Visibility = markers.Visibility = notch.Visibility = Visibility.Collapsed;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => Place(false)));
    }

    internal void Hide()
    {
        targets = [];
        BuildPins([]);
        Watch(null);
        Visibility = Visibility.Collapsed;
        placedOnce = false;
    }

    /// <summary>Re-reads target geometry after the page changed under the tour.</summary>
    internal void Refresh() { if (Visibility == Visibility.Visible) Place(false); }

    private bool SameTargets(IReadOnlyList<FrameworkElement> next) => next.Count == targets.Count && next.SequenceEqual(targets);

    private void BuildPins(IReadOnlyList<TourCallout> callouts)
    {
        foreach (var (target, _, _) in pins) target.SizeChanged -= TargetSizeChanged;
        pins.Clear();
        lit = targets.Concat(callouts.Select(c => c.Target)).Distinct().ToArray();
        markers.Children.Clear();
        legend?.Children.Clear();
        if (legend != null) legend.Visibility = callouts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < callouts.Count; i++)
        {
            var callout = callouts[i];
            string number = (i + 1).ToString(System.Globalization.CultureInfo.CurrentCulture);
            var halo = new Ellipse { Width = Marker + 12, Height = Marker + 12, StrokeThickness = 2, Opacity = .55, Visibility = Visibility.Collapsed };
            halo.SetResourceReference(Shape.StrokeProperty, "AccentFg");
            var badge = Badge(number, Marker, "Accent", "OnAccent", 12);
            badge.BorderThickness = new Thickness(2);
            badge.SetResourceReference(Border.BorderBrushProperty, "Panel");
            var pin = new Grid { Width = Marker + 12, Height = Marker + 12 };
            pin.Children.Add(halo);
            pin.Children.Add(badge);
            if (!LayoutMotion.ReducedMotion)
            {
                var scale = new ScaleTransform(1, 1, (Marker + 12) / 2, (Marker + 12) / 2);
                pin.RenderTransform = scale;
                var pop = new DoubleAnimation(.6, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = new BackEase { Amplitude = .5, EasingMode = EasingMode.EaseOut } };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            }
            markers.Children.Add(pin);
            pins.Add((callout.Target, pin, halo));
            callout.Target.SizeChanged += TargetSizeChanged;

            var row = new DockPanel { Margin = new Thickness(0, i == 0 ? 0 : 8, 0, 0), Background = Brushes.Transparent };
            var key = Badge(number, 20, "AccentTint", "AccentFg", 11);
            key.VerticalAlignment = VerticalAlignment.Top;
            key.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(key, Dock.Left);
            row.Children.Add(key);
            var words = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 18 };
            var term = new Run(callout.Term) { FontWeight = FontWeights.SemiBold };
            term.SetResourceReference(TextElement.ForegroundProperty, "Fg1");
            var text = new Run(" " + callout.Text);
            text.SetResourceReference(TextElement.ForegroundProperty, "Fg2");
            words.Inlines.Add(term);
            words.Inlines.Add(text);
            row.Children.Add(words);
            AutomationProperties.SetName(row, callout.Term + ". " + callout.Text);
            row.MouseEnter += (_, _) => halo.Visibility = Visibility.Visible;
            row.MouseLeave += (_, _) => halo.Visibility = Visibility.Collapsed;
            legend?.Children.Add(row);
        }
    }

    private static Border Badge(string number, double size, string fill, string ink, double font)
    {
        var label = new TextBlock { Text = number, FontSize = font, FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, ink);
        var badge = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Child = label,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        badge.SetResourceReference(Border.BackgroundProperty, fill);
        return badge;
    }

    private void TargetSizeChanged(object sender, SizeChangedEventArgs e) => Place(false);

    private void Watch(ScrollViewer? next)
    {
        if (ReferenceEquals(scroller, next)) return;
        if (scroller != null) scroller.ScrollChanged -= ScrollChanged;
        scroller = next;
        if (scroller != null) scroller.ScrollChanged += ScrollChanged;
    }

    private void ScrollChanged(object sender, ScrollChangedEventArgs e) => Place(false);

    // The nearest ancestor that actually scrolls vertically; inner horizontal scrollers are skipped.
    private static ScrollViewer? ScrollerOf(DependencyObject element)
    {
        ScrollViewer? fallback = null;
        for (var node = VisualTreeHelper.GetParent(element); node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is not ScrollViewer viewer || viewer.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled) continue;
            if (viewer.ScrollableHeight > 0) return viewer;
            fallback ??= viewer;
        }
        return fallback;
    }

    private Rect? Bounds(FrameworkElement element)
    {
        if (!element.IsVisible || element.ActualWidth <= 0 || PresentationSource.FromVisual(element) == null) return null;
        try { return element.TransformToVisual(this).TransformBounds(new Rect(element.RenderSize)); }
        catch (InvalidOperationException) { return null; }
    }

    private Rect TargetRect()
    {
        Rect union = Rect.Empty;
        foreach (var target in lit) if (Bounds(target) is Rect bounds) union.Union(bounds);
        if (union.IsEmpty) return Rect.Empty;
        union.Inflate(Pad, Pad);
        union.Intersect(new Rect(0, 0, ActualWidth, ActualHeight));
        return union;
    }

    private Size MeasureCard()
    {
        double width = Math.Max(240, Math.Min(MaxCardWidth, ActualWidth - 2 * Edge));
        card.Width = width;
        card.MaxHeight = Math.Max(0, ActualHeight - 2 * Edge);
        card.Measure(new Size(width, double.PositiveInfinity));
        return new Size(width, card.DesiredSize.Height);
    }

    /// <summary>Scrolls so the targets and the card below them fit; a tall target starts near the top.</summary>
    private void ScrollIntoView()
    {
        if (scroller == null) return;
        Rect union = Rect.Empty;
        foreach (var target in lit)
        {
            if (!target.IsVisible) continue;
            try { union.Union(target.TransformToVisual(scroller).TransformBounds(new Rect(target.RenderSize))); }
            catch (InvalidOperationException) { }
        }
        if (union.IsEmpty) return;
        double viewport = scroller.ViewportHeight, need = union.Height + 2 * Pad + Gap + MeasureCard().Height;
        double lead = need <= viewport ? Math.Max(Edge + Pad, (viewport - need) / 3) : Edge + Pad;
        double goal = Math.Clamp(scroller.VerticalOffset + union.Top - lead, 0, scroller.ScrollableHeight);
        if (Math.Abs(goal - scroller.VerticalOffset) < 1) return;
        if (LayoutMotion.ReducedMotion) { scroller.ScrollToVerticalOffset(goal); return; }
        var glide = new DoubleAnimation(scroller.VerticalOffset, goal, Move) { EasingFunction = ease };
        var viewer = scroller;
        glide.Completed += (_, _) =>
        {
            // Settle the base value first; removing the clock would otherwise scroll back to the old base.
            viewer.SetValue(ScrollOffsetProperty, goal);
            viewer.BeginAnimation(ScrollOffsetProperty, null);
        };
        viewer.BeginAnimation(ScrollOffsetProperty, glide);
    }

    private static readonly DependencyProperty ScrollOffsetProperty = DependencyProperty.RegisterAttached(
        "ScrollOffset", typeof(double), typeof(NativeTourCoach),
        new PropertyMetadata(0d, (d, e) => ((ScrollViewer)d).ScrollToVerticalOffset((double)e.NewValue)));

    private void Place(bool animate)
    {
        if (Visibility != Visibility.Visible || ActualWidth <= 0 || ActualHeight <= 0) return;
        animate &= !LayoutMotion.ReducedMotion;
        whole.Rect = new Rect(0, 0, ActualWidth, ActualHeight);
        var size = MeasureCard();
        if (pill)
        {
            Set(card, Canvas.LeftProperty, ActualWidth - Edge - size.Width, false);
            Set(card, Canvas.TopProperty, ActualHeight - Edge - size.Height, false);
            return;
        }
        var spot = TargetRect();
        placedSpot = spot;
        placedPins = pins.Select(pin => Bounds(pin.Target)).ToArray();
        SetHole(spot.IsEmpty ? new Rect(ActualWidth / 2, ActualHeight / 2, 0, 0) : spot, animate);
        foreach (var (target, marker, _) in pins)
        {
            var bounds = Bounds(target);
            marker.Visibility = bounds is Rect r && r.IntersectsWith(new Rect(0, 0, ActualWidth, ActualHeight)) ? Visibility.Visible : Visibility.Collapsed;
            if (bounds is not Rect b) continue;
            double half = (Marker + 12) / 2;
            // Adjacent inspector tabs share an edge. Keep their labels clear.
            bool tab = target is RadioButton;
            double pinX = tab ? b.Left + b.Width / 2 : b.Left;
            double pinY = tab ? b.Top - Marker / 2 : b.Top + Math.Min(b.Height / 2, 20);
            Canvas.SetLeft(marker, Math.Clamp(pinX - half, 0, Math.Max(0, ActualWidth - 2 * half)));
            Canvas.SetTop(marker, Math.Clamp(pinY - half, 0, Math.Max(0, ActualHeight - 2 * half)));
        }

        // Below, then above, then beside the targets; a target that fills the view keeps the card in the
        // right-hand corner that covers least of it.
        double x, y, angle;
        double? nx = null, ny = null;
        double cx = spot.IsEmpty ? ActualWidth / 2 : spot.Left + spot.Width / 2;
        double cy = spot.IsEmpty ? ActualHeight / 2 : spot.Top + spot.Height / 2;
        double CenteredX() => Math.Clamp(cx - size.Width / 2, Edge, Math.Max(Edge, ActualWidth - Edge - size.Width));
        double CenteredY() => Math.Clamp(cy - size.Height / 2, Edge, Math.Max(Edge, ActualHeight - Edge - size.Height));
        if (spot.IsEmpty) { x = CenteredX(); y = CenteredY(); angle = 0; }
        else if (spot.Bottom + Gap + size.Height <= ActualHeight - Edge) { x = CenteredX(); y = spot.Bottom + Gap; angle = 0; nx = cx; }
        else if (spot.Top - Gap - size.Height >= Edge) { x = CenteredX(); y = spot.Top - Gap - size.Height; angle = 180; nx = cx; }
        else if (spot.Right + Gap + size.Width <= ActualWidth - Edge) { x = spot.Right + Gap; y = CenteredY(); angle = 270; ny = cy; }
        else if (spot.Left - Gap - size.Width >= Edge) { x = spot.Left - Gap - size.Width; y = CenteredY(); angle = 90; ny = cy; }
        else
        {
            x = ActualWidth - Edge - size.Width;
            double low = ActualHeight - Edge - size.Height;
            // When the inspector and timeline span the window, protect their actual controls first.
            double Covered(double left, double top)
            {
                var box = new Rect(left, top, size.Width, size.Height);
                if (placedPins.Length == 0) return Area(Rect.Intersect(spot, box));
                double covered = 0;
                foreach (var pin in placedPins)
                    if (pin is Rect target) covered += Area(Rect.Intersect(target, box));
                return covered;
            }
            static double Area(Rect r) => r.IsEmpty ? 0 : r.Width * r.Height;
            y = Covered(x, Edge) + 1 < Covered(x, low) ? Edge : low;
            if (Covered(x, y) > 0)
            {
                double leftY = Covered(Edge, Edge) + 1 < Covered(Edge, low) ? Edge : low;
                if (Covered(Edge, leftY) + 1 < Covered(x, y)) (x, y) = (Edge, leftY);
            }
            angle = 0;
        }
        Set(card, Canvas.LeftProperty, x, animate);
        Set(card, Canvas.TopProperty, y, animate);

        notch.Visibility = nx != null || ny != null ? Visibility.Visible : Visibility.Collapsed;
        notch.RenderTransform = new RotateTransform(angle);
        if (nx is double px)
        {
            double left = Math.Clamp(px - 8, x + 20, x + size.Width - 36);
            Set(notch, Canvas.LeftProperty, left, animate);
            Set(notch, Canvas.TopProperty, angle == 0 ? y - 7 : y + size.Height - 1, animate);
        }
        else if (ny is double py)
        {
            double top = Math.Clamp(py - 4, y + 20, y + size.Height - 28);
            Set(notch, Canvas.LeftProperty, angle == 270 ? x - 11 : x + size.Width - 5, animate);
            Set(notch, Canvas.TopProperty, top, animate);
        }
    }

    private void SetHole(Rect rect, bool animate)
    {
        if (animate && !hole.Rect.IsEmpty)
            hole.BeginAnimation(RectangleGeometry.RectProperty, new RectAnimation(hole.Rect, rect, Move) { EasingFunction = ease });
        else
        {
            hole.BeginAnimation(RectangleGeometry.RectProperty, null);
            hole.Rect = rect;
        }
    }

    private void Set(UIElement element, DependencyProperty property, double value, bool animate)
    {
        if (animate && !double.IsNaN((double)element.GetValue(property)))
            element.BeginAnimation(property, new DoubleAnimation(value, Move) { EasingFunction = ease });
        else
        {
            element.BeginAnimation(property, null);
            element.SetValue(property, value);
        }
    }

    // One ring pulse per step: a wide stroke that settles. Never loops.
    private void Pulse()
    {
        if (LayoutMotion.ReducedMotion) return;
        ring.BeginAnimation(Shape.StrokeThicknessProperty, new DoubleAnimation(7, 2, TimeSpan.FromMilliseconds(600)) { EasingFunction = ease });
    }
}
