using System.Diagnostics;
using System.Windows.Controls;
using Rectangle=System.Windows.Shapes.Rectangle;
using System.Windows.Media;
using System.Windows.Threading;
using QuickClip.Media;
using QuickClip.Mpv;
using QuickClip.NativeUi;
using QuickClip.Web;
using Xunit.Abstractions;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class GalleryHoverLifetimeTests(ITestOutputHelper output)
{
    private sealed record Card(int Id,Rectangle Layer);
    private static TaskCompletionSource Signal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Hide(Card card){card.Layer.Fill=null;card.Layer.Opacity=0;}

    // Reproduce the former request-chain algorithm, with explicit accounting of
    // request roots that have entered the task but not reached disposal. This
    // is a controlled retention experiment, not a process-memory benchmark.
    private sealed class OldChain
    {
        private CancellationTokenSource? current;
        internal Task Drain=Task.CompletedTask;
        internal int Owned;
        internal void Start(Card card,Func<Card,CancellationToken,Task> render)
        {
            Stop();
            var cts=new CancellationTokenSource();current=cts;
            var prior=Drain;Owned++;
            Drain=Run();
            async Task Run()
            {
                try
                {
                    await Task.Delay(500,cts.Token);await prior;
                    if(ReferenceEquals(current,cts))await render(card,cts.Token);
                }
                catch(OperationCanceledException)when(cts.IsCancellationRequested){}
                finally
                {
                    await prior;
                    Hide(card);cts.Dispose();Owned--;
                }
            }
        }
        internal void Stop(){var old=current;current=null;old?.Cancel();}
    }

    [Fact]
    public Task Churn_during_decoder_teardown_retains_only_running_and_latest_card()=>NativeOverlayTests.Sta(async()=>
    {
        const int count=512;
        var old=new OldChain();
        var oldStarted=Signal();var oldRelease=Signal();
        old.Start(new(0,new Rectangle()),async(_,_)=>{oldStarted.TrySetResult();await oldRelease.Task;});
        await oldStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        int legacyOwned;
        try
        {
            for(int i=1;i<=count;i++)old.Start(new(i,new Rectangle()),(_,_)=>Task.CompletedTask);
            old.Stop();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            legacyOwned=old.Owned;Assert.Equal(count+1,legacyOwned);
        }
        finally{oldRelease.TrySetResult();await old.Drain;}
        Assert.Equal(0,old.Owned);

        var started=Signal();var release=Signal();var next=Signal();var cancelled=Signal();
        var rendered=new List<int>();var failures=new List<Exception>();
        using var lifetime=new CancellationTokenSource();
        var queue=new GalleryHoverLifetime<Card>(Dispatcher.CurrentDispatcher,lifetime.Token,async(card,ct)=>
        {
            rendered.Add(card.Id);
            if(card.Id==0)
            {
                using var registration=ct.Register(()=>cancelled.TrySetResult());
                started.TrySetResult();await release.Task;
            }
            else{next.TrySetResult();await Task.Delay(Timeout.Infinite,ct);}
        },Hide,failures.Add);
        var first=new Card(0,new Rectangle{Fill=Brushes.Red,Opacity=1});
        queue.Start(first);await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var drain=queue.Drain;
        int maxOwned=queue.OwnedCount;
        try
        {
            for(int i=1;i<=count;i++)
            {
                queue.Start(new(i,new Rectangle{Fill=Brushes.Blue,Opacity=1}));
                maxOwned=Math.Max(maxOwned,queue.OwnedCount);
                Assert.Same(drain,queue.Drain);
            }
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Null(first.Layer.Fill);
            Assert.Equal(2,queue.OwnedCount);
            Assert.Equal(count,queue.Current!.Id);
            Assert.Single(rendered);
            // Give latest card its full dwell while the former decoder drains.
            await Task.Delay(550);
            Assert.Single(rendered);
        }
        finally{release.TrySetResult();}
        await next.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(new[]{0,count},rendered);
        var last=queue.Current!;
        queue.Stop();await queue.Drain.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(0,queue.OwnedCount);Assert.Null(queue.Current);
        Assert.Null(last.Layer.Fill);Assert.Empty(failures);
        output.WriteLine($"HOVER_ROOTS old={legacyOwned} newMax={maxOwned} afterDrain={queue.OwnedCount} churn={count} rendered={rendered.Count}");
    });

    [Fact]
    public Task Lifetime_cancelled_while_latest_candidate_waits_does_not_open_another_decoder()=>NativeOverlayTests.Sta(async()=>
    {
        using var life=new CancellationTokenSource();
        var started=Signal();var release=Signal();
        var rendered=new List<int>();var retired=new List<int>();var failures=new List<Exception>();
        var queue=new GalleryHoverLifetime<Card>(Dispatcher.CurrentDispatcher,life.Token,async(card,ct)=>
        {
            rendered.Add(card.Id);
            started.TrySetResult();await release.Task;
        },card=>{retired.Add(card.Id);Hide(card);},failures.Add);
        queue.Start(new(0,new Rectangle()));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        try
        {
            for(int i=1;i<=512;i++)queue.Start(new(i,new Rectangle()));
            Assert.Equal(2,queue.OwnedCount);
            Assert.Equal(512,queue.Current!.Id);
            life.Cancel();
        }
        finally{release.TrySetResult();}
        await queue.Drain.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(new[]{0},rendered);
        Assert.Equal(Enumerable.Range(0,513),retired);
        Assert.Null(queue.Current);Assert.Equal(0,queue.OwnedCount);Assert.Empty(failures);
        queue.Start(new(513,new Rectangle()));
        Assert.Null(queue.Current);
    });

    [Fact]
    public Task Navigation_cancels_dwell_and_actual_decoder_and_blocks_stale_frames()=>NativeOverlayTests.Sta(async()=>
    {
        string dir=Path.Combine(Path.GetTempPath(),"hover-navigation-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path=Path.Combine(dir,"fixture.mp4");
        try
        {
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=640x360:rate=30","-t","6","-an",
                "-c:v","libx264","-preset","ultrafast","-threads","2",path]);
            var dispatcher=Dispatcher.CurrentDispatcher;
            var frameReady=Signal();var failures=new List<Exception>();
            using var life=new CancellationTokenSource();
            int opened=0,frames=0,active=0,maximum=0;
            GalleryHoverLifetime<Card>? queue=null;
            queue=new(dispatcher,life.Token,async(card,ct)=>
            {
                opened++;maximum=Math.Max(maximum,++active);
                try
                {
                    var pin=MediaSource.HoldVerifiedPaths([MediaSource.Capture(path)],ct);
                    var source=new PlaybackSource(pin.Paths[0],pin.Reads,null);
                    await Task.Run(()=>MpvSoftwarePreview.Run(source,frame=>
                        dispatcher.InvokeAsync(()=>
                        {
                            if(!ReferenceEquals(queue!.Current,card)||ct.IsCancellationRequested)return;
                            card.Layer.Fill=new ImageBrush(frame);card.Layer.Opacity=1;
                            frames++;frameReady.TrySetResult();
                        },DispatcherPriority.Background,ct).Task.GetAwaiter().GetResult(),ct));
                }
                finally{active--;}
            },Hide,failures.Add);
            // Rapid leave/recycle while dwell is pending.
            for(int i=0;i<32;i++){queue.Start(new(i,new Rectangle()));queue.Stop();}
            await queue.Drain.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(0,opened);
            var first=new Card(100,new Rectangle());
            var clock=Stopwatch.StartNew();queue.Start(first);
            await frameReady.Task.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.True(clock.ElapsedMilliseconds>=450,"Dwell bypassed");
            Assert.NotNull(first.Layer.Fill);
            // Simulate navigation's Stop + await Drain, with an intervening
            // candidate card that must never acquire a decoder.
            var pending=new Card(101,new Rectangle());
            queue.Start(pending);
            queue.Stop();
            int before=frames;
            await queue.Drain.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal(0,active);Assert.Equal(1,opened);Assert.Equal(1,maximum);
            Assert.Null(first.Layer.Fill);Assert.Null(pending.Layer.Fill);
            Assert.Null(queue.Current);Assert.Equal(0,queue.OwnedCount);
            using(var exclusive=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None)){}
            await Task.Delay(100);Assert.Equal(before,frames);Assert.Empty(failures);
            output.WriteLine($"HOVER_NAVIGATION opened={opened} frames={frames} maxDecoders={maximum} retained={queue.OwnedCount} firstAndDrainMs={clock.ElapsedMilliseconds}");
            // Session lifetime cancellation during dwell must also release the queue.
            queue.Start(new(102,new Rectangle()));life.Cancel();
            await queue.Drain.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(1,opened);Assert.Equal(0,queue.OwnedCount);
        }
        finally{Directory.Delete(dir,true);}
    });
}
