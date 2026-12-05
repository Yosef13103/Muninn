using QuickClip.Gallery;
using QuickClip.NativeUi;
using QuickClip.Web;

namespace QuickClip.Tests;

public sealed class GalleryDiskFolderTests
{
    private const string Root = @"C:\Clips";

    [Fact]
    public void Same_named_children_in_different_games_keep_distinct_path_identity()
    {
        var a = GalleryDiskFolders.Locate(
            @"C:\Clips\DARK SOULS™ III\Convergence\one.mp4", [Root]);
        var b = GalleryDiskFolders.Locate(
            @"C:\Clips\Elden Ring\Convergence\two.mp4", [Root]);
        Assert.NotNull(a);
        Assert.NotNull(b);
        Assert.Equal("DARK SOULS™ III", a.Game);
        Assert.Equal("Elden Ring", b.Game);
        var first = Assert.Single(a.ChildAncestors());
        var second = Assert.Single(b.ChildAncestors());
        Assert.Equal("Convergence", first.Name);
        Assert.Equal("Convergence", second.Name);
        Assert.NotEqual(first.Path, second.Path);
        Assert.Null(first.Parent);
        Assert.Equal(1, first.Depth);
        Assert.Equal("DARK SOULS™ III", GalleryDiskFolders.PresentedGame(
            new ClipDetails(DateTimeOffset.Now, "Convergence"), a));
        Assert.Equal("Elden Ring", GalleryDiskFolders.PresentedGame(
            new ClipDetails(DateTimeOffset.Now, "Convergence"), b));
    }

    [Fact]
    public void Legacy_Discord_and_verified_Discord_use_same_display_group_without_modifying_metadata()
    {
        var legacy = new ClipDetails(DateTimeOffset.Now, "Movies & Shows");
        var location = GalleryDiskFolders.Locate(@"C:\Clips\Discord\Movies & Shows\a.mp4", [Root]);
        Assert.NotNull(location);
        var presented = GalleryDiskFolders.PresentedGame(legacy, location);
        Assert.Equal("Discord", presented);
        const string id = "discord-verified";
        var verified = new ClipDetails(DateTimeOffset.Now, "Discord") { GameId = id };
        Assert.Equal(GalleryDiskFolders.PresentedKey(verified, "Discord", id),
            GalleryDiskFolders.PresentedKey(legacy, presented, id));
        Assert.Null(legacy.GameId);
        Assert.Equal("Movies & Shows", legacy.Game);
        Assert.NotEqual(GalleryDiskFolders.PresentedKey(legacy, presented, null),
            GalleryDiskFolders.PresentedKey(legacy, presented, id));
    }

    [Fact]
    public void Scoped_subfolders_are_root_aware_and_support_multiple_levels()
    {
        var roots = new[] { Root, @"D:\ImportedClips" };
        var location = GalleryDiskFolders.Locate(
            @"D:\ImportedClips\Elden Ring\Convergence\Chapter One\clip.mp4", roots);
        Assert.NotNull(location);
        Assert.Equal(@"D:\ImportedClips", location.Root);
        var ancestors = location.ChildAncestors().ToArray();
        Assert.Equal(2, ancestors.Length);
        Assert.Equal("Convergence", ancestors[0].Name);
        Assert.Equal("Chapter One", ancestors[1].Name);
        Assert.Equal(ancestors[0].Path, ancestors[1].Parent);
        Assert.Equal(2, ancestors[1].Depth);
        Assert.NotEqual(GalleryDiskFolders.Locate(
            @"C:\Clips\Elden Ring\Convergence\clip.mp4", roots)!.ChildAncestors().First().Path,
            ancestors[0].Path);
    }

