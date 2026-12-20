using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ComboBox = System.Windows.Controls.ComboBox;

namespace Muninn.NativeUi;

internal sealed partial class NativeSettingsView
{
    private void RouteSettingsWheel(object sender, MouseWheelEventArgs e)
    {
        // WPF marks the wheel handled even over an empty list or at its end.
        // Scrolling through a long page should not enter every list under the pointer.
        bool forward = false;
        for (var node = e.OriginalSource as DependencyObject; node != null && node != scroller;
             node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is ComboBox picker)
            {
                if (picker.IsDropDownOpen) return;
                forward = true; // Never change a closed picker by scrolling the page.
            }
            if (node is ScrollViewer inner)
            {
                bool canMove = e.Delta > 0 ? inner.VerticalOffset > 0 : inner.VerticalOffset < inner.ScrollableHeight;
                if (canMove && (inner.IsKeyboardFocusWithin || inner.TemplatedParent is UIElement { IsKeyboardFocusWithin: true }))
                    return;
                forward = true;
            }
        }
        if (!forward || e.Delta == 0) return;
        e.Handled = true;
        scroller.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = Mouse.MouseWheelEvent });
    }
}
