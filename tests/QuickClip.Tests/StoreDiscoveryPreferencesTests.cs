using QuickClip.Discovery;
using QuickClip.Gallery;
using QuickClip.Library;
using System.Security.Cryptography;

namespace QuickClip.Tests;

public sealed class StoreDiscoveryPreferencesTests
{
    [Fact]
    public void Scan_opt_out_preserves_effective_store_grants_and_explicit_capture_evidence()
    {
        var scope = new CatalogScope(CatalogSource.Steam);
        var exe = @"C:\Fixture\Game\game.exe";
        var entry = new CatalogEntry("steam:42","Fixture",CatalogSource.Steam,[@"C:\Fixture\Game"],[exe],new(Inclusion:CatalogInclusion.Include)) { RendererExecutables=[exe] };
        var request = new CatalogRequest();
        var state = new GameCatalogSettings{AutoScan=true, Request=request, SourceClaims=[new(scope,new([entry],[],1,false,default),true,CatalogScope.Signature(scope.Request(request)))]};
        var off = StoreDiscoveryPreferences.SetAutoScan(state,false);
        Assert.False(off.AutoScan);
        Assert.Equal(CatalogScope.Enabled(state).Select(x=>x.Key).Order(),CatalogScope.Enabled(off).Select(x=>x.Key).Order());
        Assert.Equal(CatalogMatchKind.Game,new GameCatalogIndexCache().Get(off).Match(exe,true).Kind);
        var reopened=AppSettings.Parse(new AppSettings{Games=off}.ToJson()).Games;
        Assert.False(reopened.AutoScan);
        Assert.Equal(CatalogMatchKind.Game,new GameCatalogIndexCache().Get(reopened).Match(exe,true).Kind);
        var disabled=StoreDiscoveryPreferences.Set(reopened,CatalogSource.Steam,false);
        Assert.NotEqual(CatalogMatchKind.Game,new GameCatalogIndexCache().Get(disabled).Match(exe,true).Kind);
        Assert.Contains(StoreDiscoveryPreferences.DisplayRows(disabled),x=>x.Id==entry.Id&&x.IsUnverified);
    }

