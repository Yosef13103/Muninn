using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Muninn.Themes;
using Card = Muninn.NativeUi.NativeThemeCardLayout;

namespace Muninn.NativeUi;

internal readonly record struct ThemePickedColor(Color Color, int Opacity);

internal static class NativeThemeColorMath
{
    internal static (double H, double S, double V) ToHsv(Color color, double fallbackHue = 0)
    {
        double r = color.R / 255d, g = color.G / 255d, b = color.B / 255d;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), delta = max - min;
        double hue = delta == 0 ? fallbackHue : 60 * (max == r ? (g - b) / delta : max == g ? (b - r) / delta + 2 : (r - g) / delta + 4);
        return ((hue + 360) % 360, max == 0 ? 0 : delta / max, max);
    }

    internal static Color FromHsv(double hue, double s, double v)
    {
        hue = (hue % 360 + 360) % 360;
        s = Math.Clamp(s, 0, 1); v = Math.Clamp(v, 0, 1);
        double c = v * s, x = c * (1 - Math.Abs(hue / 60 % 2 - 1)), m = v - c;
        (double r, double g, double b) = (int)(hue / 60) switch
        {
            0 => (c, x, 0d), 1 => (x, c, 0d), 2 => (0d, c, x),
            3 => (0d, x, c), 4 => (x, 0d, c), _ => (c, 0d, x)
        };
        byte Byte(double n) => (byte)Math.Clamp(Math.Round((n + m) * 255), 0, 255);
        return Color.FromRgb(Byte(r), Byte(g), Byte(b));
    }

    internal static bool TryNumber(string text, int max, out int value) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 0 && value <= max;
}

// The modal has its own transaction. Invalid text never becomes a candidate color.
internal sealed class NativeThemeColorEditor : StackPanel
{
    private readonly bool allowOpacity;
    private readonly Color basis;
    private readonly TextBox hex, red, green, blue, opacity;
    private readonly TextBox hue, saturation, value;
    private readonly Border current, previous;
    private readonly TextBlock validation;
    private readonly Button accept;
    private readonly SaturationSurface surface;
    private readonly HueSurface hueBar;
    private double h, s, v;
    private bool syncing;
    internal ThemePickedColor Candidate { get; private set; }
    internal bool Valid { get; private set; } = true;
    internal event Action<ThemePickedColor>? Changed;

