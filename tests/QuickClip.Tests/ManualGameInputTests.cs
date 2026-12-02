using QuickClip.Discovery;

namespace QuickClip.Tests;

public sealed class ManualGameInputTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("quickclip-game-").FullName;

    private string FileAt(string relative)
    {
        string path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, []);
        return path;
    }

    [Fact]
    public void Direct_files_are_validated_and_large_selections_have_no_count_cap()
    {
        var paths = Enumerable.Range(0, 150).Select(i => FileAt($"game{i}.exe")).ToArray();
        Assert.Equal(paths, paths.Select(path => ManualGameInput.Read(path).Executable));
        Assert.Throws<IOException>(() => ManualGameInput.Read(Path.Combine(_root, "missing.exe")));
        Assert.Throws<IOException>(() => ManualGameInput.Read(@"\\server\share\game.exe"));
    }

    [Fact]
    public void Discord_is_reserved_but_ordinary_launcher_is_still_selectable()
    {
        string discord = FileAt(@"DiscordCanary\app-1\DiscordCanary.exe");
        string updater = FileAt(@"DiscordDevelopment\Update.exe");
        string launcher = FileAt(@"Game\Launcher.exe");
        Assert.Throws<IOException>(() => ManualGameInput.Read(discord));
        Assert.Throws<IOException>(() => ManualGameInput.Read(updater));
        Assert.Equal(launcher, ManualGameInput.Read(launcher).Executable);
    }

    [Fact]
    public void One_install_ranks_game_binaries_and_keeps_ambiguous_candidates_for_review()
    {
        var root = Directory.CreateDirectory(Path.Combine(_root, "Fixture")).FullName;
        string main = FileAt(@"Fixture\bin\x64\Fixture-Win64-Shipping.exe");
        string other = FileAt(@"Fixture\bin\x64\Alternate.exe");
        FileAt(@"Fixture\bin\x64\CrashReporter\7za.exe");
        FileAt(@"Fixture\_CommonRedist\arbitrary.exe");
        FileAt(@"Fixture\DiagnosticTool.exe");
        FileAt(@"Fixture\unins000.exe");
        FileAt(@"Unrelated\other-game.exe");
        Assert.Equal(new[] { main, other }, ManualGameInput.FindCandidates(root).Paths);
        Assert.Throws<IOException>(() => ManualGameInput.FindCandidates(Path.GetPathRoot(root)!));
    }

    [Fact]
    public async Task Shell_shortcut_with_arguments_maps_to_the_same_executable_and_missing_targets_fail()
    {
        string executable = FileAt(@"install\fixture.exe");
        string shortcut = Path.Combine(_root, "fixture.lnk");
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
                dynamic link = shell.CreateShortcut(shortcut);
                link.TargetPath = executable;
                link.Arguments = "--fullscreen --profile fixture";
                link.WorkingDirectory = _root;
                link.Save();
                Assert.Equal(executable, ManualGameInput.Read(shortcut).Executable);
                Assert.Single(new[] { executable, shortcut }.Select(path => ManualGameInput.Read(path).Executable)
                    .Distinct(StringComparer.OrdinalIgnoreCase));
                File.Delete(executable);
                Assert.Throws<IOException>(() => ManualGameInput.Read(shortcut));
                Assert.Throws<IOException>(() => ManualGameInput.Read(FileAt("corrupt.lnk")));
                result.SetResult();
            }
            catch (Exception ex) { result.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await result.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task Root_inputs_persist_deduplicate_and_preserve_explicit_manual_games()
    {
        var exe=FileAt(@"Collection\Alpha\Alpha.exe");
        var second=FileAt(@"Collection\Beta\Beta.exe");
        File.WriteAllBytes(exe,[1,2,3]);File.WriteAllBytes(second,[4,5,6]);
        var folder=Path.GetDirectoryName(exe)!;
        var collection=Path.GetDirectoryName(folder)!;
        var state=new GameCatalogSettings{AutoScan=false,DiscoverSteam=false,DiscoverEpic=false};
        var (configured,scope)=ManualGameInput.AddRoot(state,collection,true);
        Assert.Throws<IOException>(()=>ManualGameInput.AddRoot(configured,collection+Path.DirectorySeparatorChar,false));
        Assert.Throws<IOException>(()=>ManualGameInput.AddRoot(configured,Path.GetPathRoot(collection)!,true));
        Assert.Throws<IOException>(()=>ManualGameInput.AddRoot(configured,Path.Combine(collection,"Missing"),false));
        Assert.Throws<IOException>(()=>ManualGameInput.AddRoot(state with{Request=state.Request with{ExcludedDirectories=[collection]}},folder,false));
        var (both,single)=ManualGameInput.AddRoot(configured,folder,false);
        state=CatalogClaims.Reconfigure(both);
        using var coordinator=new GameDiscoveryCoordinator(()=>state,(next,_)=>state=next,
            request=>GameCatalogService.CreateScan(request,()=>[],()=>null));
        await coordinator.RequestAsync(manual:true);
        state=AppSettings.Parse(new AppSettings{Games=state}.ToJson()).Games;
        Assert.Equal(2,state.Request.GameRoots.Length);
        Assert.Single(GameCatalogRuntime.Rows(state).Where(e=>e.Executables.Contains(exe,StringComparer.OrdinalIgnoreCase)));
        Assert.Contains(GameCatalogRuntime.Rows(state),e=>e.Executables.Contains(second,StringComparer.OrdinalIgnoreCase));
        var id=Guid.NewGuid();
        state=CatalogClaims.Reconfigure(state with{Request=state.Request with{ManualEntries=[new(id,"Owner name",[exe])]}});
        state=AppSettings.Parse(new AppSettings{Games=state}.ToJson()).Games;
        var match=new GameCatalogIndex(new(GameCatalogRuntime.Rows(state),[],0,false,default),CatalogClaims.BlockedExecutables(state)).Match(exe,true);
        Assert.Equal(CatalogMatchKind.Game,match.Kind);
        Assert.Equal("Owner name",match.Entry!.DisplayName);
        state=CatalogClaims.Reconfigure(ManualGameInput.RemoveRoot(state,scope.Key));
        Assert.Equal(single.Key,Assert.Single(CatalogScope.Configured(state)).Key);
        state=CatalogClaims.Reconfigure(ManualGameInput.RemoveRoot(state,single.Key));
        Assert.Empty(state.Request.GameRoots);
        Assert.Equal(id,Assert.Single(state.Request.ManualEntries).Id);
        Assert.Equal("Owner name",Assert.Single(GameCatalogRuntime.Rows(state)).DisplayName);
        Assert.Equal(new byte[]{1,2,3},File.ReadAllBytes(exe));
        Assert.Equal(new byte[]{4,5,6},File.ReadAllBytes(second));
    }

    [Fact]
    public async Task Legacy_folder_snapshot_respects_disabled_roots_and_keeps_independent_grants()
    {
        string exe=FileAt(@"Collection\Alpha\Alpha.exe");
        var folder=Path.GetDirectoryName(exe)!;
        var collection=Path.GetDirectoryName(folder)!;
        var state=new GameCatalogSettings{AutoScan=false,DiscoverSteam=false,DiscoverEpic=false};
        var (configured,outer)=ManualGameInput.AddRoot(state,collection,true);
        var (both,inner)=ManualGameInput.AddRoot(configured,folder,false);
        var scan=await GameCatalogService.ScanAsync(both.Request);
        both=both with{Snapshot=scan};
        Assert.Contains(GameCatalogRuntime.Rows(both),entry=>entry.Executables.Contains(exe,StringComparer.OrdinalIgnoreCase));
        var oneDisabled=both with{DisabledSourceKeys=[outer.Key]};
        Assert.Contains(GameCatalogRuntime.Rows(oneDisabled),entry=>entry.Executables.Contains(exe,StringComparer.OrdinalIgnoreCase));
        var disabled=oneDisabled with{DisabledSourceKeys=[outer.Key,inner.Key]};
        Assert.Empty(GameCatalogRuntime.Rows(disabled));
        Assert.Equal(2,disabled.Request.GameRoots.Length);
    }

    [Fact]
    public void Manual_detach_removes_exact_case_variants_and_preserves_denials_profiles_and_other_entries()
    {
        string keep=FileAt(@"Game\Play.exe"),revoke=FileAt(@"Game\Alternate.exe"),sameName=FileAt(@"Other\Alternate.exe");
        File.WriteAllBytes(keep,[1]);File.WriteAllBytes(revoke,[2]);File.WriteAllBytes(sameName,[3]);
        var id=Guid.NewGuid();string key="manual:"+id.ToString("N");
        var other=new ManualCatalogEntry(Guid.NewGuid(),"Other",[sameName]);
        var rule=new CatalogRules("Renamed",CatalogInclusion.Exclude,ProfileId:"custom")
        {
            ApprovedExecutables=[revoke,keep],AttachedExecutables=[keep,revoke,revoke.ToUpperInvariant()],
            LauncherExecutables=[revoke,keep]
        };
        var prior=new GameCatalogSettings{AutoScan=false,DiscoverSteam=false,DiscoverEpic=false,SourceClaims=[],
            BlockedExecutables=[sameName],Request=new(){ManualEntries=[new(id,"Original",[keep,revoke,revoke.ToUpperInvariant()]),other],
                Overrides=[new(key,rule)],ExcludedDirectories=[Path.Combine(_root,"Excluded")]}};
        Assert.True(ManualGameInput.CanDetach(prior,key,revoke));
        Assert.False(ManualGameInput.CanDetach(prior,key,sameName));
        var candidate=ManualGameInput.Detach(prior,key,revoke.ToUpperInvariant());
        var reloaded=AppSettings.Parse(new AppSettings{Games=candidate}.ToJson()).Games;
        var manual=Assert.Single(reloaded.Request.ManualEntries.Where(e=>e.Id==id));
        Assert.Equal("Original",manual.DisplayName);Assert.Equal(keep,Assert.Single(manual.Executables));
        var saved=Assert.Single(reloaded.Request.Overrides);
        Assert.Equal("Renamed",saved.Rules.DisplayName);Assert.Equal("custom",saved.Rules.ProfileId);
        Assert.Equal(CatalogInclusion.Exclude,saved.Rules.Inclusion);
        Assert.Equal(keep,Assert.Single(saved.Rules.ApprovedExecutables));
        Assert.Equal(keep,Assert.Single(saved.Rules.AttachedExecutables));
        Assert.Equal(keep,Assert.Single(saved.Rules.LauncherExecutables));
        Assert.Contains(revoke,saved.DeniedExecutables,StringComparer.OrdinalIgnoreCase);
        Assert.Equal(sameName,Assert.Single(reloaded.BlockedExecutables));
        Assert.Equal(prior.Request.ExcludedDirectories.ToArray(),reloaded.Request.ExcludedDirectories.ToArray());
        var savedOther=Assert.Single(reloaded.Request.ManualEntries.Where(e=>e.Id==other.Id));
        Assert.Equal(other.DisplayName,savedOther.DisplayName);Assert.Equal(sameName,Assert.Single(savedOther.Executables));
        var index=new GameCatalogIndex(new(GameCatalogRuntime.Rows(reloaded),[],0,false,default),CatalogClaims.BlockedExecutables(reloaded));
        Assert.Equal(CatalogMatchKind.Ignored,index.Match(revoke,true).Kind);
        Assert.False(ManualGameInput.CanDetach(reloaded,key,keep));
        Assert.Throws<InvalidOperationException>(()=>ManualGameInput.Detach(reloaded,key,keep));
        Assert.Throws<InvalidOperationException>(()=>ManualGameInput.Detach(reloaded,key,revoke));
        Assert.Throws<InvalidOperationException>(()=>ManualGameInput.Detach(reloaded,key,sameName));
        var duplicateOnly=prior with{Request=prior.Request with{ManualEntries=[new(id,"Original",[keep,keep.ToUpperInvariant()])]}};
        Assert.False(ManualGameInput.CanDetach(duplicateOnly,key,keep));
        Assert.Throws<InvalidOperationException>(()=>ManualGameInput.Detach(duplicateOnly,key,keep));
        Assert.Equal(new byte[]{1},File.ReadAllBytes(keep));
        Assert.Equal(new byte[]{2},File.ReadAllBytes(revoke));
        Assert.Equal(new byte[]{3},File.ReadAllBytes(sameName));
    }

    [Fact]
    public void Attach_uses_saved_manual_paths_and_respects_hidden_explicit_owners()
    {
        string keep=FileAt(@"Game\Play.exe"),hidden=FileAt(@"Excluded\Hidden.exe"),alternate=FileAt(@"Game\Alternate.exe"),
            otherHidden=FileAt(@"Excluded\Other.exe"),providerPath=FileAt(@"Store\Explicit.exe");
        var id=Guid.NewGuid();string key="manual:"+id.ToString("N");
        var other=new ManualCatalogEntry(Guid.NewGuid(),"Other",[otherHidden]);
        var rule=new CatalogRules("Renamed",CatalogInclusion.Exclude,ProfileId:"custom")
        {
            AttachedExecutables=[keep,hidden],LauncherExecutables=[keep],ApprovedExecutables=[hidden]
        };
        var state=new GameCatalogSettings{AutoScan=false,DiscoverSteam=false,DiscoverEpic=false,SourceClaims=[],
            BlockedExecutables=[hidden],Request=new(){ManualEntries=[new(id,"Original",[keep,hidden]),other],
                Overrides=[new(key,rule){DeniedExecutables=[hidden]},new("steam:42",new(){AttachedExecutables=[providerPath]})],
                ExcludedDirectories=[Path.GetDirectoryName(hidden)!]}};
        var row=GameCatalogRuntime.Rows(state).Single(x=>x.Id==key);
        Assert.Equal(keep,Assert.Single(row.Executables));
        Assert.Throws<InvalidOperationException>(()=>ManualGameInput.RequireAvailableAttachment(state,null,[otherHidden]));
        Assert.Throws<InvalidOperationException>(()=>ManualGameInput.Attach(state,row,[providerPath.ToUpperInvariant()]));
        Assert.Throws<InvalidOperationException>(()=>ManualGameInput.Attach(state,row,[otherHidden]));
        ManualGameInput.RequireAvailableAttachment(state,new CatalogEntry("epic:alias","Alias",CatalogSource.Epic,[],[],new()){AliasIds=["steam:42"]},[providerPath]);
        var changed=ManualGameInput.Attach(state,row,[alternate,keep.ToUpperInvariant()]);
        var reopened=AppSettings.Parse(new AppSettings{Games=changed}.ToJson()).Games;
        var manual=reopened.Request.ManualEntries.Single(x=>x.Id==id);
        Assert.Equal("Original",manual.DisplayName);
        Assert.Equal(new[]{keep,hidden,alternate},manual.Executables);
        var saved=reopened.Request.Overrides.Single(x=>x.Id==key);
        Assert.Equal("Renamed",saved.Rules.DisplayName);Assert.Equal("custom",saved.Rules.ProfileId);
        Assert.Equal(CatalogInclusion.Exclude,saved.Rules.Inclusion);
        Assert.Equal(manual.Executables.ToArray(),saved.Rules.AttachedExecutables.ToArray());
        Assert.Equal(keep,Assert.Single(saved.Rules.LauncherExecutables));
        Assert.Equal(hidden,Assert.Single(saved.Rules.ApprovedExecutables));
        Assert.Contains(hidden,saved.DeniedExecutables,StringComparer.OrdinalIgnoreCase);
        Assert.Equal(hidden,Assert.Single(reopened.BlockedExecutables));
        Assert.Equal(otherHidden,Assert.Single(reopened.Request.ManualEntries.Single(x=>x.Id==other.Id).Executables));
        Assert.Equal(providerPath,Assert.Single(reopened.Request.Overrides.Single(x=>x.Id=="steam:42").Rules.AttachedExecutables));
        Assert.All(new[]{keep,hidden,alternate,otherHidden,providerPath},path=>Assert.True(File.Exists(path)));
    }

    [Fact]
    public async Task Root_enablement_preserves_grants_exclusions_and_manual_identity_through_rescan_and_reopen()
    {
        string shared=FileAt(@"Collection\Alpha\Alpha.exe"),outerOnly=FileAt(@"Collection\Beta\Beta.exe");
        File.WriteAllBytes(shared,[1,2,3]);File.WriteAllBytes(outerOnly,[4,5,6]);
        string inner=Path.GetDirectoryName(shared)!,outer=Path.GetDirectoryName(inner)!;
        string excluded=Directory.CreateDirectory(Path.Combine(_root,"Excluded")).FullName;
        string blocked=Directory.CreateDirectory(Path.Combine(excluded,"Game")).FullName;
        var manual=new ManualCatalogEntry(Guid.NewGuid(),"Manual fixture",[shared]);
        var state=new GameCatalogSettings{AutoScan=false,DiscoverSteam=false,DiscoverEpic=false,DiscoverGog=false,
            Request=new(){ManualEntries=[manual]}};
        var (one,wide)=ManualGameInput.AddRoot(state,outer,true);
        var (two,narrow)=ManualGameInput.AddRoot(one,inner,false);
        var (three,deny)=ManualGameInput.AddRoot(two,blocked,false);
        state=CatalogClaims.Reconfigure(three with{Request=three.Request with{ExcludedDirectories=[excluded]}});
        using var coordinator=new GameDiscoveryCoordinator(()=>state,(next,_)=>state=next,
            request=>GameCatalogService.CreateScan(request,()=>[],()=>null));
        await coordinator.RequestAsync(manual:true);
        Assert.Contains(GameCatalogRuntime.Rows(state),x=>x.Source==CatalogSource.Folder&&x.Executables.Contains(outerOnly));
        var before=state;
        state=CatalogClaims.Reconfigure(ManualGameInput.SetRootEnabled(state,wide.Key,false));
        Assert.Same(state,ManualGameInput.SetRootEnabled(state,wide.Key,false));
        Assert.Throws<IOException>(()=>ManualGameInput.SetRootEnabled(state,deny.Key,true));
        Assert.Throws<IOException>(()=>ManualGameInput.SetRootEnabled(state,"Folder:missing",true));
        Assert.Throws<IOException>(()=>ManualGameInput.SetRootEnabled(state,"Steam:",true));
        Assert.Equal(before.Request,state.Request);
        Assert.Equal(wide.Key,Assert.Single(state.DisabledSourceKeys));
        Assert.Contains(CatalogScope.Enabled(state),x=>x.Key==narrow.Key);
        Assert.DoesNotContain(CatalogScope.Enabled(state),x=>x.Key==wide.Key||x.Key==deny.Key);
        Assert.DoesNotContain(GameCatalogRuntime.Rows(state),x=>x.Executables.Contains(outerOnly));
        Assert.Contains(GameCatalogRuntime.Rows(state),x=>x.Source==CatalogSource.Folder&&x.Executables.Contains(shared));
        Assert.False(state.SourceClaims!.Value.Single(x=>x.Scope.Key==wide.Key).Verified);
        state=AppSettings.Parse(new AppSettings{Games=state}.ToJson()).Games;
        Assert.Contains(wide.Key,state.DisabledSourceKeys);
        state=CatalogClaims.Reconfigure(ManualGameInput.SetRootEnabled(state,wide.Key,true));
        Assert.Empty(state.DisabledSourceKeys);
        Assert.False(state.SourceClaims!.Value.Single(x=>x.Scope.Key==wide.Key).Verified);
        await coordinator.RequestAsync(manual:true,sourceKey:wide.Key);
        state=AppSettings.Parse(new AppSettings{Games=state}.ToJson()).Games;
        Assert.True(state.SourceClaims!.Value.Single(x=>x.Scope.Key==wide.Key).Verified);
        Assert.Contains(GameCatalogRuntime.Rows(state),x=>x.Executables.Contains(outerOnly));
        Assert.Equal(3,state.Request.GameRoots.Length);
        Assert.Equal(excluded,Assert.Single(state.Request.ExcludedDirectories));
        Assert.Equal(manual.Id,Assert.Single(state.Request.ManualEntries).Id);
        Assert.Equal(new byte[]{1,2,3},File.ReadAllBytes(shared));
        Assert.Equal(new byte[]{4,5,6},File.ReadAllBytes(outerOnly));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
