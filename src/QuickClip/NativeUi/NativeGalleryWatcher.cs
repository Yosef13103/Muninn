using System.IO;
using System.Threading;
using QuickClip.Gallery;
using QuickClip.Library;

namespace QuickClip.NativeUi;

/// <summary>Bounded directory invalidations. Null denotes a full reconciliation,
/// not an empty set. The owning caller serializes access.</summary>
internal sealed class GalleryDiskChanges
{
    private const int MaxDirectories=16;
    private readonly HashSet<string> directories=new(StringComparer.OrdinalIgnoreCase);
    private bool full;
    internal bool Pending=>full||directories.Count!=0;
    // Retry backlog stays with the scheduler. Never turn it into watcher overflow.
    internal bool TryAddRetry(string directory)
    {
        if(full||directories.Count>=MaxDirectories)return false;
        Add(directory);
        return true;
    }
    internal void Add(string? directory)
    {
        if(full)return;
        if(directory==null){full=true;directories.Clear();return;}
        if(directories.Any(parent=>LibraryFiles.Within(directory,parent)))return;
        directories.RemoveWhere(child=>LibraryFiles.Within(child,directory));
        directories.Add(directory);
        if(directories.Count>MaxDirectories)Add(null);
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

/// <summary>One watcher per admitted source, with one bounded debounce batch.
/// The configured policy is rechecked before accepting events and publishing.
/// Historical roots and previously queued events never authorize disk reads.</summary>
internal sealed class NativeGalleryWatcher:IDisposable
{
    private readonly object gate=new();
    private readonly Func<string[]> exclusions;
    private readonly Func<string,bool> authorized;
    private readonly Action<string[]?> publish;
    private readonly List<FileSystemWatcher> watchers=[];
    private readonly Timer timer;
    private readonly GalleryDiskChanges changes=new();
    private bool disposed;
    private long firstChange;

    // Explicit standalone watcher (fixtures and callers with a fixed source).
    internal NativeGalleryWatcher(string root,string[] exclusions,Action<string[]?> publish)
        :this([root],Frozen(exclusions),_=>true,publish){}
    private static Func<string[]> Frozen(string[] exclusions){string[] copy=[..exclusions];return ()=>copy;}

    // The window's existing configured-source constructor. Source changes
    // already dispose/recreate this service; reject stale events in between.
    internal NativeGalleryWatcher(string root,Func<string[]> exclusions,Action<string[]?> publish)
        :this(ConfiguredRoots(root),exclusions,CurrentlyConfigured,publish){}

    private static string[] ConfiguredRoots(string root)
    {
        var settings=AppSettings.Current;
        if(!settings.EnableLibraryIndex ||
            !SavedRecordingFolders.Paths.Equals(Path.GetFullPath(root),Path.GetFullPath(settings.ClipsFolder)))
            throw new IOException("Watch root is no longer configured.");
        return SavedRecordingFolders.Additional(settings).Prepend(root).ToArray();
    }

    private static bool CurrentlyConfigured(string root)
    {
        var settings=AppSettings.Current;
        if(!settings.EnableLibraryIndex)return false;
        // Lexical policy check first: no marker/attribute probes on removed roots.
        return (settings.AdditionalClipSources??[]).Prepend(settings.ClipsFolder)
            .Select(QuickClip.Discovery.CatalogPaths.LocalPath)
            .Any(path=>SavedRecordingFolders.Paths.Equals(path,root));
    }

    private NativeGalleryWatcher(string[] roots,Func<string[]> exclusions,Func<string,bool> authorized,Action<string[]?> publish)
    {
        this.exclusions=exclusions;this.authorized=authorized;this.publish=publish;
        timer=new Timer(_=>Flush(),null,Timeout.Infinite,Timeout.Infinite);
        try
        {
            foreach(string raw in roots.Distinct(SavedRecordingFolders.Paths))
            {
                string root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
                if(!authorized(root)||ClipLibrary.IsMomentsPath(root)||
                    !NativePreviewGate.PermitsPath(root,true)||
                    LibraryFiles.InspectPath(root,directory:true)!=ClipAvailability.Available)continue;
                FileSystemWatcher? watcher=null;
                try
                {
                    watcher=new FileSystemWatcher(root){IncludeSubdirectories=true,
                        NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite|NotifyFilters.Size|NotifyFilters.CreationTime};
                    watcher.Created+=(_,e)=>Changed(root,e);watcher.Changed+=(_,e)=>Changed(root,e);watcher.Deleted+=(_,e)=>Changed(root,e);
                    watcher.Renamed+=(_,e)=>{Queue(root,e.OldFullPath);Queue(root,e.FullPath);};
                    watcher.Error+=(_,_)=>Add(root,root);
                    lock(gate)
                    {
                        watcher.EnableRaisingEvents=true;
                        watchers.Add(watcher);
                    }
                }
                catch(Exception ex) when(LibraryFiles.IsAccessError(ex)||ex is ArgumentException)
                {
                    watcher?.Dispose();
                    Log.Failure(DiagnosticCategory.Library,"Gallery source watcher unavailable",ex);
                }
            }
            if(watchers.Count==0)throw new IOException("No configured watch root is available.");
        }
        catch{Dispose();throw;}
    }

    internal static bool Relevant(string root,string path,string[] exclusions)
    {
        try
        {
            if(!LibraryFiles.Within(path,root))return false;
            string relative=Path.GetRelativePath(root,path);
            return relative!="."&&!relative.Contains(".quickclip-tmp",StringComparison.OrdinalIgnoreCase)
                &&!ClipLibrary.IsExcluded(relative,exclusions)&&!LibraryFiles.IsExcluded(root,path,[..exclusions]);
        }
        catch(ArgumentException){return false;}
    }

    private void Changed(string root,FileSystemEventArgs e)
    {
        // Directory last-write events on NTFS are not new topology events.
        if(e.ChangeType==WatcherChangeTypes.Changed&&!ClipLibrary.IsClipFile(e.FullPath))return;
        Queue(root,e.FullPath);
    }
    private void Queue(string root,string path)
    {
        // Do not even inspect managed markers on a root removed since startup.
        if(!authorized(root)||!Relevant(root,path,exclusions()))return;
        if(LibraryFiles.EligibleFile(path)){Add(root,path);return;}
        // A new game directory or archive shortcut must not trigger a scan of its parent.
        // Deleted directories still need the parent scope to reconcile missing descendants.
        if(LibraryFiles.InspectPath(path,directory:true)==ClipAvailability.Available){Add(root,path);return;}
        if(LibraryFiles.InspectPath(path,directory:false)==ClipAvailability.Available)return;
        var parent=Path.GetDirectoryName(path);
        Add(root,parent!=null&&LibraryFiles.Within(parent,root)?parent:root);
    }
    private void Add(string root,string path)
    {
        lock(gate)
        {
            if(disposed||!authorized(root))return;
            var now=Environment.TickCount64;
            if(!changes.Pending)firstChange=now;
            changes.Add(path);
            timer.Change((int)Math.Clamp(2500-(now-firstChange),1,450),Timeout.Infinite);
        }
    }
    private void Flush()
    {
        lock(gate)
        {
            if(disposed||!changes.Pending)return;
            var batch=changes.Drain();
            if(batch!=null)
            {
                batch=batch.Where(path=>watchers.Any(w=>authorized(w.Path)&&LibraryFiles.Within(path,w.Path))).ToArray();
                if(batch.Length==0)return;
            }
            else if(!watchers.Any(w=>authorized(w.Path)))return;
            // Dispose must not return while a callback can still be published.
            try{publish(batch);}
            catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Gallery watcher publication failed",ex);}
        }
    }
    public void Dispose()
    {
        lock(gate)
        {
            if(disposed)return;
            disposed=true;timer.Change(Timeout.Infinite,Timeout.Infinite);changes.Drain();
        }
        foreach(var watcher in watchers)watcher.Dispose();
        timer.Dispose();
    }
}
