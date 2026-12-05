using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using QuickClip.Themes;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace QuickClip.NativeUi;

internal static class NativeThemeCardLayout
{
    internal static void AttachStyles(FrameworkElement host)
    {
        host.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/" + typeof(NativeThemeCardLayout).Assembly.GetName().Name +
                ";component/NativeUi/ThemeCardControls.xaml", UriKind.Relative)
        });
    }

    internal static void ApplyColors(FrameworkElement host, string? theme)
    {
        // The inspector retains legible chrome even when the draft contains unreadable colors.
        string[] keys = ["Panel", "Input", "Control", "Press", "Line", "Strong", "Ink", "Muted",
            "FocusBrush", "Accent", "AccentHover", "OnAccent", "CheckFill", "Ok", "Warn"];
        string[] values = ThemeResources.ThemeChoiceFrom(theme ?? "Dark") switch
        {
            ThemeChoice.Light => ["FFFFFF","E9E9EC","F3F3F5","E0E0E6","D6D6DD","B6B6C0","18181B","55555E",
                "6223D0","6D28D9","6223D0","FFFFFF","FFFFFF","0B7D55","8F5400"],
            ThemeChoice.Amoled => ["13151A","08090B","181B21","282D36","30343D","414957","EDEDEF","B0B8C5",
                "A6CDFF","7C3AED","6D28D9","FFFFFF","FFFFFF","64D8A1","F0B44C"],
            _ => ["272B33","20232B","2B3039","343D4A","414650","626B7B","EDEDEF","B0B8C5",
                "A8CDFF","7C3AED","6D28D9","FFFFFF","FFFFFF","64D8A1","F0B44C"],
        };
        Brush[]? highContrast = SystemParameters.HighContrast
            ? [SystemColors.WindowBrush, SystemColors.WindowBrush, SystemColors.ControlBrush,
                SystemColors.ControlBrush, SystemColors.WindowTextBrush, SystemColors.WindowTextBrush,
                SystemColors.WindowTextBrush, SystemColors.WindowTextBrush, SystemColors.HighlightBrush,
                SystemColors.HighlightBrush, SystemColors.HighlightBrush, SystemColors.HighlightTextBrush,
                SystemColors.WindowBrush, SystemColors.WindowTextBrush, SystemColors.WindowTextBrush]
            : null;
        for (int i = 0; i < keys.Length; i++)
            host.Resources["ThemeCard" + keys[i]] = highContrast?[i] ??
                ThemeResources.Frozen((Color)ColorConverter.ConvertFromString("#" + values[i]));
    }

    internal static T Style<T>(T control, string style) where T : FrameworkElement
    {
        control.SetResourceReference(FrameworkElement.StyleProperty, "ThemeCard" + style);
        return control;
    }

    internal static T Id<T>(T element, string id, string? name = null) where T : DependencyObject
    {
        AutomationProperties.SetAutomationId(element, id);
        if (name is not null) AutomationProperties.SetName(element, name);
        return element;
    }

    internal static Button Button(string text, string id, string style = "Button") =>
        Id(Style(new Button { Content = text }, style), id);

    internal static TextBlock Text(string text, double size = 12, string color = "Muted", FontWeight? weight = null)
    {
        var label = new TextBlock
        {
            Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap,
            FontWeight = weight ?? FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center,
        };
        label.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        label.SetResourceReference(TextBlock.ForegroundProperty, "ThemeCard" + color);
        return label;
    }

    internal static TextBlock Heading(string text, double size = 13) => Text(text, size, "Ink", FontWeights.SemiBold);

    internal static StackPanel Stack(params UIElement[] elements)
    {
        var stack = new StackPanel();
        foreach (var element in elements) stack.Children.Add(element);
        return stack;
    }

    internal static StackPanel Field(string label, Control input)
    {
        var caption = Text(label, 11);
        caption.Margin = new Thickness(0, 0, 0, 4);
        AutomationProperties.SetLabeledBy(input, caption);
        return Stack(caption, input);
    }

    internal static DockPanel Trailing(UIElement leading, UIElement trailing)
    {
        var dock = new DockPanel();
        DockPanel.SetDock(trailing, Dock.Right);
        dock.Children.Add(trailing);
        dock.Children.Add(leading);
        return dock;
    }

    internal static WrapPanel Buttons(params Button[] buttons)
    {
        var row = new WrapPanel();
        foreach (var button in buttons)
        {
            button.Margin = new Thickness(0, 0, button == buttons[^1] ? 0 : 6, 4);
            row.Children.Add(button);
        }
        return row;
    }

    internal static Grid Columns(double gap, params FrameworkElement[] controls)
    {
        var row = new Grid();
        for (int i = 0; i < controls.Length; i++)
        {
            if (i != 0) row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(controls[i], 2 * i);
            row.Children.Add(controls[i]);
        }
        return row;
    }

    internal static Border Divider(double top, double bottom)
    {
        var rule = new Border { Height = 1, Margin = new Thickness(0, top, 0, bottom) };
        rule.SetResourceReference(Border.BackgroundProperty, "ThemeCardLine");
        return rule;
    }

    internal static Expander Disclosure(string title, string id, UIElement content) =>
        Id(Style(new Expander { Header = title, Content = content }, "Expander"), id);

    internal static Border Swatch(double width, double height)
    {
        var swatch = new Border { Width = width, Height = height, CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center };
        swatch.SetResourceReference(Border.BorderBrushProperty, "ThemeCardStrong");
        return swatch;
    }

    internal static StackPanel ColorField(TextBlock label, Button choose, TextBox hex, Border swatch)
    {
        choose.Content = SwatchLabel(swatch, "Choose color", 12, 7);
        choose.Margin = new Thickness(0, 0, 7, 0);
        choose.Padding = new Thickness(8, 0, 8, 0);
        hex.Width = 114;
        hex.FontFamily = new FontFamily("Consolas");
        AutomationProperties.SetLabeledBy(hex, label);
        label.Margin = new Thickness(0, 0, 0, 4);
        return Stack(label, new WrapPanel { Children = { choose, hex } });
    }

    internal static StackPanel SwatchLabel(Border swatch, string label, double size, double gap)
    {
        swatch.Margin = new Thickness(0, 0, gap, 0);
        return new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Children =
            { swatch, new TextBlock { Text = label, FontSize = size, VerticalAlignment = VerticalAlignment.Center } } };
    }
}

