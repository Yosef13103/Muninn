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
    // Shared native settings surface. Cards reflow vertically when the modal is
    // constrained by the viewport; an empty description takes no space.
    private static StackPanel FolderSection(Panel parent,string title,string description,string id)
    {
        var content=new StackPanel();
        var card=Surface("Raised",10);
        card.BorderThickness=new Thickness(1);Res(card,Border.BorderBrushProperty,"Line");
        card.Padding=new Thickness(14);card.Margin=new Thickness(0,0,0,12);card.Child=content;
        Auto(card,id,title);
        var heading=T(title,15,"Fg1",true);
        content.Children.Add(heading);
        var hint=T(description,12,"Fg2");hint.TextWrapping=TextWrapping.Wrap;hint.TextTrimming=TextTrimming.None;
        hint.Margin=new Thickness(0,4,0,10);content.Children.Add(hint);
        if(description.Length==0){hint.Visibility=Visibility.Collapsed;heading.Margin=new Thickness(0,0,0,10);}
        parent.Children.Add(card);return content;
    }

    private static void FolderField(Panel parent,string label,FrameworkElement field)
    {
        var caption=T(label,12,"Fg2",true);caption.Margin=new Thickness(0,8,0,4);
        parent.Children.Add(caption);parent.Children.Add(field);
    }

    // Two columns when wide; one column (right content below) when narrow.
    private static (StackPanel Left,StackPanel Right) OrganizationColumns(Panel parent,double breakpoint,double top=0,double ratio=1.35)
    {
        var split=new Grid{Margin=new Thickness(0,top,0,0)};
        split.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        split.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(ratio,GridUnitType.Star)});
        split.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        split.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        var left=new StackPanel();var right=new StackPanel{Margin=new Thickness(12,0,0,0)};
        Grid.SetColumn(right,1);split.Children.Add(left);split.Children.Add(right);parent.Children.Add(split);
        split.SizeChanged+=(_,_)=>{
            bool narrow=split.ActualWidth<breakpoint;
            Grid.SetColumn(right,narrow?0:1);Grid.SetRow(right,narrow?1:0);
            split.ColumnDefinitions[1].Width=narrow?new GridLength(0):new GridLength(ratio,GridUnitType.Star);
            right.Margin=narrow?new Thickness(0):new Thickness(12,0,0,0);
        };
        return (left,right);
    }

    private sealed record OrganizationScope(string? Id,string Label);
    // Display names are enough unless two identities share one. The exact ID is
    // then shown, and it always remains the routing value.
    private OrganizationScope[] OrganizationScopes(GameOrganizationSelection selected,IEnumerable<string?> definitions,string? context,string globalLabel)
    {
        var games=GameCatalogRuntime.Rows(AppSettings.Current.Games??new());
        var named=games.Select(g=>g.Id).Concat(selected.KnownGameIds).Concat(definitions).Append(context)
            .Where(id=>GameRecordingPolicy.IsId(id,256)).OfType<string>().Distinct(StringComparer.Ordinal)
            .Select(id=>new OrganizationScope(id,games.FirstOrDefault(g=>g.Id==id)?.DisplayName is {Length:>0} name?name:OrganizationGameName(id))).ToArray();
        var shared=named.GroupBy(s=>s.Label,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [new(null,globalLabel),..named.Select(s=>shared.Contains(s.Label)?s with{Label=s.Label+" ("+s.Id+")"}:s)
            .OrderBy(s=>s.Label,StringComparer.CurrentCultureIgnoreCase).ThenBy(s=>s.Id,StringComparer.Ordinal)];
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

    // Loaded cards already carry exact memberships. A selection reaching past
    // them has no known current state, which is reported as unknown, not guessed.
    private Dictionary<string,TValue>? LoadedOrganization<TValue>(string[] ids,Func<Muninn.Web.ClipDto,TValue> read)
    {
        var loaded=clips.Where(c=>ids.Contains(c.Id)).DistinctBy(c=>c.Id).ToDictionary(c=>c.Id,read);
        return ids.Length>0&&loaded.Count==ids.Length?loaded:null;
    }

    // Game folders: pick a folder on the left, act on it on the right. With clips
    // selected, moving them comes first and a "Game root" row takes them out again.
    // Without a chosen folder, the details card is the new-folder form.
    private async Task ManageCollectionsAsync(string? singleId=null)
    {
        if(closed||transition||libraryMutation||session.MutationActive||!libraryReady||!IsGallery)return;
        libraryMutation=true;
        var usage=new OrganizationUsage(session.SummaryAsync,summary,lifetime.Token);
        try
        {
            var requested=singleId!=null?new[]{singleId}:selection.ToArray();
            bool canAssign=requested.Length is >0 and <=MaxOrganizationClips;
            string[] selected=canAssign?requested:[];
            var organization=await session.OrganizationSelectionAsync(selected,lifetime.Token);
            var all=await session.CollectionsAsync(lifetime.Token);
            var context=selected.Length==0?(OrganizationContextScope()??(filter=="folder"?all.FirstOrDefault(c=>c.Id.ToString("D")==filterValue)?.GameId:null)):null;
            string? scope=organization.SingleKnownGame??context;
            var scopes=OrganizationScopes(organization,all.Select(c=>c.GameId),scope,OrganizeText.Get("folders.scope.shared"));
            var placed=LoadedOrganization(selected,c=>c.FolderDefinition?.Id);
            (string Kind,string Value,string Label)? requestedFilter=null;
            bool changed=false;
            string title=OrganizeText.Get("folders.title");
            await ShowInWindowOverlayAsync(title,860,overlay=>{
            var layout=new LibraryDialogLayout("GameFolders");
            var body=layout.Body;
            OrganizationHeading(layout,"folder",title,requested.Length>MaxOrganizationClips?OrganizeText.Format("folders.intro.toomany",MaxOrganizationClips)
                :canAssign?OrganizeText.Plural("folders.intro.selected",selected.Length):OrganizeText.Get("folders.intro"));
            var status=OrganizationStatus("GameFolderStatus");layout.Finish(status);

            var scopeChoice=new ComboBox{ItemsSource=scopes,DisplayMemberPath="Label",SelectedItem=scopes.FirstOrDefault(s=>s.Id==scope)??scopes[0],MinHeight=34};
            Auto(scopeChoice,"FolderGameScope",OrganizeText.Get("folders.scope"));
            var scopeActions=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};
            FolderField(body,OrganizeText.Get("folders.scope"),OrganizationInline(scopeChoice,scopeActions));
            var (left,right)=OrganizationColumns(body,590,12);

            var folderPanel=FolderSection(left,OrganizeText.Get("folders.list"),"","GameFolderListCard");
            var list=OrganizationList<LibraryCollection>("CollectionList",OrganizeText.Get("folders.list"));
            var search=OrganizationSearch(folderPanel,"FolderSearch",OrganizeText.Get("folders.search"),list);
            folderPanel.Children.Add(list);
            var emptyList=OrganizationHint("");emptyList.Margin=new Thickness(0,0,0,8);
            System.Windows.Automation.AutomationProperties.SetAutomationId(emptyList,"FolderListEmpty");folderPanel.Children.Add(emptyList);
            var navigation=new WrapPanel();folderPanel.Children.Add(navigation);

            // Selected clips first: that is why the dialog was opened from a selection.
            var membership=FolderSection(right,OrganizeText.Plural("folders.assign",selected.Length),OrganizeText.Get("folders.assign.hint"),"GameFolderMembershipCard");
            ShowOrganizationCard(membership,canAssign);
            var associate=new CheckBox{Visibility=Visibility.Collapsed,Margin=new Thickness(0,0,0,8)};
            var associateLabel=OrganizationHint("",13,"Fg1");associate.Content=associateLabel;
            Auto(associate,"AssociateUnknownGame",OrganizeText.Get("folders.associate.name"));membership.Children.Add(associate);
            var membershipActions=new WrapPanel();membership.Children.Add(membershipActions);

            var details=FolderSection(right,OrganizeText.Get("folders.new"),OrganizeText.Get("folders.details.new"),"GameFolderDetailsCard");
            var name=new TextBox{MaxLength=64,MinHeight=34};Auto(name,"CollectionName",OrganizeText.Get("folders.name"));
            var nameAction=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};
            FolderField(details,OrganizeText.Get("folders.name"),OrganizationInline(name,nameAction));
            var nameHint=OrganizationHint("",12,"Err");nameHint.Margin=new Thickness(0,4,0,0);
            System.Windows.Automation.AutomationProperties.SetAutomationId(nameHint,"CollectionNameHint");details.Children.Add(nameHint);
            var color=OrganizationColorPicker("FolderColor",OrganizeText.Get("folders.color"));
            var colorAction=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};
            FolderField(details,OrganizeText.Get("folders.color"),OrganizationInline(color,colorAction));
            var createActions=new WrapPanel{Margin=new Thickness(0,12,0,0)};details.Children.Add(createActions);
            var editActions=new WrapPanel{Margin=new Thickness(0,12,0,0)};details.Children.Add(editActions);
            var confirmation=OrganizationConfirmation(details);

            LibraryCollection? armed=null;
            void Disarm(){armed=null;Reveal(confirmation.Panel,false);}
            LibraryCollection? Current()=>(list.SelectedItem as OrganizationRow<LibraryCollection>)?.Definition;
            string loadedName="";string? loadedColor=null;bool reloading=false;
            Action updateDismiss=()=>{},displayRouting=()=>{};
            bool Dirty()=>name.Text!=loadedName||ChosenOrganizationColor(color)!=loadedColor||associate.IsChecked==true;
            void ResetDraft()
            {
                name.Text=loadedName;SelectOrganizationColor(color,loadedColor);associate.IsChecked=false;Disarm();updateDismiss();
            }
            void DisplayDetails()
            {
                var folder=Current();
                OrganizationCardTitle(details).Text=folder?.Name??OrganizeText.Get("folders.new");
                OrganizationCardHint(details).Text=folder==null?(scope==null?OrganizeText.Get("folders.details.newshared"):OrganizeText.Format("folders.details.new",ScopeLabel(scopes,scope)))
                    :(usage.Folder(folder.Id) is {} count?OrganizeText.Plural("organize.clips",count)+" · ":"")+(folder.GameId==null?OrganizeText.Get("folders.kind.shared"):ScopeLabel(scopes,folder.GameId));
            }
            void LoadDraft()
            {
                var folder=Current();loadedName=folder?.Name??"";loadedColor=folder?.Color;
                bool link=organization.UnknownCount>0&&folder?.GameId!=null&&organization.CanAssign(folder.GameId);
                associate.IsChecked=false;Reveal(associate,link);
                if(link)associateLabel.Text=OrganizeText.Plural("folders.associate",organization.UnknownCount,ScopeLabel(scopes,folder!.GameId));
                DisplayDetails();ResetDraft();displayRouting();
            }
            bool CanNavigate()
            {
                if(!Dirty())return true;
                status.Text=OrganizeText.Get("folders.status.unsaved");return false;
            }
            // Rebuilds rows without touching the draft. The chosen folder stays
            // listed while search hides others, so edits never change target.
            void ShowRows(Guid? id)
            {
                var folders=all.Where(c=>c.AppliesTo(scope)).OrderBy(c=>c.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(c=>c.Id).ToArray();
                var rows=folders.Where(c=>c.Id==id||OrganizationMatches(search.Text,c.Name))
                    .Select(c=>new OrganizationRow<LibraryCollection>(c,c.Name,OrganizeText.Get(c.GameId==null?"folders.kind.shared":"folders.kind.game"),usage.Folder(c.Id),c.Color)).ToList();
                if(canAssign)rows.Insert(0,new(null,OrganizeText.Get("folders.root"),OrganizeText.Get("folders.root.subtitle"),null,null));
                bool prior=reloading;reloading=true;
                try{list.ItemsSource=rows;list.SelectedItem=rows.FirstOrDefault(r=>r.Definition?.Id==id);}
                finally{reloading=prior;}
                ShowOrganizationSearch(search,folders.Length);
                Reveal(list,rows.Count>0);
                Reveal(emptyList,folders.Length==0||rows.All(r=>r.Definition==null));
                emptyList.Text=OrganizeText.Get(folders.Length==0?"folders.list.empty":"folders.list.nomatch");
                OrganizationCardTitle(folderPanel).Text=folders.Length==0?OrganizeText.Get("folders.list"):OrganizeText.Plural("folders.count",folders.Length);
            }
            void Populate(Guid? id=null){ShowRows(id);LoadDraft();}
            async Task ReloadAsync(Guid? id=null,bool keepName=false,bool keepColor=false,bool keepAssociation=false)
            {
                string draftName=name.Text;var draftColor=ChosenOrganizationColor(color);bool draftAssociation=associate.IsChecked==true;
                all=await session.CollectionsAsync(lifetime.Token);Populate(id);
                if(keepName)name.Text=draftName;
                if(keepColor)SelectOrganizationColor(color,draftColor);
                if(keepAssociation&&associate.Visibility==Visibility.Visible)associate.IsChecked=draftAssociation;
                updateDismiss();
            }
            usage.Changed+=()=>{
                if(overlay.Busy)return;
                var focus=KeepOrganizationFocus(list);ShowRows(Current()?.Id);DisplayDetails();updateDismiss();focus();
            };
            search.TextChanged+=(_,_)=>ShowRows(Current()?.Id);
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
            associate.Checked+=(_,_)=>updateDismiss();associate.Unchecked+=(_,_)=>updateDismiss();
            var routeHost=new StackPanel();
            UIElement[] lockable=[scopeChoice,scopeActions,search,list,navigation,membership,name,nameAction,color,colorAction,createActions,editActions,confirmation.Panel,routeHost];
            async Task Perform(Func<Task> work)
            {
                if(overlay.Busy)return;
                var focus=KeepOrganizationFocus(list);
                usage.Suspend();overlay.Busy=true;foreach(var item in lockable)item.IsEnabled=false;updateDismiss();
                try{await work();}
                catch(OperationCanceledException){}
                catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native collection operation rejected",ex);status.Text=ex is LibraryConflictException or ArgumentException or IOException?ex.Message:OrganizeText.Get("folders.status.failed");}
                finally
                {
                    overlay.Busy=false;foreach(var item in lockable)item.IsEnabled=true;
                    updateDismiss();focus();
                    if(changed)usage.Refresh();
                }
            }
            async Task Create(string? game)=>await Perform(async()=>{
                var created=await session.CreateCollectionAsync(name.Text,lifetime.Token,game,ChosenOrganizationColor(color));
                changed=true;search.Clear();await ReloadAsync(created.Id);
                status.Text=OrganizeText.Format(canAssign?"folders.status.creatednext":"folders.status.created",created.Name);
            });
            var createGlobal=Btn(OrganizeText.Get("folders.create.shared"),async()=>await Create(null),"folderplus","PrimaryButton",34,"CreateCollection");Append(createActions,createGlobal);
            var createScoped=Btn(OrganizeText.Get("folders.create"),async()=>await Create(scope??throw new ArgumentException(OrganizeText.Get("folders.status.choosegame"))),"folderplus","PrimaryButton",34,"CreateScopedFolder");Append(createActions,createScoped);
            var rename=Btn(OrganizeText.Get("organize.savename"),async()=>await Perform(async()=>{
                if(Current() is not {} current)return;
                await session.RenameCollectionAsync(current,name.Text,lifetime.Token);
                changed=true;await ReloadAsync(current.Id,keepColor:true,keepAssociation:true);status.Text=OrganizeText.Get("folders.status.renamed");
            }),null,"StandardButton",32,"RenameCollection");Append(nameAction,rename);
            var applyColor=Btn(OrganizeText.Get("organize.savecolor"),async()=>await Perform(async()=>{
                if(Current() is not {} current)return;
                await session.SetCollectionColorAsync(current,ChosenOrganizationColor(color),lifetime.Token);
                changed=true;await ReloadAsync(current.Id,keepName:true,keepAssociation:true);status.Text=OrganizeText.Get("folders.status.colorsaved");
            }),null,"StandardButton",32,"ApplyFolderColor");Append(colorAction,applyColor);
            var viewFolder=Btn(OrganizeText.Get("folders.view"),()=>{
                if(!CanNavigate()||Current() is not {} item)return;
                requestedFilter=("folder",item.Id.ToString("D"),item.Name+" · "+ScopeLabel(scopes,item.GameId));overlay.Complete();
            },"grid","StandardButton",32,"ViewGameFolderClips");Append(editActions,viewFolder);
            var remove=Btn(OrganizeText.Get("folders.remove"),()=>{
                if(!CanNavigate()||Current() is not {} current)return;
                armed=current;
                confirmation.Text.Text=OrganizeText.Format("folders.remove.confirm",current.Name);
                ShowOrganizationConfirmation(confirmation.Panel,confirmation.Actions.Children[0]);
            },"trash","GhostButton",32,"DeleteCollection");
            MarkDestructive(remove);Append(editActions,remove,6);
            Append(confirmation.Actions,Btn(OrganizeText.Get("folders.remove.keep"),()=>{Disarm();remove.Focus();},null,"StandardButton",32,"Keep folder"));
            var confirmRemove=Btn(OrganizeText.Get("folders.remove.yes"),async()=>await Perform(async()=>{
                if(armed is not {} expected||Current()!=expected||!CanNavigate())return;
                Disarm();await session.DeleteCollectionAsync(expected,lifetime.Token);changed=true;
                if(placed!=null)foreach(var id in placed.Where(p=>p.Value==expected.Id).Select(p=>p.Key).ToArray())placed[id]=null;
                await ReloadAsync();status.Text=OrganizeText.Get("folders.status.removed");
            }),null,"GhostButton",32,"ConfirmFolderRemoval");MarkDestructive(confirmRemove);Append(confirmation.Actions,confirmRemove,6);
            var assign=Btn(OrganizeText.Plural("folders.assign.root",selected.Length),async()=>await Perform(async()=>{
                if(!canAssign)return;
                var current=Current();
                int count=await session.AssignGameFolderAsync(selected,current,associate.IsChecked==true,lifetime.Token);
                changed=true;if(placed!=null)foreach(var id in selected)placed[id]=current?.Id;
                organization=await session.OrganizationSelectionAsync(selected,lifetime.Token);
                status.Text=OrganizeText.Plural("folders.status.assigned",count);await ReloadAsync(current?.Id,keepName:true,keepColor:true);
            }),null,"PrimaryButton",34,"AssignCollection");Append(membershipActions,assign);
            var newFolder=Btn(OrganizeText.Get("folders.newdraft"),()=>{
                if(!CanNavigate())return;
                list.SelectedItem=canAssign?list.Items[0]:null;
                LoadDraft();name.Focus();
            },"plus","GhostButton",32,"NewFolderDraft");Append(navigation,newFolder);
            var viewGame=Btn(OrganizeText.Get("folders.viewgame"),()=>{
                if(!CanNavigate()||scope==null)return;
                requestedFilter=("game-id",scope,ScopeLabel(scopes,scope));overlay.Complete();
            },"grid","GhostButton",32,"ViewScopedGameClips");Append(scopeActions,viewGame);
            OnOrganizationEnter(name,createGlobal,createScoped,rename);OnOrganizationDelete(list,remove);

            // What the selected clips are in now, and why the move cannot run yet.
            void DisplayMembership()
            {
                var folder=Current();bool fits=organization.CanAssign(folder?.GameId);
                bool link=associate.Visibility==Visibility.Visible&&associate.IsChecked!=true;
                bool already=placed!=null&&associate.Visibility!=Visibility.Visible&&placed.Values.All(id=>id==folder?.Id);
                string FolderName(Guid? id)=>id==null?OrganizeText.Get("folders.root"):all.FirstOrDefault(c=>c.Id==id)?.Name??OrganizeText.Get("folders.assign.elsewhere");
                OrganizationCardHint(membership).Text=!fits?OrganizeText.Get("folders.assign.othergame"):link?OrganizeText.Get("folders.assign.needlink")
                    :placed==null?OrganizeText.Get("folders.assign.hint")
                    :OrganizeText.Format("folders.assign.now",string.Join(", ",placed.Values.GroupBy(id=>id).OrderByDescending(g=>g.Count())
                        .Select(g=>OrganizeText.Format("folders.assign.group",FolderName(g.Key),g.Count()))));
                SetOrganizationLabel(assign,folder!=null?OrganizeText.Plural("folders.assign.to",selected.Length,folder.Name):OrganizeText.Plural("folders.assign.root",selected.Length));
                assign.IsEnabled=!overlay.Busy&&canAssign&&fits&&!link&&!already;
            }

            // Routing answers one question; its options open only when asked for.
            {
                string GameScope()=>scope??throw new ArgumentException(OrganizeText.Get("folders.status.choosegame"));
                body.Children.Add(routeHost);
                var routing=FolderSection(routeHost,OrganizeText.Get("routing.title"),OrganizeText.Get("routing.hint"),"GameFolderRoutingCard");
                GameCollectionPreference Preference()=>AppSettings.Current.RecordingCollections?.GetValueOrDefault(GameScope())??new();
                var state=OrganizationHint("",13,"Fg1");
                var stateCard=Surface("Sunken",8);stateCard.Padding=new Thickness(10,7,10,7);stateCard.Child=state;
                Auto(stateCard,"GameFolderRoutingState",OrganizeText.Get("routing.state"));
                var options=new StackPanel{Margin=new Thickness(0,10,0,0),Visibility=Visibility.Collapsed};
                Button change=null!;
                change=Btn(OrganizeText.Get("routing.change"),()=>{
                    bool open=options.Visibility!=Visibility.Visible;Reveal(options,open);
                    SetOrganizationLabel(change,OrganizeText.Get(open?"routing.hide":"routing.change"));
                },null,"GhostButton",32,"FolderRoutingToggle");
                routing.Children.Add(OrganizationInline(stateCard,change));routing.Children.Add(options);
                var modeHint=OrganizationHint(OrganizeText.Get("routing.mode.hint"));modeHint.Margin=new Thickness(0,0,0,8);options.Children.Add(modeHint);
                var modes=new WrapPanel();options.Children.Add(modes);
                var links=new StackPanel{Margin=new Thickness(0,8,0,0)};options.Children.Add(links);
                var executables=new ComboBox{MinHeight=34,HorizontalAlignment=HorizontalAlignment.Stretch};
                Auto(executables,"CollectionExecutable",OrganizeText.Get("routing.executable"));
                FolderField(links,OrganizeText.Get("routing.executable"),executables);
                var target=OrganizationHint("");target.Margin=new Thickness(0,6,0,6);links.Children.Add(target);
                var linkActions=new WrapPanel();links.Children.Add(linkActions);

                async Task SaveRoute(Func<GameCollectionPreference,GameCollectionPreference> update)=>await Perform(()=>{
                    var next=update(Preference());
                    if(!RecordingCollections.SavePreference(GameScope(),next))throw new IOException(OrganizeText.Get("routing.status.failed"));
                    changed=true;displayRouting();status.Text=OrganizeText.Get(AppSettings.SaveDisabled?"routing.status.preview":"routing.status.saved");
                    return Task.CompletedTask;
                });
                Guid SelectedFolder()
                {
                    if(Current() is not {} item||!item.AppliesTo(GameScope()))throw new ArgumentException(OrganizeText.Get("routing.status.selectgamefolder"));
                    return item.Id;
                }
                ImmutableDictionary<string,Guid> Unlinked(GameCollectionPreference preference,string path)
                {
                    var saved=preference.Executables??ImmutableDictionary<string,Guid>.Empty;
                    return saved.RemoveRange(saved.Keys.Where(k=>StringComparer.OrdinalIgnoreCase.Equals(CatalogPaths.LocalPath(k),path)));
                }
                var automatic=Btn(OrganizeText.Get("routing.automatic"),async()=>await SaveRoute(p=>p with{Automatic=true,ManualCollection=null}),null,"StandardButton",30,"FolderAutomatic");
                var toRoot=Btn(OrganizeText.Get("folders.root"),async()=>await SaveRoute(p=>p with{Automatic=false,ManualCollection=null}),null,"StandardButton",30,"FolderDefaultRoot");
                var toFolder=Btn(OrganizeText.Get("routing.selected"),async()=>await SaveRoute(p=>p with{Automatic=false,ManualCollection=SelectedFolder()}),null,"StandardButton",30,"FolderManualDefault");
                Append(modes,automatic);Append(modes,toRoot,6);Append(modes,toFolder,6);
                var linkExecutable=Btn(OrganizeText.Get("routing.link"),async()=>await SaveRoute(p=>{
                    if(executables.SelectedItem is not string path||!VerifiedExecutable(path,GameScope()))throw new ArgumentException(OrganizeText.Get("routing.status.chooseexe"));
                    return p with{Executables=Unlinked(p,path).SetItem(path,SelectedFolder())};
                }),null,"StandardButton",30,"FolderLinkExecutable");Append(linkActions,linkExecutable);
                var unlinkExecutable=Btn(OrganizeText.Get("routing.unlink"),async()=>await SaveRoute(p=>{
                    if(executables.SelectedItem is not string path)throw new ArgumentException(OrganizeText.Get("routing.status.selectexe"));
                    return p with{Executables=Unlinked(p,path)};
                }),null,"GhostButton",30,"FolderUnlinkExecutable");Append(linkActions,unlinkExecutable,6);

                displayRouting=()=>{
                    if(scope==null)return;
                    var preference=Preference();var folder=Current();
                    string FolderName(Guid? id)=>id==null?OrganizeText.Get("folders.root"):all.FirstOrDefault(c=>c.Id==id&&c.AppliesTo(scope))?.Name??OrganizeText.Get("routing.unavailable");
                    state.Text=preference.Automatic?OrganizeText.Get("routing.now.automatic"):OrganizeText.Format("routing.now.folder",FolderName(preference.ManualCollection));
                    // The active choice is ticked and has nothing left to do.
                    void Offer(Button choice,string label,bool active,bool possible=true)
                    {
                        SetOrganizationLabel(choice,active?OrganizeText.Format("routing.active",label):label);choice.IsEnabled=possible&&!active;
                    }
                    Offer(automatic,OrganizeText.Get("routing.automatic"),preference.Automatic);
                    Offer(toRoot,OrganizeText.Get("folders.root"),!preference.Automatic&&preference.ManualCollection==null);
                    Offer(toFolder,folder?.Name??OrganizeText.Get("routing.selected"),folder!=null&&!preference.Automatic&&preference.ManualCollection==folder.Id,folder!=null);

                    var executable=executables.SelectedItem as string;Reveal(links,executable!=null);
                    if(executable==null)return;
                    var resolved=(preference with{Automatic=true}).Resolve(executable);
                    bool explicitLink=preference.Executables?.Keys.Any(k=>StringComparer.OrdinalIgnoreCase.Equals(CatalogPaths.LocalPath(k),executable))==true;
                    var detected=explicitLink?null:GameCatalogRuntime.Match(executable,true).Entry;
                    bool related=detected!=null&&detected.Id==scope&&!detected.RelatedTitles.IsDefaultOrEmpty;
                    target.Text=OrganizeText.Format("routing.exe.target",related?OrganizeText.Get("routing.exe.related"):FolderName(resolved));
                    SetOrganizationLabel(linkExecutable,folder==null?OrganizeText.Get("routing.link"):OrganizeText.Format("routing.link.to",folder.Name));
                    linkExecutable.IsEnabled=folder!=null&&!(explicitLink&&resolved==folder.Id);
                    unlinkExecutable.IsEnabled=explicitLink;
                };
                executables.SelectionChanged+=(_,_)=>{executables.ToolTip=executables.SelectedItem;displayRouting();};
                void RefreshScope()
                {
                    scope=(scopeChoice.SelectedItem as OrganizationScope)?.Id;
                    Reveal(routeHost,scope!=null);
                    search.Clear();Populate();
                    var paths=scope==null?[]:GameCatalogRuntime.Rows(AppSettings.Current.Games??new()).FirstOrDefault(e=>e.Id==scope)?.Executables
                        .Select(CatalogPaths.LocalPath).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
                        .Where(p=>VerifiedExecutable(p,GameScope())).ToArray()??[];
                    executables.ItemsSource=paths;executables.SelectedIndex=paths.Length>0?0:-1;
                    displayRouting();updateDismiss();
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
                var folder=Current();bool ready=!overlay.Busy,editing=folder!=null;string typed=name.Text.Trim();
                string? target=editing?folder!.GameId:scope;
                bool taken=typed.Length>0&&all.Any(c=>c.GameId==target&&c.Id!=folder?.Id&&SameOrganizationName(c.Name,typed));
                bool valid=ClipDetails.IsValidTag(typed)&&!taken;
                nameHint.Text=taken?OrganizeText.Get("folders.name.taken"):typed.Length>0&&!valid?OrganizeText.Get("folders.name.invalid"):"";
                Reveal(nameHint,nameHint.Text.Length>0);
                // New-folder mode shows create; edit mode shows save, view and remove.
                Reveal(createActions,!editing);Reveal(createGlobal,!editing&&scope==null);Reveal(createScoped,!editing&&scope!=null);
                Reveal(rename,editing);Reveal(applyColor,editing);Reveal(editActions,editing);Reveal(newFolder,editing);
                createGlobal.IsEnabled=ready&&!editing&&scope==null&&valid;
                createScoped.IsEnabled=ready&&!editing&&scope!=null&&valid;
                rename.IsEnabled=ready&&editing&&valid&&name.Text!=loadedName;
                applyColor.IsEnabled=ready&&editing&&ChosenOrganizationColor(color)!=loadedColor;
                remove.IsEnabled=viewFolder.IsEnabled=newFolder.IsEnabled=ready&&editing&&!Dirty();
                Reveal(viewGame,scope!=null);viewGame.IsEnabled=ready&&scope!=null&&!Dirty();
                DisplayMembership();
            };
            updateDismiss();
            if(usage.Current==null)usage.Refresh();
            overlay.InitialFocus=canAssign||all.Any(c=>c.AppliesTo(scope))?list:name;return layout.Root;
            },contentOwnsScroll:true);
            await usage.StopAsync();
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
        finally{await usage.StopAsync();libraryMutation=false;if(!closed)BuildHeader();}
    }

    private static bool VerifiedExecutable(string path,string scope)
    {
        var match=GameCatalogRuntime.Match(path,true);
        return match.Kind==CatalogMatchKind.Game&&match.Entry?.Id==scope;
    }

    // Tags: same shape as game folders. A chosen tag is edited; no choice is the
    // new-tag form. With clips selected, creating a tag also applies it.
    private async Task BulkTagsAsync(string? singleId=null)
    {
        if(closed||transition||libraryMutation||session.MutationActive||!libraryReady||!IsGallery)return;
        libraryMutation=true;bool changed=false;
        var usage=new OrganizationUsage(session.SummaryAsync,summary,lifetime.Token);
        try
        {
            var requested=singleId!=null?new[]{singleId}:selection.ToArray();
            bool canApply=requested.Length is >0 and <=MaxOrganizationClips;
            string[] ids=canApply?requested:[];
            var organization=await session.OrganizationSelectionAsync(ids,lifetime.Token);
            var definitions=await session.TagsAsync(lifetime.Token);
            var context=ids.Length==0?(OrganizationContextScope()??(filter=="tag-definition"?definitions.FirstOrDefault(t=>t.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)==filterValue)?.GameId:null)):null;
            string? scope=organization.SingleKnownGame??context;
            var scopes=OrganizationScopes(organization,definitions.Select(t=>t.GameId),scope,OrganizeText.Get("tags.scope.global"));
            var tagged=LoadedOrganization(ids,c=>c.TagDefinitions.Select(t=>t.Id).ToHashSet());
            (string Kind,string Value,string Label)? requestedFilter=null;
            string title=OrganizeText.Get("tags.title");
            await ShowInWindowOverlayAsync(title,860,overlay=>{
                var layout=new LibraryDialogLayout("TagManager");
                OrganizationHeading(layout,"tag",title,canApply?OrganizeText.Plural("tags.intro.selected",ids.Length):OrganizeText.Get("tags.intro"));
                var feedback=OrganizationStatus("TagManagerFeedback");layout.Finish(feedback);
                var scopeChoice=new ComboBox{ItemsSource=scopes,DisplayMemberPath="Label",SelectedItem=scopes.FirstOrDefault(s=>s.Id==scope)??scopes[0],MinHeight=34};
                Auto(scopeChoice,"TagGameScope",OrganizeText.Get("tags.scope"));FolderField(layout.Body,OrganizeText.Get("tags.scope"),scopeChoice);
                var (left,right)=OrganizationColumns(layout.Body,590,12);

                var library=FolderSection(left,OrganizeText.Get("tags.list"),"","TagDefinitionCard");
                var list=OrganizationList<LibraryTagDefinition>("TagDefinitionList",OrganizeText.Get("tags.list"));
                var search=OrganizationSearch(library,"TagSearch",OrganizeText.Get("tags.search"),list);
                library.Children.Add(list);
                var emptyList=OrganizationHint("");emptyList.Margin=new Thickness(0,0,0,8);
                System.Windows.Automation.AutomationProperties.SetAutomationId(emptyList,"TagListEmpty");library.Children.Add(emptyList);
                var navigation=new WrapPanel();library.Children.Add(navigation);

                // Selected clips first when the manager was opened from a selection.
                var membership=FolderSection(canApply?right:left,canApply?OrganizeText.Plural("tags.apply",ids.Length):OrganizeText.Get("tags.apply.title"),
                    canApply?OrganizeText.Get("tags.apply.hint"):OrganizeText.Format("tags.apply.none",MaxOrganizationClips),"TagMembershipCard");
                var membershipActions=new WrapPanel();membership.Children.Add(membershipActions);

                var details=FolderSection(right,OrganizeText.Get("tags.new"),OrganizeText.Get("tags.details.global"),"TagDetailsCard");
                var name=new TextBox{MaxLength=ClipDetails.MaxTagLength,MinHeight=34};Auto(name,"BulkTagName",OrganizeText.Get("tags.name"));
                var nameAction=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};
                FolderField(details,OrganizeText.Get("tags.name"),OrganizationInline(name,nameAction));
                var nameHint=OrganizationHint("",12,"Err");nameHint.Margin=new Thickness(0,4,0,0);
                System.Windows.Automation.AutomationProperties.SetAutomationId(nameHint,"BulkTagNameHint");details.Children.Add(nameHint);
                var color=OrganizationColorPicker("TagColor",OrganizeText.Get("tags.color"));
                var colorAction=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};
                FolderField(details,OrganizeText.Get("tags.color"),OrganizationInline(color,colorAction));
                var actions=new WrapPanel{Margin=new Thickness(0,12,0,0)};details.Children.Add(actions);
                var more=new WrapPanel{Margin=new Thickness(0,12,0,0)};details.Children.Add(more);
                var removal=OrganizationConfirmation(details);var conversion=OrganizationConfirmation(details);

                LibraryTagDefinition? Current()=>(list.SelectedItem as OrganizationRow<LibraryTagDefinition>)?.Definition;
                LibraryTagDefinition? armed=null,armedConversion=null;
                void Disarm(){armed=null;armedConversion=null;Reveal(removal.Panel,false);Reveal(conversion.Panel,false);}
                string loadedName="";string? loadedColor=null;bool reloading=false;
                Action updateDismiss=()=>{};
                bool Dirty()=>name.Text!=loadedName||ChosenOrganizationColor(color)!=loadedColor;
                void ResetDraft(){name.Text=loadedName;SelectOrganizationColor(color,loadedColor);Disarm();updateDismiss();}
                int? Holding(long id)=>tagged?.Values.Count(tags=>tags.Contains(id));
                void DisplayDetails()
                {
                    var tag=Current();
                    OrganizationCardTitle(details).Text=tag==null?OrganizeText.Get("tags.new"):"#"+tag.Name;
                    OrganizationCardHint(details).Text=tag==null?(scope==null?OrganizeText.Get("tags.details.global"):OrganizeText.Format("tags.details.game",ScopeLabel(scopes,scope)))
                        :(usage.Tag(tag.Id) is {} count?OrganizeText.Plural("organize.clips",count)+" · ":"")+(tag.GameId==null?OrganizeText.Get("tags.kind.global"):ScopeLabel(scopes,tag.GameId));
                }
                void LoadDraft()
                {
                    loadedName=Current()?.Name??"";loadedColor=Current()?.Color;DisplayDetails();ResetDraft();
                }
                bool CanNavigate()
                {
                    if(!Dirty())return true;
                    feedback.Text=OrganizeText.Get("tags.status.unsaved");return false;
                }
                // Rebuilds rows without touching the draft; the edited tag stays listed.
                void ShowRows(long? id)
                {
                    var tags=definitions.Where(t=>t.AppliesTo(scope)).OrderBy(t=>t.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(t=>t.Id).ToArray();
                    var rows=tags.Where(t=>t.Id==id||OrganizationMatches(search.Text,t.Name)).Select(t=>{
                        string kind=t.GameId==null?OrganizeText.Get("tags.kind.global"):ScopeLabel(scopes,t.GameId);
                        if(Holding(t.Id) is >0 and var held)kind+=" · "+(held==ids.Length?OrganizeText.Get("tags.held.all"):OrganizeText.Format("tags.held.some",held,ids.Length));
                        return new OrganizationRow<LibraryTagDefinition>(t,t.Name,kind,usage.Tag(t.Id),t.Color);
                    }).ToArray();
                    bool prior=reloading;reloading=true;
                    try{list.ItemsSource=rows;list.SelectedItem=rows.FirstOrDefault(x=>x.Definition?.Id==id);}
                    finally{reloading=prior;}
                    ShowOrganizationSearch(search,tags.Length);
                    Reveal(list,rows.Length>0);Reveal(emptyList,rows.Length==0);
                    emptyList.Text=OrganizeText.Get(tags.Length==0?"tags.list.empty":"tags.list.nomatch");
                    OrganizationCardTitle(library).Text=tags.Length==0?OrganizeText.Get("tags.list"):OrganizeText.Plural("tags.count",tags.Length);
                }
                void Populate(long? id=null){ShowRows(id);LoadDraft();}
                async Task Reload(long? id=null,bool keepName=false,bool keepColor=false)
                {
                    string draftName=name.Text;var draftColor=ChosenOrganizationColor(color);
                    definitions=await session.TagsAsync(lifetime.Token);Populate(id);
                    if(keepName)name.Text=draftName;
                    if(keepColor)SelectOrganizationColor(color,draftColor);
                    updateDismiss();
                }
                usage.Changed+=()=>{
                    if(overlay.Busy)return;
                    var focus=KeepOrganizationFocus(list);ShowRows(Current()?.Id);DisplayDetails();updateDismiss();focus();
                };
                search.TextChanged+=(_,_)=>ShowRows(Current()?.Id);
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
                UIElement[] lockable=[scopeChoice,search,list,navigation,membership,name,nameAction,color,colorAction,actions,more,removal.Panel,conversion.Panel];
                async Task Perform(Func<Task> work)
                {
                    if(overlay.Busy)return;
                    var focus=KeepOrganizationFocus(list);
                    feedback.Text=OrganizeText.Get("tags.status.saving");
                    usage.Suspend();overlay.Busy=true;foreach(var item in lockable)item.IsEnabled=false;updateDismiss();
                    try{await work();}
                    catch(OperationCanceledException){}
                    catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Tag operation rejected",ex);feedback.Text=ex is LibraryConflictException or ArgumentException?ex.Message:OrganizeText.Get("tags.status.failed");}
                    finally
                    {
                        overlay.Busy=false;foreach(var item in lockable)item.IsEnabled=true;
                        updateDismiss();focus();
                        if(changed)usage.Refresh();
                    }
                }
                async Task<int> ApplyTo(LibraryTagDefinition tag,bool add)
                {
                    int count=await session.ApplyTagDefinitionAsync(ids,tag,add,lifetime.Token);changed=true;
                    if(tagged!=null)foreach(var held in tagged.Values){if(add)held.Add(tag.Id);else held.Remove(tag.Id);}
                    ShowRows(tag.Id);updateDismiss();return count;
                }
                async Task Create(string? game)=>await Perform(async()=>{
                    bool apply=canApply&&organization.CanTag(game);
                    var tag=await session.CreateTagAsync(name.Text,game,lifetime.Token,ChosenOrganizationColor(color),apply?ids:null);
                    if(apply&&tagged!=null)foreach(var held in tagged.Values)held.Add(tag.Id);
                    changed=true;search.Clear();await Reload(tag.Id);
                    feedback.Text=apply?OrganizeText.Plural("tags.status.createdapplied",ids.Length,tag.Name):OrganizeText.Get("tags.status.created");
                });
                var globalCreate=Btn(OrganizeText.Get("tags.create.global"),async()=>await Create(null),"plus","PrimaryButton",32,"CreateGlobalTag");Append(actions,globalCreate);
                var scopedCreate=Btn(OrganizeText.Get("tags.create.game"),async()=>await Create(scope??throw new ArgumentException(OrganizeText.Get("tags.status.choosegame"))),"plus","PrimaryButton",32,"CreateGameTag");Append(actions,scopedCreate);
                var newDraft=Btn(OrganizeText.Get("tags.newdraft"),()=>{if(!CanNavigate())return;list.SelectedItem=null;LoadDraft();name.Focus();},"plus","GhostButton",32,"NewTagDraft");Append(navigation,newDraft);
                var rename=Btn(OrganizeText.Get("organize.savename"),async()=>await Perform(async()=>{
                    if(Current() is not {} tag)return;
                    await session.EditTagAsync(tag,name.Text,lifetime.Token);changed=true;await Reload(tag.Id,keepColor:true);feedback.Text=OrganizeText.Get("tags.status.renamed");
                }),null,"StandardButton",32,"RenameTag");Append(nameAction,rename);
                var applyColor=Btn(OrganizeText.Get("organize.savecolor"),async()=>await Perform(async()=>{
                    if(Current() is not {} tag)return;
                    await session.SetTagDefinitionColorAsync(tag,ChosenOrganizationColor(color),lifetime.Token);
                    changed=true;await Reload(tag.Id,keepName:true);feedback.Text=OrganizeText.Get("tags.status.colorsaved");
                }),null,"StandardButton",32,"ApplyTagColor");Append(colorAction,applyColor);
                var view=Btn(OrganizeText.Get("tags.view"),()=>{
                    if(!CanNavigate()||Current() is not {} tag)return;
                    requestedFilter=("tag-definition",tag.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),"#"+tag.Name+" · "+ScopeLabel(scopes,tag.GameId));
                    overlay.Complete();
                },"filter","StandardButton",32,"ViewScopedTagClips");Append(more,view);
                var convert=Btn(OrganizeText.Get("tags.convert"),()=>{
                    if(!CanNavigate()||Current() is not {} tag)return;
                    Disarm();armedConversion=tag;
                    conversion.Text.Text=OrganizeText.Format(tag.GameId==null?"tags.convert.confirm.global":"tags.convert.confirm.game",tag.Name);
                    ShowOrganizationConfirmation(conversion.Panel,conversion.Actions.Children[0]);
                },"folder","GhostButton",32,"ConvertTagToFolder");Append(more,convert,6);
                var delete=Btn(OrganizeText.Get("tags.delete"),()=>{
                    if(!CanNavigate()||Current() is not {} tag)return;
                    Disarm();armed=tag;
                    removal.Text.Text=OrganizeText.Format("tags.delete.confirm",tag.Name,ScopeLabel(scopes,tag.GameId));
                    ShowOrganizationConfirmation(removal.Panel,removal.Actions.Children[0]);
                },"trash","GhostButton",32,"DeleteTag");MarkDestructive(delete);Append(more,delete,6);
                Append(conversion.Actions,Btn(OrganizeText.Get("tags.keep"),()=>{Disarm();convert.Focus();},null,"StandardButton",32,"CancelTagConversion"));
                Append(conversion.Actions,Btn(OrganizeText.Get("tags.convert.yes"),async()=>await Perform(async()=>{
                    if(armedConversion is not {} tag||Current()!=tag||!CanNavigate())return;
                    Disarm();int count=await session.ConvertTagToCollectionAsync(tag,lifetime.Token);
                    changed=true;await Reload();feedback.Text=OrganizeText.Plural("tags.status.converted",count);
                }),null,"PrimaryButton",32,"ConfirmTagConversion"),6);
                Append(removal.Actions,Btn(OrganizeText.Get("tags.keep"),()=>{Disarm();delete.Focus();},null,"StandardButton",32,"Keep tag"));
                var confirmDelete=Btn(OrganizeText.Get("tags.delete.yes"),async()=>await Perform(async()=>{
                    if(armed is not {} tag||Current()!=tag||!CanNavigate())return;
                    Disarm();await session.EditTagAsync(tag,null,lifetime.Token);changed=true;await Reload();feedback.Text=OrganizeText.Get("tags.status.deleted");
                }),null,"GhostButton",32,"ConfirmTagRemoval");MarkDestructive(confirmDelete);Append(removal.Actions,confirmDelete,6);
                async Task Apply(bool add)=>await Perform(async()=>{
                    if(Current() is not {} tag){feedback.Text=OrganizeText.Get("tags.status.selectfirst");return;}
                    if(!organization.CanTag(tag.GameId)){feedback.Text=OrganizeText.Get("tags.status.otherscope");return;}
                    int count=await ApplyTo(tag,add);feedback.Text=OrganizeText.Plural("tags.status.applied",count);
                });
                Button? addTag=null,removeTag=null;
                if(canApply)
                {
                    addTag=Btn(OrganizeText.Plural("tags.add",ids.Length),async()=>await Apply(true),null,"PrimaryButton",32,"BulkTagAdd");Append(membershipActions,addTag);
                    removeTag=Btn(OrganizeText.Plural("tags.remove",ids.Length),async()=>await Apply(false),null,"GhostButton",32,"BulkTagRemove");Append(membershipActions,removeTag,6);
                }
                OnOrganizationEnter(name,globalCreate,scopedCreate,rename);OnOrganizationDelete(list,delete);

                // Offer only the direction that would change something, and say why not.
                void DisplayMembership()
                {
                    if(addTag==null||removeTag==null)return;
                    var tag=Current();bool fits=tag!=null&&organization.CanTag(tag.GameId),ready=!overlay.Busy;
                    int? held=tag==null?null:Holding(tag.Id);
                    Reveal(membershipActions,tag!=null);
                    addTag.IsEnabled=ready&&fits&&held!=ids.Length;removeTag.IsEnabled=ready&&fits&&held!=0;
                    OrganizationCardHint(membership).Text=tag==null?OrganizeText.Get("tags.apply.hint"):!fits?OrganizeText.Get("tags.status.otherscope")
                        :held==null?OrganizeText.Format("tags.apply.unknown",tag.Name):held==0?OrganizeText.Format("tags.apply.held.none",tag.Name)
                        :held==ids.Length?OrganizeText.Format("tags.apply.held.all",tag.Name):OrganizeText.Format("tags.apply.held.some",tag.Name,held,ids.Length);
                    SetOrganizationLabel(addTag,tag!=null?OrganizeText.Plural("tags.add.named",ids.Length,tag.Name):OrganizeText.Plural("tags.add",ids.Length));
                    SetOrganizationLabel(removeTag,tag!=null?OrganizeText.Plural("tags.remove.named",ids.Length,tag.Name):OrganizeText.Plural("tags.remove",ids.Length));
                }
                void RefreshScope()
                {
                    scope=(scopeChoice.SelectedItem as OrganizationScope)?.Id;
                    search.Clear();Populate();updateDismiss();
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
                    var tag=Current();bool ready=!overlay.Busy,editing=tag!=null;string typed=name.Text.Trim();
                    string? target=editing?tag!.GameId:scope;
                    bool taken=typed.Length>0&&definitions.Any(t=>t.GameId==target&&t.Id!=tag?.Id&&SameOrganizationName(t.Name,typed));
                    bool valid=ClipDetails.IsValidTag(typed)&&!taken;
                    nameHint.Text=taken?OrganizeText.Get("tags.name.taken"):name.Text.Length>0&&!valid?OrganizeText.Get("tags.name.invalid"):"";
                    Reveal(nameHint,nameHint.Text.Length>0);
                    // New-tag mode shows create; edit mode shows save and the rarer actions.
                    bool andApply=canApply&&organization.CanTag(scope);
                    SetOrganizationLabel(globalCreate,andApply?OrganizeText.Plural("tags.create.apply",ids.Length):OrganizeText.Get("tags.create.global"));
                    SetOrganizationLabel(scopedCreate,andApply?OrganizeText.Plural("tags.create.apply",ids.Length):OrganizeText.Get("tags.create.game"));
                    Reveal(actions,!editing);Reveal(globalCreate,!editing&&scope==null);Reveal(scopedCreate,!editing&&scope!=null);
                    Reveal(rename,editing);Reveal(applyColor,editing);Reveal(more,editing);Reveal(newDraft,editing);
                    globalCreate.IsEnabled=ready&&!editing&&scope==null&&valid;
                    scopedCreate.IsEnabled=ready&&!editing&&scope!=null&&valid;
                    rename.IsEnabled=ready&&editing&&valid&&name.Text!=loadedName;
                    applyColor.IsEnabled=ready&&editing&&ChosenOrganizationColor(color)!=loadedColor;
                    delete.IsEnabled=convert.IsEnabled=view.IsEnabled=newDraft.IsEnabled=ready&&editing&&!Dirty();
                    DisplayMembership();
                };
                updateDismiss();
                if(usage.Current==null)usage.Refresh();
                overlay.InitialFocus=definitions.Any(t=>t.AppliesTo(scope))?list:name;return layout.Root;
            },contentOwnsScroll:true);
            await usage.StopAsync();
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
        finally{await usage.StopAsync();libraryMutation=false;if(!closed)BuildHeader();}
    }
}