    internal NativeThemeColorEditor(ThemePickedColor initial, bool allowOpacity, Color basis, NativeOverlaySession session)
    {
        this.allowOpacity = allowOpacity;
        this.basis = basis;
        Candidate = initial;
        (h, s, v) = NativeThemeColorMath.ToHsv(initial.Color);
        Card.AttachStyles(this);
        Card.ApplyColors(this, AppSettings.Current.Theme, AppSettings.Current.CustomThemeJson);
        session.StyleCard = chrome =>
        {
            chrome.Background = (Brush)Resources["ThemeCardPanel"];
            chrome.BorderBrush = (Brush)Resources["ThemeCardStrong"];
            chrome.CornerRadius = new CornerRadius(11);
            chrome.Padding = new Thickness(18);
        };

        var close = Card.Button("×", "ThemePickerClose");
        close.Width = 32;
        close.FontSize = 17;
        close.Padding = new Thickness(0);
        AutomationProperties.SetName(close, "Close color picker");
        close.Click += (_, _) => session.RequestDismiss(false);
        Children.Add(Card.Trailing(Card.Heading(allowOpacity ? "Choose stop color" : "Choose color", 17), close));
        var introduction = Card.Text("Adjust the color, then use it to update the draft.");
        introduction.Margin = new Thickness(0, 12, 0, 12);
        Children.Add(introduction);
        surface = Card.Id(new SaturationSurface { Height = 160 }, "ThemePickerSV", "Saturation and brightness color area");
        Children.Add(surface);
        var hueLabel = Card.Text("Hue", 11);
        hueLabel.Margin = new Thickness(0, 2, 0, 9);
        Children.Add(hueLabel);
        hueBar = Card.Id(new HueSurface { Height = 20, Margin = new Thickness(0, 0, 0, 13) }, "ThemePickerHueBar", "Hue spectrum");
        Children.Add(hueBar);

        hue = NativeThemeInspector.Input("ThemePickerHue", "Hue in degrees", 3);
        saturation = NativeThemeInspector.Input("ThemePickerSaturation", "Saturation percent", 3);
        value = NativeThemeInspector.Input("ThemePickerValue", "Brightness percent", 3);
        opacity = NativeThemeInspector.Input("ThemePickerOpacity", "Stop opacity percent", 3);
        var hsv = Card.Columns(7, Card.Field("Hue °", hue), Card.Field("Saturation %", saturation));
        var brightness = Card.Field("Brightness %", value);
        var brightnessAndOpacity = allowOpacity ? (FrameworkElement)Card.Columns(7, brightness, Card.Field("Opacity %", opacity))
            : Card.Columns(7, brightness, new Border());
        brightnessAndOpacity.Margin = new Thickness(0, 8, 0, 0);
        Children.Add(hsv);
        Children.Add(brightnessAndOpacity);

        hex = NativeThemeInspector.Input("ThemePickerHex", "HEX color", 7);
        red = NativeThemeInspector.Input("ThemePickerRed", "Red channel", 3);
        green = NativeThemeInspector.Input("ThemePickerGreen", "Green channel", 3);
        blue = NativeThemeInspector.Input("ThemePickerBlue", "Blue channel", 3);
        var rgb = Card.Columns(8, Card.Field("HEX", hex), Card.Field("R", red), Card.Field("G", green), Card.Field("B", blue));
        rgb.ColumnDefinitions[0].Width = new GridLength(1.5, GridUnitType.Star);
        rgb.Margin = new Thickness(0, 8, 0, 0);
        Children.Add(rgb);

        previous = Swatch("ThemePickerPrevious", "Previous color");
        current = Swatch("ThemePickerCurrent", "Current color");
        previous.Background = Paint(initial);
        var swatches = Card.Columns(10, Card.Stack(Card.Text("Previous", 11), previous),
            Card.Stack(Card.Text("Current", 11), current));
        swatches.Margin = new Thickness(0, 13, 0, 0);
        Children.Add(swatches);

        validation = Card.Id(Card.Text("", 12, "Warn"), "ThemePickerValidation");
        AutomationProperties.SetLiveSetting(validation, AutomationLiveSetting.Polite);
        Children.Add(validation);
        var cancel = Card.Button("Cancel", "ThemePickerCancel");
        accept = Card.Button("Use color", "ThemePickerAccept", "Primary");
        cancel.Click += (_, _) => session.RequestDismiss(false);
        accept.Click += (_, _) => { if (Valid) session.Complete(); };
        var actions = Card.Buttons(cancel, accept);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        actions.Margin = new Thickness(0, 16, 0, 0);
        Children.Add(actions);
        session.InitialFocus = close;
        session.AllowOutsideDismiss = () => true;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Valid && e.OriginalSource is TextBox) { e.Handled = true; session.Complete(); }
        };

        surface.Changed += (ns, nv) => { s = ns; v = nv; FromHsv(); };
        hueBar.Changed += degrees => { h = degrees; FromHsv(); };
        foreach (var field in new[] { hex, red, green, blue, opacity, hue, saturation, value })
            field.TextChanged += (_, _) => FromText(field);
        SetCandidate(initial, null, false);
    }

    private static Border Swatch(string id, string label)
    {
        var swatch = Card.Id(new Border { Height = 32, CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1) }, id, label);
        swatch.SetResourceReference(Border.BorderBrushProperty, "ThemeCardStrong");
        return swatch;
    }

    private Brush Paint(ThemePickedColor color) => new SolidColorBrush(allowOpacity
        ? new ThemeGradientStop(0, color.Color, color.Opacity).CompositeOver(basis) : color.Color);

    private void FromHsv() => SetCandidate(Candidate with { Color = NativeThemeColorMath.FromHsv(h, s, v) }, null, false);

    private void FromText(TextBox source)
    {
        if (syncing) return;
        var next = Candidate;
        if (source == opacity)
        {
            if (!NativeThemeColorMath.TryNumber(opacity.Text, 100, out int a)) { Invalid("Opacity must be 0–100%."); return; }
            next = next with { Opacity = a };
        }
        else if (source == hex)
        {
            if (!ThemePalette.TryParseColor(hex.Text, out var color)) { Invalid("Enter an opaque #RRGGBB color."); return; }
            next = next with { Color = color };
        }
        else if (source == hue || source == saturation || source == value)
        {
            if (!NativeThemeColorMath.TryNumber(hue.Text, 360, out int degrees) ||
                !NativeThemeColorMath.TryNumber(saturation.Text, 100, out int sat) ||
                !NativeThemeColorMath.TryNumber(value.Text, 100, out int brightness))
            { Invalid("Use 0–360° hue and 0–100% saturation and brightness."); return; }
            h = degrees;
            s = sat / 100d;
            v = brightness / 100d;
            SetCandidate(next with { Color = NativeThemeColorMath.FromHsv(h, s, v) }, source, false);
            return;
        }
        else
        {
            if (!NativeThemeColorMath.TryNumber(red.Text, 255, out int r) ||
                !NativeThemeColorMath.TryNumber(green.Text, 255, out int g) ||
                !NativeThemeColorMath.TryNumber(blue.Text, 255, out int b))
            { Invalid("RGB channels must be whole numbers from 0 to 255."); return; }
            next = next with { Color = Color.FromRgb((byte)r, (byte)g, (byte)b) };
        }
        SetCandidate(next, source, source != opacity);
    }

    private void Invalid(string message)
    {
        Valid = false; accept.IsEnabled = false; validation.Text = message;
        validation.Visibility = Visibility.Visible;
    }

    private void SetCandidate(ThemePickedColor next, TextBox? source, bool deriveHsv)
    {
        Candidate = next;
        if (deriveHsv) (h, s, v) = NativeThemeColorMath.ToHsv(next.Color, h);
        syncing = true;
        try
        {
            void Write(TextBox box, string text) { if (box != source) box.Text = text; }
            Write(hex, ThemePalette.Hex(next.Color));
            Write(red, next.Color.R.ToString(CultureInfo.InvariantCulture));
            Write(green, next.Color.G.ToString(CultureInfo.InvariantCulture));
            Write(blue, next.Color.B.ToString(CultureInfo.InvariantCulture));
            Write(opacity, next.Opacity.ToString(CultureInfo.InvariantCulture));
            Write(hue, ((int)Math.Round(h)).ToString(CultureInfo.InvariantCulture));
            Write(saturation, ((int)Math.Round(s * 100)).ToString(CultureInfo.InvariantCulture));
            Write(value, ((int)Math.Round(v * 100)).ToString(CultureInfo.InvariantCulture));
            surface.Set(h, s, v); hueBar.Set(h);
            current.Background = Paint(next);
            Valid = true; accept.IsEnabled = true;
            validation.Text = "";
            validation.Visibility = Visibility.Collapsed;
        }
        finally { syncing = false; }
        Changed?.Invoke(next);
    }

    private sealed class HueSurface : FrameworkElement
    {
        private double hue;
        internal event Action<double>? Changed;
        internal void Set(double value){hue=value;InvalidateVisual();}
        protected override void OnRender(DrawingContext dc)
        {
            var spectrum=new LinearGradientBrush(new GradientStopCollection(
                Enumerable.Range(0,7).Select(i=>new GradientStop(NativeThemeColorMath.FromHsv(i*60,1,1),i/6d))),0);
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            dc.DrawRoundedRectangle(spectrum,null,new Rect(0, 4, ActualWidth, 12),3,3);
            double x=Math.Clamp(ActualWidth*hue/360,3,Math.Max(3,ActualWidth-3));
            var a=new Point(x,2);var b=new Point(x,18);
            dc.DrawLine(new Pen(Brushes.Black,5),a,b);
            dc.DrawLine(new Pen(Brushes.White,2),a,b);
        }
        private void Sample(Point p){if(ActualWidth>0)Changed?.Invoke(Math.Clamp(p.X/ActualWidth,0,1)*360);}
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {base.OnMouseLeftButtonDown(e);if(CaptureMouse()){Sample(e.GetPosition(this));e.Handled=true;}}
        protected override void OnMouseMove(MouseEventArgs e)
        {base.OnMouseMove(e);if(IsMouseCaptured&&e.LeftButton==MouseButtonState.Pressed)Sample(e.GetPosition(this));}
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {base.OnMouseLeftButtonUp(e);if(IsMouseCaptured){Sample(e.GetPosition(this));ReleaseMouseCapture();e.Handled=true;}}
    }

    private sealed class SaturationSurface : FrameworkElement
    {
        private double hue, saturation, brightness;
        internal event Action<double, double>? Changed;
        internal void Set(double h, double s, double v) { hue = h; saturation = s; brightness = v; InvalidateVisual(); }
        protected override void OnRender(DrawingContext dc)
        {
            var bounds = new Rect(RenderSize);
            dc.DrawRoundedRectangle(new SolidColorBrush(NativeThemeColorMath.FromHsv(hue, 1, 1)), null, bounds, 7, 7);
            dc.DrawRoundedRectangle(new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0), null, bounds, 7, 7);
            dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90),
                new Pen(TryFindResource("ThemeCardStrong") as Brush ?? Brushes.Gray, 1), bounds, 7, 7);
            var p = new Point(Math.Clamp(saturation * ActualWidth, 7, Math.Max(7, ActualWidth - 7)),
                Math.Clamp((1 - brightness) * ActualHeight, 7, Math.Max(7, ActualHeight - 7)));
            dc.DrawEllipse(null, new Pen(Brushes.Black, 4), p, 6, 6);
            dc.DrawEllipse(null, new Pen(Brushes.White, 2), p, 6, 6);
        }
        private void Sample(Point p)
        {
            if (ActualWidth > 0 && ActualHeight > 0)
                Changed?.Invoke(Math.Clamp(p.X / ActualWidth, 0, 1), 1 - Math.Clamp(p.Y / ActualHeight, 0, 1));
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        { base.OnMouseLeftButtonDown(e); if (CaptureMouse()) { Sample(e.GetPosition(this)); e.Handled = true; } }
        protected override void OnMouseMove(MouseEventArgs e)
        { base.OnMouseMove(e); if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) Sample(e.GetPosition(this)); }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        { base.OnMouseLeftButtonUp(e); if (IsMouseCaptured) { Sample(e.GetPosition(this)); ReleaseMouseCapture(); e.Handled = true; } }
    }
}

