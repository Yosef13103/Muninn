using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("Exclusive routing settings file")]
public sealed class NativeGalleryOutputFirstPassTests
{
    private static IEnumerable<T> Children<T>(DependencyObject node) where T:DependencyObject
    {
        if(node is T match)yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            foreach(var child in Children<T>(VisualTreeHelper.GetChild(node,i)))yield return child;
    }
    private static T Find<T>(DependencyObject root,string id) where T:FrameworkElement=>
        Children<T>(root).Single(x=>AutomationProperties.GetAutomationId(x)==id);
    private static void Click(DependencyObject root,string id)=>Find<Button>(root,id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task Wait(Func<bool> test)
    {
        for(int i=0;i<250&&!test();i++)await Task.Delay(20);
        Assert.True(test());
    }

    [Fact]
    public async Task Shared_copy_is_standalone_video_and_cancelled_queued_montage_and_copy_never_publish()
    {
        Assert.True(AppSettings.SaveDisabled);
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        using var fixture=new SharedPlaybackFixture();
        var scratch=Directory.CreateTempSubdirectory("out-shared-");
        var jobs=new MediaJobs(MediaOwnership.Current,()=>1);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var shared=await fixture.CreateAsync("shared");
            string ordinary=Path.Combine(fixture.Root,"ordinary.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","color=c=red:s=160x90:r=10","-t","1","-an","-c:v","libx264","-threads","1",ordinary]);
            var original=new[]{shared.Source,shared.Clip,ordinary}.ToDictionary(p=>p,p=>(MediaSource.Capture(p),SHA256.HashData(File.ReadAllBytes(p))));
            settings.ClipsFolder=fixture.Root;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            using var session=new NativeLibrarySession();
            var page=await session.PageAsync(0,"",true,false,"all","",default);
            Assert.Equal(2,page.Items.Length);
            string sharedId=page.Items.Single(c=>c.Title=="shared").Id,ordinaryId=page.Items.Single(c=>c.Title=="ordinary").Id;
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var blocker=jobs.Submit(new MediaJobRequest("Fixture queue gate",false,[],Path.Combine(scratch.FullName,"gate"),async(_,ct)=>{
                entered.TrySetResult();await release.Task.WaitAsync(ct);return "";
            }){PublishesOutput=false,AllowRetry=false});
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var editor=new WebEditorService(session.Library,jobs);
            var montage=await editor.SubmitMontageAsync([sharedId,ordinaryId],"Cancelled fixture",true,default);
            var montageId=Guid.ParseExact(montage.Id,"N");
            Assert.Equal(MediaJobState.Queued,jobs.Snapshot().Single(j=>j.Id==montageId).State);
            jobs.Cancel(montageId);
            Assert.Equal(MediaJobState.Cancelled,(await jobs.CompletionFor(montageId)!).State);
            var cancelled=await session.CopyClipsToFolderAsync([ordinaryId],scratch.FullName,default,jobs);
            Assert.Empty(cancelled.Errors);
            var cancelledId=Assert.Single(cancelled.Queued);
            Assert.Equal(MediaJobState.Queued,jobs.Snapshot().Single(j=>j.Id==cancelledId).State);
            jobs.Cancel(cancelledId);
            Assert.Equal(MediaJobState.Cancelled,(await jobs.CompletionFor(cancelledId)!).State);
            Assert.Empty(Directory.EnumerateFiles(scratch.FullName));
            Assert.Single(Directory.EnumerateFiles(fixture.Root,"*.mp4"));
            release.TrySetResult();await blocker.Completion;
            var submitted=await session.CopyClipsToFolderAsync([sharedId],scratch.FullName,default,jobs);
            Assert.Empty(submitted.Errors);
            var finished=await jobs.CompletionFor(Assert.Single(submitted.Queued))!.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(finished.State==MediaJobState.Completed,finished.Message);
            Assert.Equal(".mp4",Path.GetExtension(finished.Output));
            var info=await MediaInfo.ProbeAsync(finished.Output!,localOnly:true);
            Assert.Equal((160,90),(info.Video!.Width,info.Video.Height));Assert.InRange(info.Duration,1.2,1.8);
            Assert.Single(Directory.EnumerateFiles(scratch.FullName));
            Assert.Equal(2,(await session.PageAsync(0,"",true,false,"all","",default)).Total);
            foreach(var (path,pair) in original){Assert.Equal(pair.Item1,MediaSource.Capture(path));Assert.Equal(pair.Item2,SHA256.HashData(File.ReadAllBytes(path)));}
        }
        finally
        {
            release.TrySetResult();await jobs.StopAsync();
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    }

