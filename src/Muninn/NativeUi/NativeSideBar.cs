using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Muninn.NativeUi;

/// <summary>
/// The left sidebar of a workspace other than Clips: same width, surface and narrow-window behaviour. It is always
/// shown beside wide content; in a narrow window it hides behind <see cref="Toggle"/>, as the Clips drawer does.
/// </summary>
internal sealed class NativeSideBar : Border
{
    // The shell's 1100 breakpoint less its 68 rail: a workspace only knows its own width.
    internal const double NarrowBelow = 1032;

    internal StackPanel Items { get; } = new() { Margin = new Thickness(0, 4, 0, 4) };
    internal Button Toggle { get; }
    private bool narrow, drawer;

    internal NativeSideBar(string title, string id, double width = 248)
    {
        Width = width;
        BorderThickness = new Thickness(0, 0, 1, 0);
        AutomationProperties.SetAutomationId(this, id);
        SetResourceReference(BackgroundProperty, "WorkspaceSidebar");
        SetResourceReference(BorderBrushProperty, "Line");
        var heading = new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(14, 14, 10, 4) };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "Fg1");
        var panel = new DockPanel();
        DockPanel.SetDock(heading, Dock.Top);
        panel.Children.Add(heading);
        panel.Children.Add(new ScrollViewer
        {
            Content = Items, Focusable = false, Padding = new Thickness(8, 4, 8, 8),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        Child = panel;

        var glyph = new VIcon("menu");
        glyph.SetResourceReference(VIcon.InkProperty, "Fg1");
        Toggle = new Button { Content = glyph, Width = 30, Height = 30, MinWidth = 30, Padding = new Thickness(0), Margin = new Thickness(0, 0, 8, 0), Visibility = Visibility.Collapsed };
        Toggle.SetResourceReference(StyleProperty, "GhostButton");
        AutomationProperties.SetAutomationId(Toggle, id + "Toggle");
        Toggle.Click += (_, _) => { drawer = !drawer; Apply(); };
        Name(false);
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || !narrow || !drawer) return;
            Close();
            Toggle.Focus();
            e.Handled = true;
        };
    }

    /// <summary>A quiet group label, matching the Clips section headers.</summary>
    internal static TextBlock Section(string text)
    {
        var label = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 14, 0, 6) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        AutomationProperties.SetHeadingLevel(label, AutomationHeadingLevel.Level2);
        return label;
    }

    internal void Fit(double available)
    {
        if (available <= 0) return;
        bool next = available <= NarrowBelow;
        if (next == narrow) return;
        narrow = next;
        drawer = false;
        Apply();
    }

    /// <summary>Closes the narrow-window drawer after a choice; a wide sidebar stays.</summary>
    internal void Close()
    {
        if (!drawer) return;
        drawer = false;
        Apply();
    }

    private void Apply()
    {
        bool shown = !narrow || drawer;
        if (!shown && IsKeyboardFocusWithin) Toggle.Focus();
        Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        Toggle.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
        Name(drawer);
    }

    private void Name(bool open)
    {
        string text = open ? "Hide filters" : "Show filters";
        AutomationProperties.SetName(Toggle, text);
        AutomationProperties.SetItemStatus(Toggle, open ? "Expanded" : "Collapsed");
        Toggle.ToolTip = text;
    }
}
