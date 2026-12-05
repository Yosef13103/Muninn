using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using QuickClip.Mpv;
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
    private sealed record Row(NativeTrashJournal.Entry Entry,Image Thumbnail,TextBlock Placeholder,
        Border RetentionCard,TextBlock RetentionLabel,TextBlock RetentionDetail)
    {
        internal bool ThumbnailAttempted { get; set; }
    }
    private readonly Func<CancellationToken,Task<NativeTrashJournal.Entry[]>> inventory;
    private readonly Func<Guid[],CancellationToken,Task<NativeLibrarySession.TrashOperation>> restore;
    private readonly Func<Guid[],bool,CancellationToken,Task<NativeLibrarySession.TrashOperation>> purge;
    private readonly Func<Func<CancellationToken,Task>,Task> run;
    private readonly CancellationToken lifetime;
    private readonly Func<Guid,CancellationToken,Task<BitmapImage?>>? thumbnail;
    private readonly Func<Guid,Action<BitmapSource>,CancellationToken,MpvRetainedControls,Task>? play;
    private readonly ListBox list=new(){SelectionMode=SelectionMode.Extended,Margin=new Thickness(0,12,0,12),BorderThickness=new Thickness(0)};
    private readonly TextBlock totals=Text("Reading retained clips...","Fg2"),detail=Text("","Fg2"),feedback=Text("","Fg1");
    private readonly TextBlock warning=Text("","Err");
    private readonly StackPanel confirmation=new(){Visibility=Visibility.Collapsed,Margin=new Thickness(0,8,0,0)};
    private readonly DockPanel library=new(){Margin=new Thickness(20)}; private readonly NativeRetainedPlayer preview;

    private readonly Button back,refresh,select,restoreButton,purgeButton,confirm,cancelOperation;
    private NativeTrashJournal.Entry[] allEntries=[];
    private readonly TextBox search=new(){Width=180,MaxLength=128,Margin=new Thickness(0,4,8,4)};
    private readonly ComboBox games=new(){MinWidth=140,Margin=new Thickness(0,4,8,4)};
    private readonly ComboBox dates=new(){MinWidth=125,Margin=new Thickness(0,4,8,4)};
    private readonly ComboBox order=new(){MinWidth=110,Margin=new Thickness(0,4,8,4)};
    private readonly CheckBox favorite=new(){Content="Favorites",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,4,8,4)};
    private bool updatingFilters;
    private ComboBox? retentionChoice;
    private bool updatingRetention;
    private Guid[] armed=[];
    private bool busy,detached;
    // One inexpensive UI clock for the entire visible workspace, not one
    // timer per clip. The journal remains the authority for retention.
    private readonly DispatcherTimer retentionClock=new(DispatcherPriority.Background){Interval=TimeSpan.FromMinutes(1)};
    // At most one thumbnail reader and one preview decoder; both end before any mutation.
    private CancellationTokenSource? thumbnailWork,previewWork;
    private Task thumbnailTask=Task.CompletedTask,previewTask=Task.CompletedTask;
    internal NativeTrashWorkspace(
        Func<CancellationToken,Task<NativeTrashJournal.Entry[]>> inventory,
        Func<Guid[],CancellationToken,Task<NativeLibrarySession.TrashOperation>> restore,
        Func<Guid[],bool,CancellationToken,Task<NativeLibrarySession.TrashOperation>> purge,
        Func<Func<CancellationToken,Task>,Task> run,Action backAction,Action cancelAction,CancellationToken lifetime,
        Func<Guid,CancellationToken,Task<BitmapImage?>>? thumbnail=null,
        Func<Guid,Action<BitmapSource>,CancellationToken,MpvRetainedControls,Task>? play=null,
        Func<int>? readRetention=null,Func<int,bool>? changeRetention=null)
    {
        this.inventory=inventory;this.restore=restore;this.purge=purge;this.run=run;this.lifetime=lifetime;
        this.thumbnail=thumbnail;this.play=play;
        AutomationProperties.SetAutomationId(this,"RecentlyDeletedWorkspace");
        var root=library;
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
        order.ItemsSource=new[]{"Newest deleted","Oldest deleted"};order.SelectedIndex=0;
        filters.Children.Add(search);filters.Children.Add(games);filters.Children.Add(dates);filters.Children.Add(order);filters.Children.Add(favorite);
        if(readRetention!=null&&changeRetention!=null)
        {
            filters.Children.Add(Text("Keep deleted clips:","Fg2"));
            retentionChoice=new ComboBox{MinWidth=100,Margin=new Thickness(0,4,8,4),
                ItemsSource=Enumerable.Range(7,24).Select(days=>$"{days} days").ToArray(),
                SelectedIndex=readRetention() is >=7 and <=30?readRetention()-7:-1};
            AutomationProperties.SetAutomationId(retentionChoice,"TrashRetentionInline");
            AutomationProperties.SetName(retentionChoice,"Recently Deleted retention");
            retentionChoice.SelectionChanged+=async(_,_)=>{
                if(updatingRetention||busy||detached||previewWork!=null||retentionChoice.SelectedIndex<0)return;
                int requested=retentionChoice.SelectedIndex+7;
                bool accepted=changeRetention(requested);
                updatingRetention=true;
                try{retentionChoice.SelectedIndex=readRetention() is >=7 and <=30?readRetention()-7:-1;}
                finally{updatingRetention=false;}
                if(accepted)await LoadAsync();
                else feedback.Text="Retention preference could not be saved.";
            };
            filters.Children.Add(retentionChoice);
        }
        header.Children.Add(filters);
        search.TextChanged+=async(_,_)=>await ChangeFiltersAsync();
        games.SelectionChanged+=async(_,_)=>await ChangeFiltersAsync();
        dates.SelectionChanged+=async(_,_)=>await ChangeFiltersAsync();
        order.SelectionChanged+=async(_,_)=>await ChangeFiltersAsync();
        favorite.Checked+=async(_,_)=>await ChangeFiltersAsync();
        favorite.Unchecked+=async(_,_)=>await ChangeFiltersAsync();
        header.Children.Add(Text("Retained clips can be restored. Delete Permanently is irreversible; it does not use the Windows Recycle Bin. Retained sizes are logical file sizes, not guaranteed reclaimed space. Clips are not removed automatically when retention elapses.","Fg2"));
        totals.Margin=new Thickness(0,8,0,0);AutomationProperties.SetAutomationId(totals,"TrashTotals");header.Children.Add(totals);
        preview=new NativeRetainedPlayer(async()=>await StopPreviewAsync());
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
        list.Background=Brushes.Transparent;list.SetResourceReference(Control.ForegroundProperty,"Fg1");
        AutomationProperties.SetAutomationId(list,"TrashEntries");AutomationProperties.SetName(list,"Retained clips");
        // Cards wrap to the available width and scroll vertically.
        list.ItemsPanel=new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        list.SelectionChanged+=(_,_)=>{Disarm();Update();};root.Children.Add(list);
        list.SizeChanged+=(_,_)=>{ResizeCards();QueueThumbnails();};
        list.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((_,_)=>QueueThumbnails()));
        var shell=new Grid();shell.Children.Add(root);shell.Children.Add(preview);Content=shell;
        retentionClock.Tick+=(_,_)=>RefreshRetentionCards();
        Loaded+=(_,_)=>{detached=false;RefreshRetentionCards();if(IsVisible)retentionClock.Start();QueueThumbnails();};
        Unloaded+=(_,_)=>{detached=true;retentionClock.Stop();thumbnailWork?.Cancel();previewWork?.Cancel();};
        IsVisibleChanged+=(_,_)=>{
            if(!IsVisible){retentionClock.Stop();thumbnailWork?.Cancel();previewWork?.Cancel();}
            else if(IsLoaded&&!detached){RefreshRetentionCards();retentionClock.Start();QueueThumbnails();}
        };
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
    internal sealed record RetentionPresentation(string Label,string Detail,bool Urgent);
    internal static RetentionPresentation PresentRetention(DateTimeOffset? expires,DateTimeOffset now)
    {
        if(expires is not {} date)return new("No deadline","Retained until you choose what to do.",false);
        if(date<=now)return new("Retention elapsed","Still retained · review or restore",true);
        return new(DaysLeft(date,now)+" left",$"Until {date.LocalDateTime:g}",date-now<=TimeSpan.FromDays(7));
    }
    private static string Expiry(NativeTrashJournal.Entry entry)
    {
        var presentation=PresentRetention(entry.ExpiresAt,DateTimeOffset.UtcNow);
        return presentation.Label+" · "+presentation.Detail;
    }
    private static void PaintRetention(Row row,DateTimeOffset now)
    {
        var p=PresentRetention(row.Entry.ExpiresAt,now);
        row.RetentionLabel.Text=p.Label;row.RetentionDetail.Text=p.Detail;
        row.RetentionLabel.SetResourceReference(TextBlock.ForegroundProperty,p.Urgent?"Err":"Fg1");
        row.RetentionCard.SetResourceReference(Border.BorderBrushProperty,p.Urgent?"Err":"Line");
        row.RetentionCard.ToolTip=p.Label+" · "+p.Detail;
    }
    private void RefreshRetentionCards()
    {
        if(detached||!IsVisible)return;
        var now=DateTimeOffset.UtcNow;
        foreach(var item in list.Items.OfType<FrameworkElement>())
        {
            var row=RowOf(item);PaintRetention(row,now);
            AutomationProperties.SetName(item,$"{row.Entry.Title}, {row.RetentionLabel.Text} · {row.RetentionDetail.Text}");
        }
        if(!busy)Update();
    }
    // A partly elapsed day still counts: never show zero before the deadline.
    internal static string DaysLeft(DateTimeOffset expires,DateTimeOffset now)
    {
        int days=(int)Math.Max(1,Math.Ceiling((expires-now).TotalDays));
        return days==1?"1 day":$"{days} days";
    }
    // Same poster ratio, radius, card button, title and metadata hierarchy as Clips.
    // Retained receipts never pass through the ordinary Gallery card command builder.
    private static Border Badge(string text)
    {
        return new Border{Background=new SolidColorBrush(Color.FromArgb(199,10,10,12)),
            CornerRadius=new CornerRadius(6),Padding=new Thickness(6,2,6,2),IsHitTestVisible=false,
            Child=new TextBlock{Text=text,Foreground=Brushes.White,FontSize=11,FontWeight=FontWeights.SemiBold}};
    }
    private FrameworkElement Card(NativeTrashJournal.Entry entry)
    {
        var image=new Image{Stretch=Stretch.UniformToFill};
        var placeholder=Text(entry.RetainedBytes==0?"Retained file unavailable":"No preview","Fg3");
        placeholder.HorizontalAlignment=HorizontalAlignment.Center;placeholder.VerticalAlignment=VerticalAlignment.Center;
        var frame=new Grid{Height=135,ClipToBounds=true};
        var poster=new Grid();poster.SetResourceReference(Panel.BackgroundProperty,"Skel");
        poster.Children.Add(placeholder);poster.Children.Add(image);
        poster.SizeChanged+=(_,_)=>poster.Clip=new RectangleGeometry(new Rect(0,0,poster.ActualWidth,poster.ActualHeight),10,10);
        var playButton=Button("","TrashPlay:"+entry.Id.ToString("N"),async()=>await PlayAsync(entry),"CardButton");
        playButton.Margin=new Thickness(0);playButton.Padding=new Thickness(0);playButton.BorderThickness=new Thickness(0);
        playButton.HorizontalContentAlignment=HorizontalAlignment.Stretch;playButton.VerticalContentAlignment=VerticalAlignment.Stretch;
        playButton.Content=poster;playButton.IsEnabled=play!=null&&entry.CanPlay;
        AutomationProperties.SetName(playButton,"Play "+entry.Title);frame.Children.Add(playButton);
        var playGlyph=new VIcon("play"){Width=22,Height=22};
        playGlyph.SetValue(VIcon.InkProperty,Brushes.White);
        var affordance=new Border{Width=44,Height=44,CornerRadius=new CornerRadius(22),
            Background=new SolidColorBrush(Color.FromArgb(200,12,12,16)),Child=playGlyph,
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,
            IsHitTestVisible=false,Visibility=Visibility.Collapsed};
        AutomationProperties.SetAutomationId(affordance,"TrashPlayAffordance:"+entry.Id.ToString("N"));
        void UpdatePlayAffordance()=>affordance.Visibility=playButton.IsEnabled&&
            (playButton.IsMouseOver||playButton.IsKeyboardFocusWithin)?Visibility.Visible:Visibility.Collapsed;
        playButton.MouseEnter+=(_,_)=>UpdatePlayAffordance();
        playButton.MouseLeave+=(_,_)=>UpdatePlayAffordance();
        playButton.IsKeyboardFocusWithinChanged+=(_,_)=>UpdatePlayAffordance();
        playButton.IsEnabledChanged+=(_,_)=>UpdatePlayAffordance();
        frame.Children.Add(affordance);
        var deleted=Badge("DELETED");deleted.HorizontalAlignment=HorizontalAlignment.Left;deleted.VerticalAlignment=VerticalAlignment.Bottom;deleted.Margin=new Thickness(8);frame.Children.Add(deleted);
        if(entry.DurationSeconds is double seconds&&seconds>0)
        {
            var duration=Badge(Fmt.CompactDuration(seconds));
            duration.HorizontalAlignment=HorizontalAlignment.Right;duration.VerticalAlignment=VerticalAlignment.Bottom;duration.Margin=new Thickness(8);frame.Children.Add(duration);
        }
        var menu=new ContextMenu();
        menu.SetResourceReference(Control.BackgroundProperty,"Raised");
        menu.SetResourceReference(Control.ForegroundProperty,"Fg1");
        void AddMenu(string label,string icon,string ink,bool enabled,Action action)
        {
            var glyph=new VIcon(icon){Width=15,Height=15};
            glyph.SetResourceReference(VIcon.InkProperty,ink);
            var item=new MenuItem{Header=label,Icon=glyph,IsEnabled=enabled};
            item.SetResourceReference(Control.ForegroundProperty,ink);
            item.Click+=(_,_)=>{if(!busy)action();};menu.Items.Add(item);
        }
        AddMenu("Play","play","Fg1",playButton.IsEnabled,async()=>await PlayAsync(entry));
        AddMenu("Restore","restore","Fg1",entry.CanRestore,async()=>{if(Only(entry.Id))await ExecuteAsync(false,[entry.Id]);});
        AddMenu("Permanently delete","trash","Err",entry.CanPurge,()=>{if(Only(entry.Id))Arm();});
        var more=IconButton("more","Fg1","Deleted clip actions","TrashMore:"+entry.Id.ToString("N"),()=>{});
        more.Click+=(_,_)=>{if(!busy){menu.PlacementTarget=more;menu.Placement=PlacementMode.Bottom;menu.IsOpen=true;}};
        more.HorizontalAlignment=HorizontalAlignment.Right;more.VerticalAlignment=VerticalAlignment.Top;more.Margin=new Thickness(8);frame.Children.Add(more);
        var words=new StackPanel{VerticalAlignment=VerticalAlignment.Top,Background=Brushes.Transparent};
        words.Children.Add(frame);
        var title=Text(entry.Title,"Fg1");title.TextWrapping=TextWrapping.NoWrap;title.TextTrimming=TextTrimming.CharacterEllipsis;
        title.FontWeight=FontWeights.SemiBold;title.FontSize=14;title.ToolTip=entry.Title;title.Margin=new Thickness(2,10,2,0);words.Children.Add(title);
        var facts=new List<string>();
        if(!string.IsNullOrWhiteSpace(entry.Game))facts.Add(entry.Game);
        if(entry.Favorite)facts.Add("Favorite");
        facts.Add(Fmt.Size(entry.RetainedBytes));
        var meta=Text(string.Join(" \u00b7 ",facts),"Fg3");meta.FontSize=12;meta.TextWrapping=TextWrapping.NoWrap;meta.TextTrimming=TextTrimming.CharacterEllipsis;words.Children.Add(meta);
        if(entry.Tags.Length>0){var tags=Text(string.Join(" \u00b7 ",entry.Tags),"Fg2");tags.FontSize=12;tags.TextWrapping=TextWrapping.NoWrap;tags.TextTrimming=TextTrimming.CharacterEllipsis;words.Children.Add(tags);}
        words.Children.Add(Text($"Deleted {entry.TrashedAt.LocalDateTime:g}","Fg2"));
        var retentionLabel=Text("","Fg1");retentionLabel.FontSize=15;retentionLabel.FontWeight=FontWeights.SemiBold;retentionLabel.Margin=new Thickness(0);
        var retentionDetail=Text("","Fg2");retentionDetail.FontSize=11;retentionDetail.Margin=new Thickness(0,3,0,0);
        var retentionContent=new StackPanel();retentionContent.Children.Add(retentionLabel);retentionContent.Children.Add(retentionDetail);
        var retentionCard=new Border{Child=retentionContent,CornerRadius=new CornerRadius(8),Padding=new Thickness(10,8,10,8),
            Margin=new Thickness(0,5,0,5),BorderThickness=new Thickness(1)};
        retentionCard.SetResourceReference(Border.BackgroundProperty,"Sunken");
        AutomationProperties.SetAutomationId(retentionCard,"TrashRetention:"+entry.Id.ToString("N"));
        words.Children.Add(retentionCard);
        if((entry.BlockReason??entry.PurgeBlockReason) is {} blocked)words.Children.Add(Text(blocked,"Warn"));
        var actions=new StackPanel{Orientation=Orientation.Horizontal};
        var restoreOne=IconButton("restore","Fg1","Restore "+entry.Title,"TrashRestore:"+entry.Id.ToString("N"),async()=>{if(Only(entry.Id))await ExecuteAsync(false,[entry.Id]);});
        restoreOne.IsEnabled=entry.CanRestore;
        var deleteOne=IconButton("trash","Err","Permanently delete "+entry.Title,"TrashDelete:"+entry.Id.ToString("N"),()=>{if(Only(entry.Id))Arm();});
        deleteOne.IsEnabled=entry.CanPurge;
        actions.Children.Add(restoreOne);actions.Children.Add(deleteOne);words.Children.Add(actions);
        var row=new Row(entry,image,placeholder,retentionCard,retentionLabel,retentionDetail);
        PaintRetention(row,DateTimeOffset.UtcNow);
        var card=new Border{Child=words,Tag=row,ContextMenu=menu,AllowDrop=false,Width=250,Margin=new Thickness(0,0,8,8)};
        card.ContextMenuOpening+=(_,e)=>{if(busy||detached||previewWork!=null){e.Handled=true;return;}menu.PlacementTarget=card;menu.Placement=PlacementMode.MousePoint;};
        AutomationProperties.SetName(card,$"{entry.Title}, {Expiry(entry)}");
        card.SizeChanged+=(_,_)=>frame.Height=Math.Max(1,card.ActualWidth*9/16);
        return card;
    }
    private void ResizeCards()
    {
        if(list.ActualWidth<=0)return;
        var preferred=Math.Clamp(AppSettings.Current.GalleryThumbnailWidth,180,800);
        double target=preferred switch{220=>190,440=>250,660=>330,_=>preferred};
        var (_,width)=NativeWindow.GalleryDimensions(Math.Max(1,list.ActualWidth-32),16,target,null);
        foreach(var item in list.Items.OfType<FrameworkElement>())item.Width=width;
    }
    // A card action applies to that card alone, replacing any multi-selection.
    private bool Only(Guid id)
    {
        if(busy||detached||previewWork!=null)return false;
        var item=list.Items.Cast<object>().FirstOrDefault(x=>RowOf(x).Entry.Id==id);
        if(item==null)return false;
        list.SelectedItems.Clear();list.SelectedItems.Add(item);return true;
    }
    private void Disarm(){armed=[];confirmation.Visibility=Visibility.Collapsed;}
    private void Arm()
    {
        var entries=Chosen();
        if(busy||detached||previewWork!=null||entries.Length is <1 or >256||entries.Any(x=>!x.Entry.CanPurge))return;
        armed=SelectedIds();var target=entries.Length==1?$"\"{entries[0].Entry.Title}\"":$"{armed.Length} selected retained clips";warning.Text=$"Permanently delete {target}? This cannot be undone. No physical-space saving is promised.";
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
        back.IsEnabled=refresh.IsEnabled=list.IsEnabled=!busy&&previewWork==null;
        search.IsEnabled=games.IsEnabled=dates.IsEnabled=order.IsEnabled=favorite.IsEnabled=!busy;
        select.IsEnabled=!busy&&list.Items.Count is >0 and <=256;
        if(retentionChoice!=null)retentionChoice.IsEnabled=!busy&&previewWork==null;
        cancelOperation.IsEnabled=busy;
        restoreButton.IsEnabled=!busy&&previewWork==null&&valid&&chosen.All(x=>x.Entry.CanRestore);
        purgeButton.IsEnabled=!busy&&previewWork==null&&valid&&chosen.All(x=>x.Entry.CanPurge);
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
        ResizeCards();QueueThumbnails();totals.Text=allEntries.Length==0?"Recently Deleted is empty.":$"{entries.Length:N0} of {allEntries.Length:N0} retained clips / {Size(entries.Sum(e=>e.RetainedBytes))} logical retained size";
        Update();
    }
    private async Task ChangeFiltersAsync()
    {
        if(busy||detached||updatingFilters||lifetime.IsCancellationRequested)return;
        Disarm();busy=true;Update();
        try{await StopThumbnailsAsync();await StopPreviewAsync();ApplyFilters();}
        finally{busy=false;Update();StartThumbnails();}
    }
    private bool thumbnailQueued;
    private void QueueThumbnails()
    {
        if(thumbnailQueued||thumbnail==null||detached||lifetime.IsCancellationRequested)return;
        thumbnailQueued=true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{thumbnailQueued=false;StartThumbnails();}));
    }
    internal static bool ThumbnailInViewport(Rect viewport,Rect card)=>
        !viewport.IsEmpty&&!card.IsEmpty&&viewport.Width>0&&viewport.Height>0&&
        card.Width>0&&card.Height>0&&viewport.IntersectsWith(card);

    private Row? NextThumbnail()
    {
        var viewport=new Rect(0,0,list.ActualWidth,list.ActualHeight);
        foreach(var card in list.Items.OfType<FrameworkElement>())
        {
            var row=RowOf(card);
            if(!row.Entry.CanPlay||row.ThumbnailAttempted)continue;
            // Unshown deterministic fixtures have no physical viewport. A real
            // workspace decodes only the current viewport, not an entire HDD list.
            if(!IsLoaded)return row;
            if(!card.IsLoaded||card.ActualWidth<=0||card.ActualHeight<=0)continue;
            try
            {
                var bounds=card.TransformToVisual(list).TransformBounds(new Rect(card.RenderSize));
                if(ThumbnailInViewport(viewport,bounds))return row;
            }
            catch(InvalidOperationException){} // Detached by layout/scrolling.
        }
        return null;
    }
    private void StartThumbnails()
    {
        if(thumbnail==null||lifetime.IsCancellationRequested||list.Items.Count==0||previewWork!=null||
            thumbnailWork!=null||detached||busy||(IsLoaded&&!IsVisible)||NextThumbnail()==null)return;
        var work=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        thumbnailWork=work;thumbnailTask=LoadThumbnailsAsync(work);
    }
    private async Task LoadThumbnailsAsync(CancellationTokenSource work)
    {
        try
        {
            // Re-read viewport after each decode; rapid scrolling does not queue
            // a second reader or force decoding the formerly visible rows.
            while(!work.IsCancellationRequested&&NextThumbnail() is {} row)
            {
                try
                {
                    var image=await thumbnail!(row.Entry.Id,work.Token);
                    work.Token.ThrowIfCancellationRequested();
                    row.ThumbnailAttempted=true;
                    if(image==null)continue;
                    row.Thumbnail.Source=image;row.Placeholder.Visibility=Visibility.Collapsed;
                }
                catch(OperationCanceledException){return;}
                // Failed previews can be retried by explicit refresh, never in a tight loop.
                catch(Exception ex)
                {
                    row.ThumbnailAttempted=true;
                    Log.Failure(DiagnosticCategory.Library,"Recently Deleted preview unavailable",ex);
                }
            }
        }
        finally{if(ReferenceEquals(thumbnailWork,work))thumbnailWork=null;work.Dispose();}
    }
    private async Task StopThumbnailsAsync(){thumbnailWork?.Cancel();await thumbnailTask;}
    private async Task PlayAsync(NativeTrashJournal.Entry entry)
    {
        if(play==null||busy||detached||!entry.CanPlay||lifetime.IsCancellationRequested||!allEntries.Any(x=>x.Id==entry.Id&&x.CanPlay))return;
        Disarm();busy=true;Update();
        try
        {
            await StopThumbnailsAsync();await StopPreviewAsync();
            if(lifetime.IsCancellationRequested||detached||(IsLoaded&&!IsVisible))return;
            var work=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            var controls=new MpvRetainedControls();
            previewWork=work;library.Visibility=Visibility.Collapsed;preview.Begin(entry.Title,controls);
            previewTask=RunPreviewAsync(entry.Id,work,controls);
        }
        finally{busy=false;Update();}
    }
    private async Task RunPreviewAsync(Guid id,CancellationTokenSource work,MpvRetainedControls controls)
    {
        try
        {
            var token=work.Token;
            await play!(id,frame=>
                Dispatcher.InvokeAsync(()=>{if(ReferenceEquals(previewWork,work)&&!token.IsCancellationRequested)preview.Frame(frame);},
                    DispatcherPriority.Background,token).Task.GetAwaiter().GetResult(),token,controls);
        }
        catch(OperationCanceledException){}
        catch(Exception ex)
        {
            Log.Failure(DiagnosticCategory.Library,"Recently Deleted playback failed",ex);
            if(ReferenceEquals(previewWork,work))
            {
                feedback.Text=(ex is ExportException?ex.Message:"This retained clip could not be played.")+" Refresh to verify retained clips.";
                allEntries=[];list.Items.Clear();totals.Text="Inventory not verified.";Update();
            }
        }
        finally
        {
            if(ReferenceEquals(previewWork,work))
            {
                previewWork=null;preview.End();library.Visibility=Visibility.Visible;Update();
                if(!busy&&!detached)StartThumbnails();
            }
            work.Dispose();
        }
    }
    private async Task StopPreviewAsync()
    {
        var prior=previewTask;
        previewWork?.Cancel();
        await prior;
        if(ReferenceEquals(prior,previewTask)){preview.End();library.Visibility=Visibility.Visible;}
    }
    // The window must drain both readers before disposing its session or leaving
    // this workspace. Mark detached first to prevent an in-flight open from starting.
    internal async Task DrainAsync()
    {
        detached=true;
        await StopThumbnailsAsync();
        await StopPreviewAsync();
    }
    internal Task LoadAsync()=>RunAsync(async ct=>{await ReadAsync(ct);feedback.Text="";});
    private async Task ExecuteAsync(bool permanent,Guid[] ids)
    {
        var chosen=Chosen();
        if(busy||detached||previewWork!=null||ids.Length is <1 or >256||!ids.SequenceEqual(SelectedIds())||chosen.Any(x=>permanent?!x.Entry.CanPurge:!x.Entry.CanRestore))return;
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
        if(busy||detached||lifetime.IsCancellationRequested)return;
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
