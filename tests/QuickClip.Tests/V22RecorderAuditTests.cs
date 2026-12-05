using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using QuickClip.NativeUi;
using QuickClip.Recording;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class V22RecorderAuditTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Rejected_desktop_request_remains_visible_after_status_refresh(bool throws) => OnSta(() =>
    {
        int requests = 0, reads = 0;
        var status = new ManualDesktopStatus(true, true, ManualDesktopAvailability.Eligible, "Fixture display",
            false, false, false, ManualDesktopPhase.Idle, true, false, null);
        using var controller = NoFrameController();
        using var popover = new NativeRecordingPreviewPopover(new Window(), new NativeCaptureStatus(),
            controller, () => true, surfaceOpen: () => true, showFrames: false,
            readManual: () =>
            {
                reads++;
                return Task.FromResult(status);
            },
            requestManual: start =>
            {
                Assert.True(start);
                requests++;
                return throws ? Task.FromException<bool>(new IOException("Fixture request failed")) : Task.FromResult(false);
            });
        popover.PrepareAdmission();
        popover.StartVisiblePolling();
        var action = Find<ToggleButton>(popover.PresentationRoot, "PopoverManualDesktop");
        var reason = Find<TextBlock>(popover.PresentationRoot, "DesktopCaptureReason");
        Assert.True(action.IsEnabled);
        Assert.Contains("Fixture display", reason.Text);

        action.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        Assert.Equal(1, requests);
        Assert.Equal(2, reads);
        Assert.True(action.IsEnabled);
        Assert.False(popover.FramePolling);
        Assert.Contains("request", reason.Text, StringComparison.OrdinalIgnoreCase);
    });

    [Fact]
    public Task Off_popover_reports_master_prerequisite_without_sending_a_desktop_command() => OnSta(() =>
    {
        int requests = 0;
        var settings = new AppSettings { RecordingEnabled = false, DesktopCaptureEnabled = true };
        var admission = ManualDesktopAdmission.Inspect(settings, true, true,
            () => throw new InvalidOperationException("Do not enumerate displays while off"));
        var status = ManualDesktopStatus.Project(settings, admission, null, requested: false);
        using var controller = NoFrameController();
        using var popover = new NativeRecordingPreviewPopover(new Window(), new NativeCaptureStatus(),
            controller, () => true, surfaceOpen: () => true, showFrames: false,
            readManual: () => Task.FromResult(status), requestManual: _ =>
            {
                requests++;
                return Task.FromResult(true);
            });
        popover.PrepareAdmission();
        popover.StartVisiblePolling();
        var action = Find<ToggleButton>(popover.PresentationRoot, "PopoverManualDesktop");
        Assert.False(action.IsEnabled);
        Assert.Equal(admission.Reason, Find<TextBlock>(popover.PresentationRoot, "DesktopCaptureReason").Text);
        action.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.Equal(0, requests);
        Assert.True(settings.DesktopCaptureEnabled);
        Assert.False(settings.RecordingEnabled);
        Assert.False(popover.FramePolling);
    });

    [Fact]
    public Task Guide_rejected_step_keeps_current_route_and_pause_preserves_progress() => OnSta(() =>
    {
        var settings = new AppSettings { RecordingEnabled = false, GuidedSetupStep = 5 };
        var routes = new List<int>();
        var guide = new NativeSettingsView.SetupGuide(settings, () => true, step =>
        {
            if (step == 9) return false;
            settings.GuidedSetupStep = step;
            return true;
        }, () => throw new InvalidOperationException("Review was not requested"),
            () => throw new InvalidOperationException("Completion was not requested"), routes.Add);
        guide.Attach(new Border());
        guide.Card.Start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(5, Assert.Single(routes));
        Assert.True(guide.OnGamesStep);

        guide.Card.Next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(5, Assert.Single(routes));
        Assert.Equal(5, settings.GuidedSetupStep);
        Assert.Contains("Could not save", guide.Card.Status.Text);

        guide.Card.Pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(guide.Active);
        Assert.Equal(5, AppSettings.Parse(settings.ToJson()).GuidedSetupStep);
        Assert.False(settings.RecordingEnabled);
    });

    private static RecordingPreviewController NoFrameController() => new(
        _ => throw new InvalidOperationException("No frame admission is expected"),
        (_, _) => throw new InvalidOperationException("No frame reads are expected"),
        _ => throw new InvalidOperationException("There is no lease to dismiss"),
        _ => throw new InvalidOperationException("There is no lease to release"));

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject
    {
        return Descendants(root).OfType<T>().Single(element => AutomationProperties.GetAutomationId(element) == id);

        static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
            {
                yield return child;
                foreach (var descendant in Descendants(child)) yield return descendant;
            }
        }
    }

    private static async Task OnSta(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); done.SetResult(); }
            catch (Exception error) { done.SetException(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }
}
