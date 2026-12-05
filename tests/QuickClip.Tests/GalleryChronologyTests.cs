using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("media")]
public sealed class GalleryChronologyTests(MediaFixture media)
{
    [Fact]
    public async Task Capture_order_survives_delayed_publication_remux_reverse_ties_filters_and_reopen()
    {
        var name=Guid.NewGuid().ToString("N")[..8];
        var root=Directory.CreateDirectory(media.Out("order-"+name)).FullName;
        var db=media.Out("order-"+name+".sqlite3");
        var detailsDir=Path.Combine(AppProfile.LocalDirectory,"clip-details");
        var index=new LibraryIndex(db,detailsDir);
        var rootId=await index.RegisterRootAsync(root);
        var settings=new AppSettings{ClipsFolder=root};
        var catalog=new ReplaySegmentCatalog(media.Out("order-proof-"+name+".sqlite3"));
        var now=new DateTimeOffset(2026,11,30,12,0,0,TimeSpan.Zero);
        var fixtures=new (string Name,DateTimeOffset Capture,string Game,bool Favorite)[]
        {
            ("a",now.AddMinutes(-3),"A",true),
            ("z",now.AddMinutes(-3).ToOffset(TimeSpan.FromHours(3)),"A",true),
            ("m",now.AddMinutes(-1),"B",false),
            ("b",now.AddMinutes(-4),"A",true)
        };
        var ids=new Dictionary<string,Guid>();
        long revision=0;
        var registry=new SessionMediaRegistry();
        var service=new LibraryPageService(async ct=>new LibrarySnapshot(
            PersonalLibrary.MaterializeIndexedClips(await index.ReadGalleryAsync(rootId,null,ct),ct,null,[root],[]),revision),
            ()=>revision,c=>MediaSource.Capture(c.Path),registry,()=>[root]);
        async Task Publish(int i)
        {
            var f=fixtures[i];
            string path=Path.Combine(root,f.Name+".mkv");
            await MediaFixture.WriteRemuxMkvAsync(path);
            File.SetCreationTimeUtc(path,now.AddMinutes(i).UtcDateTime);
            ClipDetailsStore.Write(path,new(f.Capture,f.Game,f.Name)
            {
                RecordingSessionId=Guid.NewGuid(), RecordedDurationSeconds=1
            });
            await index.ReconcileAsync(rootId);
            var row=Assert.Single(await index.ReadGalleryAsync(rootId,path));
            ids.Add(f.Name,row.Details.IndexId!.Value);
            if(f.Favorite)await index.SetFavoriteAsync(ids[f.Name],true);
            revision++;
        }
        Guid[] Expected(bool newest,bool filtered)
        {
            var selected=fixtures.Where(f=>ids.ContainsKey(f.Name)&&(!filtered||f.Game=="A"&&f.Favorite))
                .OrderBy(f=>f.Capture.UtcTicks).ThenBy(f=>ids[f.Name].ToString("N"),StringComparer.Ordinal)
                .Select(f=>ids[f.Name]).ToArray();
            return newest?selected.Reverse().ToArray():selected;
        }
        async Task Verify()
        {
            foreach(bool newest in new[]{true,false})
            foreach(bool filtered in new[]{false,true})
            {
                var expected=Expected(newest,filtered);
                var actual=new List<Guid>();
                var sql=new List<Guid>();
                for(int offset=0;offset<expected.Length+1;offset+=2)
                {
                    var page=await service.PageAsync(new(offset,2,"",newest,filtered,filtered?"game":"all",filtered?"A":""),revision,default);
                    Assert.Equal(expected.Length,page.Total);
                    foreach(var card in page.Items)
                    {
                        var id=card.IndexId!.Value;
                        Assert.Equal(fixtures.Single(f=>ids.GetValueOrDefault(f.Name)==id).Capture,card.CaptureInstant);
                        actual.Add(id);
                    }
                    var rows=await index.QueryClipsAsync(new(){RootId=rootId,Descending=newest,Offset=offset,Limit=2,
                        Availability=ClipAvailability.Available,Game=filtered?"A":null,Favorite=filtered?true:null},default);
                    sql.AddRange(rows.Select(r=>r.Id));
                }
                Assert.Equal(expected,actual);
                Assert.Equal(expected,sql);
            }
            Assert.Equal(Expected(true,false),(await index.ReadGalleryAsync(rootId,null)).Select(r=>r.Details.IndexId!.Value));
        }
        await Publish(2);await Publish(0);await Publish(1);
        await Verify();
        var before=await service.PageAsync(new(0,100,"",true,false),revision,default);
        await Publish(3);await Verify();
        var after=await service.PageAsync(new(0,100,"",true,false),revision,default);
        Assert.All(before.Items,c=>Assert.Equal(c.Id,after.Items.Single(a=>a.IndexId==c.IndexId).Id));
        var jobs=new MediaJobs(MediaOwnership.Current,()=>1);
        try
        {
            // Finish actual independent remux jobs in a deliberately nonchronological sequence.
            foreach(int i in new[]{0,2,3,1})
            {
                var plan=await index.PlanRemuxAsync(catalog,()=>settings,[ids[fixtures[i].Name]],default);
                Assert.Single(plan.Eligible);
                var results=new List<LibraryIndex.RemuxResult>();
                await foreach(var result in index.RemuxBatchAsync(plan,catalog,()=>settings,jobs,default))results.Add(result);
                var done=Assert.Single(results);
                Assert.True(done.Output!=null,done.Error);
                revision++;await Verify();
            }
            index=new LibraryIndex(db,detailsDir);await index.ReconcileAsync(rootId);revision++;await Verify();
            foreach(var restore in await index.RemuxInventoryAsync(settings,default))
            {
                Assert.True(restore.CanUndo);
                Assert.True(await index.RestoreRemuxAsync(Guid.ParseExact(restore.Id,"N"),()=>settings,default));
                revision++;await Verify();
            }
            index=new LibraryIndex(db,detailsDir);await index.ReconcileAsync(rootId);revision++;await Verify();
        }
        finally{await jobs.StopAsync();}
    }
}
