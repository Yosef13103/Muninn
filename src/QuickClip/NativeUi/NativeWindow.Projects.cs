using System.Windows;
using System.Windows.Controls;
using QuickClip.Gallery;
using QuickClip.Media;
using QuickClip.Web;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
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
            if(roots.Length==0){Notify("No library root is available.");return;}
            await ShowInWindowOverlayAsync("Montage projects",800,overlay=>{
                var layout=new LibraryDialogLayout("Montage");
                var body=layout.Body;
                layout.Header.Children.Add(T("Montage projects",18,"Fg1",true));
                var intro=T("Reopen your original QuickClip projects. Clips play in the listed order; music is a separate soundtrack. Export publishes a new indexed clip; original recordings stay unchanged.",13,"Fg2");
                intro.TextWrapping=TextWrapping.Wrap;body.Children.Add(intro);
                var saves=T("Project actions save immediately. Create or Rename saves the name; Done closes the saved project.",12,"Fg2");
                saves.TextWrapping=TextWrapping.Wrap;body.Children.Add(saves);
                var rootChoice=new ComboBox{ItemsSource=roots,SelectedIndex=0,Margin=new Thickness(0,8,0,4)};
                Auto(rootChoice,"ProjectRoot","Project library root");body.Children.Add(rootChoice);
                var projects=new ListBox{DisplayMemberPath="Name",MaxHeight=130,MinHeight=72,Margin=new Thickness(0,6,0,6)};
                Auto(projects,"ProjectList","Saved projects");body.Children.Add(projects);
                var name=new TextBox{MaxLength=80,Margin=new Thickness(0,4,0,6)};
                Auto(name,"ProjectName","Project name");body.Children.Add(name);
                var actions=new WrapPanel();body.Children.Add(actions);
                var members=new ListBox{MaxHeight=240,MinHeight=80,Margin=new Thickness(0,8,0,6)};
                Auto(members,"ProjectClipOrder","Project clips in play order");body.Children.Add(members);
                var editActions=new WrapPanel{Margin=new Thickness(0,0,0,8)};body.Children.Add(editActions);
                var music=T("No soundtrack",13,"Fg2");music.TextWrapping=TextWrapping.Wrap;body.Children.Add(music);
                var preview=montagePreview=new NativeMontagePreview();
                body.Children.Add(preview);
                body.Children.Add(T("Retained project members",13,"Fg1",true));
                var removedMembers=new ListBox{MaxHeight=100,MinHeight=40,Margin=new Thickness(0,4,0,6)};
                Auto(removedMembers,"ProjectRemovedMembers","Recoverable removed project members");body.Children.Add(removedMembers);
                var recoveryActions=new WrapPanel();body.Children.Add(recoveryActions);
                var software=new CheckBox{Content="Software H.264 encoding",Margin=new Thickness(0,6,0,6),IsChecked=true};
                Auto(software,"ProjectSoftware","Software encoding");body.Children.Add(software);
                var footer=layout.Actions;
                var status=T("",13,"Fg2");status.TextWrapping=TextWrapping.Wrap;layout.Finish(status);
                var confirm=new StackPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,0,0,8)};body.Children.Insert(body.Children.IndexOf(editActions)+1,confirm);
                var warning=T("",13,"Fg2");warning.TextWrapping=TextWrapping.Wrap;confirm.Children.Add(warning);
                var confirmActions=new WrapPanel();confirm.Children.Add(confirmActions);
                Project? project=null;ProjectWorkspace? workspace=null;
                CancellationTokenSource? operation=null;int armed=-1;
                NativeProjectClipChooser? chooser=null;
                bool presentingMembers=false,loadingProjects=false,changingRoot=false,reordering=false;
                Action updateDismiss=()=>{},updateFooter=()=>{};
                bool Dirty()=>name.Text!=(project?.Name??"");
                bool CanNavigate()
                {
                    if(!Dirty())return true;
                    status.Text="Create, rename or discard the unapplied name before changing projects.";return false;
                }
                void ResetDraft(){name.Text=project?.Name??"";Disarm();updateDismiss();}
                name.TextChanged+=(_,_)=>updateDismiss();
                preview.CurrentChanged+=index=>{
                    if(reordering)return;
                    presentingMembers=true;
                    try{if(index>=0&&index<members.Items.Count)members.SelectedIndex=index;}
                    finally{presentingMembers=false;}
                };
                void Disarm(){armed=-1;confirm.Visibility=Visibility.Collapsed;}
                void Present(int selected=-1)
                {
                    presentingMembers=true;
                    try
                    {
                        members.ItemsSource=project?.Clips.Select((p,i)=>$"{i+1}. {Path.GetFileName(p)}").ToArray()??[];
                        if(selected>=0&&selected<members.Items.Count)members.SelectedIndex=selected;
                    }
                    finally{presentingMembers=false;}
                    music.Text=project?.Music is {} track?"Soundtrack: "+Path.GetFileName(track):"No soundtrack";
                    removedMembers.ItemsSource=project!=null&&workspace!=null?workspace.RemovedMembers(project):[];
                    Disarm();
                    if(!overlay.Busy)preview.Bind(workspace,project);updateFooter();
                }
                void ClearProject()
                {
                    project=null;name.Clear();Present();
                }
                void LoadList(string? folder=null)
                {
                    loadingProjects=true;
                    try
                    {
                        projects.ItemsSource=workspace?.List()??[];
                        projects.SelectedItem=(projects.ItemsSource as ProjectSummary[])?.FirstOrDefault(p=>p.Folder==folder);
                    }
                    finally{loadingProjects=false;}
                }
                void ChangeRoot()
                {
                    if(rootChoice.SelectedItem is not string root)return;
                    ClearProject();workspace=new ProjectWorkspace(root,()=> (LibraryPageService.EligibleRoots(AppSettings.Current)??[])
                        .Contains(root,StringComparer.OrdinalIgnoreCase));
                    LoadList();Present();
                }
                void OpenSelected()
                {
                    if(projects.SelectedItem is not ProjectSummary selected||workspace==null)
                    {ClearProject();status.Text="Select a project.";return;}
                    try
                    {
                        project=workspace.Open(selected.Folder);name.Text=project.Name;Present();
                        status.Text=project.RecoveredMemberOperation?"Interrupted member operation reconciled. Project order and soundtrack verified.":"Project reopened.";
                    }
                    catch
                    {
                        ClearProject();throw;
                    }
                }
                async Task Perform(Func<CancellationToken,Task> work)
                {
                    if(overlay.Busy)return;
                    using var cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    operation=cancel;overlay.Busy=true;actions.IsEnabled=editActions.IsEnabled=recoveryActions.IsEnabled=removedMembers.IsEnabled=projects.IsEnabled=members.IsEnabled=rootChoice.IsEnabled=name.IsEnabled=confirm.IsEnabled=false;
                    if(chooser!=null)chooser.IsEnabled=false;updateDismiss();updateFooter();
                    var priorProject=project;
                    QuickClip.Mpv.MpvMontagePreview.Cursor? cursor=null;
                    try
                    {
                        cursor=await preview.SuspendAsync();
                        await work(cancel.Token);
                    }
                    catch(OperationCanceledException){status.Text="Cancelled. Completed project changes are retained; reopen to verify.";}
                    catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Project operation rejected",ex);status.Text=ex is ExportException or ArgumentException or IOException?ex.Message:"Project operation could not be completed.";}
                    finally
                    {
                        operation=null;overlay.Busy=false;actions.IsEnabled=editActions.IsEnabled=recoveryActions.IsEnabled=removedMembers.IsEnabled=projects.IsEnabled=members.IsEnabled=rootChoice.IsEnabled=name.IsEnabled=confirm.IsEnabled=true;
                        if(chooser!=null)chooser.IsEnabled=true;updateDismiss();updateFooter();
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
                };
                Append(actions,Btn("Create project",async()=>await Perform(ct=>{
                    if(workspace==null)return Task.CompletedTask;
                    project=workspace.Create(name.Text);LoadList(project.Folder);name.Text=project.Name;Present();status.Text="Project saved.";return Task.CompletedTask;
                }),null,"PrimaryButton",32,"CreateProject"));
                Append(actions,Btn("Open / refresh",async()=>{if(!CanNavigate())return;await Perform(ct=>{OpenSelected();if(project==null)status.Text="Select a project.";return Task.CompletedTask;});},null,"GhostButton",32,"OpenProject"),6);
                Append(actions,Btn("Rename",async()=>await Perform(ct=>{
                    if(project==null||workspace==null)return Task.CompletedTask;
                    try
                    {
                        project=workspace.Rename(project,name.Text);LoadList(project.Folder);name.Text=project.Name;Present();status.Text="Renamed.";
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
                }),null,"GhostButton",32,"RenameProject"),6);
                async Task<int> AddClips(string[] chosen,CancellationToken ct)
                {
                    if(project==null||workspace==null||chosen.Length==0)throw new ArgumentException("Open or create a project, then choose library clips.");
                    var sources=new List<MediaSource>();
                    foreach(var id in chosen)sources.Add((await session.Library.ResolveEditAsync(id,ct)).Source);
                    try
                    {
                        int added=await workspace.AddAsync(project,sources,ct);
                        LoadList(project.Folder);Present();status.Text=$"{added} clips added.";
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
                            throw new IOException("Add incomplete; the project could not be reopened safely. Completed media was retained. "+reopen.Message,reopen);
                        }
                        throw;
                    }
                }
                var addPreselected=Btn($"Add {ids.Length} selected clips",async()=>await Perform(async ct=>{
                    await AddClips(ids,ct);
                }),null,"GhostButton",32,"AddProjectClips");
                addPreselected.IsEnabled=ids.Length>0;Append(actions,addPreselected,6);
                chooser=new NativeProjectClipChooser(
                    (query,ct)=>session.PageAsync(query.Offset,query.Query,query.Newest,query.Favorite,query.Filter,query.FilterValue,ct),
                    AddClips,Perform);
                body.Children.Insert(body.Children.IndexOf(members),chooser);
                var orderHeading=T("Clips in play order",13,"Fg1",true);orderHeading.Margin=new Thickness(0,8,0,0);
                body.Children.Insert(body.Children.IndexOf(members),orderHeading);
                async Task Move(int delta)=>await Perform(ct=>{
                    if(project==null||workspace==null||members.SelectedIndex<0)return Task.CompletedTask;
                    var from=members.SelectedIndex;var to=from+delta;
                    if(to>=0&&to<project.Clips.Count){workspace.Move(project,from,to);Present(to);status.Text="Order saved.";}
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
                        status.Text = "Order saved.";
                        return Task.CompletedTask;
                    });
                }, _ => reordering = false, () => project != null && workspace != null && !overlay.Busy && !Dirty());
                NativeLiveReorder.KeyboardMove(members, async delta => await Move(delta));
                Append(editActions, NativeLiveReorder.IconAction(
                    Btn("Move up",async()=>await Move(-1),null,"GhostButton",32,"ProjectMoveUp"), "↑", "Move selected clip up"));
                Append(editActions, NativeLiveReorder.IconAction(
                    Btn("Move down",async()=>await Move(1),null,"GhostButton",32,"ProjectMoveDown"), "↓", "Move selected clip down"), 6);
                Append(editActions, NativeLiveReorder.IconAction(Btn("Remove clip…",()=>{
                    if(project==null||members.SelectedIndex<0)return;
                    armed=members.SelectedIndex;warning.Text="Remove this member from the project order? Its file is retained in the project folder, and the original library clip is unchanged.";
                    confirm.Visibility=Visibility.Visible;
                },null,"GhostButton",32,"ProjectRemoveClip"), "✕", "Remove selected project clip…", true), 6);
                Append(confirmActions,Btn("Keep clip",Disarm));
                Append(confirmActions,Btn("Confirm removal",async()=>await Perform(ct=>{
                    if(project==null||workspace==null||armed<0||armed!=members.SelectedIndex)return Task.CompletedTask;
                    workspace.Remove(project,armed);LoadList(project.Folder);Present();status.Text="Member removed; media retained.";return Task.CompletedTask;
                }),null,"PrimaryButton",32,"ProjectConfirmRemove"),6);
                Append(recoveryActions,Btn("Restore selected member",async()=>await Perform(ct=>{
                    if(project==null||workspace==null||removedMembers.SelectedItem is not ProjectWorkspace.RemovedMember removed)
                    {status.Text="Select a retained member to restore.";return Task.CompletedTask;}
                    ct.ThrowIfCancellationRequested();workspace.RestoreRemoved(project,removed.Id);
                    LoadList(project.Folder);Present(Math.Min(removed.Position,project.Clips.Count-1));status.Text="Project member restored.";
                    return Task.CompletedTask;
                }),null,"GhostButton",32,"ProjectRestoreMember"));
                Append(editActions,Btn("Choose music…",async()=>await Perform(async ct=>{
                    if(project==null||workspace==null)return;
                    var picker=new Microsoft.Win32.OpenFileDialog{Title="Choose project soundtrack",Filter="Audio files|*.mp3;*.m4a;*.aac;*.wav;*.flac;*.ogg;*.opus;*.wma",CheckFileExists=true};
                    if(picker.ShowDialog(this)!=true)return;
                    await workspace.SetMusicAsync(project,MediaSource.Capture(picker.FileName),ct);Present();status.Text="Soundtrack saved.";
                }),null,"GhostButton",32,"ProjectMusic"),6);
                Append(editActions,Btn("Clear music",async()=>await Perform(async ct=>{
                    if(project==null||workspace==null)return;
                    await workspace.SetMusicAsync(project,null,ct);Present();status.Text="Soundtrack cleared; previous file retained.";
                }),null,"GhostButton",32,"ProjectClearMusic"),6);
                var export=Btn("Export MP4",async()=>await Perform(ct=>{
                    if(project==null||workspace==null){status.Text="Open a project first.";return Task.CompletedTask;}
                    var afterExport=AppSettings.Current.NativeAfterExport;
                    var job=session.ExportProject(workspace,project,software.IsChecked==true,ct);
                    if(afterExport!=AppSettings.ExportNothing)_=CompleteExportActionAsync([job],afterExport);
                    status.Text="Project export queued. Follow progress and cancel in Jobs.";
                    return Task.CompletedTask;
                }),null,"PrimaryButton",32,"ProjectExport");Append(footer,export);
                var cancelOperation=Btn("Cancel operation",()=>{
                    if(operation is not {} current||current.IsCancellationRequested)return;
                    current.Cancel();updateFooter();
                    status.Text="Cancellation requested. Completed project changes are retained.";
                },null,"GhostButton",32,"ProjectCancel");Append(footer,cancelOperation,6);
                updateFooter=()=>{
                    export.IsEnabled=!overlay.Busy&&project?.Clips.Count>0;
                    cancelOperation.IsEnabled=overlay.Busy&&operation is {IsCancellationRequested:false};
                };
                updateDismiss=BindLibraryDialogDismiss(overlay,layout,Dirty,ResetDraft,"ProjectClose",()=>armed>=0);
                overlay.InitialFocus=projects;
                try{ChangeRoot();}catch(Exception ex){workspace=null;ClearProject();status.Text=ex.Message;}
                updateFooter();updateDismiss();return layout.Root;
            },contentOwnsScroll:true);
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Projects unavailable",ex);Notify("Projects unavailable. Check the library root.");}
        finally
        {
            StateChanged-=PauseHidden;
            if(montagePreview!=null)await montagePreview.SuspendAsync();
            libraryMutation=false;if(!closed)BuildHeader();
        }
    }
}
