using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Muninn.Gallery;
using Muninn.NativeUi;

namespace Muninn.Tests;

// Game folders, tags and montage projects: the OrganizeStrings catalog is complete
// and the dialogs only offer actions that can act (new vs edit modes, guided steps).
[Collection("Exclusive routing settings file")]
public sealed class NativeOrganizationUsabilityTests
{
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    private static readonly Regex Use=new(@"OrganizeText\.(Get|Format|Plural)\(\s*""([a-z0-9.]+)""",RegexOptions.Compiled);
    private static readonly Regex Placeholder=new(@"\{(\d+)",RegexOptions.Compiled);

    private static string RepoRoot()
    {
        for(var dir=new DirectoryInfo(AppContext.BaseDirectory);dir!=null;dir=dir.Parent)
            if(File.Exists(Path.Combine(dir.FullName,"Muninn.slnx")))return dir.FullName;
        throw new InvalidOperationException("Muninn.slnx not found above the test output directory.");
    }

    private static Dictionary<string,string> Catalog()=>
        System.Xml.Linq.XDocument.Load(Path.Combine(RepoRoot(),"src","Muninn","NativeUi","OrganizeStrings.resx"))
            .Root!.Elements("data").ToDictionary(d=>(string)d.Attribute("name")!,d=>(string)d.Element("value")!);

    [Fact]
    public void Every_organization_key_used_in_source_exists_with_plural_forms()
    {
        var catalog=Catalog();
        var missing=new List<string>();
        foreach(var file in Directory.EnumerateFiles(Path.Combine(RepoRoot(),"src","Muninn","NativeUi"),"*.cs"))
            foreach(Match match in Use.Matches(File.ReadAllText(file)))
            {
                string key=match.Groups[2].Value;
                bool ok=match.Groups[1].Value=="Plural"?catalog.ContainsKey(key+".one")&&catalog.ContainsKey(key+".other"):catalog.ContainsKey(key);
                if(!ok)missing.Add(Path.GetFileName(file)+": "+key);
            }
        Assert.True(missing.Count==0,string.Join(Environment.NewLine,missing));
        Assert.Equal(catalog.Count,OrganizeText.Keys().Count);
    }

