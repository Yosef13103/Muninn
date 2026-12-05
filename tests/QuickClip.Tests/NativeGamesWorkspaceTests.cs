using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickClip.NativeUi;
using QuickClip.Discovery;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class NativeGamesWorkspaceTests
{
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T current)yield return current;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Descendants<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static T Find<T>(DependencyObject root,string id) where T:FrameworkElement =>
        Descendants<T>(root).First(x=>AutomationProperties.GetAutomationId(x)==id);
    private static void Arrange(FrameworkElement root,double w,double h)
    {
        root.Measure(new Size(w,h));root.Arrange(new Rect(0,0,w,h));root.UpdateLayout();
    }
    private static async Task OnSta(Action action)
    {
        var completion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var t=new Thread(()=>{try{action();completion.SetResult();}catch(Exception e){completion.SetException(e);}}){IsBackground=true};
        t.SetApartmentState(ApartmentState.STA);t.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }
    [Fact]
    public Task Native_workspace_filters_selects_and_routes_exact_actions()=>OnSta(()=>
    {
        var calls=new List<NativeGameCommand>();
        var view=new NativeGamesView(()=>{},()=>{},()=>{});
        foreach(var name in new[]{"Design","SettingsControls","GameStatusControls"})
            view.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/"+name+".xaml",UriKind.Relative)});
        view.Bind(new NativeGameBindings(id=>new(id,true,null,[new("fixture-profile","Ranked clips")],[new(@"C:\Fixture\Game.exe","Game.exe",false,false,true)],true),
            c=>{calls.Add(c);return Task.FromResult(new NativeGameActionResult(true,"Fixture callback completed"));},(_,_)=>Task.FromResult<ImageSource?>(null),()=>false)
        {
            ProfileLabels=()=>new Dictionary<string,string>{{"a","Ranked clips"},{"b","Quality"},{"c","Global settings"}}
        });
        view.Present([new("a","Alpha Arena","Steam","Verified",true,true,null),
            new("b","Beta","GOG","Excluded",false,false,null),
            new("c","Gamma","Manual","Needs checking",true,false,"Verify executable")],"Fixture catalogue",false);
        Arrange(view,1440,900);
        var list=Find<ListBox>(view,"GameList");
        Assert.Equal(3,list.Items.Count);
        var providers=Find<ComboBox>(view,"GameProvider");
        Assert.Equal(4,providers.Items.Count);
        providers.SelectedItem=providers.Items.Cast<object>().Single(x=>x.ToString()!.StartsWith("Steam (",StringComparison.Ordinal));
        Assert.Single(list.Items);
        Find<TextBox>(view,"GameSearch").Text="Gamma";Assert.Empty(list.Items);
        Find<TextBox>(view,"GameSearch").Text="";
        providers.SelectedIndex=0;Assert.Equal(3,list.Items.Count);
        Find<Button>(view,"GameFilteroff").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Single(list.Items);
        Find<Button>(view,"GameFilterall").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Find<TextBox>(view,"GameSearch").Text="Alpha";Assert.Single(list.Items);
        Find<TextBox>(view,"GameSearch").Text="";
        var headerPanel=Descendants<NativeGamesView.GameTablePanel>(Find<Border>(view,"GameTableHeader")).Single();
        list.SelectedIndex=0;
        view.UpdateLayout(); // no artificial window resize after selecting a row
        Assert.Equal("Ranked clips",Find<TextBlock>(view,"GameDetailRecording").Text);
        foreach(var rowPanel in Descendants<NativeGamesView.GameTablePanel>(list))
            Assert.Equal(headerPanel.ActualWidth,rowPanel.ActualWidth,1);
        Assert.Contains(Descendants<TextBlock>(list),cell=>AutomationProperties.GetAutomationId(cell)=="RecordingColumn"&&cell.Text=="Quality");
        var assignment=Find<ComboBox>(view,"GameProfileAssignment");
        Assert.DoesNotContain(assignment.Items.OfType<NativeGameProfileChoice>(),choice=>choice.ToString().Contains("fixture-profile",StringComparison.Ordinal));
        var apply=Find<Button>(view,"AssignProfile");
        Assert.False(apply.IsEnabled);
        assignment.SelectedItem=assignment.Items.OfType<NativeGameProfileChoice>().Single(choice=>choice.Preset?.Id=="balanced");
        Assert.Equal("Review…",apply.Content);
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains(new NativeGameCommand(NativeGameCommandKind.EditProfile,"a","balanced"),calls);
        Assert.False(apply.IsEnabled);
        Assert.Null(Assert.IsType<NativeGameProfileChoice>(assignment.SelectedItem).Preset);
        Find<Button>(view,"ToggleCapture").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains(calls,c=>c.Kind==NativeGameCommandKind.ToggleCapture&&c.Id=="a");
        Arrange(view,1440,900);
        var outdir=Environment.GetEnvironmentVariable("MUNINN_ENG_SCREENSHOTS");
        if(!string.IsNullOrWhiteSpace(outdir)&&Directory.Exists(outdir))
        {
            var bitmap=new RenderTargetBitmap(1440,900,96,96,PixelFormats.Pbgra32);
            bitmap.Render(view);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output=File.Create(Path.Combine(outdir,"games-wpf-fixture.png"));encoder.Save(output);
        }
        Arrange(view,900,620);Assert.Equal(3,list.Items.Count);
    });
    [Fact]
    public Task V22_row_record_switch_routes_exact_identity_and_waits_for_persisted_state()=>OnSta(()=>
    {
        var calls=new List<NativeGameCommand>();
        var view=new NativeGamesView(()=>{},()=>{},()=>{});
        foreach(var name in new[]{"Design","SettingsControls","GameStatusControls"})
            view.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/"+name+".xaml",UriKind.Relative)});
        NativeGameRow[] rows=[new("a","Alpha","Steam","Verified",true,true,null),new("b","Beta","GOG","Excluded",false,false,null)];
        bool fail=true;
        view.Bind(new NativeGameBindings(_=>null,c=>
        {
            calls.Add(c);
            if(fail)return Task.FromResult(new NativeGameActionResult(false,"Save failed"));
            rows=rows.Select(row=>row.Id==c.Id?row with{CaptureEnabled=!row.CaptureEnabled}:row).ToArray();
            view.Present(rows,"Fixture catalogue",false);
            return Task.FromResult(new NativeGameActionResult(true,"Saved"));
        },(_,_)=>Task.FromResult<ImageSource?>(null),()=>false));
        view.Present(rows,"Fixture catalogue",false);Arrange(view,1600,900);
        var a=Find<NativeGamesView.SwitchButton>(view,"GameRowRecord:a");
        var b=Find<NativeGamesView.SwitchButton>(view,"GameRowRecord:b");
        Assert.True(a.IsOn);Assert.False(b.IsOn);
        a.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.True(a.IsOn);Assert.False(b.IsOn);
        fail=false;b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Arrange(view,1600,900);
        Assert.True(b.IsOn);Assert.True(a.IsOn);
        Assert.Equal(new[]{new NativeGameCommand(NativeGameCommandKind.ToggleCapture,"a"),new NativeGameCommand(NativeGameCommandKind.ToggleCapture,"b")},calls);
        var full=NativeGamesView.GameTablePanel.Columns(708,false);
        Assert.Equal(7,full.Length);Assert.Equal(708,full.Sum()+60,6);
        Assert.True(full[1]>=140&&full[2]>=90&&full[3]>=120);
        Assert.Equal(72,full[5]);
        Arrange(view,900,680);
        Assert.True(Find<NativeGamesView.SwitchButton>(view,"GameRowRecord:b").IsEnabled);
    });

    [Fact]
    public Task Custom_roots_and_add_modes_route_independent_native_commands()=>OnSta(()=>
    {
        var calls=new List<NativeGameCommand>();
        var roots=new NativeGameRoot[]{new("fixture-root",@"C:\Fixture",true,true)};
        var view=new NativeGamesView(()=>{},()=>{},()=>{});
        foreach(var name in new[]{"Design","SettingsControls","GameStatusControls"})
            view.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/"+name+".xaml",UriKind.Relative)});
        view.Bind(new NativeGameBindings(_=>null,c=>
        {
            calls.Add(c);
            if(c.Kind==NativeGameCommandKind.RemoveRoot)roots=[];
            return Task.FromResult(new NativeGameActionResult(true,"OK"));
        },(_,_)=>Task.FromResult<ImageSource?>(null),()=>false){Roots=()=>roots});
        Arrange(view,1440,900);
        var scan=Find<Button>(view,"GameRootScan:fixture-root");
        foreach(MenuItem item in view.BuildAddMenu().Items)
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(new[]{NativeGameCommandKind.Add,NativeGameCommandKind.AddGameFolder,NativeGameCommandKind.AddSourceRoot},calls.Select(c=>c.Kind));
        Assert.Same(scan,Find<Button>(view,"GameRootScan:fixture-root"));
        scan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(NativeGameCommandKind.RefreshRoot,calls.Last().Kind);
        Find<Button>(view,"GameRootRemove:fixture-root").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(NativeGameCommandKind.RemoveRoot,calls.Last().Kind);
        Assert.Equal("fixture-root",calls.Last().Id);
        Arrange(view,1440,900);
        Assert.DoesNotContain(Descendants<Button>(view),b=>AutomationProperties.GetAutomationId(b)=="GameRootRemove:fixture-root");
    });
    [Fact]
    public Task Root_switch_uses_persisted_projection_and_keeps_controls_stable_on_failure()=>OnSta(()=>
    {
        var calls=new List<NativeGameCommand>();
        var roots=new NativeGameRoot[]{new("wide",@"C:\Collection",true,true),new("excluded",@"C:\Excluded",false,false){Excluded=true}};
        bool fail=false;
        var view=new NativeGamesView(()=>{},()=>{},()=>{});
        foreach(var name in new[]{"Design","SettingsControls","GameStatusControls"})
            view.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/"+name+".xaml",UriKind.Relative)});
        view.Bind(new NativeGameBindings(_=>null,c=>
        {
            calls.Add(c);
            if(fail)return Task.FromResult(new NativeGameActionResult(false,"Save failed"));
            if(c.Kind==NativeGameCommandKind.SetRootEnabled)
                roots=roots.Select(r=>r.Key==c.Id?r with{Enabled=bool.Parse(c.Value!)}:r).ToArray();
            return Task.FromResult(new NativeGameActionResult(true,"OK"));
        },(_,_)=>Task.FromResult<ImageSource?>(null),()=>false){Roots=()=>roots});
        Arrange(view,1440,900);
        var toggle=Find<NativeGamesView.SwitchButton>(view,"GameRootEnable:wide");
        var scan=Find<Button>(view,"GameRootScan:wide");
        var denied=Find<NativeGamesView.SwitchButton>(view,"GameRootEnable:excluded");
        Assert.True(toggle.IsOn);Assert.True(scan.IsEnabled);Assert.False(denied.IsEnabled);
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(new NativeGameCommand(NativeGameCommandKind.SetRootEnabled,"wide","False"),Assert.Single(calls));
        Assert.False(toggle.IsOn);Assert.False(scan.IsEnabled);
        Assert.Same(toggle,Find<NativeGamesView.SwitchButton>(view,"GameRootEnable:wide"));
        Assert.Same(scan,Find<Button>(view,"GameRootScan:wide"));
        fail=true;toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(toggle.IsOn);Assert.False(scan.IsEnabled);
        fail=false;toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(toggle.IsOn);Assert.True(scan.IsEnabled);
        Assert.Equal(3,calls.Count);Assert.All(calls,c=>Assert.Equal("wide",c.Id));
    });

    [Fact]
    public Task Store_tiles_have_real_logos_and_independent_refresh_commands()=>OnSta(()=>
    {
        var calls=new List<NativeGameCommand>();
        var view=new NativeGamesView(()=>{},()=>{},()=>{});
        foreach(var name in new[]{"Design","SettingsControls","GameStatusControls"})
            view.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/"+name+".xaml",UriKind.Relative)});
        view.Bind(new NativeGameBindings(_=>null,c=>{calls.Add(c);return Task.FromResult(new NativeGameActionResult(true,"OK"));},(_,_)=>Task.FromResult<ImageSource?>(null),()=>false)
        {Sources=()=>[new("Steam","Steam",true),new("Epic","Epic Games",false),new("Origin","Origin",false,false)]});
        Arrange(view,1440,900);
        var steam=Find<System.Windows.Controls.Primitives.ToggleButton>(view,"GameStoreSteam");
        Assert.True(steam.IsChecked);Assert.True(steam.IsEnabled);
        Assert.NotNull(Descendants<System.Windows.Shapes.Path>(steam).Single().Data);
        Assert.False(Find<System.Windows.Controls.Primitives.ToggleButton>(view,"GameStoreOrigin").IsEnabled);
        Assert.False(Find<Button>(view,"GameStoreRefresh:Epic").IsEnabled);
        Find<Button>(view,"GameStoreRefresh:Steam").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains(calls,c=>c.Kind==NativeGameCommandKind.RefreshProvider&&c.Id=="Steam");
        Assert.DoesNotContain(calls,c=>c.Kind==NativeGameCommandKind.SetProvider);
    });
    [Fact]
    public Task Store_filter_and_discovery_state_are_independent_and_tiles_stay_in_place()=>OnSta(()=>
    {
        var calls=new List<NativeGameCommand>();
        var sources=new NativeGameSource[]{new("Steam","Steam",true),new("Epic","Epic Games",false),new("Origin","Origin",false,false)};
        var view=new NativeGamesView(()=>{},()=>{},()=>{});
        foreach(var name in new[]{"Design","SettingsControls","GameStatusControls"})
            view.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/"+name+".xaml",UriKind.Relative)});
        view.Bind(new NativeGameBindings(_=>null,c=>
        {
            calls.Add(c);
            if(c.Kind==NativeGameCommandKind.SetProvider)
                sources=sources.Select(s=>s.Id==c.Id?s with { Enabled=bool.Parse(c.Value!) }:s).ToArray();
            if(c.Kind==NativeGameCommandKind.SetAllProviders)
                sources=sources.Select(s=>s.Supported?s with { Enabled=bool.Parse(c.Value!) }:s).ToArray();
            return Task.FromResult(new NativeGameActionResult(true,"OK"));
        },(_,_)=>Task.FromResult<ImageSource?>(null),()=>false){Sources=()=>sources});
        view.Present([new("a","Alpha","Steam","Verified",true,true,null),new("b","Beta","Epic","Verified",true,true,null)],"Fixture catalogue",false);
        Arrange(view,1440,620);
        var steam=Find<System.Windows.Controls.Primitives.ToggleButton>(view,"GameStoreSteam");
        var epic=Find<System.Windows.Controls.Primitives.ToggleButton>(view,"GameStoreEpic");
        var steamPos=steam.TranslatePoint(new Point(),view);var steamSize=steam.RenderSize;
        var epicPos=epic.TranslatePoint(new Point(),view);
        Assert.True(epicPos.X>steamPos.X);Assert.InRange(Math.Abs(epicPos.Y-steamPos.Y),0,1);
        Find<Button>(view,"GameSourceFilterEpic").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Single(Find<ListBox>(view,"GameList").Items);
        Assert.Empty(calls);Assert.False(epic.IsChecked);
        epic.IsChecked=true;epic.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Arrange(view,1440,620);
        Assert.Single(calls);Assert.Equal(NativeGameCommandKind.SetProvider,calls[0].Kind);
        Assert.Equal("Epic",calls[0].Id);Assert.True(epic.IsChecked);
        Assert.Single(Find<ListBox>(view,"GameList").Items);
        Assert.Same(steam,Find<System.Windows.Controls.Primitives.ToggleButton>(view,"GameStoreSteam"));
        Assert.Same(epic,Find<System.Windows.Controls.Primitives.ToggleButton>(view,"GameStoreEpic"));
        Assert.Equal(steamSize,steam.RenderSize);Assert.Equal(steamPos,steam.TranslatePoint(new Point(),view));
        Find<Button>(view,"GameSourceFilterOrigin").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Empty(Find<ListBox>(view,"GameList").Items);
        Assert.Single(calls);
        Find<Button>(view,"GameSourceFilterAll").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(2,Find<ListBox>(view,"GameList").Items.Count);
        Assert.True(epic.IsChecked);Assert.Single(calls);
        var filter=Find<Button>(view,"GameSourceFilterEpic");
        filter.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Single(Find<ListBox>(view,"GameList").Items);
        filter.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(2,Find<ListBox>(view,"GameList").Items.Count);
        filter.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var collapse=Find<Button>(view,"GameStoresCollapse");
        collapse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Arrange(view,1440,620);
        Assert.Equal(Visibility.Visible,Find<Border>(view,"GameActiveSourceFilter").Visibility);
        Assert.Single(Find<ListBox>(view,"GameList").Items);
        Assert.Single(calls);
        collapse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Arrange(view,1440,620);
        Assert.Same(steam,Find<System.Windows.Controls.Primitives.ToggleButton>(view,"GameStoreSteam"));
        Find<Button>(view,"GameStoresDisableAll").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(NativeGameCommandKind.SetAllProviders,calls.Last().Kind);
        Assert.False(steam.IsChecked);Assert.False(epic.IsChecked);
        Assert.Single(Find<ListBox>(view,"GameList").Items);
        Find<Button>(view,"GameStoresEnableAll").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(3,calls.Count);
        Assert.True(steam.IsChecked);Assert.True(epic.IsChecked);
        Assert.False(sources.Single(x=>x.Id=="Origin").Enabled);
        Assert.Single(Find<ListBox>(view,"GameList").Items);
    });

    [Theory]
    [InlineData(1440)]
    [InlineData(844)]
    [InlineData(620)]
    public Task Header_and_discovery_controls_fit_and_toggle_centres_on_bar(double width)=>OnSta(()=>
    {
        var view=new NativeGamesView(()=>{},()=>{},()=>{});
        foreach(var name in new[]{"Design","SettingsControls","GameStatusControls"})
            view.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/"+name+".xaml",UriKind.Relative)});
        view.Present([new("a","Alpha","Steam","Verified",true,true,null)],"Checking installed games and additional folders with a long discovery status that can wrap.",false);
        Arrange(view,width,900);
        var header=Find<Grid>(view,"GameWorkspaceHeader");
        var bar=Find<Border>(view,"GameDiscoveryBar");
        var toggle=Find<System.Windows.Controls.Primitives.ToggleButton>(view,"GameAutoScan");
        var search=Find<TextBox>(view,"GameSearch");
        foreach(var id in new[]{"GameSidebarToggle","ScanGames","PauseGames","RefreshGames","AddGame"})
        {
            var b=Find<Button>(view,id);var p=b.TranslatePoint(new Point(),header);
            Assert.InRange(p.X,0,header.ActualWidth-b.ActualWidth+1);
            Assert.InRange(p.Y,0,header.ActualHeight-b.ActualHeight+1);
        }
        var center=toggle.TranslatePoint(new Point(toggle.ActualWidth/2,toggle.ActualHeight/2),bar);
        Assert.InRange(center.Y,bar.ActualHeight/2-1,bar.ActualHeight/2+1);
        var searchPos=search.TranslatePoint(new Point(),bar);
        Assert.InRange(searchPos.X,0,bar.ActualWidth-search.ActualWidth+1);
        Assert.InRange(searchPos.Y,0,bar.ActualHeight-search.ActualHeight+1);
    });

    [Theory]
    [InlineData(1372,860,248,1020,0)]
    [InlineData(1204,752,248,852,0)]
    [InlineData(1032,720,0,680,0)]
    [InlineData(844,660,0,494,8)]
    public Task Native_games_matches_canonical_sidebar_cards_and_selected_detail(
        double width,double height,double sidebarWidth,double detailX,double detailOffset)=>OnSta(()=>
    {
        var view=new NativeGamesView(()=>{},()=>{},()=>{});
        foreach(var name in new[]{"Design","SettingsControls","GameStatusControls"})
            view.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/"+name+".xaml",UriKind.Relative)});
        view.Bind(new(id=>new(id,true,null,[],[],false),
            _=>Task.FromResult(new NativeGameActionResult(true,"Fixture callback completed")),(_,_)=>Task.FromResult<ImageSource?>(null),()=>false));
        view.Present([new("a","Alpha Arena","Steam","Verified",true,true,null)],"Fixture catalogue",false);
        Arrange(view,width,height);
        Find<ListBox>(view,"GameList").SelectedIndex=0;Arrange(view,width,height);
        var sidebar=Find<Border>(view,"GameSidebar");
        if(sidebarWidth==0)Assert.Equal(Visibility.Collapsed,sidebar.Visibility);
        else Assert.InRange(sidebar.ActualWidth,sidebarWidth-1,sidebarWidth+1);
        var first=Find<Border>(view,"DiscordAppCard");
        Assert.DoesNotContain(Descendants<Border>(view),card=>AutomationProperties.GetAutomationId(card)=="DesktopAppCard");
        var firstPos=first.TranslatePoint(new Point(),view);
        Assert.InRange(firstPos.X,sidebarWidth+19,sidebarWidth+21);
        Assert.InRange(first.ActualWidth,519,521);
        var detail=Find<Border>(view,"GameDetailsPanel");
        var pos=detail.TranslatePoint(new Point(),view);
        Assert.InRange(pos.X,detailX-1,detailX+1);
        Assert.InRange(pos.Y,52+detailOffset-1,52+detailOffset+1);
        Assert.InRange(detail.ActualWidth,339,341);
    });

    [Theory]
    [InlineData(1600)]
    [InlineData(1372)]
    [InlineData(1032)]
    [InlineData(844)]
    public Task Game_columns_reflow_on_detail_selection_without_outer_resize(double width)=>OnSta(()=>
    {
        var view=new NativeGamesView(()=>{},()=>{},()=>{});
        foreach(var name in new[]{"Design","SettingsControls","GameStatusControls"})
            view.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/"+name+".xaml",UriKind.Relative)});
        view.Bind(new NativeGameBindings(id=>new(id,true,null,[],[],false),
            _=>Task.FromResult(new NativeGameActionResult(true,"Fixture callback completed")),(_,_)=>Task.FromResult<ImageSource?>(null),()=>false));
        view.Present([new("a","Alpha Arena","Steam","Verified",true,true,null),
            new("b","Beta","GOG","Excluded",false,false,null)],"Fixture catalogue",false);
        Arrange(view,width,1000);
        var list=Find<ListBox>(view,"GameList");
        var header=Descendants<NativeGamesView.GameTablePanel>(Find<Border>(view,"GameTableHeader")).Single();
        void CheckColumns()
        {
            view.UpdateLayout();
            var rows=Descendants<NativeGamesView.GameTablePanel>(list).ToArray();
            Assert.NotEmpty(rows);
            foreach(var row in rows)
            {
                Assert.Equal(header.Compact,row.Compact);
                Assert.InRange(Math.Abs(header.ActualWidth-row.ActualWidth),0,1);
                var headerOrigin=header.TranslatePoint(new Point(),view);
                var rowOrigin=row.TranslatePoint(new Point(),view);
                Assert.InRange(Math.Abs(headerOrigin.X-rowOrigin.X),0,1);
                for(int i=0;i<header.Children.Count;i++)
                {
                    var h=header.Children[i];var c=row.Children[i];
                    Assert.Equal(h.Visibility==Visibility.Collapsed,c.Visibility==Visibility.Collapsed);
                    if(h.Visibility==Visibility.Collapsed)continue;
                    var hs=System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot((FrameworkElement)h);
                    var cs=System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot((FrameworkElement)c);
                    Assert.InRange(Math.Abs((headerOrigin.X+hs.X)-(rowOrigin.X+cs.X)),0,1);
                    Assert.InRange(Math.Abs(hs.Width-cs.Width),0,1);
                }
            }
        }
        CheckColumns();
        double original=header.ActualWidth;
        list.SelectedIndex=0;CheckColumns();
        if(width>=1032)Assert.True(header.ActualWidth<original);
        list.SelectedIndex=1;CheckColumns();
        Find<Button>(view,"CloseGameDetails").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CheckColumns();
        Assert.InRange(Math.Abs(header.ActualWidth-original),0,1);
        Arrange(view,width-80,1000);CheckColumns();
        Arrange(view,width,1000);CheckColumns();
    });

    [Fact]
    public async Task Artwork_override_persists_and_reset_is_stable()
    {
        var dir=Directory.CreateTempSubdirectory("muninn-artwork-");
        try
        {
            string image=Path.Combine(dir.FullName,"icon.png");
            await OnSta(()=>{
                var bitmap=BitmapSource.Create(128,64,96,96,PixelFormats.Bgra32,null,new byte[128*64*4],128*4);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
                using var f=File.Create(image);png.Save(f);
            });
            var entry=new CatalogEntry("fixture:1","Fixture",CatalogSource.Manual,[],[],new());
            var service=new NativeGameArtwork(dir.FullName,false);
            await service.SetAsync(entry,image,CancellationToken.None);
            Assert.True(service.HasOverride(entry));
            var loaded=new NativeGameArtwork(dir.FullName,false);
            Assert.True(loaded.HasOverride(entry));
            var source=Assert.IsAssignableFrom<BitmapSource>(await loaded.GetAsync(entry,64,CancellationToken.None));
            Assert.True(source.IsFrozen);Assert.InRange(source.PixelWidth,1,64);
            var detail=Assert.IsAssignableFrom<BitmapSource>(await loaded.GetAsync(entry,320,CancellationToken.None));
            Assert.True(detail.IsFrozen);Assert.Equal(128,detail.PixelWidth);Assert.Equal(64,detail.PixelHeight);
            await loaded.SetAsync(entry,null,CancellationToken.None);
            Assert.False(new NativeGameArtwork(dir.FullName,false).HasOverride(entry));
            var preview=new NativeGameArtwork(dir.FullName,true);
            await preview.SetAsync(entry,image,CancellationToken.None);
            Assert.True(preview.HasOverride(entry));Assert.False(new NativeGameArtwork(dir.FullName,false).HasOverride(entry));
            var doc=Path.Combine(dir.FullName,"native-game-artwork-v1.json");
            await File.WriteAllTextAsync(doc,"{bad");
            var invalid=new NativeGameArtwork(dir.FullName,false);
            await Assert.ThrowsAsync<IOException>(()=>invalid.SetAsync(entry,null,CancellationToken.None));
            Assert.Equal("{bad",await File.ReadAllTextAsync(doc));
        }
        finally{dir.Delete(true);}
    }
}
