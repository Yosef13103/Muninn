using QuickClip.Web;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    // A selected parent or child keeps its game branch open. Stable IDs are
    // the routing keys; the suffix only disambiguates identical display names.
    internal static string GameOrganizationLabel(NativeGameFacet game,NativeGameFacet[] all)=>
        all.Count(g=>string.Equals(g.Name,game.Name,StringComparison.OrdinalIgnoreCase))>1
            ?game.Name+" ("+(game.GameId??"unassociated")+")":game.Name;

    private bool IsOrganizationGameOpen(NativeGameFacet game)=>filter switch
    {
        "game-id" or "game-root"=>game.GameId!=null&&game.GameId==filterValue,
        "game-legacy" or "legacy-root"=>game.GameId==null&&string.Equals(game.Name,filterValue,StringComparison.OrdinalIgnoreCase),
        "folder"=>game.Folders.Any(f=>f.Id==filterValue),
        "tag-definition"=>game.Tags.Any(t=>t.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)==filterValue),
        _=>false
    };
    private NativeGameFacet? CurrentOrganizationGame()=>summary.NativeGames.FirstOrDefault(IsOrganizationGameOpen);

    private int diskFolderSort;
    private string DiskFolderSortLabel()=>"On disk · "+(diskFolderSort switch
    {
        0=>"A–Z",1=>"Z–A",2=>"Newest",_=>"Oldest"
    });
    private IEnumerable<NativeDiskFacet> VisibleDiskFolders()
    {
        var all=summary.NativeDiskFolders;
        var open=new HashSet<string>(StringComparer.Ordinal);
        string? current=filter=="disk-folder"?filterValue:null;
        while(current!=null&&open.Add(current))
            current=all.FirstOrDefault(f=>f.Id==current)?.ParentId;
        return Children(null);
        IEnumerable<NativeDiskFacet> Children(string? parent)
        {
            foreach(var item in QuickClip.Gallery.GalleryFolderSort.Apply(all.Where(f=>f.ParentId==parent),
                f=>f.Name,f=>f.Latest,diskFolderSort<2,diskFolderSort is 1 or 2))
            {
                yield return item;
                if(open.Contains(item.Id))foreach(var child in Children(item.Id))yield return child;
            }
        }
    }
}
