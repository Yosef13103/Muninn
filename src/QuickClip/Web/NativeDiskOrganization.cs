using System.Security.Cryptography;
using System.Text;
using QuickClip.Gallery;
using QuickClip.Library;

namespace QuickClip.Web;

// Read-only physical folder browsing. Capture identities are provenance,
// not an instruction to change a game's recording rules or clip metadata.
internal sealed record NativeFolderGame(string? Id,string Name,int Count);
internal sealed record NativeDiskFacet(string Id,string? ParentId,string Name,int Depth,int Count,DateTime Latest)
{
    internal string Directory { get; init; } = "";
    internal long IndexedBytes { get; init; }
    internal int ManifestCount { get; init; }
    internal DateTime Earliest { get; init; }
    internal NativeFolderGame[] Games { get; init; } = [];
    internal Guid[] NewIds { get; init; } = [];
}

// Completeness applies only to additional directory discovery. Indexed
// clip-derived folders are retained even when this read-only scan is partial.
internal sealed record NativeDiskDiscovery(NativeDiskFacet[] Folders,bool Limited,bool Unavailable);

internal static class NativeDiskOrganization
{
    internal const int DirectoryLimit=4096;
    internal const int DirectoryDepthLimit=16;
    private static string Id(string root, string path) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        LibraryFiles.PathKey(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))) + "\0" +
        LibraryFiles.PathKey(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))))));

    private static IEnumerable<(string Path,string Name,int Depth)> Ancestors(ClipItem clip,IReadOnlyList<string> roots)
    {
        var disk=GalleryDiskFolders.Locate(clip.Path,roots);
        string? root=disk?.Root??roots.Where(r=>LibraryFiles.Within(clip.Path,r)).OrderByDescending(r=>r.Length).FirstOrDefault();
        if(root==null)yield break;
        yield return (root,root,0);
        if(disk==null)yield break;
        string game=Path.Combine(root,disk.Game);
        yield return (game,disk.Game,1);
        foreach(var child in disk.ChildAncestors())
            yield return (child.Path,child.Name,child.Depth+1);
    }

    internal static bool IsUnfoldered(ClipItem clip,IReadOnlyList<string> roots)=>GalleryDiskFolders.Locate(clip.Path,roots)==null;

    internal static NativeDiskFacet[] Build(IReadOnlyList<ClipItem> clips,IReadOnlyList<string> roots,CancellationToken token,
        string[]? directoryExclusions=null)=>
        BuildWithDiscovery(clips,roots,token,directoryExclusions).Folders;

    internal static NativeDiskDiscovery BuildWithDiscovery(IReadOnlyList<ClipItem> clips,IReadOnlyList<string> roots,
        CancellationToken token,string[]? directoryExclusions=null,
        int directoryLimit=DirectoryLimit,int depthLimit=DirectoryDepthLimit,DateTime? utcNow=null)
    {
        if(directoryLimit<1||depthLimit<1)throw new ArgumentOutOfRangeException();
        bool limited=false,unavailable=false;
        // Folder IDs depend on path, not the clip. Reuse the identity for
        // every clip in a directory rather than hashing the same path repeatedly.
        var ids=new Dictionary<(string Root,string Path),string>();
        string Key(string root,string path)
        {
            var pair=(LibraryFiles.PathKey(root),LibraryFiles.PathKey(path));
            if(!ids.TryGetValue(pair,out var id))ids[pair]=id=Id(root,path);
            return id;
        }
        var groups=new Dictionary<string,NativeDiskFacet>(StringComparer.Ordinal);
        var games=new Dictionary<string,Dictionary<(string? Id,string Name),int>>(StringComparer.Ordinal);
        var unseen=new Dictionary<string,HashSet<Guid>>(StringComparer.Ordinal);
        DateTime now=utcNow??DateTime.UtcNow;
        foreach(var clip in clips)
        {
            token.ThrowIfCancellationRequested();
            string? root=null,parent=null;
            bool manifest=Recording.SharedReplayManifest.IsManifest(clip.Path);
            Guid? newId=LibraryNewBadgePolicy.IsNew(clip.FileCreatedAt,clip.NewSeen,now)?clip.Details.IndexId:null;
            foreach(var folder in Ancestors(clip,roots))
            {
                string key=Key(root??=folder.Path,folder.Path);
                groups[key]=groups.TryGetValue(key,out var old)
                    ?old with { Count=old.Count+1,Latest=clip.Created>old.Latest?clip.Created:old.Latest,
                        Earliest=clip.Created<old.Earliest?clip.Created:old.Earliest,
                        IndexedBytes=checked(old.IndexedBytes+clip.Size),ManifestCount=old.ManifestCount+(manifest?1:0) }
                    :new(key,parent,folder.Name,folder.Depth,1,clip.Created)
                        { Directory=folder.Path,Earliest=clip.Created,IndexedBytes=clip.Size,ManifestCount=manifest?1:0 };
                if(!games.TryGetValue(key,out var counts))games[key]=counts=new();
                var identity=(clip.Details.GameId,clip.Folder);
                counts[identity]=counts.GetValueOrDefault(identity)+1;
                if(newId is Guid id)
                {
                    if(!unseen.TryGetValue(key,out var badges))unseen[key]=badges=new();
                    badges.Add(id);
                }
                parent=key;
            }
        }

        // Optional, bounded directory-only pass on summary refresh, never per
        // Gallery continuation. Includes empty user folders, excludes managed,
        // unavailable and redirected subtrees. Never creates/moves directories.
        if(directoryExclusions!=null)
        {
            int remaining=directoryLimit;
            var exclusions=System.Collections.Immutable.ImmutableArray.CreateRange(directoryExclusions);
            var approved=roots.Select(r=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(r))).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach(var root in approved.Order(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if(remaining<=0){limited=true;break;}
                if(ClipLibrary.IsMomentsPath(root)||ManagedLibraryArea.Contains(root)||
                    !QuickClip.NativeUi.NativePreviewGate.PermitsPath(root,true))continue;
                if(LibraryFiles.InspectPath(root,true)!=ClipAvailability.Available){unavailable=true;continue;}
                string key=Key(root,root);
                groups.TryAdd(key,new(key,null,root,0,0,DateTime.MinValue){Directory=root});
                Visit(root,root,key,0);
            }
            void Visit(string root,string directory,string parent,int depth)
            {
                if(remaining<=0){limited=true;return;}
                try
                {
                    // Pin each directory before enumeration, as the storage
                    // scanner does. Never follow a replaced/reparse parent.
                    using var pin=LibraryFiles.OpenSafeDirectory(directory);
                    foreach(var child in System.IO.Directory.EnumerateDirectories(directory))
                    {
                        token.ThrowIfCancellationRequested();
                        if(remaining<=0){limited=true;return;}
                        remaining--;
                        if(approved.Contains(child)||LibraryFiles.IsExcluded(root,child,exclusions)||
                            !QuickClip.NativeUi.NativePreviewGate.PermitsPath(child,true))continue;
                        try
                        {
                            var attributes=File.GetAttributes(child);
                            // Excluded/hidden/reparse/offline folders are intentionally
                            // outside discovery. Unexpected access failures are partial.
                            if(LibraryFiles.ShouldSkip(attributes)||LibraryFiles.IsUnavailable(attributes))continue;
                            if(LibraryFiles.InspectPath(child,true)!=ClipAvailability.Available){unavailable=true;continue;}
                            if(depth>=depthLimit){limited=true;continue;}
                            string id=Key(root,child);
                            groups.TryAdd(id,new(id,parent,Path.GetFileName(child),depth+1,0,DateTime.MinValue){Directory=child});
                            Visit(root,child,id,depth+1);
                        }
                        catch(Exception ex)when(LibraryFiles.IsAccessError(ex)){unavailable=true;}
                    }
                }
                catch(Exception ex)when(LibraryFiles.IsAccessError(ex)){unavailable=true;}
            }
        }
        var folders=groups.Values.Select(folder=>games.TryGetValue(folder.Id,out var counts)
            ?folder with { NewIds=unseen.TryGetValue(folder.Id,out var badges)?badges.Order().ToArray():[],
                Games=counts.Select(p=>new NativeFolderGame(p.Key.Id,p.Key.Name,p.Value))
                .GroupBy(g=>g.Id==null?"name:"+g.Name.ToUpperInvariant():"id:"+g.Id,StringComparer.Ordinal)
                .Select(g=>new NativeFolderGame(g.First().Id,g.OrderByDescending(x=>x.Count).ThenBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).First().Name,g.Sum(x=>x.Count)))
                .OrderByDescending(g=>g.Count).ThenBy(g=>g.Name,StringComparer.OrdinalIgnoreCase).ThenBy(g=>g.Id,StringComparer.Ordinal).ToArray() }
            :folder).ToArray();
        return new(folders,limited,unavailable);
    }

    internal static IEnumerable<ClipItem> Select(IEnumerable<ClipItem> clips,IReadOnlyList<string> roots,string key,
        bool includeSourceRoot=true)=>clips.Where(clip=>Matches(clip,roots,key,includeSourceRoot));

    private static bool Matches(ClipItem clip,IReadOnlyList<string> roots,string key,bool includeSourceRoot)
    {
        using var ancestors=Ancestors(clip,roots).GetEnumerator();
        if(!ancestors.MoveNext())return false;
        string root=ancestors.Current.Path;
        if(includeSourceRoot&&Id(root,root)==key)return true;
        while(ancestors.MoveNext())if(Id(root,ancestors.Current.Path)==key)return true;
        return false;
    }
}
