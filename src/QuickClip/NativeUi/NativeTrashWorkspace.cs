using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QuickClip.Library;
using QuickClip.Media;

namespace QuickClip.NativeUi;

// Inline confirmation is scoped to this workspace, not another application
// dialog host. The journal is still the authority for every item at commit time.
internal sealed class NativeTrashWorkspace:UserControl
{
    private sealed record Row(NativeTrashJournal.Entry Entry,Image Thumbnail,TextBlock Placeholder);
    private readonly Func<CancellationToken,Task<NativeTrashJournal.Entry[]>> inventory;
    private readonly Func<Guid[],CancellationToken,Task<NativeLibrarySession.TrashOperation>> restore;
    private readonly Func<Guid[],bool,CancellationToken,Task<NativeLibrarySession.TrashOperation>> purge;
    private readonly Func<Func<CancellationToken,Task>,Task> run;
    private readonly CancellationToken lifetime;
    private readonly Func<Guid,CancellationToken,Task<BitmapImage?>>? thumbnail;
    private readonly Func<Guid,Action<BitmapSource>,CancellationToken,Task>? play;
    private readonly ListBox list=new(){SelectionMode=SelectionMode.Extended,Margin=new Thickness(0,12,0,12),BorderThickness=new Thickness(0)};
    private readonly TextBlock totals=Text("Reading retained clips...","Fg2"),detail=Text("","Fg2"),feedback=Text("","Fg1");
    private readonly TextBlock warning=Text("","Err"),playingTitle=Text("","Fg1");
    private readonly StackPanel confirmation=new(){Visibility=Visibility.Collapsed,Margin=new Thickness(0,8,0,0)};
    private readonly StackPanel preview=new(){Visibility=Visibility.Collapsed,Margin=new Thickness(0,8,0,0)};
    private readonly Image screen=new(){Width=480,Height=270,Stretch=Stretch.Uniform};
    private readonly Button back,refresh,select,restoreButton,purgeButton,confirm,cancelOperation;
    private NativeTrashJournal.Entry[] allEntries=[];
    private readonly TextBox search=new(){Width=180,MaxLength=128,Margin=new Thickness(0,4,8,4)};
    private readonly ComboBox games=new(){MinWidth=140,Margin=new Thickness(0,4,8,4)};
    private readonly ComboBox dates=new(){MinWidth=125,Margin=new Thickness(0,4,8,4)};
    private readonly ComboBox order=new(){MinWidth=110,Margin=new Thickness(0,4,8,4)};
    private readonly CheckBox favorite=new(){Content="Favorites",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,4,8,4)};
    private bool updatingFilters;
    private Guid[] armed=[];
    private bool busy;
    // At most one thumbnail reader and one preview decoder; both end before any mutation.
    private CancellationTokenSource? thumbnailWork,previewWork;
    private Task thumbnailTask=Task.CompletedTask,previewTask=Task.CompletedTask;
    internal NativeTrashWorkspace(
        Func<CancellationToken,Task<NativeTrashJournal.Entry[]>> inventory,
        Func<Guid[],CancellationToken,Task<NativeLibrarySession.TrashOperation>> restore,
        Func<Guid[],bool,CancellationToken,Task<NativeLibrarySession.TrashOperation>> purge,
        Func<Func<CancellationToken,Task>,Task> run,Action backAction,Action cancelAction,CancellationToken lifetime,
        Func<Guid,CancellationToken,Task<BitmapImage?>>? thumbnail=null,
        Func<Guid,Action<BitmapSource>,CancellationToken,Task>? play=null)
    {
        this.inventory=inventory;this.restore=restore;this.purge=purge;this.run=run;this.lifetime=lifetime;
        this.thumbnail=thumbnail;this.play=play;
        AutomationProperties.SetAutomationId(this,"RecentlyDeletedWorkspace");
        var root=new DockPanel{Margin=new Thickness(20)};
        var header=new StackPanel();DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var toolbar=new WrapPanel();
        back=Button("Back to Clips","TrashBack",backAction);
        refresh=Button("Refresh","TrashRefresh",async()=>await LoadAsync());
        select=Button("Select all","TrashSelectAll",()=>list.SelectAll());
        cancelOperation=Button("Cancel operation","TrashCancelOperation",cancelAction);
        toolbar.Children.Add(back);toolbar.Children.Add(refresh);toolbar.Children.Add(select);toolbar.Children.Add(cancelOperation);
        header.Children.Add(toolbar);
        var filters=new WrapPanel();
        AutomationProperties.SetAutomationId(search,"TrashSearch");AutomationProperties.SetName(search,"Search retained clips");
        AutomationProperties.SetAutomationId(games,"TrashGameFilter");AutomationProperties.SetName(games,"Filter by game");
        AutomationProperties.SetAutomationId(dates,"TrashDateFilter");AutomationProperties.SetName(dates,"Deleted date");
        AutomationProperties.SetAutomationId(order,"TrashSort");AutomationProperties.SetName(order,"Sort by deleted date");
        AutomationProperties.SetAutomationId(favorite,"TrashFavorites");
        games.ItemsSource=new[]{"All games"};games.SelectedIndex=0;
        dates.ItemsSource=new[]{"All dates","Today","Yesterday","Last 7 days","Last 30 days"};dates.SelectedIndex=0;
        order.ItemsSource=new[]{"Newest","Oldest"};order.SelectedIndex=0;
        filters.Children.Add(search);filters.Children.Add(games);filters.Children.Add(dates);filters.Children.Add(order);filters.Children.Add(favorite);
        header.Children.Add(filters);
        search.TextChanged+=async(_,_)=>await ChangeFiltersAsync();
        games.SelectionChanged+=async(_,_)=>await ChangeFiltersAsync();
        dates.SelectionChanged+=async(_,_)=>await ChangeFiltersAsync();
        order.SelectionChanged+=async(_,_)=>await ChangeFiltersAsync();
        favorite.Checked+=async(_,_)=>await ChangeFiltersAsync();
        favorite.Unchecked+=async(_,_)=>await ChangeFiltersAsync();
        header.Children.Add(Text("Retained clips can be restored. Delete Permanently is irreversible; it does not use the Windows Recycle Bin. Retained sizes are logical file sizes, not guaranteed reclaimed space. Clips are not removed automatically when retention elapses.","Fg2"));
        totals.Margin=new Thickness(0,8,0,0);AutomationProperties.SetAutomationId(totals,"TrashTotals");header.Children.Add(totals);
        var stop=Button("Close preview","TrashClosePreview",async()=>await StopPreviewAsync());
        stop.HorizontalAlignment=HorizontalAlignment.Left;
        screen.HorizontalAlignment=HorizontalAlignment.Left;
        AutomationProperties.SetAutomationId(screen,"TrashPreviewVideo");
        AutomationProperties.SetAutomationId(playingTitle,"TrashPreviewTitle");
        preview.Children.Add(playingTitle);preview.Children.Add(screen);preview.Children.Add(stop);
        header.Children.Add(preview);
        var footer=new StackPanel();DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        AutomationProperties.SetAutomationId(detail,"TrashDetails");footer.Children.Add(detail);
        var buttons=new WrapPanel();footer.Children.Add(buttons);
        restoreButton=Button("Restore selected","TrashRestoreSelected",async()=>await ExecuteAsync(false,SelectedIds()),"PrimaryButton");
        purgeButton=Button("Delete Permanently...","TrashDeletePermanent",Arm);
        purgeButton.SetResourceReference(ForegroundProperty,"Err");
        buttons.Children.Add(restoreButton);buttons.Children.Add(purgeButton);
        confirmation.Children.Add(warning);
        var confirms=new WrapPanel();confirmation.Children.Add(confirms);
        confirm=Button("Confirm irreversible deletion","TrashConfirmPermanent",async()=>await ConfirmAsync());
        confirm.SetResourceReference(ForegroundProperty,"Err");
        confirms.Children.Add(confirm);confirms.Children.Add(Button("Keep files","TrashKeepFiles",Disarm));
        footer.Children.Add(confirmation);
        AutomationProperties.SetAutomationId(feedback,"TrashFeedback");footer.Children.Add(feedback);
        list.SetResourceReference(Control.BackgroundProperty,"Panel");list.SetResourceReference(Control.ForegroundProperty,"Fg1");
        AutomationProperties.SetAutomationId(list,"TrashEntries");AutomationProperties.SetName(list,"Retained clips");
        // Cards wrap to the available width and scroll vertically.
        list.ItemsPanel=new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        list.SelectionChanged+=(_,_)=>{Disarm();Update();};root.Children.Add(list);Content=root;
        Unloaded+=(_,_)=>{thumbnailWork?.Cancel();previewWork?.Cancel();};
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)previewWork?.Cancel();};
        Update();
    }
    private static TextBlock Text(string text,string brush)
    {
        var result=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)};
        result.SetResourceReference(TextBlock.ForegroundProperty,brush);return result;
    }
    private static Button Button(string text,string id,Action action,string style="GhostButton")
    {
        var result=new Button{Content=text,Margin=new Thickness(0,4,8,4),MinHeight=32,Padding=new Thickness(10,4,10,4)};
        result.SetResourceReference(StyleProperty,style);AutomationProperties.SetAutomationId(result,id);
        result.Click+=(_,_)=>action();return result;
    }
    private static Button IconButton(string icon,string ink,string name,string id,Action action)
    {
        var glyph=new VIcon(icon);glyph.SetResourceReference(VIcon.InkProperty,ink);
        var result=Button("",id,action);
        result.Content=glyph;result.ToolTip=name;result.MinWidth=32;result.Margin=new Thickness(0,0,4,0);
        ToolTipService.SetShowOnDisabled(result,true);
        AutomationProperties.SetName(result,name);return result;
    }
    private static Row RowOf(object item)=>(Row)((FrameworkElement)item).Tag;
    private Row[] Chosen()=>list.SelectedItems.Cast<object>().Select(RowOf).ToArray();
    private Guid[] SelectedIds()=>Chosen().Select(x=>x.Entry.Id).ToArray();
    private static string Size(long bytes)=>$"{bytes:N0} bytes";
    private static string Expiry(NativeTrashJournal.Entry entry)=>entry.ExpiresAt is {} date
        ?(entry.ExpiryDue?"Retention elapsed; still retained":$"{DaysLeft(date,DateTimeOffset.UtcNow)} left, until {date.LocalDateTime:g}")
        :"No retention deadline";
    // A partly elapsed day still counts: never show zero before the deadline.
    internal static string DaysLeft(DateTimeOffset expires,DateTimeOffset now)
    {
        int days=(int)Math.Max(1,Math.Ceiling((expires-now).TotalDays));
        return days==1?"1 day":$"{days} days";
    }
    private FrameworkElement Card(NativeTrashJournal.Entry entry)
    {
        var image=new Image{Stretch=Stretch.UniformToFill};
        var placeholder=Text(entry.RetainedBytes==0?"Retained file unavailable":"No preview","Fg3");
        placeholder.HorizontalAlignment=HorizontalAlignment.Center;placeholder.VerticalAlignment=VerticalAlignment.Center;
        var frame=new Grid{Width=240,Height=135,ClipToBounds=true};
        frame.SetResourceReference(Panel.BackgroundProperty,"Sunken");
        frame.Children.Add(placeholder);frame.Children.Add(image);
        var words=new StackPanel{Width=240};
        var title=Text(entry.Title,"Fg1");title.TextWrapping=TextWrapping.NoWrap;title.TextTrimming=TextTrimming.CharacterEllipsis;
        title.FontWeight=FontWeights.SemiBold;title.ToolTip=entry.Original;
        words.Children.Add(frame);words.Children.Add(title);
        var facts=new List<string>();
        if(!string.IsNullOrWhiteSpace(entry.Game))facts.Add(entry.Game);
        if(entry.DurationSeconds is double seconds&&seconds>0)facts.Add(Fmt.CompactDuration(seconds));
        facts.Add(Size(entry.RetainedBytes));
        words.Children.Add(Text(string.Join(" · ",facts),"Fg2"));
        words.Children.Add(Text($"Deleted {entry.TrashedAt.LocalDateTime:g}","Fg3"));
        words.Children.Add(Text(Expiry(entry),entry.ExpiryDue?"Warn":"Fg2"));
        if((entry.BlockReason??entry.PurgeBlockReason) is {} blocked)words.Children.Add(Text(blocked,"Warn"));
        var actions=new StackPanel{Orientation=Orientation.Horizontal};
        var playButton=IconButton("play","Fg1","Play "+entry.Title,"TrashPlay:"+entry.Id.ToString("N"),async()=>await PlayAsync(entry));
        playButton.IsEnabled=play!=null&&entry.CanPlay;
        var restoreOne=IconButton("restore","Fg1","Restore "+entry.Title,"TrashRestore:"+entry.Id.ToString("N"),
            async()=>{if(Only(entry.Id))await ExecuteAsync(false,[entry.Id]);});
        restoreOne.IsEnabled=entry.CanRestore;
        var deleteOne=IconButton("trash","Err","Delete permanently "+entry.Title,"TrashDelete:"+entry.Id.ToString("N"),
            ()=>{if(Only(entry.Id))Arm();});
        deleteOne.IsEnabled=entry.CanPurge;
        actions.Children.Add(playButton);actions.Children.Add(restoreOne);actions.Children.Add(deleteOne);
        words.Children.Add(actions);
        var card=new Border{Child=words,Padding=new Thickness(8),CornerRadius=new CornerRadius(10),
            Tag=new Row(entry,image,placeholder)};
        card.SetResourceReference(Border.BackgroundProperty,"Raised");
        AutomationProperties.SetName(card,$"{entry.Title}, {Expiry(entry)}");
        return card;
    }
    // A card action applies to that card alone, replacing any multi-selection.
    private bool Only(Guid id)
    {
        if(busy)return false;
        var item=list.Items.Cast<object>().FirstOrDefault(x=>RowOf(x).Entry.Id==id);
        if(item==null)return false;
        list.SelectedItems.Clear();list.SelectedItems.Add(item);return true;
    }
    private void Disarm(){armed=[];confirmation.Visibility=Visibility.Collapsed;}
    private void Arm()
    {
        var entries=Chosen();
        if(busy||entries.Length is <1 or >256||entries.Any(x=>!x.Entry.CanPurge))return;
        armed=SelectedIds();warning.Text=$"Permanently delete {armed.Length} selected retained clip(s)? This cannot be undone. No physical-space saving is promised.";
        confirmation.Visibility=Visibility.Visible;confirm.Focus();
    }
    private async Task ConfirmAsync()
    {
        var ids=armed;
        if(busy||ids.Length==0||!ids.SequenceEqual(SelectedIds())){Disarm();return;}
        Disarm();await ExecuteAsync(true,ids);
    }
    private void Update()
    {
        var chosen=Chosen();bool valid=chosen.Length is >=1 and <=256;
        back.IsEnabled=refresh.IsEnabled=list.IsEnabled=!busy;
        search.IsEnabled=games.IsEnabled=dates.IsEnabled=order.IsEnabled=favorite.IsEnabled=!busy;
        select.IsEnabled=!busy&&list.Items.Count is >0 and <=256;
        cancelOperation.IsEnabled=busy;
        restoreButton.IsEnabled=!busy&&valid&&chosen.All(x=>x.Entry.CanRestore);
        purgeButton.IsEnabled=!busy&&valid&&chosen.All(x=>x.Entry.CanPurge);
        detail.Text=chosen.Length==1
            ?$"{chosen[0].Entry.Original}\nDeleted {chosen[0].Entry.TrashedAt.LocalDateTime:g} / {Expiry(chosen[0].Entry)}\nRestore: {chosen[0].Entry.BlockReason??(chosen[0].Entry.IndexRepairPending?"Finish index repair":"Ready")}\nPermanent deletion: {chosen[0].Entry.PurgeBlockReason??"Eligible; confirmation required"}"
            :chosen.Length>256?"Select no more than 256 clips per operation.":chosen.Length==0?"Select retained clips to restore or permanently delete. Use Ctrl or Shift to select several.":$"{chosen.Length} selected / {chosen.Count(x=>x.Entry.CanRestore)} restorable / {chosen.Count(x=>x.Entry.CanPurge)} eligible for permanent deletion";
    }
    private async Task ReadAsync(CancellationToken ct)
    {
        allEntries=await inventory(ct);
        updatingFilters=true;
        try
        {
            string? selected=games.SelectedItem as string;
            var options=new[]{"All games"}.Concat(allEntries.Select(e=>e.Game).OfType<string>()
                .Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)).ToArray();
            games.ItemsSource=options;games.SelectedItem=options.FirstOrDefault(s=>s==selected)??options[0];
        }
        finally{updatingFilters=false;}
        ApplyFilters();
    }
    private void ApplyFilters()
    {
        var selected=SelectedIds().ToHashSet();
        var entries=BetaLibraryPresentation.FilterTrash(allEntries,search.Text,games.SelectedIndex>0?games.SelectedItem as string:null,
            dates.SelectedItem as string??"All dates",order.SelectedIndex!=1,favorite.IsChecked==true,DateTime.Today);
        list.Items.Clear();
        foreach(var entry in entries)
        {
            var card=Card(entry);list.Items.Add(card);
            if(selected.Contains(entry.Id))list.SelectedItems.Add(card);
        }
        totals.Text=allEntries.Length==0?"Recently Deleted is empty.":$"{entries.Length:N0} of {allEntries.Length:N0} retained clips / {Size(entries.Sum(e=>e.RetainedBytes))} logical retained size";
        Update();
    }
    private async Task ChangeFiltersAsync()
    {
        if(busy||updatingFilters||lifetime.IsCancellationRequested)return;
        Disarm();busy=true;Update();
        try{await StopThumbnailsAsync();await StopPreviewAsync();ApplyFilters();}
        finally{busy=false;Update();StartThumbnails();}
    }
    private void StartThumbnails()
    {
        if(thumbnail==null||lifetime.IsCancellationRequested||list.Items.Count==0)return;
        var rows=list.Items.Cast<object>().Select(RowOf).Where(x=>x.Entry.CanPlay).ToArray();
        var work=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        thumbnailWork=work;thumbnailTask=LoadThumbnailsAsync(rows,work);
    }
    private async Task LoadThumbnailsAsync(Row[] rows,CancellationTokenSource work)
    {
        try
        {
            foreach(var row in rows)
            {
                try
                {
                    var image=await thumbnail!(row.Entry.Id,work.Token);
                    work.Token.ThrowIfCancellationRequested();
                    if(image==null)continue;
                    row.Thumbnail.Source=image;row.Placeholder.Visibility=Visibility.Collapsed;
                }
                catch(OperationCanceledException){return;}
                // One unreadable retained file leaves its placeholder; it never blocks recovery.
                catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Recently Deleted preview unavailable",ex);}
            }
        }
        finally{if(ReferenceEquals(thumbnailWork,work))thumbnailWork=null;work.Dispose();}
    }
    private async Task StopThumbnailsAsync(){thumbnailWork?.Cancel();await thumbnailTask;}
    private async Task PlayAsync(NativeTrashJournal.Entry entry)
    {
        if(play==null||busy||!entry.CanPlay||lifetime.IsCancellationRequested)return;
        await StopPreviewAsync();
        if(busy||previewWork!=null)return;
        var work=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        previewWork=work;playingTitle.Text="Playing "+entry.Title;screen.Source=null;preview.Visibility=Visibility.Visible;
        previewTask=RunPreviewAsync(entry.Id,work);
    }
    private async Task RunPreviewAsync(Guid id,CancellationTokenSource work)
    {
        try
        {
            var token=work.Token;
            await play!(id,frame=>
                // The decoder worker waits for each frame, so at most one is queued.
                Dispatcher.InvokeAsync(()=>{if(ReferenceEquals(previewWork,work))screen.Source=frame;},
                    DispatcherPriority.Background,token).Task.GetAwaiter().GetResult(),token);
        }
        catch(OperationCanceledException){}
        catch(Exception ex)
        {
            Log.Failure(DiagnosticCategory.Library,"Recently Deleted playback failed",ex);
            feedback.Text=ex is ExportException?ex.Message:"This retained clip could not be played.";
            preview.Visibility=Visibility.Collapsed;
        }
        finally
        {
            if(ReferenceEquals(previewWork,work))previewWork=null;
            if(work.IsCancellationRequested){preview.Visibility=Visibility.Collapsed;screen.Source=null;}
            work.Dispose();
        }
    }
    private async Task StopPreviewAsync(){previewWork?.Cancel();await previewTask;preview.Visibility=Visibility.Collapsed;screen.Source=null;}
    internal Task LoadAsync()=>RunAsync(async ct=>{await ReadAsync(ct);feedback.Text="";});
    private async Task ExecuteAsync(bool permanent,Guid[] ids)
    {
        var chosen=Chosen();
        if(busy||ids.Length is <1 or >256||!ids.SequenceEqual(SelectedIds())||chosen.Any(x=>permanent?!x.Entry.CanPurge:!x.Entry.CanRestore))return;
        await RunAsync(async ct=>
        {
            var result=permanent?await purge(ids,true,ct):await restore(ids,ct);
            feedback.Text=$"{result.Completed} {(permanent?"permanently deleted":"restored")}. "+
                (result.Cancelled?"Cancelled; completed changes are retained. ":"")+
                (result.Errors.Length>0?$"{result.Errors.Length} blocked: "+string.Join(" / ",result.Errors.Distinct().Take(3)):"");
            // Partial progress is durable. Read with the window lifetime rather
            // than the now-cancelled operation token to show the actual inventory.
            await ReadAsync(lifetime);
        });
    }
    private async Task RunAsync(Func<CancellationToken,Task> action)
    {
        if(busy||lifetime.IsCancellationRequested)return;
        Disarm();busy=true;Update();
        try
        {
            // Release retained-file readers and leases before the journal moves or deletes.
            await StopThumbnailsAsync();await StopPreviewAsync();
            await run(action);
        }
        catch(OperationCanceledException)
        {
            feedback.Text="Cancelled. Refresh to verify retained clips.";
            // An operation may already have committed before its inventory refresh was
            // cancelled. Do not leave an old restore/delete target actionable.
            allEntries=[];list.Items.Clear();totals.Text="Inventory not verified.";
        }
        catch(Exception ex)
        {
            Log.Failure(DiagnosticCategory.Library,"Recently Deleted workspace operation failed",ex);
            feedback.Text=ex is ExportException or LibraryConflictException?ex.Message:"Recovery inventory or operation unavailable. Refresh before retrying.";
            // Do not leave stale actionable rows after an unsuccessful read.
            allEntries=[];list.Items.Clear();totals.Text="Inventory not verified.";
        }
        finally{busy=false;Update();StartThumbnails();}
    }
}
