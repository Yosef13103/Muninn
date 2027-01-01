using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Muninn.Library;
using Muninn.Media;
using Muninn.NativeUi;

namespace Muninn.Tests;

[Collection("WPF controls")]
public sealed class NativeA2JobsRecoveryDeletedTests
{
    private static IEnumerable<DependencyObject> Visuals(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Visuals(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject =>
        Visuals(root).OfType<T>().Single(element => AutomationProperties.GetAutomationId(element) == id);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Layout(FrameworkElement element, double width = 1100)
    {
        element.Measure(new Size(width, 720));
        element.Arrange(new Rect(0, 0, width, 720));
        element.UpdateLayout();
    }

    [Fact]
    public Task Metrics_toggle_the_real_filter_and_recovery_navigation_survives_reflow() => NativeOverlayTests.Sta(async () =>
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var window = new NativeWindow { Width = 1280, Height = 800 };
        try
        {
            typeof(NativeWindow).GetField("libraryReady", flags)!.SetValue(window, true);
            typeof(NativeWindow).GetField("page", flags)!.SetValue(window, "Settings");
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var sidebar = (ColumnDefinition)window.FindName("SidebarColumn");
            double previousLimit = sidebar.MaxWidth;
            Assert.True(window.OpenJobsPage());
            Assert.Equal(0d, sidebar.MaxWidth);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var page = window.JobsPageLayerForTest!;
            var metric = Find<Button>(page, "JobsMetricAttention");
            var link = Find<Button>(page, "JobsFilterAttention");
            Assert.True(metric.IsVisible);
            Click(metric);
            Assert.Equal("Selected", link.Tag);
            Assert.Equal(AutomationProperties.GetName(link), AutomationProperties.GetName(metric));
            Click(metric);
            Assert.Equal("Selected", Find<Button>(page, "JobsFilterAll").Tag);
            Find<TabItem>(page, "JobsRetainedTab").IsSelected = true;
            window.UpdateLayout();
            Assert.NotNull(Find<FrameworkElement>(page, "RetainedList"));
            window.MinWidth = 560;
            window.Width = 600;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            Click(link);
            window.UpdateLayout();
            Assert.True(Find<TabItem>(page, "JobsActiveTab").IsSelected);
            Assert.Same(link, Find<Button>(page, "JobsFilterAttention"));
            Assert.Equal("Selected", link.Tag);
            Assert.False(metric.IsVisible);
            Assert.NotNull(Find<FrameworkElement>(page, "JobsList"));
            Assert.True(window.CloseJobsPage());
            Assert.Equal(previousLimit, sidebar.MaxWidth);
        }
        finally { typeof(NativeWindow).GetMethod("DisposeWindow", flags)!.Invoke(window, null); }
    });

    [Fact]
    public Task Refused_retry_rearms_after_refresh_and_cannot_run_twice_while_pending() => NativeOverlayTests.Sta(async () =>
    {
        var failed = new MediaJobView(Guid.NewGuid(), "Synthetic", false, MediaJobState.Failed, null,
            TimeSpan.Zero, null, null, "Destination unavailable.", true);
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;
        bool allowed = true;
        Guid? lastRetry = null;
        var popout = new NativeJobsPopout(() => [failed], id =>
        {
            lastRetry = id;
            attempts++;
            return gate.Task;
        }, _ => false, _ => false, () => allowed, () => { }, () => { }, () => { });
        Button Retry() => Find<Button>(popout, "JobsPopoutRetry" + failed.Id.ToString("N"));
        Layout(popout, 340);
        Click(Retry());
        Assert.False(Retry().IsEnabled);
        allowed = false;
        popout.Refresh();
        allowed = true;
        popout.Refresh();
        Layout(popout, 340);
        Assert.False(Retry().IsEnabled);
        Click(Retry());
        Assert.Equal(1, attempts);
        Assert.Equal(failed.Id, lastRetry);
        gate.SetResult(false);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.True(Retry().IsEnabled);
        Assert.Equal(RecordingText.Get("jobs.popout.retry.unavailable"), Find<TextBlock>(popout, "JobsPopoutStatus").Text);
        Click(Retry());
        Assert.Equal(2, attempts);
        Assert.True(Retry().IsEnabled);
    });

    [Fact]
    public Task Deleted_shows_the_original_folder_and_restores_only_the_chosen_receipt() => NativeOverlayTests.Sta(async () =>
    {
        var first = new NativeTrashJournal.Entry(Guid.NewGuid(), Guid.NewGuid(), "Same title", @"C:\Fixture\A\clip.mp4",
            DateTimeOffset.UtcNow, 1024, true, false, null) { CanPurge = true, Favorite = true };
        var second = first with { Id = Guid.NewGuid(), Original = @"C:\Fixture\B\clip.mp4", Favorite = false };
        var entries = new[] { first, second };
        var restored = new List<Guid>();
        var purged = new List<Guid>();
        var view = new NativeTrashWorkspace(_ => Task.FromResult(entries), (ids, _) =>
        {
            restored.AddRange(ids);
            entries = entries.Where(entry => !ids.Contains(entry.Id)).ToArray();
            return Task.FromResult(new NativeLibrarySession.TrashOperation(Guid.Empty, ids.Length, [], false));
        }, (ids, confirmed, _) =>
        {
            Assert.True(confirmed);
            purged.AddRange(ids);
            return Task.FromResult(new NativeLibrarySession.TrashOperation(Guid.Empty, 0, ["In use"], false));
        }, work => work(default), () => { }, () => { }, default);
        view.Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri("/Muninn;component/NativeUi/Design.xaml", UriKind.Relative) });
        await view.LoadAsync();
        Layout(view);
        var list = Find<ListBox>(view, "TrashEntries");
        Assert.Equal(@"C:\Fixture\B", Find<TextBlock>(view, "TrashFolder:" + second.Id.ToString("N")).Text);
        Click(Find<Button>(view, "TrashDeleteAll"));
        Assert.Empty(purged);
        Click(Find<Button>(view, "TrashConfirmPermanent"));
        Layout(view);
        Assert.Equal(new[] { second.Id }, purged);
        Assert.Single(list.SelectedItems);
        Assert.Contains("In use", Find<TextBlock>(view, "TrashFeedback").Text);
        list.SelectAll();
        Layout(view, 480);
        Click(Find<Button>(view, "TrashRestore:" + first.Id.ToString("N")));
        Assert.Equal(new[] { first.Id }, restored);
        Assert.Single(list.Items);
        Assert.Single(purged);
    });

    [Theory]
    [InlineData(876, 440, 2)]
    [InlineData(400, 440, 1)]
    [InlineData(876, 220, 3)]
    [InlineData(876, 660, 1)]
    public void Deleted_uses_the_viewport_without_losing_the_focus_gutter(double viewport, int preference, int columns)
    {
        double width = NativeTrashWorkspace.DeletedCardWidth(viewport, preference);
        double usable = viewport - 2 * NativeFocusRing.Gutter;
        Assert.InRange(usable - (width + 14) * columns, 0, columns - 0.001);
    }
}
