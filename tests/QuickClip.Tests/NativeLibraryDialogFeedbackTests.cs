using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.NativeUi;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class NativeLibraryDialogFeedbackTests
{
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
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
        var button=Find<Button>(root,id);Assert.True(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static NativeOverlaySession Overlay(NativeWindow window)=>
        (NativeOverlaySession)typeof(NativeWindow).GetField("activeOverlay",Private)!.GetValue(window)!;
    private static Task Invoke(NativeWindow window,string name)=>
        (Task)typeof(NativeWindow).GetMethod(name,Private)!.Invoke(window,new object?[]{null})!;
    private static async Task Wait(Func<bool> ready)
    {
        var until=DateTime.UtcNow.AddSeconds(8);
        while(!ready()&&DateTime.UtcNow<until)await Task.Delay(15);
        Assert.True(ready());
    }
    private static void Arrange(FrameworkElement root,double width=650,double height=420)
    {
        root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
    }
    private static Rect Bounds(FrameworkElement item,FrameworkElement root)=>
        item.TransformToAncestor(root).TransformBounds(new Rect(0,0,item.ActualWidth,item.ActualHeight));
    private static void CheckLayout(FrameworkElement root,string prefix,string closeId)
    {
        foreach(var size in new[]{(650d,420d),(1100d,600d)})
        {
            Arrange(root,size.Item1,size.Item2);
            var card=Find<Border>(root,"InWindowDialog");
            var header=Find<StackPanel>(root,prefix+"Header");
            var body=Find<ScrollViewer>(root,prefix+"Body");
            var footer=Find<Border>(root,prefix+"Footer");
            var close=Find<Button>(root,closeId);
            body.ScrollToTop();root.UpdateLayout();
            var h=Bounds(header,root);var f=Bounds(footer,root);var c=Bounds(card,root);
            Assert.InRange(Math.Abs(c.X+c.Width/2-root.ActualWidth/2),0,1.1);
            Assert.InRange(Math.Abs(c.Y+c.Height/2-root.ActualHeight/2),0,1.1);
            Assert.True(c.Top>=23&&c.Bottom<=root.ActualHeight-23,$"card {c}, root {root.ActualHeight}");
            Assert.True(h.Height>0&&f.Height>0&&body.ActualHeight>0);
            var button=Bounds(close,root);
            var tolerance=f;tolerance.Inflate(.5,.5);Assert.True(tolerance.Contains(button.TopLeft)&&tolerance.Contains(button.BottomRight),$"footer {f}, button {button}");
            if(size.Item1==650)
            {
                Assert.True(body.ScrollableHeight>0,"The short viewport must require body scroll.");
                body.ScrollToEnd();root.UpdateLayout();
                Assert.True(body.VerticalOffset>0);
                Assert.InRange(Math.Abs(Bounds(header,root).Y-h.Y),0,.1);
                Assert.InRange(Math.Abs(Bounds(footer,root).Y-f.Y),0,.1);
                Assert.InRange(Math.Abs(Bounds(close,root).Y-button.Y),0,.1);
            }
        }
        Arrange(root);
    }

    [Fact]
    public Task Reference_collection_fixed_footer_drafts_and_confirmed_persistence()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("ex-lib-ref-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        NativeWindow? window=null;Task? pending=null;
        try
        {
            settings.ClipsFolder=scratch.FullName;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            window=new NativeWindow();
            typeof(NativeWindow).GetField("libraryReady",Private)!.SetValue(window,true);
            var session=(NativeLibrarySession)typeof(NativeWindow).GetField("session",Private)!.GetValue(window)!;
            var suffix=Guid.NewGuid().ToString("N")[..8];
            var one=await session.CreateReferenceCollectionAsync("First "+suffix,default);
            var two=await session.CreateReferenceCollectionAsync("Second "+suffix,default);
            var root=(FrameworkElement)window.Content;
            pending=Invoke(window,"ManageReferenceCollectionsAsync");
            await Wait(()=>{Arrange(root);return Children<ListBox>(root).Any(x=>AutomationProperties.GetAutomationId(x)=="ReferenceCollectionList");});
            var list=Find<ListBox>(root,"ReferenceCollectionList");
            list.SelectedItem=list.Items.Cast<LibraryReferenceCollection>().Single(x=>x.Id==one.Id);
            CheckLayout(root,"ReferenceCollections","CloseReferenceCollections");
            var name=Find<TextBox>(root,"ReferenceCollectionName");
            name.Text="Unapplied "+suffix;
            Assert.False(Overlay(window).RequestDismiss(true));
            list.SelectedItem=list.Items.Cast<LibraryReferenceCollection>().Single(x=>x.Id==two.Id);
            Assert.Equal(one.Id,((LibraryReferenceCollection)list.SelectedItem).Id);
            Assert.Equal("Unapplied "+suffix,name.Text);
            Assert.Equal("Discard draft & close",AutomationProperties.GetName(Find<Button>(root,"CloseReferenceCollections")));
            Click(root,"CloseReferenceCollectionsDiscardDraft");
            Assert.Equal(one.Name,name.Text);
            name.Text="Renamed "+suffix;
            Click(root,"RenameReferenceCollection");await Wait(()=>list.IsEnabled&&name.Text=="Renamed "+suffix);
            Assert.Equal("Renamed "+suffix,(await session.ReferenceCollectionsAsync(default)).Single(x=>x.Id==one.Id).Name);
            Click(root,"DeleteReferenceCollection");
            Assert.False(Overlay(window).RequestDismiss(true));
            Assert.Contains(await session.ReferenceCollectionsAsync(default),x=>x.Id==one.Id);
            Click(root,"Keep collection");
            Assert.True(Overlay(window).RequestDismiss(true));await pending;pending=null;
            Assert.Contains(await session.ReferenceCollectionsAsync(default),x=>x.Id==one.Id);
        }
        finally
        {
            if(pending!=null&&window!=null){Overlay(window).RequestDismiss(false);await pending.WaitAsync(TimeSpan.FromSeconds(8));}
            if(window!=null)typeof(NativeWindow).GetMethod("DisposeWindow",Private)!.Invoke(window,null);
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    });

    [Fact]
    public Task Game_folder_footer_keeps_independent_name_and_color_drafts()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("ex-lib-folders-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        NativeWindow? window=null;Task? pending=null;
        try
        {
            settings.ClipsFolder=scratch.FullName;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            window=new NativeWindow();
            typeof(NativeWindow).GetField("libraryReady",Private)!.SetValue(window,true);
            var session=(NativeLibrarySession)typeof(NativeWindow).GetField("session",Private)!.GetValue(window)!;
            string suffix=Guid.NewGuid().ToString("N")[..8];
            var original=await session.CreateCollectionAsync("Folder "+suffix,default);
            var root=(FrameworkElement)window.Content;
            pending=Invoke(window,"ManageCollectionsAsync");
            await Wait(()=>{Arrange(root);return Children<ListBox>(root).Any(x=>AutomationProperties.GetAutomationId(x)=="CollectionList");});
            var list=Find<ListBox>(root,"CollectionList");
            list.SelectedItem=list.Items.Cast<object>().Single(x=>
                (x.GetType().GetProperty("Definition")!.GetValue(x) as LibraryCollection)?.Id==original.Id);
            CheckLayout(root,"GameFolders","CloseCollections");
            var name=Find<TextBox>(root,"CollectionName");
            var color=Find<ComboBox>(root,"FolderColor");
            name.Text="Rename "+suffix;color.SelectedItem=TagPalette.Choices.Single(x=>x.Hex=="#60A5FA");
            Assert.False(Overlay(window).RequestDismiss(true));
            Click(root,"ApplyFolderColor");await Wait(()=>list.IsEnabled);
            var saved=(await session.CollectionsAsync(default)).Single(x=>x.Id==original.Id);
            Assert.Equal("#60A5FA",saved.Color);Assert.Equal(original.Name,saved.Name);
            Assert.Equal("Rename "+suffix,name.Text);
            Assert.False(Overlay(window).RequestDismiss(true));
            color.SelectedItem=TagPalette.Choices.Single(x=>x.Hex=="#F87171");
            Click(root,"RenameCollection");await Wait(()=>list.IsEnabled);
            saved=(await session.CollectionsAsync(default)).Single(x=>x.Id==original.Id);
            Assert.Equal("Rename "+suffix,saved.Name);Assert.Equal("#60A5FA",saved.Color);
            Assert.Equal("#F87171",((TagColorChoice)color.SelectedItem).Hex);
            Assert.False(Overlay(window).RequestDismiss(true));
            Click(root,"CloseCollectionsDiscardDraft");
            Assert.Equal("#60A5FA",((TagColorChoice)color.SelectedItem).Hex);
            Assert.True(Overlay(window).RequestDismiss(true));await pending;pending=null;
        }
        finally
        {
            if(pending!=null&&window!=null){Overlay(window).RequestDismiss(false);await pending.WaitAsync(TimeSpan.FromSeconds(8));}
            if(window!=null)typeof(NativeWindow).GetMethod("DisposeWindow",Private)!.Invoke(window,null);
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    });

    [Fact]
    public Task Empty_montage_fixed_footer_preserves_saved_projects_and_explicit_draft_cancel()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("ex-lib-project-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        NativeWindow? window=null;Task? pending=null;
        try
        {
            settings.ClipsFolder=scratch.FullName;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            var workspace=new ProjectWorkspace(scratch.FullName,()=>true);
            var one=workspace.Create("First");var two=workspace.Create("Second");
            var original=File.ReadAllBytes(Path.Combine(one.Folder,"project.json"));
            window=new NativeWindow();
            typeof(NativeWindow).GetField("libraryReady",Private)!.SetValue(window,true);
            var root=(FrameworkElement)window.Content;
            pending=Invoke(window,"ManageProjectsAsync");
            await Wait(()=>{Arrange(root);return Children<ListBox>(root).Any(x=>AutomationProperties.GetAutomationId(x)=="ProjectList");});
            var list=Find<ListBox>(root,"ProjectList");
            list.SelectedItem=list.Items.Cast<ProjectSummary>().Single(x=>x.Folder==one.Folder);
            CheckLayout(root,"Montage","ProjectClose");
            Assert.False(Find<Button>(root,"ProjectExport").IsEnabled);
            Assert.False(Find<Button>(root,"ProjectCancel").IsEnabled);
            var name=Find<TextBox>(root,"ProjectName");
            name.Text="Unsaved";
            Assert.False(Overlay(window).RequestDismiss(true));
            list.SelectedItem=list.Items.Cast<ProjectSummary>().Single(x=>x.Folder==two.Folder);
            Assert.Equal(one.Folder,((ProjectSummary)list.SelectedItem).Folder);
            Assert.Equal("Unsaved",name.Text);
            Click(root,"ProjectCloseDiscardDraft");Assert.Equal(one.Name,name.Text);
            name.Text="New project";
            Click(root,"CreateProject");await Wait(()=>list.IsEnabled&&name.Text=="New project");
            Assert.Contains(workspace.List(),x=>x.Name=="New project");
            name.Text="Do not save";
            Assert.False(Overlay(window).RequestDismiss(true));
            Click(root,"ProjectClose");await pending;pending=null;
            Assert.DoesNotContain(workspace.List(),x=>x.Name=="Do not save");
            Assert.Equal(original,File.ReadAllBytes(Path.Combine(one.Folder,"project.json")));
        }
        finally
        {
            if(pending!=null&&window!=null){Overlay(window).RequestDismiss(false);await pending.WaitAsync(TimeSpan.FromSeconds(8));}
            if(window!=null)typeof(NativeWindow).GetMethod("DisposeWindow",Private)!.Invoke(window,null);
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    });
}
