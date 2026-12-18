using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using QuickClip.Library;
using QuickClip.NativeUi;
using QuickClip.Recording;
using Button = System.Windows.Controls.Button;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class ManagedLibraryControlTests
{
    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var item in Walk(child)) yield return item;
    }
    private static T Find<T>(DependencyObject root,string id) where T:DependencyObject =>
        Walk(root).OfType<T>().Single(e=>AutomationProperties.GetAutomationId(e)==id);
    private static void Click(DependencyObject root,string id)=>
        Find<Button>(root,id).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    private static async Task Drain()=>await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

    [Fact]
    public Task Deleted_rail_tracks_actual_retention_setting_and_rejects_disabled_navigation()=>NativeOverlayTests.Sta(async()=>
    {
        Assert.True(AppSettings.SaveDisabled);
        var settings=AppSettings.Current;
        int before=settings.TrashRetentionDays;
        NativeWindow? window=null;
        try
        {
            settings.TrashRetentionDays=0;
            window=new NativeWindow();
            var rail=(Panel)window.FindName("RailBottom");
            var deleted=Find<Button>(rail,"NavDeleted");
            var jobs=Find<Button>(rail,"NavJobs");
            Assert.Equal(rail.Children.IndexOf(jobs)+1,rail.Children.IndexOf(deleted));
            Assert.Equal(Visibility.Collapsed,deleted.Visibility);
            const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            Task Open(string target)=>(Task)typeof(NativeWindow).GetMethod("ShowNativeWorkspaceAsync",flags)!.Invoke(window,[target])!;
            var workspace=(ContentControl)window.FindName("OtherWorkspace");
            await Open("Settings");
            var view=Assert.IsType<NativeSettingsView>(workspace.Content);
            Find<RadioButton>(view,"SettingsCategory:storage").IsChecked=true;
            var combo=Find<ComboBox>(view,"Trashretention");
            Assert.Equal(0,combo.SelectedIndex);
            // Direct workspace requests and even a synthetic hidden-button click must fail closed.
            await Open("Recently Deleted");
            Click(rail,"NavDeleted");
            Assert.Same(view,workspace.Content);
            combo.SelectedIndex=1;
            Assert.Equal(7,settings.TrashRetentionDays);
            Assert.Equal(Visibility.Visible,deleted.Visibility);
            Find<RadioButton>(view,"TrashretentionChoice:30").IsChecked=true;
            Assert.Equal(30,settings.TrashRetentionDays);
            Assert.Equal(Visibility.Visible,deleted.Visibility);
            Find<RadioButton>(view,"TrashretentionChoice:0").IsChecked=true;
            Assert.Equal(0,settings.TrashRetentionDays);
            Assert.Equal(Visibility.Collapsed,deleted.Visibility);
            Assert.Same(deleted,Find<Button>(rail,"NavDeleted"));
            await Open("Recently Deleted");
            Assert.Same(view,workspace.Content);
        }
        finally
        {
            if(window!=null)typeof(NativeWindow).GetMethod("DisposeWindow",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(window,null);
            settings.TrashRetentionDays=before;
        }
    });

    [Fact]
    public Task Excluded_folder_controls_use_the_picker_persist_and_roll_back_rejected_saves()=>NativeOverlayTests.Sta(async()=>
    {
        var scratch=Directory.CreateTempSubdirectory("mla-ui-");
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            Directory.CreateDirectory(Path.Combine(root,"Game","Old"));
            var settings=new AppSettings{ClipsFolder=root,AdditionalClipSources=[],LibraryExclusions=[]};
            var model=new NativeSettingsModel("Dark",false,1,"Watch",AppSettings.Current.RecordFps,
                RecordingPresets.FrameRates.ToArray(),"Separate",["Separate"]);
            var view=new NativeSettingsView(model,_=>{},_=>{},_=>{},_=>{},_=>{},_=>{});
            string? picked=null;bool allow=true,accept=true;int saves=0,refreshes=0;
            var panel=view.CreateExcludedFolderControls(()=>allow,()=>settings,()=>picked,next=>
            {
                saves++;if(accept)settings.LibraryExclusions=next;return accept;
            },()=>refreshes++);
            var result=Find<TextBlock>(panel,"ExcludedFolderResult");
            var editor = Find<FrameworkElement>(panel, "ExcludedFolderEditor");
            var toggle = Find<Button>(panel, "EditExcludedFolders");
            Assert.Equal(Visibility.Collapsed, editor.Visibility);
            Assert.Empty(Find<StackPanel>(panel, "ExcludedFolderList").Children);
            Click(panel, "EditExcludedFolders");
            Assert.Equal(Visibility.Visible, editor.Visibility);
            Assert.Equal("Cancel", toggle.Content);
            Click(panel,"ChooseExcludedFolder");Assert.Equal(0,saves);
            picked=scratch.FullName;Click(panel,"ChooseExcludedFolder");
            Assert.Equal(0,saves);Assert.Contains("inside",result.Text);
            picked=Path.Combine(root,"Game","Old");Click(panel,"ChooseExcludedFolder");
            Assert.Equal([@"Game\Old"],settings.LibraryExclusions);Assert.Equal(1,refreshes);
            Assert.Equal(Visibility.Collapsed, editor.Visibility);
            Assert.Equal("Show in Gallery", Find<Button>(panel, "RemoveExcludedFolder:0").Content);
            Assert.Contains(Walk(panel).OfType<TextBlock>(), text => text.Text == Path.Combine(root, "Game", "Old"));
            Click(panel, "EditExcludedFolders");
            Click(panel,"ChooseExcludedFolder");Assert.Equal(1,saves);Assert.Contains("already",result.Text);
            if (editor.Visibility == Visibility.Collapsed) Click(panel, "EditExcludedFolders");
            var input=Find<System.Windows.Controls.TextBox>(panel,"ExcludedFolderInput");
            accept=false;input.Text="Drafts";Click(panel,"AddExcludedFolder");
            Assert.Equal([@"Game\Old"],settings.LibraryExclusions);Assert.Equal("Drafts",input.Text);
            Assert.Contains("not saved",result.Text);Assert.Equal(1,refreshes);
            Assert.Equal(Visibility.Visible, editor.Visibility);
            accept=true;Click(panel,"AddExcludedFolder");
            Assert.Equal(Visibility.Collapsed, editor.Visibility);
            Click(panel, "EditExcludedFolders");
            input.Text = "Unwanted";
            Click(panel, "EditExcludedFolders");
            Assert.Equal(Visibility.Collapsed, editor.Visibility);
            Assert.Empty(input.Text);
            Assert.Equal([@"Game\Old","Drafts"],settings.LibraryExclusions);Assert.Equal("",input.Text);
            Click(panel,"RemoveExcludedFolder:0");
            Assert.Equal(["Drafts"],settings.LibraryExclusions);Assert.Equal(3,refreshes);
            allow=false;Click(panel,"RemoveExcludedFolder:0");Assert.Equal(["Drafts"],settings.LibraryExclusions);
            Assert.True(Directory.Exists(Path.Combine(root,"Game","Old")));
            await Drain();
        }
        finally{scratch.Delete(true);}
    });

    [Fact]
    public Task Deleted_cards_play_only_until_restore_and_confirm_single_deletion()=>NativeOverlayTests.Sta(async()=>
    {
        var first=new NativeTrashJournal.Entry(Guid.NewGuid(),Guid.NewGuid(),"First",@"C:\Fixture\First.mp4",DateTimeOffset.Now,42,true,false,null)
            {CanPurge=true,CanPlay=true,ExpiresAt=DateTimeOffset.UtcNow.AddDays(3),Game="Fixture",DurationSeconds=9};
        var second=first with{Id=Guid.NewGuid(),Title="Second",CanPlay=false,TrashedAt=first.TrashedAt.AddMinutes(-1)};
        var entries=new[]{first,second};
        var order=new List<string>();Guid[] restored=[],purged=[];
        var view=new NativeTrashWorkspace(_=>Task.FromResult(entries),(ids,_)=>
        {
            order.Add("restore");restored=ids;entries=entries.Where(x=>!ids.Contains(x.Id)).ToArray();
            return Task.FromResult(new NativeLibrarySession.TrashOperation(Guid.Empty,ids.Length,[],false));
        },(ids,_,_)=>
        {
            purged=ids;entries=entries.Where(x=>!ids.Contains(x.Id)).ToArray();
            return Task.FromResult(new NativeLibrarySession.TrashOperation(Guid.Empty,ids.Length,[],false));
        },work=>work(CancellationToken.None),()=>{},()=>{},CancellationToken.None,
        (_,_)=>Task.FromResult<System.Windows.Media.Imaging.BitmapImage?>(null),
        async(_,_,token,controls)=>
        {
            order.Add("play");
            try{await Task.Delay(Timeout.Infinite,token);}
            finally{order.Add("released");}
        });
        await view.LoadAsync();await Drain();
        var list=Find<ListBox>(view,"TrashEntries");
        Assert.Equal(2,list.Items.Count);
        foreach(var card in list.Items.Cast<Border>())
        {
            Assert.Equal(new[]{"Play","Restore","Permanently delete"},card.ContextMenu.Items.Cast<MenuItem>().Select(x=>x.Header.ToString()));
            Assert.False(card.AllowDrop);
        }
        Find<TextBox>(view,"TrashSearch").Text="Second";await Drain();
        Assert.Single(list.Items);Assert.StartsWith("Second, ",AutomationProperties.GetName((Border)list.Items[0]));
        Find<TextBox>(view,"TrashSearch").Text="";await Drain();
        Assert.Equal(2,list.Items.Count);
        var sort=Find<ComboBox>(view,"TrashSort");
        Assert.StartsWith("First, ",AutomationProperties.GetName((Border)list.Items[0]));
        sort.SelectedIndex=1;await Drain();
        Assert.StartsWith("Second, ",AutomationProperties.GetName((Border)list.Items[0]));
        sort.SelectedIndex=0;await Drain();
        Assert.StartsWith("First, ",AutomationProperties.GetName((Border)list.Items[0]));
        Assert.False(Find<Button>(view,"TrashPlay:"+second.Id.ToString("N")).IsEnabled);
        Assert.Contains(Walk(view).OfType<TextBlock>(),t=>t.Text.StartsWith("3 days left"));
        // A card action replaces a multi-selection with that card alone.
        list.SelectAll();
        Click(view,"TrashDelete:"+second.Id.ToString("N"));
        Assert.Empty(purged);Assert.Single(list.SelectedItems);
        Click(view,"TrashConfirmPermanent");await Drain();
        Assert.Equal([second.Id],purged);
        Click(view,"TrashPlay:"+first.Id.ToString("N"));await Drain();
        Assert.Equal(["play"],order);Assert.Empty(restored);
        var player=Find<NativeRetainedPlayer>(view,"TrashReadOnlyPlayer");
        Assert.Equal(Visibility.Visible,player.Visibility);
        Assert.NotNull(Find<Slider>(player,"TrashPlaybackSeek"));
        Assert.NotNull(Find<Slider>(player,"TrashPlaybackVolume"));
        Assert.NotNull(Find<CheckBox>(player,"TrashPlaybackMute"));
        Assert.NotNull(Find<ComboBox>(player,"TrashPlaybackSpeed"));
        Assert.Equal(new[]{"TrashClosePreview","TrashPlaybackToggle","TrashPlaybackBack","TrashPlaybackForward"},
            Walk(player).OfType<Button>().Select(AutomationProperties.GetAutomationId));
        // A stale hidden Gallery action cannot restore while the player is active.
        Click(view,"TrashRestore:"+first.Id.ToString("N"));Assert.Empty(restored);
        Click(player,"TrashClosePreview");await Drain();
        for(int i=0;i<20&&player.Visibility!=Visibility.Collapsed;i++)await Drain();
        Assert.Equal(Visibility.Collapsed,player.Visibility);
        Click(view,"TrashRestore:"+first.Id.ToString("N"));
        for(int i=0;i<20&&restored.Length==0;i++)await Drain();
        // The decoder and its lease are released before the journal is asked to restore.
        Assert.Equal(["play","released","restore"],order);
        Assert.Equal([first.Id],restored);Assert.Empty(list.Items);
    });
}
