using System.Windows;
using System.Windows.Controls;

namespace Muninn.NativeUi;

/// <summary>
/// The shared focus ring (<c>FocusRing</c> / <c>FocusRingLarge</c> in Design.xaml) is drawn 4px outside its control with a
/// 2px stroke, so it reaches <see cref="Reach"/> px past the control edge. A scroll viewport clips everything outside
/// its bounds, adorners included, so a focusable control that sits flush against a viewport edge (the last row of a
/// dialog's buttons) lost the bottom or side of its ring. This keeps the clip rectangle at least that far from the content.
/// </summary>
internal static class NativeFocusRing
{
    /// <summary>How far the shared ring extends beyond its control, in device-independent pixels.</summary>
    internal const double Reach = 5;
    /// <summary>Breathing room kept inside every scroll viewport that holds focusable content.</summary>
    internal const double Gutter = 6;

    /// <summary>
    /// A vertical scroller whose viewport extends <see cref="Gutter"/> px past <paramref name="content"/> on every side,
    /// while the content itself stays exactly where it would have been: padding inside, equal negative margin outside.
    /// </summary>
    internal static ScrollViewer Scroller(FrameworkElement content) => new()
    {
        Content = new Border { Padding = new Thickness(Gutter), Child = content },
        Margin = new Thickness(-Gutter),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = false,
    };
}
