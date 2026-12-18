using System.Windows;
using System.Windows.Threading;
using Muninn.NativeUi;

namespace Muninn.Tests;

[Collection("WPF controls")]
public sealed class TrayPlacementTests
{
    private sealed class DesktopFactAttribute : FactAttribute
    {
        public DesktopFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("MUNINN_TEST_TRAY_DESKTOP") != "1")
                Skip = "Run with MUNINN_TEST_TRAY_DESKTOP=1 on an isolated Windows desktop.";
        }
    }

    [DesktopFact]
    public Task X_recreates_the_window_at_its_latest_bounds_and_restores_maximized_state() =>
        NativeOverlayTests.Sta(async () =>
        {
            var placement = new NativeWindow.TrayPlacement();
            async Task<NativeWindow> Open()
            {
                var window = new NativeWindow
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = 3, Top = 4, Width = 900, Height = 620,
                    ShowActivated = false, ShowInTaskbar = false
                };
                placement.Attach(window);
                window.Show();
                var ready = typeof(NativeWindow).GetField("libraryReady",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                while (!(bool)ready.GetValue(window)!) await Task.Delay(10);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                return window;
            }

            static async Task Close(NativeWindow window)
            {
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                window.Closed += (_, _) => closed.SetResult();
                window.Close();
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(4));
            }

            var first = await Open();
            first.Left = 75;
            first.Top = 48;
            first.Width = 986;
            first.Height = 677;
            var bounds = first.RestoreBounds;
            await Close(first);

            var second = await Open();
            Assert.Equal(WindowState.Normal, second.WindowState);
            Assert.Equal(bounds, second.RestoreBounds);
            second.Left += 26;
            second.Top += 12;
            var moved = second.RestoreBounds;
            second.WindowState = WindowState.Maximized;
            await Close(second);

            var third = await Open();
            Assert.Equal(WindowState.Maximized, third.WindowState);
            third.WindowState = WindowState.Normal;
            Assert.Equal(moved, third.RestoreBounds);
            third.WindowState = WindowState.Minimized;
            await Close(third);

            var fourth = await Open();
            Assert.Equal(WindowState.Normal, fourth.WindowState);
            Assert.Equal(moved, fourth.RestoreBounds);
            await Close(fourth);
        });
}
