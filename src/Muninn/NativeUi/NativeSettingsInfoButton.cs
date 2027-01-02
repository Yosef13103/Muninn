using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using Brushes = System.Windows.Media.Brushes;

namespace Muninn.NativeUi;

// Shared read-only contextual help. Never takes mouse capture.
internal sealed class NativeSettingsInfoButton : Button
{
    private readonly Popup help;
    private Window? owner;
    private bool pinned;
    internal bool HelpOpen => help.IsOpen;
    internal bool Pinned => pinned;

    internal NativeSettingsInfoButton(string id, string name, string text, UIElement? illustration = null)
    {
        Width = Height = 22;
        MinWidth = MinHeight = 0;
        Padding = new Thickness(0);
        // The 22px target must not make its title line taller than one without help,
        // or the text under it sits lower than everywhere else.
        Margin = new Thickness(6, -3, 0, -3);
        VerticalAlignment = VerticalAlignment.Center;
        FocusVisualStyle = null;
        var icon = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M8,1 A7,7 0 1 1 7.99,1 Z M8,7 V11 M8,4.6 V4.8"),
            Width = 15, Height = 15, Stretch = Stretch.Uniform, StrokeThickness = 1.4,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false
        };
        icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Fg2");
        Content = icon;
        var surface = new FrameworkElementFactory(typeof(Border), "surface");
        surface.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        surface.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        surface.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
        surface.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, System.Windows.HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        surface.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = surface };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Raised2"), "surface"));
        template.Triggers.Add(hover);
        var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("Fg2"), "surface"));
        template.Triggers.Add(focus);
        Template = template;

        var words = new StackPanel();
        if (illustration != null) words.Children.Add(illustration);
        var message = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        message.SetResourceReference(TextBlock.ForegroundProperty, "Fg1");
        message.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        words.Children.Add(message);
        var bubble = new Border
        {
            Child = words, MaxWidth = 320, Padding = new Thickness(12),
            CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            IsHitTestVisible = false
        };
        bubble.SetResourceReference(Border.BackgroundProperty, "Raised2");
        bubble.SetResourceReference(Border.BorderBrushProperty, "Line2");
        help = new Popup
        {
            Child = bubble, PlacementTarget = this, Placement = PlacementMode.Bottom,
            VerticalOffset = 4, AllowsTransparency = true, StaysOpen = true, Focusable = false,
            IsHitTestVisible = false
        };
        AutomationProperties.SetAutomationId(this, id);
        AutomationProperties.SetName(this, name);
        AutomationProperties.SetHelpText(this, text);
        MouseEnter += (_, _) => OpenHelp();
        MouseLeave += (_, _) => { if (!pinned && !IsKeyboardFocused) DismissHelp(); };
        GotKeyboardFocus += (_, _) => OpenHelp();
        LostKeyboardFocus += (_, _) => DismissHelp();
        Click += (_, _) => { if (pinned) DismissHelp(); else { pinned = true; OpenHelp(); } };
        help.Closed += (_, _) => pinned = false;
        IsVisibleChanged += (_, _) => { if (!IsVisible) DismissHelp(); };
        IsEnabledChanged += (_, _) => { if (!IsEnabled) DismissHelp(); };
        Loaded += (_, _) =>
        {
            DetachOwner();
            owner = Window.GetWindow(this);
            if (owner == null) return;
            owner.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(OutsideClick), true);
            owner.AddHandler(Keyboard.PreviewKeyDownEvent, new System.Windows.Input.KeyEventHandler(Escape), true);
            owner.Deactivated += Deactivated;
        };
        Unloaded += (_, _) => { DismissHelp(); DetachOwner(); };
    }

    private void OpenHelp()
    {
        if (IsLoaded && IsVisible && IsEnabled) help.IsOpen = true;
        else pinned = false;
    }

    internal void DismissHelp()
    {
        pinned = false;
        help.IsOpen = false;
    }

    private void OutsideClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (help.IsOpen && !IsMouseOver) DismissHelp();
    }

    private void Escape(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !help.IsOpen) return;
        DismissHelp();
        e.Handled = true;
    }

    private void Deactivated(object? sender, EventArgs e) => DismissHelp();

    private void DetachOwner()
    {
        if (owner == null) return;
        owner.RemoveHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(OutsideClick));
        owner.RemoveHandler(Keyboard.PreviewKeyDownEvent, new System.Windows.Input.KeyEventHandler(Escape));
        owner.Deactivated -= Deactivated;
        owner = null;
    }
}
