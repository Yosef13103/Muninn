using Muninn.NativeUi;
using Muninn.Recording;
using System.Runtime.InteropServices;
using System.Windows;

namespace Muninn.Tests;

public class NativeStartupRegressionTests
{
    [Theory]
    [InlineData(900, 1, 1920, 900)]
    [InlineData(900, 1.25, 1920, 1125)]
    [InlineData(620, 1.5, 768, 768)]
    [InlineData(900, 2, 1366, 1366)]
    public void Window_tracking_minimum_scales_to_monitor_pixels_and_fits_work_area(
        double minimum, double scale, int available, int expected) =>
        Assert.Equal(expected, NativeWindow.MinimumTrack(minimum, scale, available));

    [Theory]
    [InlineData(0, 0, 0, 0, 1920, 1032, 0, 0, 1920, 1032)]
    [InlineData(-2560, 0, -2496, 0, 0, 1440, 64, 0, 2496, 1440)]
    [InlineData(0, -2160, 0, -2088, 3840, 0, 0, 72, 3840, 2088)]
    [InlineData(1920, -300, 1920, -300, 3400, 600, 0, 0, 1480, 900)]
    public void Maximize_reserves_the_taskbar_in_monitor_pixels(int x, int y, int left, int top, int right,
        int bottom, int dx, int dy, int width, int height) =>
        Assert.Equal(new Int32Rect(dx, dy, width, height), NativeWindow.MaximizeArea(x,y,left,top,right,bottom));

    [Fact]
    public void Missing_capture_dependencies_do_not_resolve_from_the_process_search_path()
    {
        var dir = Directory.CreateTempSubdirectory();
        try { Assert.Throws<DllNotFoundException>(() => CaptureNativeLoader.Load(dir.FullName)); }
        finally { dir.Delete(); }
    }

    [Fact]
    public void Bundled_capture_loads_without_recording_or_initializing_the_recorder()
    {
        if (!CaptureEngine.IsAvailable) return;
        nint module = CaptureNativeLoader.Load(AppContext.BaseDirectory);
        try { Assert.NotEqual(0, NativeLibrary.GetExport(module, "qc_discord_border_access")); }
        finally { NativeLibrary.Free(module); }
    }
}