    [Fact]
    public async Task Batch_commit_preserves_cached_catalogue_manual_roots_and_indexed_media_and_roundtrips()
    {
        var scratch=Directory.CreateTempSubdirectory("msd-");
        try
        {
            string install=scratch.CreateSubdirectory("install").FullName;
            string root=scratch.CreateSubdirectory("root").FullName;
            string steamRoot=scratch.CreateSubdirectory("steam").FullName;
            string clips=scratch.CreateSubdirectory("clips").FullName;
            string exe=Path.Combine(install,"game.exe");File.WriteAllBytes(exe,[1,2,3]);
            string clip=Path.Combine(clips,"capture.mp4");File.WriteAllBytes(clip,[4,5,6]);
            byte[] mediaHash=SHA256.HashData(File.ReadAllBytes(clip));
            var index=new LibraryIndex(Path.Combine(scratch.FullName,"index.sqlite3"),null,_=>new ClipHeader(4,null));
            var rootId=await index.RegisterRootAsync(clips);await index.ReconcileAsync(rootId);
            var clipBefore=Assert.Single(await index.ReadGalleryAsync(rootId,null));
            var scope=new CatalogScope(CatalogSource.Steam);
            var entry=new CatalogEntry("steam:42","Fixture",CatalogSource.Steam,[install],[exe],new("Owner title"));
            var claim=new CatalogSourceClaim(scope,new([entry],[],1,false,default),true,CatalogScope.Signature(scope.Request(new())));
            var manualExe=Path.Combine(scratch.CreateSubdirectory("manual").FullName,"manual.exe");File.WriteAllBytes(manualExe,[7,8,9]);
            var manual=new ManualCatalogEntry(Guid.NewGuid(),"Manual fixture",[manualExe]);
            var customDisabled=new CatalogScope(CatalogSource.Folder,root).Key;
            var prior=new GameCatalogSettings{
                AutoScan=false,DiscoverSteam=true,DiscoverEpic=false,DiscoverGog=false,
                EnabledLaunchers=[CatalogSource.Manual,CatalogSource.Ea],
                DisabledSourceKeys=[customDisabled,new CatalogScope(CatalogSource.Gog).Key],
                Request=new(){GameRoots=[new(root)],SteamLibraryRoots=[steamRoot],ManualEntries=[manual]},
                SourceClaims=[claim]
            };
            var current=prior;int saves=0,notifies=0;string? json=null;
            void Commit(bool enabled)=>StoreDiscoveryPreferences.Commit(current,StoreDiscoveryPreferences.SetAll(current,enabled),()=>current,
                next=>current=next,()=>{saves++;json=new AppSettings{Games=current}.ToJson();return true;},()=>notifies++);
            Commit(false);
            Assert.Equal(1,saves);Assert.Equal(1,notifies);
            Assert.False(current.AutoScan);
            Assert.DoesNotContain(CatalogScope.Enabled(current),s=>s.Root==null);
            Assert.Contains(CatalogScope.Enabled(current),s=>s.Root==steamRoot);
            Assert.Contains(customDisabled,current.DisabledSourceKeys);
            Assert.Contains(CatalogSource.Manual,current.EnabledLaunchers);
            Assert.Equal(prior.Request,current.Request);
            Assert.Contains(current.SourceClaims!.Value,c=>c.Scope==scope&&c.Result.Entries.Any(e=>e.Id==entry.Id));
            Assert.DoesNotContain(GameCatalogRuntime.Rows(current),e=>e.Id==entry.Id);
            Assert.Contains(StoreDiscoveryPreferences.DisplayRows(current),e=>e.Id==entry.Id&&e.IsUnverified);
            Assert.Contains(GameCatalogRuntime.Rows(current),e=>e.Source==CatalogSource.Manual);
            var disabled=AppSettings.Parse(json!).Games;
            Assert.DoesNotContain(CatalogScope.Enabled(disabled),s=>s.Root==null);
            Assert.Contains(StoreDiscoveryPreferences.DisplayRows(disabled),e=>e.Id==entry.Id&&e.IsUnverified);
            Commit(true);
            Assert.Equal(2,saves);Assert.Equal(2,notifies);
            Assert.Equal(StoreDiscoveryPreferences.Providers.Where(StoreDiscoveryPreferences.IsSupported).Order(),
                CatalogScope.Enabled(current).Where(s=>s.Root==null).Select(s=>s.Kind).Order());
            Assert.Contains(customDisabled,current.DisabledSourceKeys);
            Assert.DoesNotContain(new CatalogScope(CatalogSource.Gog).Key,current.DisabledSourceKeys);
            Assert.Equal(prior.Request,current.Request);
            var reopened=AppSettings.Parse(json!).Games;
            Assert.Equal(CatalogScope.Enabled(current).Select(s=>s.Key).Order(),CatalogScope.Enabled(reopened).Select(s=>s.Key).Order());
            Assert.Contains(GameCatalogRuntime.Rows(reopened),e=>e.Id==entry.Id);
            var clipAfter=Assert.Single(await index.ReadGalleryAsync(rootId,null));
            Assert.Equal(clipBefore.Details.IndexId,clipAfter.Details.IndexId);
            Assert.Equal(clipBefore.Details.IndexRevision,clipAfter.Details.IndexRevision);
            Assert.Equal(mediaHash,SHA256.HashData(File.ReadAllBytes(clip)));
            Assert.Equal(new byte[]{1,2,3},File.ReadAllBytes(exe));
        }
        finally{scratch.Delete(true);}
    }

    [Fact]
    public void Failed_save_and_stale_snapshot_publish_nothing()
    {
        var prior=new GameCatalogSettings{AutoScan=false,DiscoverSteam=true};
        var current=prior;int saves=0,notifications=0;
        Assert.Throws<IOException>(()=>StoreDiscoveryPreferences.Commit(prior,StoreDiscoveryPreferences.SetAll(prior,false),
            ()=>current,next=>current=next,()=>{saves++;return false;},()=>notifications++));
        Assert.Same(prior,current);Assert.Equal(1,saves);Assert.Equal(0,notifications);
        Assert.Throws<IOException>(()=>StoreDiscoveryPreferences.Commit(prior,StoreDiscoveryPreferences.SetAll(prior,true),
            ()=>current,next=>current=next,()=>throw new IOException("fixture save failed"),()=>notifications++));
        Assert.Same(prior,current);Assert.Equal(0,notifications);
        current=prior with{DiscoverGog=true};var actual=current;
        Assert.Throws<InvalidOperationException>(()=>StoreDiscoveryPreferences.Commit(prior,StoreDiscoveryPreferences.SetAll(prior,false),
            ()=>current,next=>current=next,()=>{saves++;return true;},()=>notifications++));
        Assert.Same(actual,current);Assert.Equal(1,saves);Assert.Equal(0,notifications);
        Assert.Throws<ArgumentException>(()=>StoreDiscoveryPreferences.Set(prior,CatalogSource.Manual,true));
        Assert.Throws<ArgumentException>(()=>StoreDiscoveryPreferences.Set(prior,CatalogSource.Folder,false));
    }
}
