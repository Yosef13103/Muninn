using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Muninn.NativeUi;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;

namespace Muninn.Tests;

public sealed partial class NativeSettingsPresentationTests
{
    [Fact]
    public Task All_settings_wheel_reaches_history_and_scrolls_back_over_lists_and_closed_pickers() => WithSettings(settings =>
    {
        using var buffer = new DiagnosticBuffer();
        var history = new NativeDiagnosticHistoryAccess(() => false, () => false, () => Guid.Empty,
            (_, _) => throw new InvalidOperationException(), () => throw new InvalidOperationException(),
            () => throw new InvalidOperationException(), _ => throw new InvalidOperationException(), () => false, () => false, _ => false);
        var output = new NativeDiagnosticOutput(_ => true, _ => throw new InvalidOperationException(),
            () => throw new InvalidOperationException(), (_, _) => throw new InvalidOperationException());
        var view = DiagnosticFixture(settings, buffer, () => true, () => true, () => ReadDiagnosticFixture(buffer), output, history: history);
        view.SelectFromShell("all");
        Arrange(view, 1212);
        var page = Find<ScrollViewer>(view, "SettingsContentScroll");
        var budget = Find<ComboBox>(view, "DiagnosticHistoryBudget");
        var events = Find<ListBox>(view, "DiagnosticEvents");
        var status = Find<TextBlock>(view, "DiagnosticSessionStatus");
        var inner = DescendantScroller(events);
        Assert.NotNull(inner);
        Assert.True(page.ScrollableHeight > page.ViewportHeight);
        Assert.NotNull(page.Background);
        page.ScrollToBottom();
        Arrange(view, 1212);
        Assert.InRange(Bounds(status, page).Bottom, 1, page.ActualHeight);
        Assert.Equal(page.ScrollableHeight, page.VerticalOffset, 2);

        void Wheel(UIElement target, int delta)
        {
            double before = page.VerticalOffset;
            var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
                { RoutedEvent = Mouse.PreviewMouseWheelEvent };
            target.RaiseEvent(wheel);
            Assert.True(wheel.Handled);
            Arrange(view, 1212);
            Assert.True(delta > 0 ? page.VerticalOffset < before : page.VerticalOffset > before);
        }

        Wheel(budget, 120);
        Wheel(inner, 120);
        Wheel(inner, -120);
        Wheel(budget, -120);
        Assert.Equal(128, budget.SelectedItem);
        Assert.Equal(page.ScrollableHeight, page.VerticalOffset, 2);

        // Refresh the diagnostics list under the pointer. A populated list without
        // focus must not trap the wheel, even when it has its own scroll range.
        events.ItemsSource = Enumerable.Range(0, 100).Select(i => $"Synthetic event {i}").ToArray();
        Arrange(view, 1212);
        Assert.True(inner.ScrollableHeight > 0);
        page.ScrollToBottom();
        Arrange(view, 1212);
        Wheel(inner, 120);
        Wheel(inner, -120);
        Assert.Equal(0, inner.VerticalOffset);
        Assert.InRange(Bounds(status, page).Bottom, 1, page.ActualHeight);

        static ScrollViewer? DescendantScroller(DependencyObject root)
        {
            if (root is ScrollViewer viewer) return viewer;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                if (DescendantScroller(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
            return null;
        }
    });
}
