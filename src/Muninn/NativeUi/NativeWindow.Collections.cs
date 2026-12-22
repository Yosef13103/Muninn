using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Discovery;
using System.Collections.Immutable;

namespace Muninn.NativeUi;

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

    // Two columns when wide; one column (right content below) when narrow.
    private static (StackPanel Left,StackPanel Right) OrganizationColumns(Panel parent,double breakpoint,double top=0)
    {
        var split=new Grid{Margin=new Thickness(0,top,0,0)};
        split.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        split.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.35,GridUnitType.Star)});
        split.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        split.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        var left=new StackPanel();var right=new StackPanel{Margin=new Thickness(12,0,0,0)};
        Grid.SetColumn(right,1);split.Children.Add(left);split.Children.Add(right);parent.Children.Add(split);
        split.SizeChanged+=(_,_)=>{
            bool narrow=split.ActualWidth<breakpoint;
            Grid.SetColumn(right,narrow?0:1);Grid.SetRow(right,narrow?1:0);
            split.ColumnDefinitions[1].Width=narrow?new GridLength(0):new GridLength(1.35,GridUnitType.Star);
            right.Margin=narrow?new Thickness(0):new Thickness(12,0,0,0);
        };
        return (left,right);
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
    private static string ScopeLabel(OrganizationScope[] scopes,string? id)=>scopes.FirstOrDefault(s=>s.Id==id)?.Label??id??OrganizeText.Get("scope.global");
    private void ApplyOrganizationFilter(string kind,string value,string label)
    {
        filter=kind;filterValue=value;filterLabel=label;offset=0;selection.Clear();
        if(width<=1100){drawer=false;ApplyViewport();}
    }

    // Game folders: pick a folder on the left, act on it on the right. The
    // "Game root" row doubles as the new-folder draft and the assignment target
    // that takes clips out of folders. With clips selected, assignment comes first.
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
            var scopes=OrganizationScopes(organization,all.Select(c=>c.GameId),scope,OrganizeText.Get("folders.scope.shared"));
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
            string title=OrganizeText.Get("folders.title");
            await ShowInWindowOverlayAsync(title,840,overlay=>{
            var layout=new LibraryDialogLayout("GameFolders");
            var body=layout.Body;
            var heading=H();Append(heading,Glyph("folder",23,"AccentFg"));Append(heading,T(title,20,"Fg1",true),10);
            layout.Header.Children.Add(heading);
            var description=OrganizationHint(selected.Length==0?OrganizeText.Get("folders.intro"):OrganizeText.Plural("folders.intro.selected",selected.Length),13);
            description.Margin=new Thickness(0,6,0,0);layout.Header.Children.Add(description);
            var scopeChoice=new ComboBox{ItemsSource=scopes,DisplayMemberPath="Label",SelectedItem=scopes.FirstOrDefault(s=>s.Id==scope)??scopes[0],MinHeight=34};
            Auto(scopeChoice,"FolderGameScope",OrganizeText.Get("folders.scope"));FolderField(body,OrganizeText.Get("folders.scope"),scopeChoice);
            var status=OrganizationStatus("GameFolderStatus");layout.Finish(status);
            var (left,right)=OrganizationColumns(body,590,14);

            var folderPanel=FolderSection(left,OrganizeText.Get("folders.list"),OrganizeText.Get("folders.list.hint"),"GameFolderListCard");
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
            Auto(list,"CollectionList",OrganizeText.Get("folders.list"));folderPanel.Children.Add(list);
            var navigation=new WrapPanel();folderPanel.Children.Add(navigation);
            var note=OrganizationHint(OrganizeText.Get("folders.note.physical"));note.Margin=new Thickness(0,8,0,0);folderPanel.Children.Add(note);

            // Selected clips first: that is why the dialog was opened from a selection.
            var membership=FolderSection(right,OrganizeText.Get("folders.assign"),OrganizeText.Get("folders.assign.hint"),"GameFolderMembershipCard");
            ShowOrganizationCard(membership,selected.Length>0);
            var associate=new CheckBox{Visibility=Visibility.Collapsed,Margin=new Thickness(0,6,0,6)};
            var associateLabel=OrganizationHint("",13,"Fg1");associate.Content=associateLabel;
            Auto(associate,"AssociateUnknownGame",OrganizeText.Get("folders.associate.name"));membership.Children.Add(associate);
            var membershipActions=new WrapPanel();membership.Children.Add(membershipActions);

            var details=FolderSection(right,OrganizeText.Get("folders.details"),OrganizeText.Get("folders.details.new"),"GameFolderDetailsCard");
            var detailsHint=(TextBlock)details.Children[1];
            var selectedFolder=T("",15,"Fg1",true);selectedFolder.TextWrapping=TextWrapping.Wrap;details.Children.Add(selectedFolder);
            var name=new TextBox{MaxLength=64,MinHeight=34,Margin=new Thickness(0,0,0,4)};
            Auto(name,"CollectionName",OrganizeText.Get("folders.name"));FolderField(details,OrganizeText.Get("folders.name"),name);
            var color=OrganizationColorPicker("FolderColor",OrganizeText.Get("folders.color"));FolderField(details,OrganizeText.Get("folders.color"),color);
            var actions=new StackPanel{Margin=new Thickness(0,4,0,0)};
            var createActions=new WrapPanel();var editActions=new WrapPanel{Margin=new Thickness(0,8,0,0)};
            actions.Children.Add(createActions);actions.Children.Add(editActions);details.Children.Add(actions);
            var confirmation=new StackPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,12,0,0)};
            var removalWarning=OrganizationHint("",13);confirmation.Children.Add(removalWarning);
            var confirmActions=new WrapPanel{Margin=new Thickness(0,6,0,0)};confirmation.Children.Add(confirmActions);details.Children.Add(confirmation);
            LibraryCollection? armed=null;
            void Disarm(){armed=null;confirmation.Visibility=Visibility.Collapsed;}
            LibraryCollection? Current()=>(list.SelectedItem as CollectionChoice)?.Definition;
            void DisplayAssociation()
            {
                var game=Current()?.GameId;
                associate.IsChecked=false;
                associate.Visibility=organization.UnknownCount>0&&game!=null&&organization.CanAssign(game)?Visibility.Visible:Visibility.Collapsed;
                if(associate.Visibility==Visibility.Visible)
                    associateLabel.Text=OrganizeText.Plural("folders.associate",organization.UnknownCount,ScopeLabel(scopes,game));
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
                selectedFolder.Text=Current() is {} folder?OrganizeText.Format("folders.editing",folder.Name):OrganizeText.Get("folders.new");
                detailsHint.Text=OrganizeText.Get(Current()==null?"folders.details.new":"folders.details.edit");
                DisplayAssociation();ResetDraft();
            }
            bool CanNavigate()
            {
                if(!Dirty())return true;
                status.Text=OrganizeText.Get("folders.status.unsaved");return false;
            }
            void Populate(Guid? id=null)
            {
                var choices=new[]{new CollectionChoice(null,OrganizeText.Get("folders.root"),OrganizeText.Get("folders.root.subtitle"))}.Concat(all.Where(c=>c.AppliesTo(scope))
                    .OrderBy(c=>c.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(c=>c.Id)
                    .Select(c=>new CollectionChoice(c,c.Name,OrganizeText.Get(c.GameId==null?"folders.kind.shared":"folders.kind.game")))).ToArray();
                folderCount.Text=OrganizeText.Plural("folders.count",choices.Length-1);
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
                catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native collection operation rejected",ex);status.Text=ex is LibraryConflictException or ArgumentException or IOException?ex.Message:OrganizeText.Get("folders.status.failed");}
                finally{overlay.Busy=false;actions.IsEnabled=navigation.IsEnabled=membership.IsEnabled=list.IsEnabled=name.IsEnabled=confirmation.IsEnabled=scopeChoice.IsEnabled=associate.IsEnabled=color.IsEnabled=true;updateDismiss();}
            }
            var createGlobal=Btn(OrganizeText.Get("folders.create.shared"),async()=>await Perform(async()=>{
                var created=await session.CreateCollectionAsync(name.Text,lifetime.Token,color:ChosenOrganizationColor(color));
                changed=true;await ReloadAsync(created.Id);status.Text=OrganizeText.Get("folders.status.createdshared");
            }),"folderplus","PrimaryButton",34,"CreateCollection");Append(createActions,createGlobal);
            var createScoped=Btn(OrganizeText.Get("folders.create"),async()=>await Perform(async()=>{
                if(scope==null)throw new ArgumentException(OrganizeText.Get("folders.status.choosegame"));
                var created=await session.CreateCollectionAsync(name.Text,lifetime.Token,scope,ChosenOrganizationColor(color));
                changed=true;await ReloadAsync(created.Id);status.Text=OrganizeText.Get("folders.status.created");
            }),"folderplus","PrimaryButton",34,"CreateScopedFolder");Append(createActions,createScoped);
            var rename=Btn(OrganizeText.Get("organize.savename"),async()=>await Perform(async()=>{
                if(Current() is not {} current){status.Text=OrganizeText.Get("folders.status.selectfirst");return;}
                await session.RenameCollectionAsync(current,name.Text,lifetime.Token);
                changed=true;await ReloadAsync(current.Id,keepColor:true,keepAssociation:true);status.Text=OrganizeText.Get("folders.status.renamed");
            }),null,"StandardButton",32,"RenameCollection");Append(editActions,rename);
            var applyColor=Btn(OrganizeText.Get("organize.savecolor"),async()=>await Perform(async()=>{
                if(Current() is not {} current){status.Text=OrganizeText.Get("folders.status.selectfirst");return;}
                await session.SetCollectionColorAsync(current,ChosenOrganizationColor(color),lifetime.Token);
                changed=true;await ReloadAsync(current.Id,keepName:true,keepAssociation:true);status.Text=OrganizeText.Get("folders.status.colorsaved");
            }),null,"StandardButton",32,"ApplyFolderColor");Append(editActions,applyColor,6);
            var remove=Btn(OrganizeText.Get("folders.remove"),()=>{
                if(!CanNavigate())return;
                if(Current() is {} current)
                {
                    armed=current;removalWarning.Text=OrganizeText.Format("folders.remove.confirm",current.Name);
                    ShowOrganizationConfirmation(confirmation,confirmActions.Children[0]);
                }
            },null,"GhostButton",32,"DeleteCollection");
            MarkDestructive(remove);Append(editActions,remove,6);
            Append(confirmActions,Btn(OrganizeText.Get("folders.remove.keep"),()=>{Disarm();remove.Focus();},null,"GhostButton",32,"Keep folder"));
            Append(confirmActions,Btn(OrganizeText.Get("folders.remove.yes"),async()=>await Perform(async()=>{
                if(armed is not {} expected||Current()!=expected||!CanNavigate())return;
                Disarm();await session.DeleteCollectionAsync(expected,lifetime.Token);changed=true;
                await ReloadAsync();status.Text=OrganizeText.Get("folders.status.removed");
            }),null,"PrimaryButton",32,"ConfirmFolderRemoval"),6);
            var assign=Btn(OrganizeText.Plural("folders.assign.root",selected.Length),async()=>await Perform(async()=>{
                if(selected.Length==0)return;
                var current=Current();
                int count=await session.AssignGameFolderAsync(selected,current,associate.IsChecked==true,lifetime.Token);
                changed=true;organization=await session.OrganizationSelectionAsync(selected,lifetime.Token);
                status.Text=OrganizeText.Plural("folders.status.assigned",count);await ReloadAsync(current?.Id,keepName:true,keepColor:true);
            }),null,"PrimaryButton",34,"AssignCollection");assign.IsEnabled=selected.Length>0;Append(membershipActions,assign);
            var newFolder=Btn(OrganizeText.Get("folders.newdraft"),()=>{
                if(!CanNavigate())return;
                if(list.Items.Count>0)list.SelectedIndex=0;
                LoadDraft();name.Focus();
            },"plus","GhostButton",32,"NewFolderDraft");Append(navigation,newFolder);
            var viewFolder=Btn(OrganizeText.Get("folders.view"),()=>{
                if(!CanNavigate())return;if(Current() is not {} item){status.Text=OrganizeText.Get("folders.status.selectfirst");return;}
                requestedFilter=("folder",item.Id.ToString("D"),item.Name+" · "+ScopeLabel(scopes,item.GameId));overlay.Complete();
            },"folder","GhostButton",32,"ViewGameFolderClips");Append(navigation,viewFolder,6);
            var viewGame=Btn(OrganizeText.Get("folders.viewgame"),()=>{
                if(!CanNavigate())return;if(scope==null){status.Text=OrganizeText.Get("folders.status.choosegame");return;}
                requestedFilter=("game-id",scope,ScopeLabel(scopes,scope));overlay.Complete();
            },null,"GhostButton",32,"ViewScopedGameClips");Append(navigation,viewGame,6);
            {
                string GameScope()=>scope??throw new ArgumentException(OrganizeText.Get("folders.status.choosegame"));
                var routeHost=new StackPanel();body.Children.Add(routeHost);
                var routing=FolderSection(routeHost,OrganizeText.Get("routing.title"),OrganizeText.Get("routing.hint"),"GameFolderRoutingCard");
                GameCollectionPreference Preference()=>AppSettings.Current.RecordingCollections?.GetValueOrDefault(GameScope())??new();
                var state=T("",13,"Fg1");state.TextWrapping=TextWrapping.Wrap;
                var stateCard=Surface("Sunken",8);stateCard.Padding=new Thickness(10);stateCard.Child=state;
                Auto(stateCard,"GameFolderRoutingState",OrganizeText.Get("routing.state"));routing.Children.Add(stateCard);
                var modeCaption=T(OrganizeText.Get("routing.mode"),12,"Fg2",true);modeCaption.Margin=new Thickness(0,10,0,4);routing.Children.Add(modeCaption);
                var routingActions=new WrapPanel();routing.Children.Add(routingActions);
                var modeHint=OrganizationHint(OrganizeText.Get("routing.mode.hint"));modeHint.Margin=new Thickness(0,6,0,0);routing.Children.Add(modeHint);
                var executables=new ComboBox{MinHeight=34,HorizontalAlignment=HorizontalAlignment.Stretch};
                Auto(executables,"CollectionExecutable",OrganizeText.Get("routing.executable"));
                FolderField(routing,OrganizeText.Get("routing.executable"),executables);
                var noExecutable=OrganizationHint(OrganizeText.Get("routing.executable.none"));noExecutable.Margin=new Thickness(0,4,0,0);routing.Children.Add(noExecutable);
                var linkActions=new WrapPanel{Margin=new Thickness(0,8,0,0)};routing.Children.Add(linkActions);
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
                    string FolderName(Guid? id)=>id==null?OrganizeText.Get("folders.root"):all.FirstOrDefault(c=>c.Id==id&&c.AppliesTo(scope))?.Name??OrganizeText.Get("routing.unavailable");
                    state.Text=(preference.Automatic?OrganizeText.Get("routing.now.automatic"):OrganizeText.Format("routing.now.folder",FolderName(preference.ManualCollection)))+"\n"+
                        (executable==null?OrganizeText.Get("routing.exe.none"):OrganizeText.Format("routing.exe.target",titleRouting?OrganizeText.Get("routing.exe.related"):FolderName(link)));
                    bool hasExecutable=executables.Items.Count>0;
                    executables.Visibility=hasExecutable?Visibility.Visible:Visibility.Collapsed;
                    noExecutable.Visibility=hasExecutable?Visibility.Collapsed:Visibility.Visible;
                    linkActions.Visibility=hasExecutable?Visibility.Visible:Visibility.Collapsed;
                }
                executables.SelectionChanged+=(_,_)=>DisplayPreference();
                async Task SaveRoute(Func<GameCollectionPreference,GameCollectionPreference> update)
                {
                    routingActions.IsEnabled=linkActions.IsEnabled=executables.IsEnabled=false;
                    try{await Perform(async()=>{
                        var next=update(Preference());
                        if(!RecordingCollections.SavePreference(GameScope(),next))throw new IOException(OrganizeText.Get("routing.status.failed"));
                        changed=true;DisplayPreference();status.Text=OrganizeText.Get(AppSettings.SaveDisabled?"routing.status.preview":"routing.status.saved");
                        await Task.CompletedTask;
                    });}
                    finally{routingActions.IsEnabled=linkActions.IsEnabled=executables.IsEnabled=true;}
                }
                Guid SelectedFolder()
                {
                    if(Current() is not {} item||!item.AppliesTo(GameScope()))throw new ArgumentException(OrganizeText.Get("routing.status.selectgamefolder"));
                    return item.Id;
                }
                Append(routingActions,Btn(OrganizeText.Get("routing.automatic"),async()=>await SaveRoute(p=>p with{Automatic=true,ManualCollection=null}),null,"GhostButton",30,"FolderAutomatic"));
                Append(routingActions,Btn(OrganizeText.Get("folders.root"),async()=>await SaveRoute(p=>p with{Automatic=false,ManualCollection=null}),null,"GhostButton",30,"FolderDefaultRoot"),4);
                Append(routingActions,Btn(OrganizeText.Get("routing.selected"),async()=>await SaveRoute(p=>p with{Automatic=false,ManualCollection=SelectedFolder()}),null,"GhostButton",30,"FolderManualDefault"),4);
                Append(linkActions,Btn(OrganizeText.Get("routing.link"),async()=>await SaveRoute(p=>{
                    if(executables.SelectedItem is not string path||!VerifiedExecutable(path,GameScope()))throw new ArgumentException(OrganizeText.Get("routing.status.chooseexe"));
                    var links=p.Executables??ImmutableDictionary<string,Guid>.Empty;
                    return p with{Executables=links.RemoveRange(links.Keys.Where(k=>StringComparer.OrdinalIgnoreCase.Equals(CatalogPaths.LocalPath(k),path))).SetItem(path,SelectedFolder())};
                }),null,"GhostButton",30,"FolderLinkExecutable"));
                Append(linkActions,Btn(OrganizeText.Get("routing.unlink"),async()=>await SaveRoute(p=>{
                    if(executables.SelectedItem is not string path)throw new ArgumentException(OrganizeText.Get("routing.status.selectexe"));
                    var links=p.Executables??ImmutableDictionary<string,Guid>.Empty;
                    return p with{Executables=links.RemoveRange(links.Keys.Where(k=>StringComparer.OrdinalIgnoreCase.Equals(CatalogPaths.LocalPath(k),path)))};
                }),null,"GhostButton",30,"FolderUnlinkExecutable"),4);
                void RefreshScope()
                {
                    scope=(scopeChoice.SelectedItem as OrganizationScope)?.Id;
                    routeHost.Visibility=scope!=null?Visibility.Visible:Visibility.Collapsed;
                    Populate();
                    var paths=scope==null?[]:GameCatalogRuntime.Rows(AppSettings.Current.Games??new()).FirstOrDefault(e=>e.Id==scope)?.Executables
                        .Select(CatalogPaths.LocalPath).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
                        .Where(p=>VerifiedExecutable(p,GameScope())).ToArray()??[];
                    executables.ItemsSource=paths;executables.SelectedIndex=paths.Length>0?0:-1;
                    DisplayPreference();updateDismiss();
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
                // New-folder mode shows create; edit mode shows save/remove.
                createGlobal.Visibility=!selectedItem&&scope==null?Visibility.Visible:Visibility.Collapsed;
                createScoped.Visibility=!selectedItem&&scope!=null?Visibility.Visible:Visibility.Collapsed;
                editActions.Visibility=selectedItem?Visibility.Visible:Visibility.Collapsed;
                createGlobal.IsEnabled=ready&&!selectedItem&&scope==null&&validName;
                createScoped.IsEnabled=ready&&!selectedItem&&scope!=null&&validName;
                rename.IsEnabled=ready&&selectedItem&&validName&&name.Text!=loadedName;
                applyColor.IsEnabled=ready&&selectedItem&&ChosenOrganizationColor(color)!=loadedColor;
                remove.IsEnabled=ready&&selectedItem&&!Dirty();
                viewFolder.IsEnabled=ready&&selectedItem&&!Dirty();
                viewGame.IsEnabled=ready&&scope!=null&&!Dirty();
                newFolder.IsEnabled=ready&&selectedItem&&!Dirty();
                assign.IsEnabled=ready&&selected.Length>0;
                SetOrganizationLabel(assign,selectedItem
                    ?OrganizeText.Plural("folders.assign.to",selected.Length,Current()!.Name)
                    :OrganizeText.Plural("folders.assign.root",selected.Length));
            };
            updateDismiss();
            overlay.InitialFocus=selected.Length>0?list:scopeChoice;return layout.Root;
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
                if(current==null)ApplyOrganizationFilter("all","",OrganizeText.Get("organize.allclips"));
                else filterLabel=current.Name+" · "+ScopeLabel(scopes,current.GameId);
            }
            await RefreshAsync(true,preserveScroll:true);
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native collection management unavailable",ex);Notify(OrganizeText.Get("folders.unavailable"));}
        finally{libraryMutation=false;if(!closed)BuildHeader();}
    }

    private static bool VerifiedExecutable(string path,string scope)
    {
        var match=GameCatalogRuntime.Match(path,true);
        return match.Kind==CatalogMatchKind.Game&&match.Entry?.Id==scope;
    }
    private sealed record TagChoice(LibraryTagDefinition Definition,string Label);

    // Tags: same shape as game folders. A selected tag is edited; no selection is
    // the new-tag draft. Applying to selected clips comes first when clips are selected.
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
            var scopes=OrganizationScopes(organization,definitions.Select(t=>t.GameId),scope,OrganizeText.Get("tags.scope.global"));
            (string Kind,string Value,string Label)? requestedFilter=null;
            bool canApply=ids.Length is >0 and <=256;
            string title=OrganizeText.Get("tags.title");
            await ShowInWindowOverlayAsync(title,820,overlay=>{
                var layout=new LibraryDialogLayout("TagManager");
                var heading=H();Append(heading,Glyph("tag",22,"AccentFg"));Append(heading,T(title,20,"Fg1",true),10);
                layout.Header.Children.Add(heading);
                var detail=OrganizationHint(ids.Length==0?OrganizeText.Get("tags.intro"):OrganizeText.Plural("tags.intro.selected",ids.Length),13);
                detail.Margin=new Thickness(0,6,0,0);layout.Header.Children.Add(detail);
                var scopeChoice=new ComboBox{ItemsSource=scopes,DisplayMemberPath="Label",SelectedItem=scopes.FirstOrDefault(s=>s.Id==scope)??scopes[0],MinHeight=34};
                Auto(scopeChoice,"TagGameScope",OrganizeText.Get("tags.scope"));FolderField(layout.Body,OrganizeText.Get("tags.scope"),scopeChoice);
                var scopeHint=OrganizationHint(OrganizeText.Get("tags.scope.hint"));scopeHint.Margin=new Thickness(0,4,0,14);layout.Body.Children.Add(scopeHint);
                var (left,right)=OrganizationColumns(layout.Body,570);
                var library=FolderSection(left,OrganizeText.Get("tags.list"),OrganizeText.Get("tags.list.hint"),"TagDefinitionCard");
                var list=new ListBox{MaxHeight=260,MinHeight=100,Margin=new Thickness(0,0,0,8),Background=Brushes.Transparent,BorderThickness=new Thickness(0),HorizontalContentAlignment=HorizontalAlignment.Stretch};
                var tagLabel=new FrameworkElementFactory(typeof(TextBlock));
                tagLabel.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding(nameof(TagChoice.Label)));
                tagLabel.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);
                tagLabel.SetBinding(TextBlock.ForegroundProperty,new System.Windows.Data.Binding(nameof(Control.Foreground)){RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor,typeof(ListBoxItem),1)});
                list.ItemTemplate=new DataTemplate{VisualTree=tagLabel};
                TextSearch.SetTextPath(list,nameof(TagChoice.Label));
                ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
                if(TryFindResource("MuninnGameRow") is Style rowStyle)list.ItemContainerStyle=rowStyle;
                Auto(list,"TagDefinitionList",OrganizeText.Get("tags.list"));library.Children.Add(list);
                var emptyList=OrganizationHint(OrganizeText.Get("tags.list.empty"));emptyList.Margin=new Thickness(0,0,0,8);library.Children.Add(emptyList);
                var navigation=new WrapPanel();library.Children.Add(navigation);

                // Selected clips first when the manager was opened from a selection.
                var membership=FolderSection(canApply?right:left,OrganizeText.Get("tags.apply"),
                    canApply?OrganizeText.Get("tags.apply.hint"):OrganizeText.Get("tags.apply.none"),"TagMembershipCard");
                var membershipActions=new WrapPanel();membership.Children.Add(membershipActions);

                var details=FolderSection(right,OrganizeText.Get("tags.details"),OrganizeText.Get("tags.details.hint"),"TagDetailsCard");
                var mode=T("",15,"Fg1",true);mode.TextWrapping=TextWrapping.Wrap;details.Children.Add(mode);
                var name=new TextBox{MaxLength=ClipDetails.MaxTagLength,MinHeight=34};
                Auto(name,"BulkTagName",OrganizeText.Get("tags.name"));FolderField(details,OrganizeText.Get("tags.name"),name);
                var nameHint=OrganizationHint("");details.Children.Add(nameHint);
                var color=OrganizationColorPicker("TagColor",OrganizeText.Get("tags.color"));FolderField(details,OrganizeText.Get("tags.color"),color);
                var feedback=OrganizationStatus("TagManagerFeedback");layout.Finish(feedback);
                var actions=new WrapPanel{Margin=new Thickness(0,10,0,0)};details.Children.Add(actions);
                var more=new WrapPanel{Margin=new Thickness(0,8,0,0)};details.Children.Add(more);
                var confirmation=new StackPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,10,0,0)};details.Children.Add(confirmation);
                var removalWarning=OrganizationHint("",13);confirmation.Children.Add(removalWarning);
                var confirmActions=new WrapPanel{Margin=new Thickness(0,6,0,0)};confirmation.Children.Add(confirmActions);
                var conversionConfirmation=new StackPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,10,0,0)};details.Children.Add(conversionConfirmation);
                var conversionText=OrganizationHint("",13);conversionConfirmation.Children.Add(conversionText);
                var conversionActions=new WrapPanel{Margin=new Thickness(0,6,0,0)};conversionConfirmation.Children.Add(conversionActions);
                LibraryTagDefinition? Current()=>(list.SelectedItem as TagChoice)?.Definition;
                LibraryTagDefinition? armed=null,armedConversion=null;
                void Disarm(){armed=null;armedConversion=null;confirmation.Visibility=conversionConfirmation.Visibility=Visibility.Collapsed;}
                string loadedName="";string? loadedColor=null;bool reloading=false;
                Action updateDismiss=()=>{};
                bool Dirty()=>name.Text!=loadedName||ChosenOrganizationColor(color)!=loadedColor;
                void ResetDraft(){name.Text=loadedName;SelectOrganizationColor(color,loadedColor);Disarm();updateDismiss();}
                void LoadDraft()
                {
                    loadedName=Current()?.Name??"";loadedColor=Current()?.Color;
                    mode.Text=Current() is {} tag?OrganizeText.Format("tags.editing",tag.Name):OrganizeText.Get("tags.new");
                    ResetDraft();
                }
                bool CanNavigate()
                {
                    if(!Dirty())return true;
                    feedback.Text=OrganizeText.Get("tags.status.unsaved");return false;
                }
                void Populate(long? id=null)
                {
                    var rows=definitions.Where(t=>t.AppliesTo(scope)).OrderBy(t=>t.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(t=>t.Id)
                        .Select(t=>new TagChoice(t,t.GameId==null?OrganizeText.Format("tags.row.global",t.Name):OrganizeText.Format("tags.row.game",t.Name,ScopeLabel(scopes,t.GameId)))).ToArray();
                    reloading=true;
                    try{list.ItemsSource=rows;list.SelectedItem=rows.FirstOrDefault(x=>x.Definition.Id==id);LoadDraft();}
                    finally{reloading=false;}
                    emptyList.Visibility=rows.Length==0?Visibility.Visible:Visibility.Collapsed;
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
                    feedback.Text=OrganizeText.Get("tags.status.saving");
                    overlay.Busy=true;actions.IsEnabled=more.IsEnabled=navigation.IsEnabled=membership.IsEnabled=list.IsEnabled=name.IsEnabled=confirmation.IsEnabled=conversionConfirmation.IsEnabled=scopeChoice.IsEnabled=color.IsEnabled=false;updateDismiss();
                    try{await work();}
                    catch(OperationCanceledException){}
                    catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Tag operation rejected",ex);feedback.Text=ex is LibraryConflictException or ArgumentException?ex.Message:OrganizeText.Get("tags.status.failed");}
                    finally{overlay.Busy=false;actions.IsEnabled=more.IsEnabled=navigation.IsEnabled=membership.IsEnabled=list.IsEnabled=name.IsEnabled=confirmation.IsEnabled=conversionConfirmation.IsEnabled=scopeChoice.IsEnabled=color.IsEnabled=true;updateDismiss();}
                }
                async Task Create(string? game)=>await Perform(async()=>{
                    var tag=await session.CreateTagAsync(name.Text,game,lifetime.Token,ChosenOrganizationColor(color));changed=true;await Reload(tag.Id);feedback.Text=OrganizeText.Get("tags.status.created");
                });
                var globalCreate=Btn(OrganizeText.Get("tags.create.global"),async()=>await Create(null),"plus","PrimaryButton",32,"CreateGlobalTag");Append(actions,globalCreate);
                var scopedCreate=Btn(OrganizeText.Get("tags.create.game"),async()=>await Create(scope??throw new ArgumentException(OrganizeText.Get("tags.status.choosegame"))),"plus","PrimaryButton",32,"CreateGameTag");Append(actions,scopedCreate);
                var newDraft=Btn(OrganizeText.Get("tags.newdraft"),()=>{if(!CanNavigate())return;list.SelectedItem=null;LoadDraft();name.Focus();},"plus","GhostButton",32,"NewTagDraft");Append(navigation,newDraft);
                var view=Btn(OrganizeText.Get("tags.view"),()=>{
                    if(!CanNavigate())return;
                    if(Current() is not {} tag){feedback.Text=OrganizeText.Get("tags.status.selectfirst");return;}
                    requestedFilter=("tag-definition",tag.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),"#"+tag.Name+" · "+ScopeLabel(scopes,tag.GameId));
                    overlay.Complete();
                },"filter","GhostButton",32,"ViewScopedTagClips");Append(navigation,view,6);
                var rename=Btn(OrganizeText.Get("organize.savename"),async()=>await Perform(async()=>{
                    if(Current() is not {} tag)return;
                    await session.EditTagAsync(tag,name.Text,lifetime.Token);changed=true;await Reload(tag.Id,keepColor:true);feedback.Text=OrganizeText.Get("tags.status.renamed");
                }),null,"StandardButton",32,"RenameTag");Append(actions,rename);
                var applyColor=Btn(OrganizeText.Get("organize.savecolor"),async()=>await Perform(async()=>{
                    if(Current() is not {} tag){feedback.Text=OrganizeText.Get("tags.status.selectfirst");return;}
                    await session.SetTagDefinitionColorAsync(tag,ChosenOrganizationColor(color),lifetime.Token);
                    changed=true;await Reload(tag.Id,keepName:true);feedback.Text=OrganizeText.Get("tags.status.colorsaved");
                }),null,"StandardButton",32,"ApplyTagColor");Append(actions,applyColor,6);
                var convert=Btn(OrganizeText.Get("tags.convert"),()=>{
                    if(!CanNavigate())return;
                    if(Current() is not {} tag){feedback.Text=OrganizeText.Get("tags.status.selectfirst");return;}
                    Disarm();armedConversion=tag;
                    conversionText.Text=OrganizeText.Format(tag.GameId==null?"tags.convert.confirm.global":"tags.convert.confirm.game",tag.Name);
                    ShowOrganizationConfirmation(conversionConfirmation,conversionActions.Children[0]);
                },"folder","GhostButton",32,"ConvertTagToFolder");Append(more,convert);
                var delete=Btn(OrganizeText.Get("tags.delete"),()=>{
                    if(!CanNavigate())return;
                    if(Current() is {} tag)
                    {
                        Disarm();armed=tag;
                        removalWarning.Text=OrganizeText.Format("tags.delete.confirm",tag.Name,ScopeLabel(scopes,tag.GameId));
                        ShowOrganizationConfirmation(confirmation,confirmActions.Children[0]);
                    }
                },null,"GhostButton",32,"DeleteTag");MarkDestructive(delete);Append(more,delete,6);
                Append(conversionActions,Btn(OrganizeText.Get("tags.keep"),()=>{Disarm();convert.Focus();},null,"GhostButton",32,"CancelTagConversion"));
                Append(conversionActions,Btn(OrganizeText.Get("tags.convert.yes"),async()=>await Perform(async()=>{
                    if(armedConversion is not {} tag||Current()!=tag||!CanNavigate())return;
                    Disarm();int count=await session.ConvertTagToCollectionAsync(tag,lifetime.Token);
                    changed=true;await Reload();feedback.Text=OrganizeText.Plural("tags.status.converted",count);
                }),null,"PrimaryButton",32,"ConfirmTagConversion"),6);
                Append(confirmActions,Btn(OrganizeText.Get("tags.keep"),()=>{Disarm();delete.Focus();},null,"GhostButton",32,"Keep tag"));
                Append(confirmActions,Btn(OrganizeText.Get("tags.delete.yes"),async()=>await Perform(async()=>{
                    if(armed is not {} tag||Current()!=tag||!CanNavigate())return;
                    Disarm();await session.EditTagAsync(tag,null,lifetime.Token);changed=true;await Reload();feedback.Text=OrganizeText.Get("tags.status.deleted");
                }),null,"PrimaryButton",32,"ConfirmTagRemoval"),6);
                async Task Apply(bool add)=>await Perform(async()=>{
                    if(Current() is not {} tag){feedback.Text=OrganizeText.Get("tags.status.selectfirst");return;}
                    if(!organization.CanTag(tag.GameId)){feedback.Text=OrganizeText.Get("tags.status.otherscope");return;}
                    int count=await session.ApplyTagDefinitionAsync(ids,tag,add,lifetime.Token);changed=true;feedback.Text=OrganizeText.Plural("tags.status.applied",count);
                });
                Button? addTag=null,removeTag=null;
                if(canApply)
                {
                    addTag=Btn(OrganizeText.Plural("tags.add",ids.Length),async()=>await Apply(true),null,"PrimaryButton",32,"BulkTagAdd");Append(membershipActions,addTag);
                    removeTag=Btn(OrganizeText.Plural("tags.remove",ids.Length),async()=>await Apply(false),null,"GhostButton",32,"BulkTagRemove");Append(membershipActions,removeTag,6);
                }
                void RefreshScope()
                {
                    scope=(scopeChoice.SelectedItem as OrganizationScope)?.Id;
                    Populate();updateDismiss();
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
                    if(armed!=null||armedConversion!=null){Disarm();feedback.Text=OrganizeText.Get("organize.confirmcancelled");return false;}
                    if(!Dirty())return true;
                    feedback.Text=OrganizeText.Get("tags.status.unsavedclose");
                    layout.Actions.Children.OfType<Button>().First().Focus();return false;
                };
                updateDismiss=()=>{
                    dismiss();
                    SetOrganizationLabel(done,OrganizeText.Get("organize.done"));
                    bool ready=!overlay.Busy,selectedItem=Current()!=null,validName=ClipDetails.IsValidTag(name.Text.Trim());
                    // New-tag mode shows create; edit mode shows save and the rarer actions.
                    globalCreate.Visibility=!selectedItem&&scope==null?Visibility.Visible:Visibility.Collapsed;
                    scopedCreate.Visibility=!selectedItem&&scope!=null?Visibility.Visible:Visibility.Collapsed;
                    rename.Visibility=applyColor.Visibility=more.Visibility=selectedItem?Visibility.Visible:Visibility.Collapsed;
                    globalCreate.IsEnabled=ready&&!selectedItem&&scope==null&&validName;
                    scopedCreate.IsEnabled=ready&&!selectedItem&&scope!=null&&validName;
                    nameHint.Text=validName||name.Text.Length==0?OrganizeText.Format("tags.name.hint",ClipDetails.MaxTagLength):OrganizeText.Get("tags.name.invalid");
                    Res(nameHint,TextBlock.ForegroundProperty,validName||name.Text.Length==0?"Fg2":"Err");
                    rename.IsEnabled=ready&&selectedItem&&validName&&name.Text!=loadedName;
                    applyColor.IsEnabled=ready&&selectedItem&&ChosenOrganizationColor(color)!=loadedColor;
                    delete.IsEnabled=convert.IsEnabled=view.IsEnabled=ready&&selectedItem&&!Dirty();
                    newDraft.IsEnabled=ready&&!Dirty();
                    if(addTag!=null&&removeTag!=null)
                    {
                        addTag.IsEnabled=removeTag.IsEnabled=ready&&selectedItem;
                        SetOrganizationLabel(addTag,Current() is {} tag?OrganizeText.Plural("tags.add.named",ids.Length,tag.Name):OrganizeText.Plural("tags.add",ids.Length));
                        SetOrganizationLabel(removeTag,Current() is {} chosen?OrganizeText.Plural("tags.remove.named",ids.Length,chosen.Name):OrganizeText.Plural("tags.remove",ids.Length));
                    }
                };
                updateDismiss();overlay.InitialFocus=canApply?list:scopeChoice;return layout.Root;
            },contentOwnsScroll:true);
            if(changed)
            {
                try{await ReconcileGalleryTagFiltersAsync(lifetime.Token);}
                catch(OperationCanceledException){throw;}
                catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Tag filter refresh unavailable",ex);Notify(OrganizeText.Get("tags.filters.retained"));}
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
                    if(current==null)ApplyOrganizationFilter("all","",OrganizeText.Get("organize.allclips"));
                    else filterLabel="#"+current.Name+" · "+ScopeLabel(scopes,current.GameId);
                }
                await RefreshAsync(true,preserveScroll:true);
            }
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Tag manager unavailable",ex);Notify(OrganizeText.Get("tags.unavailable"));}
        finally{libraryMutation=false;if(!closed)BuildHeader();}
    }
}
