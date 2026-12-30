using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Muninn.NativeUi;

namespace Muninn.Tests;

// Keyboard-focus visibility at component level: the shared focus ring must never be clipped by the viewport that
// holds its control, for every in-window dialog the host builds, at several window sizes.
[Collection("WPF controls")]
public sealed class NativeFocusRingTests
{
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T current) yield return current;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private static Rect Bounds(FrameworkElement element, FrameworkElement ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));

    /// <summary>Every scroll viewport between a control and the dialog must contain the control's whole focus ring.</summary>
    private static void AssertRingFits(FrameworkElement root, FrameworkElement button, string context)
    {
        var ring = Bounds(button, root);
        ring.Inflate(NativeFocusRing.Reach, NativeFocusRing.Reach);
        for (DependencyObject? up = VisualTreeHelper.GetParent(button); up != null; up = VisualTreeHelper.GetParent(up))
        {
            if (up is not ScrollContentPresenter viewport) continue;
            var clip = Bounds(viewport, root);
            Assert.True(clip.Contains(ring),
                $"{context}: focus ring {ring} of {AutomationProperties.GetAutomationId(button)} is clipped by the scroll viewport {clip}");
        }
    }

    private static void Layout(NativeWindow window, double width, double height)
    {
        var root = (FrameworkElement)window.Content;
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
    }

    private static void Dispose(NativeWindow window) =>
        typeof(NativeWindow).GetMethod("DisposeWindow", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);

    [Theory]
    [InlineData(1100, 720)]
    [InlineData(640, 480)]
    [InlineData(360, 420)]   // narrow: buttons wrap and the viewport may scroll
    public Task Move_to_deleted_dialog_keeps_the_whole_focus_ring_on_every_button(double width, double height) => NativeOverlayTests.Sta(async () =>
    {
        var window = new NativeWindow();
        try
        {
            var pending = window.ConfirmLibraryOverlayAsync("Move to deleted",
                "Move 3 selected clip(s) to Deleted? Original files remain retained and can be restored.", "Move to deleted");
            Layout(window, width, height);
            var root = (FrameworkElement)window.Content;
            var card = Descendants<NativeDialogBorder>(root).Single();
            var buttons = Descendants<Button>(card).ToArray();
            Assert.Contains(buttons, b => AutomationProperties.GetAutomationId(b) == "ConfirmLibraryOperation");
            Assert.True(buttons.Length >= 2);
            foreach (var button in buttons) AssertRingFits(root, button, $"{width}x{height}");
            // Cancel is the safe default; the destructive-sounding accept is never the initial focus.
            var overlay = Assert.IsType<NativeOverlaySession>(typeof(NativeWindow)
                .GetField("activeOverlay", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window));
            var cancel = Assert.IsType<Button>(overlay.InitialFocus);
            Assert.Equal("Cancel", Descendants<TextBlock>(cancel).First().Text);
            Assert.True(overlay.RequestDismiss(false));
            Assert.False(await pending);
        }
        finally { Dispose(window); }
    });

    [Fact]
    public Task Confirmation_and_prompt_dialogs_keep_the_whole_focus_ring_too() => NativeOverlayTests.Sta(async () =>
    {
        foreach (var destructive in new[] { false, true })
        {
            var window = new NativeWindow();
            try
            {
                var pending = window.ConfirmOperationOverlayAsync("Delete originals", "This cannot be undone.", "Delete", destructive);
                Layout(window, 700, 500);
                var root = (FrameworkElement)window.Content;
                foreach (var button in Descendants<Button>(Descendants<NativeDialogBorder>(root).Single()))
                    AssertRingFits(root, button, "confirmation destructive=" + destructive);
                var overlay = Assert.IsType<NativeOverlaySession>(typeof(NativeWindow)
                    .GetField("activeOverlay", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window));
                Assert.Equal("Cancel", Descendants<TextBlock>(Assert.IsType<Button>(overlay.InitialFocus)).First().Text);
                overlay.RequestDismiss(false);
                Assert.False(await pending);
            }
            finally { Dispose(window); }
        }
    });

    [Fact]
    public Task The_gutter_adds_no_visible_offset_to_dialog_content() => NativeOverlayTests.Sta(() =>
    {
        var inner = new Border { Width = 200, Height = 40, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        var scroller = NativeFocusRing.Scroller(inner);
        var host = new Grid { Width = 300, Height = 100, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        host.Children.Add(scroller);
        host.Measure(new Size(300, 100));
        host.Arrange(new Rect(0, 0, 300, 100));
        host.UpdateLayout();
        var at = inner.TransformToAncestor(host).Transform(new Point(0, 0));
        // Padding inside and the same negative margin outside: the content lands exactly where it would have without a gutter.
        Assert.Equal(0, at.X, 3);
        Assert.Equal(0, at.Y, 3);
        return Task.CompletedTask;
    });
}
