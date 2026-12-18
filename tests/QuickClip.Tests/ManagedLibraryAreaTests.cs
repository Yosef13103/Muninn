using System.Security.Cryptography;
using System.Text.Json;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.NativeUi;

namespace QuickClip.Tests;

// Generated disposable files only; every root is a unique temporary directory.
public sealed class ManagedLibraryAreaTests
{
    private static string Write(string path,string content="generated fixture")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path,content);
        return path;
    }
    private static async Task<(LibraryIndex Index,Guid Root)> IndexAsync(string scratch,string root,params string[] exclusions)
    {
        var index=new LibraryIndex(Path.Combine(scratch,"index.db"),null,_=>new ClipHeader(4,null));
        var id=await index.RegisterRootAsync(root,exclusions:exclusions,updateExclusions:true);
        await index.ReconcileAsync(id);
        return (index,id);
    }
    private static bool Allowed(string path)=>LibraryFiles.EligibleFile(path);

    [Fact]
    public async Task User_folder_named_Muninn_is_never_claimed_hidden_or_changed()
    {
        var scratch=Directory.CreateTempSubdirectory("mla-claim-");
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string mine=Write(Path.Combine(root,"Muninn","my clip.mp4"),"owner bytes");
            string empty=Directory.CreateDirectory(Path.Combine(root,"Muninn (app data)")).FullName;
            var area=ManagedLibraryArea.Ensure(root);
            Assert.Equal("Muninn (app data 2)",area.Name);
            Assert.True(File.Exists(Path.Combine(area.DirectoryPath,ManagedLibraryArea.MarkerName)));
            Assert.Equal("owner bytes",File.ReadAllText(mine));
            Assert.Single(Directory.EnumerateFileSystemEntries(Path.Combine(root,"Muninn")));
            Assert.Empty(Directory.EnumerateFileSystemEntries(empty));
            // A later free preferred name does not move ownership away from the existing area.
            Directory.Delete(empty);
            Assert.Equal(area,ManagedLibraryArea.Ensure(root));
            Assert.False(Directory.Exists(empty));
            Assert.DoesNotContain(Directory.EnumerateDirectories(root),d=>Path.GetFileName(d).StartsWith(ManagedLibraryArea.StagingPrefix));

            string hidden=Write(Path.Combine(area.DirectoryPath,"Thumbnails","never.mp4"));
            string interrupted=Write(Path.Combine(root,ManagedLibraryArea.StagingPrefix+"0123","never.mp4"));
            var (index,id)=await IndexAsync(scratch.FullName,root);
            Assert.Equal(mine,Assert.Single(await index.ReadGalleryAsync(id,null)).Path);
            Assert.Equal(mine,Assert.Single(ClipLibrary.Scan(root)).Path);
            Assert.True(NativeGalleryWatcher.Relevant(root,mine,[]));
            Assert.False(NativeGalleryWatcher.Relevant(root,hidden,[]));
            Assert.False(NativeGalleryWatcher.Relevant(root,area.DirectoryPath,[]));
            Assert.False(NativeGalleryWatcher.Relevant(root,interrupted,[]));
            Assert.False(PersonalLibrary.IsCachedPathEligible(hidden,[root],[]));
            await Assert.ThrowsAsync<ArgumentException>(()=>index.ReconcileAsync(id,new(RelativeDirectory:area.Name)));
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public void Managed_folder_cannot_become_a_source_or_destination()
    {
        var scratch=Directory.CreateTempSubdirectory("mla-source-");
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            var area=ManagedLibraryArea.Ensure(root);
            var deleted=area.PrepareDirectory(ManagedLibraryArea.DeletedFolder);
            var settings=new AppSettings{ClipsFolder=root,AdditionalClipSources=[],LibraryExclusions=[]};
            foreach(var path in new[]{area.DirectoryPath,deleted})
            {
                Assert.Throws<ArgumentException>(()=>LibraryFiles.RootPath(path));
                Assert.Throws<ArgumentException>(()=>SavedRecordingFolders.PlanAdd(settings,path));
                Assert.Throws<ArgumentException>(()=>SavedRecordingFolders.PlanChange(settings,path));
                Assert.Throws<ArgumentException>(()=>ExcludedFolders.FromFolder(settings,path));
                Assert.Empty(ClipLibrary.Scan(path));
            }
            Assert.Equal(["Deleted"],Directory.EnumerateDirectories(area.DirectoryPath).Select(Path.GetFileName));
            Assert.Throws<IOException>(()=>RecordingCollections.SaveDirectory(settings,null,area.Name));
            // The same name without the marker stays an ordinary folder.
            string plain=scratch.CreateSubdirectory("Muninn").FullName;
            Assert.Equal(plain,LibraryFiles.RootPath(plain));
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public async Task New_deletion_is_retained_in_its_own_roots_managed_folder_and_restores_after_restart()
    {
        var scratch=Directory.CreateTempSubdirectory("mla-trash-");
        try
        {
            string primary=scratch.CreateSubdirectory("primary").FullName,other=scratch.CreateSubdirectory("other").FullName;
            string path=Write(Path.Combine(other,"Game","Nested","clip.mp4"),"second source bytes");
            var settings=new AppSettings{ClipsFolder=primary,AdditionalClipSources=[other]};
            string? Root(string p)=>SavedRecordingFolders.RootFor(settings,p);
            var (index,id)=await IndexAsync(scratch.FullName,other);
            var row=Assert.Single(await index.ReadGalleryAsync(id,null));
            string journalDirectory=Path.Combine(scratch.FullName,"journal");
            var source=MediaSource.Capture(path);
            var receipt=await new NativeTrashJournal(journalDirectory,Root)
                .MoveAsync(Guid.NewGuid(),source,row.Details,Allowed,index.ValidateTrashAsync,default);
            Assert.Equal(NativeTrashJournal.ManagedVersion,receipt.Version);
            Assert.Equal(Path.Combine(other,"Muninn","Deleted",receipt.Id.ToString("N")+".bak"),receipt.Retained);
            Assert.Equal(source.Stamp.Identity,MediaSource.Capture(receipt.Retained).Stamp.Identity);
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(other,"Game","Nested")));
            Assert.Empty(Directory.EnumerateFileSystemEntries(primary));
            await index.ReconcileAsync(id);
            Assert.Empty(await index.ReadGalleryAsync(id,null));
            // The emptied game folder may be removed; restore recreates only what is missing.
            Directory.Delete(Path.Combine(other,"Game"),true);
            var restarted=new NativeTrashJournal(journalDirectory,Root);
            var entry=Assert.Single(restarted.Inventory(Allowed,default));
            Assert.True(entry.CanRestore);Assert.True(entry.CanPurge);Assert.True(entry.CanPlay);Assert.Equal("Game",row.Path.Split(Path.DirectorySeparatorChar)[^3]);
            await restarted.RestoreAsync(receipt.Id,Allowed,index.RebindTrashRestoreAsync,default);
            Assert.Equal("second source bytes",File.ReadAllText(path));
            Assert.Equal(row.Details.IndexId,Assert.Single(await index.ReadGalleryAsync(id,null)).Details.IndexId);
            Assert.Empty(restarted.Inventory(Allowed,default));
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public async Task Null_optional_metadata_does_not_block_inventory_or_restore_after_restart()
    {
        var scratch=Directory.CreateTempSubdirectory("mla-metadata-");
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string directory=Path.Combine(scratch.FullName,"journal");
            var journal=new NativeTrashJournal(directory,_=>root);
            async Task<NativeTrashJournal.Receipt> Trash(string title)
            {
                string path=Write(Path.Combine(root,title+".mp4"),title);
                var details=new ClipDetails(DateTimeOffset.UtcNow,"Fixture",title){IndexId=Guid.NewGuid(),Tags=["keep"]};
                return await journal.MoveAsync(Guid.NewGuid(),MediaSource.Capture(path),details,Allowed,(_,_,_,_)=>Task.CompletedTask,default);
            }
            var damaged=await Trash("damaged");
            var healthy=await Trash("healthy");
            string file=Path.Combine(directory,damaged.Id.ToString("N")+".json");
            string json=JsonSerializer.Serialize(damaged with{Details=damaged.Details with{Tags=null!,Bookmarks=null!}});
            File.WriteAllText(file,json);

            var restarted=new NativeTrashJournal(directory,_=>root);
            var entries=restarted.Inventory(Allowed,default);
            Assert.Equal(2,entries.Length);
            Assert.Equal(["keep"],entries.Single(e=>e.Id==healthy.Id).Tags);
            var entry=entries.Single(e=>e.Id==damaged.Id);
            Assert.Empty(entry.Tags);
            Assert.True(entry.CanRestore);
            Assert.Empty(restarted.RetainedSource(damaged.Id,Allowed).Receipt.Details.Bookmarks);
            Assert.Equal(json,File.ReadAllText(file));
            await restarted.RestoreAsync(damaged.Id,Allowed,(_,_,_,_,_)=>Task.CompletedTask,default);
            Assert.Equal("damaged",File.ReadAllText(damaged.Original));
            Assert.Equal("healthy",File.ReadAllText(healthy.Retained));
            Assert.Equal(healthy.Id,Assert.Single(restarted.Inventory(Allowed,default)).Id);
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public async Task Receipts_written_before_the_managed_folder_keep_their_sibling_files()
    {
        var scratch=Directory.CreateTempSubdirectory("mla-legacy-");
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string journalDirectory=scratch.CreateSubdirectory("journal").FullName;
            var index=new LibraryIndex(Path.Combine(scratch.FullName,"index.db"),null,_=>new ClipHeader(4,null));
            var id=await index.RegisterRootAsync(root);
            (Guid Id,string Original,string Retained) Legacy(string name)
            {
                string original=Write(Path.Combine(root,name+".mp4"),"legacy "+name);
                var receipt=Guid.NewGuid();
                var stamp=MediaSource.Capture(original).Stamp;
                // Exactly the original receipt members: no version or managed-area fields.
                File.WriteAllText(Path.Combine(journalDirectory,receipt.ToString("N")+".json"),JsonSerializer.Serialize(new
                {
                    Id=receipt,BatchId=Guid.NewGuid(),IndexId=Guid.NewGuid(),Original=original,Before=stamp,
                    Details=new ClipDetails(DateTimeOffset.UtcNow,"Fixture",name),TrashedAt=DateTimeOffset.UtcNow,ReplayId=(Guid?)null
                }));
                File.WriteAllBytes(Path.Combine(journalDirectory,receipt.ToString("N")+".trashed"),[1]);
                string retained=Path.Combine(root,".muninn-trash-"+receipt.ToString("N")+".bak");
                File.Move(original,retained);
                return (receipt,original,retained);
            }
            var restore=Legacy("restore");var purge=Legacy("purge");
            var journal=new NativeTrashJournal(journalDirectory,_=>root);
            Assert.Equal(2,journal.Inventory(Allowed,default).Count(x=>x.CanRestore&&x.CanPurge));
            // Reading the inventory moves nothing and creates no managed folder.
            Assert.True(File.Exists(restore.Retained));Assert.True(File.Exists(purge.Retained));
            Assert.Null(ManagedLibraryArea.Find(root));
            await journal.RestoreAsync(restore.Id,Allowed,(_,_,_,_,_)=>Task.CompletedTask,default);
            Assert.Equal("legacy restore",File.ReadAllText(restore.Original));
            journal.Purge(purge.Id,true,Allowed,default);
            Assert.False(File.Exists(purge.Retained));
            Assert.Empty(journal.Inventory(Allowed,default));
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public async Task Unavailable_managed_storage_moves_nothing_and_writes_no_receipt()
    {
        var scratch=Directory.CreateTempSubdirectory("mla-full-");
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            foreach(var name in ManagedLibraryArea.Names)Write(Path.Combine(root,name,"keep.txt"),name);
            string path=Write(Path.Combine(root,"clip.mp4"));
            string journalDirectory=Path.Combine(scratch.FullName,"journal");
            var details=new ClipDetails(DateTimeOffset.UtcNow,"Fixture","Original") with{IndexId=Guid.NewGuid()};
            Task Validate(Guid i,long r,MediaSource s,CancellationToken t)=>Task.CompletedTask;
            var source=MediaSource.Capture(path);
            var journal=new NativeTrashJournal(journalDirectory,_=>root);
            var full=await Assert.ThrowsAsync<ExportException>(()=>journal.MoveAsync(Guid.NewGuid(),source,details,Allowed,Validate,default));
            Assert.Contains("Nothing was moved",full.Message);
            // No configured library root: no sibling or profile fallback either.
            await Assert.ThrowsAsync<ExportException>(()=>new NativeTrashJournal(journalDirectory,_=>null)
                .MoveAsync(Guid.NewGuid(),source,details,Allowed,Validate,default));
            Assert.Equal(source,MediaSource.Capture(path));
            Assert.False(Directory.Exists(journalDirectory));
            Assert.Empty(Directory.EnumerateFiles(root,"*.bak",SearchOption.AllDirectories));
            foreach(var name in ManagedLibraryArea.Names)
                Assert.Equal(["keep.txt"],Directory.EnumerateFileSystemEntries(Path.Combine(root,name)).Select(Path.GetFileName));
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public async Task Playback_lease_ownership_loss_and_unknown_versions_block_destructive_work()
    {
        var scratch=Directory.CreateTempSubdirectory("mla-lease-");
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string path=Write(Path.Combine(root,"clip.mp4"),"leased bytes");
            string journalDirectory=Path.Combine(scratch.FullName,"journal");
            var journal=new NativeTrashJournal(journalDirectory,_=>root);
            var details=new ClipDetails(DateTimeOffset.UtcNow,"Fixture","Original") with{IndexId=Guid.NewGuid()};
            var receipt=await journal.MoveAsync(Guid.NewGuid(),MediaSource.Capture(path),details,Allowed,(_,_,_,_)=>Task.CompletedTask,default);
            var (retained,_)=journal.RetainedSource(receipt.Id,Allowed);
            Assert.Throws<ExportException>(()=>journal.RetainedSource(receipt.Id,_=>false));
            using(var lease=MediaOwnership.Current.TryAcquirePlayback(retained,receipt.Id))
            {
                Assert.NotNull(lease);
                await Assert.ThrowsAsync<ExportException>(()=>journal.RestoreAsync(receipt.Id,Allowed,(_,_,_,_,_)=>Task.CompletedTask,default));
                Assert.Throws<ExportException>(()=>journal.Purge(receipt.Id,true,Allowed,default));
                Assert.Equal("leased bytes",File.ReadAllText(receipt.Retained));
            }
            string marker=Path.Combine(root,"Muninn",ManagedLibraryArea.MarkerName),original=File.ReadAllText(marker);
            File.WriteAllText(marker,original.Replace(receipt.AreaId!.Value.ToString(),Guid.NewGuid().ToString()));
            var entry=Assert.Single(journal.Inventory(Allowed,default));
            Assert.False(entry.CanPurge);Assert.Contains("ownership",entry.PurgeBlockReason!);
            Assert.True(entry.CanRestore);
            Assert.Throws<ExportException>(()=>journal.Purge(receipt.Id,true,Allowed,default));
            // An unreadable marker still hides the folder but grants no writes.
            File.WriteAllText(marker,"not json");
            Assert.True(ManagedLibraryArea.Contains(receipt.Retained));
            Assert.Null(ManagedLibraryArea.Open(root,"Muninn"));
            File.WriteAllText(marker,original);
            string file=Path.Combine(journalDirectory,receipt.Id.ToString("N")+".json"),json=File.ReadAllText(file);
            File.WriteAllText(file,json.Replace("\"Version\":2","\"Version\":3"));
            Assert.NotEqual(json,File.ReadAllText(file));
            Assert.Empty(journal.Inventory(Allowed,default));
            Assert.Throws<ExportException>(()=>journal.Purge(receipt.Id,true,Allowed,default));
            // A receipt cannot point managed storage at an arbitrary folder name.
            File.WriteAllText(file,json.Replace("\"AreaName\":\"Muninn\"","\"AreaName\":\"Game\""));
            Assert.Empty(journal.Inventory(Allowed,default));
            File.WriteAllText(file,json);
            journal.Purge(receipt.Id,true,Allowed,default);
            Assert.False(File.Exists(receipt.Retained));
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public void Retention_card_has_a_real_seven_day_threshold_and_preserves_elapsed_items()
    {
        var now=new DateTimeOffset(2026,12,5,0,0,0,TimeSpan.Zero);
        var normal=NativeTrashWorkspace.PresentRetention(now.AddDays(30),now);
        Assert.Equal("30 days left",normal.Label);Assert.False(normal.Urgent);
        Assert.False(NativeTrashWorkspace.PresentRetention(now.AddDays(7).AddSeconds(1),now).Urgent);
        var urgent=NativeTrashWorkspace.PresentRetention(now.AddDays(7),now);
        Assert.Equal("7 days left",urgent.Label);Assert.True(urgent.Urgent);
        Assert.Equal("1 day left",NativeTrashWorkspace.PresentRetention(now.AddSeconds(1),now).Label);
        var elapsed=NativeTrashWorkspace.PresentRetention(now,now);
        Assert.Equal("Retention elapsed",elapsed.Label);Assert.True(elapsed.Urgent);
        Assert.Contains("Still retained",elapsed.Detail);
        Assert.Equal("No deadline",NativeTrashWorkspace.PresentRetention(null,now).Label);
    }

    [Fact]
    public void Retention_countdown_never_reports_zero_before_the_deadline()
    {
        var now=DateTimeOffset.UtcNow;
        Assert.Equal("1 day",NativeTrashWorkspace.DaysLeft(now.AddMinutes(1),now));
        Assert.Equal("1 day",NativeTrashWorkspace.DaysLeft(now.AddDays(1),now));
        Assert.Equal("7 days",NativeTrashWorkspace.DaysLeft(now.AddDays(6.1),now));
    }
}

[Collection("Exclusive routing settings file")]
public sealed class ManagedLibrarySettingsTests
{
    [Fact]
    public void Excluded_folders_are_canonical_persisted_and_apply_to_every_source()
    {
        var scratch=Directory.CreateTempSubdirectory("mla-excl-");
        try
        {
            string primary=scratch.CreateSubdirectory("primary").FullName,other=scratch.CreateSubdirectory("other").FullName;
            Directory.CreateDirectory(Path.Combine(primary,"Terraria","Old"));
            Directory.CreateDirectory(Path.Combine(other,"terraria","old"));
            var settings=new AppSettings{ClipsFolder=primary,AdditionalClipSources=[other]};
            string entry=ExcludedFolders.FromFolder(settings,Path.Combine(primary,"Terraria","Old")+"\\");
            Assert.Equal(@"Terraria\Old",entry);
            settings.LibraryExclusions=ExcludedFolders.Add([],entry);
            Assert.Same(settings.LibraryExclusions,ExcludedFolders.Add(settings.LibraryExclusions,"terraria/old/"));
            Assert.Equal(2,ExcludedFolders.Hidden(settings,entry).Length);
            var parsed=AppSettings.Parse(settings.ToJson());
            Assert.Equal([entry],parsed.LibraryExclusions);
            foreach(var invalid in new[]{"",@"C:\Clips",@"..\outside",@"a\..\b",@"\rooted",@"a\.\b"})
                Assert.Throws<ArgumentException>(()=>ExcludedFolders.Normalize(invalid));
            Assert.Throws<ArgumentException>(()=>ExcludedFolders.FromFolder(settings,primary));
            Assert.Throws<ArgumentException>(()=>ExcludedFolders.FromFolder(settings,scratch.FullName));
            Assert.Throws<ArgumentException>(()=>ExcludedFolders.Add(
                Enumerable.Range(0,ExcludedFolders.Maximum).Select(i=>"f"+i).ToArray(),"one-more"));
            Assert.Empty(ExcludedFolders.Remove(settings.LibraryExclusions,entry));
            // Separators written by the original text box still exclude cached rows.
            Assert.True(LibraryFiles.IsExcluded(primary,Path.Combine(primary,"Terraria","Old","a.mp4"),["Terraria/Old/"]));
            Assert.False(LibraryFiles.IsExcluded(primary,Path.Combine(primary,"Terraria","Older","a.mp4"),["Terraria/Old/"]));
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public async Task Changed_exclusions_reindex_nested_sources_and_survive_a_new_session()
    {
        var scratch=Directory.CreateTempSubdirectory("mla-policy-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        try
        {
            Assert.True(AppSettings.SaveDisabled);
            string root=scratch.CreateSubdirectory("clips").FullName;
            foreach(var relative in new[]{@"keep.mp4",@"Game\game.mp4",@"Game\Old\old.mp4",@"Game\Old\Deeper\deep.mp4"})
            {
                var path=Path.Combine(root,relative);Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1","-c:v","libx264","-threads","1",path]);
            }
            settings.ClipsFolder=root;settings.AdditionalClipSources=[];settings.EnableLibraryIndex=true;
            settings.LibraryExclusions=[@"Game\Old"];
            using var session=new NativeLibrarySession();
            async Task<string[]> Titles(NativeLibrarySession s)=>(await s.PageAsync(0,"",true,false,"all","",default))
                .Items.Select(x=>x.Title).Order().ToArray();
            Assert.Equal(["game","keep"],await Titles(session));
            // Removing the entry needs no manual refresh: the policy change rescans.
            settings.LibraryExclusions=[];session.Library.Invalidate();
            Assert.Equal(["deep","game","keep","old"],await Titles(session));
            settings.LibraryExclusions=["Game"];session.Library.Invalidate();
            Assert.Equal(["keep"],await Titles(session));
            using var restarted=new NativeLibrarySession();
            Assert.Equal(["keep"],await Titles(restarted));
            Assert.Equal(4,Directory.EnumerateFiles(root,"*.mp4",SearchOption.AllDirectories).Count());
        }
        finally
        {
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    }

    [Fact]
    public async Task Session_deletes_previews_and_counts_managed_files_once()
    {
        var scratch=Directory.CreateTempSubdirectory("mla-session-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex,settings.TrashRetentionDays);
        try
        {
            Assert.True(AppSettings.SaveDisabled);
            string root=scratch.CreateSubdirectory("clips").FullName;
            string kept=Path.Combine(root,"kept.mp4"),gone=Path.Combine(root,"gone.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1","-c:v","libx264","-threads","1",gone]);
            File.Copy(gone,kept);
            long bytes=new FileInfo(gone).Length;var hash=SHA256.HashData(File.ReadAllBytes(gone));
            settings.ClipsFolder=root;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];
            settings.EnableLibraryIndex=true;settings.TrashRetentionDays=7;
            using var session=new NativeLibrarySession();
            var page=await session.PageAsync(0,"",true,false,"all","",default);
            var live=page.Items.Single(x=>x.Title=="kept");
            Assert.NotNull(await session.ThumbnailAsync(live.Id,240,default));
            var thumbnails=Path.Combine(root,"Muninn","Thumbnails");
            Assert.Single(Directory.EnumerateFiles(thumbnails,"*.jpg"));
            Assert.Equal(thumbnails,Path.GetDirectoryName(ThumbnailCache.PathFor(new FileInfo(kept))));
            var moved=await session.MoveToTrashAsync([page.Items.Single(x=>x.Title=="gone").Id],default);
            Assert.Equal(1,moved.Completed);Assert.Empty(moved.Errors);
            var entry=Assert.Single(await session.TrashInventoryAsync(default));
            Assert.True(entry.CanPlay);
            Assert.NotNull(await session.TrashThumbnailAsync(entry.Id,default));
            using(var stop=new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            {
                int frames=0;bool leased=false;
                var retained=MediaSource.Capture(Assert.Single(Directory.EnumerateFiles(Path.Combine(root,"Muninn","Deleted"))));
                // The silent generated clip renders a frame; playback holds the lease until cancelled.
                await session.PlayTrashAsync(entry.Id,_=>
                {
                    frames++;
                    using var mutation=MediaOwnership.Current.TryReserveVisibility([retained]);
                    leased=mutation==null;stop.Cancel();
                },stop.Token);
                Assert.Equal(1,frames);Assert.True(leased);
                using var released=MediaOwnership.Current.TryReserveVisibility([retained]);
                Assert.NotNull(released);
            }
            var usage=await session.StorageUsageAsync(default);
            Assert.Equal(1,usage.IndexedFiles);Assert.Equal(new FileInfo(kept).Length,usage.IndexedBytes);
            Assert.Equal(bytes,usage.TrashRetainedBytes);Assert.Equal(usage.IndexedBytes,usage.UniqueBytes);
            await session.RefreshFromDiskAsync(default);
            Assert.Equal("kept",Assert.Single((await session.PageAsync(0,"",true,false,"all","",default)).Items).Title);
            var restored=await session.RestoreTrashAsync([entry.Id],default);
            Assert.Equal(1,restored.Completed);Assert.Empty(restored.Errors);
            Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(gone)));
        }
        finally
        {
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex,settings.TrashRetentionDays)=old;
            scratch.Delete(true);
        }
    }
}
