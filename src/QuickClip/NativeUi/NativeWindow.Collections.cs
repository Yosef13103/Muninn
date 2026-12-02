using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Discovery;
using System.Collections.Immutable;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private sealed record CollectionChoice(LibraryCollection? Definition,string Label);
    private sealed record OrganizationScope(string? Id,string Label);
    private static OrganizationScope[] OrganizationScopes(GameOrganizationSelection selected,IEnumerable<string?> definitions,string? context,string globalLabel)
    {
        var games=GameCatalogRuntime.Rows(AppSettings.Current.Games??new());
        var ids=games.Select(g=>g.Id).Concat(selected.KnownGameIds).Concat(definitions).Append(context)
            .Where(id=>GameRecordingPolicy.IsId(id,256)).OfType<string>().Distinct(StringComparer.Ordinal);
        return [new(null,globalLabel),..ids.Select(id=>{
            var label=games.FirstOrDefault(g=>g.Id==id)?.DisplayName;
            return new OrganizationScope(id,label==null?id:label+" ("+id+")");
        }).OrderBy(s=>s.Label,StringComparer.CurrentCultureIgnoreCase).ThenBy(s=>s.Id,StringComparer.Ordinal)];
    }
    // Display-name filters can aggregate several catalogue or legacy identities.
    // Only an exact identity filter or a selected indexed recording supplies scope.
    private string? OrganizationContextScope()=>CurrentOrganizationGame()?.GameId??(filter is "game-id" or "game-root"?filterValue:null);
    private static string ScopeLabel(OrganizationScope[] scopes,string? id)=>scopes.FirstOrDefault(s=>s.Id==id)?.Label??id??"Global";
    private void ApplyOrganizationFilter(string kind,string value,string label)
    {
        filter=kind;filterValue=value;filterLabel=label;offset=0;selection.Clear();
        if(width<=1100){drawer=false;ApplyViewport();}
    }
    private async Task ManageCollectionsAsync(string? singleId=null)
    {
        if(closed||transition||libraryMutation||session.MutationActive||!libraryReady||!IsGallery)return;
        libraryMutation=true;
        try
        {
            var selected=singleId!=null?new[]{singleId}:selection.ToArray();
            var organization=await session.OrganizationSelectionAsync(selected,lifetime.Token);
            var all=await session.CollectionsAsync(lifetime.Token);
            var context=selected.Length==0?(OrganizationContextScope()??(filter=="folder"?all.FirstOrDefault(c=>c.Id.ToString("D")==filterValue)?.GameId:null)):null;
            string? scope=organization.SingleKnownGame??context;
            var scopes=OrganizationScopes(organization,all.Select(c=>c.GameId),scope,"Legacy global folders");
            (string Kind,string Value,string Label)? requestedFilter=null;
            bool changed=false;
            await ShowInWindowOverlayAsync("Game folders",620,overlay=>{
            var layout=new LibraryDialogLayout("GameFolders");
            var body=layout.Body;
            layout.Header.Children.Add(T("Game folders",18,"Fg1",true));
            var description=T("Assign a game-local folder or an existing legacy global folder. Cross-game collections are separate reference sets.",13,"Fg2");
            description.TextWrapping=TextWrapping.Wrap;body.Children.Add(description);
            var saves=T("Each action saves immediately. Create, Rename and Apply color save their respective fields; unapplied fields are not saved on close.",12,"Fg2");
            saves.TextWrapping=TextWrapping.Wrap;body.Children.Add(saves);
            var scopeChoice=new ComboBox{ItemsSource=scopes,DisplayMemberPath="Label",SelectedItem=scopes.FirstOrDefault(s=>s.Id==scope)??scopes[0],Margin=new Thickness(0,8,0,0)};
            Auto(scopeChoice,"FolderGameScope","Game folder scope");body.Children.Add(scopeChoice);
            var status=T("",12,"Fg2");status.TextWrapping=TextWrapping.Wrap;layout.Finish(status);
            var list=new ListBox{DisplayMemberPath="Label",MinHeight=80,MaxHeight=190,Margin=new Thickness(0,8,0,6)};
            Auto(list,"CollectionList","Library collections");body.Children.Add(list);
            var name=new TextBox{MaxLength=64,MinHeight=32,Margin=new Thickness(0,6,0,6)};
            Auto(name,"CollectionName","Collection name");body.Children.Add(name);
            var color=OrganizationColorPicker("FolderColor","Folder color");body.Children.Add(color);
            var actions=new WrapPanel{Margin=new Thickness(0,4,0,0)};
            var associate=new CheckBox{Content="Associate selected recordings without a game identity with this game's identity",Visibility=Visibility.Collapsed,Margin=new Thickness(0,6,0,6)};
            Auto(associate,"AssociateUnknownGame","Associate recordings without a game identity");body.Children.Add(associate);body.Children.Add(actions);

            var confirmation=new StackPanel{Visibility=Visibility.Collapsed};
            var removalWarning=T("Remove this folder and its memberships? Recordings are retained.",13,"Fg2");
            removalWarning.TextWrapping=TextWrapping.Wrap;confirmation.Children.Add(removalWarning);
            var confirmActions=new WrapPanel();confirmation.Children.Add(confirmActions);body.Children.Add(confirmation);
            LibraryCollection? armed=null;
            void Disarm(){armed=null;confirmation.Visibility=Visibility.Collapsed;}
            LibraryCollection? Current()=>(list.SelectedItem as CollectionChoice)?.Definition;
            void DisplayAssociation()
            {
                var game=Current()?.GameId;
                associate.IsChecked=false;
                associate.Visibility=organization.UnknownCount>0&&game!=null&&organization.CanAssign(game)?Visibility.Visible:Visibility.Collapsed;
                if(associate.Visibility==Visibility.Visible)
                    associate.Content=$"Associate {organization.UnknownCount} recording(s) without a game identity with {ScopeLabel(scopes,game)} (library only)";
            }
            string loadedName="";string? loadedColor=null;bool reloading=false;
            Action updateDismiss=()=>{};
            bool Dirty()=>name.Text!=loadedName||ChosenOrganizationColor(color)!=loadedColor||associate.IsChecked==true;
            void ResetDraft()
            {
                name.Text=loadedName;SelectOrganizationColor(color,loadedColor);associate.IsChecked=false;Disarm();updateDismiss();
            }
            void LoadDraft()
            {
                loadedName=Current()?.Name??"";loadedColor=Current()?.Color;DisplayAssociation();ResetDraft();
            }
            bool CanNavigate()
            {
                if(!Dirty())return true;
                status.Text="Apply or discard the unapplied fields before changing the folder or game.";return false;
            }
            void Populate(Guid? id=null)
            {
                var choices=new[]{new CollectionChoice(null,"No folder (game root)")}.Concat(all.Where(c=>c.AppliesTo(scope)).Select(c=>new CollectionChoice(c,
                    c.GameId==null?c.Name+" (legacy global folder)":c.Name+" ("+ScopeLabel(scopes,c.GameId)+")"))).ToArray();
                reloading=true;
                try{list.ItemsSource=choices;list.SelectedItem=choices.FirstOrDefault(c=>c.Definition?.Id==id)??choices[0];LoadDraft();}
                finally{reloading=false;}
            }
            async Task ReloadAsync(Guid? id=null,bool keepName=false,bool keepColor=false,bool keepAssociation=false)
            {
                string draftName=name.Text;var draftColor=ChosenOrganizationColor(color);bool draftAssociation=associate.IsChecked==true;
                all=await session.CollectionsAsync(lifetime.Token);Populate(id);
                if(keepName)name.Text=draftName;
                if(keepColor)SelectOrganizationColor(color,draftColor);
                if(keepAssociation&&associate.Visibility==Visibility.Visible)associate.IsChecked=draftAssociation;
                updateDismiss();
            }
            list.SelectionChanged+=(_,e)=>{
                if(reloading)return;
                if(!CanNavigate())
                {
                    reloading=true;
                    try{list.SelectedItem=e.RemovedItems.Count>0?e.RemovedItems[0]:null;}
                    finally{reloading=false;}
                    return;
                }
                LoadDraft();
            };
            name.TextChanged+=(_,_)=>updateDismiss();
            color.SelectionChanged+=(_,_)=>updateDismiss();
            associate.Checked+=(_,_)=>updateDismiss();associate.Unchecked+=(_,_)=>updateDismiss();
            async Task Perform(Func<Task> work)
            {
                if(overlay.Busy)return;
                overlay.Busy=true;actions.IsEnabled=list.IsEnabled=name.IsEnabled=confirmation.IsEnabled=scopeChoice.IsEnabled=associate.IsEnabled=color.IsEnabled=false;updateDismiss();
                try{await work();}
                catch(OperationCanceledException){}
                catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native collection operation rejected",ex);status.Text=ex is LibraryConflictException or ArgumentException or IOException?ex.Message:"Collection operation rejected. Refresh and try again.";}
                finally{overlay.Busy=false;actions.IsEnabled=list.IsEnabled=name.IsEnabled=confirmation.IsEnabled=scopeChoice.IsEnabled=associate.IsEnabled=color.IsEnabled=true;updateDismiss();}
            }
            var createGlobal=Btn("Create legacy global folder",async()=>await Perform(async()=>{
                var created=await session.CreateCollectionAsync(name.Text,lifetime.Token,color:ChosenOrganizationColor(color));
                changed=true;await ReloadAsync(created.Id);status.Text="Legacy global folder created; media unchanged.";
            }),"plus","GhostButton",32,"CreateCollection");Append(actions,createGlobal);
            var createScoped=Btn("Create game folder",async()=>await Perform(async()=>{
                if(scope==null)throw new ArgumentException("Choose a game scope.");
                var created=await session.CreateCollectionAsync(name.Text,lifetime.Token,scope,ChosenOrganizationColor(color));
                changed=true;await ReloadAsync(created.Id);status.Text="Game-specific folder created; media unchanged.";
            }),null,"PrimaryButton",32,"CreateScopedFolder");Append(actions,createScoped,6);
            Append(actions,Btn("Rename",async()=>await Perform(async()=>{
                if(Current() is not {} current){status.Text="Select a collection to rename.";return;}
                await session.RenameCollectionAsync(current,name.Text,lifetime.Token);
                changed=true;await ReloadAsync(current.Id,keepColor:true,keepAssociation:true);status.Text="Collection renamed.";
            }),null,"GhostButton",32,"RenameCollection"),6);
            Append(actions,Btn("Apply color",async()=>await Perform(async()=>{
                if(Current() is not {} current){status.Text="Select a folder first.";return;}
                await session.SetCollectionColorAsync(current,ChosenOrganizationColor(color),lifetime.Token);
                changed=true;await ReloadAsync(current.Id,keepName:true,keepAssociation:true);status.Text="Folder color saved.";
            }),null,"GhostButton",32,"ApplyFolderColor"),6);
            Append(actions,Btn("Remove folder",()=>{if(!CanNavigate())return;if(Current() is {} current){armed=current;confirmation.Visibility=Visibility.Visible;}},null,"GhostButton",32,"DeleteCollection"),6);
            Append(confirmActions,Btn("Keep folder",Disarm));
            Append(confirmActions,Btn("Confirm removal",async()=>await Perform(async()=>{
                if(armed is not {} expected||Current()!=expected||!CanNavigate())return;
                Disarm();await session.DeleteCollectionAsync(expected,lifetime.Token);changed=true;
                await ReloadAsync();status.Text="Folder removed; recordings retained.";
            }),null,"PrimaryButton",32,"ConfirmFolderRemoval"),6);
            var assign=Btn($"Assign {selected.Length} selected",async()=>await Perform(async()=>{
                if(selected.Length==0)return;
                var current=Current();
                int count=await session.AssignGameFolderAsync(selected,current,associate.IsChecked==true,lifetime.Token);
                changed=true;organization=await session.OrganizationSelectionAsync(selected,lifetime.Token);
                status.Text=$"{count} clip membership(s) updated. Media unchanged.";await ReloadAsync(current?.Id,keepName:true,keepColor:true);
            }),null,"GhostButton",32,"AssignCollection");assign.IsEnabled=selected.Length>0;Append(actions,assign,6);
            Append(actions,Btn("View folder clips",()=>{
                if(!CanNavigate())return;if(Current() is not {} item){status.Text="Select a folder first.";return;}
                requestedFilter=("folder",item.Id.ToString("D"),item.Name+" · "+ScopeLabel(scopes,item.GameId));overlay.Complete();
            },null,"GhostButton",32,"ViewGameFolderClips"),6);
            Append(actions,Btn("View game clips",()=>{
                if(!CanNavigate())return;if(scope==null){status.Text="Select a game scope.";return;}
                requestedFilter=("game-id",scope,ScopeLabel(scopes,scope));overlay.Complete();
            },null,"GhostButton",32,"ViewScopedGameClips"),6);
            {
                string GameScope()=>scope??throw new ArgumentException("Select a game scope.");
                var routing=new StackPanel{Margin=new Thickness(0,10,0,0)};
                routing.Children.Add(T("Future recordings — game folder",13,"Fg1",true));
                var hint=T("Default uses the game root. Automatic uses an explicit executable link first; otherwise a verified, uniquely identified related title can use its discovered folder. Unknown titles use the root. Linking a shared executable explicitly applies the same folder to every recording with that path. Existing recordings are unchanged.",12,"Fg2");
                hint.TextWrapping=TextWrapping.Wrap;routing.Children.Add(hint);
                GameCollectionPreference Preference()=>AppSettings.Current.RecordingCollections?.GetValueOrDefault(GameScope())??new();
                var executables=new ComboBox{MaxWidth=500};
                Auto(executables,"CollectionExecutable","Verified gameplay executable");
                routing.Children.Add(executables);
                var state=T("",12,"Fg2");state.TextWrapping=TextWrapping.Wrap;routing.Children.Add(state);
                void DisplayPreference()
                {
                    if(scope==null)return;
                    var preference=Preference();
                    var executable=executables.SelectedItem as string;
                    var automatic=preference with{Automatic=true};
                    var link=automatic.Resolve(executable);
                    bool explicitLink=executable!=null&&automatic.Executables?.Keys.Any(k=>StringComparer.OrdinalIgnoreCase.Equals(CatalogPaths.LocalPath(k),executable))==true;
                    var detected=executable==null||explicitLink?null:GameCatalogRuntime.Match(executable,true).Entry;
                    bool titleRouting=detected!=null&&detected.Id==scope&&!detected.RelatedTitles.IsDefaultOrEmpty;
                    string FolderName(Guid? id)=>id==null?"game root":all.FirstOrDefault(c=>c.Id==id&&c.AppliesTo(scope))?.Name??"unavailable folder (root fallback)";
                    state.Text="Mode: "+(preference.Automatic?"automatic":FolderName(preference.ManualCollection))+
                        (executable==null?"\nNo uniquely verified executable.": "\nSelected executable: "+(titleRouting?"verified related title, otherwise game root":FolderName(link)));
                }
                executables.SelectionChanged+=(_,_)=>DisplayPreference();
                var routingActions=new WrapPanel();routing.Children.Add(routingActions);body.Children.Add(routing);
                async Task SaveRoute(Func<GameCollectionPreference,GameCollectionPreference> update)
                {
                    routingActions.IsEnabled=false;executables.IsEnabled=false;
                    try{await Perform(async()=>{
                        var next=update(Preference());
                        if(!RecordingCollections.SavePreference(GameScope(),next))throw new IOException("Unable to save recording folder.");
                        changed=true;DisplayPreference();status.Text=AppSettings.SaveDisabled?"Recording folder updated for preview session.":"Recording folder preference saved.";
                        await Task.CompletedTask;
                    });}
                    finally{routingActions.IsEnabled=true;executables.IsEnabled=true;}
                }
                Guid SelectedFolder()
                {
                    if(Current() is not {} item||!item.AppliesTo(GameScope()))throw new ArgumentException("Select a folder belonging to this game.");
                    return item.Id;
                }
                Append(routingActions,Btn("Default root",async()=>await SaveRoute(p=>p with{Automatic=false,ManualCollection=null}),null,"GhostButton",30,"FolderDefaultRoot"));
                Append(routingActions,Btn("Use selected folder",async()=>await SaveRoute(p=>p with{Automatic=false,ManualCollection=SelectedFolder()}),null,"GhostButton",30,"FolderManualDefault"),4);
                Append(routingActions,Btn("Automatic",async()=>await SaveRoute(p=>p with{Automatic=true,ManualCollection=null}),null,"GhostButton",30,"FolderAutomatic"),4);
                Append(routingActions,Btn("Link / replace executable",async()=>await SaveRoute(p=>{
                    if(executables.SelectedItem is not string path||!VerifiedExecutable(path,GameScope()))throw new ArgumentException("Choose a verified gameplay executable.");
                    var links=p.Executables??ImmutableDictionary<string,Guid>.Empty;
                    return p with{Executables=links.RemoveRange(links.Keys.Where(k=>StringComparer.OrdinalIgnoreCase.Equals(CatalogPaths.LocalPath(k),path))).SetItem(path,SelectedFolder())};
                }),null,"GhostButton",30,"FolderLinkExecutable"),4);
                Append(routingActions,Btn("Remove executable link",async()=>await SaveRoute(p=>{
                    if(executables.SelectedItem is not string path)throw new ArgumentException("Select an executable.");
                    var links=p.Executables??ImmutableDictionary<string,Guid>.Empty;
                    return p with{Executables=links.RemoveRange(links.Keys.Where(k=>StringComparer.OrdinalIgnoreCase.Equals(CatalogPaths.LocalPath(k),path)))};
                }),null,"GhostButton",30,"FolderUnlinkExecutable"),4);
                void RefreshScope()
                {
                    scope=(scopeChoice.SelectedItem as OrganizationScope)?.Id;
                    createGlobal.Visibility=scope==null?Visibility.Visible:Visibility.Collapsed;
                    createScoped.Visibility=scope!=null?Visibility.Visible:Visibility.Collapsed;
                    routing.Visibility=scope!=null?Visibility.Visible:Visibility.Collapsed;
                    Populate();
                    var paths=scope==null?[]:GameCatalogRuntime.Rows(AppSettings.Current.Games??new()).FirstOrDefault(e=>e.Id==scope)?.Executables
                        .Select(CatalogPaths.LocalPath).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
                        .Where(p=>VerifiedExecutable(p,GameScope())).ToArray()??[];
                    executables.ItemsSource=paths;executables.SelectedIndex=paths.Length>0?0:-1;
                    DisplayPreference();
                }
                scopeChoice.SelectionChanged+=(_,e)=>{
                    if(reloading)return;
                    if(!CanNavigate())
                    {
                        reloading=true;
                        try{scopeChoice.SelectedItem=e.RemovedItems.Count>0?e.RemovedItems[0]:null;}
                        finally{reloading=false;}
                        return;
                    }
                    RefreshScope();
                };
                RefreshScope();
            }
            updateDismiss=BindLibraryDialogDismiss(overlay,layout,Dirty,ResetDraft,"CloseCollections",()=>armed!=null);
            overlay.InitialFocus=scopeChoice;return layout.Root;
            },contentOwnsScroll:true);
            if(requestedFilter is {} request)
            {
                ApplyOrganizationFilter(request.Kind,request.Value,request.Label);
                await RefreshAsync(changed);return;
            }
            if(!changed)return;
            if(filter=="folder")
            {
                var current=(await session.CollectionsAsync(lifetime.Token)).FirstOrDefault(c=>c.Id.ToString("D")==filterValue);
                if(current==null)ApplyOrganizationFilter("all","","All clips");
                else filterLabel=current.Name+" · "+ScopeLabel(scopes,current.GameId);
            }
            await RefreshAsync(true,preserveScroll:true);
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native collection management unavailable",ex);Notify("Collection management unavailable.");}
        finally{libraryMutation=false;if(!closed)BuildHeader();}
    }

    private static bool VerifiedExecutable(string path,string scope)
    {
        var match=GameCatalogRuntime.Match(path,true);
        return match.Kind==CatalogMatchKind.Game&&match.Entry?.Id==scope;
    }
    private sealed record TagChoice(LibraryTagDefinition Definition,string Label);
    private async Task BulkTagsAsync(string? singleId=null)
    {
        if(closed||transition||libraryMutation||session.MutationActive||!libraryReady||!IsGallery)return;
        libraryMutation=true;bool changed=false;
        try
        {
            var ids=singleId!=null?new[]{singleId}:selection.ToArray();
            var organization=await session.OrganizationSelectionAsync(ids,lifetime.Token);
            var definitions=await session.TagsAsync(lifetime.Token);
            var context=ids.Length==0?(OrganizationContextScope()??(filter=="tag-definition"?definitions.FirstOrDefault(t=>t.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)==filterValue)?.GameId:null)):null;
            string? scope=organization.SingleKnownGame??context;
            var scopes=OrganizationScopes(organization,definitions.Select(t=>t.GameId),scope,"Global tags");
            (string Kind,string Value,string Label)? requestedFilter=null;
            await ShowInWindowOverlayAsync("Manage tags",580,overlay=>{
                var body=new StackPanel();
                body.Children.Add(T("Manage tags",20,"Fg1",true));
                var detail=T("Choose a specific tag definition. Game-local tags are independent of global tags and folders. View tag clips and scoped sidebar tags open that exact definition.",13,"Fg2");
                detail.TextWrapping=TextWrapping.Wrap;body.Children.Add(detail);
                var scopeChoice=new ComboBox{ItemsSource=scopes,DisplayMemberPath="Label",SelectedItem=scopes.FirstOrDefault(s=>s.Id==scope)??scopes[0],Margin=new Thickness(0,8,0,0)};
                Auto(scopeChoice,"TagGameScope","Game tag scope");body.Children.Add(scopeChoice);
                var list=new ListBox{DisplayMemberPath="Label",MaxHeight=230,MinHeight=100,Margin=new Thickness(0,10,0,6)};
                Auto(list,"TagDefinitionList","Tag definitions");body.Children.Add(list);
                var name=new TextBox{MaxLength=ClipDetails.MaxTagLength,Margin=new Thickness(0,6,0,6)};
                Auto(name,"BulkTagName","Tag name");body.Children.Add(name);
                var color=OrganizationColorPicker("TagColor","Tag color");body.Children.Add(color);
                var feedback=T("",12,"Fg2");feedback.TextWrapping=TextWrapping.Wrap;body.Children.Add(feedback);
                var actions=new WrapPanel();body.Children.Add(actions);
                var confirmation=new StackPanel{Visibility=Visibility.Collapsed};body.Children.Add(confirmation);
                confirmation.Children.Add(T("Remove this tag and its assignments? No recordings will be deleted.",12,"Fg2"));
                var confirmActions=H();confirmation.Children.Add(confirmActions);
                var conversionConfirmation=new StackPanel{Visibility=Visibility.Collapsed};body.Children.Add(conversionConfirmation);
                var conversionText=T("",12,"Fg2");conversionText.TextWrapping=TextWrapping.Wrap;conversionConfirmation.Children.Add(conversionText);
                var conversionActions=H();conversionConfirmation.Children.Add(conversionActions);
                LibraryTagDefinition? Current()=>(list.SelectedItem as TagChoice)?.Definition;
                LibraryTagDefinition? armed=null,armedConversion=null;
                void Disarm(){armed=null;armedConversion=null;confirmation.Visibility=conversionConfirmation.Visibility=Visibility.Collapsed;}
                void Populate(long? id=null)
                {
                    var rows=definitions.Where(t=>t.AppliesTo(scope)).Select(t=>new TagChoice(t,t.Name+(t.GameId==null?" (global)":" ("+ScopeLabel(scopes,t.GameId)+")"))).ToArray();
                    list.ItemsSource=rows;list.SelectedItem=rows.FirstOrDefault(x=>x.Definition.Id==id);
                }
                async Task Reload(long? id=null){definitions=await session.TagsAsync(lifetime.Token);Populate(id);}
                list.SelectionChanged+=(_,_)=>{name.Text=Current()?.Name??"";SelectOrganizationColor(color,Current()?.Color);Disarm();};
                async Task Perform(Func<Task> work)
                {
                    if(overlay.Busy)return;
                    overlay.Busy=true;actions.IsEnabled=list.IsEnabled=name.IsEnabled=confirmation.IsEnabled=conversionConfirmation.IsEnabled=scopeChoice.IsEnabled=color.IsEnabled=false;
                    try{await work();}
                    catch(OperationCanceledException){}
                    catch(Exception ex){SelectOrganizationColor(color,Current()?.Color);Log.Failure(DiagnosticCategory.Library,"Tag operation rejected",ex);feedback.Text=ex is LibraryConflictException or ArgumentException?ex.Message:"Operation unavailable; refresh and try again.";}
                    finally{overlay.Busy=false;actions.IsEnabled=list.IsEnabled=name.IsEnabled=confirmation.IsEnabled=conversionConfirmation.IsEnabled=scopeChoice.IsEnabled=color.IsEnabled=true;}
                }
                async Task Create(string? game)=>await Perform(async()=>{
                    var tag=await session.CreateTagAsync(name.Text,game,lifetime.Token,ChosenOrganizationColor(color));changed=true;await Reload(tag.Id);feedback.Text="Tag created.";
                });
                var globalCreate=Btn("Create global tag",async()=>await Create(null),null,"GhostButton",32,"CreateGlobalTag");
                Append(actions,globalCreate);
                var scopedCreate=Btn("Create game tag",async()=>await Create(scope??throw new ArgumentException("Choose a game scope.")),null,"PrimaryButton",32,"CreateGameTag");
                Append(actions,scopedCreate,6);
                Append(actions,Btn("View tag clips",()=>{
                    if(Current() is not {} tag){feedback.Text="Select a tag definition first.";return;}
                    requestedFilter=("tag-definition",tag.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),"#"+tag.Name+" · "+ScopeLabel(scopes,tag.GameId));
                    overlay.Complete();
                },null,"GhostButton",32,"ViewScopedTagClips"),6);
                Append(actions,Btn("Rename",async()=>await Perform(async()=>{
                    if(Current() is not {} tag)return;
                    await session.EditTagAsync(tag,name.Text,lifetime.Token);changed=true;await Reload(tag.Id);feedback.Text="Tag renamed.";
                }),null,"GhostButton",32,"RenameTag"),6);
                Append(actions,Btn("Apply color",async()=>await Perform(async()=>{
                    if(Current() is not {} tag){feedback.Text="Select a tag first.";return;}
                    await session.SetTagDefinitionColorAsync(tag,ChosenOrganizationColor(color),lifetime.Token);
                    changed=true;await Reload(tag.Id);feedback.Text="Tag color saved.";
                }),null,"GhostButton",32,"ApplyTagColor"),6);
                Append(actions,Btn("Delete tag",()=>{if(Current() is {} tag){Disarm();armed=tag;confirmation.Visibility=Visibility.Visible;}},null,"GhostButton",32,"DeleteTag"),6);
                Append(actions,Btn("Make folder",()=>{
                    if(Current() is not {} tag){feedback.Text="Select a tag definition first.";return;}
                    Disarm();armedConversion=tag;
                    conversionText.Text="Convert #"+tag.Name+" into a "+(tag.GameId==null?"global":"game-local")+" folder? All clips with this tag will join that folder; the tag will be removed. Existing folder assignments are never replaced. Video files stay where they are.";
                    conversionConfirmation.Visibility=Visibility.Visible;
                },null,"GhostButton",32,"ConvertTagToFolder"),6);
                Append(conversionActions,Btn("Keep tag",Disarm,null,"GhostButton",32,"CancelTagConversion"));
                Append(conversionActions,Btn("Confirm conversion",async()=>await Perform(async()=>{
                    if(armedConversion is not {} tag||Current()!=tag)return;
                    Disarm();int count=await session.ConvertTagToCollectionAsync(tag,lifetime.Token);
                    changed=true;await Reload();feedback.Text=$"Folder created with {count} clip(s). Video files unchanged.";
                }),null,"PrimaryButton",32,"ConfirmTagConversion"),6);
                Append(confirmActions,Btn("Keep tag",Disarm));
                Append(confirmActions,Btn("Confirm removal",async()=>await Perform(async()=>{
                    if(armed is not {} tag||Current()!=tag)return;
                    Disarm();await session.EditTagAsync(tag,null,lifetime.Token);changed=true;await Reload();feedback.Text="Tag and assignments removed.";
                }),null,"PrimaryButton",32,"ConfirmTagRemoval"),6);
                async Task Apply(bool add)=>await Perform(async()=>{
                    if(Current() is not {} tag){feedback.Text="Select a tag definition first.";return;}
                    if(!organization.CanTag(tag.GameId)){feedback.Text="This tag belongs to another game, or a selected clip has no game identity. Associate unknown clips through game folders first.";return;}
                    int count=await session.ApplyTagDefinitionAsync(ids,tag,add,lifetime.Token);changed=true;feedback.Text=$"{count} clip(s) updated.";
                });
                if(ids.Length is >0 and <=256)
                {
                    Append(actions,Btn("Add to selected",async()=>await Apply(true),null,"GhostButton",32,"BulkTagAdd"),6);
                    Append(actions,Btn("Remove from selected",async()=>await Apply(false),null,"GhostButton",32,"BulkTagRemove"),6);
                }
                Append(actions,Btn("Close",overlay.Complete,null,"GhostButton",32,"BulkTagCancel"),6);
                void RefreshScope()
                {
                    scope=(scopeChoice.SelectedItem as OrganizationScope)?.Id;
                    scopedCreate.Visibility=scope==null?Visibility.Collapsed:Visibility.Visible;
                    Populate();
                }
                scopeChoice.SelectionChanged+=(_,_)=>RefreshScope();
                RefreshScope();overlay.InitialFocus=scopeChoice;overlay.AllowOutsideDismiss=()=>true;return body;
            });
            if(changed)
            {
                try{await ReconcileGalleryTagFiltersAsync(lifetime.Token);}
                catch(OperationCanceledException){throw;}
                catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Tag filter refresh unavailable",ex);Notify("Tag filters retained; refresh to retry.");}
            }
            if(requestedFilter is {} request)
            {
                ApplyOrganizationFilter(request.Kind,request.Value,request.Label);
                await RefreshAsync(changed);return;
            }
            if(changed)
            {
                if(filter=="tag-definition")
                {
                    var current=(await session.TagsAsync(lifetime.Token)).FirstOrDefault(t=>t.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)==filterValue);
                    if(current==null)ApplyOrganizationFilter("all","","All clips");
                    else filterLabel="#"+current.Name+" · "+ScopeLabel(scopes,current.GameId);
                }
                await RefreshAsync(true,preserveScroll:true);
            }
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Tag manager unavailable",ex);Notify("Tag management unavailable.");}
        finally{libraryMutation=false;if(!closed)BuildHeader();}
    }
}
