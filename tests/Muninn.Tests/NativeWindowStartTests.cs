using System.Windows;
using Muninn.NativeUi;

namespace Muninn.Tests;

public sealed class NativeWindowStartTests
{
    [Theory]
    // The reported screen at 125%: 2752x1112 free for a 1440x900 window.
    [InlineData(0, 0, 2752, 1112, 656, 106, 1440, 900)]
    // A screen smaller than the window, and one whose taskbar sits on the left.
    [InlineData(0, 0, 1280, 680, 0, 0, 1280, 680)]
    [InlineData(48, 0, 1872, 1080, 264, 90, 1440, 900)]
    public void A_first_open_stays_clear_of_the_taskbar(double x, double y, double width, double height,
        double left, double top, double expectedWidth, double expectedHeight) =>
        Assert.Equal(new Rect(left, top, expectedWidth, expectedHeight),
            NativeWindow.StartBounds(new Rect(x, y, width, height), new Size(1440, 900)));
}
