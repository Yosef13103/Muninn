using System.Security.Cryptography;
using System.Text.Json;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.NativeUi;
using Muninn.Recording;

namespace Muninn.Tests;

[Collection("Exclusive routing settings file")]
public sealed class NativeRetainedReplayPreviewTests
{
    private static byte[] Hash(string path)=>SHA256.HashData(File.ReadAllBytes(path));

    [Fact]
    public async Task Shared_trash_thumbnail_and_decoded_playback_hold_exact_leases_then_restore_original()
    {
        Assert.True(AppSettings.SaveDisabled);
        using var fixture=new SharedPlaybackFixture();
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex,settings.TrashRetentionDays);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Task? play=null;
        try
        {
            var (backing,clip)=await fixture.CreateAsync("retained");
            var manifest=SharedReplayManifest.Read(clip);
            var source=MediaSource.Capture(backing);var original=MediaSource.Capture(clip);
            var sourceHash=Hash(backing);var manifestHash=Hash(clip);
            ClipDetailsStore.Write(clip,new ClipDetails(DateTimeOffset.UtcNow,"Fixture","Retained fixture"){IsFavorite=true});
            settings.ClipsFolder=fixture.Root;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];
            settings.EnableLibraryIndex=true;settings.TrashRetentionDays=7;
            using var session=new NativeLibrarySession();
            var row=Assert.Single((await session.PageAsync(0,"",true,false,"all","",default)).Items);
            var moved=await session.MoveToTrashAsync([row.Id],default);
            Assert.Equal(1,moved.Completed);Assert.Empty(moved.Errors);
            var entry=Assert.Single((await session.TrashInventoryAsync(default)).Where(e=>e.Original==clip));
            Assert.True(entry.CanPlay);Assert.True(entry.CanRestore);Assert.False(entry.CanPurge);
            Assert.False(File.Exists(clip));
            string retainedPath=Assert.Single(Directory.EnumerateFiles(Path.Combine(fixture.Root,"Muninn","Deleted"),"*.bak"));
            var retained=MediaSource.Capture(retainedPath);
            Assert.Equal(manifestHash,Hash(retainedPath));
            Assert.Throws<InvalidDataException>(()=>SharedReplayManifest.Read(retainedPath));
            var thumb=await session.TrashThumbnailAsync(entry.Id,default);
            Assert.NotNull(thumb);Assert.True(thumb.PixelWidth>0&&thumb.PixelHeight>0);
            var frameReady=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var controls=new Muninn.Mpv.MpvRetainedControls();
            controls.Mute(true);
            play=session.PlayTrashAsync(entry.Id,frame=>{
                Assert.True(frame.PixelWidth>0&&frame.PixelHeight>0);
                frameReady.TrySetResult();
            },stop.Token,controls);
            await frameReady.Task.WaitAsync(TimeSpan.FromSeconds(15));
            async Task AwaitState(Func<Muninn.Mpv.MpvRetainedControls.View,bool> predicate)
            {
                var until=DateTime.UtcNow.AddSeconds(5);
                while(!predicate(controls.Snapshot())&&DateTime.UtcNow<until)
                    await Task.Delay(30,stop.Token);
                Assert.True(predicate(controls.Snapshot()),"Retained decoder transport did not settle.");
            }
            await AwaitState(v=>v.Ready&&v.Duration>0);
            // Pause at a verified cursor, seek through the retained EDL, resume.
            if(controls.Snapshot().Playing)controls.Toggle();
            await AwaitState(v=>!v.Playing);
            var target=controls.Snapshot().Duration*.5;
            controls.Seek(target);
            await AwaitState(v=>Math.Abs(v.Position-target)<.2);
            controls.Toggle();
            await AwaitState(v=>v.Playing||v.Ended);
            using(var retainedMutation=MediaOwnership.Current.TryReserveVisibility([retained]))
                Assert.Null(retainedMutation);
            using(var replayMutation=MediaOwnership.Current.TryReserveVisibility([],[manifest.Id]))
                Assert.Null(replayMutation);
            using(var poolMutation=MediaOwnership.Current.TryReserveVisibility([source]))
                Assert.Null(poolMutation);
            var journal=new NativeTrashJournal(Path.Combine(AppProfile.LocalDirectory,"native-trash"),
                path=>SavedRecordingFolders.RootFor(settings,path));
            bool Allowed(string path)=>path==clip;
            await Assert.ThrowsAsync<ExportException>(()=>journal.RestoreAsync(entry.Id,Allowed,(_,_,_,_,_)=>Task.CompletedTask,default));
            Assert.Throws<ExportException>(()=>journal.Purge(entry.Id,true,Allowed,default));
            Assert.True(File.Exists(retainedPath));Assert.False(File.Exists(clip));
            Assert.Empty(Directory.EnumerateFiles(fixture.Root,"*.qclip",SearchOption.AllDirectories));
            // The session rejects the conflicting restore while playback retains the source.
            var blocked=await session.RestoreTrashAsync([entry.Id],default).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0,blocked.Completed);
            Assert.Contains("in use",Assert.Single(blocked.Errors));
            Assert.False(blocked.Cancelled);
            Assert.True(File.Exists(retainedPath));Assert.False(File.Exists(clip));
            Assert.False(session.MutationActive);
            stop.Cancel();await play;play=null;
            using(var released=MediaOwnership.Current.TryReserveVisibility([retained,source],[manifest.Id]))
                Assert.NotNull(released);
            var purge=await session.PurgeTrashAsync([entry.Id],true,default);
            Assert.Equal(0,purge.Completed);Assert.Single(purge.Errors);
            Assert.True(File.Exists(retainedPath));
            var restored=await session.RestoreTrashAsync([entry.Id],default);
            Assert.Equal(1,restored.Completed);Assert.Empty(restored.Errors);
            Assert.False(File.Exists(retainedPath));Assert.Equal(manifestHash,Hash(clip));
            Assert.True(original.Stamp.MatchesPublishedRename(MediaSource.Capture(clip).Stamp));
            Assert.Equal(source,MediaSource.Capture(backing));Assert.Equal(sourceHash,Hash(backing));
            Assert.Empty((await session.TrashInventoryAsync(default)).Where(e=>e.Original==clip));
            Assert.Equal("Retained fixture",Assert.Single((await session.PageAsync(0,"",true,false,"all","",default)).Items).Title);
        }
        finally
        {
            stop.Cancel();if(play!=null)try{await play;}catch(OperationCanceledException){}
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex,settings.TrashRetentionDays)=old;
        }
    }

    [Fact]
    public async Task Receipt_mismatch_marker_loss_and_foreign_pool_fail_closed_even_after_thumbnail_cache()
    {
        Assert.True(AppSettings.SaveDisabled);
        using var fixture=new SharedPlaybackFixture();
        using var other=new SharedPlaybackFixture();
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex,settings.TrashRetentionDays);
        try
        {
            var (backing,clip)=await fixture.CreateAsync("retained");
            var source=MediaSource.Capture(backing);var hash=Hash(backing);
            var manifest=SharedReplayManifest.Read(clip);
            settings.ClipsFolder=fixture.Root;settings.AdditionalClipSources=[other.Root];settings.LibraryExclusions=[];
            settings.EnableLibraryIndex=true;settings.TrashRetentionDays=7;
            using var session=new NativeLibrarySession();
            var row=Assert.Single((await session.PageAsync(0,"",true,false,"all","",default)).Items);
            Assert.Equal(1,(await session.MoveToTrashAsync([row.Id],default)).Completed);
            var entry=Assert.Single((await session.TrashInventoryAsync(default)).Where(e=>e.Original==clip));
            Assert.NotNull(await session.TrashThumbnailAsync(entry.Id,default));
            string receiptPath=Path.Combine(AppProfile.LocalDirectory,"native-trash",entry.Id.ToString("N")+".json");
            string receiptJson=File.ReadAllText(receiptPath);
            var receipt=JsonSerializer.Deserialize<NativeTrashJournal.Receipt>(receiptJson)!;
            var journal=new NativeTrashJournal(Path.Combine(AppProfile.LocalDirectory,"native-trash"),
                path=>SavedRecordingFolders.RootFor(settings,path));
            bool Allowed(string p)=>p==clip;
            void Reject()
            {
                Assert.False(Assert.Single(journal.Inventory(Allowed,default).Where(e=>e.Id==entry.Id)).CanPlay);
                Assert.ThrowsAny<Exception>(()=>{using var opened=journal.OpenRetainedReplay(entry.Id,Allowed,default);});
            }
            // The receipt is the only authorization; a different replay ID cannot be read.
            File.WriteAllText(receiptPath,JsonSerializer.Serialize(receipt with{ReplayId=Guid.NewGuid()}));
            Reject();File.WriteAllText(receiptPath,receiptJson);
            string marker=Path.Combine(receipt.AreaRoot!,receipt.AreaName!,ManagedLibraryArea.MarkerName);
            string markerJson=File.ReadAllText(marker);
            File.WriteAllText(marker,markerJson.Replace(receipt.AreaId!.Value.ToString(),Guid.NewGuid().ToString()));
            Reject();File.WriteAllText(marker,markerJson);
            Assert.Throws<ExportException>(()=>{using var denied=journal.OpenRetainedReplay(entry.Id,_=>false,default);});
            // Move the exact backing file to another configured pool, preserving identity.
            // The broad Gallery resolver could find it there; retained playback may not.
            string otherPool=Directory.CreateDirectory(SharedReplayManifest.Pool(other.Root)).FullName;
            string foreign=Path.Combine(otherPool,Path.GetFileName(backing));
            File.Move(backing,foreign);
            try
            {
                Assert.True(source.Stamp.MatchesPublishedRename(MediaSource.Capture(foreign).Stamp));
                Reject();
                await Assert.ThrowsAnyAsync<Exception>(()=>session.TrashThumbnailAsync(entry.Id,default));
                Assert.Empty(Directory.EnumerateFiles(fixture.Root,"*.qclip",SearchOption.AllDirectories));
            }
            finally{File.Move(foreign,backing);}
            Assert.Equal(hash,Hash(backing));
            // A new same-name file at the original pool path is not the recorded identity.
            string moved=Path.Combine(Path.GetDirectoryName(backing)!,"original.mkv");
            File.Move(backing,moved);File.Copy(moved,backing);
            try{Reject();}finally{File.Delete(backing);File.Move(moved,backing);}
            Assert.True(Assert.Single(journal.Inventory(Allowed,default).Where(e=>e.Id==entry.Id)).CanPlay);
            Assert.NotNull(await session.TrashThumbnailAsync(entry.Id,default));
            Assert.False(Assert.Single(journal.Inventory(Allowed,default).Where(e=>e.Id==entry.Id)).CanPurge);
            Assert.Equal(1,(await session.RestoreTrashAsync([entry.Id],default)).Completed);
            Assert.Equal(manifest.Id,SharedReplayManifest.Read(clip).Id);
            Assert.Equal(hash,Hash(backing));
        }
        finally
        {
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex,settings.TrashRetentionDays)=old;
        }
    }
}