    [Fact]
    public void Physical_child_selection_never_matches_another_game_or_root()
    {
        var details = new ClipDetails(DateTimeOffset.Now, "Convergence");
        var game = new GalleryFolderKey(null, "ELDEN RING");
        var child = new GalleryFolderSelection(game, true, PhysicalDirectory: @"C:\Clips\Elden Ring\Convergence");
        Assert.True(child.Matches(details, @"C:\Clips\Elden Ring\Convergence\clip.mp4", game));
        Assert.True(child.Matches(details, @"C:\Clips\Elden Ring\Convergence\Chapter 1\clip.mp4", game));
        Assert.False(child.Matches(details, @"C:\Clips\DARK SOULS™ III\Convergence\clip.mp4", game));
        Assert.False(child.Matches(details, @"D:\ImportedClips\Elden Ring\Convergence\clip.mp4", game));
        Assert.False(child.Matches(details, @"C:\Clips\Elden Ring\Convergence 2\clip.mp4", game));
        Assert.False(child.Matches(details, @"C:\Clips\Elden Ring\Convergence\clip.mp4",
            new GalleryFolderKey(null, "DARK SOULS™ III")));
    }

    [Fact]
    public void Terraria_and_tmodloader_share_physical_gallery_parent_while_preserving_separate_game_ids()
    {
        var vanilla = new ClipDetails(DateTimeOffset.Now, "Terraria") { GameId = "steam:105600" };
        var modded = new ClipDetails(DateTimeOffset.Now, "tModLoader") { GameId = "steam:1281930" };
        var vanillaDisk = GalleryDiskFolders.Locate(@"C:\Clips\Terraria\vanilla.mp4", [Root]);
        var moddedDisk = GalleryDiskFolders.Locate(@"C:\Clips\Terraria\tModLoader\Calamity\clip.mp4", [Root]);
        Assert.NotNull(vanillaDisk);
        Assert.NotNull(moddedDisk);
        Assert.Equal("Terraria", GalleryDiskFolders.PresentedGame(vanilla, vanillaDisk));
        Assert.Equal("Terraria", GalleryDiskFolders.PresentedGame(modded, moddedDisk));
        var rootKey = GalleryDiskFolders.PresentedKey(vanilla, "Terraria", null, physicalFolder: true);
        Assert.Equal(rootKey,
            GalleryDiskFolders.PresentedKey(modded, "Terraria", null, physicalFolder: true));
        Assert.Null(rootKey.GameId);
        Assert.Equal("steam:1281930", modded.GameId);
        Assert.Equal(["tModLoader", "Calamity"], moddedDisk.Children);
        var children = moddedDisk.ChildAncestors().ToArray();
        Assert.Equal(2, children.Length);
        Assert.Equal(children[0].Path, children[1].Parent);
        Assert.True(new GalleryFolderSelection(rootKey, true, PhysicalDirectory: children[0].Path)
            .Matches(modded, @"C:\Clips\Terraria\tModLoader\Calamity\clip.mp4", rootKey));
        Assert.False(new GalleryFolderSelection(rootKey, true, PhysicalDirectory: children[0].Path)
            .Matches(vanilla, @"C:\Clips\Terraria\vanilla.mp4", rootKey));
    }

