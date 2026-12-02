using System.Windows;
using System.Windows.Controls;
using QuickClip.Library;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private async Task ManageReferenceCollectionsAsync(string? singleId=null)
    {
        if(closed||transition||libraryMutation||session.MutationActive||!libraryReady||!IsGallery)return;
        libraryMutation=true;bool changed=false;
        try
        {
            var selected=singleId!=null?new[]{singleId}:selection.ToArray();
            var definitions=await session.ReferenceCollectionsAsync(lifetime.Token);
            await ShowInWindowOverlayAsync("Cross-game collections",620,overlay=>{
                var layout=new LibraryDialogLayout("ReferenceCollections");
                var body=layout.Body;
                layout.Header.Children.Add(T("Cross-game collections",18,"Fg1",true));
                var description=T("Reference existing clips from any game. Game folders, tags, edits and media stay unchanged.",13,"Fg2");
                description.TextWrapping=TextWrapping.Wrap;body.Children.Add(description);
                var hint=T("Each action saves immediately. A name you have typed is not saved until Create or Rename.",12,"Fg2");
                hint.TextWrapping=TextWrapping.Wrap;body.Children.Add(hint);
                var list=new ListBox{MaxHeight=240,MinHeight=100,DisplayMemberPath="Name",Margin=new Thickness(0,12,0,8),ItemsSource=definitions};
                Auto(list,"ReferenceCollectionList","Cross-game collections");body.Children.Add(list);
                var name=new TextBox{MaxLength=64,Margin=new Thickness(0,6,0,6)};Auto(name,"ReferenceCollectionName","Collection name");body.Children.Add(name);
                var feedback=T("",12,"Fg2");feedback.TextWrapping=TextWrapping.Wrap;layout.Finish(feedback);
                var actions=new WrapPanel();body.Children.Add(actions);
                var deleteConfirm=new StackPanel{Visibility=Visibility.Collapsed};body.Children.Add(deleteConfirm);
                var warning=T("Remove this collection and its references? No media will be deleted.",13,"Fg2");warning.TextWrapping=TextWrapping.Wrap;deleteConfirm.Children.Add(warning);
                var deleteActions=new WrapPanel();deleteConfirm.Children.Add(deleteActions);
                LibraryReferenceCollection? Current()=>list.SelectedItem as LibraryReferenceCollection;
                LibraryReferenceCollection? armed=null;
                void Disarm(){armed=null;deleteConfirm.Visibility=Visibility.Collapsed;}
                string loadedName="";bool reloading=false;
                Action updateDismiss=()=>{};
                bool Dirty()=>name.Text!=loadedName;
                void ResetDraft(){name.Text=loadedName;Disarm();updateDismiss();}
                void LoadDraft(){loadedName=Current()?.Name??"";ResetDraft();}
                list.SelectionChanged+=(_,e)=>{
                    if(reloading)return;
                    if(Dirty())
                    {
                        reloading=true;
                        try{list.SelectedItem=e.RemovedItems.Count>0?e.RemovedItems[0]:null;}
                        finally{reloading=false;}
                        feedback.Text="Create or rename, or discard the unapplied name before changing selection.";
                        return;
                    }
                    LoadDraft();
                };
                name.TextChanged+=(_,_)=>updateDismiss();
                async Task Reload(Guid? id=null)
                {
                    var all=await session.ReferenceCollectionsAsync(lifetime.Token);
                    reloading=true;
                    try{list.ItemsSource=all;list.SelectedItem=all.FirstOrDefault(c=>c.Id==id);LoadDraft();}
                    finally{reloading=false;}
                }
                async Task Perform(Func<Task> operation)
                {
                    if(overlay.Busy)return;
                    overlay.Busy=true;actions.IsEnabled=list.IsEnabled=name.IsEnabled=deleteConfirm.IsEnabled=false;updateDismiss();
                    try{await operation();}
                    catch(OperationCanceledException){}
                    catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Reference collection operation rejected",ex);feedback.Text=ex is LibraryConflictException or ArgumentException?ex.Message:"Operation unavailable. Refresh and try again.";}
                    finally{overlay.Busy=false;actions.IsEnabled=list.IsEnabled=name.IsEnabled=deleteConfirm.IsEnabled=true;updateDismiss();}
                }
                Append(actions,Btn("Create",async()=>await Perform(async()=>{
                    var item=await session.CreateReferenceCollectionAsync(name.Text,lifetime.Token);changed=true;await Reload(item.Id);feedback.Text="Collection created.";
                }),null,"PrimaryButton",32,"CreateReferenceCollection"));
                Append(actions,Btn("Rename",async()=>await Perform(async()=>{
                    if(Current() is not {} current)return;
                    await session.EditReferenceCollectionAsync(current,name.Text,lifetime.Token);changed=true;await Reload(current.Id);feedback.Text="Renamed.";
                }),null,"GhostButton",32,"RenameReferenceCollection"),6);
                Append(actions,Btn("Remove collection",()=>{if(Dirty()){feedback.Text="Rename or discard the unapplied name first.";return;}if(Current() is {} current){armed=current;deleteConfirm.Visibility=Visibility.Visible;}},null,"GhostButton",32,"DeleteReferenceCollection"),6);
                Append(deleteActions,Btn("Keep collection",Disarm));
                Append(deleteActions,Btn("Confirm removal",async()=>await Perform(async()=>{
                    if(armed is not {} expected||Current()!=expected||Dirty())return;
                    Disarm();await session.EditReferenceCollectionAsync(expected,null,lifetime.Token);changed=true;await Reload();feedback.Text="References removed; media retained.";
                }),null,"PrimaryButton",32,"ConfirmReferenceRemoval"),8);
                async Task Assign(bool add)
                {
                    if(Current() is not {} current||selected.Length==0){feedback.Text="Choose a collection and selected clips.";return;}
                    await Perform(async()=>{
                        int count=await session.AssignReferenceCollectionAsync(selected,current,add,lifetime.Token);changed=true;
                        feedback.Text=$"{count} selected clip reference(s) processed. Game folders unchanged.";
                    });
                }
                if(selected.Length is >0 and <=256)
                {
                    Append(actions,Btn($"Add {selected.Length}",async()=>await Assign(true),null,"GhostButton",32,"AddReferenceMembership"),6);
                    Append(actions,Btn("Remove selected references",async()=>await Assign(false),null,"GhostButton",32,"RemoveReferenceMembership"),6);
                }
                updateDismiss=BindLibraryDialogDismiss(overlay,layout,Dirty,ResetDraft,"CloseReferenceCollections",()=>armed!=null);
                overlay.InitialFocus=name;return layout.Root;
            },contentOwnsScroll:true);
            if(changed)
            {
                if(filter=="reference"&&!(await session.ReferenceCollectionsAsync(lifetime.Token)).Any(c=>c.Id.ToString("D")==filterValue))
                {filter="all";filterValue="";filterLabel="All clips";offset=0;}
                await RefreshAsync(true,preserveScroll:true);
            }
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Reference collection management unavailable",ex);Notify("Reference collections unavailable.");}
        finally{libraryMutation=false;if(!closed)BuildHeader();}
    }
}
