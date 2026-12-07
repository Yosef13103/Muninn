using System.Security.Cryptography;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.Tests;

[Collection("media")]
public sealed class LibraryMutationIsolationTests(MediaFixture media)
{
    [Theory]
    [InlineData("plan", false)]
    [InlineData("apply", false)]
    [InlineData("undo", false)]
    [InlineData("declined-purge", false)]
    [InlineData("inventory", false)]
    [InlineData("plan", true)]
    [InlineData("apply", true)]
    [InlineData("undo", true)]
    [InlineData("declined-purge", true)]
    [InlineData("inventory", true)]
    public async Task Unrelated_mutation_cannot_recover_retired_receipt(string action, bool exclude)
    {
        string key=Guid.NewGuid().ToString("N");
        string active=Directory.CreateDirectory(media.Out(key+"-active")).FullName;
        string retired=Directory.CreateDirectory(media.Out(key+"-retired")).FullName;
        string game=Directory.CreateDirectory(Path.Combine(retired,"Private")).FullName;
        string keep=Path.Combine(active,"keep.mkv"), original=Path.Combine(game,"original.mkv");
        await MediaFixture.WriteRemuxMkvAsync(keep);
        File.Copy(keep,original);
        string db=media.Out(key+".sqlite3");
        var catalog=new ReplaySegmentCatalog(media.Out(key+"-sources.sqlite3"));
        var settings=new AppSettings {ClipsFolder=active,AdditionalClipSources=[retired],EnableLibraryIndex=true};
        LibraryIndex Open()=>new(db,folderMoveCatalog:catalog,
            galleryReadScope:()=>GalleryReadScope.ForSettings(settings,()=>settings));
        var index=Open();
        Guid a=await index.RegisterRootAsync(active), b=await index.RegisterRootAsync(retired);
        await index.ReconcileAsync(a);await index.ReconcileAsync(b);
        var row=Assert.Single(await index.ReadGalleryAsync(a,null));
        var old=Assert.Single(await index.ReadGalleryAsync(b,null));
        var target=new ClipAnnotationTarget(keep,row.Stamp,row.Details){Source=MediaSource.Capture(keep).Stamp};
        var plan=await index.PlanPhysicalFolderTagsAsync([target],"New",settings,default);
        var source=MediaSource.Capture(original);
        string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(original)));
        string retained=ReplayStorageJournal.AllocateManaged(retired,original);
        new ReplayStorageJournal(new LibraryDatabase(db),catalog).Apply(
            new(old.Details.IndexId!.Value,true,[new(retired,source,retained,hash)]),default);
        string receipt=db+".replay-storage.json";
        var receiptStamp=MediaSource.Capture(receipt);
        var receiptHash=SHA256.HashData(File.ReadAllBytes(receipt));
        if(exclude)settings.LibraryExclusions=["Private"];else settings.AdditionalClipSources=[];
        index=Open();
        var error=await Record.ExceptionAsync(async()=>
        {
            switch(action)
            {
                case "plan": await index.PlanPhysicalFolderTagsAsync([target],"New",settings,default);break;
                case "apply": await index.ApplyPhysicalFolderTagsAsync([target],"New",plan,()=>settings,default);break;
                case "undo": await index.UndoReplayUnionAsync(settings,default);break;
                case "declined-purge": await index.PurgeCombinedOriginalsAsync(Guid.NewGuid(),settings,false,default);break;
                case "inventory": await index.RemuxInventoryAsync(settings,default);break;
            }
        });
        Assert.True(File.Exists(receipt),"Unrelated operation retired an unauthorized receipt.");
        receiptStamp.Verify();
        Assert.Equal(receiptHash,SHA256.HashData(File.ReadAllBytes(receipt)));
        Assert.False(File.Exists(original));
        (source with {Path=retained}).Verify();
        Assert.Equal(hash,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(retained))));
        Assert.True(File.Exists(keep));
        Assert.False(File.Exists(plan[0].Destination));
        if(action!="inventory")Assert.IsType<LibraryConflictException>(error);
        settings.AdditionalClipSources=[retired];settings.LibraryExclusions=[];
        var restored=Assert.Single(await Open().ReadGalleryAsync(b,null));
        Assert.False(File.Exists(receipt));source.Verify();
        Assert.Equal(old.Details.IndexId,restored.Details.IndexId);
        Assert.Equal(hash,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(original))));
        Assert.Equal(1,await Open().ApplyPhysicalFolderTagsAsync([target],"New",plan,()=>settings,default));
        Assert.Equal(row.Details.IndexId,Assert.Single(await Open().ReadGalleryAsync(a,null)).Details.IndexId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Admitted_folder_move_rolls_back_after_policy_changes(bool exclude)
    {
        string key=Guid.NewGuid().ToString("N");
        string active=Directory.CreateDirectory(media.Out(key+"-active")).FullName;
        string retired=Directory.CreateDirectory(media.Out(key+"-retired")).FullName;
        string game=Directory.CreateDirectory(Path.Combine(retired,"Game")).FullName;
        string original=Path.Combine(game,"original.mkv");
        await MediaFixture.WriteRemuxMkvAsync(original);
        var source=MediaSource.Capture(original);
        string db=media.Out(key+".sqlite3");
        var settings=new AppSettings{ClipsFolder=active,AdditionalClipSources=[retired],EnableLibraryIndex=true};
        var catalog=new ReplaySegmentCatalog(media.Out(key+"-sources.sqlite3"));
        LibraryIndex Open()=>new(db,folderMoveCatalog:catalog, galleryReadScope:()=>GalleryReadScope.ForSettings(settings,()=>settings));
        var index=Open();
        Guid id=await index.RegisterRootAsync(retired);await index.ReconcileAsync(id);
        var row=Assert.Single(await index.ReadGalleryAsync(id,null));
        var target=new ClipAnnotationTarget(original,row.Stamp,row.Details){Source=source.Stamp};
        var plan=await index.PlanPhysicalFolderTagsAsync([target],"New",settings,default);
        bool placed=false;
        await Assert.ThrowsAsync<LibraryConflictException>(()=>index.ApplyPhysicalFolderTagsAsync([target],"New",plan,()=>settings,default,()=>{
            placed=File.Exists(plan[0].Destination)&&!File.Exists(original);
            if(exclude)settings.LibraryExclusions=["Game"];else settings.AdditionalClipSources=[];
        }));
        Assert.True(placed);source.Verify();Assert.False(File.Exists(plan[0].Destination));
        Assert.False(index.ReplayStoragePending);
        settings.AdditionalClipSources=[retired];settings.LibraryExclusions=[];
        Assert.Equal(row.Details.IndexId,Assert.Single(await Open().ReadGalleryAsync(id,null)).Details.IndexId);
    }
    [Fact]
    public async Task Receipt_owner_cannot_recover_a_replaced_receipt()
    {
        string key=Guid.NewGuid().ToString("N");
        string root=Directory.CreateDirectory(media.Out(key+"-owned")).FullName;
        string original=Path.Combine(root,"original.mkv"), other=Path.Combine(root,"other.mkv");
        await MediaFixture.WriteRemuxMkvAsync(original);File.Copy(original,other);
        var source=MediaSource.Capture(original);var second=MediaSource.Capture(other);
        string db=media.Out(key+".sqlite3");
        var index=new LibraryIndex(db);
        var rootId=await index.RegisterRootAsync(root);await index.ReconcileAsync(rootId);
        var rows=await index.ReadGalleryAsync(rootId,null);
        var owner=new ReplayStorageJournal(new LibraryDatabase(db));
        var fresh=new ReplayStorageJournal(new LibraryDatabase(db));
        string retained=ReplayStorageJournal.AllocateManaged(root,original), otherRetained=ReplayStorageJournal.AllocateManaged(root,other);
        owner.Apply(new(rows.Single(r=>r.Path==original).Details.IndexId!.Value,true,[new(root,source,retained)]),default);
        fresh.RecoverIfPending();source.Verify();
        fresh.Apply(new(rows.Single(r=>r.Path==other).Details.IndexId!.Value,true,[new(root,second,otherRetained)]),default);
        var receipt=MediaSource.Capture(db+".replay-storage.json");
        Assert.Throws<LibraryConflictException>(()=>owner.RecoverOwnedIfPending());
        receipt.Verify();Assert.False(File.Exists(other));(second with {Path=otherRetained}).Verify();
        fresh.RecoverOwnedIfPending();second.Verify();Assert.False(fresh.Pending);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mixed_root_union_undo_and_purge_require_every_retained_source(bool exclude)
    {
        string key=Guid.NewGuid().ToString("N");
        string active=Directory.CreateDirectory(media.Out(key+"-active")).FullName;
        string retired=Directory.CreateDirectory(media.Out(key+"-retired")).FullName;
        string game=Directory.CreateDirectory(Path.Combine(retired,"Private")).FullName;
        string master=media.Out(key+"-master.mp4");
        await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=96x64:rate=30:duration=9",
            "-f","lavfi","-i","sine=frequency=439:sample_rate=48000:duration=9",
            "-map","0:v","-map","1:a","-metadata:s:a:0","handler_name=Muninn Full Mix",
            "-c:a","aac","-aac_pns","0","-c:v","libx264","-profile:v","high","-g","30",
            "-sc_threshold","0","-bf","0","-threads","2","-video_track_timescale","30",master]);
        string db=media.Out(key+".sqlite3");
        var catalog=new ReplaySegmentCatalog(media.Out(key+"-sources.sqlite3"));
        var session=Guid.NewGuid();
        string Save(string folder,long first,long last)
        {
            string staged=ClipNaming.ReserveStagingPath(folder,".mkv");
            var span=ReplayOverlapMediaTests.Snapshot(master,staged,first,last);
            var receipt=new ReplaySaveReceipt(staged,"Fixture",session,15,null,TimeSpan.Zero,
                TimeSpan.FromTicks(span.First*10),TimeSpan.FromTicks(span.Last*10),17,17,
                DateTimeOffset.UnixEpoch.AddTicks(span.First*10),[]){VideoOutput=new(96,64,30)};
            CaptureEngine.ProofOwnership ownership;
            using(var handle=File.OpenHandle(SharedReplayStore.ProofPath(staged),FileMode.Open,FileAccess.Read,FileShare.Read))
                Assert.True(StandardReplayPublication.TryDescribeCreatedProof(handle,out ownership));
            string result=StandardReplayPublication.Publish(receipt,folder,"replay",()=>true,new object(),catalog,ownership);
            ClipDetailsStore.Write(result,new(receipt.CapturedAt!.Value,receipt.Game){RecordingSessionId=session});
            return result;
        }
        string[] paths=[Save(active,1,4_043_000),Save(game,2_043_000,6_043_000)];
        var stamps=paths.Select(MediaSource.Capture).ToArray();
        var hashes=paths.Select(p=>SHA256.HashData(File.ReadAllBytes(p))).ToArray();
        var settings=new AppSettings{ClipsFolder=active,AdditionalClipSources=[retired],EnableLibraryIndex=true,CombinedOriginalRetentionDays=-1};
        LibraryIndex Open()=>new(db,folderMoveCatalog:catalog,galleryReadScope:()=>GalleryReadScope.ForSettings(settings,()=>settings));
        var index=Open();
        Guid a=await index.RegisterRootAsync(active),b=await index.RegisterRootAsync(retired);
        await index.ReconcileAsync(a);await index.ReconcileAsync(b);
        var ids=(await index.ReadGalleryAsync(null,null)).ToDictionary(r=>r.Path,r=>r.Details.IndexId);
        var service=new ReplayOverlapService(index,catalog);
        var group=Assert.Single(await service.FindAsync(paths,default));
        var union=await service.CombineAsync(group,settings,60,default);
        var kept=await index.ReadRetainedReplayInputsAsync(union,default);
        Assert.Equal(2,kept.Count);
        foreach(var source in kept.Values)source.Verify();
        var proofPaths=group.Clips.SelectMany(c=>c.PacketSources!).Select(p=>p.Proof).Distinct().ToArray();
        Assert.NotEmpty(proofPaths);
        var proofHashes=proofPaths.Select(p=>SHA256.HashData(File.ReadAllBytes(p.Path))).ToArray();
        if(exclude)settings.LibraryExclusions=["Private"];else settings.AdditionalClipSources=[];
        index=Open();
        await Assert.ThrowsAsync<LibraryConflictException>(()=>index.ReadRetainedReplayInputsAsync(union,default));
        await Assert.ThrowsAsync<LibraryConflictException>(()=>index.UndoReplayUnionAsync(settings,default,union));
        await Assert.ThrowsAsync<LibraryConflictException>(()=>index.PurgeCombinedOriginalsAsync(union,settings,true,default));
        foreach(var source in kept.Values)source.Verify();
        Assert.All(paths,p=>Assert.False(File.Exists(p)));
        Assert.False(index.ReplayStoragePending);
        settings.AdditionalClipSources=[retired];settings.LibraryExclusions=[];
        Assert.True(await Open().UndoReplayUnionAsync(settings,default,union));
        var restored=await Open().ReadGalleryAsync(null,null);
        for(int i=0;i<paths.Length;i++)
        {
            stamps[i].Verify();Assert.Equal(hashes[i],SHA256.HashData(File.ReadAllBytes(paths[i])));
            Assert.Equal(ids[paths[i]],Assert.Single(restored.Where(r=>r.Path==paths[i])).Details.IndexId);
        }
        for(int i=0;i<proofPaths.Length;i++)
        {
            proofPaths[i].Verify();
            Assert.Equal(proofHashes[i],SHA256.HashData(File.ReadAllBytes(proofPaths[i].Path)));
        }
        Assert.Single(await new ReplayOverlapService(Open(),catalog).FindAsync(paths,default));
    }

}
