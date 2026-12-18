using QuickClip.Gallery;
using QuickClip.Recording;
using QuickClip.Media;

namespace QuickClip.Library;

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
}
internal static class NativeStorageAccounting
{
    internal static NativeStorageUsage Measure(IEnumerable<string> indexed,IReadOnlyList<string> roots,
        Func<long> recoveryBytes,CancellationToken token,int maxEntries=100_000,bool publicOnly=false,string? requiredVolume=null,
        string? destination=null,MediaSource[]? replacements=null,MediaSource[]? deleted=null)
    {
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var identities=new HashSet<(string,long)>();
        var categoryIdentities=new HashSet<(bool,string,long)>();
        long indexBytes=0,poolBytes=0,unique=0,unknown=0,primaryBytes=0;
        int clips=0,poolFiles=0,unavailable=0,visited=0;
        bool truncated=false;
        long? allocated=publicOnly?0:null;
        var volume=destination==null?null:NativeVolumeStorage.Read(destination);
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
            var pool=SharedReplayManifest.Pool(root);
            var state=LibraryFiles.InspectPath(pool,true);
            if(state==ClipAvailability.Missing)continue;
            if(state!=ClipAvailability.Available){unavailable++;continue;}
            Walk(pool,0);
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
        var current=destination==null?null:NativeVolumeStorage.Read(destination);
        BetaDiskUsage? disk=current==null?null:
            current.Identity!=volume?.Identity?new(current,0,0,0,true):
            new(current,allocation[0],allocation[1],allocation[2],allocationPartial||unavailable!=0||truncated||unknown!=0);
        return new(indexBytes,poolBytes,unique,unknown,clips,poolFiles,unavailable,truncated,recoveryBytes()){PrimaryBytes=primaryBytes,IndexedAllocationBytes=allocated,Disk=disk};
    }
}