    [Fact]
    public async Task Gallery_montage_dialog_cancel_reorder_and_actual_indexed_output_and_external_copy()
    {
        Assert.True(AppSettings.SaveDisabled);
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        var scratch=Directory.CreateTempSubdirectory("out-");
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName,copy=scratch.CreateSubdirectory("copies").FullName;
            string a=Path.Combine(root,"red.mp4"),b=Path.Combine(root,"blue.mp4");
            foreach(var pair in new[]{(a,"red"),(b,"blue")})
                await MediaFixture.Run(["-f","lavfi","-i",$"color=c={pair.Item2}:s=160x90:r=10","-t","1","-an","-c:v","libx264","-threads","1",pair.Item1]);
            ClipDetailsStore.Write(a,new ClipDetails(DateTimeOffset.UtcNow,"Fixture","Red"));
            ClipDetailsStore.Write(b,new ClipDetails(DateTimeOffset.UtcNow.AddDays(-2),"Fixture","Blue"));
            var originals=new[]{a,b}.ToDictionary(p=>p,p=>(MediaSource.Capture(p),SHA256.HashData(File.ReadAllBytes(p))));
            settings.ClipsFolder=root;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            await NativeOverlayTests.Sta(async()=>{
                var window=new NativeWindow();Task? pending=null;
                const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
                T Get<T>(string name)=>(T)typeof(NativeWindow).GetField(name,flags)!.GetValue(window)!;
                Task Invoke(string name,params object[] args)=>(Task)typeof(NativeWindow).GetMethod(name,flags)!.Invoke(window,args)!;
                var visual=(FrameworkElement)window.Content;
                void Layout(){visual.Measure(new Size(1200,900));visual.Arrange(new Rect(0,0,1200,900));visual.UpdateLayout();}
                try
                {
                    typeof(NativeWindow).GetField("libraryReady",flags)!.SetValue(window,true);
                    await Invoke("RefreshAsync",true,false,false);
                    var session=Get<NativeLibrarySession>("session");
                    var clips=Get<ClipDto[]>("clips");Assert.Equal(2,clips.Length);
                    using(var reopened=new NativeLibrarySession())
                    {
                        var cached=await reopened.ReadStartupGalleryAsync(CancellationToken.None);
                        Assert.Equal(clips.Select(c=>c.IndexId),cached.Items.Select(c=>c.IndexId));
                        Assert.Equal(new[]{0,1},cached.Dates.Select(d=>d.Start));
                        Assert.True(cached.Dates[0].Day>cached.Dates[1].Day);
                        Assert.All(cached.Items,c=>Assert.False(c.IsMatroska));
                    }
                    Assert.Equal(Visibility.Visible,((Slider)window.FindName("GalleryDates")).Visibility);
                    var red=clips.Single(c=>c.Title=="Red");var blue=clips.Single(c=>c.Title=="Blue");
                    Get<HashSet<string>>("selection").UnionWith(clips.Select(c=>c.Id));
                    typeof(NativeWindow).GetMethod("BuildSelection",flags)!.Invoke(window,null);Layout();
                    Assert.DoesNotContain(Children<Button>(visual),b=>AutomationProperties.GetAutomationId(b)=="CombineSelected");
                    Assert.Contains(Children<Button>(visual),b=>AutomationProperties.GetAutomationId(b)=="OpenProjects"&&b.IsEnabled);
                    var before=MediaJobs.Current.Snapshot().Select(j=>j.Id).ToHashSet();
                    pending=Invoke("CombineSelectedAsync");
                    await Wait(()=>{Layout();return Children<ListBox>(visual).Any(x=>AutomationProperties.GetAutomationId(x)=="MontageOrder");});
                    Get<NativeOverlaySession>("activeOverlay").RequestDismiss(false);
                    await pending;pending=null;
                    Assert.Empty(MediaJobs.Current.Snapshot().Where(j=>!before.Contains(j.Id)));
                    pending=Invoke("CombineSelectedAsync");
                    await Wait(()=>{Layout();return Children<ListBox>(visual).Any(x=>AutomationProperties.GetAutomationId(x)=="MontageOrder");});
                    var order=Find<ListBox>(visual,"MontageOrder");
                    string First()=>AutomationProperties.GetAutomationId((ListBoxItem)order.Items[0]);
                    if(First()!="MontageItem:"+red.Id)Click(visual,"MontageUp:"+red.Id);
                    Layout();Assert.Equal("MontageItem:"+red.Id,First());
                    // Make blue first using the actual reorder button.
                    Click(visual,"MontageUp:"+blue.Id);Layout();Assert.Equal("MontageItem:"+blue.Id,First());
                    Find<TextBox>(visual,"MontageTitle").Text="Sequential fixture";
                    Find<CheckBox>(visual,"MontageSoftware").IsChecked=true;
                    Click(visual,"MontageCreate");await pending;pending=null;
                    var montage=Assert.Single(MediaJobs.Current.Snapshot().Where(j=>!before.Contains(j.Id)));
                    var done=await MediaJobs.Current.CompletionFor(montage.Id)!.WaitAsync(TimeSpan.FromSeconds(20));
                    Assert.True(done.State==MediaJobState.Completed,done.Message);Assert.NotNull(done.Output);
                    var info=await MediaInfo.ProbeAsync(done.Output!,localOnly:true);Assert.InRange(info.Duration,1.8,2.3);
                    // Decode the first and second segment, not merely the duration.
                    string first=Path.Combine(scratch.FullName,"first.rgb"),second=Path.Combine(scratch.FullName,"second.rgb");
                    foreach(var frame in new[]{(first,"0.3"),(second,"1.3")})
                        await MediaFixture.Run(["-ss",frame.Item2,"-i",done.Output!,"-frames:v","1","-vf","scale=1:1","-pix_fmt","rgb24","-f","rawvideo",frame.Item1]);
                    var fb=File.ReadAllBytes(first);var sb=File.ReadAllBytes(second);
                    Assert.True(fb[2]>150&&fb[0]<85);Assert.True(sb[0]>150&&sb[2]<85);
                    await Invoke("RefreshAsync",true,false,false);
                    Assert.Contains(Get<ClipDto[]>("clips"),c=>c.Title=="Sequential fixture");
                    // Existing destination bytes survive; copy gets a unique name.
                    string collision=Path.Combine(copy,"red.mp4");File.WriteAllText(collision,"foreign");
                    var copies=await session.CopyClipsToFolderAsync([red.Id,blue.Id],copy,default);
                    Assert.Empty(copies.Errors);Assert.Equal(2,copies.Queued.Length);
                    foreach(var id in copies.Queued)
                    {
                        var result=await MediaJobs.Current.CompletionFor(id)!.WaitAsync(TimeSpan.FromSeconds(10));
                        Assert.True(result.State==MediaJobState.Completed,result.Message);
                        var source=Path.GetFileName(result.Output!)!.StartsWith("red",StringComparison.OrdinalIgnoreCase)?a:b;
                        Assert.Equal(originals[source].Item2,SHA256.HashData(File.ReadAllBytes(result.Output!)));
                        Assert.NotEqual(originals[source].Item1.Stamp.Identity,MediaSource.Capture(result.Output!).Stamp.Identity);
                    }
                    Assert.Equal("foreign",File.ReadAllText(collision));
                    await Assert.ThrowsAsync<ExportException>(()=>session.CopyClipsToFolderAsync([red.Id],root,default));
                    foreach(var (path,pair) in originals){Assert.Equal(pair.Item1,MediaSource.Capture(path));Assert.Equal(pair.Item2,SHA256.HashData(File.ReadAllBytes(path)));}
                }
                finally
                {
                    if(pending!=null){Get<NativeOverlaySession>("activeOverlay")?.CancelLifetime();await pending;}
                    typeof(NativeWindow).GetMethod("DisposeWindow",flags)!.Invoke(window,null);
                }
            });
        }
        finally
        {
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    }
}
