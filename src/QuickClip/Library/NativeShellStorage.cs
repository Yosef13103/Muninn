using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using QuickClip.Gallery;

namespace QuickClip.Library;

// OS-reported volume capacity, not a sum of library files.
internal sealed record ShellVolumeCapacity(string Root,string Identity,long TotalBytes,long FreeBytes,long AvailableBytes)
{
    internal long UsedBytes=>TotalBytes-FreeBytes;
    internal double FreeFraction=>(double)FreeBytes/TotalBytes;
}
internal sealed record ShellClipMeasurement(long? LogicalBytes,long? AllocatedBytes,int Files,bool Partial)
{
    internal long? PrimaryBytes { get; init; } = LogicalBytes;
}
internal sealed record ShellStorageValue(ShellVolumeCapacity? Volume,ShellClipMeasurement? Clips,DateTimeOffset MeasuredAt)
{
    // Allocation is an estimate (shared/deduplicated extents are not observable here).
    // Never subtract logical lengths, partial totals or inconsistent measurements.
    internal long? PublicAllocationEstimate=>Volume is {} v && Clips is {Partial:false,AllocatedBytes:long n}
        && n>=0 && n<=v.UsedBytes ? n:null;
    internal long? OtherUsedEstimate=>PublicAllocationEstimate is long n?Volume!.UsedBytes-n:null;
    internal static ShellStorageValue Unknown()=>new(null,null,DateTimeOffset.UtcNow);
}
internal sealed record ShellStorageKey(string Destination,string Sources,string Exclusions,long LibraryEpoch,
    long IndexRevision,bool SnapshotReady,bool IndexEnabled,bool MutationActive);
internal sealed record ShellStorageRequest(ShellStorageKey Key,string[] Sources,string[] Exclusions);
internal sealed record ShellStorageSnapshot(string Destination,ShellStorageValue? Value,bool Refreshing);

internal static class NativeVolumeStorage
{
    internal static ShellVolumeCapacity? Read(string destination)
    {
        try
        {
            string path=LibraryFiles.RootPath(destination);
            if(LibraryFiles.InspectPath(path,true)!=ClipAvailability.Available ||
                LibraryFiles.RootVolume(path) is not {} identity ||
                Path.GetPathRoot(path) is not {} root ||
                LibraryFiles.RootVolume(root)!=identity) return null;
            if(!GetDiskFreeSpaceExW(root,out long available,out long total,out long free))return null;
            // Quotas or a disappearing/changing drive can yield inconsistent counters.
            return total>0&&free>=0&&free<=total&&available>=0&&available<=free
                ?new(root,identity,total,free,available):null;
        }
        catch(Exception ex) when(LibraryFiles.IsAccessError(ex)||ex is ArgumentException or NotSupportedException){return null;}
    }

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceExW(string directory,out long available,out long total,out long free);

    // AllocationSize is a filesystem report, not proof of exclusive clusters or reclaimability.
    internal static long? ReadAllocation(SafeFileHandle handle)
    {
        var attributes=File.GetAttributes(handle);
        if((attributes&(FileAttributes.Compressed|FileAttributes.SparseFile))!=0)return null;
        return GetFileInformationByHandleEx(handle,1,out var info,24)&&info.AllocationSize>=0
            && info.Directory==0 && info.DeletePending==0 ?info.AllocationSize:null;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct FileStandardInfo
    {
        internal long AllocationSize,EndOfFile;
        internal uint Links;
        internal byte DeletePending,Directory;
    }
    [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int informationClass,out FileStandardInfo info,uint size);
}

internal static class NativeShellStorage
{
    internal const int MaxPaths=4096,MaxRoots=128;

