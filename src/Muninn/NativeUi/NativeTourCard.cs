using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Muninn.NativeUi;

/// <summary>
/// The card of a short tour, styled like the setup tour: position and an end action, progress, a title and why,
/// the numbered legend the coach fills, and Back/Next. It renders what it is given; the caller owns the flow.
/// </summary>
internal sealed class NativeTourCard : StackPanel
{
    private readonly UniformGrid progress = new() { Rows = 1, Margin = new Thickness(0, 10, -4, 14) };
    private readonly TextBlock position = Words(12, "Fg3", FontWeights.SemiBold);
    private readonly TextBlock title = Words(20, "Fg1", FontWeights.SemiBold);
    private readonly TextBlock hint = Words(13, "Fg2", FontWeights.Normal);

    internal Button Back { get; } = TourButton(GuideText.Get("tour.back"), "TourBack", "StandardButton");
    internal Button Next { get; } = TourButton("", "TourNext", "PrimaryButton");
    internal Button End { get; } = TourButton(GuideText.Get("tour.end"), "TourEnd", "GhostButton");
    internal StackPanel Legend { get; } = new() { Margin = new Thickness(0, 12, 0, 0) };
    internal string Heading => title.Text;

    internal NativeTourCard(string id, string name)
    {
        AutomationProperties.SetAutomationId(this, id);
        AutomationProperties.SetName(this, name);
        AutomationProperties.SetAutomationId(position, "TourPosition");
        AutomationProperties.SetAutomationId(title, "TourTitle");
        AutomationProperties.SetAutomationId(Legend, "TourLegend");
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        AutomationProperties.SetLiveSetting(position, AutomationLiveSetting.Polite);
        title.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        hint.Margin = new Thickness(0, 4, 0, 0);

        var top = new DockPanel();
        DockPanel.SetDock(End, Dock.Right);
        top.Children.Add(End);
        position.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(position);

        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(Back, Dock.Left);
        DockPanel.SetDock(Next, Dock.Right);
        Back.TabIndex = 0; Next.TabIndex = 1;
        KeyboardNavigation.SetTabNavigation(footer, KeyboardNavigationMode.Local);
        footer.Children.Add(Back);
        footer.Children.Add(Next);

        foreach (var part in new UIElement[] { top, progress, title, hint, Legend, footer }) Children.Add(part);
    }

    /// <summary>Shows step <paramref name="index"/> of <paramref name="count"/>.</summary>
    internal void Show(int index, int count, string heading, string why, string next)
    {
        if (progress.Children.Count != count)
        {
            progress.Children.Clear();
            progress.Columns = count;
            for (int i = 0; i < count; i++)
                progress.Children.Add(new Border { Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 4, 0) });
        }
        for (int i = 0; i < count; i++)
            ((Border)progress.Children[i]).SetResourceReference(Border.BackgroundProperty, i <= index ? "AccentFg" : "Press");
        position.Text = GuideText.Format("tour.position", index + 1, count);
        AutomationProperties.SetName(progress, position.Text);
        title.Text = heading;
        hint.Text = why;
        Back.IsEnabled = index > 0;
        Next.Content = next;
        AutomationProperties.SetName(Next, next);
    }

    private static TextBlock Words(double size, string ink, FontWeight weight)
    {
        var text = new TextBlock { FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, ink);
        return text;
    }

    private static Button TourButton(string label, string id, string style)
    {
        var button = new Button { Content = label };
        button.SetResourceReference(StyleProperty, style);
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, label);
        return button;
    }
}
