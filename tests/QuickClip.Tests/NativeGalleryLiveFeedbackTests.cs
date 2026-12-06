using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rectangle = System.Windows.Shapes.Rectangle;
using QuickClip.Library;
using QuickClip.NativeUi;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("Exclusive routing settings file")]
public sealed class NativeGalleryLiveFeedbackTests
{
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    private static T Field<T>(NativeWindow w,string name)=>(T)typeof(NativeWindow).GetField(name,Private)!.GetValue(w)!;
    private static void Set(NativeWindow w,string name,object? value)=>typeof(NativeWindow).GetField(name,Private)!.SetValue(w,value);
    private static void Call(NativeWindow w,string name,params object[] args)=>typeof(NativeWindow).GetMethod(name,Private)!.Invoke(w,args);

    [Fact]
    public Task Mark_all_toolbar_command_persists_global_scope_and_leaves_new_arrival_unseen()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("live-seen-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        NativeWindow? window=null;
        try
        {
            var a=Path.Combine(Directory.CreateDirectory(Path.Combine(scratch.FullName,"Game A")).FullName,"first.mp4");
            var b=Path.Combine(Directory.CreateDirectory(Path.Combine(scratch.FullName,"Game B")).FullName,"second.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1","-c:v","libx264","-threads","1",a]);
            File.Copy(a,b);
            settings.ClipsFolder=scratch.FullName;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            window=new NativeWindow();
            var session=Field<NativeLibrarySession>(window,"session");
            var index=LibraryIndex.ForCurrentProfile();
            var rid=await index.RegisterRootAsync(scratch.FullName);
            await index.ReconcileAsync(rid);
            var all=await index.ReadGalleryAsync(rid,null);
            Assert.Equal(2,all.Count);
            var page=await session.PageAsync(0,"first",true,false,"all","",default);
            Assert.Single(page.Items);
            var snapshot=await session.SummaryAsync(default);
            Assert.Equal(2,snapshot.NewBadgeIds.Length);
            Set(window,"clips",page.Items.ToArray());Set(window,"libraryReady",true);Set(window,"loading",false);
            Call(window,"BuildSidebar");Call(window,"BuildHeader");
            var actions=(Panel)window.FindName("GalleryActions");
            var button=actions.Children.OfType<Button>().Single(x=>AutomationProperties.GetAutomationId(x)=="MarkAllNewSeen");
            Assert.True(button.IsEnabled);
            Assert.Contains("across all games and pages",AutomationProperties.GetHelpText(button));
            foreach(var width in new[]{650d,1100d})
            {
                var root=(FrameworkElement)window.Content;
                root.Measure(new Size(width,600));root.Arrange(new Rect(0,0,width,600));root.UpdateLayout();
                Assert.True(button.ActualWidth>0&&button.ActualHeight>0);
                Assert.Same(actions,VisualTreeHelper.GetParent(button));
                Call(window,"BuildHeader");
                Assert.Same(button,actions.Children.OfType<Button>().Single(x=>AutomationProperties.GetAutomationId(x)=="MarkAllNewSeen"));
            }
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var until=DateTime.UtcNow.AddSeconds(8);
            while(Field<bool>(window,"markAllPending")&&DateTime.UtcNow<until)await Task.Delay(15);
            Assert.False(Field<bool>(window,"markAllPending"));
            Assert.True(button.IsEnabled);
            Assert.All(await LibraryIndex.ForCurrentProfile().ReadGalleryAsync(rid,null),x=>Assert.True(x.NewSeen));
            Assert.True(Field<ClipDto[]>(window,"clips").Single().NewSeen);
            var later=Path.Combine(scratch.FullName,"later.mp4");File.Copy(a,later);await index.ReconcileAsync(rid);
            var after=await LibraryIndex.ForCurrentProfile().ReadGalleryAsync(rid,null);
            Assert.Equal(3,after.Count);
            Assert.False(after.Single(x=>x.Path==later).NewSeen);
            Assert.All(after.Where(x=>x.Path!=later),x=>Assert.True(x.NewSeen));
        }
        finally
        {
            if(window!=null)Call(window,"DisposeWindow");
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    });

    [Fact]
    public Task Reveal_clip_uses_current_verified_identity_and_refuses_replacement()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("reveal-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        try
        {
            var path=Path.Combine(scratch.FullName,"reveal.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1","-c:v","libx264","-threads","1",path]);
            settings.ClipsFolder=scratch.FullName;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            using var session=new NativeLibrarySession();
            var page=await session.PageAsync(0,"",true,false,"all","",default);
            var clip=Assert.Single(page.Items);
            string? revealed=null;
            await session.RevealClipAsync(clip.Id,default,p=>revealed=p);
            Assert.Equal(path,revealed,StringComparer.OrdinalIgnoreCase);
            revealed=null;File.Move(path,Path.Combine(scratch.FullName,"old.mp4"));
            File.WriteAllText(path,"replacement");
            await Assert.ThrowsAnyAsync<Exception>(()=>session.RevealClipAsync(clip.Id,default,p=>revealed=p));
            Assert.Null(revealed);
            await Assert.ThrowsAnyAsync<Exception>(()=>session.RevealClipAsync("unbound",default,p=>revealed=p));
            Assert.Null(revealed);
        }
        finally
        {
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    });

    [Fact]
    public Task Deferred_thumbnails_leave_native_read_slots_available_and_resume_after_save()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("gallery-save-admission-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        try
        {
            var path=Path.Combine(scratch.FullName,"preview.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1","-c:v","libx264","-threads","1",path]);
            settings.ClipsFolder=scratch.FullName;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            using var session=new NativeLibrarySession();
            var clip=Assert.Single((await session.PageAsync(0,"",true,false,"all","",default)).Items);
            Assert.NotNull(clip.ThumbnailUrl);
            using var save=ReplayDiskAdmission.Current.BeginSave(scratch.FullName);
            Assert.NotNull(save);
            using var cancel=new CancellationTokenSource();
            using var pending=new CancellationTokenSource();
            var cancelled=session.ThumbnailAsync(clip.Id,160,cancel.Token);
            var thumbnails=Enumerable.Range(0,4).Select(_=>session.ThumbnailAsync(clip.Id,160,pending.Token)).ToArray();
            try
            {
                // Outlast the normal two-second fairness cap. These optional
                // requests must neither decode nor occupy the four read slots.
                await Task.Delay(2300);
                Assert.False(cancelled.IsCompleted);
                Assert.All(thumbnails,t=>Assert.False(t.IsCompleted));
                var page=await session.PageAsync(0,"",true,false,"all","",pending.Token).WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(clip.IndexId,Assert.Single(page.Items).IndexId);
                cancel.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async()=>await cancelled.WaitAsync(TimeSpan.FromSeconds(5)));
                save!.Dispose();
                var decoded=await Task.WhenAll(thumbnails).WaitAsync(TimeSpan.FromSeconds(15));
                Assert.All(decoded,image=>{Assert.NotNull(image);Assert.True(image!.PixelWidth>0);Assert.True(image.IsFrozen);});
            }
            finally
            {
                cancel.Cancel();pending.Cancel();save!.Dispose();
                try{await Task.WhenAll(thumbnails.Append(cancelled));}catch(OperationCanceledException){}
            }
        }
        finally
        {
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    });


    [Fact]
    public Task Reflow_retains_verified_poster_without_cross_identity_or_cache_growth()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("live-zoom-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        NativeWindow? window=null;
        try
        {
            var a=Path.Combine(scratch.FullName,"fixture.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1","-c:v","libx264","-threads","1",a]);
            settings.ClipsFolder=scratch.FullName;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            window=new NativeWindow();
            var index=LibraryIndex.ForCurrentProfile();
            var rid=await index.RegisterRootAsync(scratch.FullName);await index.ReconcileAsync(rid);
            var session=Field<NativeLibrarySession>(window,"session");
            var clip=Assert.Single((await session.PageAsync(0,"",true,false,"all","",default)).Items);
            Assert.NotNull(clip.ThumbnailUrl);
            var decoded=await session.ThumbnailAsync(clip.Id,160,default);Assert.NotNull(decoded);
            var images=Field<Dictionary<(string,int),BitmapImage>>(window,"images");
            var lru=Field<LinkedList<(string,int)>>(window,"imageLru");
            images.Add((clip.Id,160),decoded!);lru.AddLast((clip.Id,160));
            Rectangle Poster(ClipDto c,double width)
            {
                var row=(Grid)window.RenderRow(new NativeGalleryRow(window,"cards","Fixture","",[c],width,250,1));
                var card=(StackPanel)row.Children[0];var poster=(Grid)card.Children[0];
                return (Rectangle)((Button)poster.Children[0]).Content;
            }
            foreach(var width in new[]{250d,320d,180d,440d,200d,480d,250d})
                Assert.Same(decoded,Assert.IsType<ImageBrush>(Poster(clip,width).Fill).ImageSource);
            Assert.IsNotType<ImageBrush>(Poster(clip with{Id=Guid.NewGuid().ToString()},320).Fill);
            Assert.Single(images);Assert.Single(lru);
            Set(window,"clips",new[]{clip});Set(window,"libraryReady",true);Set(window,"loading",false);
            Set(window,"customGalleryWidth",800);Call(window,"BuildRows",false);
            var list=(ListBox)window.FindName("GalleryList");var rows=list.ItemsSource;
            Set(window,"requestedGalleryWidth",800);Call(window,"ApplyGalleryZoom");
            Assert.Same(rows,list.ItemsSource);
        }
        finally
        {
            if(window!=null)Call(window,"DisposeWindow");
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    });
}