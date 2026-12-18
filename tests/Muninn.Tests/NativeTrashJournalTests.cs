using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Xunit;

namespace Muninn.Tests;

public sealed class NativeTrashJournalTests
{
    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    [InlineData(false,true,true)]
    [InlineData(true,true,true)]
    [InlineData(false,true,false,true)]
    [InlineData(true,true,false,true)]
    public async Task Move_and_restore_preserve_identity_metadata_drafts_and_foreign_occupants(bool interrupted,bool native,bool sound=false,bool sounds=false)
    {
        var root=Directory.CreateTempSubdirectory("muninn-trash-").FullName;
        try
        {
            var clips=Directory.CreateDirectory(Path.Combine(root,"clips")).FullName;
            var path=Path.Combine(clips,"original.mp4");
            File.WriteAllText(path,"original bytes");
            var index=new LibraryIndex(Path.Combine(root,"index.db"),null,_=>new ClipHeader(4,null));
            var rootId=await index.RegisterRootAsync(clips);await index.ReconcileAsync(rootId);
            var row=Assert.Single(await index.ReadGalleryAsync(rootId,null));
            await index.SaveGalleryDetailsAsync(new(row.Path,row.Stamp,row.Details),row.Details with{Title="Reviewed",IsFavorite=true,Tags=["Review"],Bookmarks=[new(1,"Keep")]},default);
            row=Assert.Single(await index.ReadGalleryAsync(rootId,null));
            var source=MediaSource.Capture(path);
            var draft=native ? ClipEditDraft.ForParts(EditorParts.FromLegacy([new MediaRange(.2,.6),new MediaRange(1,1.4)],null).Add(4,.4).WithCrop(new EditCrop(20,10,200,100)),.3,false,[]) : ClipEditDraft.ForRanges([new(.2,.6),new(1,1.4)],.3,false,[],null);
            if(sound)
            {
                var audio=Path.Combine(root,"sound.wav");File.WriteAllText(audio,"fixture sound");
                draft=ClipEditDraft.ForParts(EditorParts.FromLegacy([new MediaRange(.2,1.4)],null),.3,false,[]) with
                {Sound=new EditorSound(MediaSource.Capture(audio),0,1,0,0,1,1)};
                Assert.Equal(ClipEditDraft.NativeSoundVersion,draft.StorageVersion);
            }
            if(sounds)
            {
                var first=Path.Combine(root,"first.wav");File.WriteAllText(first,"first fixture sound");
                var second=Path.Combine(root,"second.wav");File.WriteAllText(second,"second fixture sound");
                draft=draft with { Sounds=[
                    new EditorSound(MediaSource.Capture(first),0,1,.1,0,.8,.5),
                    new EditorSound(MediaSource.Capture(second),0,1,.4,.2,.7,1.5) with { Muted=true }
                ]};
                Assert.Equal(ClipEditDraft.NativeSoundsVersion,draft.StorageVersion);
                Assert.True(draft.IsValid);
            }
            await index.SaveEditDraftAsync(path,source.Stamp,null,draft);
            bool Allowed(string p)=>LibraryFiles.EligibleFile(p)&&string.Equals(Path.GetDirectoryName(p),clips,StringComparison.OrdinalIgnoreCase);
            var journal=new NativeTrashJournal(Path.Combine(root,"journal"),_=>root);
            var receipt=await journal.MoveAsync(Guid.NewGuid(),source,row.Details,Allowed,index.ValidateTrashAsync,default);
            Assert.False(File.Exists(path));Assert.Equal("original bytes",File.ReadAllText(receipt.Retained));
            Assert.True(Assert.Single(journal.Inventory(Allowed,default)).CanRestore);
            await index.ReconcileAsync(rootId);Assert.Empty(await index.ReadGalleryAsync(rootId,null));
            File.WriteAllText(path,"foreign");
            Assert.False(Assert.Single(journal.Inventory(Allowed,default)).CanRestore);
            await Assert.ThrowsAsync<ExportException>(()=>journal.RestoreAsync(receipt.Id,Allowed,index.RebindTrashRestoreAsync,default));
            Assert.Equal("foreign",File.ReadAllText(path));Assert.Equal("original bytes",File.ReadAllText(receipt.Retained));
            // NTFS can tunnel the deleted occupant's creation time onto the restored
            // file. Make both possible timestamps distinct from the source stamp.
            File.SetCreationTimeUtc(path,new DateTime(source.Stamp.Created,DateTimeKind.Utc).AddMinutes(-20));
            File.Delete(path);
            File.SetCreationTimeUtc(receipt.Retained,new DateTime(source.Stamp.Created,DateTimeKind.Utc).AddMinutes(-10));
            if(interrupted)
            {
                await Assert.ThrowsAsync<IOException>(()=>journal.RestoreAsync(receipt.Id,Allowed,(_,_,_,_,_)=>throw new IOException("simulated index interruption"),default));
                Assert.True(Assert.Single(journal.Inventory(Allowed,default)).IndexRepairPending);
                Assert.False(File.Exists(receipt.Retained));Assert.Equal("original bytes",File.ReadAllText(path));
            }
            await journal.RestoreAsync(receipt.Id,Allowed,index.RebindTrashRestoreAsync,default);
            Assert.Empty(journal.Inventory(Allowed,default));
            var restored=Assert.Single(await index.ReadGalleryAsync(rootId,null));
            Assert.Equal(row.Details.IndexId,restored.Details.IndexId);Assert.Equal("Reviewed",restored.Details.Title);
            Assert.True(restored.Details.IsFavorite);Assert.Equal("Review",Assert.Single(restored.Details.Tags));
            Assert.Equal(1,Assert.Single(restored.Details.Bookmarks).Seconds);
            var stamp=MediaSource.Capture(path).Stamp;Assert.True(source.Stamp.MatchesPublishedRename(stamp));
            if(sounds) Assert.NotEqual(source.Stamp.Created,stamp.Created);
            Assert.Equal(draft.Serialize(),(await index.ReadEditDraftAsync(path,stamp))!.Payload);
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task Confirmed_purge_refuses_shared_identity_preserves_foreign_path_and_survives_restart()
    {
        var root=Directory.CreateTempSubdirectory("muninn-trash-purge-").FullName;
        try
        {
            var path=Path.Combine(root,"clip.mp4");
            var index=new LibraryIndex(Path.Combine(root,"index.db"),null,_=>new ClipHeader(4,null));
            File.WriteAllText(path,"original bytes");
            var rootId=await index.RegisterRootAsync(root);await index.ReconcileAsync(rootId);
            var row=Assert.Single(await index.ReadGalleryAsync(rootId,null));
            var journalPath=Path.Combine(root,"journal");
            var journal=new NativeTrashJournal(journalPath,_=>root);
            var r=await journal.MoveAsync(Guid.NewGuid(),MediaSource.Capture(path),row.Details,_=>true,index.ValidateTrashAsync,default);
            var originalHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(r.Retained)));
            var restarted=new NativeTrashJournal(journalPath,_=>root);
            Assert.True(Assert.Single(restarted.Inventory(_=>true,default)).CanPurge);
            Assert.Throws<ExportException>(()=>restarted.Purge(r.Id,false,_=>true,default));
            Assert.True(File.Exists(r.Retained));
            var alias=Path.Combine(root,"alias.mp4");
            Assert.True(CreateHardLinkW(alias,r.Retained,IntPtr.Zero));
            Assert.False(Assert.Single(restarted.Inventory(_=>true,default)).CanPurge);
            Assert.Throws<ExportException>(()=>restarted.Purge(r.Id,true,_=>true,default));
            Assert.Equal(originalHash,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(alias))));
            File.Delete(alias);
            File.WriteAllText(path,"foreign occupant");
            Assert.False(Assert.Single(restarted.Inventory(_=>true,default)).CanRestore);
            restarted.Purge(r.Id,true,_=>true,default);
            Assert.False(File.Exists(r.Retained));
            Assert.Equal("foreign occupant",File.ReadAllText(path));
            Assert.Empty(new NativeTrashJournal(journalPath,_=>root).Inventory(_=>true,default));
            await Assert.ThrowsAsync<ExportException>(()=>restarted.RestoreAsync(r.Id,_=>true,index.RebindTrashRestoreAsync,default));
        }
        finally{Directory.Delete(root,true);}
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,ExactSpelling=true)]
    [return:System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string link,string existing,IntPtr security);

    [Fact]
    public async Task Retention_changes_preserve_receipts_and_interrupted_purge_does_not_delete_replacement()
    {
        var root=Directory.CreateTempSubdirectory("muninn-trash-policy-").FullName;
        try
        {
            var path=Path.Combine(root,"clip.mp4");File.WriteAllText(path,"retained bytes");
            var directory=Path.Combine(root,"journal");
            var journal=new NativeTrashJournal(directory,_=>root);
            var details=new ClipDetails(DateTimeOffset.UtcNow,"Fixture","Original") with{IndexId=Guid.NewGuid()};
            var r=await journal.MoveAsync(Guid.NewGuid(),MediaSource.Capture(path),details,_=>true,(_,_,_,_)=>Task.CompletedTask,default);
            var now=r.TrashedAt.AddDays(8);
            var due=Assert.Single(journal.Inventory(_=>true,default,7,now));
            Assert.True(due.ExpiryDue);Assert.Equal(r.TrashedAt.AddDays(7),due.ExpiresAt);
            Assert.False(Assert.Single(journal.Inventory(_=>true,default,30,now)).ExpiryDue);
            var disabled=Assert.Single(new NativeTrashJournal(directory,_=>root).Inventory(_=>true,default,0,now));
            Assert.Null(disabled.ExpiresAt);Assert.True(disabled.CanRestore);
            Assert.Equal("retained bytes",File.ReadAllText(r.Retained));
            File.WriteAllBytes(Path.Combine(directory,r.Id.ToString("N")+".purging"),[1]);
            File.Move(r.Retained,Path.Combine(root,"original.bak"));
            File.WriteAllText(r.Retained,"foreign");
            var interrupted=Assert.Single(new NativeTrashJournal(directory,_=>root).Inventory(_=>true,default));
            Assert.False(interrupted.CanPurge);Assert.Contains("interrupted",interrupted.PurgeBlockReason!);
            Assert.Throws<ExportException>(()=>journal.Purge(r.Id,true,_=>true,default));
            Assert.Equal("foreign",File.ReadAllText(r.Retained));
            Assert.Equal("retained bytes",File.ReadAllText(Path.Combine(root,"original.bak")));
        }
        finally{Directory.Delete(root,true);}
    }

    [Theory]
    [InlineData(0,0)]
    [InlineData(7,7)]
    [InlineData(30,30)]
    [InlineData(31,0)]
    [InlineData(-1,0)]
    public void Retention_round_trips_actual_settings_schema(int input,int expected)
    {
        Assert.Equal(7,AppSettings.Parse("{}").TrashRetentionDays);
        Assert.Equal(expected,AppSettings.Parse(new AppSettings{TrashRetentionDays=input}.ToJson()).TrashRetentionDays);
    }

    [Fact]
    public async Task Stale_sources_are_rejected_and_missing_retained_files_are_visible()
    {
        var root=Directory.CreateTempSubdirectory("muninn-trash-stale-").FullName;
        try
        {
            var path=Path.Combine(root,"clip.mp4");var parked=Path.Combine(root,"old.bak");
            File.WriteAllText(path,"original");var source=MediaSource.Capture(path);
            var details=new ClipDetails(DateTimeOffset.UtcNow,"Fixture","Original") with{IndexId=Guid.NewGuid()};
            var journal=new NativeTrashJournal(Path.Combine(root,"journal"),_=>root);
            Task Validate(Guid id,long rev,MediaSource media,CancellationToken ct)=>Task.CompletedTask;
            File.Move(path,parked);File.WriteAllText(path,"foreign");
            await Assert.ThrowsAnyAsync<Exception>(()=>journal.MoveAsync(Guid.NewGuid(),source,details,_=>true,Validate,default));
            Assert.Equal("original",File.ReadAllText(parked));Assert.Equal("foreign",File.ReadAllText(path));
            var current=MediaSource.Capture(path);
            var receipt=await journal.MoveAsync(Guid.NewGuid(),current,details,_=>true,Validate,default);
            File.Delete(receipt.Retained);
            var entry=Assert.Single(journal.Inventory(_=>true,default));
            Assert.False(entry.CanRestore);Assert.NotNull(entry.BlockReason);Assert.Equal(0,entry.RetainedBytes);
        }
        finally{Directory.Delete(root,true);}
    }
}
