using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using QuickClip.Discovery;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.NativeUi;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("Exclusive routing settings file")]
public sealed class NativeGameClipRoutingTests
{
    [Fact]
    public void Route_requires_exact_identity_and_only_absent_identity_uses_legacy_name()
    {
        var known=NativeGameClipRoute.Create("steam:42","Renamed");
        Assert.Equal(("game-id","steam:42","Renamed"),(known.Filter,known.Value,known.Label));
        foreach(string? absent in new string?[]{null,""})
        {
            var legacy=NativeGameClipRoute.Create(absent,"Legacy name");
            Assert.Equal(("game","Legacy name","Legacy name"),(legacy.Filter,legacy.Value,legacy.Label));
        }
        foreach(var invalid in new[]{" ","bad\nidentity",new string('x',257)})
            Assert.Throws<ArgumentException>(()=>NativeGameClipRoute.Create(invalid,"Same display"));
    }

    [Fact]
    public Task Native_games_command_routes_real_indexed_clips_without_name_collision_or_provider_enablement()=>NativeOverlayTests.Sta(async()=>
    {
        Assert.True(AppSettings.SaveDisabled);
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex,settings.Games);
        var scratch=Directory.CreateTempSubdirectory("game-route-");
        NativeWindow? window=null;
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string install=scratch.CreateSubdirectory("install").FullName;
            string exe=Path.Combine(install,"game.exe");File.WriteAllBytes(exe,[1,2,3]);
            string alternate=Path.Combine(install,"manual.exe");File.WriteAllBytes(alternate,[4,5,6]);
            var manualId=Guid.NewGuid();string manual="manual:"+manualId.ToString("N"),provider="steam:987654323";
            string a=Path.Combine(root,"a.mp4"),b=Path.Combine(root,"b.mp4"),legacy=Path.Combine(root,"legacy.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1","-c:v","libx264","-threads","1",a]);
            File.Copy(a,b);File.Copy(a,legacy);
            ClipDetailsStore.Write(a,new ClipDetails(DateTimeOffset.UtcNow,"Previous name","Manual clip"){GameId=manual});
            ClipDetailsStore.Write(b,new ClipDetails(DateTimeOffset.UtcNow,"Same display","Provider clip"){GameId=provider});
            ClipDetailsStore.Write(legacy,new ClipDetails(DateTimeOffset.UtcNow,"Same display","Legacy clip"));
            var hashes=new[]{a,b,legacy}.ToDictionary(x=>x,x=>SHA256.HashData(File.ReadAllBytes(x)));
            var scope=new CatalogScope(CatalogSource.Steam);
            var entry=new CatalogEntry(provider,"Same display",CatalogSource.Steam,[install],[exe],new());
            var claim=new CatalogSourceClaim(scope,new([entry],[],1,false,default),true,CatalogScope.Signature(scope.Request(new())));
            settings.Games=new(){AutoScan=false,DiscoverSteam=false,DiscoverEpic=false,DiscoverGog=false,SourceClaims=[claim],
                Request=new(){ManualEntries=[new(manualId,"Same display",[alternate])]}};
            settings.ClipsFolder=root;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            Assert.DoesNotContain(GameCatalogRuntime.Rows(settings.Games),e=>e.Id==provider);
            Assert.Contains(StoreDiscoveryPreferences.DisplayRows(settings.Games),e=>e.Id==provider&&e.IsUnverified);
            window=new NativeWindow();
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
            T Get<T>(string name)=>(T)typeof(NativeWindow).GetField(name,flags)!.GetValue(window)!;
            void Set(string name,object value)=>typeof(NativeWindow).GetField(name,flags)!.SetValue(window,value);
            var session=Get<NativeLibrarySession>("session");
            var all=await session.PageAsync(0,"",true,false,"all","",default);
            Assert.Equal(3,all.Items.Length);
            Set("libraryReady",true);
            async Task OpenGames()=>await (Task)typeof(NativeWindow).GetMethod("ShowNativeWorkspaceAsync",flags)!.Invoke(window,["Games"])!;
            await OpenGames();
            var bindings=Get<NativeGameActions>("gameActions").Bindings;
            Set("offset",100);Set("favoritesOnly",true);
            var first=await bindings.Execute(new(NativeGameCommandKind.ShowClips,manual));
            Assert.True(first.Success,first.Message);Assert.True(window.IsGallery);
            Assert.Equal("game-id",Get<string>("filter"));Assert.Equal(manual,Get<string>("filterValue"));
            Assert.Equal("Same display",Get<string>("filterLabel"));Assert.False(Get<bool>("favoritesOnly"));Assert.Equal(0,Get<int>("offset"));
            Assert.Equal("Manual clip",Assert.Single(Get<ClipDto[]>("clips")).Title);
            Assert.Equal(1,(await session.GameStatisticsAsync(manual,true,default)).Count);
            await OpenGames();
            var second=await bindings.Execute(new(NativeGameCommandKind.ShowClips,provider));
            Assert.True(second.Success,second.Message);Assert.Equal(provider,Get<string>("filterValue"));
            Assert.Equal("Provider clip",Assert.Single(Get<ClipDto[]>("clips")).Title);
            Assert.DoesNotContain(GameCatalogRuntime.Rows(settings.Games),e=>e.Id==provider);
            Assert.False((await bindings.Execute(new(NativeGameCommandKind.ShowClips,"steam:missing","Same display"))).Success);
            Assert.Equal(provider,Get<string>("filterValue"));
            Assert.False((await bindings.Execute(new(NativeGameCommandKind.Attach))).Success);
            Set("transition",true);
            Assert.False((await bindings.Execute(new(NativeGameCommandKind.ShowClips,manual))).Success);
            Set("transition",false);
            Assert.Equal(provider,Get<string>("filterValue"));
            foreach(var pair in hashes)Assert.Equal(pair.Value,SHA256.HashData(File.ReadAllBytes(pair.Key)));
            Assert.Equal(new byte[]{1,2,3},File.ReadAllBytes(exe));
            Assert.Equal(new byte[]{4,5,6},File.ReadAllBytes(alternate));
            Assert.Null((await PersonalLibrary.Current.ReadAsync(legacy))!.GameId);
        }
        finally
        {
            if(window!=null)typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex,settings.Games)=old;
            scratch.Delete(true);
        }
    });
}