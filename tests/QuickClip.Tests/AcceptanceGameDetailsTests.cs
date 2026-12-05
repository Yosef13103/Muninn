using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QuickClip.Discovery;
using QuickClip.NativeUi;
using QuickClip.Themes;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class AcceptanceGameDetailsTests
{
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    private static IEnumerable<T> Tree<T>(DependencyObject n) where T:DependencyObject
    {
        if(n is T t)yield return t;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(n);i++)
            foreach(var c in Tree<T>(VisualTreeHelper.GetChild(n,i)))yield return c;
    }
    private static T Find<T>(DependencyObject root,string id) where T:FrameworkElement=>
        Tree<T>(root).First(e=>AutomationProperties.GetAutomationId(e)==id);
    private static Rect Bounds(FrameworkElement e,Visual root)=>e.TransformToAncestor(root).TransformBounds(new Rect(0,0,e.ActualWidth,e.ActualHeight));
    private static void Arrange(FrameworkElement root,double w,double h)
    {root.Measure(new Size(w,h));root.Arrange(new Rect(0,0,w,h));root.UpdateLayout();}
    private static void Field(NativeWindow w,string name,object value)=>typeof(NativeWindow).GetField(name,Private)!.SetValue(w,value);
    private static void Call(NativeWindow w,string name,params object[] args)=>typeof(NativeWindow).GetMethod(name,Private)!.Invoke(w,args);
    private static NativeGamesView Create(NativeWindow? theme=null)
    {
        var v=new NativeGamesView(()=>{},()=>{},()=>{});
        foreach(var name in new[]{"Design","SettingsControls","GameStatusControls"})
            v.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/"+name+".xaml",UriKind.Relative)});
        if(theme!=null)foreach(var key in new[]{"Frame","Side","Panel","Raised","Raised2","Press","Sunken","Line","Line2","Fg1","Fg2","Fg3","Accent","AccentHover","AccentPressed","AccentFg","AccentTint","AccentLine","OnAccent","Ok","Warn","Err","Skel","Viewer","UiFont","MonoFont"})
            if(theme.TryFindResource(key) is {} value)v.Resources[key]=value;
        if(theme!=null)v.Background=(Brush)theme.FindResource("Panel");return v;
    }
    private static NativeGameRow[] Rows()=>[
        new("a","Alpha Arena","Steam","Ready to record",true,true,null),
        new("b","Beta and a very long catalogue name that must fit","Epic","Needs attention",true,false,"Verify the exact executable."),
        new("c","Custom title","Manual","Not recorded",false,false,null)];
    private static NativeGameDetails Details(string id)=>new(id,id=="c",id=="a"?"fixture-profile":null,
        [new("fixture-profile","Ranked clips"),new("second-fixture-profile","Long recording profile for this specific game")],
        [new(@"F:\Fixture\LongGameInstall\Bin\Win64\Game.exe","Game.exe",false,false,true){Approved=true},
         new(@"F:\Fixture\Launch\Launcher.exe","Launcher.exe",false,true,true){CanApprove=true}],id=="a");
    private static BitmapSource Artwork(int w,int h,byte tint=80)
    {
        var p=new byte[w*h*4];
        for(int y=0;y<h;y++)for(int x=0;x<w;x++)
        {
            int i=(y*w+x)*4;bool stripe=(x/Math.Max(1,w/8)+y/Math.Max(1,h/5))%2==0;
            p[i]=(byte)(stripe?40:210);p[i+1]=(byte)(stripe?170:50);p[i+2]=tint;p[i+3]=255;
        }
        var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,p,w*4);b.Freeze();return b;
    }
    private static void Save(BitmapSource bitmap,string path)
    {
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
        using var f=File.Create(path);png.Save(f);
    }
    private static void Capture(FrameworkElement root,string name)
    {
        if(Environment.GetEnvironmentVariable("MUNINN_ENG_SCREENSHOTS") is not {Length:>0} output)return;
        var b=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth),(int)Math.Ceiling(root.ActualHeight),96,96,PixelFormats.Pbgra32);
        b.Render(root);Save(b,Path.Combine(output,name));
    }
    private static NativeGamesView.Row Select(NativeGamesView v,string id)
    {
        var list=Find<ListBox>(v,"GameList");
        var row=list.Items.Cast<NativeGamesView.Row>().Single(r=>r.Id==id);
        list.SelectedItem=row;return row;
    }
    private static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task Drain()=>await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);


    [Fact]
    public Task Discord_settings_is_visible_only_with_real_host_callback_and_independent_of_toggle()=>NativeOverlayTests.Sta(()=>{
        var v=Create();int opened=0;var calls=new List<NativeGameCommand>();
        v.Bind(new(Details,c=>{calls.Add(c);return Task.FromResult(new NativeGameActionResult(true,"OK"));},(_,_)=>Task.FromResult<ImageSource?>(null),()=>true));
        v.Present(Rows(),"Fixture",false);Arrange(v,844,580);
        var b=Find<Button>(v,"GameDiscordSettings");
        Assert.Equal(Visibility.Collapsed,b.Visibility);
        v.BindDiscordSettings(()=>opened++);Arrange(v,844,580);
        var card=Find<Border>(v,"DiscordAppCard");var toggle=Find<ToggleButton>(v,"GameDiscordCapture");
        Assert.Equal(Visibility.Visible,b.Visibility);Assert.True(b.IsEnabled);Assert.True(b.BorderThickness.Left>=1);
        Assert.True(Bounds(card,v).Contains(Bounds(b,v)));Assert.False(Bounds(toggle,v).IntersectsWith(Bounds(b,v)));
        Click(b);Assert.Equal(1,opened);Assert.Empty(calls);
        v.BindDiscordSettings(null);Assert.Equal(Visibility.Collapsed,b.Visibility);Assert.False(b.IsEnabled);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Preferred_artwork_fallback_and_invalidation_do_not_publish_stale_selection()=>NativeOverlayTests.Sta(async()=>{
        var v=Create();
        var rowRequests=new List<(string Id,CancellationToken Token,TaskCompletionSource<ImageSource?> Result)>();
        var detailRequests=new List<(string Id,CancellationToken Token,TaskCompletionSource<ImageSource?> Result)>();
        Task<ImageSource?> Request(List<(string Id,CancellationToken Token,TaskCompletionSource<ImageSource?> Result)> target,string id,CancellationToken ct)
        {
            var result=new TaskCompletionSource<ImageSource?>();target.Add((id,ct,result));return result.Task;
        }
        v.Bind(new(Details,_=>Task.FromResult(new NativeGameActionResult(true,"Fixture OK")),(id,ct)=>Request(rowRequests,id,ct),()=>true)
            {DetailArtwork=(id,ct)=>Request(detailRequests,id,ct)});
        v.Present(Rows(),"Fixture catalogue",false);Arrange(v,1372,860);
        Select(v,"a");Arrange(v,1372,860);
        var image=Find<Image>(v,"GameDetailArtwork");
        Assert.Null(image.Source);
        var aDetail=detailRequests.Last(x=>x.Id=="a");
        aDetail.Result.SetResult(null);await Drain();
        var aRow=rowRequests.Last(x=>x.Id=="a");var low=Artwork(48,24);
        aRow.Result.SetResult(low);await Drain();Assert.Same(low,image.Source);
        Arrange(v,1372,860);Assert.InRange(image.ActualWidth,47,49);Assert.InRange(image.ActualHeight,23,25);
        // Invalidate via actual ChooseArtwork command. Old image clears before replacement.
        Click(Find<Button>(v,"ChooseArtwork"));await Drain();Arrange(v,1372,860);
        Assert.Null(image.Source);
        var newDetail=detailRequests.Last(x=>x.Id=="a");
        Assert.NotSame(aDetail.Result,newDetail.Result);
        var high=Artwork(320,160,190);newDetail.Result.SetResult(high);await Drain();
        Assert.Same(high,image.Source);
        var freshRow=rowRequests.Last(x=>x.Id=="a");freshRow.Result.SetResult(Artwork(80,40));await Drain();
        Assert.Same(high,image.Source);
        // A request is cancelled when selecting B; a late A completion cannot overwrite B.
        Click(Find<Button>(v,"ResetArtwork"));await Drain();
        var stale=detailRequests.Last(x=>x.Id=="a");
        Select(v,"b");Arrange(v,1372,860);Assert.True(stale.Token.IsCancellationRequested);
        var bDetail=detailRequests.Last(x=>x.Id=="b");
        bDetail.Result.SetException(new IOException("Fixture decode error"));await Drain();
        var bRow=rowRequests.Last(x=>x.Id=="b");var bImage=Artwork(80,80,220);
        bRow.Result.SetResult(bImage);await Drain();
        stale.Result.SetResult(high);await Drain();
        Assert.Same(bImage,image.Source);
        Assert.Equal(Rows()[1].Name,Find<TextBlock>(v,"GameDetailName").Text);
        // Complete any outstanding row requests, avoiding an abandoned async fixture.
        foreach(var item in rowRequests.Concat(detailRequests))item.Result.TrySetResult(null);
        await Drain();
    });

    [Fact]
    public Task Actual_decoder_supplies_larger_detail_asset_without_upscaling_small_sources()=>NativeOverlayTests.Sta(async()=>{
        var dir=Directory.CreateTempSubdirectory("muninn-gm09-");
        try
        {
            var path=Path.Combine(dir.FullName,"generated.png");
            Save(Artwork(640,320),path);
            var service=new NativeGameArtwork(dir.FullName,true);
            var entry=new CatalogEntry("fixture:details","Fixture",CatalogSource.Manual,[],[],new());
            await service.SetAsync(entry,path,CancellationToken.None);
            var thumb=Assert.IsAssignableFrom<BitmapSource>(await service.GetAsync(entry,80,CancellationToken.None));
            var large=Assert.IsAssignableFrom<BitmapSource>(await service.GetAsync(entry,320,CancellationToken.None));
            Assert.Equal((80,40),(thumb.PixelWidth,thumb.PixelHeight));
            Assert.Equal((320,160),(large.PixelWidth,large.PixelHeight));
            Assert.True(thumb.IsFrozen&&large.IsFrozen);
            var v=Create();v.Bind(new(Details,_=>Task.FromResult(new NativeGameActionResult(true,"OK")),(_,_)=>Task.FromResult<ImageSource?>(thumb),()=>true)
                {DetailArtwork=(_,_)=>Task.FromResult<ImageSource?>(large)});
            v.Present(Rows(),"Fixture",false);Arrange(v,1372,860);Select(v,"a");Arrange(v,1372,860);
            var image=Find<Image>(v,"GameDetailArtwork");Assert.Same(large,image.Source);
            Assert.Equal(Stretch.Uniform,image.Stretch);Assert.Equal(StretchDirection.DownOnly,image.StretchDirection);
            Assert.InRange(image.ActualWidth,79,81);Assert.InRange(image.ActualHeight,39,41);
            var smallPath=Path.Combine(dir.FullName,"small.png");Save(Artwork(24,12),smallPath);
            await service.SetAsync(entry,smallPath,CancellationToken.None);
            var small=Assert.IsAssignableFrom<BitmapSource>(await service.GetAsync(entry,320,CancellationToken.None));
            Assert.Equal((24,12),(small.PixelWidth,small.PixelHeight));
        }
        finally{dir.Delete(true);}
    });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Onyx")]
    [InlineData("Light")]
    [InlineData("Custom")]
    public Task Representative_games_details_and_gallery_shell_render_with_real_layout(string theme)=>NativeOverlayTests.Sta(async()=>{
        var window=new NativeWindow();
        try
        {
            if(theme=="Custom")foreach(var (key,brush) in NativeThemePreferences.BrushesFor(new ThemeDocument("Fixture",ThemePalette.Get(ThemeChoice.Slate))))window.Resources[key]=brush;
            else Call(window,"SetTheme",theme);
            var root=(FrameworkElement)window.Content;
            var v=Create(window);var calls=new List<NativeGameCommand>();var low=Artwork(80,40);var high=Artwork(320,160);
            v.Bind(new(Details,c=>{calls.Add(c);return Task.FromResult(new NativeGameActionResult(true,"Fixture completed"));},(_,_)=>Task.FromResult<ImageSource?>(low),()=>true)
                {DetailArtwork=(id,_)=>Task.FromResult<ImageSource?>(id=="a"?high:null),
                 Sources=()=>[new("Steam","Steam",true),new("Epic","Epic Games",false),new("Gog","GOG",true),new("Xbox","Xbox",false)],
                 ProfileLabels=()=>new Dictionary<string,string>{{"a","Ranked clips"},{"b","Global settings"},{"c","Global settings"}}});
            v.Present(Rows(),"Fixture catalogue",false);
            var clips=Enumerable.Range(0,12).Select(i=>new ClipDto("fixture-"+i,"Fixture clip "+(i+1),"Alpha Arena",DateTimeOffset.UtcNow.AddDays(-2).ToString("o"),15,12000000,i==1,false,["fixture"],null){FileCreatedAtUtc=DateTime.UtcNow.AddDays(-2)}).ToArray();
            Field(window,"libraryReady",true);Field(window,"loading",false);Field(window,"clips",clips);Field(window,"total",clips.Length);
            var measurements=new List<string>();
            foreach(var (w,h) in new[]{(1280d,800d),(1600d,1000d),(1920d,1080d),(900d,620d)})
            {
                window.Width=w;window.Height=h;Call(window,"ApplyViewport",false);Arrange(root,w,h);
                var title=(FrameworkElement)window.FindName("TitleBar");var actions=(FrameworkElement)window.FindName("TitleActions");var search=(FrameworkElement)window.FindName("SearchLane");
                if(search.Visibility==Visibility.Visible)Assert.True(Bounds(search,title).Right<=Bounds(actions,title).Left-8);
                var gallery=(ListBox)window.FindName("GalleryList");Assert.NotEmpty(gallery.Items);
                var header=(FrameworkElement)window.FindName("GalleryHeader");
                var headingBounds=Bounds((FrameworkElement)window.FindName("Heading"),header);
                var actionBounds=Bounds((FrameworkElement)window.FindName("GalleryActions"),header);
                var headerGeometry=$"{theme} {w}x{h}: header={header.ActualWidth}x{header.ActualHeight}, heading={headingBounds}, actions={actionBounds}";
                foreach(var bounds in new[]{headingBounds,actionBounds})
                {
                    Assert.True(bounds.Width>0&&bounds.Height>0,headerGeometry);
                    Assert.True(bounds.Left>=-1&&bounds.Top>=-1&&bounds.Right<=header.ActualWidth+1&&bounds.Bottom<=header.ActualHeight+1,headerGeometry);
                }
                Assert.True(headingBounds.Right<=actionBounds.Left+1||headingBounds.Bottom<=actionBounds.Top+1,headerGeometry);
                // Insert deterministic synthetic poster paint into real gallery cards. No live media or owner paths.
                var opens=Tree<Button>(gallery).Where(b=>AutomationProperties.GetAutomationId(b).StartsWith("Clipfixture-",StringComparison.Ordinal)&&b.Content is System.Windows.Shapes.Rectangle).ToArray();
                Assert.NotEmpty(opens);
                foreach(var open in opens)
                {
                    var poster=(System.Windows.Shapes.Rectangle)open.Content;
                    poster.Fill=new ImageBrush(high){Stretch=Stretch.UniformToFill};poster.InvalidateVisual();
                }
                root.UpdateLayout();await Drain();
                if(w>=1280)Capture(root,$"gallery-{theme}-{w}.png");
                Arrange(v,w-(w<=950?56:68),h-40);Select(v,"a");Arrange(v,w-(w<=950?56:68),h-40);
                var panel=Find<Border>(v,"GameDetailsPanel");var art=Find<Border>(panel,"GameDetailArtworkTile");
                var state=Find<ContentControl>(panel,"GameDetailState");var profile=Find<ComboBox>(panel,"GameProfileAssignment");
                var show=Find<Button>(panel,"ShowClips");var exe=Find<StackPanel>(panel,"GameDetailExecutables");
                Assert.InRange(panel.ActualWidth,339,341);Assert.InRange(art.ActualWidth,79,81);
                Assert.True(Bounds(profile,panel).Right<=panel.ActualWidth-10);
                Assert.True(Bounds(show,panel).Bottom<Bounds(exe,panel).Top);
                Assert.True(Bounds(show,panel).Bottom<=panel.ActualHeight);
                Assert.True(show.BorderThickness.Left>=1&&show.ActualHeight>=24);
                Assert.Equal("Ready",state.Content);
                var name=Find<TextBlock>(panel,"GameDetailName");
                Assert.True(Bounds(name,panel).Left>=Bounds(art,panel).Right+8);
                Assert.True(Bounds(name,panel).Right<=Bounds(Find<Button>(panel,"CloseGameDetails"),panel).Left+1);
                Assert.InRange(Find<ToggleButton>(v,"GameStoreSteam").ActualHeight,47,49);
                measurements.Add($"{theme} {w}x{h} gallery header={header.ActualWidth:F1} titleSearch={Bounds(search,title)} titleActions={Bounds(actions,title)} detail={Bounds(panel,v)} art={Bounds(art,panel)} profile={Bounds(profile,panel)} show={Bounds(show,panel)} executables={Bounds(exe,panel)}");
                if(w>=1280)Capture(v,$"games-{theme}-{w}.png");
                else Capture(v,$"games-{theme}-narrow.png");
            }
            // Actual routed commands retain identity/payload with reordered controls.
            var selected=Find<ComboBox>(v,"GameProfileAssignment");selected.SelectedIndex=2;
            Click(Find<Button>(v,"AssignProfile"));
            Assert.Contains(calls,c=>c.Kind==NativeGameCommandKind.AssignProfile&&c.Id=="a"&&c.Value=="second-fixture-profile");
            Click(Find<Button>(v,"ShowClips"));Assert.Contains(calls,c=>c.Kind==NativeGameCommandKind.ShowClips&&c.Id=="a");
            Click(Find<Button>(v,"ToggleLauncher"));Assert.Contains(calls,c=>c.Kind==NativeGameCommandKind.ToggleLauncher&&c.Id=="a"&&c.Value==Details("a").Executables[0].Path);
            Select(v,"c");Arrange(v,1532,960);
            var manual=Find<Border>(v,"GameDetailsPanel");
            Assert.True(Bounds(Find<FrameworkElement>(manual,"GameDetailRemoval"),manual).Top>Bounds(Find<FrameworkElement>(manual,"GameDetailActions"),manual).Bottom);
            Capture(v,$"games-{theme}-manual.png");
            if(Environment.GetEnvironmentVariable("MUNINN_ENG_SCREENSHOTS") is {Length:>0} evidence)File.WriteAllLines(Path.Combine(evidence,$"geometry-{theme}.txt"),measurements);
        }
        finally{Call(window,"DisposeWindow");}

    });
}
