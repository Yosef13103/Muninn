using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.NativeUi;
using Muninn.Web;

namespace Muninn.Tests;

// End-to-end behavior of the redesigned folder, tag, tag filter and montage
// dialogs over a real index: real counts, current memberships, and one-step commands.
[Collection("Exclusive routing settings file")]
public sealed class OrganizationWorkflowTests
{
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;

    private static IEnumerable<T> Children<T>(DependencyObject node) where T:DependencyObject
    {
        if(node is T found)yield return found;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            foreach(var child in Children<T>(VisualTreeHelper.GetChild(node,i)))yield return child;
    }
    private static void SetField(NativeWindow window,string name,object value)=>
        typeof(NativeWindow).GetField(name,Private)!.SetValue(window,value);

    private sealed class Fixture(NativeWindow window,DirectoryInfo scratch)
    {
        internal NativeWindow Window=>window;
        internal string Clips=>scratch.FullName;
        internal string Suffix{get;}=Guid.NewGuid().ToString("N")[..8];
        internal NativeLibrarySession Session{get;}=(NativeLibrarySession)typeof(NativeWindow).GetField("session",Private)!.GetValue(window)!;
        private readonly FrameworkElement root=(FrameworkElement)window.Content;

        internal void Arrange(double width=1100,double height=850)
        {
            root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
        }
        internal T Find<T>(string id) where T:FrameworkElement=>Children<T>(root).Single(x=>AutomationProperties.GetAutomationId(x)==id);
        internal string Text(string id)=>Find<TextBlock>(id).Text;
        internal bool Shown(string id)
        {
            for(DependencyObject? node=Find<FrameworkElement>(id);node!=null;node=VisualTreeHelper.GetParent(node))
                if(node is UIElement{Visibility:not Visibility.Visible})return false;
            return true;
        }
        internal void Click(string id)
        {
            var button=Find<Button>(id);Assert.True(button.IsEnabled,id);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        internal async Task Wait(Func<bool> ready,string what)
        {
            var until=DateTime.UtcNow.AddSeconds(8);
            while(!ready()&&DateTime.UtcNow<until)await Task.Delay(15);
            Assert.True(ready(),what);
        }
        internal async Task<Task> Open(string method,string? clip,string ready)
        {
            var target=typeof(NativeWindow).GetMethod(method,Private)!;
            var pending=(Task)target.Invoke(window,target.GetParameters().Length==0?null:new object?[]{clip})!;
            await Wait(()=>{Arrange();return Children<FrameworkElement>(root).Any(x=>AutomationProperties.GetAutomationId(x)==ready);},ready);
            return pending;
        }
        internal async Task Close(Task pending,string id){Click(id);await pending.WaitAsync(TimeSpan.FromSeconds(8));}

        // One indexed clip, also published as the loaded Gallery page.
        internal async Task<ClipDto> Clip(string game)
        {
            string path=Path.Combine(scratch.FullName,"clip.mkv");
            await MediaFixture.WriteRemuxMkvAsync(path);
            ClipDetailsStore.Write(path,new(DateTimeOffset.UnixEpoch,"Fixture","Workflow"){GameId=game});
            return await Reload();
        }
        internal async Task<ClipDto> Reload()
        {
            var items=(await Session.PageAsync(0,"",true,false,"all","",default)).Items;
            SetField(window,"clips",items);return Assert.Single(items);
        }
    }

    private static object? Definition(object row)=>row.GetType().GetProperty("Definition")!.GetValue(row);
    private static string Read(object row,string property)=>(string)row.GetType().GetProperty(property)!.GetValue(row)!;
    private static object Row(ListBox list,string label)=>list.Items.Cast<object>().Single(row=>Read(row,"Label")==label);

