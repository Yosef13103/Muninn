using System.Text.Json;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Web;

namespace QuickClip.Tests;

public sealed class WebLibraryAnnotationsTests
{
    [Fact]
    public async Task Indexed_annotations_commit_one_revision_and_reject_stale_or_foreign_sources()
    {
        var scratch=Directory.CreateTempSubdirectory("muninn-web-annotations-");
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string path=Path.Combine(root,"original.mp4");
            await File.WriteAllTextAsync(path,"fixture");
            var index=new LibraryIndex(Path.Combine(scratch.FullName,"index.sqlite3"),null,_=>new ClipHeader(4,null));
            var rootId=await index.RegisterRootAsync(root);
            await index.ReconcileAsync(rootId);
            async Task<ClipDetails?> Read(string p,CancellationToken ct)=>(await index.ReadGalleryAsync(rootId,p,ct)).SingleOrDefault()?.Details;
            async Task<ClipAnnotationResult> Save(ClipAnnotationTarget target,ClipDetails draft,CancellationToken ct)
            {
                await index.SaveGalleryDetailsAsync(target,draft,ct);
                return new(target.Path,await Read(target.Path,ct),null);
            }
            var row=Assert.Single(await index.ReadGalleryAsync(rootId,null));
            var file=new FileInfo(path);
            var item=new ClipItem(file,row.Details,new ClipHeader(4,null));
            var lib=new LibraryPageService(_=>Task.FromResult(new LibrarySnapshot([item],1)),()=>1,c=>MediaSource.Capture(c.Path),
                new SessionMediaRegistry(),()=>[root]);
            string id=(await lib.PageAsync(new(0,10,"",true,false),1,default)).Items.Single().Id;
            var service=new WebLibraryAnnotations(lib,Read,Save);
            var before=await service.ReadAsync(id,default);
            var updated=await service.SaveAsync(id,before with {Title="Named",Game="Game",Favorite=true,Tags=["Ranked"],
                Bookmarks=[new(null,1,"Moment")]},default);
            Assert.NotEqual(before.Revision,updated.Revision);
            Assert.Equal("Named",updated.Title);
            Assert.Equal("Game",updated.Game);
            Assert.True(updated.Favorite);
            Assert.Equal("Ranked",Assert.Single(updated.Tags));
            Assert.NotNull(Assert.Single(updated.Bookmarks).Id);
            await Assert.ThrowsAsync<BridgeException>(()=>service.SaveAsync(id,before,default));
            await Assert.ThrowsAsync<BridgeException>(()=>service.SaveAsync(id,updated with {Bookmarks=[new(Guid.NewGuid().ToString("N"),1,"Foreign")]},default));
            var renamed=await service.SaveAsync(id,updated with {Bookmarks=[updated.Bookmarks[0] with {Label="Renamed"}]},default);
            Assert.Equal(updated.Bookmarks[0].Id,renamed.Bookmarks[0].Id);
            Assert.Equal("fixture",await File.ReadAllTextAsync(path));
            File.Move(path,path+".parked");await File.WriteAllTextAsync(path,"foreign");
            await Assert.ThrowsAsync<ExportException>(()=>service.SaveAsync(id,renamed,default));
            Assert.Equal("foreign",await File.ReadAllTextAsync(path));
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public void Annotation_wire_rejects_unknown_fields_and_foreign_paths()
    {
        var valid=JsonSerializer.SerializeToElement(new {id="m_fixture",revision="r",title=(string?)null,game="Game",
            favorite=false,tags=new[]{"Tag"},bookmarks=new[]{new {id=(string?)null,seconds=1.0,label="mark"}}});
        var (id,request)=WebLibraryAnnotations.Parse(valid);
        Assert.Equal("m_fixture",id);Assert.Equal("Tag",Assert.Single(request.Tags));
        var invalid=JsonSerializer.SerializeToElement(new {id="m_fixture",revision="r",title=(string?)null,game="Game",
            favorite=false,tags=Array.Empty<string>(),bookmarks=Array.Empty<object>(),path="C:/foreign.mp4"});
        Assert.Throws<BridgeException>(()=>WebLibraryAnnotations.Parse(invalid));
    }

    [Fact]
    public async Task Favorite_only_verified_command_preserves_metadata_and_reprojects_exact_filter_membership()
    {
        var scratch=Directory.CreateTempSubdirectory("ac-favorite-");
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string path=Path.Combine(root,"original.mp4"),other=Path.Combine(root,"other.mp4");
            File.WriteAllText(path,"fixture");File.WriteAllText(other,"other fixture");
            string db=Path.Combine(scratch.FullName,"index.db");
            var index=new LibraryIndex(db,null,_=>new ClipHeader(4,null));
            var rid=await index.RegisterRootAsync(root);await index.ReconcileAsync(rid);
            var first=(await index.ReadGalleryAsync(rid,path)).Single();
            await index.SaveGalleryDetailsAsync(new(first.Path,first.Stamp,first.Details){Source=MediaSource.Capture(path).Stamp},
                first.Details with{Tags=["Ranked"],Bookmarks=[new(1,"Keep")]},default);
            var baseline=(await index.ReadGalleryAsync(rid,path)).Single();
            using(var connection=new LibraryDatabase(db).Open())
                LibraryDatabase.Execute(connection,null,"""
                    CREATE TRIGGER ac_no_title_game BEFORE UPDATE OF title,title_key,title_edited,game,game_key,game_edited ON clips
                    BEGIN SELECT RAISE(ABORT,'favorite rewrote title/game'); END;
                    CREATE TRIGGER ac_no_tag_delete BEFORE DELETE ON clip_tags
                    BEGIN SELECT RAISE(ABORT,'favorite rewrote tags'); END;
                    CREATE TRIGGER ac_no_bookmark_edit BEFORE UPDATE ON bookmarks
                    BEGIN SELECT RAISE(ABORT,'favorite rewrote bookmarks'); END;
                    CREATE TRIGGER ac_no_bookmark_delete BEFORE DELETE ON bookmarks
                    BEGIN SELECT RAISE(ABORT,'favorite deleted bookmarks'); END;
                    """);
            long revision=0;int reads=0,saves=0,loads=0;
            async Task<LibrarySnapshot> Load(CancellationToken ct)
            {
                loads++;
                var rows=await index.ReadGalleryAsync(rid,null,ct);
                return new(PersonalLibrary.MaterializeIndexedClips(rows,ct,null,[root],[]),revision);
            }
            async Task<ClipDetails?> Read(string p,CancellationToken ct)
            {
                reads++;return (await index.ReadGalleryAsync(rid,p,ct)).SingleOrDefault()?.Details;
            }
            async Task<ClipAnnotationResult> Save(ClipAnnotationTarget target,ClipDetails draft,CancellationToken ct)
            {
                saves++;await index.SaveGalleryDetailsAsync(target,draft,ct);revision++;
                return new(target.Path,(await index.ReadGalleryAsync(rid,target.Path,ct)).Single().Details,null);
            }
            var service=new LibraryPageService(Load,()=>revision,c=>MediaSource.Capture(c.Path),new SessionMediaRegistry(),()=>[root]);
            var command=new WebLibraryAnnotations(service,Read,Save);
            var all=new LibraryPageQuery(0,100,"",true,false);
            var page=await service.PageAsync(all,revision,default);
            var original=page.Items.Single(c=>c.IndexId==baseline.Details.IndexId);
            Assert.Empty((await service.PageAsync(all with{Favorite=true},revision,default)).Items);
            int beforeLoads=loads;
            var changed=await command.ChangeFavoriteAsync(original.Id,null,default);
            Assert.True(changed.Changed);Assert.True(changed.Annotation.Favorite);
            Assert.Equal(1,reads);Assert.Equal(1,saves);Assert.Equal(beforeLoads,loads);
            var favorites=await service.PageAsync(all with{Favorite=true},revision,default);
            Assert.Equal(original.Id,Assert.Single(favorites.Items).Id);
            Assert.Equal(1,(await service.SummaryAsync(default)).Favorites);
            var noOp=await command.ChangeFavoriteAsync(original.Id,true,default);
            Assert.False(noOp.Changed);Assert.Equal(changed.Annotation.Revision,noOp.Annotation.Revision);Assert.Equal(1,saves);
            var cleared=await command.ChangeFavoriteAsync(original.Id,false,default);
            Assert.True(cleared.Changed);Assert.False(cleared.Annotation.Favorite);
            Assert.Empty((await service.PageAsync(all with{Favorite=true},revision,default)).Items);
            Assert.Equal(0,(await service.SummaryAsync(default)).Favorites);
            var after=(await new LibraryIndex(db).ReadGalleryAsync(rid,path)).Single();
            Assert.Equal(baseline.Details.IndexRevision+2,after.Details.IndexRevision);
            Assert.Equal(baseline.Details.IndexId,after.Details.IndexId);
            Assert.Equal(baseline.Details.Title,after.Details.Title);Assert.Equal(baseline.Details.Game,after.Details.Game);
            Assert.Equal(baseline.Details.TagDefinitions,after.Details.TagDefinitions);Assert.Equal(baseline.Details.Bookmarks,after.Details.Bookmarks);
            Assert.Equal(baseline.Identity,after.Identity);Assert.Equal(baseline.NewSeen,after.NewSeen);
            Assert.Equal("fixture",File.ReadAllText(path));Assert.Equal("other fixture",File.ReadAllText(other));
            using var verified=new LibraryDatabase(db).Open();
            Assert.Equal("ok",LibraryDatabase.Scalar(verified,null,"PRAGMA quick_check;"));
            Assert.Null(LibraryDatabase.Scalar(verified,null,"PRAGMA foreign_key_check;"));
        }
        finally{scratch.Delete(true);}
    }
}
