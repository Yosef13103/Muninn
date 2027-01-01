using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Muninn.Gallery;
using Muninn.Media;
using Muninn.Web;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    // Montage projects: choose or name a project on the left, build it on the
    // right. The build cards appear once a project is open. Every command saves
    // immediately; only the name field is a draft. The header names the next step.
    private async Task ManageProjectsAsync(string? singleId=null)
    {
        if(!IsGallery||!libraryReady||libraryMutation||session.MutationActive||closed||transition||modalDepth!=0)return;
        libraryMutation=true;
        NativeMontagePreview? montagePreview=null;
        void PauseHidden(object? sender,EventArgs args){if(WindowState==WindowState.Minimized)montagePreview?.Pause();}
        StateChanged+=PauseHidden;
        try
        {
            await DrainGalleryHoverAsync();
            string[] ids=singleId!=null?[singleId]:clips.Where(c=>selection.Contains(c.Id)).Select(c=>c.Id).ToArray();
            var roots=LibraryPageService.EligibleRoots(AppSettings.Current)??[];
            if(roots.Length==0){Notify(OrganizeText.Get("projects.noroot"));return;}
            string title=OrganizeText.Get("projects.title");
            await ShowInWindowOverlayAsync(title,960,overlay=>{
                var layout=new LibraryDialogLayout("Montage");
                var body=layout.Body;
                OrganizationHeading(layout,"layers",title,OrganizeText.Get("projects.intro"));
                var nextStep=OrganizationStatus("ProjectNextStep");
                nextStep.FontWeight=FontWeights.SemiBold;Res(nextStep,TextBlock.ForegroundProperty,"AccentFg");
                nextStep.Margin=new Thickness(0,6,0,0);layout.Header.Children.Add(nextStep);
                var status=OrganizationStatus("ProjectStatus");layout.Finish(status);
                var (left,right)=OrganizationColumns(body,680,0,1.8);

                // Project library: find, open or name one.
                var projectCard=FolderSection(left,OrganizeText.Get("projects.saved"),"","ProjectStepCard");
                var rootChoice=new ComboBox{ItemsSource=roots,SelectedIndex=0,MinHeight=34};
                Auto(rootChoice,"ProjectRoot",OrganizeText.Get("projects.root"));
                var rootRow=new StackPanel{Margin=new Thickness(0,0,0,10)};Reveal(rootRow,roots.Length>1);
                FolderField(rootRow,OrganizeText.Get("projects.root"),rootChoice);projectCard.Children.Add(rootRow);
                var projects=OrganizationList("ProjectList",OrganizeText.Get("projects.saved"),nameof(ProjectSummary.Name),
                    OrganizationRowTemplate(nameof(ProjectSummary.Name),null,new Binding(nameof(ProjectSummary.ClipCount)){Converter=ProjectRowText.Instance},null),
                    new Binding{Converter=ProjectRowText.Instance});
                var search=OrganizationSearch(projectCard,"ProjectSearch",OrganizeText.Get("projects.search"),projects);
                projectCard.Children.Add(projects);
                var noProjects=OrganizationHint("");noProjects.Margin=new Thickness(0,0,0,8);
                System.Windows.Automation.AutomationProperties.SetAutomationId(noProjects,"ProjectListEmpty");projectCard.Children.Add(noProjects);
                var navigation=new WrapPanel();projectCard.Children.Add(navigation);

                var nameCard=FolderSection(left,OrganizeText.Get("projects.new"),OrganizeText.Get("projects.new.hint"),"ProjectNameCard");
                var name=new TextBox{MaxLength=80,MinHeight=34};
                Auto(name,"ProjectName",OrganizeText.Get("projects.name"));FolderField(nameCard,OrganizeText.Get("projects.name"),name);
                var actions=new WrapPanel{Margin=new Thickness(0,10,0,0)};nameCard.Children.Add(actions);

                // Add clips
                var addCard=FolderSection(right,OrganizeText.Get("projects.step.add"),OrganizeText.Get("projects.step.add.hint"),"ProjectAddCard");
                var addActions=new WrapPanel();addCard.Children.Add(addActions);

                // Order, preview and soundtrack
                var orderCard=FolderSection(right,OrganizeText.Get("projects.step.order"),OrganizeText.Get("projects.step.order.hint"),"ProjectOrderCard");
                var members=new ListBox{MaxHeight=240,Margin=new Thickness(0,0,0,6)};
                Auto(members,"ProjectClipOrder",OrganizeText.Get("projects.order"));orderCard.Children.Add(members);
                var editActions=new WrapPanel{Margin=new Thickness(0,0,0,8)};orderCard.Children.Add(editActions);
                var confirm=OrganizationConfirmation(orderCard);
                var preview=montagePreview=new NativeMontagePreview();
                orderCard.Children.Add(preview);
                var music=OrganizationHint(OrganizeText.Get("projects.music.none"),13,"Fg1");
                System.Windows.Automation.AutomationProperties.SetAutomationId(music,"ProjectSoundtrack");
                var musicActions=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};
                var musicBar=Surface("Sunken",8);musicBar.Padding=new Thickness(10,6,6,6);musicBar.Child=OrganizationInline(music,musicActions);orderCard.Children.Add(musicBar);

                // Removed clips stay recoverable; the card appears only when there is something to restore.
                var removedCard=FolderSection(right,OrganizeText.Get("projects.removed"),OrganizeText.Get("projects.removed.hint"),"ProjectRemovedCard");
                var removedMembers=new ListBox{MaxHeight=120,Margin=new Thickness(0,0,0,8)};
                foreach(var rows in new[]{members,removedMembers})
                {
                    rows.BorderThickness=new Thickness(0);
                    rows.SetResourceReference(Control.BackgroundProperty,"Sunken");
                    rows.SetResourceReference(Control.ForegroundProperty,"Fg1");
                    rows.SetResourceReference(ItemsControl.ItemContainerStyleProperty,"MuninnGameRow");
                }
                Auto(removedMembers,"ProjectRemovedMembers",OrganizeText.Get("projects.removed"));removedCard.Children.Add(removedMembers);
                var recoveryActions=new WrapPanel();removedCard.Children.Add(recoveryActions);
                ShowOrganizationCard(removedCard,false);

                // Export options; the command itself stays in the fixed footer.
                var exportCard=FolderSection(right,OrganizeText.Get("projects.step.export"),OrganizeText.Get("projects.step.export.hint"),"ProjectExportCard");
                var software=new CheckBox{IsChecked=true,MinHeight=32,Content=OrganizationHint(OrganizeText.Get("projects.software"),13,"Fg1")};
                Auto(software,"ProjectSoftware",OrganizeText.Get("projects.software"));exportCard.Children.Add(software);

                UIElement[] lockable=[actions,navigation,addActions,editActions,musicActions,recoveryActions,removedMembers,projects,search,members,rootChoice,name,confirm.Panel,software];
                Project? project=null;ProjectWorkspace? workspace=null;
                CancellationTokenSource? operation=null;int armed=-1;
                NativeProjectClipChooser? chooser=null;
                bool presentingMembers=false,loadingProjects=false,changingRoot=false,reordering=false;
                // Clips chosen in Gallery go into the first project created here.
                bool placeSelection=ids.Length is >0 and <=MaxOrganizationClips;
                ProjectSummary[] saved=[];
                Action updateDismiss=()=>{},updateActions=()=>{};
                bool Dirty()=>name.Text!=(project?.Name??"");
                bool CanNavigate()
                {
                    if(!Dirty())return true;
                    status.Text=OrganizeText.Get("projects.status.unsavedname");return false;
                }
                void ResetDraft(){name.Text=project?.Name??"";Disarm();updateDismiss();updateActions();}
                name.TextChanged+=(_,_)=>{Disarm();updateDismiss();updateActions();};
                preview.CurrentChanged+=index=>{
                    if(reordering)return;
                    presentingMembers=true;
                    try{if(index>=0&&index<members.Items.Count)members.SelectedIndex=index;}
                    finally{presentingMembers=false;}
                };
                void Disarm(){armed=-1;Reveal(confirm.Panel,false);}
                void Present(int selected=-1)
                {
                    presentingMembers=true;
                    try
                    {
                        members.ItemsSource=project?.Clips.Select((p,i)=>OrganizeText.Format("projects.order.item",i+1,Path.GetFileName(p))).ToArray()??[];
                        if(selected>=0&&selected<members.Items.Count)members.SelectedIndex=selected;
                    }
                    finally{presentingMembers=false;}
                    music.Text=project?.Music is {} track?OrganizeText.Format("projects.music.track",Path.GetFileName(track)):OrganizeText.Get("projects.music.none");
                    var removed=project!=null&&workspace!=null?workspace.RemovedMembers(project):[];
                    removedMembers.ItemsSource=removed;ShowOrganizationCard(removedCard,removed.Length>0);
                    Disarm();
                    if(!overlay.Busy)preview.Bind(workspace,project);updateActions();
                }
                void ClearProject()
                {
                    project=null;name.Clear();Present();
                }
                void LoadList(string? folder=null){saved=workspace?.List()??[];ShowRows(folder);}
                // The open project stays listed while search hides others.
                void ShowRows(string? folder)
                {
                    loadingProjects=true;
                    try
                    {
                        var rows=saved.Where(p=>p.Folder==folder||OrganizationMatches(search.Text,p.Name)).ToArray();
                        projects.ItemsSource=rows;projects.SelectedItem=rows.FirstOrDefault(p=>p.Folder==folder);
                        ShowOrganizationSearch(search,saved.Length);
                        Reveal(projects,rows.Length>0);Reveal(noProjects,rows.Length==0);
                        noProjects.Text=OrganizeText.Get(saved.Length==0?"projects.saved.empty":"projects.saved.nomatch");
                        OrganizationCardTitle(projectCard).Text=saved.Length==0?OrganizeText.Get("projects.saved"):OrganizeText.Plural("projects.count",saved.Length);
                    }
                    finally{loadingProjects=false;}
                }
                search.TextChanged+=(_,_)=>ShowRows((projects.SelectedItem as ProjectSummary)?.Folder);
                void ChangeRoot()
                {
                    if(rootChoice.SelectedItem is not string root)return;
                    ClearProject();search.Clear();
                    // Never leave the previous location's projects listed if this one cannot be read.
                    saved=[];ShowRows(null);
                    workspace=new ProjectWorkspace(root,()=> (LibraryPageService.EligibleRoots(AppSettings.Current)??[])
                        .Contains(root,StringComparer.OrdinalIgnoreCase));
                    LoadList();Present();
                }
                void OpenSelected()
                {
                    if(projects.SelectedItem is not ProjectSummary selected||workspace==null)
                    {ClearProject();status.Text=OrganizeText.Get("projects.status.select");return;}
                    try
                    {
                        project=workspace.Open(selected.Folder);name.Text=project.Name;Present();
                        status.Text=OrganizeText.Get(project.RecoveredMemberOperation?"projects.status.recovered":"projects.status.opened");
                    }
                    catch
                    {
                        ClearProject();throw;
                    }
                }
                void Lock(bool busy)
                {
                    foreach(var item in lockable)item.IsEnabled=!busy;
                    if(chooser!=null)chooser.IsEnabled=!busy;
                    updateDismiss();updateActions();
                }
                async Task Perform(Func<CancellationToken,Task> work)
                {
                    if(overlay.Busy)return;
                    var focus=KeepOrganizationFocus(projects,members,removedMembers);
                    // The clip browser returns focus to its own controls.
                    bool browsing=chooser?.IsKeyboardFocusWithin==true;
                    using var cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    operation=cancel;overlay.Busy=true;Lock(true);
                    var priorProject=project;
                    Muninn.Mpv.MpvMontagePreview.Cursor? cursor=null;
                    try
                    {
                        cursor=await preview.SuspendAsync();
                        await work(cancel.Token);
                    }
                    catch(OperationCanceledException){status.Text=OrganizeText.Get("projects.status.cancelled");}
                    catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Project operation rejected",ex);status.Text=ex is ExportException or ArgumentException or IOException?ex.Message:OrganizeText.Get("projects.status.failed");}
                    finally
                    {
                        operation=null;overlay.Busy=false;Lock(false);if(!browsing)focus();
                        if(project==null||priorProject?.DirectoryIdentity!=project.DirectoryIdentity)cursor=null;
                        else if(cursor!=null)
                        {
                            // Rename retains directory/file identity but changes the leaf's parent.
                            var path=Path.Combine(project.Folder,Path.GetFileName(cursor.Path));
                            cursor=cursor with{Path=path,Playing=cursor.Playing&&WindowState!=WindowState.Minimized};
                        }
                        if(!closed&&!lifetime.IsCancellationRequested)preview.Bind(workspace,project,cursor);
                    }
                }
                projects.SelectionChanged+=(_,e)=>{
                    if(overlay.Busy||loadingProjects)return;
                    if(!CanNavigate())
                    {
                        loadingProjects=true;
                        try{projects.SelectedItem=e.RemovedItems.Count>0?e.RemovedItems[0]:null;}
                        finally{loadingProjects=false;}
                        return;
                    }
                    try{OpenSelected();}catch(Exception ex){status.Text=ex.Message;}
                };
                rootChoice.SelectionChanged+=(_,e)=>{
                    if(overlay.Busy||changingRoot)return;
                    if(!CanNavigate())
                    {
                        changingRoot=true;
                        try{rootChoice.SelectedItem=e.RemovedItems.Count>0?e.RemovedItems[0]:null;}
                        finally{changingRoot=false;}
                        return;
                    }
                    try{ChangeRoot();}catch(Exception ex){workspace=null;ClearProject();status.Text=ex.Message;}
                };
                members.PreviewMouseLeftButtonDown+=(_,e)=>{
                    if(overlay.Busy||presentingMembers||e.OriginalSource is not DependencyObject origin)return;
                    // Clicking the already-current member jumps to its beginning.
                    if(ItemsControl.ContainerFromElement(members,origin) is ListBoxItem item&&item.IsSelected)
                        preview.Select(members.SelectedIndex);
                };
                members.SelectionChanged+=(_,_)=>{
                    Disarm();
                    if(!reordering&&!presentingMembers&&!overlay.Busy)preview.Select(members.SelectedIndex);
                    updateActions();
                };
                removedMembers.SelectionChanged+=(_,_)=>updateActions();

                var create=Btn(OrganizeText.Get("projects.create"),async()=>await Perform(async ct=>{
                    if(workspace==null)return;
                    project=workspace.Create(name.Text);search.Clear();LoadList(project.Folder);name.Text=project.Name;Present();status.Text=OrganizeText.Get("projects.status.created");
                    // The project is already saved; AddClips reports what was added or kept.
                    if(placeSelection)await AddClips(ids,ct);
                }),"plus","PrimaryButton",32,"CreateProject");Append(actions,create);
                var rename=Btn(OrganizeText.Get("projects.rename"),async()=>await Perform(ct=>{
                    if(project==null||workspace==null)return Task.CompletedTask;
                    try
                    {
                        project=workspace.Rename(project,name.Text);LoadList(project.Folder);name.Text=project.Name;Present();status.Text=OrganizeText.Get("projects.status.renamed");
                    }
                    catch
                    {
                        // A directory rename can succeed before the new path can
                        // be reopened. Never leave the old project actionable.
                        ClearProject();
                        try{LoadList();}catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Project list refresh failed",ex);}
                        throw;
                    }
                    return Task.CompletedTask;
                }),null,"StandardButton",32,"RenameProject");Append(actions,rename,6);
                var reload=Btn(OrganizeText.Get("projects.reload"),async()=>{if(!CanNavigate())return;await Perform(ct=>{OpenSelected();if(project==null)status.Text=OrganizeText.Get("projects.status.select");return Task.CompletedTask;});},"refresh","GhostButton",32,"OpenProject");
                reload.ToolTip=OrganizeText.Get("projects.reload.tip");
                var newProject=Btn(OrganizeText.Get("projects.new"),()=>{
                    if(overlay.Busy||!CanNavigate())return;
                    loadingProjects=true;try{projects.SelectedItem=null;}finally{loadingProjects=false;}
                    ClearProject();updateDismiss();status.Text="";name.Focus();
                },"plus","GhostButton",32,"NewProjectDraft");
                Append(navigation,newProject);Append(navigation,reload,6);

                async Task<int> AddClips(string[] chosen,CancellationToken ct)
                {
                    if(project==null||workspace==null||chosen.Length==0)throw new ArgumentException(OrganizeText.Get("projects.add.needproject"));
                    var sources=new List<MediaSource>();
                    foreach(var id in chosen)sources.Add((await session.Library.ResolveEditAsync(id,ct)).Source);
                    try
                    {
                        int added=await workspace.AddAsync(project,sources,ct);
                        LoadList(project.Folder);Present();
                        if(ReferenceEquals(chosen,ids))placeSelection=false;
                        status.Text=added==0?OrganizeText.Get("projects.status.addednone"):OrganizeText.Plural("projects.status.added",added);
                        return added;
                    }
                    catch
                    {
                        // Add commits each completed member; show the actual persisted order.
                        // A failed strict reload must not expose the previous in-memory order.
                        try{project=workspace.Open(project.Folder);LoadList(project.Folder);Present();}
                        catch(Exception reopen)
                        {
                            ClearProject();
                            throw new IOException(OrganizeText.Format("projects.add.incomplete",reopen.Message),reopen);
                        }
                        throw;
                    }
                }
                var addPreselected=Btn(OrganizeText.Plural("projects.add.selected",ids.Length),async()=>await Perform(async ct=>{
                    await AddClips(ids,ct);
                }),"plus","PrimaryButton",32,"AddProjectClips");
                Reveal(addPreselected,ids.Length>0);Append(addActions,addPreselected);
                chooser=new NativeProjectClipChooser(
                    (query,ct)=>session.PageAsync(query.Offset,query.Query,query.Newest,query.Favorite,query.Filter,query.FilterValue,ct),
                    AddClips,Perform);
                addCard.Children.Add(chooser);

                async Task Move(int delta)=>await Perform(ct=>{
                    if(project==null||workspace==null||members.SelectedIndex<0)return Task.CompletedTask;
                    var from=members.SelectedIndex;var to=from+delta;
                    if(to>=0&&to<project.Clips.Count){workspace.Move(project,from,to);Present(to);status.Text=OrganizeText.Get("projects.status.ordersaved");}
                    return Task.CompletedTask;
                });
                Project? dragProject = null;
                string[] originalOrder = [];
                NativeLiveReorder.Attach(members, () =>
                {
                    reordering = true;
                    dragProject = project;
                    originalOrder = project!.Clips.ToArray();
                }, (from, to) =>
                {
                    if (project != dragProject || !project!.Clips.SequenceEqual(originalOrder) || workspace == null) return;
                    _ = Perform(ct =>
                    {
                        ct.ThrowIfCancellationRequested();
                        workspace.Move(project, from, to);
                        Present(to);
                        status.Text = OrganizeText.Get("projects.status.ordersaved");
                        return Task.CompletedTask;
                    });
                }, _ => reordering = false, () => project != null && workspace != null && !overlay.Busy && !Dirty());
                NativeLiveReorder.KeyboardMove(members, async delta => await Move(delta));
                var moveUp=Btn(OrganizeText.Get("projects.moveup"),async()=>await Move(-1),null,"GhostButton",32,"ProjectMoveUp");
                Append(editActions,NativeLiveReorder.IconAction(moveUp,"↑",OrganizeText.Get("projects.moveup")));
                var moveDown=Btn(OrganizeText.Get("projects.movedown"),async()=>await Move(1),null,"GhostButton",32,"ProjectMoveDown");
                Append(editActions,NativeLiveReorder.IconAction(moveDown,"↓",OrganizeText.Get("projects.movedown")),6);
                var removeClip=Btn(OrganizeText.Get("projects.remove"),()=>{
                    if(project==null||members.SelectedIndex<0)return;
                    armed=members.SelectedIndex;
                    confirm.Text.Text=OrganizeText.Format("projects.remove.confirm",Path.GetFileName(project.Clips[armed]));
                    ShowOrganizationConfirmation(confirm.Panel,confirm.Actions.Children[0]);
                },null,"GhostButton",32,"ProjectRemoveClip");
                Append(editActions,NativeLiveReorder.IconAction(removeClip,"✕",OrganizeText.Get("projects.remove"),true),6);
                var orderHint=OrganizationHint(OrganizeText.Get("projects.order.keys"));orderHint.Margin=new Thickness(10,0,0,0);
                Append(editActions,orderHint);
                Append(confirm.Actions,Btn(OrganizeText.Get("projects.remove.keep"),()=>{Disarm();removeClip.Focus();},null,"StandardButton",32,"Keep clip"));
                var confirmRemove=Btn(OrganizeText.Get("projects.remove.yes"),async()=>await Perform(ct=>{
                    if(project==null||workspace==null||armed<0||armed!=members.SelectedIndex)return Task.CompletedTask;
                    workspace.Remove(project,armed);LoadList(project.Folder);Present();status.Text=OrganizeText.Get("projects.status.removed");return Task.CompletedTask;
                }),null,"GhostButton",32,"ProjectConfirmRemove");MarkDestructive(confirmRemove);Append(confirm.Actions,confirmRemove,6);
                OnOrganizationEnter(name,create,rename);OnOrganizationDelete(members,removeClip);
                var restore=Btn(OrganizeText.Get("projects.restore"),async()=>await Perform(ct=>{
                    if(project==null||workspace==null||removedMembers.SelectedItem is not ProjectWorkspace.RemovedMember removed)
                    {status.Text=OrganizeText.Get("projects.status.selectremoved");return Task.CompletedTask;}
                    ct.ThrowIfCancellationRequested();workspace.RestoreRemoved(project,removed.Id);
                    LoadList(project.Folder);Present(Math.Min(removed.Position,project.Clips.Count-1));status.Text=OrganizeText.Get("projects.status.restored");
                    return Task.CompletedTask;
                }),"restore","StandardButton",32,"ProjectRestoreMember");Append(recoveryActions,restore);
                var chooseMusic=Btn(OrganizeText.Get("projects.music.choose"),async()=>await Perform(async ct=>{
                    if(project==null||workspace==null)return;
                    var picker=new Microsoft.Win32.OpenFileDialog{Title=OrganizeText.Get("projects.music.picker"),
                        Filter=OrganizeText.Get("projects.music.filter")+"|*.mp3;*.m4a;*.aac;*.wav;*.flac;*.ogg;*.opus;*.wma",CheckFileExists=true};
                    if(picker.ShowDialog(this)!=true)return;
                    await workspace.SetMusicAsync(project,MediaSource.Capture(picker.FileName),ct);Present();status.Text=OrganizeText.Get("projects.status.musicsaved");
                }),"music","GhostButton",32,"ProjectMusic");Append(musicActions,chooseMusic);
                var clearMusic=Btn(OrganizeText.Get("projects.music.clear"),async()=>await Perform(async ct=>{
                    if(project==null||workspace==null)return;
                    await workspace.SetMusicAsync(project,null,ct);Present();status.Text=OrganizeText.Get("projects.status.musiccleared");
                }),null,"GhostButton",32,"ProjectClearMusic");Append(musicActions,clearMusic,6);

                var export=Btn(OrganizeText.Get("projects.export"),async()=>await Perform(ct=>{
                    if(project==null||workspace==null){status.Text=OrganizeText.Get("projects.status.select");return Task.CompletedTask;}
                    var afterExport=AppSettings.Current.NativeAfterExport;
                    var copyRequest=afterExport==AppSettings.ExportCopy ? ClipSharing.BeginClipboardCopy() : null;
                    var job=session.ExportProject(workspace,project,software.IsChecked==true,ct);
                    if(afterExport!=AppSettings.ExportNothing)_=CompleteExportActionAsync([job],afterExport,copyRequest);
                    status.Text=OrganizeText.Get("projects.status.exportqueued");
                    return Task.CompletedTask;
                }),"export","PrimaryButton",32,"ProjectExport");Append(layout.Actions,export);
                var cancelOperation=Btn(OrganizeText.Get("projects.stop"),()=>{
                    if(operation is not {} current||current.IsCancellationRequested)return;
                    current.Cancel();updateActions();
                    status.Text=OrganizeText.Get("projects.status.stopping");
                },null,"GhostButton",32,"ProjectCancel");Append(layout.Actions,cancelOperation,6);
                updateActions=()=>{
                    bool ready=!overlay.Busy,open=project!=null&&workspace!=null,named=name.Text.Trim().Length>0;
                    int index=members.SelectedIndex,count=members.Items.Count;
                    // An open project keeps its name; a different one renames it or starts another.
                    bool canCreate=ready&&workspace!=null&&named&&(project==null||Dirty());
                    create.IsEnabled=canCreate;
                    SetOrganizationLabel(create,placeSelection?OrganizeText.Plural("projects.create.with",ids.Length):OrganizeText.Get(project==null?"projects.create":"projects.create.another"));
                    Reveal(rename,project!=null);rename.IsEnabled=ready&&open&&named&&Dirty();
                    Reveal(newProject,project!=null);newProject.IsEnabled=ready&&open&&!Dirty();
                    Reveal(reload,projects.SelectedItem!=null);reload.IsEnabled=ready&&projects.SelectedItem!=null;
                    OrganizationCardTitle(nameCard).Text=project?.Name??OrganizeText.Get("projects.new");
                    OrganizationCardHint(nameCard).Text=OrganizeText.Get(project==null?"projects.new.hint":"projects.rename.hint");
                    addPreselected.IsEnabled=ready&&open&&ids.Length>0;
                    moveUp.IsEnabled=ready&&open&&index>0;
                    moveDown.IsEnabled=ready&&open&&index>=0&&index<count-1;
                    removeClip.IsEnabled=ready&&open&&index>=0;
                    chooseMusic.IsEnabled=ready&&open;
                    clearMusic.IsEnabled=ready&&open&&project?.Music!=null;
                    restore.IsEnabled=ready&&open&&removedMembers.SelectedItem!=null;
                    export.IsEnabled=ready&&project?.Clips.Count>0;
                    cancelOperation.IsEnabled=overlay.Busy&&operation is {IsCancellationRequested:false};
                    cancelOperation.Visibility=overlay.Busy?Visibility.Visible:Visibility.Collapsed;
                    foreach(var card in new[]{addCard,orderCard,exportCard})ShowOrganizationCard(card,open&&(card==addCard||count>0));
                    nextStep.Text=project==null?(placeSelection?OrganizeText.Plural("projects.next.place",ids.Length):OrganizeText.Get("projects.next.open"))
                        :project.Clips.Count==0?OrganizeText.Get("projects.next.add")
                        :OrganizeText.Plural("projects.next.export",project.Clips.Count);
                };
                updateDismiss=BindLibraryDialogDismiss(overlay,layout,Dirty,ResetDraft,"ProjectClose",()=>armed>=0);
                try{ChangeRoot();}catch(Exception ex){workspace=null;ClearProject();status.Text=ex.Message;}
                updateActions();updateDismiss();
                overlay.InitialFocus=saved.Length>0?projects:name;return layout.Root;
            },contentOwnsScroll:true);
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Projects unavailable",ex);Notify(OrganizeText.Get("projects.unavailable"));}
        finally
        {
            StateChanged-=PauseHidden;
            if(montagePreview!=null)await montagePreview.SuspendAsync();
            libraryMutation=false;if(!closed)BuildHeader();
        }
    }
}