    private static Task WithLibrary(Func<Fixture,Task> body)=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("org-workflow-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        NativeWindow? window=null;
        try
        {
            settings.ClipsFolder=scratch.FullName;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            window=new NativeWindow();SetField(window,"libraryReady",true);
            await body(new Fixture(window,scratch));
        }
        finally
        {
            if(window!=null)
            {
                if(typeof(NativeWindow).GetField("activeOverlay",Private)!.GetValue(window) is NativeOverlaySession overlay)
                {overlay.AllowDismiss=null;overlay.CancelLifetime();}
                typeof(NativeWindow).GetMethod("DisposeWindow",Private)!.Invoke(window,null);
            }
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    });

    [Fact]
    public Task Folder_search_keeps_the_edited_folder_and_blocks_duplicate_names()=>WithLibrary(async f=>{
        string game="steam:987654401";
        foreach(var i in Enumerable.Range(1,6))await f.Session.CreateCollectionAsync($"Route {i} {f.Suffix}",default,game);
        SetField(f.Window,"filter","game-id");SetField(f.Window,"filterValue",game);
        var pending=await f.Open("ManageCollectionsAsync",null,"CollectionList");
        var list=f.Find<ListBox>("CollectionList");var name=f.Find<TextBox>("CollectionName");var search=f.Find<TextBox>("FolderSearch");
        Assert.True(f.Shown("FolderSearch"));Assert.True(f.Shown("CreateScopedFolder"));Assert.False(f.Shown("CreateCollection"));

        name.Text=$"  route 1 {f.Suffix} ";
        Assert.Equal(OrganizeText.Get("folders.name.taken"),f.Text("CollectionNameHint"));
        Assert.False(f.Find<Button>("CreateScopedFolder").IsEnabled);
        f.Click("CloseCollectionsDiscardDraft");Assert.Equal("",name.Text);

        list.SelectedItem=Row(list,$"Route 1 {f.Suffix}");
        name.Text="Draft "+f.Suffix;search.Text="Route 3";
        // The draft and its target survive; only the other rows are filtered.
        Assert.Equal("Draft "+f.Suffix,name.Text);
        Assert.Equal($"Route 1 {f.Suffix}",Read(list.SelectedItem,"Label"));
        Assert.Equal(new[]{$"Route 1 {f.Suffix}",$"Route 3 {f.Suffix}"},list.Items.Cast<object>().Select(row=>Read(row,"Label")));
        f.Click("CloseCollectionsDiscardDraft");f.Click("NewFolderDraft");
        search.Text="nothing-like-this";
        Assert.Empty(list.Items);Assert.Equal(OrganizeText.Get("folders.list.nomatch"),f.Text("FolderListEmpty"));
        await f.Close(pending,"CloseCollections");
    });

    [Fact]
    public Task Moving_a_clip_reports_where_it_is_and_updates_the_real_count()=>WithLibrary(async f=>{
        string game="steam:987654402",label="AA "+f.Suffix;var clip=await f.Clip(game);
        var folder=await f.Session.CreateCollectionAsync(label,default,game);
        var pending=await f.Open("ManageCollectionsAsync",clip.Id,"CollectionList");
        var list=f.Find<ListBox>("CollectionList");var assign=f.Find<Button>("AssignCollection");
        // Already in the game root: nothing to do until a folder is chosen.
        Assert.True(f.Shown("GameFolderMembershipCard"));Assert.False(assign.IsEnabled);
        list.SelectedItem=Row(list,label);Assert.True(assign.IsEnabled);
        Assert.Equal(OrganizeText.Plural("folders.assign.to",1,label),AutomationProperties.GetName(assign));
        f.Click("AssignCollection");
        string one=OrganizeText.Plural("organize.clips",1);
        await f.Wait(()=>list.IsEnabled&&Read(Row(list,label),"CountText")==one,"folder count");
        Assert.False(assign.IsEnabled);
        Assert.Equal(folder.Id,(await f.Reload()).FolderDefinition!.Id);
        list.SelectedIndex=0;Assert.Null(Definition(list.SelectedItem));Assert.True(assign.IsEnabled);
        await f.Close(pending,"CloseCollections");
    });