    // Read the already-loaded authoritative Gallery snapshot. Never reconcile the index,
    // walk public directories or inventory retained originals for a footer.
    // Pool, trash and recovery allocations stay in other used, never added to public clip bytes.
    internal static ShellStorageValue Measure(ShellStorageRequest request,Func<int,(string[] Paths,bool Truncated)?> cachedPaths,
        CancellationToken token,int maxPaths=MaxPaths)
    {
        token.ThrowIfCancellationRequested();
        var volume=NativeVolumeStorage.Read(request.Key.Destination);
        if(volume==null||!request.Key.IndexEnabled||!request.Key.SnapshotReady||request.Key.MutationActive)
            return new(volume,null,DateTimeOffset.UtcNow);
        var sample=cachedPaths(maxPaths);
        if(sample==null)return new(volume,null,DateTimeOffset.UtcNow);
        bool partial=sample.Value.Truncated||request.Sources.Length>=MaxRoots;
        string primary=LibraryFiles.RootPath(request.Key.Destination);
        var roots=new List<string>();
        foreach(var root in SavedRecordingFolders.Additional(primary,request.Sources.Take(MaxRoots-1)).Prepend(primary))
        {
            token.ThrowIfCancellationRequested();
            if(LibraryFiles.InspectPath(root,true)!=ClipAvailability.Available||
                LibraryFiles.RootVolume(root) is not {} identity){partial=true;continue;}
            if(identity==volume.Identity)roots.Add(root);
        }
        var exclusions=System.Collections.Immutable.ImmutableArray.CreateRange(request.Exclusions);
        var paths=sample.Value.Paths.Take(maxPaths).Where(path=>{token.ThrowIfCancellationRequested();return roots.Any(root=>
            LibraryFiles.Within(path,root)&&!LibraryFiles.IsExcluded(root,path,exclusions))
            &&LibraryFiles.EligibleFile(path);});
        var measured=NativeStorageAccounting.Measure(paths,roots,()=>0,token,maxPaths,
            publicOnly:true,requiredVolume:volume.Identity);
        partial|=measured.Partial||sample.Value.Paths.Length>maxPaths;
        token.ThrowIfCancellationRequested();
        // A remounted/disappeared destination must not receive a previous volume's attribution.
        var current=NativeVolumeStorage.Read(request.Key.Destination);
        if(current?.Identity!=volume.Identity)return new(current,null,DateTimeOffset.UtcNow);
        long? logical=partial&&measured.IndexedFiles==0?null:measured.IndexedBytes;
        return new(current,new(logical,partial?null:measured.IndexedAllocationBytes,measured.IndexedFiles,partial)
            { PrimaryBytes = logical.HasValue && roots.FirstOrDefault() == primary ? measured.PrimaryBytes : null },DateTimeOffset.UtcNow);
    }
}

// One worker per feed, including across invalidation. Poll/Invalidate never perform disk I/O.
// Cancellation is cooperative: a stuck OS operation cannot accumulate a worker queue.
internal sealed class ShellStorageCache : IDisposable
{
    private readonly object gate=new();
    private readonly Func<ShellStorageRequest,CancellationToken,Task<ShellStorageValue>> measure;
    private readonly Func<long> clock;
    private readonly long ttl;
    private readonly TimeSpan deadline;
    private ShellStorageKey? key;
    private ShellStorageValue? value;
    private long finishedAt,generation;
    private bool disposed;
    private Flight? flight;
    private sealed class Flight
    {
        internal readonly CancellationTokenSource Source=new();
        internal Task? Cancellation;
        internal void Cancel()=>Cancellation??=Source.CancelAsync();
    }
    internal ShellStorageCache(Func<ShellStorageRequest,CancellationToken,Task<ShellStorageValue>> measure,
        Func<long>? clock=null,long ttlMs=15000,TimeSpan? deadline=null)
    {
        this.measure=measure;this.clock=clock??(()=>Environment.TickCount64);
        ttl=ttlMs;this.deadline=deadline??TimeSpan.FromSeconds(10);
    }
    internal ShellStorageSnapshot Poll(ShellStorageRequest request)
    {
        lock(gate)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            if(key!=request.Key){InvalidateLocked();key=request.Key;}
            bool expired=value==null||clock()-finishedAt>=ttl;
            if(expired&&flight==null)
            {
                var work=new Flight();flight=work;
                long version=generation;
                var frozen=request with{Sources=request.Sources.ToArray(),Exclusions=request.Exclusions.ToArray()};
                _=Task.Run(()=>RunAsync(work,frozen,version));
            }
            // Never carry old data across a root/index revision. Same-key refresh keeps a
            // dated sample for at most one additional TTL, then shows unknown.
            return new(request.Key.Destination,value!=null&&clock()-finishedAt<ttl*2?value:null,flight!=null);
        }
    }
    private async Task RunAsync(Flight work,ShellStorageRequest request,long version)
    {
        ShellStorageValue result;
        try
        {
            work.Source.CancelAfter(deadline);
            result=await measure(request,work.Source.Token).ConfigureAwait(false);
            work.Source.Token.ThrowIfCancellationRequested();
        }
        catch(OperationCanceledException){result=ShellStorageValue.Unknown();}
        catch(Exception ex) when(ex is not (OutOfMemoryException or StackOverflowException)){result=ShellStorageValue.Unknown();}
        Task? cancellation;
        lock(gate)
        {
            if(!disposed&&version==generation){value=result;finishedAt=clock();}
            flight=null;cancellation=work.Cancellation;
        }
        try{if(cancellation!=null)await cancellation.ConfigureAwait(false);}
        finally{work.Source.Dispose();}
    }
    private void InvalidateLocked(){generation++;value=null;flight?.Cancel();}
    internal void Invalidate(){lock(gate){if(!disposed)InvalidateLocked();}}
    public void Dispose(){lock(gate){if(disposed)return;disposed=true;InvalidateLocked();}}
}
