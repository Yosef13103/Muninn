using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using QuickClip.Discovery;
using QuickClip.Recording;
using QuickClip.Media;
using QuickClip.Views;

namespace QuickClip.NativeUi;

/// <summary>Native Games commands. Existing catalogue, claims, exact input validation
/// and profile store remain authoritative. Preview writes stay session-only.</summary>
internal sealed record NativeGameQualificationInputs(
    Func<bool,string[]?> Executables,
    Func<string,string,string,string?> Text,
    Func<string,string,string,bool,bool,bool> Confirm,
    Func<string?> Artwork,
    Func<string,GameRecordingPolicy,GameRecordingPolicy?> Profile)
{
    internal Func<bool,string?>? Folder { get; init; }
    internal bool ExerciseNativeProfileEditor { get; init; }
}

internal sealed class NativeGameActions
{
    private readonly Window owner;
    private readonly Func<Task> refresh;
    private readonly Func<NativeGameClipRoute,Task<bool>> showClips;
    private readonly NativeGameArtwork artwork;
    private readonly bool sessionOnly;
    private readonly NativeGameQualificationInputs? qualificationInputs;
    private GameProfileLoadResult? previewProfiles;
    private bool busy;
    private Dictionary<string,CatalogEntry> artworkEntries=new(StringComparer.Ordinal);
    internal void UpdateEntries(IEnumerable<CatalogEntry> entries)=>artworkEntries=entries.DistinctBy(e=>e.Id,StringComparer.Ordinal).ToDictionary(e=>e.Id,StringComparer.Ordinal);
    internal NativeGameActions(Window owner,Func<Task> refresh,Func<NativeGameClipRoute,Task<bool>> showClips,NativeGameQualificationInputs? inputs=null)
    {
        if(inputs!=null&&(!NativePreviewGate.Allowed()||!AppSettings.SaveDisabled||AppSettings.Current.RecordingEnabled||
            !Environment.GetCommandLineArgs().Contains("--native-preview-test",StringComparer.Ordinal)))
            throw new InvalidOperationException("Qualification inputs require an isolated non-recording test.");
        qualificationInputs=inputs;
        this.owner=owner;this.refresh=refresh;this.showClips=showClips;
        sessionOnly=AppSettings.SaveDisabled;
        artwork=new NativeGameArtwork(AppProfile.SettingsDirectory,sessionOnly);
    }
    private static GameCatalogSettings State=>AppSettings.Current.Games??new();
    private static ImmutableArray<CatalogEntry> Entries=>GameCatalogRuntime.Rows(State);
    private static CatalogEntry? Find(string? id)=>id==null?null:Entries.FirstOrDefault(e=>e.Id==id);
    private static CatalogEntry Required(string? id)=>Find(id)??throw new InvalidOperationException("This game is no longer in the catalogue. Refresh and try again.");
    private GameProfileLoadResult LoadProfiles()=>sessionOnly?(previewProfiles??=GameProfileStore.ForCurrentProfile().Load()):GameProfileStore.ForCurrentProfile().Load();
    internal NativeGameBindings Bindings=>new(Details,ExecuteAsync,GetArtworkAsync,()=>State.AutoScan)
    {
        DetailArtwork=(id,ct)=>!artworkEntries.TryGetValue(id,out var entry)?Task.FromResult<System.Windows.Media.ImageSource?>(null):artwork.GetAsync(entry,320,ct),
        Sources=ReadSources,Roots=ReadRoots,
        Apps=ReadApps,
        ProfileLabels=ReadProfileLabels
    };
    private IReadOnlyDictionary<string,string> ReadProfileLabels()
    {
        var loaded=LoadProfiles();
        var entries=Entries;
        if(!loaded.CanEdit)return entries.ToDictionary(x=>x.Id,_=>"Profiles unavailable",StringComparer.Ordinal);
        return RecordingProfileSelection.Build(entries,loaded.Document,includeExcluded:true).Where(x=>x.GameId!=null)
            .ToDictionary(x=>x.GameId!,x=>x.ProfileLabel,StringComparer.Ordinal);
    }
    private static NativeGameSource[] ReadSources()
    {
        var state=State;
        var scopes=CatalogScope.Enabled(state).Where(x=>x.Root==null).Select(x=>x.Kind).ToHashSet();
        return StoreDiscoveryPreferences.Providers
            .Select(x=>new NativeGameSource(x.ToString(),x switch
            {
                CatalogSource.Epic=>"Epic Games", CatalogSource.Gog=>"GOG", CatalogSource.Xbox=>"Xbox app",
                CatalogSource.Ea=>"EA app", CatalogSource.BattleNet=>"Battle.net", _=>x.ToString()
            },scopes.Contains(x),StoreDiscoveryPreferences.IsSupported(x))).ToArray();
    }
    private static NativeGameRoot[] ReadRoots()
    {
        var state=State;
        var enabled=CatalogScope.Enabled(state).Select(s=>s.Key).ToHashSet(StringComparer.Ordinal);
        return CatalogScope.Configured(state).Where(s=>s.Kind==CatalogSource.Folder&&s.Root!=null)
            .Select(s=>new NativeGameRoot(s.Key,s.Root!,s.IsCollection,enabled.Contains(s.Key)){Excluded=ManualGameInput.RootExcluded(state,s)}).ToArray();
    }
    private NativeGameApps ReadApps()
    {
        var s=AppSettings.Current;
        var recorder=sessionOnly?null:Recorder.Instance.State;
        bool discord=recorder is { Running:true, Mode:RecordingMode.Companion };
        bool desktop=recorder is { Running:true, Mode:RecordingMode.ManualDesktop };
        return new(s.DiscordCaptureEnabled,discord?"Recording":!s.DiscordCaptureEnabled?"Off":
            s.DiscordCaptureMode==QuickClip.Recording.Companion.DiscordCaptureMode.DuringCalls?"During calls":"Enabled",
            desktop?"Recording":!s.DesktopCaptureEnabled?"Off":!s.RecordingEnabled?"Master off":"Manual only")
            {DesktopEnabled=s.DesktopCaptureEnabled};
    }
    internal Task<System.Windows.Media.ImageSource?> GetGalleryArtworkAsync(string game,CancellationToken ct,string? exactId=null)
    {
        // Gallery may be the first workspace opened; do not depend on the
        // Games view having populated its artworkEntries cache. An exact ID
        // never falls back to another game sharing the same display name.
        var matches=Entries.Where(e=>exactId!=null?e.Id==exactId:
            string.Equals(e.DisplayName,game,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches.Length==1?artwork.GetAsync(matches[0],32,ct):Task.FromResult<System.Windows.Media.ImageSource?>(null);
    }
    internal static string DescribeSaveLocation(string id,string gameName,AppSettings settings)
    {
        try
        {
            return Library.RecordingCollections.PreviewSaveDirectory(settings,gameName,
                settings.RecordingCollections?.GetValueOrDefault(id)?.SaveSubfolder);
        }
        catch(Exception ex)when(ex is ArgumentException||Library.LibraryFiles.IsAccessError(ex))
        {return "Unavailable: "+ex.Message;}
    }
    internal Task<System.Windows.Media.ImageSource?> GetArtworkAsync(string id,CancellationToken ct)
    {
        return !artworkEntries.TryGetValue(id,out var entry)?Task.FromResult<System.Windows.Media.ImageSource?>(null):artwork.GetAsync(entry,80,ct);
    }
    internal NativeGameDetails? Details(string id)
    {
        var state=State;
        var entries=GameCatalogRuntime.Rows(state);
        var entry=entries.FirstOrDefault(candidate=>candidate.Id==id);if(entry==null)return null;
        var blocked=state.BlockedExecutables.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var launchers=entry.Rules.LauncherExecutables.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var attached=entry.Rules.AttachedExecutables.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var index=new GameCatalogIndex(new(entries,[],0,false,default),CatalogClaims.BlockedExecutables(state));
        var loaded=LoadProfiles();
        var profileRows=RecordingProfileSelection.Build(entries,loaded.Document);
        var row=profileRows.SingleOrDefault(x=>x.GameId==id);
        var claimed=RecordingProfileSelection.KeysClaimedByOtherGames(entry,entries,state.Request.Overrides);
        var choices=loaded.CanEdit?ProfileChoices(entry,loaded.Document,claimed):[];
        return new(entry.Id,entry.Source==CatalogSource.Manual,entry.Rules.ProfileId,choices,
            entry.Executables.Select(path=>new NativeGameExecutable(path,Path.GetFileName(path),blocked.Contains(path),launchers.Contains(path),
                entry.Source==CatalogSource.Manual?ManualGameInput.CanDetach(state,entry.Id,path):attached.Contains(path))
                {
                    Approved=entry.Rules.ApprovedExecutables.Contains(path,StringComparer.OrdinalIgnoreCase),
                    CanApprove=entry.Source!=CatalogSource.Manual&&index.Match(path,true) is {Kind:CatalogMatchKind.Candidate,Entry:var match}&&match?.Id==entry.Id
                }).ToArray(),artwork.HasOverride(entry))
        {
            CanEditProfile=loaded.CanEdit&&row is {Enabled:true,ProfileKey:{} key}&&!claimed.Contains(key),
            CanAssignProfile=loaded.CanEdit&&row!=null,
            SaveLocation=DescribeSaveLocation(entry.Id,entry.DisplayName,AppSettings.Current)
        };
    }
    private static NativeGameProfileChoice[] ProfileChoices(CatalogEntry entry,GameProfileDocument document,IReadOnlySet<string> claimed)
    {
        var ownKeys=entry.AliasIds.Prepend(entry.Id).ToHashSet(StringComparer.Ordinal);
        var choices=document.Profiles.Keys.Order(StringComparer.Ordinal)
            .Select((key,index)=>new NativeGameProfileChoice(key,document.Names.GetValueOrDefault(key)??
                (ownKeys.Contains(key)?"Game-specific settings":GameRecordingPreset.All.FirstOrDefault(p=>p.Matches(document.Profiles[key]))?.Name??
                    $"Saved profile {index+1}")))
            .Where(choice=>choice.Id==entry.Rules.ProfileId||!claimed.Contains(choice.Id!))
            .ToArray();
        var labels=choices.Select(choice=>choice.Label).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<choices.Length;i++)
        {
            var choice=choices[i];
            if(seen.Add(choice.Label))continue;
            string label;
            int suffix=2;
            do { label=$"{choice.Label} ({suffix++})"; } while(!labels.Add(label));
            choices[i]=choice with{Label=label};
        }
        return choices.OrderBy(choice=>choice.Label,StringComparer.OrdinalIgnoreCase).ToArray();
    }
    private bool Confirm(string message,string title,string accept,bool destructive=false,bool warning=false)=>
        qualificationInputs!=null?qualificationInputs.Confirm(message,title,accept,destructive,warning):
        ModalDialog.ConfirmAction(owner,message,title,accept,"Cancel",destructive:destructive,warning:warning);
    private Task<bool> ConfirmAsync(string message,string title,string accept,bool destructive=false,bool warning=false)
        =>qualificationInputs!=null||owner is not NativeWindow native
            ?Task.FromResult(Confirm(message,title,accept,destructive,warning))
            :native.ConfirmOperationOverlayAsync(title,message,accept,destructive,warning,"ConfirmGameOperation");
    private Task<string?> AskAsync(string title,string initial,string accept)
        =>qualificationInputs!=null
            ?Task.FromResult(qualificationInputs.Text(title,initial,accept))
            :owner is NativeWindow native
                ?native.PromptTextOverlayAsync(title,initial,accept)
                :Task.FromResult(TextPrompt.Ask(owner,title,initial,accept));
    internal GameRecordingPolicy? QualificationProfile(string key)
    {
        if(qualificationInputs==null)throw new InvalidOperationException("Qualification only.");
        return LoadProfiles().Document.Profiles.GetValueOrDefault(key);
    }
    private static string WithScope(string message)=>AppSettings.SaveDisabled?message+" (Preview session only.)":message;
    private static void Commit(GameCatalogSettings prior,GameCatalogSettings candidate)
    {
        StoreDiscoveryPreferences.Commit(prior,candidate,()=>State,next=>AppSettings.Current.Games=next,
            ()=>AppSettings.Current.TrySave(),()=>_=GameCatalogRuntime.Discovery.SettingsChangedAsync());
    }
    private static void SaveRules(GameCatalogSettings state,CatalogEntry entry,CatalogRules rules)
    {
        var request=state.Request;
        var prior=request.Overrides.LastOrDefault(item=>item.Id==entry.Id);
        var overrides=request.Overrides.RemoveAll(item=>item.Id==entry.Id).Add(new(entry.Id,rules)
        {
            DeniedExecutables=rules.Inclusion==CatalogInclusion.Exclude
                ?[..(prior?.DeniedExecutables??[]).Concat(entry.Executables).Distinct(StringComparer.OrdinalIgnoreCase)]:[]
        });
        if(entry.Rules.Inclusion!=rules.Inclusion)
            overrides=[..overrides.Select(item=>entry.AliasIds.Contains(item.Id)?item with{Rules=item.Rules with{Inclusion=rules.Inclusion}}:item)];
        Commit(state,state with{Request=request with{Overrides=overrides}});
    }
    private static string ExactPath(CatalogEntry entry,string? value)
    {
        return entry.Executables.FirstOrDefault(path=>string.Equals(path,value,StringComparison.OrdinalIgnoreCase))
            ??throw new InvalidOperationException("This executable is no longer associated with the game.");
    }
    private async Task<NativeGameActionResult> ExecuteAsync(NativeGameCommand command)
    {
        if(busy)return new(false,"Another game operation is in progress.");
        busy=true;
        try
        {
            string message;
            switch(command.Kind)
            {
                case NativeGameCommandKind.Add:
                case NativeGameCommandKind.Attach:
                    if(command.Kind==NativeGameCommandKind.Attach)Required(command.Id);
                    message=await AddFilesAsync(command.Kind==NativeGameCommandKind.Attach?command.Id:null);break;
                case NativeGameCommandKind.AddGameFolder:
                case NativeGameCommandKind.AddSourceRoot:
                {
                    bool collection=command.Kind==NativeGameCommandKind.AddSourceRoot;
                    string? folder;
                    if(qualificationInputs!=null)folder=qualificationInputs.Folder?.Invoke(collection);
                    else
                    {
                        var picker=new OpenFolderDialog{Title=collection?"Choose a folder containing multiple games":"Choose one game's installation folder"};
                        folder=picker.ShowDialog(owner)==true?picker.FolderName:null;
                    }
                    if(folder==null)return new(false,"Cancelled.");
                    var state=State;
                    var (next,scope)=ManualGameInput.AddRoot(state,folder,collection);
                    Commit(state,next);
                    await GameCatalogRuntime.Discovery.RequestAsync(manual:true,sourceKey:scope.Key);
                    message=collection?"Custom discovery root saved.":"Game installation folder saved.";
                    break;
                }
                case NativeGameCommandKind.RemoveRoot:
                {
                    var state=State;
                    var root=ReadRoots().SingleOrDefault(r=>r.Key==command.Id)??throw new IOException("Source folder changed.");
                    var prompt="Remove discovery access to this folder? Game files are unchanged.\n"+root.Path;
                    bool confirmed=qualificationInputs!=null||owner is not NativeWindow native
                        ? Confirm(prompt,"Remove source folder","Remove")
                        : await native.ConfirmLibraryOverlayAsync("Remove source folder",prompt,"Remove");
                    if(!confirmed)
                        return new(false,"Cancelled.");
                    Commit(state,ManualGameInput.RemoveRoot(state,root.Key));
                    message="Source folder removed; other grants and manual games remain.";
                    break;
                }
                case NativeGameCommandKind.SetRootEnabled:
                {
                    if(!bool.TryParse(command.Value,out var enabled))throw new ArgumentException("Invalid source folder preference.");
                    var state=State;var next=ManualGameInput.SetRootEnabled(state,command.Id,enabled);
                    if(!ReferenceEquals(state,next))Commit(state,next);
                    message=enabled?"Source folder discovery enabled.":"Source folder discovery disabled; other grants and manual games remain.";
                    break;
                }
                case NativeGameCommandKind.RefreshRoot:
                {
                    var root=ReadRoots().SingleOrDefault(r=>r.Key==command.Id&&r.Enabled)??throw new IOException("Source folder is unavailable or excluded.");
                    await GameCatalogRuntime.Discovery.RequestAsync(manual:true,sourceKey:root.Key);
                    message="Source discovery requested.";break;
                }
                case NativeGameCommandKind.Rename:
                {
                    var entry=Required(command.Id);
                    var name=(await AskAsync("Game display name",entry.DisplayName,"Save"))?.Trim();
                    if(string.IsNullOrWhiteSpace(name))return new(false,"Cancelled.");
                    if(name.Length>256)throw new ArgumentException("Game name is too long.");
                    var state=State;entry=Required(command.Id);
                    SaveRules(state,entry,entry.Rules with{DisplayName=name});message="Game name updated.";break;
                }
                case NativeGameCommandKind.ToggleCapture:
                {
                    var state=State;var entry=Required(command.Id);
                    SaveRules(state,entry,entry.Rules with{Inclusion=entry.Rules.Inclusion==CatalogInclusion.Exclude?CatalogInclusion.Include:CatalogInclusion.Exclude});
                    message="Automatic targeting preference updated.";break;
                }
                case NativeGameCommandKind.RemoveManual:
                {
                    var entry=Required(command.Id);
                    if(entry.Source!=CatalogSource.Manual)throw new InvalidOperationException("Only manual entries can be removed here.");
                    if(!await ConfirmAsync("Remove "+entry.DisplayName+" from the catalogue? Game files are unchanged.","Remove manual game","Remove",true))return new(false,"Cancelled.");
                    var state=State;entry=Required(command.Id);
                    if(entry.Source!=CatalogSource.Manual||!Guid.TryParseExact(entry.Id.AsSpan(7),"N",out var id))throw new InvalidOperationException("Manual entry changed.");
                    Commit(state,state with{Request=state.Request with{ManualEntries=state.Request.ManualEntries.RemoveAll(item=>item.Id==id),Overrides=state.Request.Overrides.RemoveAll(item=>item.Id==entry.Id)}});
                    message="Manual entry removed; files unchanged.";break;
                }
                case NativeGameCommandKind.ToggleBlock:
                {
                    var state=State;var entry=Required(command.Id);var path=ExactPath(entry,command.Value);
                    var blocked=state.BlockedExecutables;
                    if(blocked.Contains(path,StringComparer.OrdinalIgnoreCase))blocked=blocked.RemoveAll(x=>string.Equals(x,path,StringComparison.OrdinalIgnoreCase));
                    else
                    {
                        if(GamesSettingsView.ValidateManualGameExecutables([path]) is {} error)throw new IOException(error);
                        blocked=blocked.Add(CatalogPaths.LocalPath(path)!);
                    }
                    Commit(state,state with{BlockedExecutables=blocked});message="Executable block preference updated.";break;
                }
                case NativeGameCommandKind.ToggleLauncher:
                {
                    var state=State;var entry=Required(command.Id);var path=ExactPath(entry,command.Value);var launchers=entry.Rules.LauncherExecutables;
                    SaveRules(state,entry,entry.Rules with{LauncherExecutables=launchers.Contains(path,StringComparer.OrdinalIgnoreCase)?launchers.RemoveAll(x=>string.Equals(x,path,StringComparison.OrdinalIgnoreCase)):launchers.Add(path)});
                    message="Executable role updated.";break;
                }
                case NativeGameCommandKind.ToggleApproval:
                {
                    var state=State;var entry=Required(command.Id);var path=ExactPath(entry,command.Value);
                    if(entry.Source==CatalogSource.Manual)throw new InvalidOperationException("Manual entries already use explicit executable ownership.");
                    if(entry.Rules.ApprovedExecutables.Contains(path,StringComparer.OrdinalIgnoreCase))
                    {
                        var ids=entry.AliasIds.Prepend(entry.Id).ToHashSet(StringComparer.Ordinal);
                        Commit(state,state with{Request=state.Request with{Overrides=[..state.Request.Overrides.Select(item=>ids.Contains(item.Id)?item with{Rules=item.Rules with{ApprovedExecutables=item.Rules.ApprovedExecutables.RemoveAll(v=>string.Equals(v,path,StringComparison.OrdinalIgnoreCase))}}:item)]}});
                        message="Explicit detection approval removed.";break;
                    }
                    var index=new GameCatalogIndex(new(Entries,[],0,false,default),CatalogClaims.BlockedExecutables(state));
                    if(index.Match(path,true) is not {Kind:CatalogMatchKind.Candidate,Entry:var match}||match?.Id!=entry.Id||
                       !File.Exists(path)||GamesSettingsView.ValidateManualGameExecutables([path])!=null)
                        throw new InvalidOperationException("Only an existing, unambiguous candidate executable can be approved. Blocks and launcher roles take precedence.");
                    if(!await ConfirmAsync("Approve this exact detected executable?\n"+path,"Approve detected executable","Approve"))return new(false,"Cancelled.");
                    if(!ReferenceEquals(State,state))throw new InvalidOperationException("Discovery changed. Refresh and try again.");
                    SaveRules(state,entry,entry.Rules with{ApprovedExecutables=entry.Rules.ApprovedExecutables.Add(path)});
                    message="Exact detection approval saved; existing capture permissions still apply.";break;
                }
                case NativeGameCommandKind.Detach:
                {
                    var state=State;var entry=Required(command.Id);var path=ExactPath(entry,command.Value);
                    if(entry.Source==CatalogSource.Manual)
                    {
                        var candidate=ManualGameInput.Detach(state,entry.Id,path);
                        Commit(state,candidate);
                        message="Manual executable detached; game files unchanged. Independent discovery and explicit blocks still apply.";break;
                    }
                    if(!entry.Rules.AttachedExecutables.Contains(path,StringComparer.OrdinalIgnoreCase))throw new InvalidOperationException("This executable is not an explicit attachment.");
                    var ids=entry.AliasIds.Prepend(entry.Id).ToHashSet(StringComparer.Ordinal);
                    Commit(state,state with{Request=state.Request with{Overrides=[..state.Request.Overrides.Select(item=>ids.Contains(item.Id)?item with{Rules=item.Rules with{AttachedExecutables=item.Rules.AttachedExecutables.RemoveAll(v=>string.Equals(v,path,StringComparison.OrdinalIgnoreCase))}}:item)]}});
                    message="Attachment removed; discovery and explicit blocks still apply.";break;
                }
                case NativeGameCommandKind.SetAutoScan:
                {
                    if(!bool.TryParse(command.Value,out var enabled))throw new ArgumentException("Invalid discovery preference.");
                    var state=State;Commit(state,StoreDiscoveryPreferences.SetAutoScan(state,enabled));
                    if(enabled)await GameCatalogRuntime.Discovery.RequestAsync();
                    message="Automatic discovery updated.";break;
                }
                case NativeGameCommandKind.SetProvider:
                {
                    if(!Enum.TryParse<CatalogSource>(command.Id,out var provider)||
                       !ReadSources().Any(x=>x.Id==provider.ToString()&&x.Supported)||
                       !bool.TryParse(command.Value,out var enabled))throw new ArgumentException("Invalid store preference.");
                    var state=State;
                    Commit(state,StoreDiscoveryPreferences.Set(state,provider,enabled));message="Store discovery preference updated.";break;
                }
                case NativeGameCommandKind.SetAllProviders:
                {
                    if(!bool.TryParse(command.Value,out var enabled))throw new ArgumentException("Invalid store discovery preference.");
                    var state=State;
                    Commit(state,StoreDiscoveryPreferences.SetAll(state,enabled));
                    message=enabled?"All supported store discovery enabled.":"All supported store discovery disabled.";
                    break;
                }
                case NativeGameCommandKind.RefreshProvider:
                {
                    if(!Enum.TryParse<CatalogSource>(command.Id,out var provider)||
                       !ReadSources().Any(x=>x.Id==provider.ToString()&&x.Supported&&x.Enabled))
                        throw new ArgumentException("Enable a supported store before refreshing.");
                    await GameCatalogRuntime.Discovery.RequestAsync(manual:true,sourceKey:new CatalogScope(provider).Key);
                    message="Store discovery requested.";break;
                }
                case NativeGameCommandKind.SetDiscord:
                {
                    if(!bool.TryParse(command.Value,out var enabled))throw new ArgumentException("Invalid Discord preference.");
                    var s=AppSettings.Current;
                    // Explicit toggle is consent for this preference, not capture/display authorization.
                    bool accepted=sessionOnly
                        ? Recorder.TryUpdateDiscordPolicy(s,enabled,s.DiscordCaptureMode,s.DiscordEdition,_=>true)
                        : App.Host is { } host && await host.RequestDiscordEnabledAsync(enabled);
                    if(!accepted)throw new IOException("Could not confirm Discord capture preference. Previous policy retained.");
                    message="Discord capture preference updated.";break;
                }
                case NativeGameCommandKind.SetDesktopCaptureEnabled:
                {
                    if(!bool.TryParse(command.Value,out var enabled))throw new ArgumentException("Invalid desktop capture preference.");
                    var s=AppSettings.Current;
                    bool accepted=sessionOnly
                        ? Recorder.TryChangeDesktopPolicy(s,enabled,value=>s.TrySave(desktopCaptureEnabled:value),()=>{})
                        : App.Host is {} host && await host.RequestPersistentDesktopAsync(enabled);
                    if(!accepted)throw new IOException("Could not confirm desktop recording preference. Previous policy retained.");
                    message="Desktop capture preference updated.";break;
                }
                case NativeGameCommandKind.ChooseArtwork:
                {
                    var entry=Required(command.Id);
                    string? artworkPath;
                    if(qualificationInputs!=null)artworkPath=qualificationInputs.Artwork();
                    else{
                        var picker=new OpenFileDialog{Title="Choose game artwork",Filter="Images, icons and local resources|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.ico;*.exe;*.lnk",CheckFileExists=true,Multiselect=false,DereferenceLinks=false};
                        artworkPath=picker.ShowDialog(owner)==true?picker.FileName:null;
                    }
                    if(artworkPath==null)return new(false,"Cancelled.");
                    entry=Required(command.Id);
                    await artwork.SetAsync(entry,artworkPath,CancellationToken.None);
                    message="Custom artwork selected.";break;
                }
                case NativeGameCommandKind.ResetArtwork:
                    await artwork.SetAsync(Required(command.Id),null,CancellationToken.None);message="Automatic artwork restored.";break;
                case NativeGameCommandKind.ShowClips:
                {
                    // Read-only navigation also works for retained, disabled-provider rows.
                    // Never substitute another game by name if the selected identity vanished.
                    var entry=StoreDiscoveryPreferences.DisplayRows(State).SingleOrDefault(e=>e.Id==command.Id)
                        ??throw new InvalidOperationException("This game is no longer in the catalogue. Refresh and try again.");
                    bool navigated=await showClips(NativeGameClipRoute.Create(entry.Id,entry.DisplayName));
                    return navigated?new(true,"Showing clips."):new(false,"Cancelled.");
                }
                case NativeGameCommandKind.AssignProfile:
                {
                    var state=State;var entry=Required(command.Id);var loaded=LoadProfiles();
                    if(!loaded.CanEdit)throw new IOException("Profile file is invalid or unavailable; it was not changed.");
                    var id=string.IsNullOrEmpty(command.Value)?null:command.Value;
                    if(id!=null&&!loaded.Document.Profiles.ContainsKey(id))throw new InvalidOperationException("Profile no longer exists.");
                    var next=entry with{Rules=entry.Rules with{ProfileId=id}};
                    var entries=Entries;
                    var rows=RecordingProfileSelection.Build(entries.Select(e=>e.Id==entry.Id?next:e),loaded.Document);
                    var claimed=RecordingProfileSelection.KeysClaimedByOtherGames(entry,entries,state.Request.Overrides);
                    if(rows.SingleOrDefault(r=>r.GameId==entry.Id) is not {Enabled:true,ProfileKey:{} key}||
                        claimed.Contains(key))
                        throw new InvalidOperationException("Profile assignment is ambiguous or shared with another game.");
                    SaveRules(state,entry,next.Rules);
                    if(!sessionOnly)await Recorder.Instance.RefreshActiveProfileAsync();
                    message="Profile assignment updated.";break;
                }
                case NativeGameCommandKind.EditProfile:
                    if(!await EditProfileAsync(command.Id,command.Value))return new(false,"Cancelled.");
                    message="Recording profile saved.";break;
                case NativeGameCommandKind.EditSaveLocation:
                {
                    var entry = Required(command.Id);
                    if (owner is not NativeWindow host)
                        throw new InvalidOperationException("Save location editing needs the native window.");
                    if (!await host.EditGameSaveLocationAsync(entry.Id, entry.DisplayName)) return new(false, "Cancelled.");
                    message = "Save location updated for new recordings.";
                    break;
                }
                default:throw new ArgumentOutOfRangeException(nameof(command));
            }
            await refresh();
            return new(true,WithScope(message));
        }
        catch(OperationCanceledException){return new(false,"Cancelled.");}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {return new(false,ex.Message);}
        finally{busy=false;}
    }
    private async Task<string> AddFilesAsync(string? targetId)
    {
        string[]? files;
        if(qualificationInputs!=null)files=qualificationInputs.Executables(targetId!=null);
        else{
            var picker=new OpenFileDialog{Title=targetId==null?"Add game executable":"Attach gameplay executable",Filter="Windows executables or shortcuts|*.exe;*.lnk",CheckFileExists=true,Multiselect=true,DereferenceLinks=false};
            files=picker.ShowDialog(owner)==true?picker.FileNames:null;
        }
        if(files==null)throw new OperationCanceledException();
        var selections=files.Select(ManualGameInput.Read).ToArray();
        foreach(var item in selections.Where(x=>x.Shortcut!=null).DistinctBy(x=>x.Executable,StringComparer.OrdinalIgnoreCase))
            if(!await ConfirmAsync(Path.GetFileName(item.Shortcut)+" points to:\n"+item.Executable,"Confirm shortcut target","Use executable"))throw new OperationCanceledException();
        var paths=selections.Select(x=>x.Executable).Distinct(StringComparer.OrdinalIgnoreCase).ToImmutableArray();
        if(paths.IsEmpty)throw new ArgumentException("Choose at least one executable.");
        if(paths.Any(CatalogPaths.IsProtectedExecutable))throw new IOException("A selected file is protected or unsupported.");
        if(paths.Any(path=>GameDetector.ApplyProcessRole(path,new(CatalogPaths.DefaultRole(path))).Kind!=CatalogMatchKind.Unknown)&&
            !await ConfirmAsync("Some selected files look like launchers or non-game apps. Only add if recording should target a window owned by that exact executable.","Non-game executable warning","Add anyway",warning:true))throw new OperationCanceledException();
        if(paths.Any(CatalogPaths.IsJavaRuntime)&&!await ConfirmAsync("Only add a Java executable dedicated to this game. Shared Java installations need manual recording.","Confirm dedicated Java executable","Add dedicated executable",warning:true))throw new OperationCanceledException();
        var state=State;var entries=GameCatalogRuntime.Rows(state);
        var entry=targetId==null?null:entries.FirstOrDefault(e=>e.Id==targetId)??throw new InvalidOperationException("Game changed.");
        ManualGameInput.RequireAvailableAttachment(state,entry,paths);
        if(entries.Any(e=>e.Id!=entry?.Id&&(e.Source==CatalogSource.Manual||e.Rules.AttachedExecutables.Intersect(paths,StringComparer.OrdinalIgnoreCase).Any())&&e.Executables.Intersect(paths,StringComparer.OrdinalIgnoreCase).Any()))
            throw new InvalidOperationException("A selected executable already belongs to another explicit game entry.");
        if(entry==null)
        {
            var owners=entries.Where(e=>e.Source!=CatalogSource.Manual&&e.Executables.Intersect(paths,StringComparer.OrdinalIgnoreCase).Any()).ToArray();
            if(owners.Length>0)
            {
                if(owners.Length!=1||!paths.All(path=>owners[0].Executables.Contains(path,StringComparer.OrdinalIgnoreCase)))throw new InvalidOperationException("Select the existing game and attach its executable there to resolve ownership.");
                if(!await ConfirmAsync("Attach to "+owners[0].DisplayName+" instead of creating a duplicate?","Existing game","Attach"))throw new OperationCanceledException();
                entry=owners[0];
            }
        }
        if(entry is {Source:not CatalogSource.Manual})
        {
            SaveRules(state,entry,entry.Rules with{AttachedExecutables=[..entry.Rules.AttachedExecutables.Union(paths,StringComparer.OrdinalIgnoreCase)]});
            return "Exact executable attachment saved. Explicit blocks still apply.";
        }
        if(entry!=null)
        {
            Commit(state,ManualGameInput.Attach(state,entry,paths));
            return "Manual executable attachment saved. Explicit blocks still apply.";
        }
        var name=(await AskAsync("Game display name",ManualGameInput.FriendlyName(paths[0]),"Add Game"))?.Trim();
        if(string.IsNullOrWhiteSpace(name))throw new OperationCanceledException();
        if(name.Length>256)throw new ArgumentException("Game name is too long.");
        var id=Guid.NewGuid();
        var key="manual:"+id.ToString("N");var request=state.Request;
        Commit(state,state with{Request=request with{
            ManualEntries=request.ManualEntries.Add(new(id,name,paths)),
            Overrides=request.Overrides.Add(new(key,new CatalogRules{AttachedExecutables=paths}))
        }});
        return "Manual entry saved. Explicit blocks still apply.";
    }
    private async Task<bool> EditProfileAsync(string? id,string? presetId)
    {
        var entry=Required(id);
        var preset=presetId==null?null:GameRecordingPreset.All.SingleOrDefault(p=>p.Id==presetId)
            ??throw new ArgumentException("This recording preset is unavailable.");
        var loaded=LoadProfiles();
        if(!loaded.CanEdit)throw new IOException("Profile file is invalid or unavailable; it was not overwritten.");
        var row=EditableRow(entry,loaded.Document);
        var prior=new NativeGameProfileDialog.Draft(row.Policy??new(),row.ProfileName);
        NativeGameProfileDialog.Draft? accepted;
        if(qualificationInputs is {ExerciseNativeProfileEditor:false})
        {
            var policy=qualificationInputs.Profile(entry.DisplayName,preset?.Apply(prior.Policy)??prior.Policy);
            accepted=policy==null?null:prior with{Policy=policy};
        }
        else
        {
            if(owner is not NativeWindow host)throw new InvalidOperationException("Recording profile editing needs the native window.");
            var available=sessionOnly?new HashSet<string>():await VideoEncoders.GetAvailableAsync();
            accepted=await NativeGameProfileDialog.EditAsync(host,entry.DisplayName,prior,available,preset:preset);
        }
        if(accepted==null)return false;
        GameProfileDocument Apply(GameProfileDocument document)
        {
            var current=EditableRow(Required(id),document);
            if(current.ProfileKey!=row.ProfileKey||current.ProfileName!=row.ProfileName||
                JsonSerializer.Serialize(current.Policy)!=JsonSerializer.Serialize(row.Policy))
                throw new InvalidOperationException("Profile changed while editing. Refresh and try again.");
            if(accepted.Name==prior.Name&&JsonSerializer.Serialize(accepted.Policy)==JsonSerializer.Serialize(prior.Policy))
                return document;
            return RecordingProfileSelection.Change(document,current,accepted.Policy,accepted.Name);
        }
        if(sessionOnly)previewProfiles=new(GameProfileLoadStatus.Loaded,Apply(LoadProfiles().Document));
        else
        {
            GameProfileStore.ForCurrentProfile().Update(Apply);
            await Recorder.Instance.RefreshActiveProfileAsync();
        }
        return true;
    }

    private static RecordingProfileRow EditableRow(CatalogEntry entry,GameProfileDocument document)
    {
        var entries=Entries;
        var row=RecordingProfileSelection.Build(entries,document).SingleOrDefault(x=>x.GameId==entry.Id);
        if(row is not {Enabled:true,ProfileKey:{} key}||
            RecordingProfileSelection.KeysClaimedByOtherGames(entry,entries,State.Request.Overrides).Contains(key))
            throw new InvalidOperationException("Choose an unambiguous eligible game profile.");
        return row;
    }
}