    [Fact]
    public Task Creating_a_tag_with_clips_selected_applies_it_and_offers_only_removal()=>WithLibrary(async f=>{
        string game="steam:987654403",label="Clutch "+f.Suffix;var clip=await f.Clip(game);
        var pending=await f.Open("BulkTagsAsync",clip.Id,"TagDefinitionList");
        var list=f.Find<ListBox>("TagDefinitionList");
        Assert.False(f.Shown("BulkTagAdd"));
        f.Find<TextBox>("BulkTagName").Text=label;
        Assert.Equal(OrganizeText.Plural("tags.create.apply",1),AutomationProperties.GetName(f.Find<Button>("CreateGameTag")));
        f.Click("CreateGameTag");
        string one=OrganizeText.Plural("organize.clips",1);
        await f.Wait(()=>list.IsEnabled&&list.SelectedItem!=null&&Read(list.SelectedItem,"CountText")==one,"tag count");
        Assert.Equal(OrganizeText.Plural("tags.status.createdapplied",1,label),f.Text("TagManagerFeedback"));
        Assert.Contains((await f.Reload()).TagDefinitions,t=>t.Name==label&&t.GameId==game);
        Assert.True(f.Shown("BulkTagRemove"));Assert.False(f.Find<Button>("BulkTagAdd").IsEnabled);
        f.Click("BulkTagRemove");await f.Wait(()=>list.IsEnabled&&f.Find<Button>("BulkTagAdd").IsEnabled,"tag removed");
        Assert.False(f.Find<Button>("BulkTagRemove").IsEnabled);
        Assert.DoesNotContain((await f.Reload()).TagDefinitions,t=>t.Name==label);
        await f.Close(pending,"BulkTagCancel");
    });

    [Fact]
    public Task Tag_filter_previews_how_many_clips_match_before_applying()=>WithLibrary(async f=>{
        string game="steam:987654404";var clip=await f.Clip(game);
        var used=await f.Session.CreateTagAsync("Used "+f.Suffix,null,default);
        var unused=await f.Session.CreateTagAsync("Unused "+f.Suffix,null,default);
        await f.Session.ApplyTagDefinitionAsync([clip.Id],used,true,default);
        var pending=await f.Open("ShowGalleryTagFilterAsync",null,"GalleryTagSearch");
        void Toggle(string id)
        {
            var box=f.Find<CheckBox>(id);box.IsChecked=box.IsChecked!=true;box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        }
        f.Find<TextBox>("GalleryTagSearch").Text=f.Suffix;f.Arrange();
        Toggle("GalleryTagChoice:"+used.Id);
        await f.Wait(()=>f.Text("GalleryTagMatchCount")==OrganizeText.Plural("filter.result",1),"one match");
        Toggle("GalleryTagChoice:"+unused.Id);
        await f.Wait(()=>f.Text("GalleryTagMatchCount")==OrganizeText.Plural("filter.result",0),"no match with all tags");
        Toggle("GalleryTagMatchAll");
        await f.Wait(()=>f.Text("GalleryTagMatchCount")==OrganizeText.Plural("filter.result",1),"one match with any tag");
        await f.Close(pending,"GalleryCancelTags");
    });

