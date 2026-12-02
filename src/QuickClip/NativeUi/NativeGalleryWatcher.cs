using System.IO;
using System.Threading;
using QuickClip.Gallery;
using QuickClip.Library;

namespace QuickClip.NativeUi;

/// <summary>Bounded directory invalidations. Null denotes a full reconciliation,
/// not an empty set. The owning caller serializes access.</summary>
internal sealed class GalleryDiskChanges
{
    private readonly HashSet<string> directories=new(StringComparer.OrdinalIgnoreCase);
    private bool full;
    internal bool Pending=>full||directories.Count!=0;
    internal void Add(string? directory)
    {
        if(full)return;
        if(directory==null){full=true;directories.Clear();return;}
        if(directories.Any(parent=>LibraryFiles.Within(directory,parent)))return;
        directories.RemoveWhere(child=>LibraryFiles.Within(child,directory));
        directories.Add(directory);
        if(directories.Count>16)Add(null);
    }
    internal void Merge(string[]? scopes)
    {
        if(scopes==null)Add(null);
        else foreach(var scope in scopes)Add(scope);
    }
    internal string[]? Drain()
    {
        var result=full?null:directories.ToArray();
        full=false;directories.Clear();return result;
    }
}

/// <summary>One root watcher per isolated native Gallery. Coalesces file changes,
/// rename endpoints and overflow; the existing index remains authoritative.</summary>
internal sealed class NativeGalleryWatcher:IDisposable
{
    private readonly object gate=new();
    private readonly string root;
    private readonly Func<string[]> exclusions;
    private readonly Action<string[]?> publish;
    private readonly FileSystemWatcher watcher;
    private readonly Timer timer;
    private readonly GalleryDiskChanges changes=new();
    private bool disposed;
    private long firstChange;
    internal NativeGalleryWatcher(string root,string[] exclusions,Action<string[]?> publish)
        :this(root,Frozen(exclusions),publish){}
    private static Func<string[]> Frozen(string[] exclusions){string[] copy=[..exclusions];return ()=>copy;}
    // The provider is read per event, so a saved exclusion change applies to the running watcher.
    internal NativeGalleryWatcher(string root,Func<string[]> exclusions,Action<string[]?> publish)
    {
        this.root=Path.GetFullPath(root);this.exclusions=exclusions;this.publish=publish;
        if(ClipLibrary.IsMomentsPath(root)||LibraryFiles.InspectPath(this.root,directory:true)!=ClipAvailability.Available)
            throw new IOException("Watch root unavailable.");
        timer=new Timer(_=>Flush(),null,Timeout.Infinite,Timeout.Infinite);
        watcher=new FileSystemWatcher(this.root){IncludeSubdirectories=true,
            NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite|NotifyFilters.Size|NotifyFilters.CreationTime};
        watcher.Created+=Changed;watcher.Changed+=Changed;watcher.Deleted+=Changed;
        watcher.Renamed+=(_,e)=>{Queue(e.OldFullPath);Queue(e.FullPath);};
        watcher.Error+=(_,_)=>Add(null);
        try{watcher.EnableRaisingEvents=true;}
        catch{watcher.Dispose();timer.Dispose();throw;}
    }
    internal static bool Relevant(string root,string path,string[] exclusions)
    {
        try
        {
            if(!LibraryFiles.Within(path,root))return false;
            string relative=Path.GetRelativePath(root,path);
            return relative!="."&&!relative.Contains(".quickclip-tmp",StringComparison.OrdinalIgnoreCase)
                &&!ClipLibrary.IsExcluded(relative,exclusions)&&!ManagedLibraryArea.Contains(path);
        }
        catch(ArgumentException){return false;}
    }
    private void Changed(object sender,FileSystemEventArgs e)
    {
        // NTFS also reports parent directory last-write changes when a child
        // is created/deleted. Those are not new topology events and would turn
        // almost every scoped media publication into a whole-root scan.
        if(e.ChangeType==WatcherChangeTypes.Changed&&!ClipLibrary.IsClipFile(e.FullPath))return;
        Queue(e.FullPath);
    }
    private void Queue(string path)
    {
        if(!Relevant(root,path,exclusions()))return;
        var parent=Path.GetDirectoryName(path);
        Add(parent!=null&&!string.Equals(parent,root,StringComparison.OrdinalIgnoreCase)?parent:null);
    }
    private void Add(string? path)
    {
        lock(gate)
        {
            if(disposed)return;
            var now=Environment.TickCount64;
            if(!changes.Pending)firstChange=now;
            changes.Add(path);
            // Settle a burst; cap starvation from a continuous writer.
            timer.Change((int)Math.Clamp(2500-(now-firstChange),1,450),Timeout.Infinite);
        }
    }
    private void Flush()
    {
        string[]? batch;
        lock(gate)
        {
            if(disposed||!changes.Pending)return;
            batch=changes.Drain();
        }
        try{publish(batch);}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Gallery watcher publication failed",ex);}
    }
    public void Dispose()
    {
        lock(gate){if(disposed)return;disposed=true;timer.Change(Timeout.Infinite,Timeout.Infinite);}
        watcher.Dispose();timer.Dispose();
    }
}
