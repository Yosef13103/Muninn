using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rectangle=System.Windows.Shapes.Rectangle;
using QuickClip.NativeUi;
using QuickClip.Web;

namespace QuickClip.Tests;

// These fixtures replace process-wide library settings; exclude parallel collections.
[Collection("Exclusive routing settings file")]
public sealed class NativeGalleryStabilityTests
{
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    private static void Set(NativeWindow w,string name,object value)=>typeof(NativeWindow).GetField(name,Private)!.SetValue(w,value);
    private static object? Call(NativeWindow w,string name,params object[] args)=>typeof(NativeWindow).GetMethod(name,Private)!.Invoke(w,args);
    private static ClipDto Clip(int i)=>new($"fixture-{i}",$"Fixture {i}","Game","2026-11-30T00:00:00Z",3,10,false,false,["tag"],null);

    [Fact]
    public Task Equivalent_refresh_keeps_rows_but_changed_favorite_reprojects()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);
        var window=new NativeWindow();
        try
        {
            var list=(ListBox)window.FindName("GalleryList");
            var clips=Enumerable.Range(0,12).Select(Clip).ToArray();
            Set(window,"libraryReady",true);Set(window,"loading",false);Set(window,"gallerySkeletonVisible",false);
            Set(window,"clips",clips);Call(window,"BuildRows",false);
            var rows=list.ItemsSource;
            Set(window,"clips",clips.Select(c=>c with{Tags=c.Tags.ToArray()}).ToArray());
            Call(window,"BuildRowsCore",false,true);
            Assert.Same(rows,list.ItemsSource);
            Set(window,"clips",clips.Select((c,i)=>i==0?c with{Favorite=true}:c).ToArray());
            Call(window,"BuildRowsCore",false,true);
            Assert.NotSame(rows,list.ItemsSource);
            Assert.True(list.Items.Cast<NativeGalleryRow>().First(r=>r.Kind=="cards").Clips[0].Favorite);
            await Dispatcher.Yield();
        }
        finally{Call(window,"DisposeWindow");}
    });

    [Fact]
    public Task Indexed_fixture_refresh_and_favorite_changes_keep_the_unfiltered_feed()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);Assert.False(NativeWindow.LiveRecorderAllowed);
        var scratch=Directory.CreateTempSubdirectory("muninn-gallery-stability-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        NativeWindow? window=null;
        try
        {
            var path=Path.Combine(scratch.FullName,"fixture.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1","-an","-c:v","libx264","-threads","1",path]);
            settings.ClipsFolder=scratch.FullName;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            window=new NativeWindow();
            Set(window,"libraryReady",true);
            await window.RefreshAsync(true);
            var list=(ListBox)window.FindName("GalleryList");
            ClipDto Visible()=>list.Items.Cast<NativeGalleryRow>().Single(r=>r.Kind=="cards").Clips.Single();
            var clip=Visible();
            Assert.False(clip.Favorite);
            var rows=list.ItemsSource;
            await window.RefreshAsync(true,preserveScroll:true,background:true);
            Assert.Same(rows,list.ItemsSource);
            await (Task)Call(window,"ChangeFavoriteAsync",clip)!;
            Assert.Same(rows,list.ItemsSource);Assert.True(Visible().Favorite);
            await window.RefreshAsync(true,preserveScroll:true,background:true);
            Assert.Same(rows,list.ItemsSource);Assert.True(Visible().Favorite);
            Set(window,"favoritesOnly",true);
            await window.RefreshAsync(false);
            Assert.True(Visible().Favorite);
            await (Task)Call(window,"ChangeFavoriteAsync",Visible())!;
            Assert.Empty(list.Items.Cast<NativeGalleryRow>().Where(r=>r.Kind=="cards"));
            Set(window,"favoritesOnly",false);
            await window.RefreshAsync(true);
            Assert.False(Visible().Favorite);
            Assert.Equal(clip.IndexId,Visible().IndexId);
            Assert.False(window.IsVisible);
        }
        finally
        {
            if(window!=null)Call(window,"DisposeWindow");
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    });

    [Fact]
    public Task Wheel_preview_retains_cards_and_regroups_only_when_settled()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);
        var window=new NativeWindow();
        using var host=new HwndSource(new HwndSourceParameters("Muninn fixture gallery reflow"){WindowStyle=0,Width=1200,Height=600});
        try
        {
            Set(window,"libraryReady",true);Set(window,"loading",false);Set(window,"gallerySkeletonVisible",false);
            Set(window,"width",1440d);Set(window,"customGalleryWidth",180);
            Set(window,"clips",Enumerable.Range(0,24).Select(Clip).ToArray());Call(window,"BuildRows",false);
            var list=(ListBox)window.FindName("GalleryList");var rows=list.ItemsSource;
            var row=list.Items.Cast<NativeGalleryRow>().First(r=>r.Kind=="cards");
            int columns=row.Columns;Assert.True(columns>1);
            var grid=(Grid)window.RenderRow(row);
            var panel=new Grid();panel.Resources.MergedDictionaries.Add(window.Resources);panel.Children.Add(grid);host.RootVisual=panel;
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            Assert.True(grid.IsLoaded);
            var card=(StackPanel)grid.Children[0];var poster=(Grid)card.Children[0];
            var fill=(Rectangle)((Button)poster.Children[0]).Content;
            var bitmap=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,new byte[]{1,2,3,255},4);bitmap.Freeze();
            var brush=new ImageBrush(bitmap);fill.Fill=brush;
            Set(window,"galleryZoomPending",true);
            foreach(int target in new[]{800,180,660,200,800})
            {
                Set(window,"requestedGalleryWidth",target);Call(window,"PreviewGalleryZoom");
                Assert.Same(rows,list.ItemsSource);Assert.Equal(columns,row.Columns);
                Assert.Same(card,grid.Children[0]);Assert.Same(brush,fill.Fill);
                Assert.Equal(row.Width,card.Width);Assert.Equal(row.Width*9/16,poster.Height);
            }
            Call(window,"ApplyGalleryZoom");
            Assert.NotSame(rows,list.ItemsSource);
            var settled=list.Items.Cast<NativeGalleryRow>().First(r=>r.Kind=="cards");
            Assert.True(settled.Columns<columns);
            Assert.Equal(Enumerable.Range(0,24).Select(i=>Clip(i).Id),list.Items.Cast<NativeGalleryRow>().Where(r=>r.Kind=="cards").SelectMany(r=>r.Clips).Select(c=>c.Id));
            Assert.False(window.IsVisible);
        }
        finally{host.RootVisual=null;Set(window,"galleryZoomPending",false);Call(window,"DisposeWindow");}
    });
}
