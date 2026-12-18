using System.Runtime.InteropServices;
using QuickClip.Library;
using QuickClip.Recording;
using QuickClip.Web;

namespace QuickClip.Tests;

public sealed class NativeShellStorageTests
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string link,string existing,IntPtr security);

    private static ShellStorageRequest Request(string path,long epoch=0,string[]? roots=null,string[]? exclusions=null)
        =>new(new(path,string.Join('\0',roots??[]),string.Join('\0',exclusions??[]),epoch,0,true,true,false),roots??[],exclusions??[]);
    private static ShellStorageValue Value(long bytes)=>new(new("test","test",1000,400,400),new(bytes,bytes,1,false),DateTimeOffset.UtcNow);
    private static async Task<ShellStorageSnapshot> Settled(ShellStorageCache cache,ShellStorageRequest request)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while(true)
        {
            var sample=cache.Poll(request);
            if(!sample.Refreshing&&sample.Value!=null)return sample;
            await Task.Delay(10,deadline.Token);
        }
    }

    [Fact]
    public void Footer_split_keeps_unknown_allocation_neutral_and_real_free_fraction()
    {
        var volume=new ShellVolumeCapacity("test","test",1000,400,400);
        Assert.Equal((0d,1d,0d),QuickClip.NativeUi.NativeWindow.StorageSplit(null));
        var unknown=new ShellStorageValue(volume,null,DateTimeOffset.UtcNow);
        var partial=new ShellStorageValue(volume,new(200,null,1,true),DateTimeOffset.UtcNow);
        Assert.Equal((0d,.6d,.4d),QuickClip.NativeUi.NativeWindow.StorageSplit(unknown));
        Assert.Equal((0d,.6d,.4d),QuickClip.NativeUi.NativeWindow.StorageSplit(partial));
        var known=QuickClip.NativeUi.NativeWindow.StorageSplit(Value(200));
        Assert.Equal(.2,known.Clips,8);Assert.Equal(.4,known.Other,8);Assert.Equal(.4,known.Free,8);
    }

    [Fact]
    public void Real_selected_volume_public_lengths_deduplicate_and_exclude_internal_files()
    {
        using var temp=new Scratch();
        string root=Directory.CreateDirectory(Path.Combine(temp.Path,"recordings")).FullName;
        string old=Directory.CreateDirectory(Path.Combine(temp.Path,"old")).FullName;
        var clip=Path.Combine(root,"clip.mp4");File.WriteAllBytes(clip,new byte[8192]);
        var alias=Path.Combine(old,"alias.mp4");Assert.True(CreateHardLinkW(alias,clip,IntPtr.Zero));
        var extra=Path.Combine(old,"extra.mkv");File.WriteAllBytes(extra,new byte[4096]);
        var pool=Directory.CreateDirectory(SharedReplayManifest.Pool(root)).FullName;
        var internalFile=Path.Combine(pool,"source.mkv");File.WriteAllBytes(internalFile,new byte[6000]);
        var internalAlias=Path.Combine(pool,"alias.mkv");Assert.True(CreateHardLinkW(internalAlias,clip,IntPtr.Zero));
        var excluded=Directory.CreateDirectory(Path.Combine(root,"excluded")).FullName;
        var excludedFile=Path.Combine(excluded,"hidden.mp4");File.WriteAllBytes(excludedFile,new byte[9000]);
        var result=NativeShellStorage.Measure(Request(root,roots:[old],exclusions:["excluded"]),
            _=>([clip,alias,extra,internalFile,internalAlias,excludedFile],false),default);
        Assert.NotNull(result.Volume);
        Assert.Equal(Path.GetPathRoot(root),result.Volume.Root);
        Assert.Equal(new DriveInfo(Path.GetPathRoot(root)!).TotalSize,result.Volume.TotalBytes);
        Assert.InRange(result.Volume.FreeBytes,0,result.Volume.TotalBytes);
        Assert.NotNull(result.Clips);
        Assert.False(result.Clips.Partial);
        Assert.Equal(12288,result.Clips.LogicalBytes);
        Assert.Equal(8192,result.Clips.PrimaryBytes);
        Assert.Equal(3,result.Clips.Files);
        Assert.NotNull(result.PublicAllocationEstimate);
        Assert.Equal(result.Volume.TotalBytes,result.PublicAllocationEstimate+result.OtherUsedEstimate+result.Volume.FreeBytes);
        // The retained/internal-only file never contributes to public accounting.
        Assert.True(File.Exists(internalFile));
    }

    [Fact]
    public void Unknown_partial_budget_and_inconsistent_split_are_not_zero_or_fake_capacity()
    {
        using var temp=new Scratch();
        var root=temp.Path;
        var clip=Path.Combine(root,"clip.mp4");File.WriteAllBytes(clip,new byte[91]);
        var missing=Path.Combine(root,"missing.mp4");
        var unknown=NativeShellStorage.Measure(Request(root),_=>null,default);
        Assert.NotNull(unknown.Volume);Assert.Null(unknown.Clips);Assert.Null(unknown.OtherUsedEstimate);
        var request=Request(root);
        var unready=NativeShellStorage.Measure(request with{Key=request.Key with{SnapshotReady=false}},
            _=>throw new Exception("must not query an unready index"),default);
        Assert.NotNull(unready.Volume);Assert.Null(unready.Clips);
        var wrongVolume=NativeStorageAccounting.Measure([clip],[root],()=>0,default,publicOnly:true,requiredVolume:"wrong");
        Assert.True(wrongVolume.Partial);Assert.Equal(0,wrongVolume.IndexedBytes);
        var unavailable=NativeShellStorage.Measure(Request(Path.Combine(root,"not-present")),_=>throw new Exception("must not query"),default);
        Assert.Null(unavailable.Volume);Assert.Null(unavailable.Clips);
        var partial=NativeShellStorage.Measure(Request(root),_=>([clip,missing],false),default);
        Assert.True(partial.Clips!.Partial);Assert.Equal(91,partial.Clips.LogicalBytes);Assert.Null(partial.PublicAllocationEstimate);
        var truncated=NativeShellStorage.Measure(Request(root),_=>([clip,missing],true),default,1);
        Assert.True(truncated.Clips!.Partial);Assert.Equal(91,truncated.Clips.LogicalBytes);
        var allMissing=NativeShellStorage.Measure(Request(root),_=>([missing],false),default);
        Assert.True(allMissing.Clips!.Partial);Assert.Null(allMissing.Clips.LogicalBytes);
        var empty=NativeShellStorage.Measure(Request(root),_=>([],false),default);
        Assert.False(empty.Clips!.Partial);Assert.Equal(0,empty.Clips.LogicalBytes);
        Assert.Null(Value(700).PublicAllocationEstimate);
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        Assert.Throws<OperationCanceledException>(()=>NativeShellStorage.Measure(Request(root),_=>([clip],false),cancel.Token));
    }

    [Fact]
    public async Task Cache_is_single_flight_rejects_cancelled_root_and_clip_generation_and_expires()
    {
        long now=0;
        int calls=0,active=0,maxActive=0;
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int caller=Environment.CurrentManagedThreadId,worker=caller;
        using var cache=new ShellStorageCache(async (request,ct)=>
        {
            int n=Interlocked.Increment(ref calls);
            int current=Interlocked.Increment(ref active);maxActive=Math.Max(maxActive,current);
            try
            {
                if(n==1)
                {
                    worker=Environment.CurrentManagedThreadId;
                    using var reg=ct.Register(()=>cancelled.TrySetResult());
                    entered.TrySetResult();
                    // Simulate an OS operation that takes time to return after cancellation.
                    await release.Task;
                    return Value(111);
                }
                return Value(request.Key.Destination=="B"?n:999);
            }
            finally{Interlocked.Decrement(ref active);}
        },()=>Interlocked.Read(ref now),ttlMs:100);
        var a=Request("A");var b=Request("B");
        Assert.Null(cache.Poll(a).Value);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotEqual(caller,worker);
        for(int i=0;i<20;i++)Assert.True(cache.Poll(a).Refreshing);
        Assert.Equal(1,calls);
        Assert.Null(cache.Poll(b).Value);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(cache.Poll(b).Refreshing);Assert.Equal(1,calls);
        release.TrySetResult();
        var fresh=await Settled(cache,b);
        Assert.Equal(2,fresh.Value!.Clips!.LogicalBytes);
        Assert.Equal(1,maxActive);
        Assert.Equal(fresh.Value,cache.Poll(b).Value);Assert.Equal(2,calls);
        // Clip mutation (epoch change), same destination, cannot return previous bytes.
        var mutated=Request("B",1);
        Assert.Null(cache.Poll(mutated).Value);
        Assert.Equal(3,(await Settled(cache,mutated)).Value!.Clips!.LogicalBytes);
        cache.Invalidate();
        Assert.Null(cache.Poll(mutated).Value);
        Assert.Equal(4,(await Settled(cache,mutated)).Value!.Clips!.LogicalBytes);
        Interlocked.Exchange(ref now,100);
        var refreshing=cache.Poll(mutated);
        Assert.True(refreshing.Refreshing);Assert.Equal(4,refreshing.Value!.Clips!.LogicalBytes);
        Assert.Equal(5,(await Settled(cache,mutated)).Value!.Clips!.LogicalBytes);
    }

    [Fact]
    public async Task Dispose_and_deadline_cancel_work_and_never_publish_cancelled_values()
    {
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cache=new ShellStorageCache(async (_,ct)=>
        {
            started.TrySetResult();
            try{await Task.Delay(Timeout.Infinite,ct);return Value(1);}
            finally{stopped.TrySetResult();}
        });
        cache.Poll(Request("A"));await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cache.Dispose();await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Throws<ObjectDisposedException>(()=>cache.Poll(Request("A")));
        using var timed=new ShellStorageCache(async (_,ct)=>
        {
            await Task.Delay(Timeout.Infinite,ct);return Value(1);
        },deadline:TimeSpan.FromMilliseconds(100));
        var sample=await Settled(timed,Request("B"));
        Assert.Null(sample.Value!.Volume);Assert.Null(sample.Value.Clips);
    }

    [Fact]
    public async Task Library_snapshot_is_read_only_bounded_and_invalidated_even_during_load()
    {
        int loads=0;long stamp=1;
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service=new LibraryPageService(async ct=>
        {
            int n=Interlocked.Increment(ref loads);
            if(n==1){entered.TrySetResult();await release.Task.WaitAsync(ct);}
            return new LibrarySnapshot([],stamp);
        },()=>stamp,_=>null,new());
        Assert.Null(service.CachedStoragePaths(1));Assert.Equal(0,loads);
        var load=service.PageAsync(new(0,1,"",true,false),0,default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        long epoch=service.StorageEpoch;
        service.Invalidate();Assert.True(service.StorageEpoch>epoch);
        release.TrySetResult();await load;
        Assert.Null(service.CachedStoragePaths(1));Assert.False(service.HasCurrentStorageSnapshot);
        await service.PageAsync(new(0,1,"",true,false),0,default);
        Assert.Equal(2,loads);Assert.True(service.HasCurrentStorageSnapshot);
        Assert.Empty(service.CachedStoragePaths(1)!.Value.Paths);
        stamp++;Assert.Null(service.CachedStoragePaths(1));
    }

    private sealed class Scratch:IDisposable
    {
        internal string Path{get;}=Directory.CreateTempSubdirectory("v22s-").FullName;
        public void Dispose()=>Directory.Delete(Path,true);
    }
}
