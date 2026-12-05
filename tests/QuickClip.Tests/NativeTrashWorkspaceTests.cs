using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuickClip.Library;
using QuickClip.NativeUi;

namespace QuickClip.Tests;

[Collection("WPF controls")]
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
}
