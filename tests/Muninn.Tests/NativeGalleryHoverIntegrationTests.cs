using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rectangle=System.Windows.Shapes.Rectangle;
using Muninn.NativeUi;
using Muninn.Web;
using Xunit.Abstractions;

namespace Muninn.Tests;

// These fixtures replace process-wide library settings; exclude parallel collections.
[Collection("Exclusive routing settings file")]
public sealed class NativeGalleryHoverIntegrationTests(ITestOutputHelper output)
{
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    private static object? Field(object o,string name)=>o.GetType().GetField(name,Private)!.GetValue(o);
    private static object? Call(NativeWindow w,string name,params object?[] args)=>
        typeof(NativeWindow).GetMethod(name,Private)!.Invoke(w,args);
    private static T Find<T>(DependencyObject root,string id) where T:FrameworkElement
    {
        if(root is T value&&AutomationProperties.GetAutomationId(value)==id)return value;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var found=TryFind<T>(VisualTreeHelper.GetChild(root,i),id);
            if(found!=null)return found;
        }
        throw new InvalidOperationException("Missing "+id);
    }
    private static T? TryFind<T>(DependencyObject root,string id) where T:FrameworkElement
    {
        if(root is T value&&AutomationProperties.GetAutomationId(value)==id)return value;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            if(TryFind<T>(VisualTreeHelper.GetChild(root,i),id) is {} found)return found;
        return null;
    }
    private static async Task Wait(Func<bool> condition,string label)
    {
        var clock=Stopwatch.StartNew();
        while(!condition()&&clock.ElapsedMilliseconds<5000)await Task.Delay(25);
        Assert.True(condition(),label);
    }
    private static bool Locked(string path)
    {
        try{using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None);return false;}
        catch(IOException e)when((e.HResult&0xffff)==32){return true;}
    }

    [Fact]
    public Task Real_card_decoding_retires_on_menu_selection_unload_and_navigation()=>NativeOverlayTests.Sta(async()=>
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(NativeWindow.LiveRecorderAllowed);
        using var scratch= new Scratch();
        string path=Path.Combine(scratch.Path,"hover.mp4");
        await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=640x360:rate=30","-t","6",
            "-an","-c:v","libx264","-preset","ultrafast","-threads","2",path]);
        string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        var settings=AppSettings.Current;
        var previous=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        NativeWindow? window=null;
        using var host=new HwndSource(new HwndSourceParameters("Muninn isolated hover card")
            {WindowStyle=0,Width=480,Height=300});
        try
        {
            settings.ClipsFolder=scratch.Path;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            window=new NativeWindow();
            Assert.False(window.IsVisible);
            typeof(NativeWindow).GetField("libraryReady",Private)!.SetValue(window,true);
            await window.RefreshAsync(true);
            var clip=Assert.Single((ClipDto[])Field(window,"clips")!);
            Assert.NotNull(clip.ThumbnailUrl);
            var card=(FrameworkElement)Call(window,"Card",clip,400d)!;
            var panel=new Grid();
            panel.Resources.MergedDictionaries.Add(window.Resources);
            panel.Children.Add(card);host.RootVisual=panel;
            await Wait(()=>card.IsLoaded&&card.IsVisible,"Hidden presentation source realizes card");
            panel.Measure(new Size(480,300));panel.Arrange(new Rect(0,0,480,300));panel.UpdateLayout();
            var layer=Find<Rectangle>(card,"HoverVideo"+clip.Id);
            Assert.False(layer.IsHitTestVisible);
            var poster=Assert.IsType<Grid>(VisualTreeHelper.GetParent(layer));
            Assert.InRange(poster.Children.IndexOf(layer),1,poster.Children.Count-2);
            object? Current()=>typeof(NativeWindow).GetProperty("galleryHover",Private)!.GetValue(window);
            Task Drain()=>(Task)typeof(NativeWindow).GetProperty("hoverDrain",Private)!.GetValue(window)!;
            int Frames(object request)=>(int)request.GetType().GetField("Frames",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(request)!;
            bool Allowed()=>(bool)Call(window,"HoverAllowed",card,true)!;
            void Start()=>Call(window,"StartGalleryHover",layer,clip.Id,card,true);
            void Released(){Assert.Null(Current());Assert.Null(layer.Fill);Assert.Equal(0,layer.Opacity);}
            var measurements=new List<object>();
            foreach(string trigger in new[]{"menu","selection","unload","navigation"})
            {
                Assert.True(Allowed(),trigger+" admission");
                await Wait(()=>!Locked(path),"Source released before next hover");
                var before=ProcessMemorySample.Capture();
                var clock=Stopwatch.StartNew();Start();
                await Wait(()=>Current() is {} req&&Frames(req)>=2&&layer.Fill is ImageBrush {ImageSource:BitmapSource {IsFrozen:true}},
                    trigger+" real decoded publication");
                var request=Current()!;
                Assert.Equal(1,layer.Opacity);
                var favorite=Find<Button>(card,"Favorite"+clip.Id);
                Assert.True((bool)Call(window,"IsCurrentHoverFavorite",favorite,System.Windows.Input.MouseButton.Left)!);
                Assert.False((bool)Call(window,"IsCurrentHoverFavorite",favorite,System.Windows.Input.MouseButton.Right)!);
                Assert.False((bool)Call(window,"IsCurrentHoverFavorite",Find<Button>(card,"Select"+clip.Id),System.Windows.Input.MouseButton.Left)!);
                Assert.True(Locked(path),"Verified source handle held during publication");
                long activeMs=clock.ElapsedMilliseconds;
                var active=ProcessMemorySample.Capture();
                int frames=Frames(request);
                Task drain=Drain();
                switch(trigger)
                {
                    case "menu":
                        // Actual menu preparation suppresses hover; never open popup.
                        var target=(FrameworkElement)window.FindName("SearchChrome");
                        var menu=window.PrepareGalleryMenu(target,[("Fixture",()=>{})],false,_=>{});
                        Assert.False(menu.IsOpen);Released();Assert.False(Allowed());
                        window.CloseGalleryMenu();
                        break;
                    case "selection":
                        Find<Button>(card,"Select"+clip.Id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Released();Assert.False(Allowed());
                        ((HashSet<string>)Field(window,"selection")!).Clear();
                        typeof(NativeWindow).GetField("selectMode",Private)!.SetValue(window,false);
                        Call(window,"UpdateGallerySelection");
                        break;
                    case "unload":
                        panel.Children.Remove(card);
                        await Wait(()=>!card.IsLoaded,"Genuine card unload");
                        Released();Assert.False(Allowed());
                        break;
                    case "navigation":
                        Assert.True(await (Task<bool>)Call(window,"LeaveMediaAsync",true)!);
                        Released();
                        break;
                }
                await drain.WaitAsync(TimeSpan.FromSeconds(5));
                await Dispatcher.Yield(DispatcherPriority.Background);
                await Task.Delay(150);
                Released();Assert.Equal(frames,Frames(request));Assert.False(Locked(path));
                var after=ProcessMemorySample.Capture();
                measurements.Add(new{trigger,activeMs,elapsedMs=clock.ElapsedMilliseconds,frames,before,active,after});
                if(trigger=="unload"){panel.Children.Add(card);await Wait(()=>card.IsLoaded&&card.IsVisible,"Reload card");}
            }
            // A conversion claim retires the playing preview before it touches the file.
            Start();
            await Wait(()=>Current() is {} playing&&Frames(playing)>=2,"Preview before the claim");
            Assert.True(Locked(path));
            using(await Muninn.Media.ClipProcessing.ClaimAsync(path,CancellationToken.None))
            {
                Released();Assert.False(Locked(path));
            }
            // An open clip whose edits will not save is reported, not converted under the viewer.
            typeof(NativeWindow).GetField("activeClip",Private)!.SetValue(window,clip);
            typeof(NativeWindow).GetField("draftDirty",Private)!.SetValue(window,true);
            try
            {
                await Assert.ThrowsAsync<Muninn.Media.ClipProcessing.StillOpenException>(
                    ()=>Muninn.Media.ClipProcessing.ClaimAsync(path,CancellationToken.None));
                Assert.False(Muninn.Media.ClipProcessing.IsClaimed(path));
            }
            finally
            {
                typeof(NativeWindow).GetField("activeClip",Private)!.SetValue(window,null);
                typeof(NativeWindow).GetField("draftDirty",Private)!.SetValue(window,false);
            }
            Assert.False(window.IsVisible);
            Assert.Equal(hash,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
            output.WriteLine("GALLERY_LIFETIME "+JsonSerializer.Serialize(new{sourceSha256=hash,measurements,scope="real card and session, hidden HwndSource, qualification admission; no visible window, physical input or forced GC"}));
        }
        finally
        {
            if(window!=null)
            {
                await ((Task)Call(window,"DrainGalleryHoverAsync")!).WaitAsync(TimeSpan.FromSeconds(5));
                host.RootVisual=null;
                Call(window,"DisposeWindow");
            }
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=previous;
        }
    });
    private sealed class Scratch:IDisposable
    {
        private readonly DirectoryInfo dir=Directory.CreateTempSubdirectory("muninn-hover-card-");
        internal string Path=>dir.FullName;
        public void Dispose()=>dir.Delete(true);
    }
}
