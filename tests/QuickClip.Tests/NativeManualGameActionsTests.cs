using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuickClip.Discovery;
using QuickClip.NativeUi;

namespace QuickClip.Tests;

[Collection("Exclusive routing settings file")]
public sealed class NativeManualGameActionsTests
{
    [Fact]
    public Task Refresh_requested_during_projection_presents_new_persisted_catalogue()=>NativeOverlayTests.Sta(async()=>
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(NativeWindow.LiveRecorderAllowed);
        Assert.False(GameCatalogRuntime.Discovery.IsRunning);
        var settings=AppSettings.Current;
        var prior=settings.Games;
        var scratch=Directory.CreateTempSubdirectory("x5-refresh-");
        string path=Path.Combine(scratch.FullName,"settings.json");
        var window=new NativeWindow();
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var refresh=typeof(NativeWindow).GetMethod("RefreshGamesAsync",flags)!;
        var refreshing=typeof(NativeWindow).GetField("refreshingGames",flags)!;
        var view=new NativeGamesView(()=>{},()=>{},()=>{});
        Task Request()=>(Task)refresh.Invoke(window,null)!;
        try
        {
            var firstId=Guid.NewGuid();var nextId=Guid.NewGuid();
            string firstExe=Path.Combine(scratch.FullName,"First.exe"),nextExe=Path.Combine(scratch.FullName,"Second.exe");
            File.WriteAllBytes(firstExe,[1]);File.WriteAllBytes(nextExe,[1]);
            settings.Games=new(){AutoScan=false,DiscoverSteam=false,DiscoverEpic=false,DiscoverGog=false,SourceClaims=[],
                Request=new(){ManualEntries=[new(firstId,"First fixture",[firstExe])]}};
            typeof(NativeWindow).GetField("page",flags)!.SetValue(window,"Games");
            typeof(NativeWindow).GetField("gamesView",flags)!.SetValue(window,view);
            var first=Request();
            Assert.True((bool)refreshing.GetValue(window)!);
            var old=settings.Games;
            StoreDiscoveryPreferences.Commit(old,old with{Request=old.Request with{ManualEntries=[new(nextId,"Second fixture",[nextExe])]}},
                ()=>settings.Games,next=>settings.Games=next,()=>{File.WriteAllText(path,settings.ToJson());return true;},()=>{});
            var second=Request();
            Assert.False(second.IsCompleted);
            var third=Request(); // additional requests coalesce into the same drain
            Assert.False(third.IsCompleted);
            await Task.WhenAll(first,second,third);
            // Read the actual rows presented by the view, not the latest settings object.
            var rows=(NativeGameRow[])typeof(NativeGamesView).GetField("rows",flags)!.GetValue(view)!;
            Assert.Equal("Second fixture",Assert.Single(rows).Name);
            Assert.Equal(nextId,Assert.Single(AppSettings.Parse(File.ReadAllText(path)).Games.Request.ManualEntries).Id);
            Assert.False(GameCatalogRuntime.Discovery.IsRunning);
        }
        finally
        {
            settings.Games=prior;
            typeof(NativeWindow).GetMethod("DisposeWindow",flags)!.Invoke(window,null);
            scratch.Delete(recursive:true);
        }
    });

    [Fact]
    public Task Native_profile_command_reviews_and_cancels_then_updates_only_its_owned_profile()=>NativeOverlayTests.Sta(async()=>
    {
        var path=GameProfileStore.ForCurrentProfile().FilePath;
        Assert.StartsWith(Path.GetTempPath(),path,StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(path));
        Assert.True(AppSettings.SaveDisabled);
        var prior=AppSettings.Current.Games;
        var window=new NativeWindow();
        try
        {
            var id=Guid.NewGuid();
            var key="manual:"+id.ToString("N");
            AppSettings.Current.Games=new()
            {
                AutoScan=false,DiscoverSteam=false,DiscoverEpic=false,DiscoverGog=false,SourceClaims=[],
                Request=new()
                {
                    ManualEntries=[new(id,"Fixture Arena",[Path.Combine(Path.GetTempPath(),"FixtureArena.exe")])],
                    Overrides=[new("gog:offline",new(ProfileId:"reserved"))]
                }
            };
            var store=GameProfileStore.ForCurrentProfile();
            var empty=new GameProfileDocument();
            store.Save(empty with
            {
                Profiles=empty.Profiles.Add(key,new(){Fps=120,Aspect="21:9"})
                    .Add("reserved",new(){Fps=30}).Add("orphan",new(){Fps=90}),
                Names=empty.Names.Add(key,"League clips").Add("orphan","Portable clips")
            });
            byte[] original=File.ReadAllBytes(path);
            int refreshes=0;
            var binding=new NativeGameActions(window,()=>{refreshes++;return Task.CompletedTask;},_=>Task.FromResult(false)).Bindings;
            Assert.Equal("League clips",binding.ProfileLabels()[key]);
            Assert.Contains(binding.Details(key)!.Profiles,choice=>choice.Id=="orphan"&&choice.Label=="Portable clips");
            Assert.DoesNotContain(binding.Details(key)!.Profiles,choice=>choice.Id=="reserved");
            var blocked=await binding.Execute(new(NativeGameCommandKind.AssignProfile,key,"reserved"));
            Assert.False(blocked.Success);
            Assert.Equal(0,refreshes);

            window.Width=900;window.Height=620;
            typeof(NativeWindow).GetMethod("ApplyViewport",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,[false]);
            var root=(Grid)window.Content;
            void Layout(){root.Measure(new Size(900,620));root.Arrange(new Rect(0,0,900,620));root.UpdateLayout();}
            T? Find<T>(DependencyObject element,string automationId) where T:FrameworkElement
            {
                if(element is T target&&AutomationProperties.GetAutomationId(target)==automationId)return target;
                for(int index=0;index<VisualTreeHelper.GetChildrenCount(element);index++)
                    if(Find<T>(VisualTreeHelper.GetChild(element,index),automationId) is {} found)return found;
                return null;
            }
            void Click(string automationId)=>Assert.IsType<Button>(Find<Button>(root,automationId))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var edit=new NativeGameCommand(NativeGameCommandKind.EditProfile,key,"balanced");
            var pending=binding.Execute(edit);
            Layout();
            Assert.Equal("1080p",Find<ComboBox>(root,"ResolutionChoice")!.SelectedItem.ToString());
            Assert.Equal("21:9",Find<ComboBox>(root,"AspectChoice")!.SelectedItem.ToString());
            Click("CancelButton");
            Assert.False((await pending).Success);
            Assert.Equal("League clips",binding.ProfileLabels()[key]);
            Assert.Equal(0,refreshes);

            pending=binding.Execute(edit);
            Layout();
            Find<TextBox>(root,"ProfileNameBox")!.Text="Review saved";
            Click("SaveButton");
            Assert.True((await pending).Success);
            Assert.Equal("Review saved",binding.ProfileLabels()[key]);
            Assert.Equal("Portable clips",binding.Details(key)!.Profiles.Single(choice=>choice.Id=="orphan").Label);
            Assert.Equal(1,refreshes);
            Assert.Equal(original,File.ReadAllBytes(path));
        }
        finally
        {
            AppSettings.Current.Games=prior;
            if(File.Exists(path))File.Delete(path);
            typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);
        }
    });

    [Fact]
    public Task Native_root_switch_persists_exact_grant_and_rolls_back_locked_save()=>NativeOverlayTests.Sta(async()=>
    {
        var scratch=Directory.CreateTempSubdirectory("ml-root-enable-");
        var path=AppSettings.FilePath;
        Assert.StartsWith(Path.GetTempPath(),path,StringComparison.OrdinalIgnoreCase);
        var previous=File.Exists(path)?File.ReadAllBytes(path):null;
        var prior=AppSettings.Current.Games;
        var saveDisabled=AppSettings.SaveDisabled;
        var owner=new Window();
        try
        {
            Assert.False((bool)typeof(GameDiscoveryCoordinator).GetField("_started",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(GameCatalogRuntime.Discovery)!);
            AppSettings.SaveDisabled=false;
            string outer=scratch.CreateSubdirectory("collection").FullName;
            string inner=Directory.CreateDirectory(Path.Combine(outer,"single")).FullName;
            string excluded=scratch.CreateSubdirectory("excluded").FullName;
            var initial=new GameCatalogSettings{AutoScan=false,DiscoverSteam=false,DiscoverEpic=false,DiscoverGog=false,SourceClaims=[]};
            var (one,wide)=ManualGameInput.AddRoot(initial,outer,true);
            var (two,narrow)=ManualGameInput.AddRoot(one,inner,false);
            var (three,deny)=ManualGameInput.AddRoot(two,excluded,false);
            AppSettings.Current.Games=three with{Request=three.Request with{ExcludedDirectories=[excluded]}};
            Assert.True(AppSettings.Current.TrySave());
            var binding=new NativeGameActions(owner,()=>Task.CompletedTask,_=>Task.FromResult(true)).Bindings;
            Assert.True(binding.Roots().Single(x=>x.Key==deny.Key).Excluded);
            Assert.False(binding.Roots().Single(x=>x.Key==deny.Key).Enabled);
            Assert.False((await binding.Execute(new(NativeGameCommandKind.SetRootEnabled,deny.Key,"True"))).Success);
            Assert.False((await binding.Execute(new(NativeGameCommandKind.SetRootEnabled,"missing","True"))).Success);
            Assert.False((await binding.Execute(new(NativeGameCommandKind.SetRootEnabled,wide.Key,"bad"))).Success);
            var disable=new NativeGameCommand(NativeGameCommandKind.SetRootEnabled,wide.Key,"False");
            Assert.True((await binding.Execute(disable)).Success);
            Assert.False(binding.Roots().Single(x=>x.Key==wide.Key).Enabled);
            Assert.True(binding.Roots().Single(x=>x.Key==narrow.Key).Enabled);
            Assert.False((await binding.Execute(new(NativeGameCommandKind.RefreshRoot,wide.Key))).Success);
            var disabled=AppSettings.Parse(File.ReadAllText(path)).Games;
            Assert.Equal(wide.Key,Assert.Single(disabled.DisabledSourceKeys));
            var enable=new NativeGameCommand(NativeGameCommandKind.SetRootEnabled,wide.Key,"True");
            var before=AppSettings.Current.Games;
            using(var locked=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                Assert.False((await binding.Execute(enable)).Success);
                Assert.Same(before,AppSettings.Current.Games);
                Assert.False(binding.Roots().Single(x=>x.Key==wide.Key).Enabled);
            }
            Assert.True((await binding.Execute(enable)).Success);
            Assert.True(binding.Roots().Single(x=>x.Key==wide.Key).Enabled);
            var reopened=AppSettings.Parse(File.ReadAllText(path)).Games;
            Assert.Empty(reopened.DisabledSourceKeys);
            Assert.Equal(3,reopened.Request.GameRoots.Length);
            Assert.Equal(excluded,Assert.Single(reopened.Request.ExcludedDirectories));
            Assert.False(GameCatalogRuntime.Discovery.IsRunning);
        }
        finally
        {
            AppSettings.Current.Games=prior;AppSettings.SaveDisabled=saveDisabled;
            if(previous!=null)File.WriteAllBytes(path,previous);
            else if(File.Exists(path))File.Delete(path);
            owner.Close();scratch.Delete(true);
        }
    });

    // The global coordinator has not been started in these offscreen tests.
    // Never launch a live provider scan from a unit-test settings operation.
    [Fact]
    public Task Native_provider_toggle_persists_retained_fixture_and_failed_save_rolls_back()=>NativeOverlayTests.Sta(async()=>
    {
        var scratch=Directory.CreateTempSubdirectory("ml-provider-");
        var path=AppSettings.FilePath;
        Assert.StartsWith(Path.GetTempPath(),path,StringComparison.OrdinalIgnoreCase);
        var previous=File.Exists(path)?File.ReadAllBytes(path):null;
        var prior=AppSettings.Current.Games;
        var saveDisabled=AppSettings.SaveDisabled;
        var owner=new Window();
        try
        {
            Assert.False((bool)typeof(GameDiscoveryCoordinator).GetField("_started",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(GameCatalogRuntime.Discovery)!);
            AppSettings.SaveDisabled=false;
            string install=scratch.CreateSubdirectory("install").FullName;
            string exe=Path.Combine(install,"Play.exe");File.WriteAllBytes(exe,[1,2,3]);
            var scope=new CatalogScope(CatalogSource.Steam);
            var entry=new CatalogEntry("steam:424242","Fixture",CatalogSource.Steam,[install],[exe],new());
            var claim=new CatalogSourceClaim(scope,new([entry],[],1,false,default),true,CatalogScope.Signature(scope.Request(new())));
            AppSettings.Current.Games=new(){AutoScan=false,DiscoverSteam=true,DiscoverEpic=false,DiscoverGog=false,SourceClaims=[claim]};
            Assert.True(AppSettings.Current.TrySave());
            var actions=new NativeGameActions(owner,()=>Task.CompletedTask,_=>Task.FromResult(true));
            var binding=actions.Bindings;
            var disable=new NativeGameCommand(NativeGameCommandKind.SetProvider,"Steam","False");
            Assert.True((await binding.Execute(disable)).Success);
            Assert.False(binding.Sources().Single(x=>x.Id=="Steam").Enabled);
            Assert.False((await binding.Execute(new(NativeGameCommandKind.RefreshProvider,"Steam"))).Success);
            var disabled=AppSettings.Parse(File.ReadAllText(path)).Games;
            Assert.DoesNotContain(GameCatalogRuntime.Rows(disabled),e=>e.Id==entry.Id);
            Assert.Contains(StoreDiscoveryPreferences.DisplayRows(disabled),e=>e.Id==entry.Id&&e.IsUnverified);
            var enable=new NativeGameCommand(NativeGameCommandKind.SetProvider,"Steam","True");
            var before=AppSettings.Current.Games;
            using(var locked=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                Assert.False((await binding.Execute(enable)).Success);
                Assert.Same(before,AppSettings.Current.Games);
            }
            Assert.True((await binding.Execute(enable)).Success);
            Assert.True(binding.Sources().Single(x=>x.Id=="Steam").Enabled);
            var reopened=AppSettings.Parse(File.ReadAllText(path)).Games;
            Assert.Contains(GameCatalogRuntime.Rows(reopened),e=>e.Id==entry.Id&&e.IsUnverified);
            Assert.False(GameCatalogRuntime.Discovery.IsRunning);
            Assert.Equal(new byte[]{1,2,3},File.ReadAllBytes(exe));
        }
        finally
        {
            AppSettings.Current.Games=prior;AppSettings.SaveDisabled=saveDisabled;
            if(previous!=null)File.WriteAllBytes(path,previous);
            else if(File.Exists(path))File.Delete(path);
            owner.Close();scratch.Delete(true);
        }
    });

    [Fact]
    public Task Actual_native_detach_command_persists_and_rolls_back_on_locked_settings()=>NativeOverlayTests.Sta(async()=>
    {
        var scratch=Directory.CreateTempSubdirectory("ml-detach-");
        var path=AppSettings.FilePath;
        Assert.StartsWith(Path.GetTempPath(),path,StringComparison.OrdinalIgnoreCase);
        var previous=File.Exists(path)?File.ReadAllBytes(path):null;
        var prior=AppSettings.Current.Games;
        var saveDisabled=AppSettings.SaveDisabled;
        var owner=new Window();
        try
        {
            AppSettings.SaveDisabled=false;
            string keep=Path.Combine(scratch.FullName,"Play.exe"),alternate=Path.Combine(scratch.FullName,"Alternate.exe");
            File.WriteAllBytes(keep,[1,2,3]); // alternate intentionally offline
            var id=Guid.NewGuid();string key="manual:"+id.ToString("N");
            AppSettings.Current.Games=new(){AutoScan=false,DiscoverSteam=false,DiscoverEpic=false,SourceClaims=[],
                Request=new(){ManualEntries=[new(id,"Fixture",[keep,alternate])],
                    Overrides=[new(key,new(ProfileId:"fixture-profile"){AttachedExecutables=[keep,alternate]})]}};
            Assert.True(AppSettings.Current.TrySave());
            int refreshed=0;
            var actions=new NativeGameActions(owner,()=>{refreshed++;return Task.CompletedTask;},_=>Task.FromResult(true));
            var binding=actions.Bindings;
            var before=binding.Details(key)!;
            Assert.All(before.Executables,e=>Assert.True(e.CanDetach));
            var command=new NativeGameCommand(NativeGameCommandKind.Detach,key,alternate);
            var snapshot=AppSettings.Current.Games;
            using(var locked=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                var failed=await binding.Execute(command);
                Assert.False(failed.Success);Assert.Same(snapshot,AppSettings.Current.Games);
                Assert.Equal(0,refreshed);Assert.Equal(2,binding.Details(key)!.Executables.Length);
            }
            Assert.True((await binding.Execute(command)).Success);
            Assert.Equal(1,refreshed);
            var detail=binding.Details(key)!;
            var only=Assert.Single(detail.Executables);
            Assert.Equal(keep,only.Path);Assert.False(only.CanDetach);
            Assert.Equal("fixture-profile",detail.ProfileId);
            Assert.False((await binding.Execute(command)).Success);
            Assert.False((await binding.Execute(new(NativeGameCommandKind.Detach,key,keep))).Success);
            var reopened=AppSettings.Parse(File.ReadAllText(path)).Games;
            var manual=Assert.Single(reopened.Request.ManualEntries);
            Assert.Equal(id,manual.Id);Assert.Equal(keep,Assert.Single(manual.Executables));
            Assert.Equal(keep,Assert.Single(Assert.Single(reopened.Request.Overrides).Rules.AttachedExecutables));
            Assert.Equal(new byte[]{1,2,3},File.ReadAllBytes(keep));
            Assert.False(File.Exists(alternate));
        }
        finally
        {
            AppSettings.Current.Games=prior;AppSettings.SaveDisabled=saveDisabled;
            if(previous!=null)File.WriteAllBytes(path,previous);
            else if(File.Exists(path))File.Delete(path);
            owner.Close();scratch.Delete(true);
        }
    });
}
