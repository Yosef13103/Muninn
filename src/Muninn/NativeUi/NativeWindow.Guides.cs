using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;

namespace Muninn.NativeUi;

/// <summary>The two independent guides. Opening one never changes the other's progress or any recording setting.</summary>
internal enum GuideDestination { SetupReview, ExploreFeatures }

/// <summary>How a guide result reads. Every tag carries its word, never colour alone.</summary>
internal enum GuideSeverity { Info, Ready, Warning, Blocking }

public partial class NativeWindow
{
    internal const string SetupWorkspace = "Setup";
    internal const string ExploreWorkspace = "Explore";

    /// <summary>Opens a guide at its saved step. Explicit only: nothing opens Explore automatically.</summary>
    internal void OpenGuide(GuideDestination destination)
    {
        if (!LiveRecorderAllowed || closed) return;
        string workspace = destination == GuideDestination.SetupReview ? SetupWorkspace : ExploreWorkspace;
        if (CanNavigateWorkspace(workspace)) _ = ChangeNativeWorkspaceAsync(workspace);
    }

    /// <summary>
    /// Integration seam owned by Settings: its stable <c>OpenSetting(id)</c> implements this in a separate glue file.
    /// Without it the guide falls back to the existing category navigation.
    /// </summary>
    partial void OpenSettingFromGuide(string id, ref bool handled);

    private void OpenGuideSetting(string id, string fallbackCategory)
    {
        bool handled = false;
        OpenSettingFromGuide(id, ref handled);
        if (!handled) OpenPopoverSettings(fallbackCategory);
    }

    private void LeaveGuide() => Navigate("Clips");

    private static TextBlock GuideLine(string text, double size = 14, string ink = "Fg2")
    {
        var block = T(text, size, ink, size >= 16);
        block.TextWrapping = TextWrapping.Wrap;
        block.TextTrimming = TextTrimming.None;
        block.Margin = new Thickness(0, 0, 0, 6);
        return block;
    }

    private static TextBlock GuideHeading(string text, int level, double size)
    {
        var block = GuideLine(text, size, "Fg1");
        AutomationProperties.SetHeadingLevel(block, level == 1 ? AutomationHeadingLevel.Level1 : AutomationHeadingLevel.Level2);
        return block;
    }

    private static Button GuideButton(string text, string id, Action run, string style = "StandardButton", string? help = null)
    {
        var button = new Button { Content = text, MinHeight = 34, MinWidth = 76, Margin = new Thickness(0, 0, 8, 8) };
        Res(button, Control.StyleProperty, style);
        Res(button, FocusVisualStyleProperty, "SetupFocusRing");
        Auto(button, id, text);
        if (help != null) AutomationProperties.SetHelpText(button, help);
        button.Click += (_, _) => run();
        return button;
    }

    /// <summary>A text severity tag: word plus semantic token, readable in high contrast and without colour.</summary>
    private static Border GuideTag(GuideSeverity severity)
    {
        string token = severity switch
        {
            GuideSeverity.Ready => "Ok",
            GuideSeverity.Warning => "Warn",
            GuideSeverity.Blocking => "Err",
            _ => "Fg2",
        };
        var word = T(GuideText.Get(TagKey(severity)), 11, token, true);
        var tag = new Border
        {
            Child = word, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Top,
        };
        Res(tag, Border.BorderBrushProperty, token);
        return tag;
    }

    /// <summary>
    /// The scrolling card every guide screen uses. The shared focus-ring gutter keeps rings unclipped at the
    /// viewport edges; text wraps and actions wrap so 200% text and narrow windows never truncate.
    /// </summary>
    private ScrollViewer GuideSurface(StackPanel body, string id, string name)
    {
        var card = new Border
        {
            Child = body, Padding = new Thickness(24), Margin = new Thickness(16),
            CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
            MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Top,
        };
        Res(card, Border.BackgroundProperty, "Raised");
        Res(card, Border.BorderBrushProperty, "Line");
        var scroll = NativeFocusRing.Scroller(card);
        scroll.Margin = new Thickness(0);
        Auto(scroll, id, name);
        KeyboardNavigation.SetTabNavigation(body, KeyboardNavigationMode.Continue);
        return scroll;
    }

    /// <summary>
    /// Focus for a newly shown guide screen. The screen starts at its title; the primary action takes focus only
    /// when it and its focus ring are already in view, otherwise focusing it would scroll the title away, so the
    /// first content control (not the header action) takes focus instead.
    /// </summary>
    private void FocusGuideScreen(ScrollViewer scroll, Panel body, Control? primary, string headerActionId)
    {
        if (closed || !scroll.IsLoaded) return;
        scroll.ScrollToTop();
        scroll.UpdateLayout();
        var controls = Descendants<Control>(body).Where(c => c.IsVisible && c.IsEnabled && c.Focusable).ToArray();
        var target = primary is { IsEnabled: true } && GuideInView(scroll, primary) ? primary
            : controls.FirstOrDefault(c => AutomationProperties.GetAutomationId(c) != headerActionId) ?? controls.FirstOrDefault();
        if (target != null) FocusInWindow(target);
    }

    private static bool GuideInView(ScrollViewer scroll, FrameworkElement element)
    {
        var bounds = element.TransformToAncestor(scroll).TransformBounds(new Rect(element.RenderSize));
        return bounds.Top >= NativeFocusRing.Reach && bounds.Bottom + NativeFocusRing.Reach <= scroll.ViewportHeight;
    }

    /// <summary>A polite status line with a severity tag; blocking results are announced assertively.</summary>
    private sealed class GuideStatus
    {
        private readonly DockPanel line = new() { Margin = new Thickness(0, 10, 0, 8), Visibility = Visibility.Collapsed };
        private readonly ContentControl mark = new() { Focusable = false, IsTabStop = false };
        private readonly TextBlock text;
        private string current = "";
        private GuideSeverity severity;

        internal GuideStatus(string id)
        {
            text = GuideLine("");
            text.Margin = new Thickness(0);
            Auto(text, id, "");
            line.Children.Add(mark);
            line.Children.Add(text);
        }

        internal FrameworkElement Root => line;

        internal void Show(string message, GuideSeverity kind = GuideSeverity.Info)
        {
            if (current == message && severity == kind) return;
            current = message;
            severity = kind;
            text.Text = message;
            line.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            mark.Content = message.Length == 0 ? null : GuideTag(kind);
            AutomationProperties.SetName(text, message.Length == 0 ? "" : GuideText.Format("guide.status.announce", GuideText.Get(TagKey(kind)), message));
            AutomationProperties.SetLiveSetting(text, kind == GuideSeverity.Blocking ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
            if (message.Length > 0 && UIElementAutomationPeer.FromElement(text) is { } peer)
                peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }
}
