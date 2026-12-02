using System.Reflection;
using System.Security.Cryptography;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.NativeUi;

namespace QuickClip.Tests;

[Collection("Exclusive routing settings file")]
public sealed class NativeTrashPolicyAdmissionTests
{
    [Fact]
    public async Task Disabled_while_draining_reads_rejects_move_and_frozen_selection_restores_seen_grouped_clip()
    {
        Assert.True(AppSettings.SaveDisabled);
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex,settings.TrashRetentionDays);
        var scratch=Directory.CreateTempSubdirectory("trash-policy-admission-");
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string a=Path.Combine(root,"seen.mp4"),b=Path.Combine(root,"unseen.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1","-c:v","libx264","-threads","1",a]);
            File.Copy(a,b);
            const string game="steam:987654801",other="steam:987654802";
            ClipDetailsStore.Write(a,new ClipDetails(DateTimeOffset.UtcNow,"Same display","Reviewed recording")
            {GameId=game,IsFavorite=true,Tags=["Original"],Bookmarks=[new(.2,"Keep")]});
            ClipDetailsStore.Write(b,new ClipDetails(DateTimeOffset.UtcNow,"Same display","Other recording"){GameId=other});
            var sourceA=MediaSource.Capture(a);var sourceB=MediaSource.Capture(b);
            var hashA=SHA256.HashData(File.ReadAllBytes(a));var hashB=SHA256.HashData(File.ReadAllBytes(b));
            settings.ClipsFolder=root;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];
            settings.EnableLibraryIndex=true;settings.TrashRetentionDays=7;
            using var session=new NativeLibrarySession();
            var page=await session.PageAsync(0,"",true,false,"all","",default);
            var ca=page.Items.Single(x=>x.Title=="Reviewed recording");
            var cb=page.Items.Single(x=>x.Title=="Other recording");
            Assert.False(ca.NewSeen);Assert.False(cb.NewSeen);
            string suffix=Guid.NewGuid().ToString("N")[..8];
            var folder=await session.CreateCollectionAsync("Episode "+suffix,default,game,"#60A5FA");
            var tag=await session.CreateTagAsync("Mode "+suffix,game,default,"#F87171");
            var reference=await session.CreateReferenceCollectionAsync("Reference "+suffix,default);
            Assert.Equal(1,await session.AssignGameFolderAsync([ca.Id],folder,false,default));
            Assert.Equal(1,await session.ApplyTagDefinitionAsync([ca.Id],tag,true,default));
            Assert.Equal(2,await session.AssignReferenceCollectionAsync([ca.Id,cb.Id],reference,true,default));
            Assert.Equal(1,await session.MarkNewSeenAsync([ca.IndexId!.Value],default));
            var index=LibraryIndex.ForCurrentProfile();
            var before=Assert.Single(await index.ReadGalleryAsync(null,a));
            Assert.True(before.NewSeen);
            Assert.Equal(folder.Id,before.Details.Collection!.Id);
            Assert.Contains(tag.Id,before.Details.TagDefinitions.Select(t=>t.Id));
            Assert.Contains(reference.Id,before.ReferenceCollectionIds);
            // Actual presentation slot: no sleeps or synthetic admission state.
            var slots=(SemaphoreSlim)typeof(NativeLibrarySession).GetField("readSlots",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(session)!;
            async Task<NativeLibrarySession.TrashOperation> SubmitHeld(string[] ids,Action duringDrain)
            {
                await slots.WaitAsync();
                Task<NativeLibrarySession.TrashOperation>? pending=null;
                try
                {
                    pending=session.MoveToTrashAsync(ids,default);
                    Assert.True(session.MutationActive);
                    Assert.False(pending.IsCompleted);
                    duringDrain();
                }
                finally{slots.Release();}
                return await pending!.WaitAsync(TimeSpan.FromSeconds(15));
            }
            var rejected=await Assert.ThrowsAsync<ExportException>(()=>SubmitHeld([ca.Id],()=>settings.TrashRetentionDays=0));
            Assert.Contains("disabled",rejected.Message,StringComparison.OrdinalIgnoreCase);
            Assert.False(session.MutationActive);
            Assert.Equal(sourceA,MediaSource.Capture(a));Assert.Equal(sourceB,MediaSource.Capture(b));
            Assert.DoesNotContain(await session.TrashInventoryAsync(default),x=>x.Original==a||x.Original==b);
            Assert.Empty(Directory.EnumerateFiles(root,".muninn-trash-*"));

            settings.TrashRetentionDays=7;
            string[] selection=[ca.Id];
            var moved=await SubmitHeld(selection,()=>selection[0]=cb.Id);
            Assert.Equal(1,moved.Completed);Assert.Empty(moved.Errors);Assert.False(moved.Cancelled);
            Assert.False(File.Exists(a));Assert.Equal(sourceB,MediaSource.Capture(b));
            var receipt=Assert.Single(await session.TrashInventoryAsync(default),x=>x.Original==a||x.Original==b);
            Assert.Equal(a,receipt.Original);Assert.Equal(sourceA.Stamp.Bytes,receipt.RetainedBytes);
            Assert.Empty(Directory.EnumerateFiles(root,".muninn-trash-*",SearchOption.AllDirectories));
            string retained=Assert.Single(Directory.EnumerateFiles(Path.Combine(root,"Muninn","Deleted")));
            Assert.Equal(hashA,SHA256.HashData(File.ReadAllBytes(retained)));
            settings.TrashRetentionDays=30;
            using var reopenedSession=new NativeLibrarySession();
            var remaining=await reopenedSession.PageAsync(0,"",true,false,"all","",default);
            Assert.Equal(cb.IndexId,Assert.Single(remaining.Items).IndexId);
            Assert.False(Assert.Single(remaining.Items).NewSeen);
            var extended=Assert.Single(await reopenedSession.TrashInventoryAsync(default),x=>x.Id==receipt.Id);
            Assert.Equal(extended.TrashedAt.AddDays(30),extended.ExpiresAt);
            settings.TrashRetentionDays=0;
            var disabled=Assert.Single(await reopenedSession.TrashInventoryAsync(default),x=>x.Id==receipt.Id);
            Assert.Null(disabled.ExpiresAt);Assert.True(disabled.CanRestore);
            await Assert.ThrowsAsync<ExportException>(()=>reopenedSession.MoveToTrashAsync([Assert.Single(remaining.Items).Id],default));
            await Assert.ThrowsAsync<ExportException>(()=>reopenedSession.PurgeTrashAsync([receipt.Id],false,default));
            Assert.Equal(hashA,SHA256.HashData(File.ReadAllBytes(retained)));
            var restored=await reopenedSession.RestoreTrashAsync([receipt.Id],default);
            Assert.Equal(1,restored.Completed);Assert.Empty(restored.Errors);
            Assert.False(File.Exists(retained));
            Assert.DoesNotContain(await reopenedSession.TrashInventoryAsync(default),x=>x.Id==receipt.Id);
            using var finalSession=new NativeLibrarySession();
            var afterPage=await finalSession.PageAsync(0,"",true,false,"game-id",game,default);
            var dto=Assert.Single(afterPage.Items);
            Assert.Equal(ca.IndexId,dto.IndexId);Assert.True(dto.NewSeen);
            Assert.False(NativeWindow.GalleryIsNew(dto,DateTime.UtcNow));
            var after=Assert.Single(await LibraryIndex.ForCurrentProfile().ReadGalleryAsync(null,a));
            Assert.True(after.NewSeen);
            Assert.Equal(before.Details.IndexId,after.Details.IndexId);
            Assert.Equal(before.Details.IndexRevision,after.Details.IndexRevision);
            Assert.Equal(before.Details.GameId,after.Details.GameId);
            Assert.Equal(before.Details.Title,after.Details.Title);
            Assert.Equal(before.Details.Tags,after.Details.Tags);
            Assert.Equal(before.Details.TagDefinitions,after.Details.TagDefinitions);
            Assert.Equal(before.Details.Collection,after.Details.Collection);
            Assert.Equal(before.Details.Bookmarks,after.Details.Bookmarks);
            Assert.Equal(before.Details.IsFavorite,after.Details.IsFavorite);
            Assert.Equal(before.ReferenceCollectionIds,after.ReferenceCollectionIds);
            var foreign=Assert.Single(await LibraryIndex.ForCurrentProfile().ReadGalleryAsync(null,b));
            Assert.Equal(cb.IndexId,foreign.Details.IndexId);Assert.False(foreign.NewSeen);
            Assert.Contains(reference.Id,foreign.ReferenceCollectionIds);
            var summary=await finalSession.SummaryAsync(default);
            Assert.Contains(cb.IndexId!.Value,summary.NewBadgeIds);
            Assert.DoesNotContain(ca.IndexId!.Value,summary.NewBadgeIds);
            Assert.Equal(sourceA.Stamp.Identity,MediaSource.Capture(a).Stamp.Identity);
            Assert.Equal(sourceB,MediaSource.Capture(b));
            Assert.Equal(hashA,SHA256.HashData(File.ReadAllBytes(a)));Assert.Equal(hashB,SHA256.HashData(File.ReadAllBytes(b)));
            using var db=new LibraryDatabase(Path.Combine(AppProfile.LocalDirectory,"library","clips.sqlite3")).Open();
            Assert.Equal("ok",LibraryDatabase.Scalar(db,null,"PRAGMA quick_check;"));
            Assert.Null(LibraryDatabase.Scalar(db,null,"PRAGMA foreign_key_check;"));
        }
        finally
        {
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex,settings.TrashRetentionDays)=old;
            scratch.Delete(true);
        }
    }

    [Fact]
    public async Task Disable_after_awaited_validation_prevents_receipt_and_keeps_completed_move()
    {
        var scratch=Directory.CreateTempSubdirectory("trash-validation-policy-");
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string a=Path.Combine(root,"a.mp4"),b=Path.Combine(root,"b.mp4");
            File.WriteAllBytes(a,[1,2,3]);File.WriteAllBytes(b,[4,5,6]);
            var db=Path.Combine(scratch.FullName,"clips.db");
            var index=new LibraryIndex(db,null,_=>new ClipHeader(1,null));
            var rid=await index.RegisterRootAsync(root);await index.ReconcileAsync(rid);
            var rows=await index.ReadGalleryAsync(rid,null);
            string directory=Path.Combine(scratch.FullName,"journal");
            var journal=new NativeTrashJournal(directory,_=>root);
            var batch=Guid.NewGuid();bool enabled=true;
            bool Allowed(string path)=>path==a||path==b;
            var first=await journal.MoveAsync(batch,MediaSource.Capture(a),rows.Single(x=>x.Path==a).Details,Allowed,index.ValidateTrashAsync,default,()=>enabled);
            var checkedIndex=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseValidation=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var originalB=MediaSource.Capture(b);
            async Task Validate(Guid id,long revision,MediaSource source,CancellationToken token)
            {
                await index.ValidateTrashAsync(id,revision,source,token);
                checkedIndex.SetResult();
                await releaseValidation.Task.WaitAsync(token);
            }
            var pending=journal.MoveAsync(batch,originalB,rows.Single(x=>x.Path==b).Details,Allowed,Validate,default,()=>enabled);
            try
            {
                await checkedIndex.Task.WaitAsync(TimeSpan.FromSeconds(10));
                enabled=false;
            }
            finally{releaseValidation.TrySetResult();}
            var denied=await Assert.ThrowsAsync<ExportException>(()=>pending);
            Assert.Contains("disabled",denied.Message,StringComparison.OrdinalIgnoreCase);
            Assert.Equal(first.Id,Assert.Single(journal.Inventory(Allowed,default,0)).Id);
            Assert.Single(Directory.EnumerateFiles(directory,"*.json"));
            Assert.Equal(first.Retained,Assert.Single(Directory.EnumerateFiles(Path.Combine(root,"Muninn","Deleted"))));
            Assert.Empty(Directory.EnumerateFiles(root,".muninn-trash-*",SearchOption.AllDirectories));
            Assert.Equal(originalB,MediaSource.Capture(b));Assert.Equal(new byte[]{4,5,6},File.ReadAllBytes(b));
            Assert.Equal(new byte[]{1,2,3},File.ReadAllBytes(first.Retained));
            await journal.RestoreAsync(first.Id,Allowed,index.RebindTrashRestoreAsync,default);
            Assert.Equal(new byte[]{1,2,3},File.ReadAllBytes(a));
            Assert.Empty(new NativeTrashJournal(directory,_=>root).Inventory(Allowed,default,0));
        }
        finally{scratch.Delete(true);}
    }
}
