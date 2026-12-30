using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.NativeUi;

namespace Muninn.Tests;

[Collection("Exclusive routing settings file")]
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
            for(int i=0;i<4;i++)await session.CreateReferenceCollectionAsync($"Sessions {suffix} {i}",default);
            var root=(FrameworkElement)window.Content;
            pending=Invoke(window,"ManageReferenceCollectionsAsync");
            await Wait(()=>{Arrange(root);return Children<ListBox>(root).Any(x=>AutomationProperties.GetAutomationId(x)=="ReferenceCollectionList");});
            var list=Find<ListBox>(root,"ReferenceCollectionList");
            var create=Find<Button>(root,"CreateReferenceCollection");
            var search=Find<TextBox>(root,"ReferenceCollectionSearch");
            Assert.Equal(Visibility.Visible,((FrameworkElement)search.Parent).Visibility);
            search.Text=one.Name;
            Assert.Equal(one,Assert.Single(list.Items.Cast<LibraryReferenceCollection>()));
            search.Clear();
            Assert.False(create.IsEnabled);
            Assert.Equal(Visibility.Collapsed,Find<Button>(root,"RenameReferenceCollection").Visibility);
            list.SelectedItem=list.Items.Cast<LibraryReferenceCollection>().Single(x=>x.Id==one.Id);
            Assert.Equal(Visibility.Collapsed,create.Visibility);
            Click(root,"NewReferenceCollection");
            Assert.Null(list.SelectedItem);
            Assert.Equal(Visibility.Visible,create.Visibility);
            list.SelectedItem=list.Items.Cast<LibraryReferenceCollection>().Single(x=>x.Id==one.Id);
            CheckLayout(root,"ReferenceCollections","CloseReferenceCollections");
            var name=Find<TextBox>(root,"ReferenceCollectionName");
            name.Text="Unapplied "+suffix;
            Assert.False(Find<Button>(root,"NewReferenceCollection").IsEnabled);
            Assert.False(Find<Button>(root,"DeleteReferenceCollection").IsEnabled);
            Assert.False(search.IsEnabled);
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
    [Fact]
    public Task Tag_manager_guards_scope_and_independent_drafts_with_fixed_footer()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("ex-lib-tags-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        NativeWindow? window=null;Task? pending=null;
        try
        {
            settings.ClipsFolder=scratch.FullName;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            window=new NativeWindow();typeof(NativeWindow).GetField("libraryReady",Private)!.SetValue(window,true);
            var session=(NativeLibrarySession)typeof(NativeWindow).GetField("session",Private)!.GetValue(window)!;
            string suffix=Guid.NewGuid().ToString("N")[..8],game="steam:987654371",otherGame="steam:987654372";
            var global=await session.CreateTagAsync("Global "+suffix,null,default);
            var tag=await session.CreateTagAsync("Same "+suffix,game,default);
            var other=await session.CreateTagAsync(tag.Name,otherGame,default);
            var root=(FrameworkElement)window.Content;
            pending=Invoke(window,"BulkTagsAsync");
            await Wait(()=>{Arrange(root);return Children<ListBox>(root).Any(x=>AutomationProperties.GetAutomationId(x)=="TagDefinitionList");});
            var scope=Find<ComboBox>(root,"TagGameScope");
            object Scope(string? id)=>scope.Items.Cast<object>().Single(x=>Equals(x.GetType().GetProperty("Id")!.GetValue(x),id));
            scope.SelectedItem=Scope(game);
            var list=Find<ListBox>(root,"TagDefinitionList");
            LibraryTagDefinition Definition(object row)=>(LibraryTagDefinition)row.GetType().GetProperty("Definition")!.GetValue(row)!;
            void Select(long id)=>list.SelectedItem=list.Items.Cast<object>().Single(x=>Definition(x).Id==id);
            Assert.Contains(list.Items.Cast<object>(),x=>Definition(x).Id==global.Id);
            Assert.DoesNotContain(list.Items.Cast<object>(),x=>Definition(x).Id==other.Id);
            Select(tag.Id);CheckLayout(root,"TagManager","BulkTagCancel");
            var name=Find<TextBox>(root,"BulkTagName");var color=Find<ComboBox>(root,"TagColor");
            name.Text="Rename "+suffix;color.SelectedItem=TagPalette.Choices.Single(x=>x.Hex=="#60A5FA");
            Assert.False(Overlay(window).RequestDismiss(true));
            Assert.False(Overlay(window).RequestDismiss(false));
            Click(root,"BulkTagCancel");Assert.False(pending.IsCompleted);
            scope.SelectedItem=Scope(otherGame);
            Assert.Equal(game,scope.SelectedItem.GetType().GetProperty("Id")!.GetValue(scope.SelectedItem));
            Select(global.Id);Assert.Equal(tag.Id,Definition(list.SelectedItem).Id);
            Assert.Equal("Rename "+suffix,name.Text);
            Click(root,"ApplyTagColor");await Wait(()=>list.IsEnabled);
            var saved=(await session.TagsAsync(default)).Single(x=>x.Id==tag.Id);
            Assert.Equal(tag.Name,saved.Name);Assert.Equal("#60A5FA",saved.Color);
            Assert.Equal("Rename "+suffix,name.Text);
            color.SelectedItem=TagPalette.Choices.Single(x=>x.Hex=="#F87171");
            Click(root,"RenameTag");await Wait(()=>list.IsEnabled);
            saved=(await session.TagsAsync(default)).Single(x=>x.Id==tag.Id);
            Assert.Equal("Rename "+suffix,saved.Name);Assert.Equal("#60A5FA",saved.Color);
            Assert.Equal("#F87171",((TagColorChoice)color.SelectedItem).Hex);
            Assert.False(Overlay(window).RequestDismiss(true));
            Click(root,"BulkTagCancelDiscardDraft");Assert.Equal("#60A5FA",((TagColorChoice)color.SelectedItem).Hex);
            Click(root,"DeleteTag");Assert.False(Overlay(window).RequestDismiss(true));
            Assert.Contains(await session.TagsAsync(default),x=>x.Id==tag.Id);
            Click(root,"Keep tag");
            Click(root,"NewTagDraft");Assert.Equal("",name.Text);Assert.Null(color.SelectedItem is TagColorChoice choice?choice.Hex:"unexpected");
            Assert.False(Find<Button>(root,"CreateGameTag").IsEnabled);
            name.Text="   ";Assert.False(Find<Button>(root,"CreateGameTag").IsEnabled);
            name.Text="Created "+suffix;Click(root,"CreateGameTag");await Wait(()=>list.IsEnabled);
            var created=Assert.Single(await session.TagsAsync(default),x=>x.GameId==game&&x.Name=="Created "+suffix);
            Click(root,"DeleteTag");Click(root,"ConfirmTagRemoval");await Wait(()=>list.IsEnabled);
            Assert.DoesNotContain(await session.TagsAsync(default),x=>x.Id==created.Id);
            Assert.Equal(other,(await session.TagsAsync(default)).Single(x=>x.Id==other.Id));
            Assert.Contains(await session.TagsAsync(default),x=>x.Id==global.Id);
            Assert.True(Overlay(window).RequestDismiss(true));await pending;pending=null;
        }
        finally
        {
            if(pending!=null&&window!=null){Overlay(window).AllowDismiss=null;Overlay(window).RequestDismiss(false);await pending.WaitAsync(TimeSpan.FromSeconds(8));}
            if(window!=null)typeof(NativeWindow).GetMethod("DisposeWindow",Private)!.Invoke(window,null);
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    });
    [Fact]
    public Task Physical_folder_preview_is_invalidated_during_read_and_moves_and_undoes_real_media()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("ex-lib-physical-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        NativeWindow? window=null;Task? pending=null;
        try
        {
            string baseFolder=scratch.CreateSubdirectory("A long remembered base folder for verifying wrapped per-file paths").FullName;
            string original=Path.Combine(baseFolder,"original.mkv");
            await MediaFixture.WriteRemuxMkvAsync(original);
            ClipDetailsStore.Write(original,new(DateTimeOffset.UnixEpoch,"Fixture","Folder move"){GameId="steam:987654373",Tags=["Keep"]});
            var hash=System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(original));
            settings.ClipsFolder=scratch.FullName;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            window=new NativeWindow();typeof(NativeWindow).GetField("libraryReady",Private)!.SetValue(window,true);
            var session=(NativeLibrarySession)typeof(NativeWindow).GetField("session",Private)!.GetValue(window)!;
            var root=(FrameworkElement)window.Content;
            async Task Open()
            {
                var clip=Assert.Single((await session.PageAsync(0,"",true,false,"all","",default)).Items);
                pending=(Task)typeof(NativeWindow).GetMethod("PhysicalFolderTagAsync",Private)!.Invoke(window,[clip.Id])!;
                await Wait(()=>{Arrange(root);return Children<TextBox>(root).Any(x=>AutomationProperties.GetAutomationId(x)=="PhysicalFolderTagPath");});
            }
            await Open();
            var input=Find<TextBox>(root,"PhysicalFolderTagPath");
            input.Text=@"Modded\First";
            var admission=(SemaphoreSlim)typeof(NativeLibrarySession).GetField("readAdmission",Private)!.GetValue(session)!;
            await admission.WaitAsync();
            try
            {
                Click(root,"PreviewPhysicalFolderTag");Assert.True(Overlay(window).Busy);
                Assert.False(Overlay(window).RequestDismiss(false));
                input.Text=@"Modded\Changed";
            }
            finally{admission.Release();}
            await Wait(()=>!Overlay(window).Busy);
            Assert.False(Find<Button>(root,"ConfirmPhysicalFolderTag").IsEnabled);
            Assert.DoesNotContain(Children<TextBlock>(root),x=>AutomationProperties.GetAutomationId(x)=="PhysicalFolderMoveAfter:0");
            Assert.True(File.Exists(original));
            Click(root,"PreviewPhysicalFolderTag");await Wait(()=>Find<Button>(root,"ConfirmPhysicalFolderTag").IsEnabled);
            string destination=Path.Combine(baseFolder,"Modded","Changed","original.mkv");
            Assert.Equal(original,Find<TextBlock>(root,"PhysicalFolderMoveBefore:0").Text);
            Assert.Equal(destination,Find<TextBlock>(root,"PhysicalFolderMoveAfter:0").Text);
            Assert.Contains("1 of 1",Find<TextBlock>(root,"PhysicalFolderMovePreview").Text);
            Assert.Equal("Apply folder tag & move",AutomationProperties.GetName(Find<Button>(root,"ConfirmPhysicalFolderTag")));
            CheckLayout(root,"PhysicalFolderTag","CancelPhysicalFolderTag");
            input.Text=@"Modded\Other";Assert.False(Find<Button>(root,"ConfirmPhysicalFolderTag").IsEnabled);
            input.Text=@"Modded\Changed";Assert.False(Find<Button>(root,"ConfirmPhysicalFolderTag").IsEnabled);
            Click(root,"PreviewPhysicalFolderTag");await Wait(()=>Find<Button>(root,"ConfirmPhysicalFolderTag").IsEnabled);
            Click(root,"ConfirmPhysicalFolderTag");await pending!.WaitAsync(TimeSpan.FromSeconds(8));pending=null;
            Assert.False(File.Exists(original));Assert.Equal(hash,System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(destination)));
            await Open();
            Click(root,"PreviewPhysicalFolderTag");await Wait(()=>Find<Button>(root,"ConfirmPhysicalFolderTag").IsEnabled);
            Assert.Equal("Remove folder tag & move",AutomationProperties.GetName(Find<Button>(root,"ConfirmPhysicalFolderTag")));
            Assert.Equal(original,Find<TextBlock>(root,"PhysicalFolderMoveAfter:0").Text);
            Click(root,"PreviewPhysicalFolderUndo");await Wait(()=>Find<Button>(root,"ConfirmPhysicalFolderTag").IsEnabled);
            Assert.Equal("Undo last folder move",AutomationProperties.GetName(Find<Button>(root,"ConfirmPhysicalFolderTag")));
            Assert.Equal(destination,Find<TextBlock>(root,"PhysicalFolderMoveBefore:0").Text);
            Assert.Equal(original,Find<TextBlock>(root,"PhysicalFolderMoveAfter:0").Text);
            Click(root,"ConfirmPhysicalFolderTag");await pending!.WaitAsync(TimeSpan.FromSeconds(8));pending=null;
            Assert.True(File.Exists(original));Assert.False(File.Exists(destination));
            Assert.Equal(hash,System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(original)));
            var restored=Assert.Single((await session.PageAsync(0,"",true,false,"all","",default)).Items);
            Assert.Contains("Keep",restored.Tags);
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
