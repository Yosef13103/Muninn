using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Muninn.Discovery;
using Muninn.Recording;
using Muninn.Views;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    private NativeGamesView? gamesView;
    private NativeGameActions? gameActions;
    private NativeSettingsView.Location? settingsLocation;
    private NativeSettingsView.SetupGuide? setupGuide;
    private readonly DispatcherTimer discoveryRefresh=new(){Interval=TimeSpan.FromMilliseconds(250)};
    private bool discoverySubscribed,refreshingGames,refreshGamesPending;
    private TaskCompletionSource? gamesRefreshCompletion;
    private void StopDiscoveryView()
    {
        discoveryRefresh.Stop();
        if(discoverySubscribed){GameCatalogRuntime.Discovery.Changed-=DiscoveryChanged;discoverySubscribed=false;}
        gamesView=null;
    }
    private void DiscoveryChanged()=>Dispatcher.BeginInvoke(new Action(()=>
    {
        if(closed||page!="Games"||gamesView==null)return;
        discoveryRefresh.Stop();discoveryRefresh.Start();
    }));
    private void LeaveSettingsWorkspace()
    {
        if (OtherWorkspace.Content is NativeSettingsView settings)
        {
            settingsLocation = settings.RememberLocation();
            settings.DetachAudioWarnings();
        }
        setupGuide?.Attach(null);
    }

    private bool CanNavigateSetup() =>
        !closed && !transition && modalDepth == 0 && !libraryMutation && !session.MutationActive;

    private async void NavigateSetupStep(int step)
    {
        if (!CanNavigateSetup()) return;
        if (step is 5 or 9)
        {
            if (page == "Settings") await ShowNativeWorkspaceAsync("Games");
            if(step==9&&gamesView is {} view)view.DiscordSettingsAnchor.BringIntoView();
        }
        else if (page == "Games") await ChangeNativeWorkspaceAsync("Settings", step);
        else if (OtherWorkspace.Content is NativeSettingsView settings) settings.SelectSetupStep(step);
    }

    private Task ShowNativeWorkspaceAsync(string target) => ChangeNativeWorkspaceAsync(target);

    // A new install opens Settings with the setup tour running. Starting it arms nothing.
    private async Task StartSetupTourAsync()
    {
        await ShowNativeWorkspaceAsync("Settings");
        setupGuide?.Begin();
    }

    private bool CanNavigateWorkspace(string target) =>
        !closed && !transition && modalDepth == 0 &&
        (!(target is "Deleted" or "Recently Deleted") || AppSettings.Current.TrashRetentionDays!=0) &&
        ((!libraryMutation && !session.MutationActive) || (target == "Jobs" && RecoveryAllowsJobs));

    private async Task ChangeNativeWorkspaceAsync(string target, int? setupStep = null)
    {
        if(target=="Recently Deleted"&&!CanNavigateWorkspace(target))return;
        if(target is "Jobs" or "Keys")
        {
            if(!CanNavigateWorkspace(target))return;
            if(target=="Jobs"&&JobsPageOpen){FocusJobsPage();return;}
            await ShowInWindowOverlayAsync(target=="Jobs"?"Media jobs and recovery":UiText.Get("settings.shortcuts.title"),target=="Jobs"?820:900,
                overlay=>target=="Jobs"?BuildJobsWorkspace(overlay):BuildKeysWorkspace(overlay),contentOwnsScroll:true);
            return;
        }
        if(transition||!DismissJobsPage()||((page is "Player" or "Editor")&&!await LeaveMediaAsync(rememberEditor:true)))return;
        DetachTrashWorkspace();LeaveSettingsWorkspace();
        StopDiscoveryView();queryGeneration++;queryLifetime?.Cancel();
        PauseGalleryChanges();
        page=target;
        bool showHeader=target=="Recently Deleted";
        GalleryHeader.Visibility=showHeader?Visibility.Visible:Visibility.Collapsed;
        Grid.SetRow(OtherWorkspace,showHeader?1:0);Grid.SetRowSpan(OtherWorkspace,showHeader?1:2);
        GalleryList.Visibility=Visibility.Collapsed;
        SelectionBar.Visibility=Visibility.Collapsed;OtherWorkspace.Visibility=Visibility.Visible;
        Heading.Children.Clear();GalleryActions.Children.Clear();
        if(showHeader)Append(Heading,T(target,16,"Fg1",true));
        if(target=="Editor")
        {
            var content=new StackPanel
            {
                HorizontalAlignment=HorizontalAlignment.Center,
                VerticalAlignment=VerticalAlignment.Center
            };
            content.Children.Add(T("Open a clip to edit",20,"Fg1",true));
            var open=Btn("Open file",async()=>await OpenFileAsync(),"folder","StandardButton",32,"OpenStandaloneFile");
            open.HorizontalAlignment=HorizontalAlignment.Center;
            open.Margin=new Thickness(0,12,0,0);
            content.Children.Add(open);
            OtherWorkspace.Content=content;
        }
        else if(target=="Settings")
        {
            if (LiveRecorderAllowed && setupGuide == null)
            {
                var settings = AppSettings.Current;
                var host = App.Host!;
                setupGuide = new(settings, () => CanNavigateSetup() && LiveRecorderAllowed && ReferenceEquals(App.Host, host),
                    step => NativeSettingCommit.Change(() => settings.GuidedSetupStep, value => settings.GuidedSetupStep = value, (int?)step),
                    host.RequestBeginSetupReviewAsync, host.RequestCompleteSetupAsync, NavigateSetupStep);
            }
            var model=new NativeSettingsModel(theme,dense,interfaceScale,defaultOpenMode,AppSettings.Current.RecordFps,
                RecordingPresets.FrameRates.ToArray(),AppSettings.Current.OverlapMode.ToString(),Enum.GetNames<ReplayOverlapMode>());
            var view = new NativeSettingsView(model,
                value=>{if(value=="Custom" && AppSettings.Current.Theme=="Custom"){SetTheme(value);}else if(value is "Dark" or "Onyx" or "Light" or "Slate"){if(NativeSettingCommit.Change(()=>AppSettings.Current.Theme,v=>AppSettings.Current.Theme=v,value))SetTheme(value);}},
                value=>{if(NativeSettingCommit.Change(()=>AppSettings.Current.NativeDenseLayout,v=>AppSettings.Current.NativeDenseLayout=v,value)){dense=value;ApplyViewport();}},
                value=>{if(NativeSettingCommit.Change(()=>AppSettings.Current.NativeInterfaceScale,v=>AppSettings.Current.NativeInterfaceScale=v,value,valid:v=>v is 1 or 1.15 or 1.3))SetScale(value);},
                value=>{if(NativeSettingCommit.Change(()=>AppSettings.Current.NativeOpenMode,v=>AppSettings.Current.NativeOpenMode=v,value,valid:v=>v is "Watch" or "Quick Edit" or "Advanced"))defaultOpenMode=value;},
                value=>{NativeSettingCommit.Change(()=>AppSettings.Current.RecordFps,v=>AppSettings.Current.RecordFps=v,value,true,v=>RecordingPresets.FrameRates.Contains(v));},
                value=>{if(Enum.TryParse<ReplayOverlapMode>(value,out var parsed)&&Enum.IsDefined(parsed))NativeSettingCommit.Change(()=>AppSettings.Current.OverlapMode,v=>AppSettings.Current.OverlapMode=v,parsed);},
                ()=>Navigate("Games"),()=>size,SetGallerySize,session.StorageUsageAsync,
                location: setupStep.HasValue ? null : settingsLocation, setupGuide: setupGuide);
            view.TrashRetentionChanged+=UpdateTrashRail;
            view.AttachAudioWarnings(audioWarnings, ShowSettingsAudioWarning);
            view.AttachUpdateSettings(model.Dense);
            view.ShowUpdateAttention(settingsUpdateVersion);
            view.RefreshResourceStatus(lastLiveResources);
            view.WorkspaceSizingChanged=ApplyWorkspaceSizing;
            OtherWorkspace.Content = view;
            if (setupStep is int step) view.SelectSetupStep(step);
            if (setupGuide != null) view.AttachSetupGuide(setupGuide);
        }
        else if(target=="Recently Deleted")
        {
            var trash=BuildTrashWorkspace();
            OtherWorkspace.Content=trash;
            SetRail(true);ApplyViewport();
            await trash.LoadAsync();
            return;
        }
        else
        {
            gamesView=new NativeGamesView(async()=>{try{await GameCatalogRuntime.Discovery.RequestAsync(manual:true);}catch(Exception ex){Log.Failure(DiagnosticCategory.General,"Native game scan failed",ex);Notify("Game scan unavailable.");}},
                ()=>GameCatalogRuntime.Discovery.Pause(),()=>_=RefreshGamesAsync());
            gameActions??=new NativeGameActions(this,RefreshGamesAsync,ShowGameClipsAsync);
            gamesView.Bind(gameActions.Bindings);
            var discordView=gamesView;
            discordView.BindUtilitySettings(async()=>
            {
                if(!ReferenceEquals(gamesView,discordView)||!CanNavigateWorkspace("Settings"))return;
                await ShowNativeWorkspaceAsync("Settings");
                if(OtherWorkspace.Content is NativeSettingsView settings)settings.SelectUtilityPriorityFromShell();
            });
            discordView.BindDiscordSettings(async()=>
            {
                try
                {
                    await NativeDiscordSettings.OpenAsync(this,discordView.DiscordSettingsAnchor);
                    if(ReferenceEquals(gamesView,discordView))await RefreshGamesAsync();
                }
                catch(Exception ex){Log.Failure(DiagnosticCategory.General,"Discord settings unavailable",ex);Notify("Discord settings unavailable.");}
            });
            OtherWorkspace.Content=gamesView;
            if (setupGuide is { OnGamesStep: true })
                setupGuide.Attach(gamesView.SetupCoach, gamesOnly: true);
            GameCatalogRuntime.Discovery.Changed+=DiscoveryChanged;discoverySubscribed=true;
            discoveryRefresh.Tick-=RefreshDiscoveryTick;discoveryRefresh.Tick+=RefreshDiscoveryTick;
            SetRail(true);ApplyViewport();
            await RefreshGamesAsync();
            return;
        }
        SetRail(true);ApplyViewport();
    }
    private async Task ShowGameClipsAsync(string name)
    {
        if(transition||((page is "Player" or "Editor")&&!await LeaveMediaAsync()))return;
        filter="game";filterValue=name;filterLabel=name;ResetGalleryTagFilters();favoritesOnly=false;offset=0;selection.Clear();Search.Text="";searchTimer.Stop();
        await ReturnToLibraryAsync();
    }
    private async void RefreshDiscoveryTick(object? sender,EventArgs e){discoveryRefresh.Stop();await RefreshGamesAsync();}
    private async Task RefreshGamesAsync()
    {
        if(gamesView==null||page!="Games"||closed)return;
        if(refreshingGames)
        {
            // A settings commit or final discovery notification can arrive while an older
            // snapshot is being projected, even after the scanner has stopped.
            refreshGamesPending=true;
            await gamesRefreshCompletion!.Task;
            return;
        }
        refreshingGames=true;
        var completion=gamesRefreshCompletion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        NativeGamesView? target=null;
        try
        {
            do
            {
                refreshGamesPending=false;
                if(closed||page!="Games"||gamesView is not {} current)break;
                target=current;
                await RefreshGamesProjectionAsync(current);
            }while(refreshGamesPending);
        }
        finally
        {
            refreshGamesPending=false;refreshingGames=false;gamesRefreshCompletion=null;
            completion.TrySetResult();
            if(!closed&&gamesView!=null&&(!ReferenceEquals(target,gamesView)||GameCatalogRuntime.Discovery.IsRunning))DiscoveryChanged();
        }
    }
    private async Task RefreshGamesProjectionAsync(NativeGamesView target)
    {
        try
        {
            var state=AppSettings.Current.Games??new();
            bool scanning=GameCatalogRuntime.Discovery.IsRunning;
            string status=GameCatalogRuntime.Discovery.Status;
            if(!scanning)status=(state.AutoScan?"Automatic discovery on. ":"Automatic discovery off. Saved games remain; scan manually to find more. ")+
                (string.IsNullOrWhiteSpace(status)?"No scan status.":"Last scan/status: "+status);
            var ignored=(AppSettings.Current.IgnoredGameIssues??[]).ToHashSet(StringComparer.Ordinal);
            var projected=await Task.Run(()=>
            {
                var activeEntries=GameCatalogRuntime.Rows(state);
                var entries=StoreDiscoveryPreferences.DisplayRows(state);
                var offline=entries.Where(entry=>entry.IsUnverified).Select(entry=>entry.Id).Concat(state.OfflineIds).ToHashSet(StringComparer.Ordinal);
                var catalog=new GameCatalogIndex(new(activeEntries,[],0,false,default),CatalogClaims.BlockedExecutables(state));
                var rows=entries.Select(entry=>
                {
                    var row=new GamesSettingsView.GameRow(entry);
                    row.Update(entry,offline.Contains(entry.Id),state.BlockedExecutables,catalog);
                    row.SetUnavailableExecutables(entry.Executables.Where(p=>!File.Exists(p)).ToArray());
                    row.EvaluateIssue(ignored,scanning);
                    return new NativeGameRow(entry.Id,entry.DisplayName,entry.Source.ToString(),offline.Contains(entry.Id)?"Catalog entry; installation not verified. Refresh the enabled source to verify.":row.Summary,row.CaptureEnabled,row.DetectionReady&&!offline.Contains(entry.Id),row.HasIssue?row.IssueReason:null);
                }).OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ToArray();
                return (rows,entries);
            },lifetime.Token);
            if(!closed&&ReferenceEquals(target,gamesView)){gameActions?.UpdateEntries(projected.entries);target.Present(projected.rows,status,scanning);}
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.General,"Native game catalog read failed",ex);if(ReferenceEquals(target,gamesView))target.Present([],"Game catalog unavailable.",false);}

    }
}
