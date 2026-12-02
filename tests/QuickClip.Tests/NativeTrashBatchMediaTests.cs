using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;
using System.Security.Cryptography;

namespace QuickClip.Tests;

public sealed class NativeTrashBatchMediaTests
{
    [Fact]
    public async Task Restore_and_purge_batches_keep_completed_entries_and_protect_shared_manifests()
    {
        var scratch=Directory.CreateTempSubdirectory("mtb-");
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string a=Path.Combine(root,"a.mp4"),b=Path.Combine(root,"b.mp4"),c=Path.Combine(root,"c.mp4"),d=Path.Combine(root,"d.mp4");
            foreach(string path in new[]{a,b,c,d})File.WriteAllText(path,"fixture "+Path.GetFileName(path));
            string pool=Directory.CreateDirectory(SharedReplayManifest.Pool(root)).FullName;
            string backing=Path.Combine(pool,"backing.mkv");File.WriteAllBytes(backing,new byte[512]);
            var source=MediaSource.Capture(backing);var hash=SHA256.HashData(File.ReadAllBytes(backing));
            var slice=new SharedReplayManifest.Slice(Guid.NewGuid(),Path.GetRelativePath(root,backing).Replace('\\','/'),
                source.Stamp.Identity!,source.Stamp.Created,source.Stamp.Modified,source.Stamp.Bytes,0,2_000_000,0,2_000_000,1920,1080);
            var manifest=new SharedReplayManifest(1,Guid.NewGuid(),Guid.NewGuid(),1,DateTimeOffset.UtcNow,"Fixture",0,2_000_000,[slice]);
            string one=manifest.Publish(root,"shared-one"),two=(manifest with{Id=Guid.NewGuid()}).Publish(root,"shared-two");
            var index=new LibraryIndex(Path.Combine(scratch.FullName,"index.db"),null,_=>new ClipHeader(2,null));
            var rid=await index.RegisterRootAsync(root);await index.ReconcileAsync(rid);
            var rows=await index.ReadGalleryAsync(rid,null);
            var journal=new NativeTrashJournal(Path.Combine(scratch.FullName,"journal"),_=>root);
            bool Allowed(string path)=>LibraryFiles.EligibleFile(path)&&Path.GetDirectoryName(path)==root;
            var receipts=new Dictionary<string,NativeTrashJournal.Receipt>();
            var batch=Guid.NewGuid();
            foreach(string path in new[]{a,b,c,d,one})
            {
                var row=rows.Single(r=>r.Path==path);
                receipts[path]=await journal.MoveAsync(batch,MediaSource.Capture(path),row.Details,Allowed,index.ValidateTrashAsync,default);
            }
            Assert.Equal(5,journal.Inventory(Allowed,default).Length);
            Assert.All(journal.Inventory(Allowed,default,7,DateTimeOffset.UtcNow.AddDays(8)),x=>Assert.True(x.ExpiryDue));
            Assert.All(journal.Inventory(Allowed,default,0),x=>Assert.Null(x.ExpiresAt));
            await index.ReconcileAsync(rid);
            Assert.Single(await index.ReadGalleryAsync(rid,null));
            File.WriteAllText(b,"foreign occupant");
            using var cancel=new CancellationTokenSource();
            var restored=await journal.RestoreBatchAsync([receipts[b].Id,receipts[a].Id,receipts[c].Id],Allowed,
                async(id,path,before,after,token)=>{
                    await index.RebindTrashRestoreAsync(id,path,before,after,token);
                    cancel.Cancel();
                },cancel.Token);
            Assert.Equal(1,restored.Completed);Assert.Single(restored.Errors);Assert.True(restored.Cancelled);
            Assert.Equal("fixture a.mp4",File.ReadAllText(a));
            Assert.Equal("foreign occupant",File.ReadAllText(b));
            Assert.True(File.Exists(receipts[c].Retained));Assert.False(File.Exists(c));
            Assert.Equal(rows.Single(r=>r.Path==a).Details.IndexId,Assert.Single(await index.ReadGalleryAsync(rid,a)).Details.IndexId);
            // Denied confirmation performs no deletion; partial success never deletes
            // the shared manifest or its backing file. No auto-purge on expiry/disable.
            await Assert.ThrowsAsync<ExportException>(()=>journal.PurgeBatchAsync([receipts[d].Id],false,Allowed,default));
            Assert.True(File.Exists(receipts[d].Retained));
            var purged=await journal.PurgeBatchAsync([receipts[one].Id,receipts[d].Id],true,Allowed,default);
            Assert.Equal(1,purged.Completed);Assert.Single(purged.Errors);Assert.False(purged.Cancelled);
            Assert.False(File.Exists(receipts[d].Retained));
            Assert.True(File.Exists(receipts[one].Retained));
            Assert.Equal(source,MediaSource.Capture(backing));
            Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(backing)));
            Assert.True(File.Exists(two));
            var rest=await new NativeTrashJournal(Path.Combine(scratch.FullName,"journal"),_=>root).RestoreBatchAsync(
                [receipts[c].Id,receipts[one].Id],Allowed,index.RebindTrashRestoreAsync,default);
            Assert.Equal(2,rest.Completed);Assert.Empty(rest.Errors);
            Assert.True(File.Exists(one));Assert.True(File.Exists(c));
            Assert.Equal(source,MediaSource.Capture(backing));
            Assert.Equal(receipts[one].IndexId,Assert.Single(await index.ReadGalleryAsync(rid,one)).Details.IndexId);
            var remaining=Assert.Single(journal.Inventory(Allowed,default));
            Assert.Equal(receipts[b].Id,remaining.Id);Assert.False(remaining.CanRestore);
            using var connection=new LibraryDatabase(Path.Combine(scratch.FullName,"index.db")).Open();
            Assert.Equal("ok",LibraryDatabase.Scalar(connection,null,"PRAGMA quick_check;"));
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public async Task Expired_clip_restore_recovers_identity_after_indexed_collision_is_removed()
    {
        var scratch=Directory.CreateTempSubdirectory("tr-collision-");
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string path=Path.Combine(root,"clip.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1","-c:v","libx264","-threads","1",path]);
            var original=MediaSource.Capture(path);
            var hash=SHA256.HashData(File.ReadAllBytes(path));
            string db=Path.Combine(scratch.FullName,"index.db"),directory=Path.Combine(scratch.FullName,"journal");
            var index=new LibraryIndex(db,null,_=>new ClipHeader(1,null));
            var rootId=await index.RegisterRootAsync(root);await index.ReconcileAsync(rootId);
            var row=Assert.Single(await index.ReadGalleryAsync(rootId,null));
            await index.SaveGalleryDetailsAsync(new(row.Path,row.Stamp,row.Details),row.Details with{Title="Original",IsFavorite=true,Tags=["Review"]},default);
            row=Assert.Single(await index.ReadGalleryAsync(rootId,null));
            bool Allowed(string p)=>p==path;
            var journal=new NativeTrashJournal(directory,_=>root);
            var receipt=await journal.MoveAsync(Guid.NewGuid(),original,row.Details,Allowed,index.ValidateTrashAsync,default);
            var restarted=new NativeTrashJournal(directory,_=>root);
            foreach(int days in Enumerable.Range(7,24))
            {
                var deadline=receipt.TrashedAt.AddDays(days);
                Assert.False(Assert.Single(restarted.Inventory(Allowed,default,days,deadline.AddTicks(-1))).ExpiryDue);
                var expired=Assert.Single(restarted.Inventory(Allowed,default,days,deadline));
                Assert.True(expired.ExpiryDue);Assert.True(expired.CanRestore);Assert.True(expired.CanPurge);
                Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(receipt.Retained)));
            }
            var disabled=Assert.Single(restarted.Inventory(Allowed,default,0,receipt.TrashedAt.AddDays(31)));
            Assert.Null(disabled.ExpiresAt);Assert.False(disabled.ExpiryDue);Assert.True(disabled.CanRestore);
            await Assert.ThrowsAsync<ExportException>(()=>restarted.PurgeBatchAsync([receipt.Id],false,Allowed,default));
            Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(receipt.Retained)));
            // An independent copy at the original name must never be overwritten.
            File.Copy(receipt.Retained,path);
            var foreign=MediaSource.Capture(path);
            Assert.NotEqual(original.Stamp.Identity,foreign.Stamp.Identity);
            await index.ReconcileAsync(rootId);
            var occupied=Assert.Single(await index.ReadGalleryAsync(rootId,path));
            Assert.NotEqual(receipt.IndexId,occupied.Details.IndexId);
            await index.SaveGalleryDetailsAsync(new(occupied.Path,occupied.Stamp,occupied.Details),occupied.Details with{Title="Foreign"},default);
            Assert.False(Assert.Single(restarted.Inventory(Allowed,default)).CanRestore);
            await Assert.ThrowsAsync<ExportException>(()=>restarted.RestoreAsync(receipt.Id,Allowed,index.RebindTrashRestoreAsync,default));
            foreign.Verify();
            File.Delete(path); // Only this generated fixture occupant.
            var reopenedIndex=new LibraryIndex(db,null,_=>new ClipHeader(1,null));
            Assert.True(Assert.Single(restarted.Inventory(Allowed,default)).CanRestore);
            await restarted.RestoreAsync(receipt.Id,Allowed,reopenedIndex.RebindTrashRestoreAsync,default);
            var restored=Assert.Single(await reopenedIndex.ReadGalleryAsync(rootId,path));
            Assert.Equal(receipt.IndexId,restored.Details.IndexId);
            Assert.Equal("Original",restored.Details.Title);Assert.True(restored.Details.IsFavorite);
            Assert.Equal(["Review"],restored.Details.Tags);
            Assert.Equal(original.Stamp.Identity,MediaSource.Capture(path).Stamp.Identity);
            Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(path)));
            Assert.Empty(restarted.Inventory(Allowed,default));
            using var connection=new LibraryDatabase(db).Open();
            Assert.Equal(1L,LibraryDatabase.Scalar(connection,null,"SELECT count(*) FROM clips WHERE id=$id AND path_key IS NULL AND availability=1 AND title='Foreign';",
                ("$id",occupied.Details.IndexId!.Value.ToString("N"))));
            Assert.Equal("ok",LibraryDatabase.Scalar(connection,null,"PRAGMA quick_check;"));
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public async Task Real_retained_media_survives_policy_changes_and_unavailable_inventory_is_not_empty()
    {
        var scratch=Directory.CreateTempSubdirectory("ac-trash-");
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string journalDir=Path.Combine(scratch.FullName,"journal");
            string path=Path.Combine(root,"ordinary.mkv");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","2","-c:v","libx264","-threads","1",path]);
            var original=MediaSource.Capture(path);var hash=SHA256.HashData(File.ReadAllBytes(path));
            string db=Path.Combine(scratch.FullName,"index.db");
            var index=new LibraryIndex(db,null,_=>new ClipHeader(2,null));
            var rid=await index.RegisterRootAsync(root);await index.ReconcileAsync(rid);
            var row=Assert.Single(await index.ReadGalleryAsync(rid,null));
            bool Allowed(string p)=>p==path;
            var journal=new NativeTrashJournal(journalDir,_=>root);
            Assert.Empty(journal.Inventory(Allowed,default)); // never created
            var receipt=await journal.MoveAsync(Guid.NewGuid(),original,row.Details,Allowed,index.ValidateTrashAsync,default);
            await index.ReconcileAsync(rid);
            Assert.Empty(await index.ReadGalleryAsync(rid,null));
            var reopened=new NativeTrashJournal(journalDir,_=>root);
            foreach(var days in new[]{7,30,0,7})
            {
                var entry=Assert.Single(reopened.Inventory(Allowed,default,days,receipt.TrashedAt.AddDays(8)));
                Assert.Equal(original.Stamp.Bytes,entry.RetainedBytes);
                Assert.Equal(days==7,entry.ExpiryDue);
                Assert.Equal(days==0,entry.ExpiresAt==null);
                Assert.True(entry.CanRestore);Assert.True(entry.CanPurge);
                Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(receipt.Retained)));
            }
            string parked=journalDir+".parked";
            Directory.Move(journalDir,parked);File.WriteAllText(journalDir,"not a recovery directory");
            Assert.Throws<IOException>(()=>reopened.Inventory(Allowed,default,7));
            Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(receipt.Retained)));
            File.Delete(journalDir);Directory.Move(parked,journalDir);
            var result=await reopened.RestoreBatchAsync([receipt.Id],Allowed,index.RebindTrashRestoreAsync,default);
            Assert.Equal(1,result.Completed);Assert.Empty(result.Errors);
            Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(path)));
            Assert.Equal(original.Stamp.Identity,MediaSource.Capture(path).Stamp.Identity);
            Assert.Equal(receipt.IndexId,Assert.Single(await new LibraryIndex(db).ReadGalleryAsync(rid,path)).Details.IndexId);
            Assert.Empty(reopened.Inventory(Allowed,default));
        }
        finally{scratch.Delete(true);}
    }
}
