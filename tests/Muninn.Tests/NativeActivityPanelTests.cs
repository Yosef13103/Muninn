using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Muninn.Library;
using Muninn.NativeUi;

namespace Muninn.Tests;

public sealed class NativeActivityPanelTests
{
    private static Task Sta(Action action)
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>
        {
            try{action();done.SetResult();}
            catch(Exception e){done.SetException(e);}
        }){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach(var item in Walk(child))yield return item;
    }
    private static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    [Fact]
    public Task Pending_actions_open_the_clicked_save_and_retire_after_relocation() => Sta(() =>
    {
        var history = new ShellActivityHistory();
        var first = new Muninn.Recording.ReplaySaveReceipt("hidden.mkv", "Game", Guid.NewGuid(), 6,
            TimeSpan.FromSeconds(6), TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromSeconds(6), 1, 60,
            DateTimeOffset.UtcNow, []) { ArchiveJobId = Guid.NewGuid(), ArchivePending = true };
        long a = history.RecordSaved(first);
        long b = history.RecordSaved(first with { ArchiveJobId = Guid.NewGuid() });
        var opened = new List<(Guid, string)>();
        var panel = new NativeActivityPanel(history, _ => Assert.Fail(), () => {}, () => {},
            openPending: (id, mode) => opened.Add((id, mode)));
        Button? Find(string id) => Walk(panel.Feed).OfType<Button>()
            .SingleOrDefault(button => AutomationProperties.GetAutomationId(button) == id);
        Click(Assert.IsType<Button>(Find("ActivityWatch" + a)));
        Click(Assert.IsType<Button>(Find("ActivityEdit" + a)));
        Assert.Equal([(first.ArchiveJobId.Value, "Watch"), (first.ArchiveJobId.Value, "Quick Edit")], opened);
        Assert.Equal(a, history.RecordSaved(first with { Path = "finished.mkv", ArchivePending = false }));
        panel.Refresh();
        Assert.Null(Find("ActivityWatch" + a));
        Assert.Null(Find("ActivityEdit" + a));
        Assert.NotNull(Find("ActivityEdit" + b));
    });

    [Fact]
    public Task Empty_job_feedback_does_not_reserve_space() => Sta(() =>
    {
        var notice = new JobStorageNotice("fixture", Muninn.Shell.BannerKind.ProposedJobDone, "Finished", "Fixture result", ShellActivityTarget.Jobs);
        var message = "Action confirmed.";
        var card = new JobStorageBannerCard(notice, _ => message);
        card.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Muninn;component/NativeUi/Design.xaml", UriKind.Relative) });
        var open = Walk(card).OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b).EndsWith(":open", StringComparison.Ordinal));
        double Height()
        {
            card.Measure(new Size(340, 600));
            card.Arrange(new Rect(0, 0, 340, card.DesiredSize.Height));
            card.UpdateLayout();
            return card.DesiredSize.Height;
        }
        var initial = Height();
        Click(open);
        Assert.True(Height() > initial);
        message = " ";
        Click(open);
        Assert.Equal(initial, Height(), 3);
    });
    private static NativeActivityPanel Panel(ShellActivityHistory h,Action<ShellActivityTarget> navigate,Action close,Action changed)
    {
        var p=new NativeActivityPanel(h,navigate,close,changed);
        p.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/Design.xaml",UriKind.Relative)});
        return p;
    }
    private static NativeActivityPanel RetryPanel(ShellActivityHistory h,Func<ArchiveRetryState> state,Func<ArchiveRetryOutcome> retry)
    {
        var p=new NativeActivityPanel(h,_=>{},()=>{},()=>{},null,state,retry);
        p.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/Design.xaml",UriKind.Relative)});
        return p;
    }
    private static Button? RetryButton(NativeActivityPanel p,long id)=>
        Walk(p.Feed).OfType<Button>().SingleOrDefault(b=>AutomationProperties.GetAutomationId(b)=="ActivityRetry"+id);
    private static string[] Statuses(NativeActivityPanel p)=>
        Walk(p.Feed).OfType<TextBlock>().Where(t=>AutomationProperties.GetAutomationId(t).StartsWith("ActivityRetryStatus")).Select(t=>t.Text).ToArray();
    [Fact]
    public Task Retry_now_exists_only_on_a_pending_archive_row_and_only_while_a_recoverable_transfer_waits()=>Sta(()=>
    {
        var h=new ShellActivityHistory();
        long plain=h.RecordRecorderEvent("Capture method changed","Detail",true);
        long pending=h.RecordRecorderEvent("Clip archive pending","Gallery transfer pending",true,archiveRetry:true);
        var state=ArchiveRetryState.None;
        int calls=0;
        var p=RetryPanel(h,()=>state,()=>{calls++;return ArchiveRetryOutcome.Started;});

        // Nothing recoverable: no control, an honest note, never on other rows.
        Assert.Null(RetryButton(p,pending));Assert.Null(RetryButton(p,plain));
        Assert.Equal(new[]{"No transfer is waiting to be retried."},Statuses(p));

        state=ArchiveRetryState.Retryable;p.Refresh();
        var button=Assert.IsType<Button>(RetryButton(p,pending));
        Assert.Null(RetryButton(p,plain));
        Assert.Equal("Retry now",button.Content);Assert.Equal("Retry now",AutomationProperties.GetName(button));
        Assert.True(button.IsEnabled);Assert.True(button.Focusable);Assert.True(button.IsTabStop);
        Assert.Empty(Statuses(p));

        // An attempt is running: the control is replaced by status, so a second click cannot exist.
        state=ArchiveRetryState.Running;p.Refresh();
        Assert.Null(RetryButton(p,pending));
        Assert.Equal(new[]{"Checking pending Gallery transfers…"},Statuses(p));
        Assert.Equal(0,calls);
    });
    [Fact]
    public Task Retry_now_click_invokes_one_attempt_and_the_row_reflects_the_new_state()=>Sta(()=>
    {
        var h=new ShellActivityHistory();
        long pending=h.RecordRecorderEvent("Clip archive pending","Gallery transfer pending",true,archiveRetry:true);
        var state=ArchiveRetryState.Retryable;int calls=0,changes=0;
        var p=new NativeActivityPanel(h,_=>{},()=>{},()=>changes++,null,()=>state,()=>
        {
            calls++;
            // First click starts an attempt; the runtime reports the same state to any later caller.
            var outcome=state==ArchiveRetryState.Retryable?ArchiveRetryOutcome.Started:ArchiveRetryOutcome.AlreadyRunning;
            state=ArchiveRetryState.Running;return outcome;
        });
        p.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/Design.xaml",UriKind.Relative)});
        var button=Assert.IsType<Button>(RetryButton(p,pending));
        Click(button);
        Assert.Equal(1,calls);Assert.Equal(1,changes);
        // The old control is gone; double activation of the stale element is the only way to call again.
        Assert.Null(RetryButton(p,pending));
        Assert.Equal(new[]{"Checking pending Gallery transfers…"},Statuses(p));
        Assert.Single(h.Snapshot());           // retrying never adds rows or celebrations
        Click(button);
        Assert.Equal(2,calls);                 // the runtime, not the UI, is the idempotency guard (AlreadyRunning)
        state=ArchiveRetryState.None;p.Refresh();
        Assert.Equal(new[]{"No transfer is waiting to be retried."},Statuses(p));
        Assert.Null(RetryButton(p,pending));
        Assert.Single(h.Snapshot());
    });
    [Fact]
    public Task A_newer_archive_notice_replaces_the_older_row_so_only_one_retry_control_exists()=>Sta(()=>
    {
        var h=new ShellActivityHistory();
        h.RecordRecorderEvent("Clip archive pending","Gallery transfer pending",true,archiveRetry:true);
        long second=h.RecordRecorderEvent("Clip archive pending","Retry did not finish.",true,archiveRetry:true);
        h.RecordRecorderEvent("Capture method changed","Detail",true);
        var rows=h.Snapshot().Where(e=>e.ArchiveRetry).ToArray();
        Assert.Equal(second,Assert.Single(rows).Id);
        var p=RetryPanel(h,()=>ArchiveRetryState.Retryable,()=>ArchiveRetryOutcome.Started);
        Assert.Single(Walk(p.Feed).OfType<Button>().Where(b=>AutomationProperties.GetName(b)=="Retry now"));
        // Dismissing the row removes only history, never the transfer.
        Click(Walk(p.Feed).OfType<Button>().Single(b=>AutomationProperties.GetAutomationId(b)=="ActivityDismiss"+second));
        Assert.DoesNotContain(h.Snapshot(),e=>e.ArchiveRetry);
    });
    [Fact]
    public Task Resolving_one_cleanup_warning_keeps_the_other_retry_control_and_unreadable_receipt()=>Sta(()=>
    {
        var history=new ShellActivityHistory();
        Guid first=Guid.NewGuid(),second=Guid.NewGuid();
        long cleanup=history.RecordArchiveNotice(ReplayStagingRuntime.CleanupNotice,[first])!.Value;
        long pending=history.RecordArchiveNotice(ReplayStagingRuntime.RetriesStoppedNotice,[second])!.Value;
        long unreadable=history.RecordArchiveNotice(ReplayStagingRuntime.UnreadableReceiptNotice,[null])!.Value;
        var panel=RetryPanel(history,()=>ArchiveRetryState.Retryable,()=>ArchiveRetryOutcome.Started);
        Assert.NotNull(RetryButton(panel,cleanup));
        history.RecordArchiveNotice(null,[first]);
        panel.Refresh();
        Assert.DoesNotContain(history.Snapshot(),e=>e.Id==cleanup);
        Assert.Null(RetryButton(panel,cleanup));
        Assert.NotNull(RetryButton(panel,pending));
        Assert.Null(RetryButton(panel,unreadable));
        Assert.Equal(2,history.Snapshot(ShellEventFilter.Failures).Length);
    });

    [Fact]
    public Task Filter_clicks_keep_same_controls_and_never_close_feed()=>Sta(()=>
    {
        var h=new ShellActivityHistory();
        h.RecordIndex(LibraryIndexOutcome.Completed);h.RecordIndex(LibraryIndexOutcome.Failed);
        h.ObserveUpdate("test",null);
        int closes=0,changes=0,opens=0;
        var p=Panel(h,_=>opens++,()=>closes++,()=>changes++);
        var original=p.Filters.ToDictionary(x=>x.Key,x=>x.Value);
        Assert.Equal(7,original.Count);
        Assert.Equal("All 2",original[ShellEventFilter.All].Content);
        Assert.Equal("Indexing 1",original[ShellEventFilter.Indexing].Content);
        Assert.Equal("Failures 1",original[ShellEventFilter.Failures].Content);
        for(int i=0;i<120;i++)
        {
            var filter=(ShellEventFilter)(i%original.Count);
            Click(original[filter]);p.Refresh();
            Assert.Equal(filter,p.Filter);
            Assert.Equal("Selected",AutomationProperties.GetItemStatus(original[filter]));
            Assert.Equal(Math.Max(1,h.Snapshot(filter).Length),p.Feed.Children.Count);
            Assert.All(original,x=>Assert.Same(x.Value,p.Filters[x.Key]));
            Assert.All(original,x=>Assert.NotNull(LogicalTreeHelper.GetParent(x.Value)));
        }
        Assert.Equal(0,closes);Assert.Equal(0,opens);Assert.Equal(0,changes);
        p.Select(ShellEventFilter.Indexing);
        var row=p.Feed.Children[0];p.Refresh();Assert.Same(row,p.Feed.Children[0]);
        h.RecordIndex(LibraryIndexOutcome.Failed);p.Refresh(); // a repeat collapses into the same row
        Assert.Equal("Indexing 1",original[ShellEventFilter.Indexing].Content);
        Assert.Equal(1,p.Feed.Children.Count);
        Click(p.DismissMatching);
        Assert.Empty(h.Snapshot(ShellEventFilter.Indexing));Assert.Single(h.Snapshot());
        Assert.False(p.DismissMatching.IsEnabled);Assert.Equal(1,changes);Assert.Equal(0,closes);
    });
    [Fact]
    public Task Activity_feed_fits_height_only_resize_and_keeps_actions_reachable()=>Sta(()=>
    {
        var h=new ShellActivityHistory();
        for(int i=0;i<35;i++)h.RecordNotice("Fixture activity "+i);
        var p=Panel(h,_=>{},()=>{},()=>{});
        var scroll=Walk(p).OfType<ScrollViewer>().Single(x=>AutomationProperties.GetAutomationId(x)=="ActivityFeed");
        var footer=p.DismissMatching;
        var original=p.Filters.Values.ToArray();
        foreach(double height in new[]{490d,340d,560d,340d})
        {
            p.ConstrainHeight(height);
            p.Measure(new Size(340,1000));
            p.Arrange(new Rect(0,0,340,p.DesiredSize.Height));p.UpdateLayout();
            Assert.InRange(p.ActualHeight,100,height+1);
            Assert.True(scroll.ActualHeight>0);
            Assert.True(scroll.ExtentHeight>scroll.ViewportHeight);
            var bounds=footer.TransformToAncestor(p).TransformBounds(new Rect(footer.RenderSize));
            Assert.InRange(bounds.Bottom,1,p.ActualHeight+1);
            Assert.True(footer.IsEnabled);
            Assert.Equal(original,p.Filters.Values.ToArray());
        }
    });

    [Fact]
    public Task Activity_feed_keeps_keyboard_focus_ring_inside_its_viewport()=>Sta(()=>
    {
        var h=new ShellActivityHistory();
        h.RecordNotice("First activity");
        long id=h.Snapshot().Single().Id;
        var p=Panel(h,_=>{},()=>{},()=>{});
        p.Measure(new Size(340,490));
        p.Arrange(new Rect(0,0,340,p.DesiredSize.Height));p.UpdateLayout();
        var scroll=Walk(p).OfType<ScrollViewer>().Single(x=>AutomationProperties.GetAutomationId(x)=="ActivityFeed");
        var gutter=Assert.IsType<Border>(scroll.Content);
        Assert.Equal(new Thickness(NativeFocusRing.Gutter),gutter.Padding);
        var viewport=Assert.IsType<ScrollContentPresenter>(scroll.Template.FindName("PART_ScrollContentPresenter",scroll));
        var button=Walk(p.Feed).OfType<Button>().Single(b=>AutomationProperties.GetAutomationId(b)=="ActivityDismiss"+id);
        Assert.True(button.Focusable);
        Assert.True(button.IsTabStop);
        var ring=button.TransformToAncestor(viewport).TransformBounds(new Rect(button.RenderSize));
        ring.Inflate(NativeFocusRing.Reach,NativeFocusRing.Reach);
        Assert.True(new Rect(viewport.RenderSize).Contains(ring), $"Focus ring {ring} is outside the activity viewport {viewport.RenderSize}.");
    });

    [Fact]
    public Task History_rows_navigate_or_dismiss_without_mutating_unrelated_history()=>Sta(()=>
    {
        var h=new ShellActivityHistory();h.RecordIndex(LibraryIndexOutcome.Failed);h.ObserveUpdate("v2",null);
        int closes=0,changes=0;var targets=new List<ShellActivityTarget>();
        var p=Panel(h,targets.Add,()=>closes++,()=>changes++);
        p.Select(ShellEventFilter.Indexing);
        var entry=h.Snapshot(ShellEventFilter.Indexing).Single();
        var buttons=Walk(p.Feed).OfType<Button>().ToArray();
        Click(buttons.Single(x=>AutomationProperties.GetAutomationId(x)=="ActivityOpen"+entry.Id));
        Assert.Equal(new[]{ShellActivityTarget.Library},targets);Assert.Equal(1,closes);
        Assert.Equal(2,h.Snapshot().Length);
        Click(buttons.Single(x=>AutomationProperties.GetAutomationId(x)=="ActivityDismiss"+entry.Id));
        Assert.Single(h.Snapshot());Assert.Equal(1,changes);Assert.Equal(1,closes);
        Assert.Equal("All 1",p.Filters[ShellEventFilter.All].Content);
    });
}