internal static class NativeThemeGradientMath
{
    // Move only the selected stop. Crossing another stop changes its ordered index,
    // never the stop's color or opacity. Exact duplicate integer offsets are forbidden.
    internal static (ThemeGradient Gradient, int Index) Move(ThemeGradient gradient, int index, int desired)
    {
        desired = Math.Clamp(desired, 0, 100);
        var original = gradient.Stops[index];
        var others = gradient.Stops.RemoveAt(index);
        int direction = Math.Sign(desired - original.Position);
        int position = Enumerable.Range(0, 101).Where(p => others.All(stop => stop.Position != p))
            .OrderBy(p => Math.Abs(p - desired)).ThenBy(p => direction >= 0 ? -p : p).First();
        return Replace(gradient, index, original with { Position = position });
    }

    internal static (ThemeGradient Gradient, int Index) Replace(ThemeGradient gradient, int index, ThemeGradientStop replacement)
    {
        var others = gradient.Stops.RemoveAt(index);
        if (others.Any(s => s.Position == replacement.Position))
            throw new System.IO.InvalidDataException("Gradient positions must increase; two stops cannot have the same position.");
        int insert = others.Count(s => s.Position < replacement.Position);
        var order = Enumerable.Range(0, gradient.Stops.Length).Where(i => i != index).ToList();
        order.Insert(insert, index);
        return (gradient.WithStops(others.Insert(insert, replacement), order), insert);
    }

