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
            await ShowInWindowOverlayAsync("Cross-game collections",820,overlay=>{
                var layout=new LibraryDialogLayout("ReferenceCollections");
                var body=layout.Body;
                var heading=H();Append(heading,Glyph("layers",23,"AccentFg"));Append(heading,T("Cross-game collections",20,"Fg1",true),10);
                layout.Header.Children.Add(heading);
                var description=T(InterfaceText.Get("collections.intro"),13,"Fg2");
                description.TextWrapping=TextWrapping.Wrap;description.Margin=new Thickness(0,5,0,0);layout.Header.Children.Add(description);
                var example=FolderSection(body,"One collection, many games",InterfaceText.Get("collections.example"),"ReferenceCollectionExample");
                var examples=new WrapPanel();example.Children.Add(examples);
                foreach(var game in new[]{"Terraria","Marvel Rivals","Discord"})
                {
                    var tile=Surface("Sunken",6);tile.Margin=new Thickness(0,0,6,6);tile.Padding=new Thickness(8,5,8,5);
                    tile.Child=T(game,12,"Fg1");examples.Children.Add(tile);
                }
                var playlist=T("→  Funniest moments",14,"AccentFg",true);playlist.Margin=new Thickness(0,4,0,0);example.Children.Add(playlist);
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
                var library=FolderSection(left,"Collections","Choose a collection to manage.","ReferenceCollectionListCard");
                var list=new ListBox{MaxHeight=280,MinHeight=100,DisplayMemberPath="Name",Margin=new Thickness(0,0,0,8),ItemsSource=definitions,
                    Background=System.Windows.Media.Brushes.Transparent,BorderThickness=new Thickness(0)};
                if(TryFindResource("MuninnGameRow") is Style rowStyle)list.ItemContainerStyle=rowStyle;
                Auto(list,"ReferenceCollectionList","Cross-game collections");library.Children.Add(list);
                var none=T(InterfaceText.Get("collections.empty"),13,"Fg2");none.TextWrapping=TextWrapping.Wrap;
                Auto(none,"ReferenceCollectionEmpty",none.Text);library.Children.Add(none);
                // The example explains the idea to someone without a collection; it gives way to the list afterwards.
                void ShowEmpty(bool empty)
                {
                    none.Visibility=empty?Visibility.Visible:Visibility.Collapsed;list.Visibility=empty?Visibility.Collapsed:Visibility.Visible;
                    if(example.Parent is UIElement card)card.Visibility=none.Visibility;
                }
                ShowEmpty(definitions.Length==0);
                var details=FolderSection(right,"Collection details",InterfaceText.Get("collections.details"),"ReferenceCollectionDetailsCard");
                var name=new TextBox{MaxLength=64,MinHeight=34,Margin=new Thickness(0,0,0,6)};
                Auto(name,"ReferenceCollectionName","Collection name");FolderField(details,"Collection name",name);
                var feedback=T("",12,"Fg2");feedback.TextWrapping=TextWrapping.Wrap;layout.Finish(feedback);
                var actions=new WrapPanel();details.Children.Add(actions);
                var deleteConfirm=new StackPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,10,0,0)};details.Children.Add(deleteConfirm);
                var warning=T(InterfaceText.Get("collections.remove.confirm"),13,"Fg2");warning.TextWrapping=TextWrapping.Wrap;deleteConfirm.Children.Add(warning);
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
                        feedback.Text=InterfaceText.Get("collections.unsaved");
                        return;
                    }
                    LoadDraft();
                };
                name.TextChanged+=(_,_)=>updateDismiss();
                async Task Reload(Guid? id=null)
                {
                    var all=await session.ReferenceCollectionsAsync(lifetime.Token);
                    reloading=true;
                    try{ShowEmpty(!all.Any());list.ItemsSource=all;list.SelectedItem=all.FirstOrDefault(c=>c.Id==id);LoadDraft();}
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
                Append(actions,Btn("Remove collection",()=>{if(Dirty()){feedback.Text=InterfaceText.Get("collections.unsaved.remove");return;}if(Current() is {} current){armed=current;deleteConfirm.Visibility=Visibility.Visible;}},null,"GhostButton",32,"DeleteReferenceCollection"),6);
                Append(deleteActions,Btn("Keep collection",Disarm));
                Append(deleteActions,Btn("Confirm removal",async()=>await Perform(async()=>{
                    if(armed is not {} expected||Current()!=expected||Dirty())return;
                    Disarm();await session.EditReferenceCollectionAsync(expected,null,lifetime.Token);changed=true;await Reload();feedback.Text=InterfaceText.Get("collections.removed");
                }),null,"PrimaryButton",32,"ConfirmReferenceRemoval"),8);
                async Task Assign(bool add)
                {
                    if(Current() is not {} current||selected.Length==0){feedback.Text="Choose a collection and selected clips.";return;}
                    await Perform(async()=>{
                        int count=await session.AssignReferenceCollectionAsync(selected,current,add,lifetime.Token);changed=true;
                        feedback.Text=InterfaceText.Format("collections.updated",count);
                    });
                }
                if(selected.Length is >0 and <=256)
                {
                    var members=FolderSection(right,"Selected clips",InterfaceText.Format("collections.selected",selected.Length),"ReferenceCollectionMembershipCard");
                    var membershipActions=new WrapPanel();members.Children.Add(membershipActions);
                    Append(membershipActions,Btn($"Add {selected.Length} clips",async()=>await Assign(true),null,"PrimaryButton",34,"AddReferenceMembership"));
                    Append(membershipActions,Btn(InterfaceText.Get("collections.members.remove"),async()=>await Assign(false),null,"GhostButton",32,"RemoveReferenceMembership"),6);
                    // The operation guard also rejects any reentrant click while busy.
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
