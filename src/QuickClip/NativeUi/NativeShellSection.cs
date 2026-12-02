using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace QuickClip.NativeUi;

/// <summary>Stable, keyboard-toggleable Library group. Only the group body moves;
/// the header, selection identity and unrelated sidebar controls remain mounted.</summary>
internal sealed class NativeShellSection : StackPanel
{
    private readonly Border body = new() { ClipToBounds = true };
    private readonly RotateTransform chevron = new();
    private int generation;
    internal ToggleButton Header { get; }
    internal StackPanel Items { get; } = new();
    internal bool Expanded { get; private set; }

    internal NativeShellSection(string name, bool expanded, Action<bool> changed)
    {
        Header = new ToggleButton
        {
            Height = 28, MinHeight = 0, MinWidth = 0, Padding = new Thickness(6, 0, 0, 0),
            Margin = new Thickness(0, 10, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        Header.SetResourceReference(StyleProperty, "SidebarSectionHeader");
        AutomationProperties.SetAutomationId(Header, "Section" + name);
        AutomationProperties.SetName(Header, name);
        AutomationProperties.SetHelpText(Header, "Expand or collapse this Library group.");
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var icon = new VIcon("chevr", 12) { RenderTransformOrigin = new Point(.5, .5), RenderTransform = chevron };
        icon.SetBinding(VIcon.InkProperty, new System.Windows.Data.Binding(nameof(Control.Foreground)) { Source = Header });
        row.Children.Add(icon);
        var label = new TextBlock { Text = name, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        label.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(Control.Foreground)) { Source = Header });
        row.Children.Add(label);
        Header.Content = row;
        body.Child = Items;
        Children.Add(Header);
        Children.Add(body);
        SetExpanded(expanded, false);
        Header.Click += (_, _) =>
        {
            SetExpanded(Header.IsChecked == true, true);
            changed(Expanded);
        };
        Unloaded += (_, _) => Complete();
    }

    internal void SetExpanded(bool expanded, bool animate)
    {
        if (!expanded && body.IsKeyboardFocusWithin) Header.Focus();
        double from = body.Visibility == Visibility.Visible ? body.ActualHeight : 0;
        if (body.HasAnimatedProperties && double.IsFinite(body.Height)) from = body.Height;
        double angle = chevron.Angle;
        Expanded = expanded;
        Header.IsChecked = expanded;
        AutomationProperties.SetItemStatus(Header, expanded ? "Expanded" : "Collapsed");
        int revision = ++generation;
        body.BeginAnimation(HeightProperty, null);
        chevron.BeginAnimation(RotateTransform.AngleProperty, null);
        chevron.Angle = expanded ? 90 : 0;
        body.IsHitTestVisible = body.IsEnabled = expanded;
        if (!animate || !IsLoaded || LayoutMotion.ReducedMotion || ActualWidth <= 0)
        {
            Complete();
            return;
        }

        body.Visibility = Visibility.Visible;
        Items.Measure(new Size(ActualWidth, double.PositiveInfinity));
        double target = expanded ? Items.DesiredSize.Height : 0;
        if (!double.IsFinite(from) || !double.IsFinite(target) || Math.Abs(target - from) < .5)
        {
            Complete();
            return;
        }
        body.Height = target;
        var duration = TimeSpan.FromMilliseconds(160);
        var transition = new DoubleAnimation(Math.Max(0, from), target, duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        };
        transition.Completed += (_, _) => { if (revision == generation) Complete(); };
        body.BeginAnimation(HeightProperty, transition);
        chevron.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(angle, chevron.Angle, duration) { FillBehavior = FillBehavior.Stop });
    }

    private void Complete()
    {
        generation++;
        body.BeginAnimation(HeightProperty, null);
        body.Height = double.NaN;
        body.Visibility = Expanded ? Visibility.Visible : Visibility.Collapsed;
        body.IsHitTestVisible = body.IsEnabled = Expanded;
        chevron.BeginAnimation(RotateTransform.AngleProperty, null);
        chevron.Angle = Expanded ? 90 : 0;
    }
}

/// <summary>Short, non-media entrance. Layout and hit geometry are committed first.
/// Never animate an HWND-hosting view or an already mounted workspace on resize.</summary>
internal static class NativeShellEntrance
{
    internal static void Apply(FrameworkElement element, bool animate, double x = 0, double y = 6)
    {
        // Only these UI-owned surfaces call this helper. Never replace their layout transform.
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = 1;
        if (element.RenderTransform is TranslateTransform old)
        {
            old.BeginAnimation(TranslateTransform.XProperty, null);
            old.BeginAnimation(TranslateTransform.YProperty, null);
        }
        element.RenderTransform = Transform.Identity;
        if (!animate || LayoutMotion.ReducedMotion) return;
        var move = new TranslateTransform();
        element.RenderTransform = move;
        DoubleAnimation Enter(double from) => new(from, 0, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        };
        if (x != 0) move.BeginAnimation(TranslateTransform.XProperty, Enter(x));
        if (y != 0) move.BeginAnimation(TranslateTransform.YProperty, Enter(y));
        element.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(.85, 1, TimeSpan.FromMilliseconds(160)) { FillBehavior = FillBehavior.Stop });
    }
}