    // The renderer uses relative bounding-box coordinates, not physical screen angles.
    internal static int AngleAt(Point p, Rect bounds)
    {
        double dx = (p.X - bounds.X) / bounds.Width - .5;
        double dy = (p.Y - bounds.Y) / bounds.Height - .5;
        return ((int)Math.Round(Math.Atan2(dy, dx) * 180 / Math.PI) + 360) % 360;
    }

    internal static (Point Start, Point End) Direction(ThemeGradient gradient, Rect bounds)
    {
        double rad = gradient.Angle * Math.PI / 180;
        double x = Math.Cos(rad), y = Math.Sin(rad);
        double span = .44 / Math.Max(Math.Abs(x), Math.Abs(y));
        Point At(double sign) => new(bounds.X + (.5 + sign * x * span) * bounds.Width,
            bounds.Y + (.5 + sign * y * span) * bounds.Height);
        return (At(-1), At(1));
    }
}

// One retained drawing surface: no child recreation under pointer capture.
internal sealed class NativeThemeGradientSurface : FrameworkElement
{
    private ThemeGradient? gradient, origin;
    private Color basis;
    private int selected, selectedMidpoint, originIndex;
    private bool midpointSelected;
    private enum Gesture { Stop, Angle, Midpoint }
    private Gesture gesture;
    private double grabOffset;
    private int originalAngleOffset;
    internal event Action<int, bool>? Selected;
    internal event Action<int>? AddRequested;
    internal event Action<ThemeGradient, int, bool>? PreviewChanged;
    internal event Action<ThemeGradient, int, bool>? Committed;
    internal event Action? Cancelled;
    internal bool Dragging => origin is not null;

