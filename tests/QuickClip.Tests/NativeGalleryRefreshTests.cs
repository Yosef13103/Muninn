using QuickClip.Web;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.NativeUi;

namespace QuickClip.Tests;

[Collection("media")]
public sealed class NativeGalleryRefreshTests(MediaFixture media)
{
    [Fact]
    public async Task Explicit_reload_reconciles_external_add_delete_and_replace()
    {
        var dir=Directory.CreateTempSubdirectory("muninn-reload-");
        var s=AppSettings.Current;
        var previous=(s.ClipsFolder,s.AdditionalClipSources,s.LibraryExclusions,s.EnableLibraryIndex);
        try
        {
            s.ClipsFolder=dir.FullName;s.AdditionalClipSources=[];s.LibraryExclusions=[];s.EnableLibraryIndex=true;
            string keep=Path.Combine(dir.FullName,"keep.mp4"),changed=Path.Combine(dir.FullName,"changed.mp4"),gone=Path.Combine(dir.FullName,"gone.mp4"),added=Path.Combine(dir.FullName,"added.mp4");
            foreach(var p in new[]{keep,changed,gone})File.Copy(media.TwoTracks,p);
            var history=new ShellActivityHistory();
            var activity=new LibraryIndexActivity(history.RecordIndex);
            var service=LibraryPageService.ForPersonalLibrary(new SessionMediaRegistry(),reconcileOnFirstLoad:true,indexActivity:activity);
            var query=new LibraryPageQuery(0,100,"",true,false);
            async Task<ClipDto[]> Read()=> (await service.PageAsync(query,0,default)).Items;
            var first=await Read();Assert.Equal(3,first.Length);
            Assert.Null(activity.Current);
            Assert.Equal(ShellEventOutcome.Succeeded,Assert.Single(history.Snapshot(ShellEventFilter.Indexing)).Outcome);
            var kept=first.Single(x=>x.Title=="keep");var old=first.Single(x=>x.Title=="changed");
            File.Copy(media.TwoTracks,added);File.Delete(gone);File.SetLastWriteTimeUtc(changed,DateTime.UtcNow.AddMinutes(-10));
            await service.RefreshFromDiskAsync(default);
            var second=await Read();
            Assert.Equal(new[]{"added","changed","keep"},second.Select(x=>x.Title).Order().ToArray());
            Assert.Equal(kept.Id,second.Single(x=>x.Title=="keep").Id);
            Assert.NotEqual(old.Id,second.Single(x=>x.Title=="changed").Id);
            await service.RefreshFromDiskAsync(default);var third=await Read();
            Assert.Equal(second.Select(x=>x.Id).Order(),third.Select(x=>x.Id).Order());
            Assert.Equal(3,history.Snapshot(ShellEventFilter.Indexing).Length);
            Assert.All(history.Snapshot(ShellEventFilter.Indexing),e=>Assert.Equal(ShellEventOutcome.Succeeded,e.Outcome));
            Assert.Null(activity.Current);
        }
        finally
        {
            (s.ClipsFolder,s.AdditionalClipSources,s.LibraryExclusions,s.EnableLibraryIndex)=previous;
            dir.Delete(true);
        }
    }
}