    [Fact]
    public void Plural_forms_share_placeholders_and_values_are_concise_sentences()
    {
        var catalog=Catalog();
        foreach(var one in catalog.Keys.Where(k=>k.EndsWith(".one",StringComparison.Ordinal)))
        {
            string other=one[..^4]+".other";
            Assert.True(catalog.ContainsKey(other),other);
            int Max(string text)=>Placeholder.Matches(text).Select(m=>int.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture)).DefaultIfEmpty(-1).Max();
            Assert.Equal(Max(catalog[one]),Max(catalog[other]));
        }
        Assert.All(catalog,pair=>{
            Assert.False(string.IsNullOrWhiteSpace(pair.Value),pair.Key);
            Assert.DoesNotContain("(s)",pair.Value);
            Assert.InRange(pair.Value.Length,1,220);
        });
    }

    [Fact]
    public void English_contracts_shared_with_other_dialogs_are_stable()
    {
        var before=UiText.Culture;
        try
        {
            UiText.Culture=CultureInfo.GetCultureInfo("en-US");
            Assert.Equal("Done",OrganizeText.Get("organize.done"));
            Assert.Equal("Discard draft & close",OrganizeText.Get("organize.discardclose"));
            Assert.Contains("at least one selected tag",OrganizeText.Get("filter.meaning.any"));
            Assert.Equal("1 tag selected",OrganizeText.Plural("filter.count",1));
            Assert.Equal("3 tags selected",OrganizeText.Plural("filter.count",3));
            Assert.Equal("Add #Clutch to 2 clips",OrganizeText.Plural("tags.add.named",2,"Clutch"));
            Assert.Equal("missing.key",OrganizeText.Get("missing.key"));
        }
        finally{UiText.Culture=before;}
    }

    private static IEnumerable<T> Children<T>(DependencyObject node) where T:DependencyObject
    {
        if(node is T found)yield return found;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            foreach(var child in Children<T>(VisualTreeHelper.GetChild(node,i)))yield return child;
    }
    private static T Find<T>(DependencyObject root,string id) where T:FrameworkElement=>
        Children<T>(root).Single(x=>AutomationProperties.GetAutomationId(x)==id);
    private static void Click(DependencyObject root,string id)
    {
        var button=Find<Button>(root,id);Assert.True(button.IsEnabled,id);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static NativeOverlaySession Overlay(NativeWindow window)=>
        (NativeOverlaySession)typeof(NativeWindow).GetField("activeOverlay",Private)!.GetValue(window)!;
    private static Task Invoke(NativeWindow window,string name)=>
        (Task)typeof(NativeWindow).GetMethod(name,Private)!.Invoke(window,new object?[]{null})!;
    private static void Arrange(FrameworkElement root)
    {
        root.Measure(new Size(1100,850));root.Arrange(new Rect(0,0,1100,850));root.UpdateLayout();
    }
    private static async Task Wait(Func<bool> ready)
    {
        var until=DateTime.UtcNow.AddSeconds(8);
        while(!ready()&&DateTime.UtcNow<until)await Task.Delay(15);
        Assert.True(ready());
    }
    private static bool Shown(FrameworkElement element)
    {
        for(DependencyObject? node=element;node!=null;node=VisualTreeHelper.GetParent(node))
            if(node is UIElement ui&&ui.Visibility!=Visibility.Visible)return false;
        return true;
    }

    private static async Task WithLibrary(string prefix,Func<NativeWindow,FrameworkElement,DirectoryInfo,Task> body)
    {
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory(prefix);
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        NativeWindow? window=null;
        try
        {
            settings.ClipsFolder=scratch.FullName;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            window=new NativeWindow();
            typeof(NativeWindow).GetField("libraryReady",Private)!.SetValue(window,true);
            await body(window,(FrameworkElement)window.Content,scratch);
        }
        finally
        {
            if(window!=null)typeof(NativeWindow).GetMethod("DisposeWindow",Private)!.Invoke(window,null);
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    }

    [Fact]
    public Task Projects_guide_the_next_step_and_offer_only_actionable_commands()=>NativeOverlayTests.Sta(()=>WithLibrary("org-projects-",async(window,root,scratch)=>{
        var pending=Invoke(window,"ManageProjectsAsync");
        try
        {
            await Wait(()=>{Arrange(root);return Children<ListBox>(root).Any(x=>AutomationProperties.GetAutomationId(x)=="ProjectList");});
            var next=Find<TextBlock>(root,"ProjectNextStep");
            Assert.Equal(OrganizeText.Get("projects.next.open"),next.Text);
            Assert.False(Find<Button>(root,"CreateProject").IsEnabled);
            Assert.False(Find<Button>(root,"RenameProject").IsEnabled);
            Assert.False(Find<Button>(root,"ProjectMusic").IsEnabled);
            Assert.False(Find<Button>(root,"ProjectMoveUp").IsEnabled);
            Assert.False(Find<Button>(root,"ProjectExport").IsEnabled);
            Assert.False(Shown(Find<Button>(root,"AddProjectClips")));
            Assert.False(Shown(Find<Button>(root,"ProjectCancel")));
            Assert.False(Shown(Find<Border>(root,"ProjectRemovedCard")));
            Find<TextBox>(root,"ProjectName").Text="Highlights";
            Click(root,"CreateProject");
            var list=Find<ListBox>(root,"ProjectList");
            await Wait(()=>list.IsEnabled&&list.SelectedItem is ProjectSummary{Name:"Highlights"});
            Assert.Equal(OrganizeText.Get("projects.next.add"),next.Text);
            Assert.True(Find<Button>(root,"ProjectMusic").IsEnabled);
            Assert.False(Find<Button>(root,"ProjectClearMusic").IsEnabled);
            Assert.False(Find<Button>(root,"RenameProject").IsEnabled);
            Find<TextBox>(root,"ProjectName").Text="Highlights 2";
            Assert.True(Find<Button>(root,"RenameProject").IsEnabled);
            Click(root,"ProjectCloseDiscardDraft");
            Assert.Equal("Highlights",Find<TextBox>(root,"ProjectName").Text);
            Assert.Single(new ProjectWorkspace(scratch.FullName,()=>true).List(),x=>x.Name=="Highlights");
            Click(root,"ProjectClose");await pending.WaitAsync(TimeSpan.FromSeconds(8));
        }
        finally{if(!pending.IsCompleted){Overlay(window).RequestDismiss(false);await pending.WaitAsync(TimeSpan.FromSeconds(8));}}
    }));

    [Fact]
    public Task Game_folders_separate_new_and_edit_modes()=>NativeOverlayTests.Sta(()=>WithLibrary("org-folders-",async(window,root,_)=>{
        var session=(NativeLibrarySession)typeof(NativeWindow).GetField("session",Private)!.GetValue(window)!;
        var pending=Invoke(window,"ManageCollectionsAsync");
        try
        {
            await Wait(()=>{Arrange(root);return Children<ListBox>(root).Any(x=>AutomationProperties.GetAutomationId(x)=="CollectionList");});
            Assert.False(Shown(Find<Border>(root,"GameFolderMembershipCard")));
            var create=Find<Button>(root,"CreateCollection");var name=Find<TextBox>(root,"CollectionName");
            Assert.True(Shown(create));Assert.False(create.IsEnabled);
            Assert.False(Shown(Find<Button>(root,"RenameCollection")));
            Assert.False(Find<Button>(root,"NewFolderDraft").IsEnabled);
            string label="Usability "+Guid.NewGuid().ToString("N")[..8];
            name.Text=label;Assert.True(create.IsEnabled);
            Click(root,"CreateCollection");
            var list=Find<ListBox>(root,"CollectionList");
            await Wait(()=>list.IsEnabled&&name.Text==label);Arrange(root);
            Assert.Contains(await session.CollectionsAsync(default),x=>x.Name==label&&x.GameId==null);
            Assert.False(Shown(create));
            Assert.True(Shown(Find<Button>(root,"RenameCollection")));
            Assert.True(Shown(Find<Button>(root,"DeleteCollection")));
            Click(root,"NewFolderDraft");Arrange(root);
            Assert.Equal("",name.Text);Assert.True(Shown(create));
            Assert.False(Shown(Find<Button>(root,"RenameCollection")));
            Click(root,"CloseCollections");await pending.WaitAsync(TimeSpan.FromSeconds(8));
        }
        finally{if(!pending.IsCompleted){Overlay(window).RequestDismiss(false);await pending.WaitAsync(TimeSpan.FromSeconds(8));}}
    }));

    [Fact]
    public Task Tag_manager_separates_new_and_edit_modes_and_explains_selection()=>NativeOverlayTests.Sta(()=>WithLibrary("org-tags-",async(window,root,_)=>{
        var session=(NativeLibrarySession)typeof(NativeWindow).GetField("session",Private)!.GetValue(window)!;
        var tag=await session.CreateTagAsync("Usability "+Guid.NewGuid().ToString("N")[..8],null,default);
        var pending=Invoke(window,"BulkTagsAsync");
        try
        {
            await Wait(()=>{Arrange(root);return Children<ListBox>(root).Any(x=>AutomationProperties.GetAutomationId(x)=="TagDefinitionList");});
            Assert.Empty(Children<Button>(root).Where(x=>AutomationProperties.GetAutomationId(x)=="BulkTagAdd"));
            Assert.True(Shown(Find<Border>(root,"TagMembershipCard")));
            Assert.True(Shown(Find<Button>(root,"CreateGlobalTag")));
            Assert.False(Shown(Find<Button>(root,"DeleteTag")));
            var list=Find<ListBox>(root,"TagDefinitionList");
            list.SelectedItem=list.Items.Cast<object>().Single(x=>((Muninn.Library.LibraryTagDefinition)x.GetType().GetProperty("Definition")!.GetValue(x)!).Id==tag.Id);
            Arrange(root);
            Assert.False(Shown(Find<Button>(root,"CreateGlobalTag")));
            Assert.True(Shown(Find<Button>(root,"DeleteTag")));
            Assert.True(Find<Button>(root,"DeleteTag").IsEnabled);
            Click(root,"DeleteTag");Arrange(root);
            Click(root,"Keep tag");
            Assert.Contains(await session.TagsAsync(default),x=>x.Id==tag.Id);
            Click(root,"NewTagDraft");Arrange(root);
            Assert.True(Shown(Find<Button>(root,"CreateGlobalTag")));
            Click(root,"BulkTagCancel");await pending.WaitAsync(TimeSpan.FromSeconds(8));
        }
        finally{if(!pending.IsCompleted){Overlay(window).AllowDismiss=null;Overlay(window).RequestDismiss(false);await pending.WaitAsync(TimeSpan.FromSeconds(8));}}
    }));
}
