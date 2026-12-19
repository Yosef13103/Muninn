using Muninn.Gallery;
using Muninn.Recording;
using Muninn.Media;

namespace Muninn.Library;

// File lengths, not allocated clusters, reclaimable bytes, or logical clip durations.
// A shared pool can have references outside the current index: never infer deletability.
internal sealed record NativeStorageUsage(long IndexedBytes,long PoolBytes,long UniqueBytes,
    long UnverifiedBytes,int IndexedFiles,int PoolFiles,int UnavailableEntries,bool Truncated,long RecoveryBytes)
{
    internal bool Partial=>UnavailableEntries!=0||Truncated||UnverifiedBytes!=0;
    // Separate logical retained file lengths; not unique or reclaimed bytes.
    internal long TrashRetainedBytes { get; init; }
    internal long PrimaryBytes { get; init; }
    internal long? IndexedAllocationBytes { get; init; }
    internal BetaDiskUsage? Disk { get; init; }
    // Whether Disk is a coherent single-volume snapshot (UI track B presents it; this only reports).
    internal DiskValidity DiskValidity { get; init; }
    internal DateTimeOffset? DiskMeasuredAt { get; init; }
}
internal enum DiskValidity
{
    /// <summary>No destination, or its volume could not be read: no capacity is shown.</summary>
    Unavailable,
    /// <summary>A different volume answered at the end of the scan: nothing from either is shown.</summary>
    VolumeChanged,
    /// <summary>Same volume, but free space moved materially during the scan: categories are not attributed.</summary>
    Changing,
    /// <summary>Same volume, stable free space, categories measured in this refresh.</summary>
    Measured,
    /// <summary>This refresh was not coherent; Disk is the last measured snapshot of the same volume (see DiskMeasuredAt).</summary>
    Retained,
}
// The last coherent snapshot per destination volume, so a refresh during recording or copying never
// replaces a good same-volume picture with a mixed one, and never shows another volume's numbers.
internal static class CapacitySnapshots
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, (BetaDiskUsage Disk, DateTimeOffset At)> Last = new(StringComparer.OrdinalIgnoreCase);
    internal static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);
    internal static (BetaDiskUsage? Disk, DiskValidity Validity, DateTimeOffset? At) Stabilize(string destination,
        BetaDiskUsage? disk, DiskValidity validity, DateTimeOffset now)
    {
        lock (Gate)
        {
            if (validity == DiskValidity.Measured && disk is { Attributed: true })
            {
                Last[destination] = (disk, now);
                return (disk, validity, now);
            }
            if (validity is DiskValidity.Unavailable or DiskValidity.VolumeChanged)
            {
                Last.Remove(destination);
                return (null, validity, null);
            }
            if (validity == DiskValidity.Changing && disk != null && Last.TryGetValue(destination, out var last) && now - last.At <= MaxAge &&
                last.Disk.Volume.Identity == disk.Volume.Identity)
                return (last.Disk, DiskValidity.Retained, last.At);
            return (disk, validity, disk == null ? null : now);
        }
    }
    internal static void Clear() { lock (Gate) Last.Clear(); }
}
internal static class NativeStorageAccounting
{
    internal static NativeStorageUsage Measure(IEnumerable<string> indexed,IReadOnlyList<string> roots,
        Func<long> recoveryBytes,CancellationToken token,int maxEntries=100_000,bool publicOnly=false,string? requiredVolume=null,
        string? destination=null,MediaSource[]? replacements=null,MediaSource[]? deleted=null,
        Func<string,ShellVolumeCapacity?>? readVolume=null,Func<DateTimeOffset>? clock=null)
    {
        readVolume??=NativeVolumeStorage.Read;
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var identities=new HashSet<(string,long)>();
        var categoryIdentities=new HashSet<(bool,string,long)>();
        long indexBytes=0,poolBytes=0,unique=0,unknown=0,primaryBytes=0;
        int clips=0,poolFiles=0,unavailable=0,visited=0;
        bool truncated=false;
        long? allocated=publicOnly?0:null;
        var volume=destination==null?null:readVolume(destination);
        var allocationIds=new HashSet<(string,long)>();
        var allocation=new long[3];
        bool allocationPartial=false;
        void Attribute(Microsoft.Win32.SafeHandles.SafeFileHandle handle,FileStamp stamp,int category)
        {
            if(volume==null)return;
            if(stamp.Identity is not {} identity){allocationPartial=true;return;}
            if(!identity.StartsWith(volume.Identity+":",StringComparison.OrdinalIgnoreCase))return;
            if(!allocationIds.Add((identity,stamp.Created)))return;
            if(NativeVolumeStorage.ReadAllocation(handle) is not long bytes){allocationPartial=true;return;}
            allocation[category]=checked(allocation[category]+bytes);
        }
        bool Budget()
        {
            token.ThrowIfCancellationRequested();
            if(visited>=maxEntries){truncated=true;return false;}
            visited++;return true;
        }
        void FileEntry(string path,bool pool)
        {
            if(!paths.Add(path))return;
            try
            {
                if(LibraryFiles.InspectPath(path,false)!=ClipAvailability.Available){unavailable++;return;}
                using var handle=LibraryFiles.OpenMedia(path);
                var stamp=LibraryFiles.ReadStamp(handle);
                if(requiredVolume!=null&&(stamp.Identity==null||!stamp.Identity.StartsWith(requiredVolume+":",StringComparison.OrdinalIgnoreCase))){unavailable++;return;}
                if(pool)poolFiles++;else clips++;
                // Match the limit's logical size per public filename, even for hard links.
                if (publicOnly && roots.Count != 0 && LibraryFiles.Within(path, roots[0]))
                    primaryBytes = checked(primaryBytes + stamp.Bytes);
                if(stamp.Identity is not {} id){unknown+=stamp.Bytes;return;}
                if(categoryIdentities.Add((pool,id,stamp.Created)))
                {
                    if(pool)poolBytes+=stamp.Bytes;else
                    {
                        indexBytes+=stamp.Bytes;
                        if(publicOnly)allocated+=NativeVolumeStorage.ReadAllocation(handle);
                    }
                }
                if(identities.Add((id,stamp.Created)))unique+=stamp.Bytes;
                Attribute(handle,stamp,0);
            }
            catch(Exception ex) when(LibraryFiles.IsAccessError(ex)){unavailable++;}
        }
        foreach(var path in indexed)
        {
            if(!Budget())break;
            if(!roots.Any(r=>LibraryFiles.Within(path,r))||ClipLibrary.IsMomentsPath(path)||ClipLibrary.IsSourcePoolPath(path))
            {unavailable++;continue;}
            FileEntry(path,false);
        }
        foreach(var root in publicOnly?Enumerable.Empty<string>():roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if(truncated)break;
            token.ThrowIfCancellationRequested();
            if(ClipLibrary.IsMomentsPath(root)||LibraryFiles.InspectPath(root,true)!=ClipAvailability.Available){unavailable++;continue;}
            foreach(var pool in SharedReplayManifest.Pools(root))
            {
                var state=LibraryFiles.InspectPath(pool,true);
                if(state==ClipAvailability.Missing)continue;
                if(state!=ClipAvailability.Available){unavailable++;continue;}
                Walk(pool,0);
            }
        }
        void Walk(string dir,int depth)
        {
            if(truncated)return;
            if(depth>16){truncated=true;return;}
            try
            {
                using var pin=LibraryFiles.OpenSafeDirectory(dir);
                foreach(var entry in Directory.EnumerateFileSystemEntries(dir))
                {
                    if(!Budget())return;
                    try
                    {
                        var attr=File.GetAttributes(entry);
                        if(LibraryFiles.IsUnavailable(attr)){unavailable++;continue;}
                        if((attr&FileAttributes.Directory)!=0)Walk(entry,depth+1);
                        else FileEntry(entry,true);
                    }
                    catch(Exception ex) when(LibraryFiles.IsAccessError(ex)){unavailable++;}
                    if(truncated)return;
                }
            }
            catch(Exception ex) when(LibraryFiles.IsAccessError(ex)){unavailable++;}
        }
        token.ThrowIfCancellationRequested();
        // Recovery inventory is separate, deliberately not added to the unique
        // total: a hardlink could also occur in either measured category.
        void AttributeRetained(MediaSource[]? entries,int category)
        {
            foreach(var source in entries??[])
            {
                if(!Budget())break;
                if(!roots.Any(root=>LibraryFiles.Within(source.Path,root))||ClipLibrary.IsMomentsPath(source.Path))
                {allocationPartial=true;continue;}
                try
                {
                    using var handle=source.OpenVerified();
                    Attribute(handle,source.Stamp,category);
                }
                catch(Exception ex)when(LibraryFiles.IsAccessError(ex)||ex is ExportException or InvalidDataException){allocationPartial=true;}
            }
        }
        AttributeRetained(replacements,1);AttributeRetained(deleted,2);
        var current=destination==null?null:readVolume(destination);
        // Never mix volumes: a different volume at the end invalidates the whole capacity snapshot.
        // Free space that moved materially during the scan cannot be attributed to these categories.
        BetaDiskUsage? disk=null;var validity=DiskValidity.Unavailable;
        if(volume!=null&&current!=null)
        {
            if(current.Identity!=volume.Identity)validity=DiskValidity.VolumeChanged;
            else
            {
                bool drift=Math.Abs(current.FreeBytes-volume.FreeBytes)>Math.Max(64L<<20,current.TotalBytes/2000);
                disk=new(current,allocation[0],allocation[1],allocation[2],drift||allocationPartial||unavailable!=0||truncated||unknown!=0);
                validity=drift?DiskValidity.Changing:DiskValidity.Measured;
            }
        }
        DateTimeOffset? measuredAt=null;
        if(destination!=null)(disk,validity,measuredAt)=CapacitySnapshots.Stabilize(destination,disk,validity,(clock??(()=>DateTimeOffset.UtcNow))());
        return new(indexBytes,poolBytes,unique,unknown,clips,poolFiles,unavailable,truncated,recoveryBytes()){PrimaryBytes=primaryBytes,IndexedAllocationBytes=allocated,Disk=disk,DiskValidity=validity,DiskMeasuredAt=measuredAt};
    }
}
