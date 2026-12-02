using System.Security.Cryptography;
using System.Text;
using QuickClip.Gallery;
using QuickClip.Library;

namespace QuickClip.Web;

// Physical folder browsing is an index projection only. A disk folder never
// changes a recording's game identity, virtual folder, or capture permission.
internal sealed record NativeDiskFacet(string Id,string? ParentId,string Name,int Depth,int Count,DateTime Latest);

internal static class NativeDiskOrganization
{
    private static string Id(string path)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        LibraryFiles.PathKey(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))))));

    private static IEnumerable<(string Path,string? Parent,string Name,int Depth)> Ancestors(ClipItem clip,IReadOnlyList<string> roots)
    {
        var disk=GalleryDiskFolders.Locate(clip.Path,roots);
        string? root=disk?.Root??roots.Where(r=>LibraryFiles.Within(clip.Path,r)).OrderByDescending(r=>r.Length).FirstOrDefault();
        if(root==null)yield break;
        yield return (root,null,root,0);
        if(disk==null)yield break;
        string game=Path.Combine(root,disk.Game);
        yield return (game,root,disk.Game,1);
        foreach(var child in disk.ChildAncestors())
            yield return (child.Path,child.Parent??game,child.Name,child.Depth+1);
    }

    internal static NativeDiskFacet[] Build(IReadOnlyList<ClipItem> clips,IReadOnlyList<string> roots,CancellationToken token)
    {
        var groups=new Dictionary<string,NativeDiskFacet>(StringComparer.Ordinal);
        foreach(var clip in clips)
        {
            token.ThrowIfCancellationRequested();
            foreach(var folder in Ancestors(clip,roots))
            {
                string key=Id(folder.Path);
                groups[key]=groups.TryGetValue(key,out var old)
                    ?old with{Count=old.Count+1,Latest=clip.Created>old.Latest?clip.Created:old.Latest}
                    :new(key,folder.Parent==null?null:Id(folder.Parent),folder.Name,folder.Depth,1,clip.Created);
            }
        }
        return groups.Values.ToArray();
    }

    internal static IEnumerable<ClipItem> Select(IEnumerable<ClipItem> clips,IReadOnlyList<string> roots,string key)=>
        clips.Where(clip=>Ancestors(clip,roots).Any(f=>Id(f.Path)==key));
}
