using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.NativeUi;
using Muninn.Web;

namespace Muninn.Tests;

[Collection("Exclusive routing settings file")]
public sealed class NativeMediaLaneResponsivenessTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(12);
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public Task Trash_back_scroll_and_cancel_remain_available_while_purge_is_slow()=>NativeOverlayTests.Sta(async()=>
    {
        var entry=new NativeTrashJournal.Entry(Guid.NewGuid(),Guid.NewGuid(),"Fixture",@"C:\Fixture\C.mp4",
            DateTimeOffset.UtcNow,42,true,false,null){CanPurge=true};
        var started=Gate();
        var finished=Gate();
        using var cancel=new CancellationTokenSource();
        bool backed=false;
        var view=new NativeTrashWorkspace(_=>Task.FromResult(new[]{entry}),(_,_)=>throw new InvalidOperationException(),
            async(_,_,token)=>
            {
                started.SetResult();
                try { await Task.Delay(Timeout.Infinite,token); }
                finally { finished.TrySetResult(); }
                throw new InvalidOperationException("The fixture should be cancelled.");
            },work=>work(cancel.Token),()=>backed=true,()=>cancel.Cancel(),default);
        await view.LoadAsync().WaitAsync(Deadline);
        view.Measure(new Size(900,600));view.Arrange(new Rect(0,0,900,600));view.UpdateLayout();
        var list=Find<ListBox>(view,"TrashEntries");
        Find<Button>(view,"TrashDelete:"+entry.Id.ToString("N")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            await started.Task.WaitAsync(Deadline);
            long inputStart=Stopwatch.GetTimestamp();
            var turn=Dispatcher.CurrentDispatcher.InvokeAsync(()=>true,DispatcherPriority.Input);
            Assert.True(await turn.Task.WaitAsync(Deadline));
            output.WriteLine($"Trash Dispatcher input with purge held: {Stopwatch.GetElapsedTime(inputStart).TotalMilliseconds:F1} ms");
            Assert.True(Find<Button>(view,"TrashBack").IsEnabled);
            Assert.True(list.IsEnabled);
            Find<Button>(view,"TrashBack").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(backed);
            Assert.False(finished.Task.IsCompleted);
            Assert.True(Find<Button>(view,"TrashCancelOperation").IsEnabled);
            Find<Button>(view,"TrashCancelOperation").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await finished.Task.WaitAsync(Deadline);
        }
        finally { cancel.Cancel(); await view.DrainAsync(); }
    });

    [Fact]
    public async Task Busy_A_allows_native_open_and_export_B_and_verified_delete_C()
    {
        Assert.True(AppSettings.SaveDisabled);
        var s=AppSettings.Current;
        var old=(s.ClipsFolder,s.AdditionalClipSources,s.LibraryExclusions,s.EnableLibraryIndex,s.MediaJobConcurrency,s.TrashRetentionDays,s.NativeAfterExport);
        var scratch=Directory.CreateTempSubdirectory("muninn-lanes-");
        var releaseA=Gate();
        var aStarted=Gate();
        Guid aJob=Guid.Empty;
        Guid bJob=Guid.Empty;
        try
        {
            string clips=scratch.CreateSubdirectory("clips").FullName;
            string outDir=scratch.CreateSubdirectory("exports").FullName;
            string a=Path.Combine(clips,"A.mp4"), b=Path.Combine(clips,"B.mp4"), c=Path.Combine(clips,"C.mp4");
            foreach(var (path,color,title) in new[]{(a,"red","A"),(b,"green","B"),(c,"blue","C")})
            {
                await MediaFixture.Run(["-f","lavfi","-i",$"color=c={color}:s=160x90:r=12","-t","2","-an",
                    "-c:v","libx264","-threads","1","-pix_fmt","yuv420p",path]);
                ClipDetailsStore.Write(path,new ClipDetails(DateTimeOffset.UtcNow,"Fixture",title));
            }
            s.ClipsFolder=clips;s.AdditionalClipSources=[];s.LibraryExclusions=[];s.EnableLibraryIndex=true;
            s.MediaJobConcurrency=1;s.TrashRetentionDays=14;s.NativeAfterExport=AppSettings.ExportNothing;
            await NativeOverlayTests.Sta(async()=>
            {
                var window=new NativeWindow();
                var t=typeof(NativeWindow);
                T Field<T>(string name)=>(T)t.GetField(name,Private)!.GetValue(window)!;
                void Navigate(string destination)=>t.GetMethod("Navigate",Private)!.Invoke(window,[destination]);
                Task Call(string name,params object?[] args)=>(Task)t.GetMethod(name,Private)!.Invoke(window,args)!;
                var visual=(FrameworkElement)window.Content;
                void Layout(){visual.Measure(new Size(1120,760));visual.Arrange(new Rect(0,0,1120,760));visual.UpdateLayout();}
                try
                {
                    t.GetField("libraryReady",Private)!.SetValue(window,true);
                    await Call("RefreshAsync",true,false,false).WaitAsync(Deadline);
                    var listed=Field<ClipDto[]>("clips");
                    var aClip=listed.Single(q=>q.Title=="A");
                    var bClip=listed.Single(q=>q.Title=="B");
                    var cClip=listed.Single(q=>q.Title=="C");
                    var sourceA=MediaSource.Capture(a);
                    var queuedA=MediaJobs.Current.Submit(new("Held fixture export A",false,[sourceA],Path.Combine(outDir,"a.mp4"),async(_,token)=>
                    {
                        aStarted.SetResult();
                        await releaseA.Task.WaitAsync(token);
                        return a;
                    }){PublishesOutput=false});
                    aJob=queuedA.Id;
                    await aStarted.Task.WaitAsync(Deadline);
                    var session=Field<NativeLibrarySession>("session");
                    Assert.Equal(0,(await session.MoveToTrashAsync([aClip.Id],default).WaitAsync(Deadline)).Completed);
                    Assert.True(File.Exists(a));

                    long openStarted=Stopwatch.GetTimestamp();
                    await window.OpenClipAsync(bClip,"Quick Edit").WaitAsync(Deadline);
                    output.WriteLine($"Native open B while A held: {Stopwatch.GetElapsedTime(openStarted).TotalMilliseconds:F1} ms");
                    Assert.Equal(bClip.Id,Field<ClipDto>("activeClip").Id);
                    Assert.NotNull(Field<NativeEditView>("edit"));
                    string outputB=Path.Combine(outDir,"b-edit.mp4");
                    var oldIds=MediaJobs.Current.Snapshot().Select(x=>x.Id).ToHashSet();
                    long queueStarted=Stopwatch.GetTimestamp();
                    await Call("QueueExportAsync",false,null,outputB,null).WaitAsync(Deadline);
                    output.WriteLine($"Native export admission for B: {Stopwatch.GetElapsedTime(queueStarted).TotalMilliseconds:F1} ms");
                    var pendingB=Assert.Single(MediaJobs.Current.Snapshot().Where(x=>!oldIds.Contains(x.Id)));
                    bJob=pendingB.Id;
                    Assert.Equal(MediaJobState.Queued,pendingB.State);
                    Navigate("Jobs");Layout();
                    var jobsOverlay=Field<NativeOverlaySession>("activeOverlay");
                    Assert.NotNull(jobsOverlay);
                    var jobs=Find<DockPanel>(visual,"JobsWorkspace");
                    jobs.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                    Layout();
                    Assert.True(Find<Button>(jobs,"CancelJob"+bJob.ToString("N")).IsEnabled);
                    jobsOverlay.RequestDismiss(false);
                    await jobsOverlay.Dismissed.WaitAsync(Deadline);

                    Navigate("Clips");
                    await Until(()=>Field<string>("page")=="Clips"&&!Field<bool>("transition"));
                    var delete=Call("TrashClipsAsync",new object?[]{new[]{cClip.Id}});
                    await Until(()=>Field<NativeOverlaySession?>("activeOverlay")!=null);
                    Field<NativeOverlaySession>("activeOverlay").Complete();
                    await delete.WaitAsync(Deadline);
                    Assert.False(File.Exists(c));
                    Assert.False(queuedA.Completion.IsCompleted);
                    Assert.Equal(MediaJobState.Queued,MediaJobs.Current.Snapshot().Single(j=>j.Id==bJob).State);
                    Assert.True(File.Exists(b));
                    Assert.NotNull(MediaJobs.Current.CompletionFor(bJob));

                    var retained=Assert.Single(await session.TrashInventoryAsync(default),entry=>entry.Original==c);
                    Assert.Equal("C",retained.Title);
                    Assert.Equal(1,(await session.PurgeTrashAsync([retained.Id],true,default).WaitAsync(Deadline)).Completed);
                    Assert.DoesNotContain(await session.TrashInventoryAsync(default),entry=>entry.Id==retained.Id);
                    Assert.False(queuedA.Completion.IsCompleted);
                    Assert.False(File.Exists(outputB));

                    // A's independent cancellation must not cancel queued B, and B's output
                    // is not reported until its own verified publication completes.
                    MediaJobs.Current.Cancel(aJob);
                    Assert.Equal(MediaJobState.Cancelled,(await queuedA.Completion.WaitAsync(Deadline)).State);
                    var result=await MediaJobs.Current.CompletionFor(bJob)!.WaitAsync(Deadline);
                    Assert.True(result.State==MediaJobState.Completed,result.Message);
                    Assert.True(File.Exists(outputB));
                    Assert.True(File.Exists(a));Assert.True(File.Exists(b));
                }
                finally
                {
                    releaseA.TrySetResult();
                    foreach(var id in new[]{aJob,bJob}.Where(x=>x!=Guid.Empty))
                    {
                        MediaJobs.Current.Cancel(id);
                        if(MediaJobs.Current.CompletionFor(id) is {} completion) await completion.WaitAsync(Deadline);
                    }
                    Field<NativeOverlaySession?>("activeOverlay")?.CancelLifetime();
                    await Call("DisposeMediaAsync",false);
                    t.GetMethod("DisposeWindow",Private)!.Invoke(window,null);
                }
            });
        }
        finally
        {
            releaseA.TrySetResult();
            (s.ClipsFolder,s.AdditionalClipSources,s.LibraryExclusions,s.EnableLibraryIndex,s.MediaJobConcurrency,s.TrashRetentionDays,s.NativeAfterExport)=old;
            scratch.Delete(true);
        }
    }

    [Fact]
    public Task Close_cancels_active_file_and_media_work_but_waits_for_their_cleanup()=>NativeOverlayTests.Sta(async()=>
    {
        var window=new NativeWindow();
        typeof(NativeWindow).GetField("page",Private)!.SetValue(window,"Recently Deleted");
        var fileStarted=Gate();
        var fileCancelled=Gate();
        var fileRelease=Gate();
        var encodeStarted=Gate();
        var encodeCancelled=Gate();
        var encodeRelease=Gate();
        var queue=new MediaJobs(new MediaOwnership(),()=>1);
        using var scratch = new ScratchDirectory();
        Func<CancellationToken,Task> file=async token=>
        {
            fileStarted.SetResult();
            using var listener=token.Register(()=>fileCancelled.TrySetResult());
            await fileRelease.Task;
            token.ThrowIfCancellationRequested();
        };
        var active=(Task)typeof(NativeWindow).GetMethod("RunTrashWorkspaceAsync",Private)!.Invoke(window,[file])!;
        var a=queue.Submit(new("Active shutdown fixture",false,[],Path.Combine(scratch.Path,"a.mp4"),async(_,token)=>
        {
            encodeStarted.SetResult();
            using var listener=token.Register(()=>encodeCancelled.TrySetResult());
            await encodeRelease.Task;
            token.ThrowIfCancellationRequested();
            return "";
        }){PublishesOutput=false});
        bool queuedStarted=false;
        var b=queue.Submit(new("Queued shutdown fixture",false,[],Path.Combine(scratch.Path,"b.mp4"),(_,_) =>
        {
            queuedStarted=true;
            return Task.FromResult("");
        }){PublishesOutput=false});
        Task<bool>? close=null;
        Task? stop=null;
        try
        {
            await Task.WhenAll(fileStarted.Task,encodeStarted.Task).WaitAsync(Deadline);
            close=window.RequestCloseAsync();
            stop=queue.StopAsync();
            await Task.WhenAll(fileCancelled.Task,encodeCancelled.Task).WaitAsync(Deadline);
            Assert.False(close.IsCompleted);
            Assert.False(stop.IsCompleted);
            Assert.Equal(MediaJobState.Cancelled,(await b.Completion.WaitAsync(Deadline)).State);
            Assert.False(queuedStarted);
            var input=Dispatcher.CurrentDispatcher.InvokeAsync(()=>true,DispatcherPriority.Input);
            Assert.True(await input.Task.WaitAsync(Deadline));
            fileRelease.TrySetResult();encodeRelease.TrySetResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>active.WaitAsync(Deadline));
            Assert.True(await close.WaitAsync(Deadline));
            await stop.WaitAsync(Deadline);
            Assert.Equal(MediaJobState.Cancelled,(await a.Completion.WaitAsync(Deadline)).State);
        }
        finally
        {
            fileRelease.TrySetResult();encodeRelease.TrySetResult();
            await queue.StopAsync().WaitAsync(Deadline);
            if(close==null||!await close.WaitAsync(Deadline))
                typeof(NativeWindow).GetMethod("DisposeWindow",Private)!.Invoke(window,null);
        }
    });

    [Fact]
    public async Task Held_post_purge_inventory_allows_back_unrelated_open_and_jobs_before_it_settles()
    {
        Assert.True(AppSettings.SaveDisabled);
        var settings=AppSettings.Current;
        var prior=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        using var scratch=new ScratchDirectory();
        string clips=Directory.CreateDirectory(Path.Combine(scratch.Path,"clips")).FullName;
        string movie=Path.Combine(clips,"Other.mp4");
        await MediaFixture.Run(["-f","lavfi","-i","color=c=green:s=160x90:r=12","-t","2","-an",
            "-c:v","libx264","-threads","1","-pix_fmt","yuv420p",movie]);
        ClipDetailsStore.Write(movie,new ClipDetails(DateTimeOffset.UtcNow,"Fixture","Other"));
        settings.ClipsFolder=clips;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
        try
        {
            await NativeOverlayTests.Sta(async()=>
            {
                var window=new NativeWindow();
                var t=typeof(NativeWindow);
                T Field<T>(string name)=>(T)t.GetField(name,Private)!.GetValue(window)!;
                void Navigate(string destination)=>t.GetMethod("Navigate",Private)!.Invoke(window,[destination]);
                Task Call(string name,params object?[] args)=>(Task)t.GetMethod(name,Private)!.Invoke(window,args)!;
                var visual=(FrameworkElement)window.Content;
                var holder=(ContentControl)window.FindName("OtherWorkspace");
                void Layout(){visual.Measure(new Size(1120,760));visual.Arrange(new Rect(0,0,1120,760));visual.UpdateLayout();}
                var purgeStarted=Gate();var purgeRelease=Gate();
                var inventoryStarted=Gate();var inventoryRelease=Gate();
                int inventories=0,purges=0;
                bool purged=false;
                var entry=new NativeTrashJournal.Entry(Guid.NewGuid(),Guid.NewGuid(),"Fixture",@"C:\Fixture\retained.mp4",
                    DateTimeOffset.UtcNow,42,true,false,null){CanPurge=true};
                async Task<NativeTrashJournal.Entry[]> Inventory(CancellationToken token)
                {
                    if(++inventories==2)
                    {
                        inventoryStarted.SetResult();
                        await inventoryRelease.Task.WaitAsync(token);
                    }
                    return purged?[]:[entry];
                }
                NativeTrashWorkspace Build()=>new(Inventory,(_,_)=>throw new InvalidOperationException(),async(ids,_,token)=>
                {
                    Assert.Equal([entry.Id],ids);purges++;
                    purgeStarted.SetResult();await purgeRelease.Task.WaitAsync(token);purged=true;
                    return new NativeLibrarySession.TrashOperation(Guid.Empty,1,[],false);
                },work=>Call("RunTrashWorkspaceAsync",work),()=>Navigate("Clips"),()=>{},default);
                try
                {
                    t.GetField("libraryReady",Private)!.SetValue(window,true);
                    await Call("RefreshAsync",true,false,false).WaitAsync(Deadline);
                    var other=Assert.Single(Field<ClipDto[]>("clips"));
                    t.GetField("page",Private)!.SetValue(window,"Recently Deleted");
                    var first=Build();holder.Content=first;holder.Visibility=Visibility.Visible;
                    await first.LoadAsync().WaitAsync(Deadline);Layout();
                    var red=Find<Button>(first,"TrashDelete:"+entry.Id.ToString("N"));
                    red.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await purgeStarted.Task.WaitAsync(Deadline);
                    Assert.True(Find<Button>(first,"TrashBack").IsEnabled);
                    Assert.True(Find<ListBox>(first,"TrashEntries").IsEnabled);
                    red.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // same entry already in flight
                    Assert.Equal(1,purges);
                    Assert.False(inventoryStarted.Task.IsCompleted);
                    purgeRelease.TrySetResult();
                    await inventoryStarted.Task.WaitAsync(Deadline);

                    long inputStart=Stopwatch.GetTimestamp();
                    var turn=Dispatcher.CurrentDispatcher.InvokeAsync(()=>true,DispatcherPriority.Input);
                    Assert.True(await turn.Task.WaitAsync(Deadline));
                    output.WriteLine($"Post-purge inventory held, WPF input: {Stopwatch.GetElapsedTime(inputStart).TotalMilliseconds:F1} ms");
                    Assert.True(Find<Button>(first,"TrashBack").IsEnabled);
                    Assert.True(Find<ListBox>(first,"TrashEntries").IsEnabled);
                    Assert.True(Find<Button>(first,"TrashCancelOperation").IsEnabled);
                    red.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(1,purges);

                    Find<Button>(first,"TrashBack").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Until(()=>Field<string>("page")=="Clips");
                    await window.OpenClipAsync(other,"Watch").WaitAsync(Deadline);
                    Assert.Equal(other.Id,Field<ClipDto>("activeClip").Id);
                    Navigate("Jobs");Layout();
                    var jobs=Field<NativeOverlaySession>("activeOverlay");
                    Assert.NotNull(jobs);
                    Assert.NotNull(Find<DockPanel>(visual,"JobsWorkspace"));
                    Assert.False(inventoryRelease.Task.IsCompleted);
                    jobs.RequestDismiss(false);await jobs.Dismissed.WaitAsync(Deadline);

                    inventoryRelease.TrySetResult();
                    await Until(()=>Field<TaskCompletionSource?>("trashWorkspaceIdle")==null);
                    await Call("LeaveMediaAsync",false).WaitAsync(Deadline);
                    t.GetField("page",Private)!.SetValue(window,"Recently Deleted");
                    var returned=Build();holder.Content=returned;await returned.LoadAsync().WaitAsync(Deadline);Layout();
                    Assert.Empty(Find<ListBox>(returned,"TrashEntries").Items);
                    Assert.Equal(3,inventories); // one initial, one stale detached, and one return receipt
                    Assert.Equal(1,purges);
                }
                finally
                {
                    purgeRelease.TrySetResult();inventoryRelease.TrySetResult();
                    if(Field<TaskCompletionSource?>("trashWorkspaceIdle") is {} pending)await pending.Task.WaitAsync(Deadline);
                    Field<NativeOverlaySession?>("activeOverlay")?.CancelLifetime();
                    await Call("DisposeMediaAsync",false);
                    t.GetMethod("DisposeWindow",Private)!.Invoke(window,null);
                }
            });
        }
        finally
        {
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=prior;
        }
    }

    private sealed class ScratchDirectory : IDisposable
    {
        private readonly DirectoryInfo directory=Directory.CreateTempSubdirectory("shutdown-lanes-");
        internal string Path=>directory.FullName;
        public void Dispose()=>directory.Delete(recursive:true);
    }

    private static async Task Until(Func<bool> condition)
    {
        using var stop=new CancellationTokenSource(Deadline);
        while(!condition())await Task.Delay(10,stop.Token);
    }

    private static T Find<T>(DependencyObject root,string id) where T:FrameworkElement =>
        Walk(root).OfType<T>().Distinct().Single(x=>AutomationProperties.GetAutomationId(x)==id);

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        if(root is ListBox list)
            foreach(var item in list.Items.OfType<DependencyObject>())
                foreach(var child in Walk(item))yield return child;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Walk(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
}
