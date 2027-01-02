using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Muninn.Mpv;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Muninn.Library;
using Muninn.Media;

namespace Muninn.NativeUi;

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
    // Forgetting drops only the record of an entry whose retained media is verified missing. The media
    // owner decides eligibility and performs the change; this window never deletes or guesses.
    private readonly Func<NativeTrashJournal.Entry,bool>? canForget;
    private readonly Func<Guid[],CancellationToken,Task<NativeLibrarySession.TrashOperation>>? forget;
    private bool CanForgetEntry(NativeTrashJournal.Entry entry)=>forget!=null&&canForget?.Invoke(entry)==true;
    private readonly Func<Guid,CancellationToken,Task<BitmapImage?>>? thumbnail;
    private readonly Func<Guid,Action<BitmapSource>,CancellationToken,MpvRetainedControls,Task>? play;
    private readonly ListBox list=new(){SelectionMode=SelectionMode.Extended,Margin=new Thickness(-NativeFocusRing.Gutter,12-NativeFocusRing.Gutter,-NativeFocusRing.Gutter,-NativeFocusRing.Gutter),BorderThickness=new Thickness(0)};
    private readonly TextBlock totals=Text("Reading retained clips...","Fg2"),detail=Text("","Fg2"),feedback=Text("","Fg1");
    private readonly TextBlock warning=Text("","Err");
    private readonly CheckBox includeFavorites=new(){Margin=new Thickness(0,4,0,4)};
    private readonly Button resetFilters;
    private readonly WrapPanel actions=new();
    private bool filtering, filterAgain;
    private double viewportWidth;
    private readonly StackPanel confirmation=new(){Visibility=Visibility.Collapsed,Margin=new Thickness(0,8,0,0)};
    private readonly Grid library=new(){Margin=new Thickness(20,14,20,16)};
    private readonly NativeSideBar side=new("Filters","TrashSidebar",AppSettings.Current.NativeDenseLayout?228:248); private readonly NativeRetainedPlayer preview;

    private readonly Button back,refresh,select,clearSelection,restoreButton,purgeButton,deleteAllButton,clearStaleButton,confirm,keepFiles,cancelOperation;
    private NativeTrashJournal.Entry[] allEntries=[];
    // One row height and rhythm for every control of the filter strip, so labels, boxes and checkboxes share a centre line.
    private const double ControlHeight=32;
    private readonly TextBox search=new(){Height=ControlHeight,MaxLength=128,VerticalContentAlignment=VerticalAlignment.Center};
    private readonly ListBox games=FilterList();
    private readonly ListBox dates=FilterList();
    private readonly ComboBox order=new(){MinWidth=0,Height=ControlHeight};
    private readonly CheckBox favorite=new(){Content="Favorites only",Height=ControlHeight,VerticalContentAlignment=VerticalAlignment.Center,Margin=new Thickness(6,6,0,0)};
    // Sidebar choices that read like the Clips sidebar rows.
    private static ListBox FilterList()
    {
        var result=new ListBox{Background=Brushes.Transparent,BorderThickness=new Thickness(0),Padding=new Thickness(0)};
        result.SetResourceReference(ItemsControl.ItemContainerStyleProperty,"SidebarListItem");
        ScrollViewer.SetHorizontalScrollBarVisibility(result,ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(result,ScrollBarVisibility.Disabled);
        return result;
    }
    private bool updatingFilters;
    private ComboBox? retentionChoice;
    private bool updatingRetention;
    private Guid[] armed=[];
    private bool armedAll;
    private bool busy,detached,applyingRows;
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
        Func<int>? readRetention=null,Func<int,bool>? changeRetention=null,
        Func<NativeTrashJournal.Entry,bool>? canForget=null,
        Func<Guid[],CancellationToken,Task<NativeLibrarySession.TrashOperation>>? forget=null)
    {
        this.canForget=canForget;this.forget=forget;
        this.inventory=inventory;this.restore=restore;this.purge=purge;this.run=run;this.lifetime=lifetime;
        this.thumbnail=thumbnail;this.play=play;
        AutomationProperties.SetAutomationId(this,"RecentlyDeletedWorkspace");
        var root=library;
        root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        // Everything the user acts on lives in this one header, directly above the cards: there is no footer
        // pinned to the bottom of the window, so a short list never leaves actions and confirmation far from the clips.
        var header=new StackPanel();Grid.SetRow(header,0);root.Children.Add(header);
        var toolbar=new NativeReflowRow { MinLead=310,RowGap=0 };
        var tools=new WrapPanel { HorizontalAlignment=HorizontalAlignment.Right };
        back=Button("Back to Clips","TrashBack",backAction);
        refresh=Button("Refresh","TrashRefresh",async()=>await LoadAsync());
        select=Button(InterfaceText.Get("trash.select.all"),"TrashSelectAll",SelectBatch);
        clearSelection=Button("Clear selection","TrashClearSelection",()=>list.SelectedItems.Clear());
        cancelOperation=Button("Cancel operation","TrashCancelOperation",cancelAction);
        tools.Children.Add(back);tools.Children.Add(refresh);tools.Children.Add(cancelOperation);
        var titleLine=new WrapPanel { VerticalAlignment=VerticalAlignment.Center };
        titleLine.Children.Add(side.Toggle);
        var heading=Text(InterfaceText.Get("trash.title"),"Fg1");
        heading.FontSize=20;heading.FontWeight=FontWeights.SemiBold;heading.VerticalAlignment=VerticalAlignment.Center;
        AutomationProperties.SetHeadingLevel(heading,AutomationHeadingLevel.Level1);
        titleLine.Children.Add(heading);titleLine.Children.Add(totals);
        toolbar.Children.Add(titleLine);toolbar.Children.Add(tools);
        header.Children.Add(toolbar);
        var policy=Text("Clips stay here after retention ends. Permanent deletion skips the Recycle Bin.","Fg2");
        policy.FontSize=12;policy.Margin=new Thickness(0,0,0,6);
        AutomationProperties.SetAutomationId(policy,"TrashRetentionPolicy");
        header.Children.Add(policy);
        var filters=side.Items;
        AutomationProperties.SetAutomationId(search,"TrashSearch");AutomationProperties.SetName(search,"Search retained clips");
        AutomationProperties.SetAutomationId(games,"TrashGameFilter");AutomationProperties.SetName(games,"Filter by game");
        AutomationProperties.SetAutomationId(dates,"TrashDateFilter");AutomationProperties.SetName(dates,"Deleted date");
        AutomationProperties.SetAutomationId(order,"TrashSort");AutomationProperties.SetName(order,InterfaceText.Get("trash.sort"));
        AutomationProperties.SetAutomationId(favorite,"TrashFavorites");
        favorite.SetResourceReference(Control.ForegroundProperty,"Fg1");
        includeFavorites.SetResourceReference(Control.ForegroundProperty,"Fg1");
        games.ItemsSource=new[]{"All games"};games.SelectedIndex=0;
        dates.ItemsSource=new[]{"All dates","Today","Yesterday","Last 7 days","Last 30 days"};dates.SelectedIndex=0;
        order.ItemsSource=new[]{"Newest deleted","Oldest deleted",InterfaceText.Get("trash.largest"),InterfaceText.Get("trash.deadline")};order.SelectedIndex=0;
        search.SetResourceReference(StyleProperty,"SearchTextBox");
        var searchBox=new Grid();
        var hint=Text(InterfaceText.Get("trash.search"),"Fg3");
        hint.VerticalAlignment=VerticalAlignment.Center;hint.Margin=new Thickness(10,0,12,0);hint.IsHitTestVisible=false;
        search.ToolTip=hint.Text;
        search.TextChanged+=(_,_)=>hint.Visibility=search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        searchBox.Children.Add(search);searchBox.Children.Add(hint);
        filters.Children.Add(searchBox);filters.Children.Add(favorite);
        filters.Children.Add(NativeSideBar.Section("Deleted"));filters.Children.Add(dates);
        filters.Children.Add(NativeSideBar.Section("Games"));filters.Children.Add(games);
        filters.Children.Add(NativeSideBar.Section(InterfaceText.Get("trash.sort")));filters.Children.Add(order);
        resetFilters=Button(InterfaceText.Get("trash.reset"),"TrashResetFilters",async()=>
        {
            if (busy && !filtering) return;
            updatingFilters=true;
            try { search.Clear();games.SelectedIndex=dates.SelectedIndex=order.SelectedIndex=0;favorite.IsChecked=false; }
            finally { updatingFilters=false; }
            search.Focus();
            await ChangeFiltersAsync();
        });
        resetFilters.Margin=new Thickness(0,8,0,0);filters.Children.Add(resetFilters);
        if(readRetention!=null&&changeRetention!=null)
        {
            var keep=filters;
            keep.Children.Add(NativeSideBar.Section("Keep deleted clips"));
            retentionChoice=new ComboBox{MinWidth=0,Height=ControlHeight,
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
            keep.Children.Add(retentionChoice);
        }
        search.TextChanged+=async(_,_)=>await ChangeFiltersAsync();
        games.SelectionChanged+=async(_,_)=>await ChangeFiltersAsync();
        dates.SelectionChanged+=async(_,_)=>await ChangeFiltersAsync();
        games.SelectionChanged+=(_,_)=>{if(!updatingFilters&&games.IsKeyboardFocusWithin)side.Close();};
        dates.SelectionChanged+=(_,_)=>{if(dates.IsKeyboardFocusWithin)side.Close();};
        order.SelectionChanged+=async(_,_)=>await ChangeFiltersAsync();
        favorite.Checked+=async(_,_)=>await ChangeFiltersAsync();
        favorite.Unchecked+=async(_,_)=>await ChangeFiltersAsync();
        totals.ToolTip=InterfaceText.Get("trash.intro.help");
        AutomationProperties.SetHelpText(totals,InterfaceText.Get("trash.intro.help"));
        totals.Margin=new Thickness(10,0,0,0);totals.VerticalAlignment=VerticalAlignment.Center;
        totals.FontSize=12;AutomationProperties.SetAutomationId(totals,"TrashTotals");
        AutomationProperties.SetLiveSetting(totals,AutomationLiveSetting.Polite);
        // Selection summary, bulk actions and the one batch confirmation: one grouped bar.
        var bar=new Border{Margin=new Thickness(0,4,0,0)};
        AutomationProperties.SetAutomationId(bar,"TrashActionBar");
        var barStack=new StackPanel();bar.Child=barStack;
        detail.Margin=new Thickness(0,0,0,4);detail.TextTrimming=TextTrimming.CharacterEllipsis;detail.TextWrapping=TextWrapping.NoWrap;
        AutomationProperties.SetAutomationId(detail,"TrashDetails");
        barStack.Children.Add(detail);
        var buttons=actions;barStack.Children.Add(buttons);
        restoreButton=Button("Restore selected","TrashRestoreSelected",async()=>await ExecuteAsync(false,SelectedIds()),"PrimaryButton");
        purgeButton=Button("Delete selected","TrashDeletePermanent",()=>Arm(false));
        purgeButton.SetResourceReference(ForegroundProperty,"Err");
        purgeButton.ToolTip="Permanently delete the selected clips after one confirmation. This cannot be undone.";
        deleteAllButton=Button(InterfaceText.Get("trash.review"),"TrashDeleteAll",()=>Arm(true),"StandardButton");
        deleteAllButton.SetResourceReference(ForegroundProperty,"Err");
        clearStaleButton=Button("Clear stale entries","TrashClearStale",async()=>await ForgetAsync(StaleIds()));
        buttons.Children.Add(select);buttons.Children.Add(clearSelection);buttons.Children.Add(restoreButton);
        buttons.Children.Add(purgeButton);buttons.Children.Add(deleteAllButton);buttons.Children.Add(clearStaleButton);
        AutomationProperties.SetAutomationId(warning,"TrashWarning");
        AutomationProperties.SetLiveSetting(warning,AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(includeFavorites,"TrashIncludeFavorites");
        includeFavorites.Checked+=(_,_)=>RefreshConfirmation();
        includeFavorites.Unchecked+=(_,_)=>RefreshConfirmation();
        confirmation.Children.Add(warning);confirmation.Children.Add(includeFavorites);
        var confirms=new WrapPanel();confirmation.Children.Add(confirms);
        confirm=Button("Delete permanently","TrashConfirmPermanent",async()=>await ConfirmAsync(),"StandardButton");
        confirm.SetResourceReference(ForegroundProperty,"Err");
        keepFiles=Button("Keep files","TrashKeepFiles",Disarm,"StandardButton");
        confirms.Children.Add(keepFiles);confirms.Children.Add(confirm);
        barStack.Children.Add(confirmation);
        AutomationProperties.SetAutomationId(feedback,"TrashFeedback");
        AutomationProperties.SetLiveSetting(feedback,AutomationLiveSetting.Polite);
        feedback.Margin=new Thickness(0);
        var feedbackStyle=new Style(typeof(TextBlock));
        var empty=new Trigger{Property=TextBlock.TextProperty,Value=""};
        empty.Setters.Add(new Setter(VisibilityProperty,Visibility.Collapsed));
        feedbackStyle.Triggers.Add(empty);feedback.Style=feedbackStyle;barStack.Children.Add(feedback);
        header.Children.Add(bar);
        preview=new NativeRetainedPlayer(async()=>await StopPreviewAsync());
        list.Background=Brushes.Transparent;list.SetResourceReference(Control.ForegroundProperty,"Fg1");
        AutomationProperties.SetAutomationId(list,"TrashEntries");AutomationProperties.SetName(list,"Retained clips");
        // Cards wrap to the available width and scroll vertically.
        // A gutter inside the scrolled content keeps the focus ring of cards at the viewport edge from being clipped;
        // the equal negative margin on the list leaves cards exactly where they were.
        var wrap=new FrameworkElementFactory(typeof(WrapPanel));wrap.SetValue(MarginProperty,new Thickness(NativeFocusRing.Gutter));
        list.ItemsPanel=new ItemsPanelTemplate(wrap);
        var container=new Style(typeof(ListBoxItem));
        container.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(0)));
        container.Setters.Add(new Setter(Control.BorderThicknessProperty,new Thickness(1)));
        list.ItemContainerStyle=container;
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        list.SelectionChanged+=(_,_)=>{if(!applyingRows){Disarm();Update();}};Grid.SetRow(list,1);root.Children.Add(list);
        list.SizeChanged+=(_,_)=>{ResizeCards();QueueThumbnails();};
        list.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((_,e)=>
        {
            if(e.ViewportWidthChange!=0){viewportWidth=e.ViewportWidth;ResizeCards();}
            QueueThumbnails();
        }));
        var page=new DockPanel();DockPanel.SetDock(side,Dock.Left);page.Children.Add(side);page.Children.Add(root);
        var shell=new Grid();shell.Children.Add(page);shell.Children.Add(preview);Content=shell;
        SizeChanged+=(_,e)=>side.Fit(e.NewSize.Width);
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
    private static string Size(long bytes)=>bytes<1024?InterfaceText.Format("trash.bytes",bytes):Fmt.Size(bytes);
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
        return new Border{Background=new SolidColorBrush(Color.FromArgb(199,10,10,12)), // theme-exempt: scrim and glyph drawn over a clip thumbnail, dark in every theme
            CornerRadius=new CornerRadius(6),Padding=new Thickness(6,2,6,2),IsHitTestVisible=false,
            Child=new TextBlock{Text=text,Foreground=Brushes.White,FontSize=11,FontWeight=FontWeights.SemiBold}}; // theme-exempt: scrim and glyph drawn over a clip thumbnail, dark in every theme
    }
    private FrameworkElement Card(NativeTrashJournal.Entry entry,bool reserveTags,bool reserveReason)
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
        playGlyph.SetValue(VIcon.InkProperty,Brushes.White); // theme-exempt: scrim and glyph drawn over a clip thumbnail, dark in every theme
        var affordance=new Border{Width=44,Height=44,CornerRadius=new CornerRadius(22),
            Background=new SolidColorBrush(Color.FromArgb(200,12,12,16)),Child=playGlyph, // theme-exempt: scrim and glyph drawn over a clip thumbnail, dark in every theme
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
        bool stale=IsStale(entry);
        if(stale)AddMenu("Clear stale entry","x","Fg1",CanForgetEntry(entry),async()=>await ForgetAsync([entry.Id]));
        else AddMenu("Permanently delete","trash","Err",entry.CanPurge,async()=>await PurgeAsync([entry.Id],false));
        var more=IconButton("more","Fg1","Deleted clip actions","TrashMore:"+entry.Id.ToString("N"),()=>{});
        more.Click+=(_,_)=>{if(!busy){menu.PlacementTarget=more;menu.Placement=PlacementMode.Bottom;menu.IsOpen=true;}};
        more.HorizontalAlignment=HorizontalAlignment.Right;more.VerticalAlignment=VerticalAlignment.Top;more.Margin=new Thickness(8);frame.Children.Add(more);
        var words=new StackPanel{VerticalAlignment=VerticalAlignment.Top,Background=Brushes.Transparent};
        words.Children.Add(frame);
        var title=Text(entry.Title,"Fg1");title.TextWrapping=TextWrapping.NoWrap;title.TextTrimming=TextTrimming.CharacterEllipsis;
        title.FontWeight=FontWeights.SemiBold;title.FontSize=13;title.ToolTip=entry.Title;title.Margin=new Thickness(0,10,0,0);words.Children.Add(title);
        var facts=new List<string>();
        if(!string.IsNullOrWhiteSpace(entry.Game))facts.Add(entry.Game);
        if(entry.Favorite)facts.Add("Favorite");
        facts.Add(Size(entry.RetainedBytes));
        facts.Add($"Deleted {entry.TrashedAt.LocalDateTime:g}");
        var meta=Text(string.Join(" \u00b7 ",facts),"Fg3");meta.FontSize=12;meta.TextWrapping=TextWrapping.NoWrap;meta.TextTrimming=TextTrimming.CharacterEllipsis;meta.Margin=new Thickness(0,1,0,0);meta.ToolTip=meta.Text;words.Children.Add(meta);
        if(reserveTags)
        {
            var tags=Text(entry.Tags.Length>0?string.Join(" \u00b7 ",entry.Tags):" ","Fg2");tags.FontSize=12;tags.TextWrapping=TextWrapping.NoWrap;tags.TextTrimming=TextTrimming.CharacterEllipsis;
            tags.Margin=new Thickness(0);tags.ToolTip=tags.Text;
            if(entry.Tags.Length==0)tags.Visibility=Visibility.Hidden;
            words.Children.Add(tags);
        }
        var folder=Text(System.IO.Path.GetDirectoryName(entry.Original)??entry.Original,"Fg2");
        folder.TextWrapping=TextWrapping.NoWrap;folder.TextTrimming=TextTrimming.CharacterEllipsis;
        folder.Margin=new Thickness(0);folder.FontSize=12;folder.ToolTip=entry.Original;
        AutomationProperties.SetAutomationId(folder,"TrashFolder:"+entry.Id.ToString("N"));
        words.Children.Add(folder);
        var retentionLabel=Text("","Fg1");retentionLabel.FontSize=12;retentionLabel.FontWeight=FontWeights.SemiBold;retentionLabel.Margin=new Thickness(0);
        retentionLabel.TextWrapping=TextWrapping.NoWrap;retentionLabel.TextTrimming=TextTrimming.CharacterEllipsis;
        var retentionDetail=Text("","Fg2");retentionDetail.FontSize=12;retentionDetail.Margin=new Thickness(8,0,0,0);
        retentionDetail.TextWrapping=TextWrapping.NoWrap;retentionDetail.TextTrimming=TextTrimming.CharacterEllipsis;
        var retentionContent=new DockPanel();retentionContent.Children.Add(retentionLabel);retentionContent.Children.Add(retentionDetail);
        var retentionCard=new Border{Child=retentionContent,Padding=new Thickness(0,4,0,0),
            Margin=new Thickness(0,5,0,6),BorderThickness=new Thickness(0,1,0,0)};
        AutomationProperties.SetAutomationId(retentionCard,"TrashRetention:"+entry.Id.ToString("N"));
        words.Children.Add(retentionCard);
        // Every card reserves the same rows (tags, reason, actions), so titles, retention boxes and action rows
        // line up across a wrapped row of cards whether a clip is healthy, blocked or missing.
        if(reserveReason)
        {
            string? reason=entry.BlockReason??entry.PurgeBlockReason;
            var blocked=Text(reason??" ","Warn");blocked.FontSize=11;blocked.Height=32;blocked.Margin=new Thickness(0,0,0,4);
            blocked.TextTrimming=TextTrimming.CharacterEllipsis;blocked.Visibility=reason==null?Visibility.Hidden:Visibility.Visible;
            if(reason!=null)blocked.ToolTip=reason;
            words.Children.Add(blocked);
        }
        words.Children.Add(CardActions(entry,stale));
        var row=new Row(entry,image,placeholder,retentionCard,retentionLabel,retentionDetail);
        PaintRetention(row,DateTimeOffset.UtcNow);
        var card=new Border
        {
            Child=words,Tag=row,ContextMenu=menu,AllowDrop=false,Width=340,
            Margin=new Thickness(6),Padding=new Thickness(12),CornerRadius=new CornerRadius(14),BorderThickness=new Thickness(1)
        };
        card.SetResourceReference(Border.BackgroundProperty,"Panel");
        card.SetResourceReference(Border.BorderBrushProperty,"Line");
        card.ContextMenuOpening+=(_,e)=>{if(busy||detached||previewWork!=null){e.Handled=true;return;}menu.PlacementTarget=card;menu.Placement=PlacementMode.MousePoint;};
        AutomationProperties.SetName(card,$"{entry.Title}, {Expiry(entry)}");
        words.SizeChanged+=(_,_)=>frame.Height=Math.Max(1,words.ActualWidth*9/16);
        return card;
    }
    // A clip whose retained media is gone cannot be restored, played or deleted: there is no file left to remove.
    // The only honest action is dropping the record, which is a separate, clearly named command.
    internal static bool IsStale(NativeTrashJournal.Entry e)=>!e.CanRestore&&!e.CanPurge&&!e.CanPlay&&e.RetainedBytes==0;
    private Guid[] StaleIds()=>VisibleRows().Select(x=>x.Entry).Where(e=>IsStale(e)&&CanForgetEntry(e)).Select(e=>e.Id).ToArray();
    private Row[] VisibleRows()=>list.Items.OfType<FrameworkElement>().Select(RowOf).ToArray();
    private bool FiltersActive=>!string.IsNullOrWhiteSpace(search.Text)||games.SelectedIndex>0||dates.SelectedIndex>0||favorite.IsChecked==true;

    // Restore on the left, the red permanent delete on the right with real distance between them. Wide cards put
    // them side by side; narrow ones stack them. Delete acts on exactly this card's retained identity in one click.
    private FrameworkElement CardActions(NativeTrashJournal.Entry entry,bool stale)
    {
        string key=entry.Id.ToString("N");
        var grid=new Grid{Margin=new Thickness(0,2,0,0)};
        grid.ColumnDefinitions.Add(new ColumnDefinition());grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        Button ActionButton(string icon,string ink,string label,string id,string name,string tip,bool enabled,Action action)
        {
            var glyph=new VIcon(icon){Width=15,Height=15};glyph.SetResourceReference(VIcon.InkProperty,ink);
            var text=new TextBlock{Text=label,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(7,0,0,0),VerticalAlignment=VerticalAlignment.Center};
            text.SetResourceReference(TextBlock.ForegroundProperty,ink);
            var content=new DockPanel{HorizontalAlignment=HorizontalAlignment.Center};content.Children.Add(glyph);content.Children.Add(text);
            var button=Button("",id,action,icon=="restore"?"StandardButton":"GhostButton");button.Content=content;button.Margin=new Thickness(0);button.HorizontalAlignment=HorizontalAlignment.Stretch;
            button.ToolTip=tip;button.IsEnabled=enabled;ToolTipService.SetShowOnDisabled(button,true);
            AutomationProperties.SetName(button,name);AutomationProperties.SetHelpText(button,tip);return button;
        }
        if(stale)
        {
            string tip=CanForgetEntry(entry)?UiText.Get("trash.stale.tip.available"):canForget!=null?(entry.PurgeBlockReason??entry.BlockReason??UiText.Get("trash.stale.tip.unavailable")):UiText.Get("trash.stale.tip.unavailable");
            var clear=ActionButton("x","Fg1","Clear stale entry","TrashClearStale:"+key,"Clear stale entry "+entry.Title,tip,CanForgetEntry(entry),async()=>await ForgetAsync([entry.Id]));
            Grid.SetColumnSpan(clear,2);grid.Children.Add(clear);
            grid.SizeChanged+=(_,_)=>grid.MinHeight=grid.ActualWidth>=300?ControlHeight:ControlHeight*2+8;return grid;
        }
        var restoreOne=ActionButton("restore","Fg1","Restore","TrashRestore:"+key,"Restore "+entry.Title,entry.CanRestore?"Restore this clip to its original location.":entry.BlockReason??"Restore is blocked. Refresh to check again.",entry.CanRestore,
            async()=>{if(Only(entry.Id))await ExecuteAsync(false,[entry.Id]);});
        string warn=entry.CanPurge?UiText.Format("trash.delete.warning",entry.Title):entry.PurgeBlockReason??"Permanent deletion is blocked. Refresh to check again.";
        var deleteOne=ActionButton("trash","Err","Delete permanently","TrashDelete:"+key,"Permanently delete "+entry.Title,warn,entry.CanPurge,async()=>await PurgeAsync([entry.Id],false));
        void Arrange(double width)
        {
            bool wide=width>=300;grid.MinHeight=wide?ControlHeight:ControlHeight*2+8;
            Grid.SetRow(restoreOne,0);Grid.SetColumn(restoreOne,0);Grid.SetColumnSpan(restoreOne,wide?1:2);restoreOne.Margin=new Thickness(0,0,wide?8:0,0);
            Grid.SetRow(deleteOne,wide?0:1);Grid.SetColumn(deleteOne,wide?1:0);Grid.SetColumnSpan(deleteOne,wide?1:2);deleteOne.Margin=new Thickness(wide?8:0,wide?0:8,0,0);
        }
        Arrange(0);
        grid.SizeChanged+=(_,_)=>Arrange(grid.ActualWidth);
        grid.Children.Add(restoreOne);grid.Children.Add(deleteOne);return grid;
    }
    internal static double DeletedCardWidth(double viewport,int preference)
    {
        // Reserve both focus gutters and each item's margin and border. Fill the row at the selected density.
        const double gap=14;
        double inner=Math.Max(1,viewport-2*NativeFocusRing.Gutter);
        double target=preference switch {220=>220,440=>340,660=>560,_=>Math.Clamp(preference,180,800)};
        int columns=Math.Max(1,(int)(inner/(target+gap)));
        return Math.Max(1,Math.Floor(inner/columns-gap));
    }
    private void ResizeCards()
    {
        if(list.ActualWidth<=0)return;
        double width=DeletedCardWidth(viewportWidth>0?viewportWidth:list.ActualWidth,AppSettings.Current.GalleryThumbnailWidth);
        foreach(var item in list.Items.OfType<FrameworkElement>())if(item.Width!=width)item.Width=width;
    }
    // A card action applies to that card alone, replacing any multi-selection.
    private bool Only(Guid id)
    {
        if(busy||detached||previewWork!=null)return false;
        var item=list.Items.Cast<object>().FirstOrDefault(x=>RowOf(x).Entry.Id==id);
        if(item==null)return false;
        list.SelectedItems.Clear();list.SelectedItems.Add(item);return true;
    }
    private void SelectBatch()
    {
        if(busy||detached||previewWork!=null)return;
        Disarm();
        if(list.Items.Count<=256){list.SelectAll();return;}
        applyingRows=true;
        try
        {
            list.SelectedItems.Clear();
            foreach(var card in list.Items.Cast<object>().Take(256))list.SelectedItems.Add(card);
        }
        finally{applyingRows=false;Update();}
    }
    private void Disarm()
    {
        armed=[];armedAll=false;confirmation.Visibility=Visibility.Collapsed;
        actions.Visibility=Visibility.Visible;
    }
    // Batch permanent deletion: one visible confirmation that states the count, the scope and the size.
    private void Arm(bool all)
    {
        if(busy||detached||previewWork!=null)return;
        var rows=all?VisibleRows():Chosen();
        var eligible=rows.Where(x=>x.Entry.CanPurge).ToArray();
        // "Selected" never silently shrinks to a subset: every selected clip must be eligible. "All" skips blocked ones, and says so.
        if(eligible.Length==0||(!all&&(rows.Length is <1 or >256||eligible.Length!=rows.Length)))return;
        Disarm();
        armedAll=all;
        int protectedCount=all?eligible.Count(row=>row.Entry.Favorite):0;
        includeFavorites.Visibility=protectedCount>0?Visibility.Visible:Visibility.Collapsed;
        includeFavorites.Content=InterfaceText.Format("trash.include",protectedCount);
        includeFavorites.IsChecked=false;
        actions.Visibility=Visibility.Collapsed;
        confirmation.Visibility=Visibility.Visible;
        RefreshConfirmation();
        keepFiles.Focus();
    }
    private void RefreshConfirmation()
    {
        if(confirmation.Visibility!=Visibility.Visible)return;
        bool all=armedAll;
        var rows=all?VisibleRows():Chosen();
        var eligible=rows.Where(x=>x.Entry.CanPurge&&(!all||!x.Entry.Favorite||includeFavorites.IsChecked==true)).ToArray();
        armed=eligible.Select(x=>x.Entry.Id).ToArray();
        confirm.IsEnabled=armed.Length>0;
        confirm.Content=UiText.Plural("trash.confirm.button",eligible.Length);
        if(armed.Length==0){warning.Text=InterfaceText.Get("trash.protected");return;}
        long bytes=eligible.Sum(x=>x.Entry.RetainedBytes);
        string scope=!all?UiText.Get("trash.scope.selected"):FiltersActive?UiText.Format("trash.scope.filtered",rows.Length.ToString("N0"),allEntries.Length.ToString("N0")):UiText.Get("trash.scope.all");
        int blocked=rows.Count(x=>!x.Entry.CanPurge);
        string skipped=blocked>0?UiText.Plural("trash.skipped",blocked):"";
        string target=eligible.Length==1?UiText.Format("trash.target.title",eligible[0].Entry.Title):UiText.Plural("trash.target.clips",eligible.Length);
        warning.Text=UiText.Format("trash.confirm.batch",target,scope,Size(bytes),skipped);
    }
    private async Task ConfirmAsync()
    {
        var ids=armed;bool all=armedAll;
        // A selection that changed after arming invalidates the confirmation; the "all" scope was frozen when armed.
        if(busy||ids.Length==0||(!all&&!ids.SequenceEqual(SelectedIds()))){Disarm();return;}
        Disarm();await PurgeAsync(ids,reselectFailed:true);
    }
    private void Update()
    {
        var chosen=Chosen();bool valid=chosen.Length is >=1 and <=256;
        var shown=VisibleRows();int eligibleShown=shown.Count(x=>x.Entry.CanPurge);
        back.IsEnabled=!detached;
        refresh.IsEnabled=!busy&&previewWork==null;
        list.IsEnabled=!detached&&previewWork==null;
        search.IsEnabled=games.IsEnabled=dates.IsEnabled=order.IsEnabled=favorite.IsEnabled=resetFilters.IsEnabled=!busy||filtering;
        resetFilters.Visibility=FiltersActive||order.SelectedIndex>0?Visibility.Visible:Visibility.Collapsed;
        select.Content=InterfaceText.Get(list.Items.Count>256?"trash.select.first":"trash.select.all");
        select.IsEnabled=!busy&&previewWork==null&&list.Items.Count>0;
        clearSelection.IsEnabled=!busy&&chosen.Length>0;
        if(retentionChoice!=null)retentionChoice.IsEnabled=!busy&&previewWork==null;
        cancelOperation.IsEnabled=busy&&!filtering;
        cancelOperation.Visibility=cancelOperation.IsEnabled?Visibility.Visible:Visibility.Collapsed;
        clearSelection.Visibility=restoreButton.Visibility=purgeButton.Visibility=chosen.Length>0?Visibility.Visible:Visibility.Collapsed;
        select.Visibility=shown.Length==0?Visibility.Collapsed:Visibility.Visible;
        restoreButton.IsEnabled=!busy&&previewWork==null&&valid&&chosen.All(x=>x.Entry.CanRestore);
        restoreButton.ToolTip=chosen.FirstOrDefault(x=>!x.Entry.CanRestore)?.Entry.BlockReason;
        ToolTipService.SetShowOnDisabled(restoreButton,true);
        purgeButton.Content=chosen.Length>0?$"Delete selected ({chosen.Length:N0})":"Delete selected";
        purgeButton.IsEnabled=!busy&&previewWork==null&&valid&&chosen.All(x=>x.Entry.CanPurge);
        deleteAllButton.Content=InterfaceText.Get(FiltersActive?"trash.review.shown":"trash.review");
        deleteAllButton.Visibility=eligibleShown>0?Visibility.Visible:Visibility.Collapsed;
        deleteAllButton.ToolTip=InterfaceText.Get("trash.review.help");
        deleteAllButton.IsEnabled=!busy&&previewWork==null&&eligibleShown>0;
        int stale=shown.Count(x=>IsStale(x.Entry));
        clearStaleButton.Visibility=stale>0?Visibility.Visible:Visibility.Collapsed;
        int clearable=StaleIds().Length;
        clearStaleButton.Content=(FiltersActive?"Clear stale entries shown":"Clear stale entries")+$" ({clearable:N0})";
        clearStaleButton.IsEnabled=!busy&&previewWork==null&&clearable>0;
        clearStaleButton.ToolTip=clearable==0?"No shown stale records can safely be cleared. Check the reason on each card."
            :"Clear the eligible stale records shown. No media files are deleted.";
        ToolTipService.SetShowOnDisabled(clearStaleButton,true);
        detail.Visibility=chosen.Length==0?Visibility.Collapsed:Visibility.Visible;
        detail.Text=chosen.Length switch
        {
            0=>"",
            1=>InterfaceText.Format("trash.selection.single",chosen[0].Entry.Title,
                chosen[0].Entry.BlockReason??chosen[0].Entry.PurgeBlockReason??Expiry(chosen[0].Entry)),
            >256=>InterfaceText.Get("trash.limit"),
            _ when chosen.Any(x=>!x.Entry.CanRestore)=>InterfaceText.Format("trash.selection.blocked",
                chosen.Length,chosen.Count(x=>!x.Entry.CanRestore)),
            _=>InterfaceText.Format("trash.selection",chosen.Length,Size(chosen.Sum(r=>r.Entry.RetainedBytes)),
                chosen.Count(r=>r.Entry.CanRestore),chosen.Count(r=>r.Entry.CanPurge))
        };
        detail.ToolTip=chosen.Length==1?detail.Text+Environment.NewLine+chosen[0].Entry.Original:detail.Text;
    }
    private async Task ReadAsync(CancellationToken ct)
    {
        var observed=await inventory(ct);
        if (detached) return;
        ct.ThrowIfCancellationRequested();
        allEntries=observed;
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
        await ApplyFiltersAsync(ct);
    }
    private async Task ApplyFiltersAsync(CancellationToken ct)
    {
        var selected=SelectedIds().ToHashSet();
        var snapshot=allEntries;
        string query=search.Text, day=dates.SelectedItem as string??"All dates";
        string? game=games.SelectedIndex>0?games.SelectedItem as string:null;
        var sort=(TrashOrder)order.SelectedIndex;
        bool favorites=favorite.IsChecked==true;
        var today=DateTime.Today;
        NativeTrashJournal.Entry[] Filter()=>BetaLibraryPresentation.FilterTrash(snapshot,query,game,day,sort,favorites,today);
        var entries=snapshot.Length<=64?Filter():await Task.Run(Filter,ct);
        if(detached||filterAgain)return;
        ct.ThrowIfCancellationRequested();
        applyingRows=true;
        try
        {
            list.Items.Clear();
            bool reserveTags=entries.Any(x=>x.Tags.Length>0);
            bool reserveReason=entries.Any(x=>x.BlockReason!=null||x.PurgeBlockReason!=null);
            for(int i=0;i<entries.Length;i++)
            {
                if(i>0&&i%16==0)
                {
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    if(detached||filterAgain)return;
                    ct.ThrowIfCancellationRequested();
                }
                var entry=entries[i];
                var card=Card(entry,reserveTags,reserveReason);list.Items.Add(card);
                if(selected.Contains(entry.Id))list.SelectedItems.Add(card);
            }
        }
        finally { applyingRows=false; }
        ResizeCards();QueueThumbnails();
        totals.Text=allEntries.Length==0?InterfaceText.Get("trash.empty"):entries.Length==0?InterfaceText.Get("trash.nomatch"):
            InterfaceText.Format("trash.totals",entries.Length,allEntries.Length,Size(entries.Sum(e=>e.RetainedBytes)));
        Update();
    }
    private async Task ChangeFiltersAsync()
    {
        if(detached||updatingFilters||lifetime.IsCancellationRequested)return;
        if(filtering){filterAgain=true;return;}
        if(busy)return;
        Disarm();filtering=busy=true;Update();
        try
        {
            await StopThumbnailsAsync();await StopPreviewAsync();
            do
            {
                filterAgain=false;
                if(!detached)await ApplyFiltersAsync(lifetime);
            }while(filterAgain&&!detached);
        }
        catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}
        finally{filterAgain=filtering=busy=false;if(!detached){Update();StartThumbnails();}}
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
    internal Task LoadAsync()=>RunAsync(async ct=>{await ReadAsync(ct);if(!detached)feedback.Text="";}, mutation:false);
    private async Task ExecuteAsync(bool permanent,Guid[] ids)
    {
        if(permanent){await PurgeAsync(ids,true);return;}
        var chosen=Chosen();
        if(busy||detached||previewWork!=null||ids.Length is <1 or >256||!ids.SequenceEqual(SelectedIds())||chosen.Any(x=>!x.Entry.CanRestore))return;
        await RunAsync(async ct=>
        {
            var result=await restore(ids,ct);
            feedback.Text=$"{result.Completed} restored. "+
                (result.Cancelled?"Cancelled; completed changes are retained. ":"")+
                (result.Errors.Length>0?$"{result.Errors.Length} blocked: "+string.Join(" / ",result.Errors.Distinct().Take(3)):"");
            // Partial progress is durable. Read with the window lifetime rather
            // than the now-cancelled operation token to show the actual inventory.
            if(detached) return;
            await ReadAsync(ct);
            if(detached) return;
        });
    }
    // Permanent deletion of exact retained identities, with the confirmation already given by the caller:
    // the per-card red button is the explicit act, a batch has had its one visible confirmation. Only entries
    // the journal currently reports as eligible are sent, in service-sized chunks; the journal re-verifies each one.
    private async Task PurgeAsync(Guid[] ids,bool reselectFailed)
    {
        if(busy||detached||previewWork!=null||ids.Length==0)return;
        var requested=ids.ToHashSet();
        var eligible=allEntries.Where(e=>e.CanPurge&&requested.Contains(e.Id)).Select(e=>e.Id).ToArray();
        if(eligible.Length==0)return;
        await RunAsync(async ct=>
        {
            int done=0;var errors=new List<string>();bool cancelled=false;
            foreach(var chunk in eligible.Chunk(256))
            {
                var result=await purge(chunk,true,ct);
                done+=result.Completed;errors.AddRange(result.Errors);cancelled|=result.Cancelled;
                if(result.Cancelled)break;
            }
            if(detached) return;
            await ReadAsync(ct);
            if(detached) return;
            // Whatever is still retained after the attempt failed or never ran: keep it selected so it can be retried.
            var remaining=allEntries.Select(e=>e.Id).ToHashSet();
            var failed=eligible.Where(remaining.Contains).ToArray();
            if(failed.Length>0&&reselectFailed)Reselect(failed);
            var sentences=new List<string>{UiText.Format("trash.result.deleted",done.ToString("N0"))};
            if(cancelled)sentences.Add(UiText.Get("trash.result.cancelled"));
            if(failed.Length>0)
            {
                string key="trash.result.failed."+(reselectFailed?"retry":"plain")+(errors.Count>0?".reasons":"");
                sentences.Add(UiText.Format(key,failed.Length.ToString("N0"),string.Join(" / ",errors.Distinct().Take(3))));
            }
            feedback.Text=string.Join(" ",sentences);
        });
    }
    private void Reselect(Guid[] ids)
    {
        var wanted=ids.ToHashSet();
        list.SelectedItems.Clear();
        foreach(var item in list.Items.OfType<FrameworkElement>())if(wanted.Contains(RowOf(item).Entry.Id))list.SelectedItems.Add(item);
    }
    // Drops the record of an entry whose retained file is verified gone. The media owner decides eligibility and
    // performs the change; deleting a file is never part of this.
    private async Task ForgetAsync(Guid[] ids)
    {
        if(forget==null||busy||detached||previewWork!=null||ids.Length==0)return;
        var live=allEntries.ToDictionary(e=>e.Id);
        if(ids.Any(id=>!live.TryGetValue(id,out var e)||!CanForgetEntry(e)))return;
        await RunAsync(async ct=>
        {
            int done=0;var errors=new List<string>();bool cancelled=false;
            foreach(var chunk in ids.Chunk(256))
            {
                var result=await forget(chunk,ct);
                done+=result.Completed;errors.AddRange(result.Errors);cancelled|=result.Cancelled;
                if(result.Cancelled)break;
            }
            var sentences=new List<string>{UiText.Plural("trash.stale.cleared",done)};
            if(cancelled)sentences.Add(UiText.Get("trash.result.cancelled.changes"));
            if(errors.Count>0)sentences.Add(UiText.Format("trash.stale.failed",errors.Count.ToString("N0"),string.Join(" / ",errors.Distinct().Take(3))));
            feedback.Text=string.Join(" ",sentences);
            if(detached) return;
            await ReadAsync(ct);
            if(detached) return;
        });
    }
    private async Task RunAsync(Func<CancellationToken,Task> action,bool mutation=true)
    {
        if(busy||detached||lifetime.IsCancellationRequested)return;
        Disarm();busy=true;Update();
        try
        {
            // Release retained-file readers and leases before the journal moves or deletes.
            await StopThumbnailsAsync();await StopPreviewAsync();
            if (detached) return;
            if (mutation) await run(action);
            else await action(lifetime);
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
        finally{busy=false;if(!detached){Update();StartThumbnails();}}
    }
}
