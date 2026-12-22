using System.Reflection;
using System.Windows;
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
public sealed class NativeGalleryStabilityTests(ITestOutputHelper output)
{
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    private static void Set(NativeWindow w,string name,object value)=>typeof(NativeWindow).GetField(name,Private)!.SetValue(w,value);
    private static object? Call(NativeWindow w,string name,params object[] args)=>typeof(NativeWindow).GetMethod(name,Private)!.Invoke(w,args);
    private static ClipDto Clip(int i)=>new($"fixture-{i}",$"Fixture {i}","Game","2026-11-30T00:00:00Z",3,10,false,false,["tag"],null);

    [Fact]
    public Task Date_heading_keeps_the_workspace_gradient_and_mouse_target()=>NativeOverlayTests.Sta(async()=>{
        var window=new NativeWindow();
        try
        {
            var row=new NativeGalleryRow(window,"heading","Today","",[Clip(1)],640,50,1);
            var panel=Assert.IsAssignableFrom<Panel>(window.RenderRow(row));
            Assert.Same(Brushes.Transparent,panel.Background);
            Assert.True(panel.IsHitTestVisible);
            await Task.CompletedTask;
        }
        finally { window.Close(); }
    });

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
            Assert.Same(rows,list.ItemsSource);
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
            var beforeBulk=list.ItemsSource;
            var selection=Assert.IsType<HashSet<string>>(typeof(NativeWindow).GetField("selection",Private)!.GetValue(window));
            selection.Add(Visible().Id);
            await (Task)Call(window,"BulkFavoriteAsync",true)!;
            Assert.Same(beforeBulk,list.ItemsSource);
            Assert.True(Visible().Favorite);
            Assert.Empty(selection); // a completed bulk action releases its clips
            selection.Add(Visible().Id);
            await (Task)Call(window,"BulkFavoriteAsync",false)!;
            Assert.Same(beforeBulk,list.ItemsSource);
            Assert.False(Visible().Favorite);
            Assert.Empty(selection);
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
    public Task Three_hundred_fifty_one_real_clips_continue_without_reset_and_preserve_bulk_favorite_selection()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);Assert.False(NativeWindow.LiveRecorderAllowed);
        var scratch=Directory.CreateTempSubdirectory("muninn-gallery-351-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        NativeWindow? window=null;
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string master=Path.Combine(scratch.FullName,"source.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1","-an","-c:v","libx264","-threads","1",master]);
            for(int i=0;i<351;i++)
            {
                string path=Path.Combine(root,$"clip-{i:D3}.mp4");
                File.Copy(master,path);
                var created=new DateTime(2024,1,1,0,0,0,DateTimeKind.Utc).AddMinutes(i);
                File.SetCreationTimeUtc(path,created);File.SetLastWriteTimeUtc(path,created);
            }
            settings.ClipsFolder=root;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            window=new NativeWindow();Set(window,"libraryReady",true);
            var clock=System.Diagnostics.Stopwatch.StartNew();
            await window.RefreshAsync(true);
            var firstMs=clock.ElapsedMilliseconds;
            var list=(ListBox)window.FindName("GalleryList");
            ClipDto[] Visible()=>list.Items.Cast<NativeGalleryRow>().Where(r=>r.Kind=="cards").SelectMany(r=>r.Clips).ToArray();
            Assert.Equal(100,Visible().Length);
            var rows=Assert.IsType<System.Collections.ObjectModel.ObservableCollection<NativeGalleryRow>>(list.ItemsSource);
            var changes=new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
            rows.CollectionChanged+=(_,e)=>changes.Add(e.Action);
            var continuationMs=new List<long>();
            foreach(int offset in new[]{100,200,300})
            {
                var prefix=Visible().Select(c=>c.Id).ToArray();
                Set(window,"offset",offset);
                clock.Restart();
                // Exercise the actual window continuation transaction without
                // showing a window or injecting physical scroll input.
                await (Task)Call(window,"RefreshGalleryWindowAsync",false,true,true,true)!;
                continuationMs.Add(clock.ElapsedMilliseconds);
                Assert.Same(rows,list.ItemsSource);
                Assert.Equal(prefix,Visible().Take(prefix.Length).Select(c=>c.Id));
                Assert.Equal(Math.Min(351,offset+100),Visible().Length);
            }
            var clips=Visible();
            Assert.Equal(351,clips.Select(c=>c.Id).Distinct().Count());
            Assert.All(clips,c=>Assert.NotNull(c.IndexId));
            Assert.Equal(351,clips.Select(c=>c.IndexId).Distinct().Count());
            var target=clips[^1];
            var selection=Assert.IsType<HashSet<string>>(typeof(NativeWindow).GetField("selection",Private)!.GetValue(window));
            selection.Add(target.Id);
            clock.Restart();
            await (Task)Call(window,"BulkFavoriteAsync",true)!;
            long favoriteMs=clock.ElapsedMilliseconds;
            Assert.Same(rows,list.ItemsSource);
            Assert.Empty(selection); // the finished bulk action released its clip
            Assert.True(Assert.Single(Visible(),c=>c.Id==target.Id).Favorite);
            Assert.DoesNotContain(System.Collections.Specialized.NotifyCollectionChangedAction.Reset,changes);
            Assert.DoesNotContain(rows,r=>r.Kind.StartsWith("skeleton"));
            Set(window,"favoritesOnly",true);Set(window,"offset",0);
            await window.RefreshAsync(false);
            Assert.Equal(target.IndexId,Assert.Single(Visible()).IndexId);
            Set(window,"favoritesOnly",false);Set(window,"offset",300);
            await window.RefreshAsync(true);
            Assert.Equal(clips.Select(c=>c.IndexId),Visible().Select(c=>c.IndexId));
            Assert.Equal(351,Directory.EnumerateFiles(root,"*.mp4").Count());
            Assert.False(window.IsVisible);
            output.WriteLine($"351 real MP4s: first 100 {firstMs} ms; continuations {string.Join(", ",continuationMs)} ms; one selected bulk favorite {favoriteMs} ms.");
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

    [Fact]
    public Task Delayed_older_clip_reconciles_rows_without_reset_and_cards_follow_data_order()=>NativeOverlayTests.Sta(async()=>{
        var window=new NativeWindow();
        using var host=new HwndSource(new HwndSourceParameters("Muninn chronology fixture"){WindowStyle=0,Width=1440,Height=1600});
        try
        {
            Set(window,"libraryReady",true);Set(window,"loading",false);Set(window,"gallerySkeletonVisible",false);
            Set(window,"width",1440d);Set(window,"customGalleryWidth",180);
            var recent=Enumerable.Range(0,10).Select(i=>Clip(i) with
            {CapturedAt=new DateTimeOffset(2026,11,30,12,0,0,TimeSpan.Zero).AddMinutes(-i).ToString("O"),IndexId=Guid.NewGuid()}).ToArray();
            var older=Clip(10) with {CapturedAt="2026-11-29T12:00:00Z",IndexId=Guid.NewGuid()};
            var late=Clip(11) with {CapturedAt="2026-11-30T11:55:30Z",IndexId=Guid.NewGuid()};
            var initial=recent.Append(older).ToArray();
            Set(window,"clips",initial);Call(window,"BuildRows",false);
            var list=(ListBox)window.FindName("GalleryList");
            var source=Assert.IsType<System.Collections.ObjectModel.ObservableCollection<NativeGalleryRow>>(list.ItemsSource);
            var unchanged=source.Last(r=>r.Kind=="cards");
            var selected=Assert.IsType<HashSet<string>>(typeof(NativeWindow).GetField("selection",Private)!.GetValue(window));
            selected.Add(older.Id);
            var changes=new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
            source.CollectionChanged+=(_,e)=>changes.Add(e.Action);
            var expected=recent.Take(5).Append(late).Concat(recent.Skip(5)).Append(older).ToArray();
            Set(window,"clips",expected);Call(window,"BuildRowsCore",false,true);
            Assert.Same(source,list.ItemsSource);Assert.Same(unchanged,source.Last(r=>r.Kind=="cards"));
            Assert.Contains(older.Id,selected);Assert.NotEmpty(changes);
            Assert.DoesNotContain(System.Collections.Specialized.NotifyCollectionChangedAction.Reset,changes);
            Assert.DoesNotContain(source,r=>r.Kind.StartsWith("skeleton"));
            async Task CheckRendered(ClipDto[] order)
            {
                var panel=new StackPanel();panel.Resources.MergedDictionaries.Add(window.Resources);
                var cards=new List<(string Id,FrameworkElement Card)>();
                foreach(var row in source.Where(r=>r.Kind=="cards"))
                {
                    var grid=Assert.IsType<Grid>(window.RenderRow(row));panel.Children.Add(grid);
                    for(int i=0;i<row.Clips.Length;i++)
                    {
                        var card=Assert.IsType<StackPanel>(grid.Children[i]);
                        var poster=Assert.IsType<Grid>(card.Children[0]);
                        var button=Assert.IsType<Button>(poster.Children[0]);
                        Assert.Equal(row.Clips[i].Title,System.Windows.Automation.AutomationProperties.GetName(button));
                        cards.Add((row.Clips[i].Id,card));
                    }
                }
                host.RootVisual=panel;
                await Dispatcher.Yield(DispatcherPriority.Loaded);
                panel.Measure(new Size(1440,1600));panel.Arrange(new Rect(0,0,1440,1600));panel.UpdateLayout();
                Assert.All(cards,c=>{Assert.True(c.Card.ActualWidth>0);Assert.True(c.Card.ActualHeight>0);});
                var positions=cards.Select(c=>(c.Id,Point:c.Card.TranslatePoint(new Point(0,0),panel)))
                    .OrderBy(c=>c.Point.Y).ThenBy(c=>c.Point.X).Select(c=>c.Id);
                Assert.Equal(order.Select(c=>c.Id),positions);
                // Updating a realized poster must not affect order or row membership.
                foreach(var c in cards.AsEnumerable().Reverse())
                {
                    var fill=(Rectangle)((Button)((Grid)((StackPanel)c.Card).Children[0]).Children[0]).Content;
                    var bitmap=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,new byte[]{1,2,3,255},4);
                    bitmap.Freeze();fill.Fill=new ImageBrush(bitmap);
                }
                panel.UpdateLayout();
                Assert.Equal(order.Select(c=>c.Id),cards.OrderBy(c=>c.Card.TranslatePoint(new Point(),panel).Y)
                    .ThenBy(c=>c.Card.TranslatePoint(new Point(),panel).X).Select(c=>c.Id));
                host.RootVisual=null;
            }
            await CheckRendered(expected);
            changes.Clear();var reverse=expected.Reverse().ToArray();
            Set(window,"clips",reverse);Call(window,"BuildRowsCore",false,true);
            Assert.Same(source,list.ItemsSource);
            Assert.DoesNotContain(System.Collections.Specialized.NotifyCollectionChangedAction.Reset,changes);
            await CheckRendered(reverse);
            Assert.Contains(older.Id,selected);Assert.False(window.IsVisible);
        }
        finally{host.RootVisual=null;Call(window,"DisposeWindow");}
    });
}
