using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.NativeUi;
using Muninn.Recording;
using Muninn.Web;
using System.Runtime.InteropServices;

namespace Muninn.Tests;

// The source reconciliation fixture temporarily replaces process-wide library settings.
[Collection("Exclusive profile settings")]
public sealed class BetaLibraryPresentationTests
{
    [Fact]
    public void Standalone_montage_is_intentionally_unreleased()=>Assert.False(BetaLibraryPresentation.MontageAvailable);

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string link,string existing,IntPtr security);

    [Fact]
    public async Task Changed_sources_reconcile_before_any_gallery_page_with_stable_remaining_ids_and_index_activity()
    {
        Assert.True(AppSettings.SaveDisabled);
        using var root=new Scratch("beta-source-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        try
        {
            string a=root.CreateSubdirectory("a").FullName,b=root.CreateSubdirectory("b").FullName;
            string first=Path.Combine(a,"first.mp4"),second=Path.Combine(b,"second.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","color=c=red:s=160x90:r=10","-t","1","-an","-c:v","libx264","-threads","1",first]);
            File.Copy(first,second);
            var aHash=System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(first));
            var bHash=System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(second));
            settings.ClipsFolder=a;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            var history=new ShellActivityHistory();
            var service=LibraryPageService.ForPersonalLibrary(new SessionMediaRegistry(),reconcileOnFirstLoad:true,indexActivity:new LibraryIndexActivity(history.RecordIndex));
            var query=new LibraryPageQuery(0,100,"",true,false);
            var before=Assert.Single((await service.PageAsync(query,0,default)).Items);
            settings.ClipsFolder=b;settings.AdditionalClipSources=[a];
            await service.RefreshFromDiskAsync(default);
            // Read the index directly, before requesting a Gallery page or summary.
            var indexed=await PersonalLibrary.Current.ReadIndexedClipsAsync(default,folders:[a,b],exclusions:[]);
            Assert.Equal(2,indexed!.Count);
            Assert.Empty(history.Snapshot(ShellEventFilter.Indexing)); // completed passes are not recorded; only an incomplete one is
            var after=(await service.PageAsync(query,1,default)).Items;
            Assert.Equal(before.Id,after.Single(c=>c.Title=="first").Id);
            Assert.Contains(after,c=>c.Title=="second");
            Assert.Equal(aHash,System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(first)));
            Assert.Equal(bHash,System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(second)));
        }
        finally{(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;}
    }

    [Fact]
    public async Task Indexed_game_facets_sort_all_six_ways_and_keep_distinct_ids_and_new_lifecycle()
    {
        using var root=new Scratch("beta-games-");
        var when=DateTimeOffset.Now;
        string metadata=root.CreateSubdirectory("details").FullName;
        var index=new LibraryIndex(Path.Combine(root.FullName,"index.db"),metadata,_=>new ClipHeader(1,null));
        string media=root.CreateSubdirectory("media").FullName;
        foreach(var name in new[]{"a","b","c","d"})
        {
            string path=Path.Combine(media,name+".mp4");File.WriteAllBytes(path,[1,2,3]);
            var file=new FileInfo(path);
            var details=new ClipDetails(when.AddDays(name=="a"?-5:name=="b"?-1:name=="c"?-3:0),name=="c"?"Zeta":"Alpha")
            {GameId=name=="d"?"steam:3":name=="c"?"steam:2":"steam:1"};
            string key=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
            File.WriteAllText(Path.Combine(metadata,key+".json"),System.Text.Json.JsonSerializer.Serialize(new
            {CreatedTicks=file.CreationTimeUtc.Ticks,ModifiedTicks=file.LastWriteTimeUtc.Ticks,Length=file.Length,Details=details}));
        }
        var id=await index.RegisterRootAsync(media);await index.ReconcileAsync(id);
        var rows=await index.ReadGalleryAsync(id,null);
        var clips=PersonalLibrary.MaterializeIndexedClips(rows,default,null,[media],[]);
        var service=new LibraryPageService(_=>Task.FromResult(new LibrarySnapshot(clips,1)),()=>1,c=>MediaSource.Capture(c.Path),new SessionMediaRegistry(),()=>[media]);
        var summary=await service.SummaryAsync(default);
        Assert.Equal(3,summary.NativeGames.Length);
        string[] Sort(int n)=>BetaLibraryPresentation.SortGames(summary.NativeGames.Reverse(),n).Select(g=>g.GameId!).ToArray();
        Assert.Equal(new[]{"steam:1","steam:3","steam:2"},Sort(0));
        Assert.Equal(new[]{"steam:2","steam:1","steam:3"},Sort(1));
        Assert.Equal(new[]{"steam:3","steam:1","steam:2"},Sort(2));
        Assert.Equal(new[]{"steam:1","steam:2","steam:3"},Sort(3));
        Assert.Equal(new[]{"steam:1","steam:3","steam:2"},Sort(4));
        Assert.Equal(new[]{"steam:3","steam:2","steam:1"},Sort(5));
        Assert.Equal(summary.NewBadgeIds.Order(),summary.NativeGames.SelectMany(g=>g.NewIds).Order());
        var page=await service.PageAsync(new(0,100,"",true,false),0,default);
        Assert.Equal("Alpha, Zeta",BetaLibraryPresentation.DateGames(page.Items));
    }

    [Fact]
    public async Task Gallery_pages_order_recorded_endpoints_not_first_keyframes_and_keep_exact_ties_stable()
    {
        using var root=new Scratch("beta-endpoint-order-");
        var start=new DateTimeOffset(2026,12,4,12,0,0,TimeSpan.Zero);
        var session=Guid.NewGuid();
        ClipItem Clip(string name,int startSeconds,double duration,Guid? recording,Guid id)
        {
            var path=Path.Combine(root.FullName,name+".mp4");
            File.WriteAllBytes(path,[1,2,3]);
            return new(new FileInfo(path),new ClipDetails(start.AddSeconds(startSeconds),"Game",name)
                {RecordingSessionId=recording,IndexId=id},new ClipHeader(duration,null));
        }
        var later=Clip("later",0,65,session,Guid.NewGuid());
        var earlier=Clip("earlier",5,40,session,Guid.NewGuid());
        var tie=Clip("tie",0,65,session,Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var imported=Clip("import",30,3600,null,Guid.NewGuid());
        ClipItem[] clips=[earlier,imported,tie,later];
        var service=new LibraryPageService(_=>Task.FromResult(new LibrarySnapshot(clips,1)),()=>1,c=>MediaSource.Capture(c.Path),new SessionMediaRegistry(),()=>[root.FullName]);
        var newest=(await service.PageAsync(new(0,100,"",true,false),0,default)).Items;
        Assert.Equal(new[]{"later","tie","earlier","import"},newest.Select(c=>c.Title));
        var oldest=(await service.PageAsync(new(0,100,"",false,false),0,default)).Items;
        Assert.Equal(newest.Select(c=>c.Title).Reverse(),oldest.Select(c=>c.Title));
        service.Invalidate();Array.Reverse(clips);
        Assert.Equal(newest.Select(c=>c.Id),(await service.PageAsync(new(0,100,"",true,false),0,default)).Items.Select(c=>c.Id));
    }

    [Fact]
    public async Task Trash_filters_use_receipt_metadata_and_do_not_change_restore_or_purge_authority()
    {
        using var root=new Scratch("beta-trash-");
        string clips=root.CreateSubdirectory("clips").FullName;
        var journal=new NativeTrashJournal(Path.Combine(root.FullName,"receipts"),_=>clips);
        var now=DateTimeOffset.Now;
        async Task<NativeTrashJournal.Receipt> Move(string name,string game,bool favorite)
        {
            string path=Path.Combine(clips,name+".mp4");File.WriteAllText(path,"fixture "+name);
            var details=new ClipDetails(now,game,name) with{IndexId=Guid.NewGuid(),IsFavorite=favorite,Tags=["Ranked"]};
            return await journal.MoveAsync(Guid.NewGuid(),MediaSource.Capture(path),details,_=>true,(_,_,_,_)=>Task.CompletedTask,default);
        }
        var first=await Move("First","A",true);var second=await Move("Second","B",false);
        var inventory=journal.Inventory(_=>true,default);
        var chosen=Assert.Single(BetaLibraryPresentation.FilterTrash(inventory,"ranked","A","Today",TrashOrder.Newest,true,DateTime.Today));
        Assert.Equal(first.Id,chosen.Id);Assert.True(chosen.Favorite);Assert.True(chosen.CanRestore);
        Assert.NotNull(chosen.AccountingSource);
        Assert.Empty(BetaLibraryPresentation.FilterTrash(inventory,"","A","Yesterday",TrashOrder.Newest,false,DateTime.Today));
        Assert.Equal(2,BetaLibraryPresentation.FilterTrash(inventory,"",null,"All dates",TrashOrder.Oldest,false,DateTime.Today).Length);
        await journal.RestoreAsync(chosen.Id,_=>true,(_,_,_,_,_)=>Task.CompletedTask,default);
        Assert.True(File.Exists(first.Original));Assert.True(File.Exists(second.Retained));
        Assert.Equal(second.Id,Assert.Single(journal.Inventory(_=>true,default)).Id);
    }

    [Fact]
    public void Detailed_volume_counts_each_identity_once_across_pool_replacement_and_trash()
    {
        using var root=new Scratch("beta-disk-");
        var pool=Directory.CreateDirectory(SharedReplayManifest.Pool(root.FullName)).FullName;
        string clip=Path.Combine(root.FullName,"clip.mp4"),alias=Path.Combine(pool,"alias.mkv"),
            shared=Path.Combine(pool,"shared.mkv"),replacement=Path.Combine(root.FullName,"replace.bak"),
            trash=Path.Combine(root.FullName,"trash.bak"),trashAlias=Path.Combine(root.FullName,"trash-alias.bak");
        foreach(var p in new[]{clip,shared,replacement,trash})File.WriteAllBytes(p,new byte[8192]);
        Assert.True(CreateHardLinkW(alias,clip,IntPtr.Zero));Assert.True(CreateHardLinkW(trashAlias,replacement,IntPtr.Zero));
        long Alloc(string p){using var handle=LibraryFiles.OpenMedia(p);return NativeVolumeStorage.ReadAllocation(handle)!.Value;}
        var result=NativeStorageAccounting.Measure([clip],[root.FullName],()=>8192,default,
            destination:root.FullName,replacements:[MediaSource.Capture(replacement)],deleted:[MediaSource.Capture(trashAlias),MediaSource.Capture(trash)]);
        var disk=Assert.IsType<BetaDiskUsage>(result.Disk);
        Assert.True(disk.Attributed);Assert.Equal(Alloc(clip)+Alloc(shared),disk.Clips);
        Assert.Equal(Alloc(replacement),disk.Replaced);Assert.Equal(Alloc(trash),disk.Deleted);
        Assert.Equal(disk.Volume.TotalBytes,disk.Clips+disk.Replaced+disk.Deleted+disk.Other+disk.Volume.FreeBytes);
        Assert.Equal(1,disk.Fractions().Sum(),8);
        var stale=MediaSource.Capture(trash);File.AppendAllText(trash,"changed");
        var partial=NativeStorageAccounting.Measure([clip],[root.FullName],()=>0,default,
            destination:root.FullName,deleted:[stale]).Disk!;
        Assert.False(partial.Attributed);Assert.Null(partial.Other);
        Assert.Equal(new[]{0d,0d,0d},partial.Fractions().Take(3));
    }
    private sealed class Scratch(string prefix):IDisposable
    {
        private readonly DirectoryInfo dir=Directory.CreateTempSubdirectory(prefix);
        internal string FullName=>dir.FullName;
        internal DirectoryInfo CreateSubdirectory(string name)=>dir.CreateSubdirectory(name);
        public void Dispose()=>dir.Delete(true);
    }
}
