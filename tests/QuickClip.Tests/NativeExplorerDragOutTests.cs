using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Recording;

namespace QuickClip.Tests;

[Collection("Exclusive routing settings file")]
public sealed class NativeExplorerDragOutTests
{
    private static byte[] Hash(string path)=>SHA256.HashData(File.ReadAllBytes(path));

    [Fact]
    public Task Ordinary_multiselect_FileDrop_is_copy_only_exact_and_cancel_safe()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);Assert.False(AppProfile.UsesDefaultDataRoot);
        using var fixture=new SharedPlaybackFixture();
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        try
        {
            string a=Path.Combine(fixture.Root,"a.mp4"),b=Path.Combine(fixture.Root,"b.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1","-an","-c:v","libx264","-threads","1",a]);
            File.Copy(a,b);
            var shared=await fixture.CreateAsync("logical");
            var original=new[]{a,b,shared.Source,shared.Clip}.ToDictionary(p=>p,p=>(MediaSource.Capture(p),Hash(p)));
            settings.ClipsFolder=fixture.Root;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            using var session=new NativeLibrarySession();
            var page=await session.PageAsync(0,"",true,false,"all","",default);
            Assert.Equal(3,page.Total);
            string aId=page.Items.Single(c=>c.Title=="a").Id,bId=page.Items.Single(c=>c.Title=="b").Id,logical=page.Items.Single(c=>c.Title=="logical").Id;
            Assert.False(NativeWindow.FileDropThreshold(new Point(0,0),new Point(2,2),4,4));
            Assert.True(NativeWindow.FileDropThreshold(new Point(0,0),new Point(0,5),4,4));
            await Assert.ThrowsAsync<ExportException>(()=>session.OpenGalleryDragAsync([aId,aId],default));
            await Assert.ThrowsAsync<ExportException>(()=>session.OpenGalleryDragAsync([aId,logical],default));
            using(var lease=await session.OpenGalleryDragAsync([aId,bId],default))
            {
                int calls=0;
                Assert.Equal(DragDropEffects.Copy,lease.Offer((data,effects)=>{
                    calls++;
                    Assert.Equal(DragDropEffects.Copy,effects);
                    Assert.Equal(new[]{a,b},Assert.IsType<string[]>(data.GetData(DataFormats.FileDrop,false)));
                    Assert.False(data.GetDataPresent("QuickClipLogicalClips",false));
                    using var mutate=MediaOwnership.Current.TryReserveVisibility([original[a].Item1,original[b].Item1]);
                    Assert.Null(mutate);
                    Assert.False(LibraryFiles.TryDeleteVerified(a,original[a].Item1.Stamp,true));
                    return DragDropEffects.Copy;
                },default));
                Assert.Equal(DragDropEffects.None,lease.Offer((_,effects)=>DragDropEffects.Move,default));
                Assert.ThrowsAny<OperationCanceledException>(()=>lease.Offer((_,_)=>{calls++;return DragDropEffects.Copy;},new(true)));
                Assert.Equal(1,calls);
                settings.LibraryExclusions=["a.mp4"];
                // Use root removal, not filename exclusion semantics, for revocation.
                settings.ClipsFolder=Path.Combine(fixture.Root,"missing");
                Assert.Throws<ExportException>(()=>lease.Offer((_,_)=>{calls++;return DragDropEffects.Copy;},default));
                settings.ClipsFolder=fixture.Root;settings.LibraryExclusions=[];
                Assert.Equal(1,calls);
            }
            using(var released=MediaOwnership.Current.TryReserveVisibility([original[a].Item1,original[b].Item1]))Assert.NotNull(released);
            var refreshed=await session.PageAsync(0,"",true,false,"all","",default);
            Assert.Equal(3,refreshed.Total);
            Assert.All(refreshed.Items,item=>Assert.Equal(item.Title=="logical",item.RequiresDragPreparation));
            foreach(var (path,pair) in original){Assert.Equal(pair.Item1,MediaSource.Capture(path));Assert.Equal(pair.Item2,Hash(path));}
        }
        finally{(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;}
    });

    [Fact]
    public Task Shared_preparation_receipt_gates_FileDrop_and_lifetime_without_manifest_or_owner_mutation()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);Assert.False(AppProfile.UsesDefaultDataRoot);
        using var fixture=new SharedPlaybackFixture();
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        var jobs=new MediaJobs(MediaOwnership.Current,()=>1);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var shared=await fixture.CreateAsync("shared-drag");
            var original=new[]{shared.Source,shared.Clip}.ToDictionary(p=>p,p=>(MediaSource.Capture(p),Hash(p)));
            settings.ClipsFolder=fixture.Root;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            using var session=new NativeLibrarySession();
            var clip=Assert.Single((await session.PageAsync(0,"",true,false,"all","",default)).Items);
            Assert.True(clip.RequiresDragPreparation);
            string id=clip.Id;
            await Assert.ThrowsAsync<ExportException>(()=>session.OpenGalleryDragAsync([id],default));
            var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var gate=jobs.Submit(new MediaJobRequest("Fixture gate",false,[],Path.Combine(fixture.Root,"gate"),async(_,ct)=>{
                started.TrySetResult();await release.Task.WaitAsync(ct);return "";
            }){PublishesOutput=false,AllowRetry=false});
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var before=Directory.Exists(ClipSharing.Folder)?Directory.EnumerateDirectories(ClipSharing.Folder,"share-*").ToHashSet():[];
            Guid cancelId=await session.PrepareDragVideoAsync(id,default,jobs);
            Assert.Equal(MediaJobState.Queued,jobs.Snapshot().Single(j=>j.Id==cancelId).State);
            jobs.Cancel(cancelId);
            Assert.Equal(MediaJobState.Cancelled,(await jobs.CompletionFor(cancelId)!).State);
            Assert.Throws<ExportException>(()=>NativeLibrarySession.OpenPreparedDrag(cancelId,default,jobs));
            Assert.Equal(before.OrderBy(x=>x),Directory.Exists(ClipSharing.Folder)?Directory.EnumerateDirectories(ClipSharing.Folder,"share-*").OrderBy(x=>x):Enumerable.Empty<string>());
            release.TrySetResult();await gate.Completion;
            Guid preparedId=await session.PrepareDragVideoAsync(id,default,jobs);
            var done=await jobs.CompletionFor(preparedId)!.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(done.State==MediaJobState.Completed,$"Drag preparation: {done.State}: {done.Message}");Assert.Null(done.Message);Assert.True(done.CanReveal);Assert.False(done.CanRetry);
            string output=Assert.IsType<string>(done.Output);
            Assert.Equal(".mp4",Path.GetExtension(output));
            Assert.True(ClipSharing.OwnedSharePath(ClipSharing.Folder,output,Path.GetFileName(Path.GetDirectoryName(output)!)[6..]));
            var source=MediaSource.Capture(output);var outputHash=Hash(output);
            var info=await MediaInfo.ProbeAsync(output,localOnly:true);
            Assert.Equal((160,90),(info.Video!.Width,info.Video.Height));Assert.InRange(info.Duration,1.2,1.8);
            string journal=Path.Combine(AppProfile.LocalDirectory,"share-retention");
            string receipt=Path.Combine(journal,Path.GetFileName(Path.GetDirectoryName(output)!)[6..]+".json");
            string savedReceipt=File.ReadAllText(receipt);
            // No receipt, no FileDrop even though the job still has the file.
            File.Delete(receipt);
            Assert.Throws<ExportException>(()=>NativeLibrarySession.OpenPreparedDrag(preparedId,default,jobs));
            File.WriteAllText(receipt,savedReceipt);
            DateTimeOffset oldTime=DateTimeOffset.UtcNow.AddDays(-2);
            File.WriteAllText(receipt,JsonSerializer.Serialize(new {Path=output,Stamp=source.Stamp,UsedAt=oldTime}));
            // Protect every other fixture share in this test process; sweep only this output.
            var protectedPaths=Directory.EnumerateFiles(ClipSharing.Folder,"*",SearchOption.AllDirectories)
                .Where(p=>!SavedRecordingFolders.Paths.Equals(p,output)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            using(var offer=NativeLibrarySession.OpenPreparedDrag(preparedId,default,jobs))
            {
                using(var doc=JsonDocument.Parse(File.ReadAllText(receipt)))
                    Assert.True(doc.RootElement.GetProperty("UsedAt").GetDateTimeOffset()>oldTime.AddDays(1));
                Assert.Equal(DragDropEffects.None,offer.Offer((data,effects)=>{
                    Assert.Equal(DragDropEffects.Copy,effects);
                    Assert.Equal(output,Assert.Single(Assert.IsType<string[]>(data.GetData(DataFormats.FileDrop,false))));
                    using var mutation=MediaOwnership.Current.TryMutate(output);Assert.Null(mutation);
                    ClipSharing.SweepExpired(ClipSharing.Folder,journal,protectedPaths,()=>true,DateTimeOffset.UtcNow.AddDays(2));
                    Assert.True(File.Exists(output));Assert.True(File.Exists(receipt));
                    return DragDropEffects.None; // cancelled by the target
                },default));
            }
            Assert.Equal(source,MediaSource.Capture(output));Assert.Equal(outputHash,Hash(output));
            ClipSharing.SweepExpired(ClipSharing.Folder,journal,protectedPaths,()=>true,DateTimeOffset.UtcNow);
            Assert.True(File.Exists(output));
            // A stale publication receipt cannot authorize a substituted file.
            string backup=output+".fixture-backup";
            File.Move(output,backup);File.Copy(backup,output);
            try
            {
                Assert.Throws<ExportException>(()=>NativeLibrarySession.OpenPreparedDrag(preparedId,default,jobs));
                ClipSharing.SweepExpired(ClipSharing.Folder,journal,protectedPaths,()=>true,DateTimeOffset.UtcNow.AddDays(2));
                Assert.True(File.Exists(output));Assert.True(File.Exists(receipt));
            }
            finally{File.Delete(output);File.Move(backup,output);}
            Assert.Equal(outputHash,Hash(output));
            ClipSharing.SweepExpired(ClipSharing.Folder,journal,protectedPaths,()=>true,DateTimeOffset.UtcNow.AddDays(2));
            Assert.False(File.Exists(output));Assert.False(File.Exists(receipt));
            Assert.Single(Directory.EnumerateFiles(fixture.Root,"*.qclip"));
            Assert.Equal(1,(await session.PageAsync(0,"",true,false,"all","",default)).Total);
            foreach(var (path,pair) in original){Assert.Equal(pair.Item1,MediaSource.Capture(path));Assert.Equal(pair.Item2,Hash(path));}
        }
        finally
        {
            release.TrySetResult();await jobs.StopAsync();
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
        }
    });
}
