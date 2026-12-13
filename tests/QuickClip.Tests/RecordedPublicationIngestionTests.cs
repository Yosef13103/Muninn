using System.Security.Cryptography;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("Exclusive routing settings file")]
public sealed class RecordedPublicationIngestionTests
{
    [Fact]
    public async Task Reopening_index_recovers_late_recording_metadata_without_callback()
    {
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("recorded-ingest-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string late=Path.Combine(root,"a.mp4"),fresh=Path.Combine(root,"b.mp4"),foreign=Path.Combine(root,"c.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","2","-c:v","libx264","-threads","1",late]);
            File.Copy(late,fresh);File.Copy(late,foreign);
            var originals=new[]{late,fresh,foreign}.Select(MediaSource.Capture).ToArray();
            var hashes=originals.Select(x=>SHA256.HashData(File.ReadAllBytes(x.Path))).ToArray();
            settings.ClipsFolder=root;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            const string first="steam:987652901",second="steam:987652902";
            var sessionId=Guid.NewGuid();
            var capture=DateTimeOffset.Now.AddHours(-2);
            var index=LibraryIndex.ForCurrentProfile();
            var group=await index.CreateCollectionAsync(new(Guid.NewGuid(),"Variant "+Guid.NewGuid().ToString("N")[..8],first,null,null));
            ClipDetails Details(string game,string title)=>new(capture,"Identical game label",title)
            {
                GameId=game,RecordingSessionId=sessionId,RecordedCollectionId=group.Id,
                RecordedDurationSeconds=7,Tags=["Recorded"],Bookmarks=[new(.5,"Live"){SessionId=sessionId},new(4,"Outside actual header")]
            };
            // Only one clip exists without its save sidecar when the first
            // Gallery snapshot is loaded. The other two are ordinary initial imports.
            ClipDetailsStore.Write(fresh,Details(first,"Fresh title"));
            ClipDetailsStore.Write(foreign,Details(second,"Foreign title"));
            using var session=new NativeLibrarySession();
            var before=await session.PageAsync(0,"",true,false,"all","",default);
            Assert.Equal(3,before.Total);
            var initial=Assert.Single(await index.ReadGalleryAsync(null,late));
            Assert.Null(initial.Details.GameId);Assert.Null(initial.Details.RecordingSessionId);
            Assert.Null(initial.Details.Title);
            Assert.InRange(initial.Duration!.Value,1.9,2.1);
            ClipDetailsStore.Write(late,Details(first,"Late title"));
            // A directory scan by itself must not be mistaken for late repair.
            var rootId=await index.RegisterRootAsync(root);
            var reopened=LibraryIndex.ForCurrentProfile();
            await reopened.ReconcileAsync(rootId);
            var recovered=Assert.Single(await reopened.ReadGalleryAsync(rootId,late));
            Assert.Equal(first,recovered.Details.GameId);
            Assert.Equal(initial.Details.IndexId,recovered.Details.IndexId);
            Assert.Equal(sessionId,recovered.Details.RecordingSessionId);
            Assert.Equal("Late title",recovered.Details.Title);
            Assert.Equal(capture,recovered.Details.CapturedAt);
            Assert.Equal(group.Id,recovered.Details.Collection?.Id);
            var revision=recovered.Details.IndexRevision;
            await reopened.ReconcileAsync(rootId);
            Assert.Equal(revision,Assert.Single(await reopened.ReadGalleryAsync(rootId,late)).Details.IndexRevision);
            Assert.Equal(hashes[0], SHA256.HashData(File.ReadAllBytes(late)));
        }
        finally
        {
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    }

    [Fact]
    public async Task Late_sidecar_matches_initial_import_and_exact_game_identity_after_reopen()
    {
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("recorded-ingest-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string late=Path.Combine(root,"a.mp4"),fresh=Path.Combine(root,"b.mp4"),foreign=Path.Combine(root,"c.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","2","-c:v","libx264","-threads","1",late]);
            File.Copy(late,fresh);File.Copy(late,foreign);
            var originals=new[]{late,fresh,foreign}.Select(MediaSource.Capture).ToArray();
            var hashes=originals.Select(x=>SHA256.HashData(File.ReadAllBytes(x.Path))).ToArray();
            settings.ClipsFolder=root;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            const string first="steam:987652901",second="steam:987652902";
            var sessionId=Guid.NewGuid();
            var capture=DateTimeOffset.Now.AddHours(-2);
            var index=LibraryIndex.ForCurrentProfile();
            var group=await index.CreateCollectionAsync(new(Guid.NewGuid(),"Variant "+Guid.NewGuid().ToString("N")[..8],first,null,null));
            ClipDetails Details(string game,string title)=>new(capture,"Identical game label",title)
            {
                GameId=game,RecordingSessionId=sessionId,RecordedCollectionId=group.Id,
                RecordedDurationSeconds=7,Tags=["Recorded"],Bookmarks=[new(.5,"Live"){SessionId=sessionId},new(4,"Outside actual header")]
            };
            // Only one clip exists without its save sidecar when the first
            // Gallery snapshot is loaded. The other two are ordinary initial imports.
            ClipDetailsStore.Write(fresh,Details(first,"Fresh title"));
            ClipDetailsStore.Write(foreign,Details(second,"Foreign title"));
            using var session=new NativeLibrarySession();
            var before=await session.PageAsync(0,"",true,false,"all","",default);
            Assert.Equal(3,before.Total);
            var initial=Assert.Single(await index.ReadGalleryAsync(null,late));
            Assert.Null(initial.Details.GameId);Assert.Null(initial.Details.RecordingSessionId);
            Assert.Null(initial.Details.Title);
            Assert.InRange(initial.Duration!.Value,1.9,2.1);
            var firstRevision=PersonalLibrary.Current.OrganizationRevision;
            ClipDetailsStore.Write(late,Details(first,"Late title"));
            // Explicit save-callback control: no scan has seen the sidecar yet.
            var rootId=await index.RegisterRootAsync(root);
            await PersonalLibrary.Current.RepairRecordedCollectionAsync(late,default);
            Assert.True(PersonalLibrary.Current.OrganizationRevision>firstRevision);
            // Existing cached page must refresh from the organization revision.
            var a=await session.PageAsync(0,"",true,false,"game-id",first,default);
            Assert.Equal(2,a.Total);Assert.Equal(new[]{"Fresh title","Late title"},a.Items.Select(x=>x.Title).Order());
            Assert.All(a.Items,x=>Assert.Equal("Identical game label",x.Game));
            var b=await session.PageAsync(0,"",true,false,"game-id",second,default);
            Assert.Equal("Foreign title",Assert.Single(b.Items).Title);
            Assert.Equal(2,(await session.PageAsync(0,"",true,false,"folder",group.Id.ToString("D"),default)).Total);
            var reopened=LibraryIndex.ForCurrentProfile();
            var rows=await reopened.ReadGalleryAsync(rootId,null);
            var repaired=rows.Single(x=>x.Path==late);
            var normal=rows.Single(x=>x.Path==fresh);
            var other=rows.Single(x=>x.Path==foreign);
            Assert.Equal(initial.Details.IndexId,repaired.Details.IndexId);
            Assert.Equal(initial.Details.IndexRevision+1,repaired.Details.IndexRevision);
            Assert.Equal(normal.Details.Game,repaired.Details.Game);
            Assert.Equal("Late title",repaired.Details.Title);
            Assert.Equal(first,repaired.Details.GameId);Assert.Equal(second,other.Details.GameId);
            Assert.Equal(group.Id,repaired.Details.Collection?.Id);Assert.Equal(group.Id,normal.Details.Collection?.Id);Assert.Null(other.Details.Collection);
            Assert.Equal(sessionId,repaired.Details.RecordingSessionId);
            Assert.Equal(capture,repaired.Details.CapturedAt);
            Assert.Equal(normal.Duration,repaired.Duration);Assert.InRange(repaired.Duration!.Value,1.9,2.1);
            Assert.Equal(normal.Details.Tags,repaired.Details.Tags);
            Assert.Equal("Live",Assert.Single(repaired.Details.Bookmarks).Label);
            Assert.Equal(sessionId,Assert.Single(repaired.Details.Bookmarks).SessionId);
            // A later same-occupant observation must retain the imported labels.
            await reopened.ReconcileAsync(rootId);
            var stable=Assert.Single(await reopened.ReadGalleryAsync(rootId,late));
            Assert.Equal("Late title",stable.Details.Title);Assert.Equal("Identical game label",stable.Details.Game);
            Assert.Equal(repaired.Details.IndexRevision,stable.Details.IndexRevision);
            Assert.False(await reopened.RepairRecordedCollectionAsync(late));
            for(int i=0;i<originals.Length;i++)
            {
                Assert.Equal(originals[i],MediaSource.Capture(originals[i].Path));
                Assert.Equal(hashes[i],SHA256.HashData(File.ReadAllBytes(originals[i].Path)));
            }
            using var db=new LibraryDatabase(Path.Combine(AppProfile.LocalDirectory,"library","clips.sqlite3")).Open();
            Assert.Equal("ok",LibraryDatabase.Scalar(db,null,"PRAGMA quick_check;"));
            Assert.Null(LibraryDatabase.Scalar(db,null,"PRAGMA foreign_key_check;"));
        }
        finally
        {
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    }

    [Fact]
    public async Task Ordinary_reconcile_retries_and_preserves_edited_excluded_and_replaced_rows()
    {
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("recorded-ingest-reconcile-");
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string blocked=Directory.CreateDirectory(Path.Combine(root,"blocked")).FullName;
            string excluded=Path.Combine(blocked,"excluded.mp4"),edited=Path.Combine(root,"edited.mp4"),
                replaced=Path.Combine(root,"replaced.mp4"),locked=Path.Combine(root,"locked.mp4");
            foreach(string path in new[]{excluded,edited,replaced,locked})File.WriteAllBytes(path,[1,2,3]);
            var index=LibraryIndex.ForCurrentProfile();
            var rootId=await index.RegisterRootAsync(root);
            await index.ReconcileAsync(rootId);
            var before=Assert.Single(await index.ReadGalleryAsync(rootId,edited));
            await index.SaveGalleryDetailsAsync(new(before.Path,before.Stamp,before.Details),
                before.Details with{Title="Owner edit",IsFavorite=true,Tags=["Owner tag"]},default);
            var owned=Assert.Single(await index.ReadGalleryAsync(rootId,edited));
            var details=new ClipDetails(DateTimeOffset.Now,"Recorded label")
            {GameId="steam:987652904",RecordingSessionId=Guid.NewGuid()};
            foreach(string path in new[]{excluded,edited,replaced,locked})ClipDetailsStore.Write(path,details);
            File.Move(replaced,Path.Combine(scratch.FullName,"original.bak"));
            File.WriteAllBytes(replaced,[4,5,6,7]);
            await index.RegisterRootAsync(root,exclusions:["blocked"],updateExclusions:true);
            string sidecar=LegacyLibraryMetadata.FilePath(Path.Combine(AppProfile.LocalDirectory,"clip-details"),locked);
            using(new FileStream(sidecar,FileMode.Open,FileAccess.Read,FileShare.None))
                Assert.Equal(0,(await index.ReconcileAsync(rootId)).RecordedRepairs);
            Assert.Equal(1,(await index.ReconcileAsync(rootId)).RecordedRepairs);
            Assert.Equal(0,(await index.ReconcileAsync(rootId)).RecordedRepairs);
            Assert.Equal("steam:987652904",Assert.Single(await index.ReadGalleryAsync(rootId,locked)).Details.GameId);
            var preserved=Assert.Single(await index.ReadGalleryAsync(rootId,edited));
            Assert.Equal("Owner edit",preserved.Details.Title);Assert.True(preserved.Details.IsFavorite);
            Assert.Equal(new[]{"Owner tag"},preserved.Details.Tags);Assert.Null(preserved.Details.GameId);
            Assert.Equal(owned.Details.IndexRevision,preserved.Details.IndexRevision);
            var others=await index.ReadGalleryAsync(rootId,replaced);
            Assert.NotEmpty(others);Assert.All(others,x=>Assert.Null(x.Details.GameId));
            Assert.Equal(new byte[]{4,5,6,7},File.ReadAllBytes(replaced));
            // Control: the excluded clip was repairable all along.
            await index.RegisterRootAsync(root,exclusions:[],updateExclusions:true);
            Assert.Equal(1,(await index.ReconcileAsync(rootId)).RecordedRepairs);
            Assert.Equal("steam:987652904",Assert.Single(await index.ReadGalleryAsync(rootId,excluded)).Details.GameId);
        }
        finally { scratch.Delete(true); }
    }

    [Fact]
    public async Task Queued_repair_rechecks_exclusions_and_preserves_edited_replaced_and_unknown_rows()
    {
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("recorded-ingest-guards-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string blocked=Directory.CreateDirectory(Path.Combine(root,"blocked")).FullName;
            string excluded=Path.Combine(blocked,"excluded.mp4"),edited=Path.Combine(root,"edited.mp4"),
                replaced=Path.Combine(root,"replaced.mp4"),unknown=Path.Combine(root,"unknown.mp4");
            foreach(string path in new[]{excluded,edited,replaced,unknown})File.WriteAllBytes(path,[1,2,3]);
            settings.ClipsFolder=root;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            var index=LibraryIndex.ForCurrentProfile();
            var rootId=await index.RegisterRootAsync(root);
            await index.ReconcileAsync(rootId);
            var original=await index.ReadGalleryAsync(rootId,null);
            var session=Guid.NewGuid();
            ClipDetails Details(string? game)=>new(DateTimeOffset.Now,"Recorded label")
            {GameId=game,RecordingSessionId=session,RecordedDurationSeconds=3};
            foreach(string path in new[]{excluded,edited,replaced})
                ClipDetailsStore.Write(path,Details("steam:987652903"));
            ClipDetailsStore.Write(unknown,Details(null));
            var before=original.Single(x=>x.Path==edited);
            await index.SaveGalleryDetailsAsync(new(before.Path,before.Stamp,before.Details),
                before.Details with{Title="Owner edit",IsFavorite=true,Tags=["Owner tag"]},default);
            // Hold the real scan gate, then change the policy before release.
            // No sleeps and no changes to persisted owner settings.
            var gate=(SemaphoreSlim)typeof(PersonalLibrary).GetField("_scanGate",
                System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(PersonalLibrary.Current)!;
            await gate.WaitAsync();
            Task pending;
            try
            {
                pending=PersonalLibrary.Current.RepairRecordedCollectionAsync(excluded,default);
                Assert.False(pending.IsCompleted);
                settings.LibraryExclusions=["blocked"];
            }
            finally{gate.Release();}
            await pending.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Null(Assert.Single(await index.ReadGalleryAsync(rootId,excluded)).Details.GameId);
            Assert.False(await index.RepairRecordedCollectionAsync(excluded,default,_=>false));
            settings.LibraryExclusions=[];
            await PersonalLibrary.Current.RepairRecordedCollectionAsync(excluded,default);
            Assert.Equal("steam:987652903",Assert.Single(await index.ReadGalleryAsync(rootId,excluded)).Details.GameId);
            Assert.False(await index.RepairRecordedCollectionAsync(edited));
            var preserved=Assert.Single(await index.ReadGalleryAsync(rootId,edited));
            Assert.Equal("Owner edit",preserved.Details.Title);Assert.True(preserved.Details.IsFavorite);
            Assert.Equal(new[]{"Owner tag"},preserved.Details.Tags);Assert.Null(preserved.Details.GameId);
            File.Move(replaced,Path.Combine(scratch.FullName,"original.bak"));
            File.WriteAllBytes(replaced,[4,5,6,7]);
            Assert.False(await index.RepairRecordedCollectionAsync(replaced));
            Assert.Equal(new byte[]{4,5,6,7},File.ReadAllBytes(replaced));
            Assert.Equal(new byte[]{1,2,3},File.ReadAllBytes(Path.Combine(scratch.FullName,"original.bak")));
            Assert.True(await index.RepairRecordedCollectionAsync(unknown));
            var fallback=Assert.Single(await index.ReadGalleryAsync(rootId,unknown));
            Assert.Null(fallback.Details.GameId);Assert.Equal("Recorded label",fallback.Details.Game);
            Assert.Null(fallback.Details.Title);Assert.Equal(session,fallback.Details.RecordingSessionId);
            Assert.Equal(3,fallback.Duration);
            Assert.Equal(original.Single(x=>x.Path==unknown).Details.IndexId,fallback.Details.IndexId);
        }
        finally
        {
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    }
}
