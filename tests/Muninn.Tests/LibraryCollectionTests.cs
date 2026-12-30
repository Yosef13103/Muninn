using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Muninn.Gallery;
using Muninn.Library;

namespace Muninn.Tests;

public sealed class LibraryCollectionTests
{
    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory("qc-collections-");
        internal string Db => Path.Combine(_scratch.FullName, "library.sqlite3");
        internal string Root { get; }
        internal string Details { get; }
        internal string First { get; }
        internal string Second { get; }
        internal string Legacy { get; }
        internal LibraryIndex Index { get; }
        internal Fixture()
        {
            Root = _scratch.CreateSubdirectory("clips").FullName;
            Details = _scratch.CreateSubdirectory("details").FullName;
            First = Path.Combine(Root, "a.mp4");
            Second = Path.Combine(Root, "b.mp4");
            Legacy = Path.Combine(Root, "legacy.mp4");
            foreach (string path in new[] { First, Second, Legacy }) File.WriteAllText(path, "fixture");
            WriteMetadata(First, "steam:220", "Half-Life 2");
            WriteMetadata(Second, "steam:400", "Portal");
            Index = new(Db, Details, _ => new ClipHeader(10, null));
        }

        internal async Task InitializeAsync()
        {
            var rootId = await Index.RegisterRootAsync(Root);
            await Index.ReconcileAsync(rootId);
        }

        internal void WriteMetadata(string path, string gameId, string game, Guid? collectionId = null, Guid? sessionId = null)
        {
            var file = new FileInfo(path);
            var details = new ClipDetails(DateTimeOffset.UtcNow, game, "Preserve title")
            {
                GameId = gameId, RecordedCollectionId = collectionId, RecordingSessionId = sessionId, IsFavorite = true, Tags = ["Funny", "Multiplayer"],
                Bookmarks = [new Muninn.Gallery.ClipBookmark(2, "Marker")],
            };
            string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
            File.WriteAllText(Path.Combine(Details, key + ".json"), JsonSerializer.Serialize(new
            {
                CreatedTicks = file.CreationTimeUtc.Ticks, ModifiedTicks = file.LastWriteTimeUtc.Ticks,
                Length = file.Length, Details = details,
            }));
        }

        internal async Task<ClipAnnotationTarget> TargetAsync(string path)
        {
            var row = Assert.Single(await Index.ReadGalleryAsync(null, path));
            using var handle = LibraryFiles.OpenMedia(path);
            return new(path, row.Stamp, row.Details) { Source = LibraryFiles.ReadStamp(handle) };
        }