    [Fact]
    public async Task Native_physical_facets_and_pages_keep_retained_sources_and_nested_filters_distinct()
    {
        var temp = Directory.CreateTempSubdirectory("physical-folders-");
        try
        {
            string primary = Path.Combine(temp.FullName, "Clips"), retained = Path.Combine(temp.FullName, "Old clips");
            const string nested = @"Terraria\tModLoader\Calamity";
            const string vanillaId = "steam:105600", moddedId = "steam:1281930";
            var vanilla = Clip(primary, "Terraria", "Vanilla", "Terraria", vanillaId);
            var boss = Clip(primary, nested, "Boss fight", "tModLoader", moddedId, favorite: true);
            var other = Clip(primary, nested, "Crafting", "tModLoader", moddedId);
            var archive = Clip(retained, nested, "Old boss fight", "tModLoader", moddedId, favorite: true);
            var outside = Clip(primary + "-unapproved", nested, "Outside", "tModLoader", moddedId);
            ClipItem[] clips = [vanilla, boss, other, archive, outside];
            string[] roots = [retained, primary];
            var service = new LibraryPageService(_ => Task.FromResult(new LibrarySnapshot(clips, 1)), () => 1,
                clip => clip.Path, new SessionMediaRegistry(), () => roots);
            var summary = await service.SummaryAsync(default);
            var folders = summary.NativeDiskFolders;
            var primaryRoot = folders.Single(folder => folder.Name == primary);
            var retainedRoot = folders.Single(folder => folder.Name == retained);
            var primaryGame = Child(primaryRoot, "Terraria");
            var retainedGame = Child(retainedRoot, "Terraria");
            var primaryNested = Child(Child(primaryGame, "tModLoader"), "Calamity");
            var retainedNested = Child(Child(retainedGame, "tModLoader"), "Calamity");
            Assert.Equal(3, primaryGame.Count);
            Assert.Equal(2, primaryNested.Count);
            Assert.Equal(1, retainedGame.Count);
            Assert.Equal(1, retainedNested.Count);
            Assert.NotEqual(primaryNested.Id, retainedNested.Id);
            Assert.Equal(2, folders.Count(folder => folder.Depth == 0));
            Assert.Equal(folders.Select(folder => folder.Id).Order(),
                NativeDiskOrganization.Build(clips.Reverse().ToArray(), [primary, retained], default).Select(folder => folder.Id).Order());

            var query = NativeLibrarySession.CreatePageQuery(0, "", true, false, "physical-folder", primaryGame.Id);
            var page = await service.PageAsync(query, 1, default);
            Assert.Equal(primaryGame.Count, page.Total);
            Assert.Equal(boss.Details.IndexId, page.Items.Single(clip => clip.Title == boss.Title).IndexId);
            Assert.Equal("tModLoader", page.Items.Single(clip => clip.Title == boss.Title).Game);
            Assert.Equal(0, (await service.PageAsync(query with { FilterValue = primaryRoot.Id }, 1, default)).Total);
            Assert.Equal("Old boss fight", Assert.Single((await service.PageAsync(query with { FilterValue = retainedNested.Id }, 1, default)).Items).Title);
            var filtered = await service.PageAsync(query with
            {
                FilterValue = primaryNested.Id, Query = "boss", Favorite = true,
                NativeTagFilter = new("", "", false, false) { ExactTags = ["Keep"] }
            }, 1, default);
            Assert.Equal(1, filtered.Total);
            Assert.Equal(boss.Details.IndexId, Assert.Single(filtered.Items).IndexId);
            Assert.Equal(moddedId, boss.Details.GameId);
            Assert.Equal(vanillaId, vanilla.Details.GameId);

            NativeDiskFacet Child(NativeDiskFacet parent, string name) =>
                folders.Single(folder => folder.ParentId == parent.Id && folder.Name == name);
        }
        finally { temp.Delete(true); }

        static ClipItem Clip(string root, string relative, string title, string game, string gameId, bool favorite = false)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, relative)).FullName;
            string path = Path.Combine(folder, title + ".mp4");
            File.WriteAllText(path, "fixture");
            return new(new FileInfo(path), new(DateTimeOffset.UtcNow, game, title)
            {
                GameId = gameId, IndexId = Guid.NewGuid(), IsFavorite = favorite, Tags = favorite ? ["Keep"] : []
            }, new ClipHeader(1, null));
        }
    }

    [Fact]
    public void Directory_discovery_includes_existing_empty_nested_folders_without_mutating_them()
    {
        var temp=Directory.CreateTempSubdirectory("native-folder-discovery-");
        try
        {
            string root=temp.FullName;
            string movies=Directory.CreateDirectory(Path.Combine(root,"Discord","Movies and Shows")).FullName;
            string talking=Directory.CreateDirectory(Path.Combine(root,"Discord","Talking")).FullName;
            string fun=Directory.CreateDirectory(Path.Combine(root,"Discord","Fun")).FullName;
            string excluded=Directory.CreateDirectory(Path.Combine(root,"Discord","Excluded","Inner")).FullName;
            string cache=Directory.CreateDirectory(Path.Combine(root,"Discord","Cache","Inner")).FullName;
            string path=Path.Combine(movies,"old.mp4");
            File.WriteAllText(path,"fixture");
            var clip=new ClipItem(new FileInfo(path),new ClipDetails(DateTimeOffset.UtcNow,"Discord","Old")
                { GameId="manual:discord",IndexId=Guid.NewGuid() },new ClipHeader(1,null));
            var before=Directory.GetFileSystemEntries(root,"*",SearchOption.AllDirectories).Order().ToArray();
            var result=NativeDiskOrganization.BuildWithDiscovery([clip],[root],default,[@"Discord\Excluded"]);
            Assert.False(result.Limited);Assert.False(result.Unavailable);
            var discord=Assert.Single(result.Folders,f=>f.Name=="Discord");
            Assert.Equal(1,discord.Count);Assert.Equal(clip.Size,discord.IndexedBytes);
            Assert.Equal("manual:discord",Assert.Single(discord.Games).Id);
            // Badge eligibility is based on file creation, not historical capture
            // date, and propagates to the physical parent without changing metadata.
            var badges=NativeDiskOrganization.BuildWithDiscovery([clip],[root],default,utcNow:clip.FileCreatedAt.AddSeconds(1)).Folders;
            Assert.Equal(clip.Details.IndexId!.Value,Assert.Single(badges.Single(f=>f.Name=="Discord").NewIds));
            Assert.Equal(clip.Details.IndexId!.Value,Assert.Single(badges.Single(f=>f.Directory==movies).NewIds));
            var expired=NativeDiskOrganization.BuildWithDiscovery([clip],[root],default,utcNow:clip.FileCreatedAt.AddHours(24)).Folders;
            Assert.All(expired,f=>Assert.Empty(f.NewIds));
            foreach(string directory in new[]{talking,fun})
            {
                var empty=Assert.Single(result.Folders,f=>f.Directory==directory);
                Assert.Equal(discord.Id,empty.ParentId);Assert.Equal(0,empty.Count);
                Assert.Empty(NativeDiskOrganization.Select([clip],[root],empty.Id));
            }
            Assert.DoesNotContain(result.Folders,f=>f.Name=="Excluded"||f.Name=="Cache"||f.Directory==excluded||f.Directory==cache);
            Assert.Equal(before,Directory.GetFileSystemEntries(root,"*",SearchOption.AllDirectories).Order().ToArray());
            Assert.Equal("fixture",File.ReadAllText(path));
            Assert.Equal("Discord",clip.Details.Game);
        }
        finally{temp.Delete(true);}
    }

    [Fact]
    public void Directory_discovery_limits_never_hide_indexed_ancestors()
    {
        var temp=Directory.CreateTempSubdirectory("native-folder-limit-");
        try
        {
            string root=temp.FullName;
            string deep=Directory.CreateDirectory(Path.Combine(root,"Discord","Movies","2023")).FullName;
            Directory.CreateDirectory(Path.Combine(root,"Discord","Empty"));
            string path=Path.Combine(deep,"old.mp4");File.WriteAllText(path,"fixture");
            var clip=new ClipItem(new FileInfo(path),new ClipDetails(DateTimeOffset.UtcNow,"Discord","Old"),new ClipHeader(1,null));
            foreach(var result in new[]{
                NativeDiskOrganization.BuildWithDiscovery([clip],[root],default,[],directoryLimit:1),
                NativeDiskOrganization.BuildWithDiscovery([clip],[root],default,[],depthLimit:1)})
            {
                Assert.True(result.Limited);
                var indexed=Assert.Single(result.Folders,f=>f.Directory==deep);
                Assert.Equal(1,indexed.Count);
                Assert.Same(clip,Assert.Single(NativeDiskOrganization.Select([clip],[root],indexed.Id)));
            }
        }
        finally{temp.Delete(true);}
    }

    [Fact]
    public async Task Native_gallery_continuation_reuses_mapped_prefix_and_restarts_on_index_change()
    {
        var temp=Directory.CreateTempSubdirectory("native-continuation-");
        try
        {
            var now=new DateTimeOffset(2026,12,5,0,0,0,TimeSpan.Zero);
            var items=Enumerable.Range(0,351).Select(i=>{
                string file=Path.Combine(temp.FullName,$"clip-{i:D3}.mp4");
                File.WriteAllText(file,"fixture");
                return new ClipItem(new FileInfo(file),new ClipDetails(now.AddSeconds(i),"Terraria",$"Clip {i:D3}")
                    {GameId="steam:105600",IndexId=Guid.NewGuid()},new ClipHeader(1,null));
            }).ToArray();
            long revision=1;int maps=0,rootReads=0;
            var service=new LibraryPageService(_=>Task.FromResult(new LibrarySnapshot(items,revision)),
                ()=>revision,c=>{maps++;return c.Title=="Clip 250"?null:c.Path;},new SessionMediaRegistry(),
                ()=>{rootReads++;return new[]{temp.FullName};});
            var query=NativeLibrarySession.CreatePageQuery(0,"",true,false,"unfoldered-game-id","steam:105600");
            var first=await service.NativeWindowAsync(query,100,null,default);
            Assert.Equal(351,first.Total);Assert.Equal(100,first.Scanned);Assert.Equal(100,first.Items.Length);
            Assert.Equal(100,maps);Assert.Equal(1,rootReads);
            var second=await service.NativeWindowAsync(query,200,first,default);
            Assert.Equal(200,second.Scanned);Assert.Equal(199,second.Items.Length);Assert.Equal(200,maps);
            Assert.Equal(first.Items.Select(c=>c.Id),second.Items.Take(100).Select(c=>c.Id));
            var final=await service.NativeWindowAsync(query,400,second,default);
            Assert.Equal(351,final.Scanned);Assert.Equal(350,final.Items.Length);Assert.Equal(351,maps);
            Assert.Equal(350,final.Items.Select(c=>c.Id).Distinct().Count());
            Assert.Equal(3,rootReads);
            revision++;service.Invalidate();
            var refreshed=await service.NativeWindowAsync(query,100,final,default);
            Assert.Equal(100,refreshed.Scanned);Assert.Equal(451,maps);
            Assert.NotSame(final.Snapshot,refreshed.Snapshot);
            var reversed=await service.NativeWindowAsync(query with {Newest=false},100,refreshed,default);
            Assert.Equal("Clip 000",reversed.Items[0].Title);Assert.Equal(551,maps);
        }
        finally{temp.Delete(true);}
    }

    [Fact]
    public void Physical_folders_control_gallery_label_but_never_rewrite_game_metadata()
    {
        var location = GalleryDiskFolders.Locate(
            @"C:\Clips\Elden Ring\Convergence\clip.mp4", [Root]);
        Assert.NotNull(location);
        var legacy = new ClipDetails(DateTimeOffset.Now, "Modded Elden Ring");
        var verified = new ClipDetails(DateTimeOffset.Now, "Convergence") { GameId = "game-123" };
        Assert.Equal("Elden Ring", GalleryDiskFolders.PresentedGame(legacy, location));
        Assert.Equal("Elden Ring", GalleryDiskFolders.PresentedGame(verified, location));
        Assert.Equal("Modded Elden Ring", legacy.Game);
        Assert.Equal("Convergence", verified.Game);
        Assert.Equal("game-123", verified.GameId);
        Assert.Null(GalleryDiskFolders.Locate(@"E:\Outside\clip.mp4", [Root]));
    }
}
