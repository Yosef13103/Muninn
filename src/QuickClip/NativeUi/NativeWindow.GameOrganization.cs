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
        "game-id" or "game-root" or "unfoldered-game-id"=>game.GameId!=null&&game.GameId==filterValue,
        "game-legacy" or "legacy-root" or "unfoldered-legacy"=>game.GameId==null&&string.Equals(game.Name,filterValue,StringComparison.OrdinalIgnoreCase),
        "folder"=>game.Folders.Any(f=>f.Id==filterValue),
        "tag-definition"=>game.Tags.Any(t=>t.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)==filterValue),
        _=>false
    };
    private NativeGameFacet? CurrentOrganizationGame()=>summary.NativeGames.FirstOrDefault(IsOrganizationGameOpen);

    private IEnumerable<(NativeDiskFacet Folder, string Label, string Breadcrumb)> VisiblePhysicalGameFolders()
    {
        var folders = summary.NativeDiskFolders;
        var byId = folders.ToDictionary(folder => folder.Id, StringComparer.Ordinal);
        var children = folders.Where(folder => folder.ParentId != null).ToLookup(folder => folder.ParentId);
        var top=folders.Where(folder=>folder.Depth==1);
        var gameFolders=(gameSidebarSort switch
        {
            1=>top.OrderByDescending(f=>f.Name,StringComparer.OrdinalIgnoreCase),
            2=>top.OrderByDescending(f=>f.Latest),
            3=>top.OrderBy(f=>f.Count==0?DateTime.MaxValue:f.Earliest),
            4=>top.OrderByDescending(f=>f.Count),
            5=>top.OrderBy(f=>f.Count),
            _=>top.OrderBy(f=>f.Name,StringComparer.OrdinalIgnoreCase)
        }).ThenBy(f=>f.Name,StringComparer.OrdinalIgnoreCase).ThenBy(f=>f.Directory,StringComparer.OrdinalIgnoreCase).ToArray();
        var duplicateNames = gameFolders.GroupBy(folder => folder.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var open = OpenDiskFolderBranch(byId, "physical-folder");
        if(filter=="game-id")
            foreach(var folder in gameFolders.Where(f=>f.Games.Any(g=>g.Id==filterValue)))open.Add(folder.Id);
        foreach (var game in gameFolders)
        {
            string label = duplicateNames.Contains(game.Name) ? $"{game.Name} ({byId[game.ParentId!].Name})" : game.Name;
            foreach (var entry in Branch(game, label, label)) yield return entry;
        }

        IEnumerable<(NativeDiskFacet, string, string)> Branch(NativeDiskFacet folder, string label, string breadcrumb)
        {
            yield return (folder, label, breadcrumb);
            if (!open.Contains(folder.Id)) yield break;
            var descendants=children[folder.Id];
            var sorted=(gameSidebarSort switch
            {
                1=>descendants.OrderByDescending(f=>f.Name,StringComparer.OrdinalIgnoreCase),
                2=>descendants.OrderByDescending(f=>f.Latest),
                3=>descendants.OrderBy(f=>f.Count==0?DateTime.MaxValue:f.Earliest),
                4=>descendants.OrderByDescending(f=>f.Count),
                5=>descendants.OrderBy(f=>f.Count),
                _=>descendants.OrderBy(f=>f.Name,StringComparer.OrdinalIgnoreCase)
            }).ThenBy(f=>f.Name,StringComparer.OrdinalIgnoreCase).ThenBy(f=>f.Id,StringComparer.Ordinal);
            foreach (var child in sorted)
                foreach (var entry in Branch(child, child.Name, $"{breadcrumb} / {child.Name}")) yield return entry;
        }
    }

    private HashSet<string> OpenDiskFolderBranch(IReadOnlyDictionary<string, NativeDiskFacet> folders, string kind)
    {
        var open = new HashSet<string>(StringComparer.Ordinal);
        string? current = filter == kind ? filterValue : null;
        while (current != null && open.Add(current))
            current = folders.GetValueOrDefault(current)?.ParentId;
        return open;
    }

    private int diskFolderSort;
    private string DiskFolderSortLabel()=>"On disk · "+(diskFolderSort switch
    {
        0=>"A–Z",1=>"Z–A",2=>"Newest",_=>"Oldest"
    });
    private IEnumerable<NativeDiskFacet> VisibleDiskFolders()
    {
        var all=summary.NativeDiskFolders;
        var open=OpenDiskFolderBranch(all.ToDictionary(folder=>folder.Id,StringComparer.Ordinal),"disk-folder");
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