// Measures both arrangements from the assigned card width without reparenting live controls.
internal sealed class NativeThemeCardColumns(
    double breakpoint, double gap, Func<double, double> firstWidth, bool divide = false) : System.Windows.Controls.Panel
{
    private bool stacked;
    private double leadingWidth;

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsFinite(available.Width) ? available.Width : 900;
        stacked = width < breakpoint;
        leadingWidth = Math.Min(firstWidth(width), width);
        var first = InternalChildren[0];
        var second = InternalChildren[1];
        first.Measure(new Size(stacked ? width : leadingWidth, double.PositiveInfinity));
        second.Measure(new Size(stacked ? width : Math.Max(0, width - leadingWidth - gap), double.PositiveInfinity));
        return new Size(width, stacked ? first.DesiredSize.Height + gap + second.DesiredSize.Height :
            Math.Max(first.DesiredSize.Height, second.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var first = InternalChildren[0];
        var second = InternalChildren[1];
        double y = stacked ? first.DesiredSize.Height + gap : 0;
        double x = stacked ? 0 : leadingWidth + gap;
        first.Arrange(new Rect(0, 0, stacked ? final.Width : leadingWidth, stacked ? first.DesiredSize.Height : final.Height));
        second.Arrange(new Rect(x, y, Math.Max(0, final.Width - x), stacked ? second.DesiredSize.Height : final.Height));
        InvalidateVisual();
        return final;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (!divide || TryFindResource("ThemeCardLine") is not Brush brush) return;
        double height = InternalChildren[0].DesiredSize.Height;
        dc.DrawRectangle(brush, null, stacked
            ? new Rect(0, height + gap / 2, ActualWidth, 1)
            : new Rect(leadingWidth + gap / 2, 0, 1, height));
    }
}

internal sealed class NativeThemeWidthCap : Decorator
{
    private readonly double cap;

    internal NativeThemeWidthCap(double cap, FrameworkElement child)
    {
        this.cap = cap;
        Child = child;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
    }

    protected override Size MeasureOverride(Size constraint)
    {
        double width = Math.Min(cap, constraint.Width);
        Child.Measure(new Size(width, constraint.Height));
        return new Size(width, Child.DesiredSize.Height);
    }
}
