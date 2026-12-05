using System.Collections.Immutable;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickClip.Discovery;
using QuickClip.NativeUi;

namespace QuickClip.Tests;

/// <summary>Wave 4 Games presentation: canonical v2 geometry (dark-1440 / dark-1100 extracts, .w-900 CSS),
/// stable refresh, filter-independent selection, narrow drawer/overlay, accessibility and the in-window profile editor.
/// Canonical page coordinates are converted to view coordinates by removing the 68-DIP rail and 40-DIP title bar.</summary>
[Collection("WPF controls")]
public sealed class NativeGamePresentationWave4Tests
{
    private static NativeGameRow[] Fixture()=>[
        new("a","Alpha Arena","Steam","Steam · Ready to record",true,true,null),
        new("b","Beta","Gog","Gog · Disabled",false,false,null),
        new("c","Gamma","Manual","QuickClip could not find a usable executable for this game.",true,false,"QuickClip could not find a usable executable for this game."),
        new("d","Delta Drift","Steam","Steam · Ready to record",true,true,null)];
    private static NativeGameDetails Details(string id)=>new(id,id=="c",id=="a"?"fixture-profile":null,[new("fixture-profile","Fixture profile")],
        [new(@"C:\Fixture\"+id+".exe",id+".exe",false,false,true){CanApprove=id=="a"}],false);
    private static ImageSource Pixel()
    {
        var bitmap=BitmapSource.Create(2,2,96,96,PixelFormats.Bgra32,null,new byte[16],8);bitmap.Freeze();return bitmap;
    }
    private static NativeGamesView Create()
    {
        var view=new NativeGamesView(()=>{},()=>{},()=>{});
        foreach(var name in new[]{"Design","SettingsControls","GameStatusControls"})
            view.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/"+name+".xaml",UriKind.Relative)});
        return view;
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T current)yield return current;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Descendants<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static T Find<T>(DependencyObject root,string id) where T:FrameworkElement=>
        Descendants<T>(root).First(x=>AutomationProperties.GetAutomationId(x)==id);
    private static T Named<T>(DependencyObject root,string name) where T:FrameworkElement=>Descendants<T>(root).Single(x=>AutomationProperties.GetAutomationId(x)==name);
    private static TextBlock HeaderText(DependencyObject view,string label)=>Descendants<TextBlock>(Find<Border>(view,"GameTableHeader")).Single(t=>t.Text==label);
    private static Rect Bounds(FrameworkElement element,Visual root)=>element.TransformToAncestor(root).TransformBounds(new Rect(0,0,element.ActualWidth,element.ActualHeight));
    private static void Near(double expected,double actual,double tolerance,string what)=>
        Assert.True(Math.Abs(expected-actual)<=tolerance,$"{what}: expected {expected:0.##} ± {tolerance}, actual {actual:0.##}");
    private static void Click(ButtonBase button)=>button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    private static void Arrange(FrameworkElement root,double w,double h)
    {
        root.Measure(new Size(w,h));root.Arrange(new Rect(0,0,w,h));root.UpdateLayout();
    }
    private static ListBoxItem Container(ListBox list,int index)=>Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(index));
    private static async Task OnSta(Action action)
    {
        var completion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var t=new Thread(()=>{try{action();completion.SetResult();}catch(Exception e){completion.SetException(e);}}){IsBackground=true};
        t.SetApartmentState(ApartmentState.STA);t.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public Task Canonical_1440_header_sidebar_table_and_detail_geometry()=>OnSta(()=>
    {
        var view=Create();
        view.Bind(new(Details,_=>Task.FromResult(new NativeGameActionResult(true,"OK")),(_,_)=>Task.FromResult<ImageSource?>(null),()=>true));
        view.Present(Fixture(),"Fixture catalogue",false);
        Arrange(view,1372,860);
        var list=Find<ListBox>(view,"GameList");list.SelectedIndex=0;Arrange(view,1372,860);
        // .hdr 52; .htitle at content x+20, centred; .hsub 8 DIP after; .btn.sm 26 at y 13; 16-DIP right padding.
        Near(52,Find<Grid>(view,"GameWorkspaceHeader").ActualHeight,0.5,"header height");
        Assert.Equal(Visibility.Collapsed,Find<Button>(view,"GameSidebarToggle").Visibility);
        var title=Bounds(Find<TextBlock>(view,"GameWorkspaceTitle"),view);
        Near(268,title.X,1,"title x");Near(26,title.Y+title.Height/2,1.5,"title centre");
        var summary=Find<TextBlock>(view,"GameCatalogueSummary");
        Assert.Equal("2 ready · 1 needs attention",summary.Text);
        Near(title.Right+8,Bounds(summary,view).X,1,"summary follows title");
        foreach(var id in new[]{"ScanGames","PauseGames","RefreshGames","AddGame"})
        {
            var b=Bounds(Find<Button>(view,id),view);Near(26,b.Height,0.5,id+" height");Near(13,b.Y,1,id+" y");
        }
        Near(1372-16,Bounds(Find<Button>(view,"AddGame"),view).Right,1,"add game right edge");
        // .side 248, .side-top 48, .side-scroll padding 8, 32-DIP .si rows.
        Near(248,Find<Border>(view,"GameSidebar").ActualWidth,0.5,"sidebar width");
        var all=Bounds(Find<Button>(view,"GameFilterall"),view);
        Near(8,all.X,0.5,"filter x");Near(56,all.Y,0.5,"filter y");Near(232,all.Width,0.5,"filter width");Near(32,all.Height,0.5,"filter height");
        Near(88,Bounds(Find<Button>(view,"GameFilteron"),view).Y,0.5,"second filter y");
        // Apps cards 520x78 at y 82/170, discovery row at 292, table at 380 (canonical 122/210/332/420 page y).
        var discord=Bounds(Find<Border>(view,"DiscordAppCard"),view);
        Near(268,discord.X,0.5,"discord x");Near(82,discord.Y,1,"discord y");Near(520,discord.Width,0.5,"discord width");Near(78,discord.Height,0.5,"discord height");
        Assert.DoesNotContain(Descendants<Border>(view),card=>AutomationProperties.GetAutomationId(card)=="DesktopAppCard");
        var discovery=Bounds(Find<Border>(view,"GameDiscoveryBar"),view);
        Near(204,discovery.Y,1,"discovery y after desktop moved to Settings");Near(732,discovery.Width,0.5,"discovery width");Near(78,discovery.Height,0.5,"discovery height");
        var search=Bounds(Find<TextBox>(view,"GameSearch"),view);
        Near(240,search.Width,0.5,"search width");Near(28,search.Height,0.5,"search height");Near(discovery.Right-14,search.Right,1,"search right padding");
        var table=Bounds(Find<Border>(view,"GameTable"),view);
        Near(268,table.X,0.5,"table x");Near(732,table.Width,0.5,"table width");Near(discovery.Bottom+10,table.Y,0.5,"table follows discovery");Near(292,table.Y,1,"table y after desktop moved to Settings");
        var head=Bounds(Find<Border>(view,"GameTableHeader"),view);
        Near(32,head.Height,0.5,"head height");Near(table.Y,head.Y,0.5,"head at table top");
        var first=Container(list,0);var row=Bounds(first,view);
        Near(48,row.Height,0.5,"row height");Near(head.Bottom,row.Y,0.5,"row follows head");Near(268,row.X,0.5,"row x");Near(732,row.Width,0.5,"row width");
        Near(48,Bounds(Container(list,1),view).Height,0.5,"second row height");
        // Approved V2.2 .gtr.g22, 708 inner DIP: fixed 32/120/72/20 + six 10 gaps.
        // Remaining 404 DIP divided 1.4:.8:1 -> 176.75/101/126.25.
        foreach(var (label,x) in new[]{("Name",322d),("Source",508.75),("Profile",619.75),("Status",756d),("Record",886d)})
            Near(x,Bounds(HeaderText(view,label),view).X,1,label+" head x");
        Near(322,Bounds(Named<TextBlock>(first,"GameName"),view).X,1,"name cell x");
        Near(508.75,Bounds(Named<TextBlock>(first,"ProviderColumn"),view).X,1,"found via cell x");
        Near(619.75,Bounds(Named<TextBlock>(first,"RecordingColumn"),view).X,1,"profile cell x");
        Near(756,Bounds(Named<ContentControl>(first,"StatusPill"),view).X,1,"status pill x");
        Near(886,Bounds(Named<NativeGamesView.SwitchButton>(first,"GameRowRecord:a"),view).X,1,"record switch x");
        Near(968,Bounds(Descendants<System.Windows.Shapes.Path>(first).Single(),view).X,1,"chevron x");
        Assert.Equal("Ready",Named<ContentControl>(first,"StatusPill").Content);
        Assert.Equal("Ready to record",Named<TextBlock>(first,"SubLine").Text);
        // .gm-detail 340 at x 1020 (page 1088), margins 0 12 12 0; 80-DIP artwork tile (GM-09 owner refinement), 26-DIP close, pill at y 156, switch row at 188.
        var detail=Bounds(Find<Border>(view,"GameDetailsPanel"),view);
        Near(1020,detail.X,1,"detail x");Near(52,detail.Y,1,"detail y");Near(340,detail.Width,0.5,"detail width");Near(796,detail.Height,1,"detail height");
        var tile=Bounds(Find<Border>(view,"GameDetailArtworkTile"),view);
        Near(1036,tile.X,1,"tile x");Near(68,tile.Y,1,"tile y");Near(80,tile.Width,0.5,"tile width");Near(80,tile.Height,0.5,"tile height");
        Near(1128,Bounds(Find<TextBlock>(view,"GameDetailName"),view).X,1,"detail name x");
        var close=Bounds(Find<Button>(view,"CloseGameDetails"),view);
        Near(1318,close.X,1,"close x");Near(95,close.Y,1,"close y");Near(26,close.Width,0.5,"close width");Near(26,close.Height,0.5,"close height");
        var state=Bounds(Find<ContentControl>(view,"GameDetailState"),view);Near(1036,state.X,1,"state x");Near(156,state.Y,1,"state y");
        var record=Bounds(Find<Button>(view,"ToggleCapture"),view);Near(1308,record.X,1,"record switch x");Near(192,record.Y,1,"record switch y");
        Assert.Equal("Steam · Ready to record",Find<TextBlock>(view,"GameDetailSource").Text);
    });

    [Theory]
    [InlineData(1032,760,60,640)]   // 616 inner DIP: below V2.2 full grid minimum 654.
    [InlineData(1204,752,268,564)]  // 540 inner DIP: also compact.
    public Task Docked_detail_widths_follow_the_canonical_breakpoints(double width,double height,double titleX,double tableWidth)=>OnSta(()=>
    {
        var view=Create();
        view.Bind(new(Details,_=>Task.FromResult(new NativeGameActionResult(true,"OK")),(_,_)=>Task.FromResult<ImageSource?>(null),()=>false));
        view.Present(Fixture(),"Fixture catalogue",false);
        Arrange(view,width,height);
        var list=Find<ListBox>(view,"GameList");list.SelectedIndex=0;Arrange(view,width,height);
        Near(titleX,Bounds(Find<TextBlock>(view,"GameWorkspaceTitle"),view).X,1,"title x");
        Near(tableWidth,Find<Border>(view,"GameTable").ActualWidth,0.5,"table width");
        var detail=Bounds(Find<Border>(view,"GameDetailsPanel"),view);
        Near(width-352,detail.X,1,"detail x");Near(52,detail.Y,1,"detail y");Near(height-52-12,detail.Height,1,"detail height");
        var first=Container(list,0);
        Assert.Equal(Visibility.Collapsed,Named<TextBlock>(first,"ProviderColumn").Visibility);
        Assert.Equal(Visibility.Collapsed,Named<TextBlock>(first,"RecordingColumn").Visibility);
        var table=Bounds(Find<Border>(view,"GameTable"),view);
        // Compact keeps status 120, record 36, chevron 20, two gaps of 10, right padding 12.
        Near(table.Right-12-20-10-36-10-120,Bounds(Named<ContentControl>(first,"StatusPill"),view).X,1,"status pill x");
        Near(table.Right-12-20-10-36,Bounds(Named<NativeGamesView.SwitchButton>(first,"GameRowRecord:a"),view).X,1,"record switch x");
        Near(48,first.ActualHeight,0.5,"row height");
    });

    [Fact]
    public Task Identical_refresh_keeps_rows_containers_artwork_and_details_but_real_changes_update_in_place()=>OnSta(()=>
    {
        int rowArtwork=0,detailArtwork=0;
        var view=Create();
        view.Bind(new(Details,_=>Task.FromResult(new NativeGameActionResult(true,"OK")),(_,_)=>{rowArtwork++;return Task.FromResult<ImageSource?>(Pixel());},()=>false)
            {DetailArtwork=(_,_)=>{detailArtwork++;return Task.FromResult<ImageSource?>(Pixel());}});
        view.Present(Fixture(),"Fixture catalogue",false);Arrange(view,1372,860);
        var list=Find<ListBox>(view,"GameList");list.SelectedIndex=0;Arrange(view,1372,860);
        var source=list.ItemsSource;var rows=list.Items.Cast<NativeGamesView.Row>().ToArray();
        var container=Container(list,0);var record=Find<Button>(view,"ToggleCapture");
        Assert.Equal(rows.Length,rowArtwork);Assert.Equal(1,detailArtwork);
        Assert.All(rows,r=>Assert.NotNull(r.Artwork));
        Assert.NotNull(Find<Image>(view,"GameDetailArtwork").Source);
        view.Present(Fixture(),"Fixture catalogue",false);Arrange(view,1372,860);
        Assert.Same(source,list.ItemsSource);
        Assert.Equal(rows,list.Items.Cast<NativeGamesView.Row>().ToArray());
        Assert.Same(container,Container(list,0));
        Assert.Same(record,Find<Button>(view,"ToggleCapture"));
        Assert.Same(rows[0],list.SelectedItem);
        Assert.Equal(rows.Length,rowArtwork);Assert.Equal(1,detailArtwork);
        Assert.All(rows,r=>Assert.NotNull(r.Artwork));
        var renamed=Fixture();renamed[0]=renamed[0] with{Name="Alpha Arena Remastered"};
        view.Present(renamed,"Fixture catalogue",false);Arrange(view,1372,860);
        Assert.Same(rows[0],list.SelectedItem);Assert.Same(container,Container(list,0));
        Assert.Equal("Alpha Arena Remastered",rows[0].Name);
        Assert.Equal("Alpha Arena Remastered",Named<TextBlock>(container,"GameName").Text);
        Assert.Equal("Alpha Arena Remastered",Find<TextBlock>(view,"GameDetailName").Text);
        Assert.Equal(rows.Length+1,rowArtwork);Assert.Equal(2,detailArtwork);
    });

    [Fact]
    public Task Busy_commands_disable_detail_actions_in_place_and_never_queue_a_second_command()=>OnSta(()=>
    {
        // No dispatcher loop runs here: the command continuation must resume inline when the fixture completes it.
        SynchronizationContext.SetSynchronizationContext(null);
        var calls=new List<NativeGameCommand>();
        var pending=new TaskCompletionSource<NativeGameActionResult>();
        var view=Create();
        view.Bind(new(Details,c=>{calls.Add(c);return pending.Task;},(_,_)=>Task.FromResult<ImageSource?>(null),()=>false));
        view.Present(Fixture(),"Fixture catalogue",false);Arrange(view,1372,860);
        Find<ListBox>(view,"GameList").SelectedIndex=0;Arrange(view,1372,860);
        var show=Find<Button>(view,"ShowClips");var record=Find<Button>(view,"ToggleCapture");
        Click(show);
        Assert.False(show.IsEnabled);Assert.False(record.IsEnabled);Assert.False(Find<Button>(view,"AddGame").IsEnabled);
        Click(record);
        Assert.Single(calls);Assert.Equal(NativeGameCommandKind.ShowClips,calls[0].Kind);Assert.Equal("a",calls[0].Id);
        pending.SetResult(new(true,"Showing clips."));
        Assert.True(show.IsEnabled);Assert.True(record.IsEnabled);
        Assert.Same(show,Find<Button>(view,"ShowClips"));Assert.Same(record,Find<Button>(view,"ToggleCapture"));
        Assert.Equal("Showing clips.",Find<TextBlock>(view,"GameActionMessage").Text);
        Assert.Single(calls);
    });

    [Fact]
    public Task Selection_is_independent_of_filters_and_the_close_path_returns_to_the_list()=>OnSta(()=>
    {
        var view=Create();
        view.Bind(new(Details,_=>Task.FromResult(new NativeGameActionResult(true,"OK")),(_,_)=>Task.FromResult<ImageSource?>(null),()=>false));
        view.Present(Fixture(),"Fixture catalogue",false);Arrange(view,1372,860);
        var list=Find<ListBox>(view,"GameList");var details=Find<Border>(view,"GameDetailsPanel");
        list.SelectedIndex=0;Arrange(view,1372,860);
        // games-filter-needs-attention keeps the selected game's detail while the list shows other games.
        Click(Find<Button>(view,"GameFilteroff"));Arrange(view,1372,860);
        Assert.Single(list.Items);Assert.Null(list.SelectedItem);
        Assert.Equal(Visibility.Visible,details.Visibility);Assert.Equal("Alpha Arena",Find<TextBlock>(view,"GameDetailName").Text);
        Click(Find<Button>(view,"GameFilterall"));Arrange(view,1372,860);
        Assert.Equal("a",Assert.IsType<NativeGamesView.Row>(list.SelectedItem).Id);
        // games-search-no-results: table head stays, empty state below, detail stays.
        var search=Find<TextBox>(view,"GameSearch");search.Text="zz-no-matching-games-12345";Arrange(view,1372,860);
        Assert.Empty(list.Items);
        var empty=Find<StackPanel>(view,"GameEmptyState");Assert.Equal(Visibility.Visible,empty.Visibility);
        Assert.Equal(new[]{"No games match","Try another name, or add it with Add game."},Descendants<TextBlock>(empty).Select(t=>t.Text).ToArray());
        Near(32,Find<Border>(view,"GameTable").ActualHeight,0.5,"empty table keeps only its head");
        Near(Bounds(Find<Border>(view,"GameTable"),view).Y+62,Bounds(empty,view).Y,1,"empty state 30 DIP below the head");
        Assert.Equal(Visibility.Visible,details.Visibility);
        search.Text="";Arrange(view,1372,860);
        Assert.Equal(Visibility.Collapsed,empty.Visibility);Assert.Equal(4,list.Items.Count);
        Click(Find<Button>(view,"CloseGameDetails"));Arrange(view,1372,860);
        Assert.Equal(Visibility.Collapsed,details.Visibility);Assert.Null(list.SelectedItem);
        // A selected game that leaves the catalogue closes its details instead of showing stale state.
        list.SelectedIndex=0;Arrange(view,1372,860);Assert.Equal(Visibility.Visible,details.Visibility);
        view.Present(Fixture().Skip(1).ToArray(),"Fixture catalogue",false);Arrange(view,1372,860);
        Assert.Equal(Visibility.Collapsed,details.Visibility);Assert.Equal(3,list.Items.Count);
    });

    [Fact]
    public Task Narrow_layout_uses_filter_drawer_compact_columns_and_overlay_detail()=>OnSta(()=>
    {
        var view=Create();
        view.Bind(new(Details,_=>Task.FromResult(new NativeGameActionResult(true,"OK")),(_,_)=>Task.FromResult<ImageSource?>(null),()=>false));
        view.Present(Fixture(),"Fixture catalogue",false);Arrange(view,844,660);
        var toggle=Find<Button>(view,"GameSidebarToggle");var sidebar=Find<Border>(view,"GameSidebar");var details=Find<Border>(view,"GameDetailsPanel");
        // .drawer-btn: 32-DIP ghost icon at content x+20, centred in the 52-DIP header; title 8 DIP after.
        Assert.Equal(Visibility.Visible,toggle.Visibility);
        var t=Bounds(toggle,view);Near(20,t.X,0.5,"toggle x");Near(10,t.Y,0.5,"toggle y");Near(32,t.Width,0.5,"toggle width");Near(32,t.Height,0.5,"toggle height");
        Near(60,Bounds(Find<TextBlock>(view,"GameWorkspaceTitle"),view).X,1,"title x");
        Assert.Equal(Visibility.Collapsed,sidebar.Visibility);
        var card=Bounds(Find<Border>(view,"DiscordAppCard"),view);
        Click(toggle);Arrange(view,844,660);
        Assert.Equal(Visibility.Visible,sidebar.Visibility);Assert.Equal("Hide game filters",AutomationProperties.GetName(toggle));
        var drawer=Bounds(sidebar,view);
        Near(0,drawer.X,0.5,"drawer x");Near(0,drawer.Y,0.5,"drawer y");Near(248,drawer.Width,0.5,"drawer width");Near(660,drawer.Height,0.5,"drawer height");
        Assert.Equal(card,Bounds(Find<Border>(view,"DiscordAppCard"),view));
        Assert.True(Panel.GetZIndex(sidebar)>Panel.GetZIndex(details));
        Click(Find<Button>(view,"GameCloseFilters"));Arrange(view,844,660);
        Assert.Equal(Visibility.Collapsed,sidebar.Visibility);Assert.Equal("Show game filters",AutomationProperties.GetName(toggle));
        // Compact V2.2: 32 | 1fr | 120 | 36 | 20. Profile/source hidden; Record retained.
        var list=Find<ListBox>(view,"GameList");var first=Container(list,0);
        Assert.Equal(Visibility.Collapsed,Named<TextBlock>(first,"ProviderColumn").Visibility);
        Assert.Equal(Visibility.Collapsed,Named<TextBlock>(first,"RecordingColumn").Visibility);
        Assert.Equal(Visibility.Collapsed,HeaderText(view,"Source").Visibility);
        Near(616,Bounds(Named<ContentControl>(first,"StatusPill"),view).X,1,"compact status x");
        Near(616,Bounds(HeaderText(view,"Status"),view).X,1,"compact status head x");
        Near(746,Bounds(Named<NativeGamesView.SwitchButton>(first,"GameRowRecord:a"),view).X,1,"compact record x");
        Assert.Equal("Steam · Ready to record",Named<TextBlock>(first,"SubLine").Text);
        // .w-900 .gm-detail: overlay right 10, top 60, bottom 10; the close path stays inside it.
        list.SelectedIndex=0;Arrange(view,844,660);
        var d=Bounds(details,view);
        Near(494,d.X,1,"overlay x");Near(60,d.Y,1,"overlay y");Near(340,d.Width,0.5,"overlay width");Near(590,d.Height,1,"overlay height");
        Assert.True(Panel.GetZIndex(details)>0);
        var close=Find<Button>(view,"CloseGameDetails");Assert.True(d.Contains(Bounds(close,view)));
        Click(close);Arrange(view,844,660);
        Assert.Equal(Visibility.Collapsed,details.Visibility);
    });

    [Theory]
    [InlineData(189,1)]
    [InlineData(379,1)]
    [InlineData(380,2)]
    [InlineData(570,3)]
    [InlineData(760,4)]
    [InlineData(950,5)]
    [InlineData(2000,5)]
    public void Store_column_budget_never_exceeds_five(double width,int expected)=>Assert.Equal(expected,NativeGamesView.StoreColumns(width));

    [Theory]
    [InlineData(1640,5)]
    [InlineData(1372,5)]
    [InlineData(1032,5)]
    [InlineData(832,4)]
    public Task Owner_store_cards_fit_responsive_columns_and_independent_hit_targets(double width,int columns)=>OnSta(()=>
    {
        var view=Create();
        view.Bind(new(Details,_=>Task.FromResult(new NativeGameActionResult(true,"OK")),(_,_)=>Task.FromResult<ImageSource?>(null),()=>true)
        {
            Sources=()=>[new("Steam","Steam",true),new("Epic","Epic Games",false),new("Gog","GOG",true),new("Origin","Origin",false,false),new("Ubisoft","Ubisoft",true),new("Xbox","Xbox",true)]
        });
        view.Present(Fixture(),"Fixture catalogue",false);
        Arrange(view,width,860);
        var steam=Find<ToggleButton>(view,"GameStoreSteam");
        var epic=Find<ToggleButton>(view,"GameStoreEpic");
        var filter=Find<Button>(view,"GameSourceFilterSteam");
        var refresh=Find<Button>(view,"GameStoreRefresh:Steam");
        var a=Bounds(steam,view);var b=Bounds(epic,view);
        Near(48,a.Height,1,"store height");
        var grid=Descendants<UniformGrid>(view).Single(x=>x.Children.Count==6&&x.Children.OfType<Grid>().All(tile=>tile.Children.OfType<ToggleButton>().Any()));
        Assert.Equal(columns,grid.Columns);
        Near(a.Y,b.Y,1,"row alignment");Near(8,b.X-a.Right,1,"horizontal gap");
        var lastInRow=Bounds((FrameworkElement)grid.Children[columns-1],view);
        var next=Bounds((FrameworkElement)grid.Children[columns],view);
        Near(a.Y,lastInRow.Y,1,"last in row");
        Near(a.X,next.X,1,"new row begins");
        Near(8,next.Y-a.Bottom,1,"vertical gap");
        foreach(var button in new[]{filter,refresh})
        {
            var hit=Bounds(button,view);Near(24,hit.Width,1,"action width");Near(24,hit.Height,1,"action height");
            Assert.True(a.Contains(hit));
            var point=new Point(hit.X+hit.Width/2,hit.Y+hit.Height/2);
            // Disconnected WPF test tree: verify rendered z-order, not operating-system input.
            var target=VisualTreeHelper.HitTest(view,point)?.VisualHit;
            Assert.True(ReferenceEquals(button,target)||target!=null&&button.IsAncestorOf(target),$"{AutomationProperties.GetAutomationId(button)} at {hit}: hit {target?.GetType().Name} ({(target!=null?AutomationProperties.GetAutomationId(target):null)}); enabled={button.IsEnabled}, visible={button.IsVisible}");
        }
        Assert.True(Bounds(refresh,view).Right<=Bounds(filter,view).Left);
        Assert.True(Find<ListBox>(view,"GameList").ActualHeight>=48);
        if(Environment.GetEnvironmentVariable("MUNINN_ENG_SCREENSHOTS") is {Length:>0} output)
        {
            var bitmap=new RenderTargetBitmap((int)width,860,96,96,PixelFormats.Pbgra32);
            bitmap.Render(view);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file=System.IO.File.Create(System.IO.Path.Combine(output,$"wave7-games-{width}.png"));
            encoder.Save(file);
        }
        var toggle=Find<Button>(view,"GameStoresCollapse");
        Click(toggle);Arrange(view,width,860);
        Assert.Equal(Visibility.Collapsed,Find<ScrollViewer>(view,"GameStoresCards").Visibility);
        Click(toggle);Arrange(view,width,860);
        Assert.Same(steam,Find<ToggleButton>(view,"GameStoreSteam"));
    });

    [Fact]
    public Task Closed_details_reclaim_width_and_open_close_aligns_header_without_scroll()=>OnSta(()=>{
        var view=Create();
        view.Bind(new(Details,_=>Task.FromResult(new NativeGameActionResult(true,"OK")),(_,_)=>Task.FromResult<ImageSource?>(null),()=>true));
        view.Present(Fixture(),"Fixture catalogue",false);
        Arrange(view,1372,860);
        var list=Find<ListBox>(view,"GameList");var table=Find<Border>(view,"GameTable");
        Near(1084,table.ActualWidth,1,"closed table width");
        var first=Assert.IsType<NativeGamesView.Row>(list.Items[0]);
        for(int i=0;i<3;i++)
        {
            list.SelectedIndex=0;Arrange(view,1372,860);
            Near(732,table.ActualWidth,1,"open table width");
            Near(Bounds(HeaderText(view,"Record"),view).X,Bounds(Named<NativeGamesView.SwitchButton>(Container(list,0),"GameRowRecord:a"),view).X,1,"open record alignment");
            Click(Find<Button>(view,"CloseGameDetails"));Arrange(view,1372,860);
            Near(1084,table.ActualWidth,1,"closed table width");
            Near(Bounds(HeaderText(view,"Record"),view).X,Bounds(Named<NativeGamesView.SwitchButton>(Container(list,0),"GameRowRecord:a"),view).X,1,"closed record alignment");
            Assert.Same(first,list.Items[0]);
        }
    });

    [Fact]
    public Task Short_workspace_keeps_discovery_and_game_row_reachable_with_management_scroll()=>OnSta(()=>{
        var view=Create();
        view.Bind(new(Details,_=>Task.FromResult(new NativeGameActionResult(true,"OK")),(_,_)=>Task.FromResult<ImageSource?>(null),()=>true)
        {Sources=()=>[new("Steam","Steam",true),new("Epic","Epic Games",false),new("Gog","GOG",true),new("Origin","Origin",false,false),new("Ubisoft","Ubisoft",true),new("Xbox","Xbox",true)]});
        view.Present(Fixture(),"Long discovery status that should wrap while management remains scrollable.",false);
        Arrange(view,620,500);
        var management=Find<ScrollViewer>(view,"GameManagementScroll");
        var list=Find<ListBox>(view,"GameList");var bar=Find<Border>(view,"GameDiscoveryBar");
        Assert.True(management.ScrollableHeight>0);
        Assert.True(list.ActualHeight>=47,$"list height {list.ActualHeight}");
        Assert.True(Bounds(bar,view).Bottom<=Bounds(list,view).Top);
        Assert.True(Bounds(list,view).Bottom<=view.ActualHeight);
        Assert.True(Find<TextBox>(view,"GameSearch").ActualWidth>100);
        Assert.True(Find<NativeGamesView.SwitchButton>(view,"GameRowRecord:a").ActualHeight>0);
    });

    [Fact]
    public Task Every_executable_remains_actionable_beyond_first_page_without_replacing_profile_picker()=>OnSta(()=>{
        var view=Create();var calls=new List<NativeGameCommand>();
        var entries=Enumerable.Range(0,105).Select(i=>new NativeGameExecutable($@"C:\Fixture\game{i}.exe",$"game{i}.exe",false,false,true){CanApprove=true}).ToArray();
        view.Bind(new(id=>Details(id) with{Executables=entries},c=>{calls.Add(c);return Task.FromResult(new NativeGameActionResult(true,"OK"));},(_,_)=>Task.FromResult<ImageSource?>(null),()=>false));
        view.Present(Fixture(),"Fixture catalogue",false);Arrange(view,1372,860);
        Find<ListBox>(view,"GameList").SelectedIndex=0;Arrange(view,1372,860);
        var picker=Find<ComboBox>(view,"GameProfileAssignment");
        var next=Find<Button>(view,"GameExecutableNext");var previous=Find<Button>(view,"GameExecutablePrevious");
        Assert.False(previous.IsEnabled);Assert.True(next.IsEnabled);
        Click(next);Arrange(view,1372,860);
        Assert.Same(picker,Find<ComboBox>(view,"GameProfileAssignment"));Assert.False(next.IsEnabled);Assert.True(previous.IsEnabled);
        Assert.Equal("101-105 of 105",Find<TextBlock>(view,"GameExecutableRange").Text);
        var action=Descendants<Button>(view).Single(b=>AutomationProperties.GetAutomationId(b)=="ToggleExecutableApproval"&&Equals(b.Tag,entries[104].Path));
        Click(action);
        Assert.Equal(new NativeGameCommand(NativeGameCommandKind.ToggleApproval,"a",entries[104].Path),Assert.Single(calls));
        Click(previous);Arrange(view,1372,860);
        Assert.Equal("1-100 of 105",Find<TextBlock>(view,"GameExecutableRange").Text);
    });

    [Fact]
    public Task Utility_entry_routes_only_to_bound_settings_action()=>OnSta(()=>{
        var view=Create();int opens=0;
        view.Bind(new(Details,_=>throw new InvalidOperationException("Navigation must not mutate policy"),(_,_)=>Task.FromResult<ImageSource?>(null),()=>false));
        view.Present(Fixture(),"Fixture catalogue",false);Arrange(view,1372,860);
        var link=Find<Button>(view,"GameUtilitySettings");Assert.Equal(Visibility.Collapsed,link.Visibility);
        view.BindUtilitySettings(()=>opens++);Arrange(view,1372,860);
        Assert.Equal(Visibility.Visible,link.Visibility);Assert.True(link.IsEnabled);
        Click(link);Assert.Equal(1,opens);
        view.BindUtilitySettings(null);Assert.False(link.IsEnabled);
    });

    [Fact]
    public Task Controls_have_actionable_names_ids_and_selected_state()=>OnSta(()=>
    {
        var calls=new List<NativeGameCommand>();
        var view=Create();
        view.Bind(new(Details,c=>{calls.Add(c);return Task.FromResult(new NativeGameActionResult(true,"OK"));},(_,_)=>Task.FromResult<ImageSource?>(null),()=>false)
        {
            Sources=()=>[new("Steam","Steam",true),new("Epic","Epic Games",false)],
            Roots=()=>[new("fixture-root",@"C:\Fixture",true,true)]
        });
        view.Present(Fixture(),"Fixture catalogue",false);Arrange(view,1372,860);
        var list=Find<ListBox>(view,"GameList");list.SelectedIndex=0;Arrange(view,1372,860);
        foreach(var control in Descendants<Control>(view).Where(c=>c.TemplatedParent==null&&c is ButtonBase or ComboBox or TextBox))
        {
            var id=AutomationProperties.GetAutomationId(control);
            Assert.False(string.IsNullOrWhiteSpace(id),"missing automation id on "+control.GetType().Name);
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(control)),"missing accessible name on "+id);
        }
        Assert.Equal("All, 4 games, selected",AutomationProperties.GetName(Find<Button>(view,"GameFilterall")));
        Assert.Equal("Ready, 2 games",AutomationProperties.GetName(Find<Button>(view,"GameFilteron")));
        Click(Find<Button>(view,"GameFilteron"));
        Assert.Equal("All, 4 games",AutomationProperties.GetName(Find<Button>(view,"GameFilterall")));
        Assert.Equal("Ready, 2 games, selected",AutomationProperties.GetName(Find<Button>(view,"GameFilteron")));
        Click(Find<Button>(view,"GameFilterall"));Arrange(view,1372,860);
        var first=Container(list,0);
        Assert.Equal("Alpha Arena, Ready",AutomationProperties.GetName(first));
        Assert.Equal("Alpha Arena, Ready",UIElementAutomationPeer.CreatePeerForElement(first).GetName());
        Assert.Contains("Source: Steam",AutomationProperties.GetHelpText(first));
        Assert.Equal("GameRow:a",AutomationProperties.GetAutomationId(first));
        // Record switch stays an invokable Button and reports its real state through the Toggle pattern.
        var record=Find<Button>(view,"ToggleCapture");
        Assert.Equal("Record Alpha Arena",AutomationProperties.GetName(record));
        var peer=UIElementAutomationPeer.CreatePeerForElement(record);
        Assert.NotNull(peer.GetPattern(PatternInterface.Invoke));
        Assert.Equal(ToggleState.On,Assert.IsAssignableFrom<IToggleProvider>(peer.GetPattern(PatternInterface.Toggle)).ToggleState);
        Assert.Equal("Game details",AutomationProperties.GetName(Find<Border>(view,"GameDetailsPanel")));
        Assert.Equal("Close game details",AutomationProperties.GetName(Find<Button>(view,"CloseGameDetails")));
        // Zero-count store filter: selected state in the name, no discovery mutation, canonical empty state.
        var epicFilter=Find<Button>(view,"GameSourceFilterEpic");
        Assert.Equal("Filter games by Epic Games, 0 games",AutomationProperties.GetName(epicFilter));
        Assert.Contains(Find<ComboBox>(view,"GameProvider").Items.Cast<object>(),x=>x.ToString()=="Epic (0)");
        Click(epicFilter);Arrange(view,1372,860);
        Assert.Equal("Filter games by Epic Games, 0 games, selected",AutomationProperties.GetName(epicFilter));
        Assert.Equal("Clear source filter",AutomationProperties.GetName(Find<Button>(view,"GameSourceFilterAll")));
        Assert.Empty(list.Items);Assert.Equal(Visibility.Visible,Find<StackPanel>(view,"GameEmptyState").Visibility);
        Assert.False(Find<ToggleButton>(view,"GameStoreEpic").IsChecked);Assert.Empty(calls);
        Click(Find<Button>(view,"GameSourceFilterAll"));
        Assert.Equal(Visibility.Collapsed,Find<Border>(view,"GameActiveSourceFilter").Visibility);
        Assert.Equal(4,list.Items.Count);
        // Folder grants keep their actual commands; the sidebar entry offers only the two folder kinds.
        Assert.Equal("Scan "+@"C:\Fixture",AutomationProperties.GetName(Find<Button>(view,"GameRootScan:fixture-root")));
        foreach(MenuItem item in view.BuildFolderMenu().Items)item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(new[]{NativeGameCommandKind.AddGameFolder,NativeGameCommandKind.AddSourceRoot},calls.Select(c=>c.Kind));
        Assert.Equal(3,view.BuildAddMenu().Items.Count);
    });

    [Fact]
    public Task Needs_attention_detail_shows_the_actual_reason_without_inventing_state()=>OnSta(()=>
    {
        var view=Create();
        view.Bind(new(Details,_=>Task.FromResult(new NativeGameActionResult(true,"OK")),(_,_)=>Task.FromResult<ImageSource?>(null),()=>false));
        view.Present(Fixture(),"Fixture catalogue",false);Arrange(view,1372,860);
        var list=Find<ListBox>(view,"GameList");list.SelectedIndex=2;Arrange(view,1372,860);
        Assert.Equal("Needs attention",Find<ContentControl>(view,"GameDetailState").Content);
        var issue=Find<Border>(view,"GameDetailIssue");
        Assert.Equal("QuickClip could not find a usable executable for this game.",Descendants<TextBlock>(issue).Single().Text);
        Assert.Equal("Added manually",Find<TextBlock>(view,"GameDetailSource").Text);
        Assert.NotNull(Find<Button>(view,"RemoveManual"));
        list.SelectedIndex=1;Arrange(view,1372,860);
        Assert.Equal("Not recorded",Find<ContentControl>(view,"GameDetailState").Content);
        Assert.DoesNotContain(Descendants<Border>(view),b=>AutomationProperties.GetAutomationId(b)=="GameDetailIssue");
        var peer=UIElementAutomationPeer.CreatePeerForElement(Find<Button>(view,"ToggleCapture"));
        Assert.Equal(ToggleState.Off,((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)).ToggleState);
    });

    [Fact]
    public Task Profile_editor_runs_in_window_with_exact_validation_and_untouched_fields()=>NativeOverlayTests.Sta(async()=>
    {
        var window=new NativeWindow();
        try
        {
            window.Width=900;window.Height=620;
            typeof(NativeWindow).GetMethod("ApplyViewport",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,[false]);
            var root=(Grid)window.Content;var before=root.Children.Cast<UIElement>().ToArray();
            void Layout(){root.Measure(new Size(900,620));root.Arrange(new Rect(0,0,900,620));root.UpdateLayout();}
            var prior=new GameRecordingPolicy{ReplaySeconds=60,SaveSeconds=20,ResolutionShortSide=1080,Fps=60,DefaultLabel="kept",
                Tags=ImmutableArray.Create("fixture"),OpenGalleryOnSessionEnd=true};
            var pending=NativeGameProfileDialog.EditAsync(window,"Fixture Arena",new(prior),new HashSet<string>());
            var layer=Assert.IsType<Grid>(root.Children[root.Children.Count-1]);
            Assert.Equal("InWindowOverlay",AutomationProperties.GetAutomationId(layer));
            Assert.Equal("Recording profile · Fixture Arena",AutomationProperties.GetName(layer.Children[1]));
            Layout();
            T Get<T>(string id) where T:FrameworkElement=>Descendants<T>(layer).Single(x=>AutomationProperties.GetAutomationId(x)==id);
            Assert.Equal("60",Get<TextBox>("ReplaySecondsBox").Text);Assert.Equal("1080p",Get<ComboBox>("ResolutionChoice").SelectedItem.ToString());
            Get<TextBox>("ReplaySecondsBox").Text="5";
            Click(Get<Button>("SaveButton"));
            Assert.False(pending.IsCompleted);
            Assert.Equal("A numeric override is outside its supported range.",Get<TextBlock>("ErrorText").Text);
            Assert.Equal(Visibility.Visible,Get<TextBlock>("ErrorText").Visibility);
            Get<ComboBox>("ReplayUnitChoice").SelectedIndex=1;
            Get<TextBox>("ReplaySecondsBox").Text="6";Click(Get<Button>("SaveButton"));Assert.False(pending.IsCompleted);
            Get<TextBox>("ReplaySecondsBox").Text="2";Get<ComboBox>("ResolutionChoice").SelectedIndex=0;
            Get<ComboBox>("FpsChoice").SelectedIndex=0;
            Click(Get<Button>("SaveButton"));
            var result=(await pending)?.Policy;
            Assert.NotNull(result);
            Assert.Equal(120,result!.ReplaySeconds);Assert.Null(result.ResolutionShortSide);Assert.Null(result.Fps);
            Assert.Equal(20,result.SaveSeconds);Assert.Equal("kept",result.DefaultLabel);Assert.True(result.OpenGalleryOnSessionEnd);
            Assert.Equal(new[]{"fixture"},result.Tags!.Value.ToArray());
            Assert.Equal(before,root.Children.Cast<UIElement>().ToArray());
            // Persist the actual accepted overlay policy through the authoritative store in an isolated fixture.
            var fixture=System.IO.Directory.CreateTempSubdirectory("muninn-wave4-profile-");
            try
            {
                var store=new GameProfileStore(fixture.FullName);
                store.Save(new GameProfileDocument{Profiles=ImmutableDictionary<string,GameRecordingPolicy>.Empty.Add("fixture",prior)});
                var loaded=store.Load();Assert.Equal(GameProfileLoadStatus.Loaded,loaded.Status);
                store.Save(loaded.Document with{Profiles=loaded.Document.Profiles.SetItem("fixture",result)});
                var reopened=new GameProfileStore(fixture.FullName).Load();
                var persisted=reopened.Document.Profiles["fixture"];
                Assert.Equal(GameProfileLoadStatus.Loaded,reopened.Status);
                Assert.Equal(120,persisted.ReplaySeconds);Assert.Null(persisted.Fps);Assert.Null(persisted.ResolutionShortSide);
                Assert.Equal(20,persisted.SaveSeconds);Assert.Equal("kept",persisted.DefaultLabel);Assert.True(persisted.OpenGalleryOnSessionEnd);
                Assert.Equal(new[]{"fixture"},persisted.Tags!.Value.ToArray());
            }
            finally{fixture.Delete(true);}

            // Outside press dismisses only an untouched editor; nothing is accepted on dismissal.
            pending=NativeGameProfileDialog.EditAsync(window,"Fixture Arena",new(prior));
            layer=Assert.IsType<Grid>(root.Children[root.Children.Count-1]);Layout();
            var scrim=Assert.IsType<Border>(layer.Children[0]);
            void Down(UIElement target)=>target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left){RoutedEvent=UIElement.PreviewMouseDownEvent});
            void Up(UIElement target)=>target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left){RoutedEvent=UIElement.PreviewMouseUpEvent});
            void PressOutside(){Down(scrim);Up(scrim);}
            // Real backdrop requires press AND release outside. A drag out of content must not dismiss.
            Down((UIElement)layer.Children[1]);Up(scrim);
            Assert.False(pending.IsCompleted);
            Get<TextBox>("ReplaySecondsBox").Text="61";PressOutside();
            Assert.False(pending.IsCompleted);
            Get<TextBox>("ReplaySecondsBox").Text="60";PressOutside();
            Assert.Null(await pending);
            pending=NativeGameProfileDialog.EditAsync(window,"Fixture Arena",new(prior));
            layer=Assert.IsType<Grid>(root.Children[root.Children.Count-1]);Layout();
            Get<TextBox>("ReplaySecondsBox").Text="90";Click(Get<Button>("CancelButton"));
            Assert.Null(await pending);
            Assert.Equal(before,root.Children.Cast<UIElement>().ToArray());
        }
        finally{typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);}
    });

    [Fact]
    public Task V22_preset_review_keeps_advanced_values_and_cancels_without_accepting()=>NativeOverlayTests.Sta(async()=>
    {
        var window=new NativeWindow();
        try
        {
            window.Width=700;window.Height=560;
            typeof(NativeWindow).GetMethod("ApplyViewport",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,[false]);
            var root=(Grid)window.Content;
            void Layout(){root.Measure(new Size(700,560));root.Arrange(new Rect(0,0,700,560));root.UpdateLayout();}
            var prior=new GameRecordingPolicy
            {
                ResolutionShortSide=1440, Fps=120, Aspect="21:9", EncoderId="h264_nvenc",
                Bitrate=new(GameRateControl.CustomBitrate,24000), DefaultLabel="kept"
            };
            var draft=new NativeGameProfileDialog.Draft(prior,"League clips");
            var available=new HashSet<string>{"hevc_nvenc"};
            var balanced=GameRecordingPreset.All.Single(preset=>preset.Id=="balanced");
            var pending=NativeGameProfileDialog.EditAsync(window,"Fixture Arena",draft,available,preset:balanced);
            Layout();
            var layer=Assert.IsType<Grid>(root.Children[root.Children.Count-1]);
            T Get<T>(string id) where T:FrameworkElement=>Descendants<T>(layer).Single(x=>AutomationProperties.GetAutomationId(x)==id);
            var name=Get<TextBox>("ProfileNameBox");
            var resolution=Get<ComboBox>("ResolutionChoice");
            var aspect=Get<ComboBox>("AspectChoice");
            var cancel=Get<Button>("CancelButton");
            var save=Get<Button>("SaveButton");
            Assert.Equal("League clips",name.Text);
            Assert.Equal("1080p",resolution.SelectedItem.ToString());
            Assert.Equal("21:9",aspect.SelectedItem.ToString());
            Assert.True(Get<RadioButton>("GameProfilePreset:balanced").IsChecked);
            Assert.True(Bounds(resolution,layer).Bottom<Bounds(aspect,layer).Top);
            Assert.True(Bounds(cancel,layer).Right<=Bounds(save,layer).Left);
            Assert.True(Bounds(save,layer).Right<=700&&Bounds(save,layer).Bottom<=560);
            var advanced=Get<ToggleButton>("GameProfileAdvanced");
            Assert.False(advanced.IsChecked);
            if(Environment.GetEnvironmentVariable("MUNINN_ENG_SCREENSHOTS") is {Length:>0} evidence)
            {
                var image=new RenderTargetBitmap(700,560,96,96,PixelFormats.Pbgra32);
                image.Render(root);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
                using var output=System.IO.File.Create(System.IO.Path.Combine(evidence,"games-profile-preset-review.png"));
                png.Save(output);
            }
            advanced.IsChecked=true;Layout();
            var encoder=Get<ComboBox>("EncoderChoice");
            Assert.Contains("saved, unavailable",encoder.SelectedItem.ToString());
            Assert.Equal(4,encoder.Items.Count);
            Assert.Equal("24000",Get<TextBox>("BitrateValueBox").Text);
            name.Text="Unaccepted rename";
            Click(cancel);
            Assert.Null(await pending);

            pending=NativeGameProfileDialog.EditAsync(window,"Fixture Arena",draft,available);
            Layout();layer=Assert.IsType<Grid>(root.Children[root.Children.Count-1]);
            Assert.Equal("League clips",Get<TextBox>("ProfileNameBox").Text);
            Assert.Equal("1440p",Get<ComboBox>("ResolutionChoice").SelectedItem.ToString());
            Get<RadioButton>("GameProfilePreset:performance").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.True(Get<RadioButton>("GameProfilePreset:performance").IsChecked);
            Get<TextBox>("ProfileNameBox").Text="Arena 720";
            Click(Get<Button>("SaveButton"));
            var accepted=Assert.IsType<NativeGameProfileDialog.Draft>(await pending);
            Assert.Equal("Arena 720",accepted.Name);
            Assert.Equal(GameRecordingPreset.All.Single(preset=>preset.Id=="performance").Apply(prior),accepted.Policy);
        }
        finally{typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);}
    });
}