    [Fact]
    public Task Collection_created_from_selection_supports_live_membership_and_reports_no_ops()=>WithLibrary(async f=>{
        var clip=await f.Clip("steam:987654407");
        var pending=await f.Open("ManageReferenceCollectionsAsync",clip.Id,"ReferenceCollectionList");
        var list=f.Find<ListBox>("ReferenceCollectionList");
        Assert.True(f.Shown("CreateReferenceWithSelection"));
        Assert.False(f.Shown("AddReferenceMembership"));
        f.Find<TextBox>("ReferenceCollectionName").Text="Across games "+f.Suffix;
        f.Click("CreateReferenceWithSelection");
        await f.Wait(()=>list.IsEnabled&&list.SelectedItem!=null,"create from selection");
        var collection=Assert.IsType<LibraryReferenceCollection>(list.SelectedItem);
        async Task<int> Count()=> (await f.Session.PageAsync(0,"",true,false,"reference",collection.Id.ToString("D"),default)).Total;
        Assert.Equal(1,await Count());
        f.Click("AddReferenceMembership");
        await f.Wait(()=>list.IsEnabled,"repeat add");
        Assert.Equal(InterfaceText.Get("collections.already"),f.Text("ReferenceCollectionFeedback"));
        f.Click("RemoveReferenceMembership");
        await f.Wait(()=>list.IsEnabled,"remove");
        Assert.Equal(0,await Count());
        await f.Close(pending,"CloseReferenceCollections");
        Assert.Equal(clip.IndexId,(await f.Reload()).IndexId);
    });

    [Fact]
    public Task Montage_project_starts_from_the_selection_and_reveals_build_steps()=>WithLibrary(async f=>{
        var clip=await f.Clip("steam:987654405");
        var pending=await f.Open("ManageProjectsAsync",clip.Id,"ProjectList");
        Assert.Equal(OrganizeText.Plural("projects.next.place",1),f.Text("ProjectNextStep"));
        foreach(var card in new[]{"ProjectAddCard","ProjectOrderCard","ProjectExportCard","ProjectRemovedCard"})Assert.False(f.Shown(card),card);
        f.Find<TextBox>("ProjectName").Text="From selection";f.Click("CreateProject");
        var list=f.Find<ListBox>("ProjectList");
        await f.Wait(()=>list.IsEnabled&&list.SelectedItem is ProjectSummary{ClipCount:1},"clip added on create");
        Assert.Single(f.Find<ListBox>("ProjectClipOrder").Items);
        foreach(var card in new[]{"ProjectAddCard","ProjectOrderCard","ProjectExportCard"})Assert.True(f.Shown(card),card);
        Assert.True(f.Find<Button>("ProjectExport").IsEnabled);

        // Adding the same clip again is a no-op and says so.
        f.Click("AddProjectClips");
        await f.Wait(()=>list.IsEnabled&&f.Text("ProjectStatus")==OrganizeText.Get("projects.status.addednone"),"duplicate add");
        f.Click("NewProjectDraft");
        Assert.Null(list.SelectedItem);Assert.False(f.Shown("ProjectOrderCard"));Assert.Equal("",f.Find<TextBox>("ProjectName").Text);
        Assert.Single(new ProjectWorkspace(f.Clips,()=>true).List());
        await f.Close(pending,"ProjectClose");
    });

    [Fact]
    public Task Project_search_filters_by_name_without_closing_the_open_project()=>WithLibrary(async f=>{
        var workspace=new ProjectWorkspace(f.Clips,()=>true);
        foreach(var i in Enumerable.Range(1,6))workspace.Create("Montage "+i);
        var pending=await f.Open("ManageProjectsAsync",null,"ProjectList");
        var list=f.Find<ListBox>("ProjectList");var search=f.Find<TextBox>("ProjectSearch");
        Assert.True(f.Shown("ProjectSearch"));Assert.Equal(6,list.Items.Count);
        list.SelectedItem=list.Items.Cast<ProjectSummary>().Single(p=>p.Name=="Montage 2");
        search.Text="montage 5";
        Assert.Equal(new[]{"Montage 2","Montage 5"},list.Items.Cast<ProjectSummary>().Select(p=>p.Name));
        Assert.Equal("Montage 2",((ProjectSummary)list.SelectedItem).Name);Assert.Equal("Montage 2",f.Find<TextBox>("ProjectName").Text);
        search.Clear();Assert.Equal(6,list.Items.Count);
        await f.Close(pending,"ProjectClose");
    });
}
