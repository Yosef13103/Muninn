using System.Windows;
using System.Windows.Controls;
using Muninn.Library;

namespace Muninn.NativeUi;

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
            string title=InterfaceText.Get("collections.title");
            await ShowInWindowOverlayAsync(title,820,overlay=>{
                var layout=new LibraryDialogLayout("ReferenceCollections");
                var body=layout.Body;
                OrganizationHeading(layout,"layers",title,InterfaceText.Get("collections.intro"));
                var split=new Grid();split.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
                split.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.35,GridUnitType.Star)});
                split.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});split.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
                var left=new StackPanel();var right=new StackPanel{Margin=new Thickness(12,0,0,0)};
                Grid.SetColumn(right,1);split.Children.Add(left);split.Children.Add(right);body.Children.Add(split);
                split.SizeChanged+=(_,_)=>{
                    bool narrow=split.ActualWidth<570;Grid.SetColumn(right,narrow?0:1);Grid.SetRow(right,narrow?1:0);
                    split.ColumnDefinitions[1].Width=narrow?new GridLength(0):new GridLength(1.35,GridUnitType.Star);
                    right.Margin=narrow?new Thickness(0):new Thickness(12,0,0,0);
                };
                var library=FolderSection(left,InterfaceText.Get("collections.list"),InterfaceText.Get("collections.example"),"ReferenceCollectionListCard");
                var name=new TextBox{MaxLength=64,MinHeight=34,Margin=new Thickness(0,0,0,6)};
                var list=new ListBox{MaxHeight=280,MinHeight=100,DisplayMemberPath="Name",Margin=new Thickness(0,0,0,8),ItemsSource=definitions,
                    Background=System.Windows.Media.Brushes.Transparent,BorderThickness=new Thickness(0)};
                if(TryFindResource("MuninnGameRow") is Style rowStyle)list.ItemContainerStyle=rowStyle;
                var search=OrganizationSearch(library,"ReferenceCollectionSearch",InterfaceText.Get("collections.search"),list);
                var start=Btn(InterfaceText.Get("collections.new"),BeginNew,null,"StandardButton",32,"NewReferenceCollection");
                start.Margin=new Thickness(0,0,0,8);library.Children.Add(start);
                Auto(list,"ReferenceCollectionList",title);library.Children.Add(list);
                var none=T(InterfaceText.Get("collections.empty"),13,"Fg2");none.TextWrapping=TextWrapping.Wrap;
                Auto(none,"ReferenceCollectionEmpty",none.Text);library.Children.Add(none);
                // The example explains the idea to someone without a collection; it gives way to the list afterwards.
                void Filter()
                {
                    ShowOrganizationSearch(search,definitions.Length);
                    string query=search.Text.Trim();
                    list.Items.Filter=query.Length==0?null:item=>item is LibraryReferenceCollection c&&OrganizationMatches(query,c.Name);
                    if(Current() is {} current&&!list.Items.Contains(current))list.SelectedItem=null;
                    Reveal(none,list.Items.IsEmpty);Reveal(list,!list.Items.IsEmpty);
                    none.Text=InterfaceText.Get(definitions.Length==0?"collections.empty":"collections.nomatch");
                    System.Windows.Automation.AutomationProperties.SetName(none,none.Text);
                }
                var details=FolderSection(right,InterfaceText.Get("collections.new"),InterfaceText.Get("collections.details"),"ReferenceCollectionDetailsCard");
                void BeginNew(){search.Clear();list.SelectedItem=null;name.Focus();name.BringIntoView();}
                string field=InterfaceText.Get("collections.name");
                Auto(name,"ReferenceCollectionName",field);FolderField(details,field,name);
                var feedback=OrganizationStatus("ReferenceCollectionFeedback");layout.Finish(feedback);
                var actions=new WrapPanel();details.Children.Add(actions);
                var (deleteConfirm,warning,deleteActions)=OrganizationConfirmation(details);
                LibraryReferenceCollection? Current()=>list.SelectedItem as LibraryReferenceCollection;
                LibraryReferenceCollection? armed=null;
                void Disarm(){armed=null;deleteConfirm.Visibility=Visibility.Collapsed;}
                string loadedName="";bool reloading=false;
                Action updateDismiss=()=>{};
                bool Dirty()=>name.Text!=loadedName;
                void ResetDraft(){name.Text=loadedName;Disarm();updateDismiss();}
                void LoadDraft(){loadedName=Current()?.Name??"";feedback.Text="";ResetDraft();}
                search.TextChanged+=(_,_)=>{if(!reloading)Filter();};
                list.SelectionChanged+=(_,e)=>{
                    if(reloading)return;
                    if(Dirty())
                    {
                        reloading=true;
                        try{list.SelectedItem=e.RemovedItems.Count>0?e.RemovedItems[0]:null;}
                        finally{reloading=false;}
                        feedback.Text=InterfaceText.Get("collections.unsaved");
                        return;
                    }
                    LoadDraft();
                };
                name.TextChanged+=(_,_)=>{Disarm();updateDismiss();};
                async Task Reload(Guid? id=null)
                {
                    definitions=await session.ReferenceCollectionsAsync(lifetime.Token);
                    reloading=true;
                    try
                    {
                        search.Clear();list.ItemsSource=definitions;Filter();
                        list.SelectedItem=definitions.FirstOrDefault(c=>c.Id==id);
                        if(list.SelectedItem!=null)list.ScrollIntoView(list.SelectedItem);
                        LoadDraft();
                    }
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
                bool hasSelection=selected.Length is >0 and <=MaxOrganizationClips;
                async Task Create(bool withClips)
                {
                    if(Current()!=null||string.IsNullOrWhiteSpace(name.Text)||withClips&&!hasSelection)return;
                    await Perform(async()=>{
                        var item=await session.CreateReferenceCollectionAsync(name.Text,lifetime.Token,withClips?selected:null);
                        changed=true;await Reload(item.Id);
                        feedback.Text=withClips?InterfaceText.Format("collections.created.clips",selected.Length):InterfaceText.Get("collections.created");
                    });
                }
                var createSelected=Btn(InterfaceText.Get("collections.create.selected"),async()=>await Create(true),null,"PrimaryButton",34,"CreateReferenceWithSelection");
                var create=Btn(InterfaceText.Get(hasSelection?"collections.create.empty":"collections.create"),async()=>await Create(false),null,hasSelection?"StandardButton":"PrimaryButton",34,"CreateReferenceCollection");
                Append(actions,createSelected);Append(actions,create,hasSelection?6:0);
                var rename=Btn(InterfaceText.Get("collections.rename"),async()=>await Perform(async()=>{
                    if(Current() is not {} current)return;
                    await session.EditReferenceCollectionAsync(current,name.Text,lifetime.Token);changed=true;await Reload(current.Id);feedback.Text=InterfaceText.Get("collections.renamed");
                }),null,"PrimaryButton",32,"RenameReferenceCollection");
                var keep=Btn(InterfaceText.Get("collections.keep"),Disarm,null,"StandardButton",32,"Keep collection");
                var remove=Btn(InterfaceText.Get("collections.remove"),()=>{
                    if(Dirty()){feedback.Text=InterfaceText.Get("collections.unsaved.remove");return;}
                    if(Current() is not {} current)return;
                    armed=current;warning.Text=InterfaceText.Format("collections.remove.confirm",current.Name);
                    ShowOrganizationConfirmation(deleteConfirm,keep);
                },null,"GhostButton",32,"DeleteReferenceCollection");
                Append(actions,rename);Append(actions,remove,6);Append(deleteActions,keep);
                MarkDestructive(remove);
                var confirm=Btn(InterfaceText.Get("collections.confirm"),async()=>await Perform(async()=>{
                    if(armed is not {} expected||Current()!=expected||Dirty())return;
                    Disarm();await session.EditReferenceCollectionAsync(expected,null,lifetime.Token);changed=true;await Reload();feedback.Text=InterfaceText.Get("collections.removed");
                }),null,"StandardButton",32,"ConfirmReferenceRemoval");
                MarkDestructive(confirm);Append(deleteActions,confirm,8);
                async Task Assign(bool add)
                {
                    if(Current() is not {} current||!hasSelection||Dirty())return;
                    await Perform(async()=>{
                        Disarm();
                        int count=await session.AssignReferenceCollectionAsync(selected,current,add,lifetime.Token);
                        changed|=count>0;
                        feedback.Text=count==0?InterfaceText.Get(add?"collections.already":"collections.absent"):InterfaceText.Format("collections.updated",count);
                    });
                }
                WrapPanel? membershipActions=null;
                if(hasSelection)
                {
                    var members=FolderSection(right,InterfaceText.Get("collections.selection"),InterfaceText.Format("collections.selected",selected.Length),"ReferenceCollectionMembershipCard");
                    membershipActions=new WrapPanel();members.Children.Add(membershipActions);
                    Append(membershipActions,Btn(InterfaceText.Get("collections.members.add"),async()=>await Assign(true),null,"PrimaryButton",34,"AddReferenceMembership"));
                    Append(membershipActions,Btn(InterfaceText.Get("collections.members.remove"),async()=>await Assign(false),null,"GhostButton",32,"RemoveReferenceMembership"),6);
                    // The operation guard also rejects any reentrant click while busy.
                }
                var dismiss=BindLibraryDialogDismiss(overlay,layout,Dirty,ResetDraft,"CloseReferenceCollections",()=>armed!=null);
                updateDismiss=()=>{
                    bool editing=Current()!=null,valid=!string.IsNullOrWhiteSpace(name.Text);
                    search.IsEnabled=!Dirty()&&!overlay.Busy;
                    Reveal(start,editing);start.IsEnabled=search.IsEnabled;
                    OrganizationCardTitle(details).Text=InterfaceText.Get(editing?"collections.edit":"collections.new");
                    createSelected.Visibility=hasSelection&&!editing?Visibility.Visible:Visibility.Collapsed;
                    create.Visibility=editing?Visibility.Collapsed:Visibility.Visible;
                    createSelected.IsEnabled=create.IsEnabled=valid&&!editing;
                    remove.Visibility=rename.Visibility=editing?Visibility.Visible:Visibility.Collapsed;
                    rename.IsEnabled=valid&&Dirty();remove.IsEnabled=!Dirty();
                    if(membershipActions!=null)
                    {
                        membershipActions.Visibility=editing?Visibility.Visible:Visibility.Collapsed;
                        membershipActions.IsEnabled=!Dirty()&&!overlay.Busy;
                    }
                    dismiss();
                };
                Filter();updateDismiss();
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
