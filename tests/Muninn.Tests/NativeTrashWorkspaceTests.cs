using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Muninn.Library;
using Muninn.NativeUi;

namespace Muninn.Tests;

[Collection("Exclusive routing settings file")]
public sealed class NativeTrashWorkspaceTests
{

    [Fact]
    public void Thumbnail_viewport_does_not_admit_offscreen_or_zero_area_cards()
    {
        var viewport=new Rect(0,0,1000,420);
        Assert.True(NativeTrashWorkspace.ThumbnailInViewport(viewport,new Rect(0,350,240,150)));
        Assert.False(NativeTrashWorkspace.ThumbnailInViewport(viewport,new Rect(0,500,240,150)));
        Assert.False(NativeTrashWorkspace.ThumbnailInViewport(viewport,new Rect(0,-200,240,150)));
        Assert.False(NativeTrashWorkspace.ThumbnailInViewport(viewport,new Rect(0,0,0,150)));
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T current)yield return current;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Descendants<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static T Find<T>(DependencyObject root,string id) where T:FrameworkElement =>
        Descendants<T>(root).First(x=>AutomationProperties.GetAutomationId(x)==id);
    private static void Click(DependencyObject root,string id)=>Find<Button>(root,id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Arrange(FrameworkElement root){root.Measure(new Size(1100,720));root.Arrange(new Rect(0,0,1100,720));root.UpdateLayout();}
    private static async Task OnSta(Action action)
    {
        var result=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{try{action();result.SetResult();}catch(Exception ex){result.SetException(ex);}}){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();await result.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }
    [Fact]
    public Task Inventory_selection_restore_and_confirmed_purge_are_distinct()=>OnSta(()=>
    {
        var first=new NativeTrashJournal.Entry(Guid.NewGuid(),Guid.NewGuid(),"First",@"C:\Fixture\First.mp4",DateTimeOffset.Now,42,true,false,null)
            {CanPurge=true,ExpiresAt=DateTimeOffset.Now.AddDays(-1),ExpiryDue=true};
        var second=first with{Id=Guid.NewGuid(),Title="Second",CanPurge=false,PurgeBlockReason="Shared replay reference"};
        var entries=new[]{first,second};Guid[] restored=[],purged=[];bool back=false,confirmed=false;
        var view=new NativeTrashWorkspace(_=>Task.FromResult(entries),(ids,_)=>
        {
            restored=ids;entries=entries.Where(x=>!ids.Contains(x.Id)).ToArray();
            return Task.FromResult(new NativeLibrarySession.TrashOperation(Guid.Empty,ids.Length,[],false));
        },(ids,confirmation,_)=>
        {
            purged=ids;confirmed=confirmation;entries=entries.Where(x=>!ids.Contains(x.Id)).ToArray();
            return Task.FromResult(new NativeLibrarySession.TrashOperation(Guid.Empty,ids.Length,[],false));
        },work=>work(CancellationToken.None),()=>back=true,()=>{},CancellationToken.None);
        view.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/Design.xaml",UriKind.Relative)});
        view.LoadAsync().GetAwaiter().GetResult();Arrange(view);
        var list=Find<ListBox>(view,"TrashEntries");
        Assert.Equal(2,list.Items.Count);
        Assert.Contains("84 bytes",Find<TextBlock>(view,"TrashTotals").Text);
        Click(view,"TrashSelectAll");
        Assert.True(Find<Button>(view,"TrashRestoreSelected").IsEnabled);
        Assert.False(Find<Button>(view,"TrashDeletePermanent").IsEnabled);
        // The two fixture receipts share a timestamp. The new stable sort breaks ties
        // by identity; select the intended receipt, not a random position.
        void Choose(string title)
        {
            var item=list.Items.Cast<DependencyObject>()
                .Single(item=>AutomationProperties.GetName(item).StartsWith(title+", ",StringComparison.Ordinal));
            list.SelectedItems.Clear();
            list.SelectedItems.Add(item);
            Assert.Same(item,Assert.Single(list.SelectedItems.Cast<object>()));
        }
        Choose("First");
        Assert.True(Find<Button>(view,"TrashDeletePermanent").IsEnabled);
        Assert.Contains("still retained",Find<TextBlock>(view,"TrashDetails").Text,StringComparison.OrdinalIgnoreCase);
        var receiptCard=Assert.IsType<Border>(Assert.Single(list.SelectedItems.Cast<object>()));
        var retention=Find<Border>(receiptCard,"TrashRetention:"+first.Id.ToString("N"));
        var retentionText=Descendants<TextBlock>(retention).ToArray();
        Assert.Contains(retentionText,t=>t.Text=="Retention elapsed");
        Assert.Contains(retentionText,t=>t.Text.Contains("still retained",StringComparison.OrdinalIgnoreCase));
        Assert.Equal(((SolidColorBrush)view.FindResource("Err")).Color,((SolidColorBrush)retention.BorderBrush).Color);
        Click(view,"TrashDeletePermanent");Assert.Empty(purged);
        Click(view,"TrashKeepFiles");Assert.Empty(purged);
        Click(view,"TrashDeletePermanent");
        Choose("Second");
        Assert.False(Find<Button>(view,"TrashDeletePermanent").IsEnabled);
        // A changed selection must invalidate the earlier confirmation.
        Click(view,"TrashConfirmPermanent");Assert.Empty(purged);
        Choose("First");
        Click(view,"TrashDeletePermanent");Click(view,"TrashConfirmPermanent");
        Assert.True(confirmed);Assert.Equal(new[]{first.Id},purged);
        Assert.Single(list.Items);
        Choose("Second");
        Assert.Contains("Shared replay reference",Find<TextBlock>(view,"TrashDetails").Text);
        Click(view,"TrashRestoreSelected");Assert.Equal(new[]{second.Id},restored);
        Assert.Empty(list.Items);Assert.Contains("empty",Find<TextBlock>(view,"TrashTotals").Text);
        Click(view,"TrashBack");Assert.True(back);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Inventory_failure_clears_actionable_rows(bool cancelled)=>OnSta(()=>
    {
        var entry=new NativeTrashJournal.Entry(Guid.NewGuid(),Guid.NewGuid(),"First",@"C:\Fixture\First.mp4",DateTimeOffset.Now,42,true,false,null){CanPurge=true};
        bool fail=false;
        var view=new NativeTrashWorkspace(_=>fail?Task.FromException<NativeTrashJournal.Entry[]>(cancelled?new OperationCanceledException():new IOException("offline")):Task.FromResult(new[]{entry}),
            (_,_)=>throw new InvalidOperationException(),(_,_,_)=>throw new InvalidOperationException(),work=>work(CancellationToken.None),()=>{},()=>{},CancellationToken.None);
        view.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/Design.xaml",UriKind.Relative)});
        view.LoadAsync().GetAwaiter().GetResult();Arrange(view);
        Find<ListBox>(view,"TrashEntries").SelectedIndex=0;
        fail=true;Click(view,"TrashRefresh");
        Assert.Empty(Find<ListBox>(view,"TrashEntries").Items);
        Assert.False(Find<Button>(view,"TrashRestoreSelected").IsEnabled);
        Assert.False(Find<Button>(view,"TrashDeletePermanent").IsEnabled);
        Assert.Contains("not verified",Find<TextBlock>(view,"TrashTotals").Text);
    });

    // ---- Deleted screen: direct per-item delete, scoped batch delete, stale entries, alignment ----------------

    private static NativeTrashJournal.Entry Fixture(string title,long bytes=42,bool canPurge=true,bool favorite=false,string? game=null,int minutesAgo=0)=>
        new(Guid.NewGuid(),Guid.NewGuid(),title,@"C:\Fixture\"+title+".mp4",DateTimeOffset.Now.AddMinutes(-minutesAgo),bytes,true,false,null)
            {CanPurge=canPurge,PurgeBlockReason=canPurge?null:"Shared replay reference",Favorite=favorite,Game=game,ExpiresAt=DateTimeOffset.UtcNow.AddDays(10)};
    // A clip whose retained file is gone: nothing to restore, play or delete.
    private static NativeTrashJournal.Entry Stale(string title,int minutesAgo=0)=>
        new(Guid.NewGuid(),Guid.NewGuid(),title,@"C:\Fixture\"+title+".mp4",DateTimeOffset.Now.AddMinutes(-minutesAgo),0,false,false,"Retained media is unavailable or changed.")
            {CanPurge=false,PurgeBlockReason="Retained media is unavailable or changed.",ExpiresAt=DateTimeOffset.UtcNow.AddDays(10)};

    private sealed class Harness
    {
        internal NativeTrashJournal.Entry[] Entries;
        internal readonly List<(Guid[] Ids,bool Confirmed)> Purges=[];
        internal readonly List<Guid[]> Forgets=[];
        internal Func<Guid[],NativeLibrarySession.TrashOperation>? PurgeResult;
        internal NativeTrashWorkspace View=null!;
        internal Harness(NativeTrashJournal.Entry[] entries,bool forgetSupported=false,bool deferLoad=false)
        {
            Entries=entries;
            View=new NativeTrashWorkspace(_=>Task.FromResult(Entries),(ids,_)=>
                Task.FromResult(new NativeLibrarySession.TrashOperation(Guid.Empty,0,[],false)),(ids,confirmed,_)=>
            {
                Purges.Add((ids,confirmed));
                var result=PurgeResult?.Invoke(ids)??new NativeLibrarySession.TrashOperation(Guid.Empty,ids.Length,[],false);
                // The fake journal removes what it reports as completed, the first N ids of the batch.
                Entries=Entries.Where(x=>!ids.Take(result.Completed).Contains(x.Id)).ToArray();
                return Task.FromResult(result);
            },work=>work(CancellationToken.None),()=>{},()=>{},CancellationToken.None,
            canForget:forgetSupported?NativeTrashWorkspace.IsStale:null,
            forget:forgetSupported?(ids,_)=>{Forgets.Add(ids);Entries=Entries.Where(x=>!ids.Contains(x.Id)).ToArray();
                return Task.FromResult(new NativeLibrarySession.TrashOperation(Guid.Empty,ids.Length,[],false));}:null);
            View.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/Design.xaml",UriKind.Relative)});
            if(!deferLoad){View.LoadAsync().GetAwaiter().GetResult();Arrange(View);}
        }
        internal ListBox List=>Find<ListBox>(View,"TrashEntries");
        internal TextBlock Warning=>Descendants<TextBlock>(View).First(t=>t.Text.StartsWith("Permanently delete ",StringComparison.Ordinal));
        internal void Click(string id){NativeTrashWorkspaceTests.Click(View,id);Arrange(View);}
        internal Button Button(string id)=>Find<Button>(View,id);
        internal string Feedback=>Find<TextBlock>(View,"TrashFeedback").Text;
        internal void SelectTitles(params string[] titles)
        {
            List.SelectedItems.Clear();
            foreach(var item in List.Items.Cast<DependencyObject>())
                if(titles.Any(t=>AutomationProperties.GetName(item).StartsWith(t+", ",StringComparison.Ordinal)))List.SelectedItems.Add(item);
        }
    }

    [Fact]
    public Task Per_item_red_delete_is_one_click_exact_identity_and_warns_accessibly()=>OnSta(()=>
    {
        var keep=Fixture("Keep",minutesAgo:2);var gone=Fixture("Gone",minutesAgo:1);var blocked=Fixture("Blocked",canPurge:false);
        var h=new Harness([keep,gone,blocked]);
        var delete=h.Button("TrashDelete:"+gone.Id.ToString("N"));
        Assert.Contains("cannot be undone",delete.ToolTip.ToString());
        Assert.Contains("cannot be undone",AutomationProperties.GetHelpText(delete));
        Assert.Equal("Permanently delete Gone",AutomationProperties.GetName(delete));
        Assert.Contains(Descendants<TextBlock>(delete),t=>t.Text=="Delete permanently");
        Assert.False(h.Button("TrashDelete:"+blocked.Id.ToString("N")).IsEnabled);
        // Other clips being selected changes nothing about which clip this button deletes.
        h.List.SelectAll();
        h.Click("TrashDelete:"+gone.Id.ToString("N"));
        var call=Assert.Single(h.Purges);
        Assert.Equal(new[]{gone.Id},call.Ids);Assert.True(call.Confirmed);
        Assert.False(h.Button("TrashConfirmPermanent").IsVisible);                   // no second confirmation for the explicit per-item act
        Assert.Equal(2,h.List.Items.Count);
        Assert.Contains("1 permanently deleted",h.Feedback);
    });

    [Fact]
    public Task Delete_selected_needs_one_visible_confirmation_with_count_scope_and_size()=>OnSta(()=>
    {
        var h=new Harness([Fixture("A",100,minutesAgo:3),Fixture("B",200,minutesAgo:2),Fixture("C",300,minutesAgo:1)]);
        Assert.False(h.Button("TrashDeletePermanent").IsEnabled);
        h.SelectTitles("A","B");
        var batch=h.Button("TrashDeletePermanent");
        Assert.True(batch.IsEnabled);Assert.Contains("(2)",batch.Content.ToString());
        h.Click("TrashDeletePermanent");
        Assert.Empty(h.Purges);                                               // nothing happens before the confirmation
        Assert.Equal(Visibility.Visible,h.Button("TrashConfirmPermanent").Parent is Panel p?p.Visibility:Visibility.Visible);
        Assert.Contains("2 clips",h.Warning.Text);Assert.Contains("selected",h.Warning.Text);Assert.Contains("300 bytes",h.Warning.Text);
        h.Click("TrashKeepFiles");
        Assert.Empty(h.Purges);
        h.Click("TrashDeletePermanent");h.Click("TrashConfirmPermanent");
        var call=Assert.Single(h.Purges);Assert.Equal(2,call.Ids.Length);Assert.True(call.Confirmed);
        Assert.Single(h.List.Items);
    });

    [Fact]
    public Task Delete_all_states_its_scope_skips_blocked_clips_and_honours_filters()=>OnSta(()=>
    {
        var fav=Fixture("Fav",favorite:true,game:"G1",minutesAgo:3);var plain=Fixture("Plain",game:"G2",minutesAgo:2);var blocked=Fixture("Shared",canPurge:false,minutesAgo:1);
        var h=new Harness([fav,plain,blocked]);
        var all=h.Button("TrashDeleteAll");
        Assert.Equal("Review cleanup",all.Content);
        h.Click("TrashDeleteAll");
        Assert.Contains("all retained",h.Warning.Text);Assert.Contains("1 blocked clip is skipped",h.Warning.Text);
        Assert.Contains("Plain",h.Warning.Text);
        Assert.False(Find<CheckBox>(h.View,"TrashIncludeFavorites").IsChecked);
        h.Click("TrashKeepFiles");Assert.Empty(h.Purges);
        // Filtering narrows what "all" means, and the button and the confirmation both say so.
        Find<CheckBox>(h.View,"TrashFavorites").IsChecked=true;
        Dispatch(h.View);Arrange(h.View);
        Assert.Equal("Review shown clips",h.Button("TrashDeleteAll").Content);
        h.Click("TrashDeleteAll");
        Assert.False(h.Button("TrashConfirmPermanent").IsEnabled);
        h.Click("TrashConfirmPermanent");Assert.Empty(h.Purges);
        h.Click("TrashDeleteAll");
        Find<CheckBox>(h.View,"TrashIncludeFavorites").IsChecked=true;
        Assert.Contains("shown by the current filters",h.Warning.Text);Assert.Contains("3 retained in total",h.Warning.Text);
        h.Click("TrashConfirmPermanent");
        var call=Assert.Single(h.Purges);
        Assert.Equal(new[]{fav.Id},call.Ids);                                   // the unfiltered and blocked clips are untouched
        Assert.Contains(h.Entries,e=>e.Id==plain.Id);Assert.Contains(h.Entries,e=>e.Id==blocked.Id);
    });

    private static void Dispatch(FrameworkElement view)
    {
        // Filter changes run through the dispatcher; drain it deterministically.
        var frame=new System.Windows.Threading.DispatcherFrame();
        view.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,new Action(()=>frame.Continue=false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    [Fact]
    public Task Partial_failure_is_reported_and_only_the_failed_clips_stay_selected_for_retry()=>OnSta(()=>
    {
        var a=Fixture("A",minutesAgo:3);var b=Fixture("B",minutesAgo:2);var c=Fixture("C",minutesAgo:1);
        var h=new Harness([a,b,c]);
        // The journal deletes the first clip and rejects the other two.
        h.PurgeResult=ids=>new NativeLibrarySession.TrashOperation(Guid.Empty,1,["Retained media changed."],false);
        h.List.SelectAll();
        h.Click("TrashDeletePermanent");h.Click("TrashConfirmPermanent");
        Assert.Equal(2,h.List.Items.Count);
        Assert.Equal(2,h.List.SelectedItems.Count);                              // retry selection is exactly what failed
        Assert.Contains("1 permanently deleted",h.Feedback);Assert.Contains("2 not deleted",h.Feedback);
        Assert.Contains("kept selected to retry",h.Feedback);Assert.Contains("Retained media changed.",h.Feedback);
        Assert.True(h.Button("TrashDeletePermanent").IsEnabled);
    });

    [Fact]
    public Task Missing_entries_get_a_separate_clear_action_never_a_file_delete()=>OnSta(()=>
    {
        var healthy=Fixture("Healthy",minutesAgo:2);var missing=Stale("Missing",minutesAgo:1);
        // Without a media-service operation the control is shown, explained and disabled.
        var off=new Harness([healthy,missing],forgetSupported:false);
        var disabled=off.Button("TrashClearStale:"+missing.Id.ToString("N"));
        Assert.False(disabled.IsEnabled);Assert.Contains("media service",disabled.ToolTip.ToString());
        Assert.DoesNotContain(Descendants<Button>(off.View),b=>AutomationProperties.GetAutomationId(b)=="TrashDelete:"+missing.Id.ToString("N"));
        Assert.Empty(off.Purges);
        // With it, the click clears exactly that record and never touches the purge path.
        var on=new Harness([healthy,missing],forgetSupported:true);
        Assert.True(on.Button("TrashClearStale:"+missing.Id.ToString("N")).IsEnabled);
        Assert.False(on.Button("TrashDeleteAll").Content.ToString()!.Contains("(2)"));   // missing never counts as deletable
        on.Click("TrashClearStale:"+missing.Id.ToString("N"));
        Assert.Equal(new[]{missing.Id},Assert.Single(on.Forgets));
        Assert.Empty(on.Purges);
        Assert.Single(on.List.Items);
        Assert.Contains("1 stale entry cleared",on.Feedback);
    });

    [Fact]
    public Task Cards_align_across_healthy_blocked_and_missing_and_no_footer_floats_below()=>OnSta(()=>
    {
        var h=new Harness([Fixture("Healthy",minutesAgo:4),Fixture("Blocked",canPurge:false,minutesAgo:3),Stale("Missing",minutesAgo:2),Fixture("Tagged",minutesAgo:1)]);
        foreach(var width in new[]{1100d,760d,420d})
        {
            h.View.Measure(new Size(width,720));h.View.Arrange(new Rect(0,0,width,720));h.View.UpdateLayout();h.View.UpdateLayout();
            var cards=h.List.Items.Cast<FrameworkElement>().ToArray();
            Assert.Equal(4,cards.Length);
            // Same card height everywhere, and the retention box and action row sit at the same offset inside every card.
            Assert.Single(cards.Select(c=>Math.Round(c.ActualHeight)).Distinct());
            double Offset(FrameworkElement card,Func<FrameworkElement,bool> pick)
            {
                var target=Descendants<FrameworkElement>(card).First(pick);
                return Math.Round(target.TransformToAncestor(card).Transform(new Point(0,0)).Y);
            }
            Assert.Single(cards.Select(c=>Offset(c,e=>AutomationProperties.GetAutomationId(e).StartsWith("TrashRetention:"))).Distinct());
            Assert.Single(cards.Select(c=>Offset(c,e=>e is Grid g&&g.ColumnDefinitions.Count==2&&g.Children.OfType<Button>().Any())).Distinct());
            // The action bar sits directly above the cards; nothing is docked below them.
            var bar=Find<Border>(h.View,"TrashActionBar");var list=h.List;
            Assert.True(bar.TransformToAncestor(h.View).Transform(new Point(0,bar.ActualHeight)).Y<=list.TransformToAncestor(h.View).Transform(new Point(0,0)).Y+0.5);
            // The focus ring of every card button fits inside the list's scroll viewport, even in the first column and last row.
            var viewport=Descendants<ScrollContentPresenter>(list).First();
            var clip=viewport.TransformToAncestor(h.View).TransformBounds(new Rect(viewport.RenderSize));
            foreach(var button in cards.SelectMany(c=>Descendants<Button>(c)).Where(b=>AutomationProperties.GetAutomationId(b).StartsWith("TrashRestore:")||AutomationProperties.GetAutomationId(b).StartsWith("TrashDelete:")||AutomationProperties.GetAutomationId(b).StartsWith("TrashClearStale:")))
            {
                var ring=button.TransformToAncestor(h.View).TransformBounds(new Rect(button.RenderSize));ring.Inflate(5,5);
                if(ring.Bottom>clip.Bottom)continue; // below the visible rows: scrolled out, not clipped by an edge
                Assert.True(clip.Contains(ring),$"width {width}: ring {ring} of {AutomationProperties.GetAutomationId(button)} leaves the viewport {clip}");
            }
            // Every action control is in the header above the list; none is docked under the cards.
            double listTop=list.TransformToAncestor(h.View).Transform(new Point(0,0)).Y;
            foreach(var id in new[]{"TrashDeletePermanent","TrashDeleteAll","TrashRestoreSelected"})
            {
                var control=h.Button(id);
                Assert.True(control.TransformToAncestor(h.View).Transform(new Point(0,0)).Y<listTop,id+" must sit above the cards at width "+width);
            }
            // Filter strip: every control shares one centre line per wrapped row.
            var strip=new FrameworkElement[]{Find<TextBox>(h.View,"TrashSearch"),Find<ComboBox>(h.View,"TrashGameFilter"),Find<ComboBox>(h.View,"TrashDateFilter"),Find<ComboBox>(h.View,"TrashSort"),Find<CheckBox>(h.View,"TrashFavorites")};
            foreach(var row in strip.GroupBy(e=>Math.Round(e.TransformToAncestor(h.View).Transform(new Point(0,0)).Y)))
                Assert.Single(row.Select(e=>Math.Round(e.TransformToAncestor(h.View).Transform(new Point(0,e.ActualHeight/2)).Y)).Distinct());
        }
    });

    [Fact]
    public Task Cleanup_preserves_favorites_by_default_and_filter_changes_revoke_confirmation()=>OnSta(()=>
    {
        var keep=Fixture("Highlight",favorite:true);
        var remove=Fixture("Other");
        var h=new Harness([keep,remove]);
        h.Click("TrashDeleteAll");
        Find<CheckBox>(h.View,"TrashIncludeFavorites").IsChecked=true;
        Find<TextBox>(h.View,"TrashSearch").Text="Highlight";
        h.Click("TrashConfirmPermanent");
        Assert.Empty(h.Purges);
        h.Click("TrashResetFilters");
        h.Click("TrashDeleteAll");
        Assert.False(Find<CheckBox>(h.View,"TrashIncludeFavorites").IsChecked);
        h.Click("TrashConfirmPermanent");
        Assert.Equal([remove.Id],Assert.Single(h.Purges).Ids);
        Assert.Equal(keep.Id,Assert.Single(h.Entries).Id);
    });

    [Fact]
    public Task Sort_by_size_or_deadline_and_reset_without_touching_the_inventory()=>OnSta(()=>
    {
        var largest=Fixture("Big",12_000_000,minutesAgo:2) with { ExpiresAt=null };
        var next=Fixture("Soon",minutesAgo:3) with { ExpiresAt=DateTimeOffset.UtcNow.AddHours(2) };
        var h=new Harness([largest,next,Fixture("Recent")]);
        var sort=Find<ComboBox>(h.View,"TrashSort");
        string First()=>AutomationProperties.GetName((Border)h.List.Items[0]);
        sort.SelectedIndex=2;Assert.StartsWith("Big,",First());
        sort.SelectedIndex=3;Assert.StartsWith("Soon,",First());
        Find<TextBox>(h.View,"TrashSearch").Text="absent";
        Assert.Empty(h.List.Items);
        h.Click("TrashResetFilters");
        Assert.StartsWith("Recent,",First());Assert.Equal(3,h.List.Items.Count);
        Assert.Empty(h.Purges);
    });

    [Fact]
    public Task Rapid_search_keeps_focusable_input_and_applies_the_last_query()=>NativeOverlayTests.Sta(async()=>
    {
        var h=new Harness(Enumerable.Range(1,90).Select(i=>Fixture($"Take {i}")).ToArray(),deferLoad:true);
        await h.View.LoadAsync();
        Arrange(h.View);
        var box=Find<TextBox>(h.View,"TrashSearch");
        box.Text="Take";
        Assert.True(box.IsEnabled);
        box.Text="Take 8";
        box.Text="Take 83";
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while(!h.Button("TrashRefresh").IsEnabled)await Task.Delay(10,timeout.Token);
        Assert.StartsWith("Take 83,",AutomationProperties.GetName((Border)Assert.Single(h.List.Items.Cast<object>())));
    });

    [Fact]
    public Task Bulk_clear_keeps_filter_hidden_records_and_chunks_visible_stale_ids()=>NativeOverlayTests.Sta(async()=>
    {
        var hidden=Stale("Hidden");
        var shown=Enumerable.Range(1,257).Select(i=>Stale($"Visible {i}")).ToArray();
        var h=new Harness([hidden,..shown],forgetSupported:true,deferLoad:true);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        await h.View.LoadAsync().WaitAsync(deadline.Token);
        Arrange(h.View);
        Find<TextBox>(h.View,"TrashSearch").Text="Visible";
        while(!h.Button("TrashClearStale").IsEnabled||
            !Equals("Clear stale entries shown (257)",h.Button("TrashClearStale").Content))
            await Task.Delay(10,deadline.Token);
        Assert.Equal(InterfaceText.Get("trash.select.first"),h.Button("TrashSelectAll").Content);
        h.Click("TrashSelectAll");
        Assert.Equal(h.List.Items.Cast<object>().Take(256),h.List.SelectedItems.Cast<object>());
        Assert.False(h.Button("TrashRestoreSelected").IsEnabled);
        h.Click("TrashClearSelection");
        h.Click("TrashClearStale");
        while(h.Forgets.Count<2)await Task.Delay(10,deadline.Token);
        Assert.Equal(new[]{256,1},h.Forgets.Select(batch=>batch.Length));
        Assert.Equal(shown.Select(e=>e.Id).Order(),h.Forgets.SelectMany(x=>x).Order());
        Assert.Equal(hidden.Id,Assert.Single(h.Entries).Id);
        Assert.Empty(h.Purges);
    });

    [Fact]
    public Task Real_deleted_workspace_clears_exact_missing_record_and_preserves_foreign_bytes()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);
        var settings=AppSettings.Current;
        var prior=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.TrashRetentionDays);
        var root=Directory.CreateTempSubdirectory("muninn-trash-ui-").FullName;
        settings.ClipsFolder=root;
        settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.TrashRetentionDays=7;
        var window=new NativeWindow();
        NativeTrashWorkspace? view=null;
        NativeTrashJournal? journal=null;
        var fixtureReceipts=new HashSet<Guid>();
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        try
        {
            var session=(NativeLibrarySession)typeof(NativeWindow).GetField("session",flags)!.GetValue(window)!;
            journal=(NativeTrashJournal)typeof(NativeLibrarySession).GetField("trash",flags)!.GetValue(session)!;
            async Task<NativeTrashJournal.Receipt> Retain(string name)
            {
                var path=Path.Combine(root,name+".mp4");
                File.WriteAllText(path,"fixture bytes "+name);
                var receipt=await journal!.MoveAsync(Guid.NewGuid(),Muninn.Media.MediaSource.Capture(path),
                    new Muninn.Gallery.ClipDetails(DateTimeOffset.UtcNow,"Fixture",name){IndexId=Guid.NewGuid()},
                    _=>true,(_,_,_,_)=>Task.CompletedTask,default);
                fixtureReceipts.Add(receipt.Id);
                return receipt;
            }
            var missing=await Retain("Unique Clear Fixture Missing");
            var foreign=await Retain("Unique Clear Fixture Replaced");
            File.Delete(missing.Retained);
            File.Delete(foreign.Retained);
            File.WriteAllText(foreign.Retained,"foreign bytes");
            var journalEntries=await session.TrashInventoryAsync(default);
            Assert.True(journalEntries.Single(e=>e.Id==missing.Id).CanForget);
            Assert.True(journalEntries.Single(e=>e.Id==foreign.Id).CanForget);
            Assert.False(journal.Inventory(_=>false,default).Single(e=>e.Id==missing.Id).CanForget);
            typeof(NativeWindow).GetField("page",flags)!.SetValue(window,"Recently Deleted");
            view=(NativeTrashWorkspace)typeof(NativeWindow).GetMethod("BuildTrashWorkspace",flags)!.Invoke(window,null)!;
            view.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/Design.xaml",UriKind.Relative)});
            await view.LoadAsync();Arrange(view);
            var button=Find<Button>(view,"TrashClearStale:"+missing.Id.ToString("N"));
            Assert.True(button.IsEnabled);
            var peer=new System.Windows.Automation.Peers.ButtonAutomationPeer(button);
            ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
            for(int attempt=0;attempt<50&&!Find<TextBlock>(view,"TrashFeedback").Text.Contains("stale entry cleared");attempt++)
                await Task.Delay(30);
            Assert.Contains("1 stale entry cleared",Find<TextBlock>(view,"TrashFeedback").Text);
            var remaining=await session.TrashInventoryAsync(default);
            Assert.DoesNotContain(remaining,e=>e.Id==missing.Id);
            Assert.Contains(remaining,e=>e.Id==foreign.Id);
            Assert.Equal("foreign bytes",File.ReadAllText(foreign.Retained));
        }
        finally
        {
            if(view!=null)await view.DrainAsync();
            typeof(NativeWindow).GetMethod("DisposeWindow",flags)!.Invoke(window,null);
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.TrashRetentionDays)=prior;
            Directory.Delete(root,true);
            // The process shares its throwaway profile across many tests. Close only
            // this fixture's exact receipts, including the intentionally untouched
            // replaced record, after disposing its private media directory.
            if(journal!=null)
                foreach(var entry in journal.Inventory(_=>true,default).Where(x=>fixtureReceipts.Contains(x.Id)))
                    journal.Forget(entry.Id,_=>true);
            Assert.DoesNotContain(journal?.Inventory(_=>true,default)??[],e=>fixtureReceipts.Contains(e.Id));
        }
    });
}
