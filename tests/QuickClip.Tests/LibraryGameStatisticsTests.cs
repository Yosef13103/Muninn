using System.Runtime.InteropServices;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class LibraryGameStatisticsTests
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string link,string existing,IntPtr security);

    [Fact]
    public async Task Exact_game_statistics_and_page_use_real_shared_sources_without_merging_same_named_games()
    {
        var scratch=Directory.CreateTempSubdirectory("muninn-wave9-stats-");
        try
        {
            var root=scratch.CreateSubdirectory("clips").FullName;
            var detailsDir=scratch.CreateSubdirectory("details").FullName;
            var gameA=Directory.CreateDirectory(Path.Combine(root,"a")).FullName;
            var gameB=Directory.CreateDirectory(Path.Combine(root,"b")).FullName;
            var pool=Directory.CreateDirectory(SharedReplayManifest.Pool(root)).FullName;
            var shared=Path.Combine(pool,"real.mkv");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","2","-c:v","libx264","-threads","1",shared]);
            var backing=MediaSource.Capture(shared);
            var when=new DateTimeOffset(new DateTime(DateTime.Today.Year,DateTime.Today.Month,1,12,0,0));
            var slice=new SharedReplayManifest.Slice(Guid.NewGuid(),Path.GetRelativePath(root,shared).Replace('\\','/'),
                backing.Stamp.Identity!,backing.Stamp.Created,backing.Stamp.Modified,backing.Stamp.Bytes,0,2_000_000,0,2_000_000,160,90);
            var manifest=new SharedReplayManifest(1,Guid.NewGuid(),Guid.NewGuid(),1,when,"Same display",0,2_000_000,[slice]);
            var a=manifest.Publish(gameA,"one");
            var a2=(manifest with{Id=Guid.NewGuid()}).Publish(gameA,"two");
            var b=(manifest with{Id=Guid.NewGuid()}).Publish(gameB,"one");
            var ordinary=Path.Combine(gameA,"ordinary.mkv");File.Copy(shared,ordinary);
            var alias=Path.Combine(gameA,"alias.mkv");Assert.True(CreateHardLinkW(alias,ordinary,IntPtr.Zero));
            void Metadata(string path,string scope,DateTimeOffset captured)
            {
                var file=new FileInfo(path);
                string key=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
                File.WriteAllText(Path.Combine(detailsDir,key+".json"),System.Text.Json.JsonSerializer.Serialize(new
                {
                    CreatedTicks=file.CreationTimeUtc.Ticks,ModifiedTicks=file.LastWriteTimeUtc.Ticks,Length=file.Length,
                    Details=new ClipDetails(captured,"Same display"){GameId=scope}
                }));
            }
            Metadata(a,"steam:220",when);Metadata(a2,"steam:220",when);Metadata(ordinary,"steam:220",when.AddDays(1));Metadata(alias,"steam:220",when.AddDays(1));Metadata(b,"steam:400",when);
            var originals=new[]{shared,a,a2,b,ordinary,alias}.Select(MediaSource.Capture).ToArray();
            var hashes=originals.Select(x=>System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(x.Path))).ToArray();
            string db=Path.Combine(scratch.FullName,"index.db");
            var index=new LibraryIndex(db,detailsDir,_=>new ClipHeader(2,null));
            var rid=await index.RegisterRootAsync(root);await index.ReconcileAsync(rid);
            var reopened=new LibraryIndex(db,detailsDir,_=>new ClipHeader(2,null));
            var rows=await reopened.ReadGalleryAsync(rid,null);
            var clips=PersonalLibrary.MaterializeIndexedClips(rows,default,null,[root],[]);
            var service=new QuickClip.Web.LibraryPageService(_=>Task.FromResult(new QuickClip.Web.LibrarySnapshot(clips,1)),
                ()=>1,item=>MediaSource.Capture(item.Path),new QuickClip.Web.SessionMediaRegistry(),()=>[root]);
            var settings=new AppSettings{ClipsFolder=root};
            var first=await service.GameStatisticsAsync("steam:220",settings,true,default);
            var second=await service.GameStatisticsAsync("steam:400",settings,true,default);
            var merged=await service.GameStatisticsAsync("Same display",settings,false,default);
            long aManifests=new FileInfo(a).Length+new FileInfo(a2).Length,bManifest=new FileInfo(b).Length;
            long ordinaryBytes=new FileInfo(ordinary).Length,sharedBytes=backing.Stamp.Bytes;
            Assert.True(first.ByGameId);Assert.False(first.Partial);Assert.Equal(4,first.Count);
            Assert.Equal(2*sharedBytes+2*ordinaryBytes+aManifests,first.LogicalBytes);
            Assert.Equal(sharedBytes+ordinaryBytes+aManifests,first.UniqueBytes);
            Assert.False(second.Partial);Assert.Equal(1,second.Count);
            Assert.Equal(sharedBytes+bManifest,second.LogicalBytes);Assert.Equal(second.LogicalBytes,second.UniqueBytes);
            Assert.False(merged.ByGameId);Assert.Equal(5,merged.Count);
            Assert.Equal(first.LogicalBytes+second.LogicalBytes,merged.LogicalBytes);
            Assert.Equal(first.UniqueBytes+second.UniqueBytes-sharedBytes,merged.UniqueBytes);
            Assert.Equal(4,first.ThisMonth);Assert.Equal(4,first.ThisYear);
            Assert.Equal(when.AddDays(1).ToString("yyyy-MM-dd"),first.TopDay);Assert.Equal(2,first.TopDayCount);
            Assert.Equal(when.ToString("yyyy-MM"),first.TopMonth);Assert.Equal(4,first.TopMonthCount);
            var facets=QuickClip.Web.NativeDiskOrganization.Build(clips,[root],default);
            var folder=Assert.Single(facets,f=>f.Directory==gameA);
            var source=Assert.Single(facets,f=>f.Depth==0);
            var aStats=await service.DiskFolderStatisticsAsync(folder.Id,"physical-folder",settings,default);
            var allStats=await service.DiskFolderStatisticsAsync(source.Id,"disk-folder",settings,default);
            Assert.Equal("physical-folder",aStats.FolderKind);Assert.Equal(first.Count,aStats.Count);
            Assert.Equal(first.UniqueBytes,aStats.UniqueBytes);Assert.Equal(first.LogicalBytes,aStats.LogicalBytes);Assert.False(aStats.Partial);
            Assert.Equal("disk-folder",allStats.FolderKind);Assert.Equal(merged.Count,allStats.Count);
            Assert.Equal(merged.UniqueBytes,allStats.UniqueBytes);Assert.Equal(merged.LogicalBytes,allStats.LogicalBytes);Assert.False(allStats.Partial);
            Assert.Equal(first.Count,(await service.PageAsync(new(0,1,"",true,false,"game-id","steam:220"),1,default)).Total);
            Assert.Equal(second.Count,(await service.PageAsync(new(0,100,"",true,false,"game-id","steam:400"),1,default)).Total);
            for(int i=0;i<originals.Length;i++)
            {
                Assert.Equal(originals[i],MediaSource.Capture(originals[i].Path));
                Assert.Equal(hashes[i],System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(originals[i].Path)));
            }
            using var connection=new LibraryDatabase(db).Open();
            Assert.Equal("ok",LibraryDatabase.Scalar(connection,null,"PRAGMA quick_check;"));
            Assert.Null(LibraryDatabase.Scalar(connection,null,"PRAGMA foreign_key_check;"));
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public async Task Per_game_counts_and_full_backing_lengths_deduplicate_verified_sources()
    {
        var scratch=Directory.CreateTempSubdirectory("muninn-game-stats-");
        try
        {
            var root=scratch.CreateSubdirectory("clips").FullName;
            var game=Directory.CreateDirectory(Path.Combine(root,"Fixture")).FullName;
            var other=Directory.CreateDirectory(Path.Combine(root,"Other")).FullName;
            var ordinary=Path.Combine(game,"one.mp4");File.WriteAllBytes(ordinary,new byte[100]);
            Assert.True(CreateHardLinkW(Path.Combine(game,"alias.mp4"),ordinary,IntPtr.Zero));
            File.WriteAllBytes(Path.Combine(other,"other.mp4"),new byte[999]);
            var pool=Directory.CreateDirectory(SharedReplayManifest.Pool(root)).FullName;
            var path=Path.Combine(pool,"shared.mkv");File.WriteAllBytes(path,new byte[200]);
            var stamp=MediaSource.Capture(path).Stamp;
            var slice=new SharedReplayManifest.Slice(Guid.NewGuid(),Path.GetRelativePath(root,path).Replace('\\','/'),
                stamp.Identity!,stamp.Created,stamp.Modified,stamp.Bytes,0,2_000_000,0,2_000_000,1920,1080);
            var when=new DateTimeOffset(new DateTime(2026,11,10,12,0,0));
            var manifest=new SharedReplayManifest(1,Guid.NewGuid(),Guid.NewGuid(),1,when,"Fixture",0,2_000_000,[slice]);
            var a=manifest.Publish(game,"shared-a");
            var b=(manifest with{Id=Guid.NewGuid()}).Publish(game,"shared-b");
            var index=new LibraryIndex(Path.Combine(scratch.FullName,"index.db"),null,
                p=>new ClipHeader(2,SharedReplayManifest.IsManifest(p)?when:when.AddDays(1)));
            var rid=await index.RegisterRootAsync(root);await index.ReconcileAsync(rid);
            var rows=await index.ReadGalleryAsync(rid,null);
            var clips=PersonalLibrary.MaterializeIndexedClips(rows,default,null,[root],[]);
            var settings=new AppSettings{ClipsFolder=root};
            var result=LibraryGameStatistics.Measure("Fixture",clips,settings,_=>true,when.LocalDateTime,default);
            long manifests=new FileInfo(a).Length+new FileInfo(b).Length;
            Assert.Equal(4,result.Count);
            Assert.Equal(600+manifests,result.LogicalBytes);
            Assert.Equal(300+manifests,result.UniqueBytes);
            Assert.Equal(4,result.ThisMonth);Assert.Equal(4,result.ThisYear);
            Assert.Equal("2026-11",result.TopMonth);Assert.Equal(4,result.TopMonthCount);
            Assert.Equal("2026-11-11",result.TopDay);Assert.Equal(2,result.TopDayCount);
            Assert.False(result.Partial);
            File.WriteAllBytes(path,new byte[201]);
            var changed=LibraryGameStatistics.Measure("Fixture",clips,settings,_=>true,when.LocalDateTime,default);
            Assert.True(changed.Partial);Assert.Equal(2,changed.UnverifiedClips);
            Assert.Equal(200,changed.LogicalBytes);Assert.Equal(100,changed.UniqueBytes);
            Assert.Equal(4,changed.Count);
            Assert.True(LibraryGameStatistics.Measure("Fixture",clips,settings,_=>true,when.LocalDateTime,default,1).Truncated);
            Assert.Throws<OperationCanceledException>(()=>LibraryGameStatistics.Measure("Fixture",clips,settings,_=>true,when.LocalDateTime,new(true)));
        }
        finally{scratch.Delete(true);}
    }
}