    internal NativeThemeGradientSurface()
    {
        Height = 125;
        Focusable = true;
        Cursor = Cursors.Cross;
        AutomationProperties.SetAutomationId(this, "ThemeGradientSurface");
        AutomationProperties.SetName(this, "Gradient preview and draggable color stops");
        AutomationProperties.SetHelpText(this, "Drag a stop, transition midpoint diamond, or the gradient direction line. Left and right arrows move the selected stop. Double-click the bar to add a stop. Use precise fields for accessible editing.");
    }

    internal Rect PreviewBounds => new(.5, .5, Math.Max(1, ActualWidth - 1), 63);
    internal Rect TrackBounds => new(12, 77, Math.Max(1, ActualWidth - 24), 23);
    private double StopX(ThemeGradient g, int i) => TrackBounds.X + TrackBounds.Width * g.Stops[i].Position / 100;
    private double MidpointX(ThemeGradient g, int i) => StopX(g, i) + (StopX(g, i + 1) - StopX(g, i)) * g.MidpointAt(i) / 100d;
    internal void SetState(ThemeGradient? value, Color background, int index, int interval = 0, bool midpoint = false)
    {
        gradient = value; basis = background; selected = index; selectedMidpoint = interval; midpointSelected = midpoint;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (gradient is not { } g) return;
        var p = PreviewBounds; var track = TrackBounds;
        var outline = new Pen(TryFindResource("ThemeCardStrong") as Brush ?? Brushes.Gray, 1);
        var focus = TryFindResource("ThemeCardFocusBrush") as Brush ?? Brushes.White;
        dc.DrawRoundedRectangle(g.CreateBrush(basis), outline, p, 5, 5);
        var (a, b) = NativeThemeGradientMath.Direction(g, p);
        dc.DrawLine(new Pen(Brushes.White, 1.5), a, b);
        dc.DrawEllipse(Brushes.White, null, b, 5, 1.4);
        dc.DrawRoundedRectangle((g with { Angle = 0 }).CreateBrush(basis), outline, track, 3, 3);
        // A diamond at each actual half-color transition, not an ornamental handle.
        for (int i = 0; i < g.Stops.Length - 1; i++)
        {
            double x = MidpointX(g, i), y = track.Top - 9;
            var diamond = new StreamGeometry();
            using (var c = diamond.Open())
            {
                c.BeginFigure(new Point(x, y - 5), true, true);
                c.PolyLineTo([new Point(x + 5, y), new Point(x, y + 5), new Point(x - 5, y)], true, false);
            }
            dc.DrawGeometry(midpointSelected && i == selectedMidpoint ? focus : Brushes.LightGray, outline, diamond);
        }
        // Draw selected marker last so closely spaced stops remain visible and selectable.
        foreach (int i in Enumerable.Range(0, g.Stops.Length).OrderBy(i => i == selected))
        {
            var stop = g.Stops[i];
            double x = track.X + track.Width * stop.Position / 100;
            var fill = new SolidColorBrush(stop.CompositeOver(basis));
            bool active = !midpointSelected && i == selected;
            var border = new Pen(active ? focus : Brushes.Gray, active ? 2 : 1);
            var marker = new StreamGeometry();
            using (var c = marker.Open())
            {
                c.BeginFigure(new Point(x, track.Bottom + 1), true, true);
                c.PolyLineTo([new Point(x + 6, track.Bottom + 5), new Point(x + 6, track.Bottom + 20),
                    new Point(x - 6, track.Bottom + 20), new Point(x - 6, track.Bottom + 5)], true, false);
            }
            dc.DrawGeometry(fill, border, marker);
        }
        if (IsKeyboardFocused)
            dc.DrawRoundedRectangle(null, new Pen(Brushes.White, 1) { DashStyle = DashStyles.Dot }, new Rect(1, 1, Math.Max(1, ActualWidth - 2), ActualHeight - 2), 5, 5);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Point p = e.GetPosition(this);
        if (e.ClickCount == 2 && TrackBounds.Contains(p))
        {
            AddRequested?.Invoke((int)Math.Round(Math.Clamp((p.X - TrackBounds.X) / TrackBounds.Width, 0, 1) * 100));
            e.Handled = true; return;
        }
        if (!BeginGesture(p)) return;
        Focus();
        if (!CaptureMouse()) { CancelGesture(); return; }
        e.Handled = true;
    }