        public void Dispose() => _scratch.Delete(recursive: true);
    }

    [Fact]
    public async Task Creating_with_clips_rolls_back_the_collection_and_all_links_on_a_stale_revision()
    {
        using var f=new Fixture();
        await f.InitializeAsync();
        var first=await f.TargetAsync(f.First);
        var second=await f.TargetAsync(f.Second);
        await f.Index.AssignCollectionsAsync([second],null,null);
        await Assert.ThrowsAsync<LibraryConflictException>(()=>f.Index.CreateWithClipsAsync("Highlights",[first,second]));
        Assert.Empty(await f.Index.ReadReferenceCollectionsAsync());
        var item=await f.Index.CreateWithClipsAsync("Highlights",[first,await f.TargetAsync(f.Second)]);
        Assert.Equal(0,await f.Index.AssignCollectionsAsync([first],null,null,referenceCollection:item));
        Assert.Equal(1,await f.Index.AssignCollectionsAsync([first],null,null,referenceCollection:item,addReference:false));
        Assert.Equal(0,await f.Index.AssignCollectionsAsync([first],null,null,referenceCollection:item,addReference:false));
        await Assert.ThrowsAsync<LibraryConflictException>(()=>f.Index.CreateWithClipsAsync("highlights",[first]));
        Assert.Single(await f.Index.ReadReferenceCollectionsAsync());
    }

    [Fact]
    public async Task Create_tag_with_clips_is_atomic_across_games_and_preserves_scope()
    {
        using var f=new Fixture();
        f.WriteMetadata(f.First,"steam:220","First");
        f.WriteMetadata(f.Second,"steam:400","Second");
        await f.InitializeAsync();
        var a=await f.TargetAsync(f.First);
        var b=await f.TargetAsync(f.Second);
        var gameTag=new LibraryTagDefinition(0,"Turning point","steam:220",null);
        await Assert.ThrowsAsync<LibraryConflictException>(()=>f.Index.CreateTagWithClipsAsync(gameTag,[a,b]));
        var saved=await f.Index.CreateTagWithClipsAsync(gameTag,[a]);
        Assert.True(saved.Id>0);
        Assert.Equal(gameTag.GameId,saved.GameId);
        var shared=new LibraryTagDefinition(0,"Highlight",null,null);
        await Assert.ThrowsAsync<LibraryConflictException>(()=>f.Index.CreateTagWithClipsAsync(shared,[b,a]));
        var tag=await f.Index.CreateTagWithClipsAsync(shared,[b,await f.TargetAsync(f.First)]);
        Assert.Equal(0,await f.Index.ApplyTagDeltaAsync([await f.TargetAsync(f.First),await f.TargetAsync(f.Second)],[],[],addDefinitions:[tag]));
    }

    [Fact]
    public async Task Exact_game_tag_and_folder_filters_survive_reopen_with_duplicate_names()
    {
        using var f=new Fixture();
        f.WriteMetadata(f.First,"steam:220","Same display name");
        f.WriteMetadata(f.Second,"steam:400","Same display name");
        await f.InitializeAsync();
        var aTag=await f.Index.CreateTagDefinitionAsync(new(0,"Wave9 tag","steam:220",null));
        var bTag=await f.Index.CreateTagDefinitionAsync(new(0,"Wave9 tag","steam:400",null));
        var gTag=await f.Index.CreateTagDefinitionAsync(new(0,"Wave9 tag",null,null));
        var aFolder=await f.Index.CreateCollectionAsync(new(Guid.NewGuid(),"Variant","steam:220",null,null));
        var bFolder=await f.Index.CreateCollectionAsync(new(Guid.NewGuid(),"Variant","steam:400",null,null));
        Assert.NotEqual(aTag.Id,bTag.Id);Assert.NotEqual(aFolder.Id,bFolder.Id);
        await f.Index.ApplyTagDeltaAsync([await f.TargetAsync(f.First)],[],[],addDefinitions:[aTag]);
        await f.Index.ApplyTagDeltaAsync([await f.TargetAsync(f.Second)],[],[],addDefinitions:[bTag]);
        await f.Index.ApplyTagDeltaAsync([await f.TargetAsync(f.Legacy)],[],[],addDefinitions:[gTag]);
        await f.Index.AssignCollectionsAsync([await f.TargetAsync(f.First)],aFolder.Id,null,expectedCollection:aFolder);
        await f.Index.AssignCollectionsAsync([await f.TargetAsync(f.Second)],bFolder.Id,null,expectedCollection:bFolder);
        var reference=await f.Index.CreateReferenceCollectionAsync("Across games");
        await f.Index.AssignCollectionsAsync([await f.TargetAsync(f.First),await f.TargetAsync(f.Second)],null,null,referenceCollection:reference);
        var reopened=new LibraryIndex(f.Db,f.Details,_=>new ClipHeader(10,null));
        var rows=await reopened.ReadGalleryAsync(null,null);
        var clips=PersonalLibrary.MaterializeIndexedClips(rows,default,null,[f.Root],[]);
        var service=new Muninn.Web.LibraryPageService(_=>Task.FromResult(new Muninn.Web.LibrarySnapshot(clips,1)),
            ()=>1,item=>Muninn.Media.MediaSource.Capture(item.Path),new Muninn.Web.SessionMediaRegistry(),()=>[f.Root]);
        var a=(await f.TargetAsync(f.First)).Details.IndexId!.Value;
        var b=(await f.TargetAsync(f.Second)).Details.IndexId!.Value;
        var g=(await f.TargetAsync(f.Legacy)).Details.IndexId!.Value;
        async Task<Guid[]> Page(string filter,string value,string query="",bool favorite=false)=>
            (await service.PageAsync(Muninn.NativeUi.NativeLibrarySession.CreatePageQuery(0,query,true,favorite,filter,value),1,default)).Items
                .Select(x=>x.IndexId!.Value).Order().ToArray();
        static string Key(long id)=>id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(new[]{a},await Page("tag-definition",Key(aTag.Id)));
        Assert.Equal(new[]{b},await Page("tag-definition",Key(bTag.Id)));
        Assert.Equal(new[]{g},await Page("tag-definition",Key(gTag.Id)));
        Assert.Equal(new[]{a,b,g}.Order(),await Page("tag","WAVE9 TAG"));
        Assert.Equal(new[]{a},await Page("tag-definition",Key(aTag.Id),"Preserve title",true));
        Assert.Empty(await Page("tag-definition",Key(aTag.Id),"no matching title"));
        foreach(string invalid in new[]{"","0","-1","+1"," 1","1 ","1,000","abc","9223372036854775808"})
        {
            Assert.Throws<ArgumentException>(()=>Muninn.NativeUi.NativeLibrarySession.CreatePageQuery(0,"",true,false,"tag-definition",invalid));
            // Direct projection fails closed as well, rather than showing all clips.
            Assert.Empty((await service.PageAsync(new(0,100,"",true,false,"tag-definition",invalid),1,default)).Items);
        }
        Assert.Equal(new[]{a},await Page("folder",aFolder.Id.ToString("D")));
        Assert.Equal(new[]{b},await Page("folder",bFolder.Id.ToString("D")));
        Assert.Equal(new[]{a,b}.Order(),await Page("reference",reference.Id.ToString("D")));
        Assert.Equal(new[]{a},await Page("game-id","steam:220"));
        Assert.Equal(new[]{b},await Page("game-id","steam:400"));
        Assert.Equal(new[]{a,b}.Order(),await Page("game","Same display name"));
        Assert.Empty(await Page("game-id","steam:unknown"));
        var baseGroup=Muninn.NativeUi.NativeLibrarySession.CreatePageQuery(0,"never matches",true,true,"game","Same display name");
        Assert.Equal(new[]{"steam:220","steam:400"},await service.NativeTagGameScopesAsync(baseGroup,default));
        Assert.Equal(0,await service.NativeMatchCountAsync(baseGroup,default));
        var preview=Muninn.NativeUi.NativeLibrarySession.CreatePageQuery(0,"Preserve title",true,true,"reference",
            reference.Id.ToString("D"),[new(aTag.Id,aTag.Name)],true);
        Assert.Equal(1,await service.NativeMatchCountAsync(preview,default));
        Assert.Equal((await service.PageAsync(preview,1,default)).Total,await service.NativeMatchCountAsync(preview,default));
        Assert.Equal(new[]{"steam:220"},await service.NativeTagGameScopesAsync(baseGroup with{Filter="game-id",FilterValue="steam:220"},default));
        Assert.Empty(await service.NativeTagGameScopesAsync(baseGroup with{Filter="game-id",FilterValue="steam:unknown"},default));

        var shared = Assert.Single(await reopened.ReadTagDefinitionsAsync(), t => t.Name == "Funny" && t.GameId == null);
        GalleryTagFilter[] Exact(params LibraryTagDefinition[] tags) =>
            tags.Select(tag => new GalleryTagFilter(tag.Id, tag.Name)).ToArray();
        async Task<Guid[]> Multi(string filter, string value, bool all, GalleryTagFilter[] tags,
            string search = "", bool favorite = false)
        {
            var query = Muninn.NativeUi.NativeLibrarySession.CreatePageQuery(
                0, search, true, favorite, filter, value, tags, all);
            var page = await service.PageAsync(query, 1, default);
            Assert.Equal(page.Total, page.Items.Length);
            return page.Items.Select(item => item.IndexId!.Value).Order().ToArray();
        }

        Assert.Equal(new[] { a }, await Multi("game", "Same display name", true, Exact(aTag, shared), "Preserve title", true));
        Assert.Empty(await Multi("game", "Same display name", true, Exact(aTag, bTag)));
        Assert.Equal(new[] { a, b }.Order(), await Multi("game", "Same display name", false, Exact(aTag, bTag, gTag)));
        Assert.Equal(new[] { a }, await Multi("reference", reference.Id.ToString("D"), false, Exact(aTag, gTag)));
        Assert.Empty(await Multi("folder", bFolder.Id.ToString("D"), false, Exact(aTag)));
        Assert.Empty(await Multi("game-id", "steam:220", false, Exact(bTag, gTag)));
        Assert.Equal(new[] { a, b }.Order(), await Multi("game", "Same display name", true, []));
        Assert.Equal(new[] { a, b }.Order(), await Multi("game", "Same display name", false, []));
        Assert.Throws<ArgumentException>(() => Muninn.NativeUi.NativeLibrarySession.CreatePageQuery(
            0, "", true, false, "all", "", [new(0, "Wave9 tag")], true));

        var mutable = Exact(aTag);
        var frozen = Muninn.NativeUi.NativeLibrarySession.CreatePageQuery(0,"",true,false,"game","Same display name",mutable,true);
        mutable[0]=new GalleryTagFilter(bTag.Id,bTag.Name);
        Assert.Equal(a,Assert.Single((await service.PageAsync(frozen,1,default)).Items).IndexId);
        Assert.Equal(2,(await service.PageAsync(frozen with{NativeTagFilter=null,Limit=1,Offset=1},1,default)).Total);
        var anyQuery=Muninn.NativeUi.NativeLibrarySession.CreatePageQuery(0,"",true,false,"game","Same display name",Exact(aTag,bTag),false) with{Limit=1};
        var firstPage=await service.PageAsync(anyQuery,1,default);
        var secondPage=await service.PageAsync(anyQuery with{Offset=1},1,default);
        Assert.Equal(2,firstPage.Total);Assert.Equal(2,secondPage.Total);
        Assert.Equal(new[]{a,b}.Order(),firstPage.Items.Concat(secondPage.Items).Select(i=>i.IndexId!.Value).Order());
        var unavailable = new Muninn.Web.LibraryPageService(
            _ => Task.FromResult(new Muninn.Web.LibrarySnapshot(null, 1)),
            () => 1, _ => null, new Muninn.Web.SessionMediaRegistry());
        var unavailableQuery = Muninn.NativeUi.NativeLibrarySession.CreatePageQuery(
            0, "", true, false, "all", "", Exact(aTag), true);
        await Assert.ThrowsAsync<Muninn.Web.BridgeException>(() => unavailable.PageAsync(unavailableQuery, 1, default));
        await Assert.ThrowsAsync<Muninn.Web.BridgeException>(() => unavailable.NativeTagGameScopesAsync(baseGroup, default));
        Assert.Throws<ArgumentException>(()=>Muninn.NativeUi.NativeLibrarySession.CreatePageQuery(0,"",true,false,"all","",[new(null,null!)],true));
        Assert.Throws<ArgumentException>(()=>Muninn.NativeUi.NativeLibrarySession.CreatePageQuery(0,"",true,false,"game-id",""));
        Assert.Empty((await service.PageAsync(new(0,100,"",true,false,"game-id",""),1,default)).Items);
        Assert.Null((await f.TargetAsync(f.Legacy)).Details.GameId);
        using var connection=new LibraryDatabase(f.Db).Open();
        Assert.Equal("ok",LibraryDatabase.Scalar(connection,null,"PRAGMA quick_check;"));
        Assert.Null(LibraryDatabase.Scalar(connection,null,"PRAGMA foreign_key_check;"));
    }

    [Fact]
    public async Task Explicit_unknown_association_and_variant_correction_are_atomic_and_preserve_other_metadata()
    {
        using var f=new Fixture();
        await f.InitializeAsync();
        var old=await f.Index.CreateCollectionAsync(new(Guid.NewGuid(),"Singleplayer","steam:220",null,null));
        var corrected=await f.Index.CreateCollectionAsync(new(Guid.NewGuid(),"Multiplayer","steam:220",null,null));
        var other=await f.Index.CreateCollectionAsync(new(Guid.NewGuid(),"Multiplayer","steam:400",null,null));
        await f.Index.AssignCollectionsAsync([await f.TargetAsync(f.First)],old.Id,null,expectedCollection:old);
        var scoped=await f.Index.CreateTagDefinitionAsync(new(0,"Local","steam:220",null));
        await f.Index.ApplyTagDeltaAsync([await f.TargetAsync(f.First)],[],[],addDefinitions:[scoped]);
        var reference=await f.Index.CreateReferenceCollectionAsync("References");
        await f.Index.AssignCollectionsAsync([await f.TargetAsync(f.First),await f.TargetAsync(f.Legacy)],null,null,referenceCollection:reference);
        var a=await f.TargetAsync(f.First);var unknown=await f.TargetAsync(f.Legacy);var b=await f.TargetAsync(f.Second);
        var selected=GameOrganizationSelection.From(new[]{a,unknown});
        Assert.Equal(1,selected.UnknownCount);Assert.Equal("steam:220",selected.SingleKnownGame);
        Assert.False(selected.CanTag("steam:220"));Assert.True(selected.CanTag(null));
        Assert.Null(selected.AssociationFor(null,false));
        Assert.Throws<LibraryConflictException>(()=>selected.AssociationFor(corrected,false));
        Assert.Throws<LibraryConflictException>(()=>selected.AssociationFor(other,true));
        Assert.Throws<LibraryConflictException>(()=>GameOrganizationSelection.From(new[]{a,b}).AssociationFor(corrected,true));
        string? associate=selected.AssociationFor(corrected,true);
        Assert.Equal("steam:220",associate);
        // A stale folder definition is rejected inside the same transaction.
        await f.Index.UpdateCollectionAsync(corrected,corrected with{Name="Online"});
        await Assert.ThrowsAsync<LibraryConflictException>(()=>f.Index.AssignCollectionsAsync([a,unknown],corrected.Id,associate,expectedCollection:corrected));
        corrected=corrected with{Name="Online"};
        // Fail the second target's real SQL revision write after the first target
        // and unknown association have been attempted. Both changes must roll back.
        using(var connection=new LibraryDatabase(f.Db).Open())
            LibraryDatabase.Execute(connection,null,$"""
                CREATE TRIGGER wave9_abort BEFORE UPDATE OF revision ON clips
                WHEN NEW.id='{unknown.Details.IndexId!.Value:N}'
                BEGIN SELECT RAISE(ABORT,'fixture rollback'); END;
                """);
        await Assert.ThrowsAnyAsync<Microsoft.Data.Sqlite.SqliteException>(()=>
            f.Index.AssignCollectionsAsync([a,unknown],corrected.Id,associate,expectedCollection:corrected));
        var afterFailureA=await f.TargetAsync(f.First);var afterFailureUnknown=await f.TargetAsync(f.Legacy);
        Assert.Equal(a.Details.IndexRevision,afterFailureA.Details.IndexRevision);
        Assert.Equal(old,afterFailureA.Details.Collection);
        Assert.Equal(unknown.Details.IndexRevision,afterFailureUnknown.Details.IndexRevision);
        Assert.Null(afterFailureUnknown.Details.GameId);Assert.Null(afterFailureUnknown.Details.Collection);
        using(var connection=new LibraryDatabase(f.Db).Open())LibraryDatabase.Execute(connection,null,"DROP TRIGGER wave9_abort;");
        var hashes=new[]{f.First,f.Second,f.Legacy}.Select(path=>SHA256.HashData(File.ReadAllBytes(path))).ToArray();
        Assert.Equal(2,await f.Index.AssignCollectionsAsync([a,unknown],corrected.Id,associate,expectedCollection:corrected));
        var reopened=new LibraryIndex(f.Db,f.Details,_=>new ClipHeader(10,null));
        var first=Assert.Single(await reopened.ReadGalleryAsync(null,f.First));
        var legacy=Assert.Single(await reopened.ReadGalleryAsync(null,f.Legacy));
        var second=Assert.Single(await reopened.ReadGalleryAsync(null,f.Second));
        Assert.Equal(corrected,first.Details.Collection);Assert.Equal(corrected,legacy.Details.Collection);
        Assert.Equal("steam:220",legacy.Details.GameId);Assert.Equal("steam:220",first.Details.GameId);
        Assert.Equal(a.Details.IndexId,first.Details.IndexId);Assert.Equal(unknown.Details.IndexId,legacy.Details.IndexId);
        Assert.Equal(a.Details.IndexRevision+1,first.Details.IndexRevision);
        Assert.Equal(unknown.Details.IndexRevision+1,legacy.Details.IndexRevision);
        Assert.Equal(a.Details.Tags,first.Details.Tags);Assert.Equal(a.Details.TagDefinitions,first.Details.TagDefinitions);
        Assert.Equal(a.Details.Bookmarks,first.Details.Bookmarks);Assert.Equal(a.Details.Title,first.Details.Title);
        Assert.Equal(a.Details.IsFavorite,first.Details.IsFavorite);Assert.Equal(a.Details.Game,first.Details.Game);
        Assert.Equal(unknown.Details.Game,legacy.Details.Game);
        Assert.Equal(new[]{reference.Id},first.ReferenceCollectionIds);
        Assert.Equal(new[]{reference.Id},legacy.ReferenceCollectionIds);
        Assert.Equal(b.Details.IndexRevision,second.Details.IndexRevision);Assert.Equal("steam:400",second.Details.GameId);
        foreach(var (path,i) in new[]{f.First,f.Second,f.Legacy}.Select((path,i)=>(path,i)))
            Assert.Equal(hashes[i],SHA256.HashData(File.ReadAllBytes(path)));
        Assert.Equal(a.Source,(await f.TargetAsync(f.First)).Source);
        Assert.Equal(unknown.Source,(await f.TargetAsync(f.Legacy)).Source);
        Assert.Equal(b.Source,(await f.TargetAsync(f.Second)).Source);
        Assert.Equal(3,Directory.EnumerateFiles(f.Root).Count());Assert.Empty(Directory.EnumerateDirectories(f.Root));
        using var verified=new LibraryDatabase(f.Db).Open();
        Assert.Equal("ok",LibraryDatabase.Scalar(verified,null,"PRAGMA quick_check;"));
        Assert.Null(LibraryDatabase.Scalar(verified,null,"PRAGMA foreign_key_check;"));
    }

    [Fact]
    public async Task Reference_sets_preserve_local_folder_metadata_and_media_across_restart()
    {
        using var f=new Fixture();
        await f.InitializeAsync();
        var folder=await f.Index.CreateCollectionAsync(new(Guid.NewGuid(),"Episode One","steam:220",null,null));
        await f.Index.AssignCollectionAsync(await f.TargetAsync(f.First),folder.Id);
        var a=await f.TargetAsync(f.First);var b=await f.TargetAsync(f.Second);
        var originalHash=SHA256.HashData(File.ReadAllBytes(f.First));
        var highlights=await f.Index.CreateReferenceCollectionAsync("Highlights");
        var favorites=await f.Index.CreateReferenceCollectionAsync("Best moments");
        await Assert.ThrowsAsync<LibraryConflictException>(()=>f.Index.CreateReferenceCollectionAsync("highlights"));
        Assert.Equal(2,await f.Index.AssignCollectionsAsync([a,b],null,null,referenceCollection:highlights));
        Assert.Equal(1,await f.Index.AssignCollectionsAsync([a],null,null,referenceCollection:favorites));
        var reopened=new LibraryIndex(f.Db,f.Details,_=>new ClipHeader(10,null));
        var first=Assert.Single(await reopened.ReadGalleryAsync(null,f.First));
        var second=Assert.Single(await reopened.ReadGalleryAsync(null,f.Second));
        Assert.Equal(folder.Id,first.Details.Collection?.Id);
        Assert.Equal(a.Details.IndexRevision,first.Details.IndexRevision);
        Assert.Equal(a.Details.IndexId,first.Details.IndexId);
        Assert.Equal(a.Details.GameId,first.Details.GameId);
        Assert.Equal(a.Details.Tags,first.Details.Tags);
        Assert.Equal(a.Details.Bookmarks,first.Details.Bookmarks);
        Assert.True(first.Details.IsFavorite);
        Assert.Equal(new[]{highlights.Id,favorites.Id}.Order(),first.ReferenceCollectionIds.Order());
        Assert.Equal(new[]{highlights.Id},second.ReferenceCollectionIds);
        Assert.Equal(originalHash,SHA256.HashData(File.ReadAllBytes(f.First)));
        await reopened.EditReferenceCollectionAsync(highlights,"Renamed");
        await Assert.ThrowsAsync<LibraryConflictException>(()=>reopened.AssignCollectionsAsync([a],null,null,referenceCollection:highlights));
        var renamed=highlights with{Name="Renamed"};
        File.AppendAllText(f.Second,"changed");
        // The first valid edge must not be removed when another batch member is stale.
        await Assert.ThrowsAsync<LibraryConflictException>(()=>reopened.AssignCollectionsAsync([a,b],null,null,referenceCollection:renamed,addReference:false));
        Assert.Contains(highlights.Id,Assert.Single(await reopened.ReadGalleryAsync(null,f.First)).ReferenceCollectionIds);
        await reopened.AssignCollectionsAsync([a],null,null,referenceCollection:favorites,addReference:false);
        Assert.Equal(new[]{highlights.Id},Assert.Single(await reopened.ReadGalleryAsync(null,f.First)).ReferenceCollectionIds);
        await reopened.EditReferenceCollectionAsync(renamed,null);
        first=Assert.Single(await reopened.ReadGalleryAsync(null,f.First));
        Assert.Empty(first.ReferenceCollectionIds);
        Assert.Equal(folder.Id,first.Details.Collection?.Id);
        Assert.Equal(originalHash,SHA256.HashData(File.ReadAllBytes(f.First)));
        using var connection=new LibraryDatabase(f.Db).Open();
        Assert.Equal("ok",LibraryDatabase.Scalar(connection,null,"PRAGMA integrity_check;"));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    public async Task Upgrade_preserves_folder_membership_and_annotations(int version)
    {
        using var f = new Fixture();
        await f.InitializeAsync();
        var folder = await f.Index.CreateCollectionAsync(new(Guid.NewGuid(), "Episode One", "steam:220", null, null));
        await f.Index.AssignCollectionAsync(await f.TargetAsync(f.First), folder.Id);
        var previous = (await f.TargetAsync(f.First)).Details;
        using (var connection = new LibraryDatabase(f.Db).Open())
        {
            LibraryDatabase.Execute(connection, null, "DROP TABLE physical_folder_tags; DROP TABLE clip_reference_collections; DROP TABLE reference_collections; ALTER TABLE clips DROP COLUMN new_seen; DROP TABLE replay_union_members; DROP TABLE replay_unions;");
            if (version == 6) LibraryDatabase.Execute(connection, null, "DROP TABLE discovered_title_folders;");
            LibraryDatabase.Execute(connection, null, $"PRAGMA user_version={version};");
        }
        var upgraded = new LibraryIndex(f.Db, f.Details, _ => new ClipHeader(10, null));
        var row = Assert.Single(await upgraded.ReadGalleryAsync(null, f.First));
        Assert.Equal(folder.Id, row.Details.Collection?.Id);
        Assert.Equal(previous.IndexRevision, row.Details.IndexRevision);
        Assert.Equal(previous.Tags, row.Details.Tags);
        Assert.Equal(previous.Title, row.Details.Title);
        Assert.True(row.Details.IsFavorite);
        Assert.Equal(previous.Bookmarks, row.Details.Bookmarks);
        Assert.Equal(folder, Assert.Single(await upgraded.ReadCollectionsAsync()));
        Assert.Equal("fixture", File.ReadAllText(f.First));
    }

    [Fact]
    public async Task Discovered_title_folders_stay_scoped_unassigned_and_respect_rename_deletion()
    {
        using var f = new Fixture();
        await f.InitializeAsync();
        var parent = new Muninn.Discovery.CatalogEntry("steam:220", "Half-Life 2", Muninn.Discovery.CatalogSource.Steam, [], [], new())
        {
            AliasIds = ["steam:380", "steam:420", "steam:340", "gog:duplicate"],
            RelatedTitles = [new("steam:380", "Episode One"), new("steam:420", "Episode Two"), new("steam:340", "Lost Coast")]
        };
        var existing = await f.Index.CreateCollectionAsync(new(Guid.NewGuid(), "Episode One", parent.Id, "#60A5FA", null));
        var global = await f.Index.CreateCollectionAsync(new(Guid.NewGuid(), "Episode Two", null, null, null));
        Assert.Equal(2, await f.Index.EnsureDiscoveredTitleFoldersAsync([parent]));
        var all = await f.Index.ReadCollectionsAsync();
        Assert.Equal(4, all.Length);
        Assert.Equal(existing, Assert.Single(all, item => item.Id == existing.Id));
        Assert.Equal(global, Assert.Single(all, item => item.Id == global.Id));
        Assert.Equal(3, all.Count(item => item.GameId == parent.Id));
        Assert.Null((await f.TargetAsync(f.First)).Details.Collection);
        Assert.Null((await f.TargetAsync(f.Second)).Details.Collection);
        Assert.Null(new GameCollectionPreference().Resolve(null));
        Assert.Equal(existing.Id, new GameCollectionPreference { ManualCollection = existing.Id }.Resolve(null));
        Assert.Null(new GameCollectionPreference { Automatic = true }.Resolve(@"C:\Games\Half-Life 2\hl2.exe"));
        Assert.Null(RecordingCollections.Resolve(new AppSettings(), parent.Id, null));
        var ep2 = Assert.Single(all, item => item.GameId == parent.Id && item.Name == "Episode Two");
        await f.Index.UpdateCollectionAsync(existing, existing with { Name = "My renamed episode" });
        await f.Index.DeleteCollectionAsync(ep2);
        var reopened = new LibraryIndex(f.Db, f.Details, _ => new ClipHeader(10, null));
        Assert.Equal(0, await reopened.EnsureDiscoveredTitleFoldersAsync([parent]));
        all = await reopened.ReadCollectionsAsync();
        Assert.Equal("My renamed episode", Assert.Single(all, item => item.Id == existing.Id).Name);
        Assert.DoesNotContain(all, item => item.Id == ep2.Id);
        Assert.Single(all, item => item.Name == "Episode Two"); // global only
        Assert.Equal("fixture", File.ReadAllText(f.First));
    }

    [Fact]
    public async Task Folder_generation_requires_verified_distinct_title_evidence()
    {
        using var f = new Fixture();
        await f.InitializeAsync();
        var parent = new Muninn.Discovery.CatalogEntry("steam:220", "Half-Life 2", Muninn.Discovery.CatalogSource.Steam, [], [], new())
        {
            AliasIds = ["steam:380"], RelatedTitles = [new("steam:380", "Episode One")]
        };
        Assert.Equal(0, await f.Index.EnsureDiscoveredTitleFoldersAsync([
            parent with { IsUnverified = true },
            parent with { Rules = new(Inclusion: Muninn.Discovery.CatalogInclusion.Exclude) },
            parent with { Rules = new(Classification: Muninn.Discovery.AppClassification.Companion) },
            parent with { RelatedTitles = [] },
            parent with { AliasIds = [] }
        ]));
        Assert.Empty(await f.Index.ReadCollectionsAsync());
    }

    [Fact]
    public async Task Turning_tag_into_folder_preserves_members_and_rejects_conflicts_atomically()
    {
        using var f = new Fixture();
        await f.InitializeAsync();
        var tag = Assert.Single(await f.Index.ReadTagDefinitionsAsync(), t => t.Name == "Funny");
        var before = await f.TargetAsync(f.First);
        var other = await f.Index.CreateCollectionAsync(new(Guid.NewGuid(), "Other", "steam:220", null, null));
        await f.Index.AssignCollectionAsync(before, other.Id);
        await Assert.ThrowsAsync<LibraryConflictException>(() => f.Index.ConvertTagToCollectionAsync(tag));
        Assert.Contains("Funny", (await f.TargetAsync(f.First)).Details.Tags);
        Assert.DoesNotContain(await f.Index.ReadCollectionsAsync(), c => c.Name == "Funny");
        await f.Index.AssignCollectionAsync(await f.TargetAsync(f.First), null);
        var count = await f.Index.ConvertTagToCollectionAsync(tag);
        Assert.Equal(2, count);
        var folder = Assert.Single(await f.Index.ReadCollectionsAsync(), c => c.Name == "Funny");
        foreach (var path in new[] { f.First, f.Second })
        {
            var after = await f.TargetAsync(path);
            Assert.Equal(folder.Id, after.Details.Collection?.Id);
            Assert.DoesNotContain("Funny", after.Details.Tags);
            Assert.Contains("Multiplayer", after.Details.Tags);
            Assert.True(after.Details.IsFavorite);
            Assert.Equal("fixture", File.ReadAllText(path));
        }
        Assert.DoesNotContain(await f.Index.ReadTagDefinitionsAsync(), t => t.Id == tag.Id);
    }

    [Fact]
    public async Task Session_identity_round_trips_through_index_and_fresh_save_repair()
    {
        using var f = new Fixture();
        var session = Guid.NewGuid();
        f.WriteMetadata(f.First, "steam:220", "Half-Life 2", sessionId: session);
        await f.InitializeAsync();
        Assert.Equal(session, (await f.TargetAsync(f.First)).Details.RecordingSessionId);
        Assert.Null((await f.TargetAsync(f.Legacy)).Details.RecordingSessionId);
        f.WriteMetadata(f.Legacy, "steam:220", "Half-Life 2", sessionId: session);
        Assert.True(await f.Index.RepairRecordedCollectionAsync(f.Legacy));
        Assert.Equal(session, (await f.TargetAsync(f.Legacy)).Details.RecordingSessionId);
        Assert.False(await f.Index.RepairRecordedCollectionAsync(f.Legacy));
    }

    [Fact]
    public async Task Collections_are_scoped_exclusive_and_leave_ordinary_annotations_and_media_unchanged()
    {
        using var f = new Fixture();
        await f.InitializeAsync();
        var one = await f.Index.CreateCollectionAsync(new(Guid.NewGuid(), "Episode 1", "steam:220", "#FB923C", "Episode 1"));
        var two = await f.Index.CreateCollectionAsync(new(Guid.NewGuid(), "Episode 2", "steam:220", null, null));
        var global = await f.Index.CreateCollectionAsync(new(Guid.NewGuid(), "Friends", null, null, null));
        var before = await f.TargetAsync(f.First);
        Assert.Equal("steam:220", before.Details.GameId);
        Assert.Equal("steam:400", (await f.TargetAsync(f.Second)).Details.GameId);
        Assert.Null((await f.TargetAsync(f.Legacy)).Details.GameId);
        Assert.True(global.AppliesTo(null));
        Assert.False(one.AppliesTo("steam:400"));
        Assert.False(one.AppliesTo(null));

        await f.Index.AssignCollectionAsync(before, one.Id);
        var assigned = await f.TargetAsync(f.First);
        Assert.Equal(one, assigned.Details.Collection);
        Assert.Equal(before.Source, assigned.Source);
        Assert.Equal(before.Details.Tags, assigned.Details.Tags);
        Assert.Equal(before.Details.IsFavorite, assigned.Details.IsFavorite);
        Assert.Equal(before.Details.Title, assigned.Details.Title);
        Assert.Equal(before.Details.Bookmarks, assigned.Details.Bookmarks);
        Assert.Equal(before.Details.IndexId, assigned.Details.IndexId);
        Assert.Equal(before.Details.IndexRevision + 1, assigned.Details.IndexRevision);
        await Assert.ThrowsAsync<LibraryConflictException>(() => f.Index.AssignCollectionAsync(before, two.Id));

        var second = await f.TargetAsync(f.Second);
        await Assert.ThrowsAsync<LibraryConflictException>(() => f.Index.AssignCollectionAsync(second, one.Id));
        Assert.Equal(second.Details.IndexRevision, (await f.TargetAsync(f.Second)).Details.IndexRevision);
        var legacy = await f.TargetAsync(f.Legacy);
        await Assert.ThrowsAsync<LibraryConflictException>(() => f.Index.AssignCollectionAsync(legacy, one.Id));
        await f.Index.AssignCollectionAsync(legacy, global.Id);
        Assert.Equal(global, (await f.TargetAsync(f.Legacy)).Details.Collection);

        await f.Index.AssignCollectionAsync(assigned, two.Id);
        var reassigned = await f.TargetAsync(f.First);
        Assert.Equal(two, reassigned.Details.Collection);
        var reopened = new LibraryIndex(f.Db);
        Assert.Equal(two, Assert.Single(await reopened.ReadGalleryAsync(null, f.First)).Details.Collection);
        Assert.Equal(3, (await reopened.ReadCollectionsAsync()).Length);
        await reopened.AssignCollectionAsync(reassigned, null);
        Assert.Null((await f.TargetAsync(f.First)).Details.Collection);
        Assert.False(Directory.Exists(Path.Combine(f.Root, "Episode 1")));
        Assert.Equal("fixture", File.ReadAllText(f.First));
    }

    [Fact]
    public async Task Duplicate_names_and_overlapping_physical_destinations_are_rejected()
    {
        using var f = new Fixture();
        await f.InitializeAsync();
        await f.Index.CreateCollectionAsync(new(Guid.NewGuid(), " Episode 1 ", "steam:220", null, "Episode 1"));
        await Assert.ThrowsAsync<LibraryConflictException>(() =>
            f.Index.CreateCollectionAsync(new(Guid.NewGuid(), "EPISODE 1", "steam:220", null, null)));
        await Assert.ThrowsAsync<LibraryConflictException>(() =>
            f.Index.CreateCollectionAsync(new(Guid.NewGuid(), "Global", null, null, "episode 1")));
        await f.Index.CreateCollectionAsync(new(Guid.NewGuid(), "Episode 1", "steam:400", null, "Episode 1"));
        foreach (string invalid in new[] { "..", "CON.txt", @"A\B", "C:", "SteelSeries Moments", "Cache", "Trailing." })
            Assert.Throws<ArgumentException>(() => { _ = f.Index.CreateCollectionAsync(new(Guid.NewGuid(), "Bad", null, null, invalid)); });
        Assert.Equal(2, (await f.Index.ReadCollectionsAsync()).Length);
    }

    [Fact]
    public async Task E1_migration_keeps_existing_annotations_and_rejects_an_incompatible_v4()
    {
        using var f = new Fixture();
        await f.InitializeAsync();
        var before = await f.TargetAsync(f.First);
        using (var connection = new LibraryDatabase(f.Db).Open())
            LibraryDatabase.Execute(connection, null, "DROP TABLE physical_folder_tags; DROP TABLE clip_reference_collections; DROP TABLE reference_collections; ALTER TABLE clips DROP COLUMN new_seen; DROP TABLE replay_union_members; DROP TABLE replay_unions; DROP TABLE discovered_title_folders; DROP TABLE clip_collections; DROP TABLE collections; CREATE TABLE tags_v4(id INTEGER PRIMARY KEY,name TEXT NOT NULL,name_key TEXT NOT NULL UNIQUE,color TEXT); INSERT INTO tags_v4 SELECT id,name,name_key,color FROM tags; CREATE TABLE clip_tags_v4(clip_id TEXT NOT NULL REFERENCES clips(id) ON DELETE CASCADE,tag_id INTEGER NOT NULL REFERENCES tags_v4(id),PRIMARY KEY(clip_id,tag_id)); INSERT INTO clip_tags_v4 SELECT * FROM clip_tags; DROP TABLE clip_tags; DROP TABLE tags; ALTER TABLE tags_v4 RENAME TO tags; ALTER TABLE clip_tags_v4 RENAME TO clip_tags; CREATE INDEX clip_tags_reverse ON clip_tags(tag_id,clip_id); PRAGMA user_version=4;");
        var newer = new LibraryIndex(f.Db);
        var after = Assert.Single(await newer.ReadGalleryAsync(null, f.First));
        Assert.Equal(before.Details.IndexId, after.Details.IndexId);
        Assert.Equal(before.Details.Tags, after.Details.Tags);
        Assert.Null(after.Details.Collection);
        using (var connection = new LibraryDatabase(f.Db).Open())
            LibraryDatabase.Execute(connection, null, "DROP TABLE physical_folder_tags; DROP TABLE clip_reference_collections; DROP TABLE reference_collections; ALTER TABLE clips DROP COLUMN new_seen; DROP TABLE replay_union_members; DROP TABLE replay_unions; DROP TABLE discovered_title_folders; DROP TABLE clip_collections; DROP TABLE collections; ALTER TABLE tags DROP COLUMN color; PRAGMA user_version=4;");
        await Assert.ThrowsAsync<InvalidDataException>(() => new LibraryIndex(f.Db).ReadCollectionsAsync());
        Assert.True(File.Exists(f.First));
    }
    [Fact]
    public async Task Scoped_colors_and_default_survive_reopen_without_changing_membership()
    {
        using var f = new Fixture();
        await f.InitializeAsync();
        var global = await f.Index.CreateTagDefinitionAsync(new(0, "Highlight", null, "#4ADE80"));
        var local = await f.Index.CreateTagDefinitionAsync(new(0, "Highlight", "steam:220", null));
        var other = await f.Index.CreateTagDefinitionAsync(new(0, "Highlight", "steam:400", "#F87171"));
        var folder = await f.Index.CreateCollectionAsync(new(Guid.NewGuid(), "Variant", "steam:220", null, "Variant"));
        var otherFolder = await f.Index.CreateCollectionAsync(new(Guid.NewGuid(), "Variant", "steam:400", "#FACC15", null));
        await f.Index.ApplyTagDeltaAsync([await f.TargetAsync(f.First)], [], [], addDefinitions: [local]);
        await f.Index.AssignCollectionAsync(await f.TargetAsync(f.First), folder.Id);
        var before = await f.TargetAsync(f.First);

        var blue = local with { Color = "#60A5FA" };
        var orange = folder with { Color = "#FB923C" };
        await f.Index.UpdateTagDefinitionAsync(local, blue);
        await f.Index.UpdateCollectionAsync(folder, orange);
        await Assert.ThrowsAsync<LibraryConflictException>(() => f.Index.UpdateTagDefinitionAsync(local, local));
        await Assert.ThrowsAsync<LibraryConflictException>(() => f.Index.UpdateCollectionAsync(folder, folder));
        Assert.Throws<ArgumentException>(() => { _ = f.Index.UpdateTagDefinitionAsync(blue, blue with { Color = "invalid" }); });
        Assert.Throws<ArgumentException>(() => { _ = f.Index.UpdateCollectionAsync(orange, orange with { Color = "invalid" }); });

        LibraryIndex Reopen() => new(f.Db, f.Details, _ => new ClipHeader(10, null));
        async Task Check(LibraryIndex index, LibraryTagDefinition expectedTag, LibraryCollection expectedFolder)
        {
            var definitions = await index.ReadTagDefinitionsAsync();
            Assert.Contains(global, definitions);
            Assert.Contains(other, definitions);
            Assert.Contains(otherFolder, await index.ReadCollectionsAsync());
            var row = Assert.Single(await index.ReadGalleryAsync(null, f.First));
            Assert.Contains(expectedTag, row.Details.TagDefinitions);
            Assert.Equal(expectedFolder, row.Details.Collection);
            Assert.Equal(before.Details.IndexId, row.Details.IndexId);
            Assert.Equal(before.Details.IndexRevision, row.Details.IndexRevision);
            Assert.Equal(before.Stamp, row.Stamp);
            Assert.Equal(before.Details.Bookmarks, row.Details.Bookmarks);
            Assert.Equal("fixture", File.ReadAllText(f.First));
            Assert.False(Directory.Exists(Path.Combine(f.Root, "Variant")));
        }

        var reopened = Reopen();
        await Check(reopened, blue, orange);
        await reopened.UpdateTagDefinitionAsync(blue, local);
        await reopened.UpdateCollectionAsync(orange, folder);
        await Check(Reopen(), local, folder);
    }

    [Fact]
    public async Task Management_preserves_membership_on_edit_and_clears_only_membership_on_delete()
    {
        using var f = new Fixture();
        await f.InitializeAsync();
        var original = await f.Index.CreateCollectionAsync(new(Guid.NewGuid(), "Episode 1", null, null, null));
        await f.Index.AssignCollectionAsync(await f.TargetAsync(f.First), original.Id);
        var before = await f.TargetAsync(f.First);
        var edited = original with { Name = "Episode One", GameId = "steam:220", Color = "#FB923C", FolderLeaf = "Episode One" };
        await f.Index.UpdateCollectionAsync(original, edited);
        Assert.Equal(edited, (await f.TargetAsync(f.First)).Details.Collection);
        await Assert.ThrowsAsync<LibraryConflictException>(() => f.Index.UpdateCollectionAsync(edited, edited with { GameId = "steam:400" }));
        await Assert.ThrowsAsync<LibraryConflictException>(() => f.Index.DeleteCollectionAsync(original));
        Assert.Equal(1, await f.Index.DeleteCollectionAsync(edited));
        var after = await f.TargetAsync(f.First);
        Assert.Null(after.Details.Collection);
        Assert.Equal(before.Source, after.Source);
        Assert.Equal(before.Details.Tags, after.Details.Tags);
        Assert.Equal(before.Details.Bookmarks, after.Details.Bookmarks);
        Assert.Equal(before.Details.IndexId, after.Details.IndexId);
        Assert.Equal(before.Details.IndexRevision + 1, after.Details.IndexRevision);
        Assert.False(Directory.Exists(Path.Combine(f.Root, "Episode One")));
    }
    [Fact]
    public async Task Bulk_assignment_is_atomic_and_explicit_legacy_association_preserves_annotations()
    {
        using var f = new Fixture();
        await f.InitializeAsync();
        var collection = await f.Index.CreateCollectionAsync(new(Guid.NewGuid(), "Episode", "steam:220", null, null));
        var first = await f.TargetAsync(f.First);
        var second = await f.TargetAsync(f.Second);
        var legacy = await f.TargetAsync(f.Legacy);
        await Assert.ThrowsAsync<LibraryConflictException>(() => f.Index.AssignCollectionsAsync([first, second], collection.Id, null));
        Assert.Equal(first.Details.IndexRevision, (await f.TargetAsync(f.First)).Details.IndexRevision);
        Assert.Null((await f.TargetAsync(f.First)).Details.Collection);
        await Assert.ThrowsAsync<LibraryConflictException>(() => f.Index.AssignCollectionsAsync([legacy], collection.Id, null));
        Assert.Equal(2, await f.Index.AssignCollectionsAsync([first, legacy], collection.Id, "steam:220"));
        var associated = await f.TargetAsync(f.Legacy);
        Assert.Equal("steam:220", associated.Details.GameId);
        Assert.Equal(collection, associated.Details.Collection);
        Assert.Equal(legacy.Details.IndexId, associated.Details.IndexId);
        Assert.Equal(legacy.Source, associated.Source);
        Assert.Equal(legacy.Details.Tags, associated.Details.Tags);
        await Assert.ThrowsAsync<LibraryConflictException>(() => f.Index.AssignCollectionsAsync([associated], null, "steam:400"));
        Assert.Equal(1, await f.Index.AssignCollectionsAsync([associated], null, null));
        Assert.Null((await f.TargetAsync(f.Legacy)).Details.Collection);
    }

    [Fact]
    public void Collection_navigation_uses_ids_not_names()
    {
        var id = Guid.NewGuid();
        var collection = new LibraryCollection(id, "Episode 1", "steam:220", null, null);
        var first = new ClipDetails(DateTimeOffset.UtcNow, "Same name") { GameId = "steam:220", Collection = collection };
        var unrelated = first with { GameId = "steam:400", Collection = null };
        var legacy = first with { GameId = null, Collection = null };
        var group = GalleryFolderKey.For(first);
        Assert.True(new GalleryFolderSelection(group).Matches(first));
        Assert.False(new GalleryFolderSelection(group).Matches(unrelated));
        Assert.False(new GalleryFolderSelection(group).Matches(legacy));
        Assert.True(new GalleryFolderSelection(group, true, id).Matches(first));
        Assert.False(new GalleryFolderSelection(group, true).Matches(first));
        Assert.True(new GalleryFolderSelection(group, true).Matches(first with { Collection = null }));
        Assert.True(new GalleryFolderSelection(GalleryFolderKey.All).Matches(legacy));
    }

    [Fact]
    public async Task Recorded_collection_import_and_late_repair_are_scope_checked_and_do_not_reapply_after_edits()
    {
        using var f = new Fixture();
        await f.InitializeAsync();
        var collection = await f.Index.CreateCollectionAsync(new(Guid.NewGuid(), "Episode 1", "steam:220", null, null));
        f.WriteMetadata(f.Legacy, "steam:220", "Half-Life 2", collection.Id);
        Assert.True(await f.Index.RepairRecordedCollectionAsync(f.Legacy));
        var repaired = await f.TargetAsync(f.Legacy);
        Assert.Equal(collection, repaired.Details.Collection);
        await f.Index.AssignCollectionsAsync([repaired], null, null);
        Assert.False(await f.Index.RepairRecordedCollectionAsync(f.Legacy));
        Assert.Null((await f.TargetAsync(f.Legacy)).Details.Collection);

        string fresh = Path.Combine(f.Root, "new.mp4");
        File.WriteAllText(fresh, "new fixture");
        f.WriteMetadata(fresh, "steam:220", "Half-Life 2", collection.Id);
        string wrong = Path.Combine(f.Root, "other.mp4");
        File.WriteAllText(wrong, "other fixture");
        f.WriteMetadata(wrong, "steam:400", "Portal", collection.Id);
        await f.InitializeAsync();
        Assert.Equal(collection, (await f.TargetAsync(fresh)).Details.Collection);
        Assert.Null((await f.TargetAsync(wrong)).Details.Collection);
    }

    [Fact]
    public void Collection_preference_manual_none_automatic_exact_match_and_json_roundtrip()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var pref = new GameCollectionPreference
        {
            ManualCollection = first,
            Executables = System.Collections.Immutable.ImmutableDictionary<string,Guid>.Empty
                .Add(@"C:\Games\Test\game.exe", second)
        };
        var settings = new AppSettings { EnableLibraryIndex = true, RecordingCollections =
            System.Collections.Immutable.ImmutableDictionary<string,GameCollectionPreference>.Empty.Add("steam:42", pref) };
        Assert.Equal(first, RecordingCollections.Resolve(settings, "steam:42", @"C:\Games\Test\game.exe"));
        Assert.Null(RecordingCollections.Resolve(settings, null, @"C:\Games\Test\game.exe"));
        var loaded = AppSettings.Parse(settings.ToJson());
        Assert.Equal(first, RecordingCollections.Resolve(loaded, "steam:42", null));
        var automatic = pref with { Automatic = true };
        Assert.Equal(second, automatic.Resolve(@"c:\games\test\GAME.exe"));
        Assert.Null(automatic.Resolve(@"C:\Other\game.exe"));
        Assert.Null(automatic.Resolve(null));
        Assert.Null(automatic.Resolve(@"C:\Games\Test\shared.exe")); // no mode inferred from a shared/unlinked executable
        Assert.Null((pref with { ManualCollection = null }).Resolve(@"C:\Games\Test\game.exe"));
        Assert.Null((automatic with { Executables = automatic.Executables.Add(@"c:\games\test\GAME.exe", first) }).Resolve(@"C:\Games\Test\game.exe"));
    }

    [Fact]
    public async Task Scoped_tags_are_distinct_and_batch_assignment_is_atomic()
    {
        using var f = new Fixture();
        await f.InitializeAsync();
        var hl = await f.Index.CreateTagDefinitionAsync(new(0, "Modded", "steam:220", "#FB923C"));
        var portal = await f.Index.CreateTagDefinitionAsync(new(0, "Modded", "steam:400", "#60A5FA"));
        var global = await f.Index.CreateTagDefinitionAsync(new(0, "Modded", null, null));
        Assert.NotEqual(hl.Id, portal.Id);
        Assert.False(hl.AppliesTo("steam:400"));
        Assert.True(global.AppliesTo(null));
        var a = await f.TargetAsync(f.First);
        var b = await f.TargetAsync(f.Second);
        await Assert.ThrowsAsync<LibraryConflictException>(() =>
            f.Index.ApplyTagDeltaAsync([a,b], [], [], default, addDefinitions: [hl]));
        Assert.Equal(a.Details.IndexRevision, (await f.TargetAsync(f.First)).Details.IndexRevision);
        await f.Index.ApplyTagDeltaAsync([a], [], [], default, addDefinitions: [hl]);
        await f.Index.ApplyTagDeltaAsync([b], [], [], default, addDefinitions: [portal]);
        a = await f.TargetAsync(f.First);
        b = await f.TargetAsync(f.Second);
        Assert.Contains(hl, a.Details.TagDefinitions);
        Assert.Contains(portal, b.Details.TagDefinitions);
        Assert.True(new GalleryTagFilter(hl.Id, hl.Name).Matches(a.Details));
        Assert.False(new GalleryTagFilter(hl.Id, hl.Name).Matches(b.Details));
        await Assert.ThrowsAsync<LibraryConflictException>(() =>
            f.Index.ApplyTagDeltaAsync([a], [], [], default, addDefinitions: [global]));
        await f.Index.SaveGalleryDetailsAsync(a, a.Details with { IsFavorite = false }, default);
        a = await f.TargetAsync(f.First);
        Assert.Contains(hl, a.Details.TagDefinitions);
        await Assert.ThrowsAsync<LibraryConflictException>(() =>
            f.Index.UpdateTagDefinitionAsync(hl, hl with { GameId = "steam:400", Name = "Other" }));
        await f.Index.ApplyTagDeltaAsync([a], [], [], default, addDefinitions: [global], removeDefinitions: [hl]);
        Assert.Contains(global, (await f.TargetAsync(f.First)).Details.TagDefinitions);
        await f.Index.DeleteTagDefinitionAsync(portal);
        Assert.DoesNotContain(portal, (await f.TargetAsync(f.Second)).Details.TagDefinitions);
        var recreated = await f.Index.CreateTagDefinitionAsync(portal with { Id = 0 });
        Assert.NotEqual(portal.Id, recreated.Id);
        Assert.Equal("fixture", File.ReadAllText(f.First));
    }
    [Fact]
    public async Task Verified_observed_related_titles_route_same_renderer_and_preserve_manual_correction_on_reopen()
    {
        using var f=new Fixture();
        const string game="steam:220",other="steam:400",one="steam:380",two="steam:420";
        string exe=Path.Combine(f.Root,"hl2.exe");
        File.WriteAllText(exe,"synthetic renderer");
        var entry=new Muninn.Discovery.CatalogEntry(game,"Half-Life 2",Muninn.Discovery.CatalogSource.Steam,[f.Root],[exe],new())
        {
            AliasIds=[one,two],
            RelatedTitles=[
                new(one,"Episode One"){FullName="Half-Life 2: Episode One",SharedRenderers=[exe]},
                new(two,"Episode Two"){FullName="Half-Life 2: Episode Two",SharedRenderers=[exe]}],
            RendererExecutables=[exe]
        };
        var owner=new Muninn.Recording.WindowOwner(new IntPtr(12),34,56,78);
        var observed=new Muninn.Recording.GameCaptureObservation(owner,exe,
            new(Muninn.Discovery.CatalogMatchKind.Game,entry),new(owner,"Half-Life 2",true),true);
        var prefs=new GameCollectionPreference{Automatic=true};
        var settings=AppSettings.Parse(new AppSettings{EnableLibraryIndex=true,RecordingCollections=
            System.Collections.Immutable.ImmutableDictionary<string,GameCollectionPreference>.Empty.Add(game,prefs)}.ToJson());
        var current=entry;
        bool alive=true;
        int reads=0;
        Muninn.Discovery.CatalogMatch Match(string path,bool foreground)=>
            new Muninn.Discovery.GameCatalogIndex(new([current],[],0,false,default)).Match(path,foreground);
        RecordingCollectionRoute Capture(string title,Muninn.Recording.GameCaptureObservation? observation=null,AppSettings? policy=null)=>
            RecordingCollections.CaptureRoute(policy??settings,game,exe,owner,observation??observed,_=>alive,Match,_=>{reads++;return title;});
        async Task<Guid?> Lookup(Muninn.Discovery.CatalogEntry e,string title,CancellationToken ct)
        {
            await f.Index.EnsureDiscoveredTitleFoldersAsync([e],ct);
            return await f.Index.ReadDiscoveredTitleFolderAsync(e.Id,title,ct);
        }
        Task<Guid?> Resolve(RecordingCollectionRoute route)=>RecordingCollections.ResolveCapturedRouteAsync(route,Lookup,default);

        var r1=Capture("Half-Life 2: Episode One");
        var r2=Capture("Half-Life 2: Episode Two");
        Assert.Equal(one,r1.RelatedTitleId);Assert.Equal(two,r2.RelatedTitleId);
        var first=Assert.IsType<Guid>(await Resolve(r1));var second=Assert.IsType<Guid>(await Resolve(r2));
        Assert.NotEqual(first,second);
        foreach(string unknown in new[]{"","Half-Life 2","Episode One","half-life 2: Episode One",
            "Half-Life 2: Episode One ","Half-Life 2: Episode One - loading","Bad\nTitle",new string('x',256)})
            Assert.Null(await Resolve(Capture(unknown)));
        // Old path mappings and explicit manual selection still win without a title read.
        int beforeReads=reads;
        settings.RecordingCollections=settings.RecordingCollections.SetItem(game,prefs with{ManualCollection=second,Automatic=false});
        Assert.Equal(second,await Resolve(Capture("unknown")));Assert.Equal(beforeReads,reads);
        settings.RecordingCollections=settings.RecordingCollections.SetItem(game,prefs with{Executables=prefs.Executables.Add(exe,first)});
        Assert.Equal(first,await Resolve(Capture("unknown")));Assert.Equal(beforeReads,reads);
        settings.RecordingCollections=settings.RecordingCollections.SetItem(game,prefs);
        alive=false;Assert.Null(await Resolve(Capture("Half-Life 2: Episode One")));Assert.Equal(beforeReads,reads);
        alive=true;
        var reused=observed with{Owner=owner with{Started=79}};
        Assert.Null(await Resolve(Capture("Half-Life 2: Episode One",reused)));Assert.Equal(beforeReads,reads);
        var lost=RecordingCollections.CaptureRoute(settings,game,exe,owner,observed,_=>alive,Match,_=>{alive=false;return "Half-Life 2: Episode One";});
        Assert.Null(await Resolve(lost));alive=true;
        current=entry with{RelatedTitles=[..entry.RelatedTitles,new("steam:999","Collision"){FullName="Half-Life 2: Episode One",SharedRenderers=[exe]}],AliasIds=[one,two,"steam:999"]};
        Assert.Null(await Resolve(Capture("Half-Life 2: Episode One")));
        current=entry with{Rules=entry.Rules with{Inclusion=Muninn.Discovery.CatalogInclusion.Exclude}};
        beforeReads=reads;Assert.Null(await Resolve(Capture("Half-Life 2: Episode One")));Assert.Equal(beforeReads,reads);
        current=entry;
        Assert.Null(await RecordingCollections.ResolveCapturedRouteAsync(r1,(_,_,_)=>Task.FromException<Guid?>(new IOException("index unavailable")),default));

        // Existing sidecar and import path consume exactly the resolved collection ID.
        f.WriteMetadata(f.First,game,"Half-Life 2",first,Guid.NewGuid());
        string episode2=Path.Combine(f.Root,"episode2.mp4"),unknownClip=Path.Combine(f.Root,"unknown.mp4");
        File.WriteAllText(episode2,"episode two");File.WriteAllText(unknownClip,"unknown");
        f.WriteMetadata(episode2,game,"Half-Life 2",second,Guid.NewGuid());
        f.WriteMetadata(unknownClip,game,"Half-Life 2",await Resolve(Capture("Unknown mode")),Guid.NewGuid());
        await f.InitializeAsync();
        var a=await f.TargetAsync(f.First);var b=await f.TargetAsync(episode2);
        var u=await f.TargetAsync(unknownClip);var foreign=await f.TargetAsync(f.Second);
        Assert.Equal(first,a.Details.Collection!.Id);Assert.Equal(second,b.Details.Collection!.Id);
        Assert.Null(u.Details.Collection);Assert.Equal(game,u.Details.GameId);Assert.Equal(other,foreign.Details.GameId);
        var reference=await f.Index.CreateReferenceCollectionAsync("Cross game reference");
        await f.Index.AssignCollectionsAsync([a,foreign],null,null,referenceCollection:reference);
        a=await f.TargetAsync(f.First);
        var destination=(await f.Index.ReadCollectionsAsync()).Single(c=>c.Id==second);
        await f.Index.AssignCollectionsAsync([a],second,null,expectedCollection:destination);
        var reopened=new LibraryIndex(f.Db,f.Details,_=>new ClipHeader(10,null));
        var rows=await reopened.ReadGalleryAsync(null,null);
        var corrected=rows.Single(row=>row.Path==f.First);
        Assert.Equal(second,corrected.Details.Collection!.Id);Assert.Equal(a.Details.IndexId,corrected.Details.IndexId);
        Assert.Equal(game,corrected.Details.GameId);Assert.Equal(a.Details.Title,corrected.Details.Title);
        Assert.Equal(a.Details.Tags,corrected.Details.Tags);Assert.Equal(a.Details.Bookmarks,corrected.Details.Bookmarks);
        Assert.Equal(a.Details.IsFavorite,corrected.Details.IsFavorite);Assert.Equal(a.Stamp,corrected.Stamp);
        Assert.Contains(reference.Id,corrected.ReferenceCollectionIds);
        Assert.Contains(reference.Id,rows.Single(row=>row.Path==f.Second).ReferenceCollectionIds);
        Assert.Equal(second,rows.Single(row=>row.Path==episode2).Details.Collection!.Id);
        Assert.Null(rows.Single(row=>row.Path==unknownClip).Details.Collection);
        var oldFolder=(await reopened.ReadCollectionsAsync()).Single(c=>c.Id==first);
        await reopened.UpdateCollectionAsync(oldFolder,oldFolder with{Name="Renamed episode"});
        Assert.Equal(first,await reopened.ReadDiscoveredTitleFolderAsync(game,one));
        await reopened.DeleteCollectionAsync(oldFolder with{Name="Renamed episode"});
        Assert.Equal(0,await reopened.EnsureDiscoveredTitleFoldersAsync([entry]));
        Assert.Null(await reopened.ReadDiscoveredTitleFolderAsync(game,one));
        Assert.Null(await Resolve(r1));
        Assert.Equal(second,await reopened.ReadDiscoveredTitleFolderAsync(game,two));
        Assert.Null(await reopened.ReadDiscoveredTitleFolderAsync(other,two));
        Assert.Equal("fixture",File.ReadAllText(f.First));Assert.Equal("episode two",File.ReadAllText(episode2));
        Assert.Equal("unknown",File.ReadAllText(unknownClip));Assert.Equal("fixture",File.ReadAllText(f.Second));
        using var connection=new LibraryDatabase(f.Db).Open();
        Assert.Equal("ok",LibraryDatabase.Scalar(connection,null,"PRAGMA quick_check;"));
        Assert.Null(LibraryDatabase.Scalar(connection,null,"PRAGMA foreign_key_check;"));
    }
}
