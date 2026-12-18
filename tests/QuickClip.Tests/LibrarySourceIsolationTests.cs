using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Recording;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("Exclusive profile settings")]
public sealed class LibrarySourceIsolationTests
{
    [Fact]
    public async Task Retained_root_events_refresh_real_gallery_and_removed_root_stays_private()
    {
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("x5-watch-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        try
        {
            string active=scratch.CreateSubdirectory("Active").FullName;
            string retained=scratch.CreateSubdirectory("Retained").FullName;
            string game=Directory.CreateDirectory(Path.Combine(retained,"Game")).FullName;
            string ignored=Directory.CreateDirectory(Path.Combine(retained,"Excluded")).FullName;
            string seed=Path.Combine(scratch.FullName,"seed.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1","-an","-c:v","libx264","-threads","1",seed]);
            for(int i=0;i<351;i++)
            {
                string file=Path.Combine(active,$"clip-{i:D3}.mp4");
                File.Copy(seed,file);
                File.SetLastWriteTimeUtc(file,new DateTime(2024,1,1,0,0,0,DateTimeKind.Utc).AddMinutes(i));
            }
            string original=Path.Combine(game,"original.mp4");
            File.Copy(seed,original);
            settings.ClipsFolder=active;settings.AdditionalClipSources=[retained];settings.LibraryExclusions=["Excluded"];settings.EnableLibraryIndex=true;
            var library=LibraryPageService.ForPersonalLibrary(new SessionMediaRegistry(),reconcileOnFirstLoad:true);
            var first=await library.PageAsync(new(0,100,"",true,false),0,default);
            Assert.Equal(352,first.Total);
            var keep=Assert.Single((await library.PageAsync(new(0,100,"clip-000",true,false),0,default)).Items);
            var before=Assert.Single((await library.PageAsync(new(0,100,"original",true,false),0,default)).Items);
            var events=System.Threading.Channels.Channel.CreateUnbounded<string[]?>();
            using var watcher=new NativeGalleryWatcher(active,()=>settings.LibraryExclusions??[],scope=>events.Writer.TryWrite(scope));
            string renamed=Path.Combine(game,"renamed.mp4");
            File.Move(original,renamed);
            File.Copy(seed,Path.Combine(ignored,"private.mp4"));
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var batch=await events.Reader.ReadAsync(timeout.Token);
            Assert.Equal(new[]{original,renamed}.Order(),batch!.Order());
            await library.RefreshFromDiskAsync(batch,timeout.Token);
            var after=Assert.Single((await library.PageAsync(new(0,100,"renamed",true,false),0,timeout.Token)).Items);
            Assert.Equal(before.IndexId,after.IndexId);
            Assert.Equal(keep.Id,Assert.Single((await library.PageAsync(new(0,100,"clip-000",true,false),0,timeout.Token)).Items).Id);
            Assert.Equal(352,(await library.SummaryAsync(timeout.Token)).Total);
            // Remove without a manual reload. The existing session must stop
            // exposing the old root immediately, including cached counts.
            settings.AdditionalClipSources=[];
            Assert.Equal(351,(await library.SummaryAsync(timeout.Token)).Total);
            File.Copy(seed,Path.Combine(game,"private-after-remove.mp4"));
            using(var quiet=new CancellationTokenSource(TimeSpan.FromMilliseconds(900)))
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async()=>await events.Reader.ReadAsync(quiet.Token));
            // Reopen the watcher as the unchanged window does on a policy change.
            watcher.Dispose();
            settings.AdditionalClipSources=[retained];
            using var restarted=new NativeGalleryWatcher(active,()=>settings.LibraryExclusions??[],scope=>events.Writer.TryWrite(scope));
            await library.RefreshFromDiskAsync(timeout.Token);
            Assert.Equal(353,(await library.SummaryAsync(timeout.Token)).Total);
            Assert.Equal(before.IndexId,Assert.Single((await library.PageAsync(new(0,100,"renamed",true,false),0,timeout.Token)).Items).IndexId);
            File.Delete(renamed);
            batch=await events.Reader.ReadAsync(timeout.Token);
            await library.RefreshFromDiskAsync(batch,timeout.Token);
            Assert.Equal(352,(await library.SummaryAsync(timeout.Token)).Total);
            Assert.Empty((await library.PageAsync(new(0,100,"renamed",true,false),0,timeout.Token)).Items);
        }
        finally
        {
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    }

    [Fact]
    public async Task Scoped_gallery_read_never_recovers_a_removed_roots_pending_rename()
    {
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("x5-recovery-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        string? pendingPath=null;
        ReplayStorageJournal? journal=null;
        try
        {
            string active=scratch.CreateSubdirectory("Active").FullName;
            string retired=scratch.CreateSubdirectory("Retired").FullName;
            string original=Path.Combine(retired,"original.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","color=c=blue:s=160x90:r=10","-t","1","-an","-c:v","libx264","-threads","1",original]);
            File.Copy(original,Path.Combine(active,"keep.mp4"));
            settings.ClipsFolder=active;settings.AdditionalClipSources=[retired];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            var index=LibraryIndex.ForCurrentProfile();
            var oldId=await index.RegisterRootAsync(retired);
            await index.ReconcileAsync(oldId);
            var activeId=await index.RegisterRootAsync(active);
            await index.ReconcileAsync(activeId);
            var row=Assert.Single(await index.ReadGalleryAsync(oldId,null));
            var source=MediaSource.Capture(original);
            string retained=ReplayStorageJournal.AllocateManaged(retired,original);
            string db=Path.Combine(AppProfile.LocalDirectory,"library","clips.sqlite3");
            pendingPath=db+".replay-storage.json";
            journal=new(new LibraryDatabase(db));
            journal.Apply(new(row.Details.IndexId!.Value,true,[new(retired,source,retained)]),default);
            Assert.False(File.Exists(original));Assert.True(journal.Pending);
            settings.AdditionalClipSources=[];
            // A normal Gallery read cannot authorize even a valid rollback on
            // a removed root. Fail closed, preserving the actual intent.
            var blocked=await Record.ExceptionAsync(()=>PersonalLibrary.Current.ReadIndexedClipsAsync(default,folders:[active],exclusions:[]));
            Assert.IsType<LibraryConflictException>(blocked);
            Assert.True(journal.Pending);Assert.False(File.Exists(original));
            (source with {Path=retained}).Verify();
            settings.AdditionalClipSources=[retired];
            var restored=await PersonalLibrary.Current.ReadIndexedClipsAsync(default,folders:[active,retired],exclusions:[]);
            Assert.False(journal.Pending);source.Verify();
            Assert.Equal(row.Details.IndexId,Assert.Single(restored,c=>c.Path==original).Details.IndexId);
        }
        finally
        {
            // Fixture cleanup only, including the deliberately interrupted transaction.
            if(journal?.Pending==true)journal.RecoverIfPending();
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    }
}