    // The physical event handlers and deterministic rendered-control tests use the same transaction.
    internal bool BeginGesture(Point p)
    {
        if (!IsEnabled || gradient is not { } g || Dragging) return false;
        var track = TrackBounds;
        if (PreviewBounds.Contains(p))
        {
            gesture = Gesture.Angle;
            originalAngleOffset = g.Angle - NativeThemeGradientMath.AngleAt(p, PreviewBounds);
        }
        else if (p.Y >= PreviewBounds.Bottom && p.Y < track.Top)
        {
            gesture = Gesture.Midpoint;
            int hit = Enumerable.Range(0, g.Stops.Length - 1).OrderBy(i => Math.Abs(MidpointX(g, i) - p.X)).First();
            if (Math.Abs(MidpointX(g, hit) - p.X) > 8) return false;
            selectedMidpoint = hit;
            midpointSelected = true;
            grabOffset = p.X - MidpointX(g, hit);
            Selected?.Invoke(hit, true);
        }
        else
        {
            if (p.Y < track.Bottom || p.Y > track.Bottom + 24) return false;
            gesture = Gesture.Stop;
            int hit = Enumerable.Range(0, g.Stops.Length).OrderBy(i => Math.Abs(StopX(g, i) - p.X))
                .ThenBy(i => i == selected ? 0 : 1).First();
            if (Math.Abs(StopX(g, hit) - p.X) > 10) return false;
            selected=hit;
            midpointSelected = false;
            grabOffset = p.X - StopX(g, selected);
            Selected?.Invoke(selected, false);
        }
        origin = g; originIndex = gesture == Gesture.Midpoint ? selectedMidpoint : selected;
        InvalidateVisual();
        return true;
    }

