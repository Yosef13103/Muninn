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
    private sealed record CollectionChoice(LibraryCollection? Definition,string Label,string Subtitle)
    {
        public Brush Swatch => Definition?.Color is { } color ? B(color) : Brushes.Transparent;
        public string AccessibleLabel => Label + " — " + Subtitle;
    }

    // Shared native settings surfaces and actual Games-row selection styling.
    // The cards reflow vertically when the modal is constrained by the viewport.
    private static StackPanel FolderSection(Panel parent,string title,string description,string id)
    {
        var content=new StackPanel();
        var card=Surface("Raised",10);
        card.BorderThickness=new Thickness(1);Res(card,Border.BorderBrushProperty,"Line");
        card.Padding=new Thickness(14);card.Margin=new Thickness(0,0,0,12);card.Child=content;
        Auto(card,id,title);
        content.Children.Add(T(title,15,"Fg1",true));
        var hint=T(description,12,"Fg2");hint.TextWrapping=TextWrapping.Wrap;hint.TextTrimming=TextTrimming.None;
        hint.Margin=new Thickness(0,4,0,10);content.Children.Add(hint);
        parent.Children.Add(card);return content;
    }

    private static void FolderField(Panel parent,string label,FrameworkElement field)
    {
        var caption=T(label,12,"Fg2",true);caption.Margin=new Thickness(0,8,0,4);
        parent.Children.Add(caption);parent.Children.Add(field);
    }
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
            var scopes=OrganizationScopes(organization,all.Select(c=>c.GameId),scope,"All games · shared folders");
            // Display names are sufficient unless there are genuinely ambiguous
            // identities. Keep exact IDs as the routing values regardless.
            var gameRows=GameCatalogRuntime.Rows(AppSettings.Current.Games??new());
            scopes=scopes.Select(s=>{
                var entry=gameRows.FirstOrDefault(g=>g.Id==s.Id);
                return entry==null||gameRows.Count(g=>string.Equals(g.DisplayName,entry.DisplayName,StringComparison.OrdinalIgnoreCase))>1
                    ?s:s with{Label=entry.DisplayName};
            }).ToArray();
            (string Kind,string Value,string Label)? requestedFilter=null;
            bool changed=false;
            await ShowInWindowOverlayAsync("Game folders",840,overlay=>{
            var layout=new LibraryDialogLayout("GameFolders");
            var body=layout.Body;
            var heading=H();Append(heading,Glyph("folder",23,"AccentFg"));Append(heading,T("Game folders",20,"Fg1",true),10);
            layout.Header.Children.Add(heading);
            var description=T(selected.Length==0?"Organize your game's library and choose where future clips belong.":$"Organize {selected.Length} selected clip(s) and manage this game's folders.",13,"Fg2");
            description.TextWrapping=TextWrapping.Wrap;description.Margin=new Thickness(0,6,0,0);layout.Header.Children.Add(description);
            var scopeChoice=new ComboBox{ItemsSource=scopes,DisplayMemberPath="Label",SelectedItem=scopes.FirstOrDefault(s=>s.Id==scope)??scopes[0],MinHeight=34};
            Auto(scopeChoice,"FolderGameScope","Game folder scope");FolderField(body,"Game",scopeChoice);
            var status=T("",12,"Fg2");status.TextWrapping=TextWrapping.Wrap;
            System.Windows.Automation.AutomationProperties.SetLiveSetting(status,System.Windows.Automation.AutomationLiveSetting.Polite);
            layout.Finish(status);
            var split=new Grid{Margin=new Thickness(0,14,0,0)};
            split.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            split.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.35,GridUnitType.Star)});
            split.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            split.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var left=new StackPanel();var right=new StackPanel{Margin=new Thickness(12,0,0,0)};
            Grid.SetColumn(right,1);split.Children.Add(left);split.Children.Add(right);body.Children.Add(split);
            split.SizeChanged+=(_,_)=>{
                bool narrow=split.ActualWidth<590;
                Grid.SetColumn(right,narrow?0:1);Grid.SetRow(right,narrow?1:0);
                split.ColumnDefinitions[1].Width=narrow?new GridLength(0):new GridLength(1.35,GridUnitType.Star);
                right.Margin=narrow?new Thickness(0):new Thickness(12,0,0,0);
            };
            var folderPanel=FolderSection(left,"Library folders","Group clips without moving their files.","GameFolderListCard");
            var folderCount=T("",12,"Fg2");folderCount.Margin=new Thickness(0,0,0,6);folderPanel.Children.Add(folderCount);
            var list=new ListBox{MinHeight=104,MaxHeight=288,Margin=new Thickness(0,0,0,8),Background=Brushes.Transparent,BorderThickness=new Thickness(0),Padding=new Thickness(0),HorizontalContentAlignment=HorizontalAlignment.Stretch};
            list.SetResourceReference(ItemsControl.ItemTemplateProperty,"MuninnFolderRowTemplate");
            if(TryFindResource("MuninnGameRow") is Style rowStyle)
            {
                var style=new Style(typeof(ListBoxItem),rowStyle);
                style.Setters.Add(new Setter(System.Windows.Automation.AutomationProperties.NameProperty,new System.Windows.Data.Binding(nameof(CollectionChoice.AccessibleLabel))));
                list.ItemContainerStyle=style;
            }
            TextSearch.SetTextPath(list,nameof(CollectionChoice.Label));
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
            Auto(list,"CollectionList","Library folders");folderPanel.Children.Add(list);
            var details=FolderSection(right,"Folder details","Choose a folder, edit its name or color, or create a new one.","GameFolderDetailsCard");
            var selectedFolder=T("",15,"Fg1",true);selectedFolder.TextWrapping=TextWrapping.Wrap;details.Children.Add(selectedFolder);
            var name=new TextBox{MaxLength=64,MinHeight=34,Margin=new Thickness(0,0,0,4)};
            Auto(name,"CollectionName","Folder name");FolderField(details,"Folder name",name);
            var color=OrganizationColorPicker("FolderColor","Folder color");FolderField(details,"Color",color);
            var actions=new StackPanel{Margin=new Thickness(0,4,0,0)};
            var createActions=new WrapPanel();var editActions=new WrapPanel{Margin=new Thickness(0,8,0,0)};
            actions.Children.Add(createActions);actions.Children.Add(editActions);details.Children.Add(actions);
            var membership=FolderSection(right,"Selected clips","Apply a library folder or return selected clips to the game root. Existing files stay where they are.","GameFolderMembershipCard");
            membership.Visibility=selected.Length>0?Visibility.Visible:Visibility.Collapsed;
            var associate=new CheckBox{Content="Associate selected recordings without a game identity with this game's identity",Visibility=Visibility.Collapsed,Margin=new Thickness(0,6,0,6)};
            Auto(associate,"AssociateUnknownGame","Associate recordings without a game identity");membership.Children.Add(associate);
            var membershipActions=new WrapPanel();membership.Children.Add(membershipActions);
            var navigation=new WrapPanel();folderPanel.Children.Add(navigation);
            var note=T("Folder tags that move files are a separate Gallery action.",12,"Fg2");note.TextWrapping=TextWrapping.Wrap;note.Margin=new Thickness(0,8,0,0);folderPanel.Children.Add(note);
            var confirmation=new StackPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,12,0,0)};
            var removalWarning=T("Remove this folder and its memberships? Recordings are retained.",13,"Fg2");
            removalWarning.TextWrapping=TextWrapping.Wrap;confirmation.Children.Add(removalWarning);
            var confirmActions=new WrapPanel();confirmation.Children.Add(confirmActions);details.Children.Add(confirmation);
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
                loadedName=Current()?.Name??"";loadedColor=Current()?.Color;
                selectedFolder.Text=Current()?.Name??"Game root · no folder selected";
                DisplayAssociation();ResetDraft();
            }
            bool CanNavigate()
            {
                if(!Dirty())return true;
                status.Text="Apply or discard the unapplied fields before changing the folder or game.";return false;
            }
            void Populate(Guid? id=null)
            {
                var choices=new[]{new CollectionChoice(null,"Game root","No library folder")}.Concat(all.Where(c=>c.AppliesTo(scope))
                    .OrderBy(c=>c.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(c=>c.Id)
                    .Select(c=>new CollectionChoice(c,c.Name,c.GameId==null?"Shared across games":"Game folder"))).ToArray();
                folderCount.Text=$"{choices.Length-1} folder(s)";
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
                overlay.Busy=true;actions.IsEnabled=navigation.IsEnabled=membership.IsEnabled=list.IsEnabled=name.IsEnabled=confirmation.IsEnabled=scopeChoice.IsEnabled=associate.IsEnabled=color.IsEnabled=false;updateDismiss();
                try{await work();}
                catch(OperationCanceledException){}
                catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native collection operation rejected",ex);status.Text=ex is LibraryConflictException or ArgumentException or IOException?ex.Message:"Collection operation rejected. Refresh and try again.";}
                finally{overlay.Busy=false;actions.IsEnabled=navigation.IsEnabled=membership.IsEnabled=list.IsEnabled=name.IsEnabled=confirmation.IsEnabled=scopeChoice.IsEnabled=associate.IsEnabled=color.IsEnabled=true;updateDismiss();}
            }
            var createGlobal=Btn("Create shared folder",async()=>await Perform(async()=>{
                var created=await session.CreateCollectionAsync(name.Text,lifetime.Token,color:ChosenOrganizationColor(color));
                changed=true;await ReloadAsync(created.Id);status.Text="Legacy global folder created; media unchanged.";
            }),"folderplus","PrimaryButton",34,"CreateCollection");Append(createActions,createGlobal);
            var createScoped=Btn("Create folder",async()=>await Perform(async()=>{
                if(scope==null)throw new ArgumentException("Choose a game scope.");
                var created=await session.CreateCollectionAsync(name.Text,lifetime.Token,scope,ChosenOrganizationColor(color));
                changed=true;await ReloadAsync(created.Id);status.Text="Game-specific folder created; media unchanged.";
            }),"folderplus","PrimaryButton",34,"CreateScopedFolder");Append(createActions,createScoped);
            var rename=Btn("Save name",async()=>await Perform(async()=>{
                if(Current() is not {} current){status.Text="Select a collection to rename.";return;}
                await session.RenameCollectionAsync(current,name.Text,lifetime.Token);
                changed=true;await ReloadAsync(current.Id,keepColor:true,keepAssociation:true);status.Text="Collection renamed.";
            }),null,"StandardButton",32,"RenameCollection");Append(editActions,rename);
            var applyColor=Btn("Save color",async()=>await Perform(async()=>{
                if(Current() is not {} current){status.Text="Select a folder first.";return;}
                await session.SetCollectionColorAsync(current,ChosenOrganizationColor(color),lifetime.Token);
                changed=true;await ReloadAsync(current.Id,keepName:true,keepAssociation:true);status.Text="Folder color saved.";
            }),null,"StandardButton",32,"ApplyFolderColor");Append(editActions,applyColor,6);
            var remove=Btn("Remove",()=>{if(!CanNavigate())return;if(Current() is {} current){armed=current;confirmation.Visibility=Visibility.Visible;}},null,"GhostButton",32,"DeleteCollection");
            if(remove.Content is Panel removeContent)foreach(var label in removeContent.Children.OfType<TextBlock>())Res(label,TextBlock.ForegroundProperty,"Err");
            Append(editActions,remove,6);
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
            }),null,"PrimaryButton",34,"AssignCollection");assign.IsEnabled=selected.Length>0;Append(membershipActions,assign);
            var viewFolder=Btn("View folder",()=>{
                if(!CanNavigate())return;if(Current() is not {} item){status.Text="Select a folder first.";return;}
                requestedFilter=("folder",item.Id.ToString("D"),item.Name+" · "+ScopeLabel(scopes,item.GameId));overlay.Complete();
            },"folder","GhostButton",32,"ViewGameFolderClips");Append(navigation,viewFolder);
            var viewGame=Btn("View game",()=>{
                if(!CanNavigate())return;if(scope==null){status.Text="Select a game scope.";return;}
                requestedFilter=("game-id",scope,ScopeLabel(scopes,scope));overlay.Complete();
            },null,"GhostButton",32,"ViewScopedGameClips");Append(navigation,viewGame,6);
            {
                string GameScope()=>scope??throw new ArgumentException("Select a game scope.");
                var routeHost=new StackPanel();body.Children.Add(routeHost);
                var routing=FolderSection(routeHost,"Future recordings","Choose which library folder new clips use. This does not change the physical save location or move existing files.","GameFolderRoutingCard");
                var hint=T("Automatic follows verified executable links first, then related titles. Unknown titles use the game root.",12,"Fg2");
                hint.TextWrapping=TextWrapping.Wrap;routing.Children.Add(hint);
                GameCollectionPreference Preference()=>AppSettings.Current.RecordingCollections?.GetValueOrDefault(GameScope())??new();
                var executables=new ComboBox{MinHeight=34,HorizontalAlignment=HorizontalAlignment.Stretch};
                Auto(executables,"CollectionExecutable","Verified gameplay executable");
                FolderField(routing,"Game executable",executables);
                var state=T("",13,"Fg1");state.TextWrapping=TextWrapping.Wrap;state.Margin=new Thickness(0,8,0,8);
                var stateCard=Surface("Sunken",8);stateCard.Padding=new Thickness(10);stateCard.Child=state;routing.Children.Add(stateCard);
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
                var routingActions=new WrapPanel{Margin=new Thickness(0,10,0,0)};routing.Children.Add(routingActions);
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
                    routeHost.Visibility=scope!=null?Visibility.Visible:Visibility.Collapsed;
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
            var dismiss=BindLibraryDialogDismiss(overlay,layout,Dirty,ResetDraft,"CloseCollections",()=>armed!=null);
            updateDismiss=()=>{
                dismiss();
                bool selectedItem=Current()!=null,ready=!overlay.Busy;
                bool validName=ClipDetails.IsValidTag(name.Text.Trim());
                createGlobal.IsEnabled=createScoped.IsEnabled=ready&&validName;
                rename.IsEnabled=ready&&selectedItem&&validName&&name.Text!=loadedName;
                applyColor.IsEnabled=ready&&selectedItem&&ChosenOrganizationColor(color)!=loadedColor;
                remove.IsEnabled=ready&&selectedItem&&!Dirty();
                viewFolder.IsEnabled=ready&&selectedItem&&!Dirty();
                viewGame.IsEnabled=ready&&scope!=null&&!Dirty();
                assign.IsEnabled=ready&&selected.Length>0;
                var label=assign.Content as Panel;
                if(label?.Children.OfType<TextBlock>().FirstOrDefault() is {} text)
                    text.Text=selectedItem?$"Assign {selected.Length} clip(s) to folder":"Return selected to game root";
                System.Windows.Automation.AutomationProperties.SetName(assign,selectedItem?$"Assign {selected.Length} clips to folder":"Return selected clips to game root");
            };
            updateDismiss();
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
            await ShowInWindowOverlayAsync("Manage tags",820,overlay=>{
                var layout=new LibraryDialogLayout("TagManager");
                layout.Header.Children.Add(T("Manage tags",20,"Fg1",true));
                var detail=T($"Ordinary labels · never move files · {ids.Length} selected",13,"Fg2");
                detail.TextWrapping=TextWrapping.Wrap;layout.Header.Children.Add(detail);
                var scopeCard=FolderSection(layout.Body,"Tag scope","Global tags work across games. Game tags belong to one game; same-name tags keep separate identities.","TagScopeCard");
                var scopeChoice=new ComboBox{ItemsSource=scopes,DisplayMemberPath="Label",SelectedItem=scopes.FirstOrDefault(s=>s.Id==scope)??scopes[0],MinHeight=34};
                Auto(scopeChoice,"TagGameScope","Game tag scope");FolderField(scopeCard,"Scope",scopeChoice);
                var split=new Grid();split.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
                split.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.35,GridUnitType.Star)});
                split.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});split.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
                var left=new StackPanel();var right=new StackPanel{Margin=new Thickness(12,0,0,0)};
                Grid.SetColumn(right,1);split.Children.Add(left);split.Children.Add(right);layout.Body.Children.Add(split);
                split.SizeChanged+=(_,_)=>{
                    bool narrow=split.ActualWidth<570;Grid.SetColumn(right,narrow?0:1);Grid.SetRow(right,narrow?1:0);
                    split.ColumnDefinitions[1].Width=narrow?new GridLength(0):new GridLength(1.35,GridUnitType.Star);
                    right.Margin=narrow?new Thickness(0):new Thickness(12,0,0,0);
                };
                var library=FolderSection(left,"Tags","Choose a label to edit, or start a new draft.","TagDefinitionCard");
                var list=new ListBox{MaxHeight=260,MinHeight=100,Margin=new Thickness(0,0,0,8),Background=Brushes.Transparent,BorderThickness=new Thickness(0),HorizontalContentAlignment=HorizontalAlignment.Stretch};
                var tagLabel=new FrameworkElementFactory(typeof(TextBlock));
                tagLabel.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding(nameof(TagChoice.Label)));
                tagLabel.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);
                tagLabel.SetBinding(TextBlock.ForegroundProperty,new System.Windows.Data.Binding(nameof(Control.Foreground)){RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor,typeof(ListBoxItem),1)});
                list.ItemTemplate=new DataTemplate{VisualTree=tagLabel};
                TextSearch.SetTextPath(list,nameof(TagChoice.Label));
                ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
                if(TryFindResource("MuninnGameRow") is Style rowStyle)list.ItemContainerStyle=rowStyle;
                Auto(list,"TagDefinitionList","Tag definitions");library.Children.Add(list);
                var navigation=new WrapPanel();library.Children.Add(navigation);
                var details=FolderSection(right,"Tag details","Each action saves immediately. Name and color drafts are saved separately.","TagDetailsCard");
                var name=new TextBox{MaxLength=ClipDetails.MaxTagLength,MinHeight=34};
                Auto(name,"BulkTagName","Tag name");FolderField(details,"Tag name",name);
                var nameHint=T($"Use 1–{ClipDetails.MaxTagLength} characters. Names must be unique within their scope.",12,"Fg2");nameHint.TextWrapping=TextWrapping.Wrap;details.Children.Add(nameHint);
                var color=OrganizationColorPicker("TagColor","Tag color");FolderField(details,"Color",color);
                var feedback=T("",12,"Fg2");feedback.TextWrapping=TextWrapping.Wrap;
                Auto(feedback,"TagManagerFeedback","Tag operation status");layout.Finish(feedback);
                System.Windows.Automation.AutomationProperties.SetLiveSetting(feedback,System.Windows.Automation.AutomationLiveSetting.Polite);
                var actions=new WrapPanel{Margin=new Thickness(0,10,0,0)};details.Children.Add(actions);
                var membership=FolderSection(right,"Selected clips",ids.Length is >0 and <=256?$"{ids.Length} selected · apply or remove the chosen label only.":"Select 1 to 256 clips in Gallery to apply or remove labels.","TagMembershipCard");
                var membershipActions=new WrapPanel();membership.Children.Add(membershipActions);
                var confirmation=new StackPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,10,0,0)};details.Children.Add(confirmation);
                var removalWarning=T("Remove this tag and its assignments? No recordings will be deleted.",12,"Fg2");removalWarning.TextWrapping=TextWrapping.Wrap;confirmation.Children.Add(removalWarning);
                var confirmActions=new WrapPanel();confirmation.Children.Add(confirmActions);
                var conversionConfirmation=new StackPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,10,0,0)};details.Children.Add(conversionConfirmation);
                var conversionText=T("",12,"Fg2");conversionText.TextWrapping=TextWrapping.Wrap;conversionConfirmation.Children.Add(conversionText);
                var conversionActions=new WrapPanel();conversionConfirmation.Children.Add(conversionActions);
                LibraryTagDefinition? Current()=>(list.SelectedItem as TagChoice)?.Definition;
                LibraryTagDefinition? armed=null,armedConversion=null;
                void Disarm(){armed=null;armedConversion=null;confirmation.Visibility=conversionConfirmation.Visibility=Visibility.Collapsed;}
                string loadedName="";string? loadedColor=null;bool reloading=false;
                Action updateDismiss=()=>{};
                bool Dirty()=>name.Text!=loadedName||ChosenOrganizationColor(color)!=loadedColor;
                void ResetDraft(){name.Text=loadedName;SelectOrganizationColor(color,loadedColor);Disarm();updateDismiss();}
                void LoadDraft(){loadedName=Current()?.Name??"";loadedColor=Current()?.Color;ResetDraft();}
                bool CanNavigate()
                {
                    if(!Dirty())return true;
                    feedback.Text="Save or discard the unapplied name and color before changing the tag or scope.";return false;
                }
                void Populate(long? id=null)
                {
                    var rows=definitions.Where(t=>t.AppliesTo(scope)).OrderBy(t=>t.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(t=>t.Id)
                        .Select(t=>new TagChoice(t,t.Name+(t.GameId==null?" (global)":" ("+ScopeLabel(scopes,t.GameId)+")"))).ToArray();
                    reloading=true;
                    try{list.ItemsSource=rows;list.SelectedItem=rows.FirstOrDefault(x=>x.Definition.Id==id);LoadDraft();}
                    finally{reloading=false;}
                }
                async Task Reload(long? id=null,bool keepName=false,bool keepColor=false)
                {
                    string draftName=name.Text;var draftColor=ChosenOrganizationColor(color);
                    definitions=await session.TagsAsync(lifetime.Token);Populate(id);
                    if(keepName)name.Text=draftName;
                    if(keepColor)SelectOrganizationColor(color,draftColor);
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
                name.TextChanged+=(_,_)=>{Disarm();updateDismiss();};
                color.SelectionChanged+=(_,_)=>{Disarm();updateDismiss();};
                async Task Perform(Func<Task> work)
                {
                    if(overlay.Busy)return;
                    feedback.Text="Saving tag changes…";
                    overlay.Busy=true;actions.IsEnabled=navigation.IsEnabled=membership.IsEnabled=list.IsEnabled=name.IsEnabled=confirmation.IsEnabled=conversionConfirmation.IsEnabled=scopeChoice.IsEnabled=color.IsEnabled=false;updateDismiss();
                    try{await work();}
                    catch(OperationCanceledException){}
                    catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Tag operation rejected",ex);feedback.Text=ex is LibraryConflictException or ArgumentException?ex.Message:"Operation unavailable; refresh and try again.";}
                    finally{overlay.Busy=false;actions.IsEnabled=navigation.IsEnabled=membership.IsEnabled=list.IsEnabled=name.IsEnabled=confirmation.IsEnabled=conversionConfirmation.IsEnabled=scopeChoice.IsEnabled=color.IsEnabled=true;updateDismiss();}
                }
                async Task Create(string? game)=>await Perform(async()=>{
                    var tag=await session.CreateTagAsync(name.Text,game,lifetime.Token,ChosenOrganizationColor(color));changed=true;await Reload(tag.Id);feedback.Text="Tag created.";
                });
                var globalCreate=Btn("Create global tag",async()=>await Create(null),null,"PrimaryButton",32,"CreateGlobalTag");Append(actions,globalCreate);
                var scopedCreate=Btn("Create game tag",async()=>await Create(scope??throw new ArgumentException("Choose a game scope.")),null,"PrimaryButton",32,"CreateGameTag");Append(actions,scopedCreate,6);
                var newDraft=Btn("New tag",()=>{if(!CanNavigate())return;list.SelectedItem=null;LoadDraft();name.Focus();},"plus","GhostButton",32,"NewTagDraft");Append(navigation,newDraft);
                var view=Btn("View tag clips",()=>{
                    if(!CanNavigate())return;
                    if(Current() is not {} tag){feedback.Text="Select a tag definition first.";return;}
                    requestedFilter=("tag-definition",tag.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),"#"+tag.Name+" · "+ScopeLabel(scopes,tag.GameId));
                    overlay.Complete();
                },null,"GhostButton",32,"ViewScopedTagClips");Append(navigation,view,6);
                var rename=Btn("Save name",async()=>await Perform(async()=>{
                    if(Current() is not {} tag)return;
                    await session.EditTagAsync(tag,name.Text,lifetime.Token);changed=true;await Reload(tag.Id,keepColor:true);feedback.Text="Tag renamed.";
                }),null,"StandardButton",32,"RenameTag");Append(actions,rename,6);
                var applyColor=Btn("Save color",async()=>await Perform(async()=>{
                    if(Current() is not {} tag){feedback.Text="Select a tag first.";return;}
                    await session.SetTagDefinitionColorAsync(tag,ChosenOrganizationColor(color),lifetime.Token);
                    changed=true;await Reload(tag.Id,keepName:true);feedback.Text="Tag color saved.";
                }),null,"StandardButton",32,"ApplyTagColor");Append(actions,applyColor,6);
                var delete=Btn("Delete tag",()=>{
                    if(!CanNavigate())return;
                    if(Current() is {} tag)
                    {
                        Disarm();armed=tag;
                        removalWarning.Text=$"Remove #{tag.Name} ({ScopeLabel(scopes,tag.GameId)}) and its assignments? No recordings will be deleted.";
                        confirmation.Visibility=Visibility.Visible;confirmation.BringIntoView();confirmActions.Children[0].Focus();
                    }
                },null,"GhostButton",32,"DeleteTag");Append(actions,delete,6);
                var convert=Btn("Make folder",()=>{
                    if(!CanNavigate())return;
                    if(Current() is not {} tag){feedback.Text="Select a tag definition first.";return;}
                    Disarm();armedConversion=tag;
                    conversionText.Text="Convert #"+tag.Name+" into a "+(tag.GameId==null?"global":"game-local")+" folder? All clips with this tag will join that folder; the tag will be removed. Existing folder assignments are never replaced. Video files stay where they are.";
                    conversionConfirmation.Visibility=Visibility.Visible;conversionConfirmation.BringIntoView();conversionActions.Children[0].Focus();
                },null,"GhostButton",32,"ConvertTagToFolder");Append(actions,convert,6);
                Append(conversionActions,Btn("Keep tag",()=>{Disarm();convert.Focus();},null,"GhostButton",32,"CancelTagConversion"));
                Append(conversionActions,Btn("Confirm conversion",async()=>await Perform(async()=>{
                    if(armedConversion is not {} tag||Current()!=tag||!CanNavigate())return;
                    Disarm();int count=await session.ConvertTagToCollectionAsync(tag,lifetime.Token);
                    changed=true;await Reload();feedback.Text=$"Folder created with {count} clip(s). Video files unchanged.";
                }),null,"PrimaryButton",32,"ConfirmTagConversion"),6);
                Append(confirmActions,Btn("Keep tag",()=>{Disarm();delete.Focus();}));
                Append(confirmActions,Btn("Confirm removal",async()=>await Perform(async()=>{
                    if(armed is not {} tag||Current()!=tag||!CanNavigate())return;
                    Disarm();await session.EditTagAsync(tag,null,lifetime.Token);changed=true;await Reload();feedback.Text="Tag and assignments removed.";
                }),null,"PrimaryButton",32,"ConfirmTagRemoval"),6);
                async Task Apply(bool add)=>await Perform(async()=>{
                    if(Current() is not {} tag){feedback.Text="Select a tag definition first.";return;}
                    if(!organization.CanTag(tag.GameId)){feedback.Text="This tag belongs to another game, or a selected clip has no game identity. Associate unknown clips through game folders first.";return;}
                    int count=await session.ApplyTagDefinitionAsync(ids,tag,add,lifetime.Token);changed=true;feedback.Text=$"{count} clip(s) updated.";
                });
                if(ids.Length is >0 and <=256)
                {
                    Append(membershipActions,Btn($"Add to {ids.Length} selected",async()=>await Apply(true),null,"PrimaryButton",32,"BulkTagAdd"));
                    Append(membershipActions,Btn("Remove from selected",async()=>await Apply(false),null,"GhostButton",32,"BulkTagRemove"),6);
                }
                void RefreshScope()
                {
                    scope=(scopeChoice.SelectedItem as OrganizationScope)?.Id;
                    globalCreate.Visibility=scope==null?Visibility.Visible:Visibility.Collapsed;
                    scopedCreate.Visibility=scope==null?Visibility.Collapsed:Visibility.Visible;
                    Populate();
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
                var dismiss=BindLibraryDialogDismiss(overlay,layout,Dirty,ResetDraft,"BulkTagCancel",()=>armed!=null||armedConversion!=null);
                var done=layout.Actions.Children.OfType<Button>().Single(b=>System.Windows.Automation.AutomationProperties.GetAutomationId(b)=="BulkTagCancel");
                overlay.AllowDismiss=()=>{
                    if(armed!=null||armedConversion!=null){Disarm();feedback.Text="Confirmation cancelled.";return false;}
                    if(!Dirty())return true;
                    feedback.Text="Save the unapplied name and color, or choose Discard draft before closing.";
                    layout.Actions.Children.OfType<Button>().First().Focus();return false;
                };
                updateDismiss=()=>{
                    dismiss();
                    if(done.Content is Panel panel&&panel.Children.OfType<TextBlock>().FirstOrDefault() is {} label)label.Text="Done";
                    System.Windows.Automation.AutomationProperties.SetName(done,"Done");
                    bool ready=!overlay.Busy,selectedItem=Current()!=null,validName=ClipDetails.IsValidTag(name.Text.Trim());
                    globalCreate.IsEnabled=scopedCreate.IsEnabled=ready&&validName;
                    nameHint.Text=validName||name.Text.Length==0?$"Use 1–{ClipDetails.MaxTagLength} characters. Names must be unique within their scope.":"Enter a non-empty tag name without control characters.";
                    Res(nameHint,TextBlock.ForegroundProperty,validName||name.Text.Length==0?"Fg2":"Err");
                    rename.IsEnabled=ready&&selectedItem&&validName&&name.Text!=loadedName;
                    applyColor.IsEnabled=ready&&selectedItem&&ChosenOrganizationColor(color)!=loadedColor;
                    delete.IsEnabled=convert.IsEnabled=view.IsEnabled=ready&&selectedItem&&!Dirty();
                    newDraft.IsEnabled=ready&&!Dirty();
                };
                updateDismiss();overlay.InitialFocus=scopeChoice;return layout.Root;
            },contentOwnsScroll:true);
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