    internal void UpdateGesture(Point p)
    {
        if (origin is not { } start) return;
        switch (gesture)
        {
            case Gesture.Angle:
                var bounds = PreviewBounds;
                if (Math.Abs(p.X - bounds.X - bounds.Width / 2) < 2 && Math.Abs(p.Y - bounds.Y - bounds.Height / 2) < 2) return;
                gradient = start with { Angle = (NativeThemeGradientMath.AngleAt(p, bounds) + originalAngleOffset + 360) % 360 };
                selected = originIndex;
                break;
            case Gesture.Midpoint:
                double x = StopX(start, originIndex), span = StopX(start, originIndex + 1) - x;
                int midpoint = Math.Clamp((int)Math.Round((p.X - grabOffset - x) / span * 100), 1, 99);
                gradient = start.WithMidpoint(originIndex, midpoint); selectedMidpoint = originIndex;
                break;
            default:
                int offset = (int)Math.Round(Math.Clamp((p.X - grabOffset - TrackBounds.X) / TrackBounds.Width, 0, 1) * 100);
                (gradient, selected) = NativeThemeGradientMath.Move(start, originIndex, offset);
                break;
        }
        InvalidateVisual();
        if (gesture == Gesture.Angle && midpointSelected)
            PreviewChanged?.Invoke(gradient!, selectedMidpoint, true);
        else
            PreviewChanged?.Invoke(gradient!, gesture == Gesture.Midpoint ? selectedMidpoint : selected, gesture == Gesture.Midpoint);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    { base.OnMouseMove(e); if (Dragging && IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) UpdateGesture(e.GetPosition(this)); }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!Dragging) return;
        EndGesture(e.GetPosition(this)); e.Handled = true;
    }

    internal void EndGesture(Point p)
    {
        if (!Dragging) return;
        UpdateGesture(p);
        var result = gradient!;
        bool midpoint = gesture != Gesture.Stop && midpointSelected;
        int index = midpoint ? selectedMidpoint : selected;
        origin = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        Committed?.Invoke(result, index, midpoint);
    }

    internal void CancelGesture()
    {
        if (origin is not { } start) return;
        gradient = start;
        if (gesture == Gesture.Midpoint) selectedMidpoint = originIndex;
        else selected = originIndex;
        origin = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        InvalidateVisual(); Cancelled?.Invoke();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    { base.OnLostMouseCapture(e); CancelGesture(); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && Dragging) { CancelGesture(); e.Handled = true; return; }
        if (gradient is not { } g || Dragging) return;
        if (e.Key is Key.Left or Key.Right)
        {
            int delta = e.Key == Key.Left ? -1 : 1;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) delta *= 5;
            if (midpointSelected)
                Committed?.Invoke(g.WithMidpoint(selectedMidpoint, Math.Clamp(g.MidpointAt(selectedMidpoint) + delta, 1, 99)), selectedMidpoint, true);
            else
            {
                var moved = NativeThemeGradientMath.Move(g, selected, g.Stops[selected].Position + delta);
                Committed?.Invoke(moved.Gradient, moved.Index, false);
            }
            e.Handled = true;
        }
    }

    protected override void OnIsKeyboardFocusedChanged(DependencyPropertyChangedEventArgs e)
    { base.OnIsKeyboardFocusedChanged(e); InvalidateVisual(); }
}
