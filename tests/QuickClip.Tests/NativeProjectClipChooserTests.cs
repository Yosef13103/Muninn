using System.Security.Cryptography;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class NativeProjectClipChooserTests
{
    private static IEnumerable<T> Children<T>(DependencyObject node) where T:DependencyObject
    {
        if(node is T current)yield return current;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            foreach(var child in Children<T>(VisualTreeHelper.GetChild(node,i)))yield return child;
    }
    private static T Find<T>(DependencyObject node,string id) where T:FrameworkElement=>
        Children<T>(node).Single(c=>AutomationProperties.GetAutomationId(c)==id);
    private static void Click(DependencyObject node,string id)=>Find<Button>(node,id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task WaitFor(Func<bool> ready)
    {
        var end=DateTime.UtcNow.AddSeconds(8);
        while(!ready()&&DateTime.UtcNow<end)await Task.Delay(10);
        Assert.True(ready());
    }

    [Fact]
    public Task Browse_existing_project_search_add_and_reorder_real_media_without_leaving_project()=>NativeOverlayTests.Sta(async()=>{
        var scratch=Directory.CreateTempSubdirectory("ac-project-chooser-");
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string a=Path.Combine(root,"first.mkv"),b=Path.Combine(root,"second.mkv");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1","-c:v","libx264","-threads","1",a]);
            await MediaFixture.Run(["-f","lavfi","-i","color=c=blue:size=160x90:rate=10","-t","1","-c:v","libx264","-threads","1",b]);
            var sa=MediaSource.Capture(a);var sb=MediaSource.Capture(b);
            byte[] ha=SHA256.HashData(File.ReadAllBytes(a)),hb=SHA256.HashData(File.ReadAllBytes(b));
            string db=Path.Combine(scratch.FullName,"index.db");
            var index=new LibraryIndex(db,null,_=>new ClipHeader(1,null));
            var rid=await index.RegisterRootAsync(root);await index.ReconcileAsync(rid);
            var rows=await index.ReadGalleryAsync(rid,null);
            var service=new LibraryPageService(_=>Task.FromResult(new LibrarySnapshot(
                PersonalLibrary.MaterializeIndexedClips(rows,default,null,[root],[]),1)),()=>1,c=>MediaSource.Capture(c.Path),new SessionMediaRegistry(),()=>[root]);
            var workspace=new ProjectWorkspace(root,()=>true);
            var project=workspace.Open(workspace.Create("Fixture existing project").Folder);
            var originalFolder=project.Folder;
            bool fail=false;int reads=0;var requested=new List<string>();
            async Task<LibraryPageDto> Read(LibraryPageQuery q,CancellationToken ct)
            {
                reads++;if(fail)throw new IOException("Fixture unavailable");
                return await service.PageAsync(q,1,ct);
            }
            async Task<int> Add(string[] ids,CancellationToken ct)
            {
                requested.AddRange(ids);var sources=new List<MediaSource>();
                foreach(var id in ids)sources.Add((await service.ResolveEditAsync(id,ct)).Source);
                return await workspace.AddAsync(project,sources,ct);
            }
            var chooser=new NativeProjectClipChooser(Read,Add,work=>work(CancellationToken.None));
            chooser.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/Design.xaml",UriKind.Relative)});
            chooser.IsExpanded=true;
            chooser.Measure(new Size(690,420));chooser.Arrange(new Rect(0,0,690,420));chooser.UpdateLayout();
            var list=Find<ListBox>(chooser,"ProjectClipChoices");var search=Find<TextBox>(chooser,"ProjectClipSearch");
            var status=Find<TextBlock>(chooser,"ProjectClipChooserStatus");
            await WaitFor(()=>list.Items.Count==2&&search.IsEnabled);
            Assert.False(Find<Button>(chooser,"ProjectAddChosenClips").IsEnabled);
            search.Text="second";Click(chooser,"ProjectClipFind");
            await WaitFor(()=>list.Items.Count==1&&search.IsEnabled);
            list.SelectedIndex=0;Click(chooser,"ProjectAddChosenClips");
            await WaitFor(()=>status.Text.Contains("1 clips added")&&search.IsEnabled);
            Assert.Equal("second.mkv",Path.GetFileName(Assert.Single(project.Clips)));
            search.Text="first";Click(chooser,"ProjectClipFind");
            await WaitFor(()=>list.Items.Count==1&&search.IsEnabled);
            list.SelectedIndex=0;Click(chooser,"ProjectAddChosenClips");
            await WaitFor(()=>project.Clips.Count==2&&search.IsEnabled);
            Assert.Equal(new[]{"second.mkv","first.mkv"},project.Clips.Select(Path.GetFileName));
            Assert.Equal(2,requested.Distinct().Count());Assert.Equal(3,reads);
            workspace.Move(project,1,0);
            Assert.Equal(new[]{"first.mkv","second.mkv"},workspace.Open(originalFolder).Clips.Select(Path.GetFileName));
            // Failed searches must not leave stale actionable rows.
            fail=true;Click(chooser,"ProjectClipFind");await WaitFor(()=>search.IsEnabled);
            Assert.Empty(list.Items);Assert.False(Find<Button>(chooser,"ProjectAddChosenClips").IsEnabled);
            Assert.Contains("Could not",status.Text);
            Assert.Equal(2,workspace.Open(originalFolder).Clips.Count);
            Assert.Equal(sa,MediaSource.Capture(a));Assert.Equal(sb,MediaSource.Capture(b));
            Assert.Equal(ha,SHA256.HashData(File.ReadAllBytes(a)));Assert.Equal(hb,SHA256.HashData(File.ReadAllBytes(b)));
            await index.ReconcileAsync(rid);
            Assert.Equal(2,(await index.ReadGalleryAsync(rid,null)).Count);
        }
        finally{scratch.Delete(true);}
    });

    [Fact]
    public void Compact_game_storage_keeps_both_size_meanings_and_partial_status()
    {
        var stats=new LibraryGameStatistics("steam:220",12,3*1048576L,2*1048576L,0,"2026-11-30",4,"2026-11",12,12,12,false);
        var display=NativeWindow.CompactGameStatistics(stats,false);
        Assert.Equal(2,display.Split('\n').Length);
        Assert.Contains("12 indexed clips",display);Assert.Contains("Logical: 3 MB",display);Assert.Contains("Unique: 2 MB",display);
        Assert.Contains("partial",NativeWindow.CompactGameStatistics(stats with{UnverifiedClips=1},true));
        Assert.Contains("updating",NativeWindow.CompactGameStatistics(stats,true));
    }

    [Fact]
    public Task Native_tag_conversion_confirms_refuses_conflict_and_preserves_same_name_other_game()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("ac-native-convert-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        NativeWindow? window=null;
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string a=Path.Combine(root,"first.mp4"),b=Path.Combine(root,"second.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1","-c:v","libx264","-threads","1",a]);
            File.Copy(a,b);
            string game="steam:987654323",otherGame="steam:987654324";
            ClipDetailsStore.Write(a,new ClipDetails(DateTimeOffset.UtcNow,"Same display","First clip"){GameId=game,Tags=["Original"]});
            ClipDetailsStore.Write(b,new ClipDetails(DateTimeOffset.UtcNow,"Same display","Second clip"){GameId=otherGame});
            var sa=MediaSource.Capture(a);var sb=MediaSource.Capture(b);
            byte[] ha=SHA256.HashData(File.ReadAllBytes(a)),hb=SHA256.HashData(File.ReadAllBytes(b));
            settings.ClipsFolder=root;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            window=new NativeWindow();
            const BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic;
            var session=(NativeLibrarySession)typeof(NativeWindow).GetField("session",fields)!.GetValue(window)!;
            var page=await session.PageAsync(0,"",true,false,"all","",default);
            var clip=page.Items.Single(x=>x.Title=="First clip");var other=page.Items.Single(x=>x.Title=="Second clip");
            string name="Conversion "+Guid.NewGuid().ToString("N")[..8];
            var tag=await session.CreateTagAsync(name,game,default);
            var otherTag=await session.CreateTagAsync(name,otherGame,default);
            await session.ApplyTagDefinitionAsync([clip.Id],tag,true,default);
            await session.ApplyTagDefinitionAsync([other.Id],otherTag,true,default);
            var existing=await session.CreateCollectionAsync("Existing "+name,default,game);
            await session.AssignGameFolderAsync([clip.Id],existing,false,default);
            typeof(NativeWindow).GetField("libraryReady",fields)!.SetValue(window,true);
            var rootView=(FrameworkElement)window.Content;
            void Arrange(){rootView.Measure(new Size(1100,850));rootView.Arrange(new Rect(0,0,1100,850));rootView.UpdateLayout();}
            var pending=(Task)typeof(NativeWindow).GetMethod("BulkTagsAsync",fields)!.Invoke(window,new object[]{clip.Id})!;
            await WaitFor(()=>{Arrange();return Children<ListBox>(rootView).Any(x=>AutomationProperties.GetAutomationId(x)=="TagDefinitionList");});
            var list=Find<ListBox>(rootView,"TagDefinitionList");
            list.SelectedItem=list.Items.Cast<object>().Single(x=>((LibraryTagDefinition)x.GetType().GetProperty("Definition")!.GetValue(x)!).Id==tag.Id);
            Click(rootView,"ConvertTagToFolder");Arrange();Click(rootView,"CancelTagConversion");
            Assert.DoesNotContain(await session.CollectionsAsync(default),x=>x.Name==name);
            Assert.Contains(name,(await PersonalLibrary.Current.ReadAsync(a))!.Tags);
            Click(rootView,"ConvertTagToFolder");Arrange();Click(rootView,"ConfirmTagConversion");
            await WaitFor(()=>list.IsEnabled);
            Assert.Contains(name,(await PersonalLibrary.Current.ReadAsync(a))!.Tags);
            Assert.Equal(existing.Id,(await PersonalLibrary.Current.ReadAsync(a))!.Collection!.Id);
            Assert.DoesNotContain(await session.CollectionsAsync(default),x=>x.Name==name);
            await session.AssignGameFolderAsync([clip.Id],null,false,default);
            Click(rootView,"ConvertTagToFolder");Arrange();Click(rootView,"ConfirmTagConversion");
            await WaitFor(()=>list.IsEnabled);
            var folder=(await session.CollectionsAsync(default)).Single(x=>x.Name==name);
            Assert.Equal(game,folder.GameId);
            var converted=(await PersonalLibrary.Current.ReadAsync(a))!;
            Assert.Equal(folder.Id,converted.Collection!.Id);Assert.Equal(clip.IndexId,converted.IndexId);
            Assert.DoesNotContain(name,converted.Tags);Assert.Contains("Original",converted.Tags);
            var untouched=(await PersonalLibrary.Current.ReadAsync(b))!;
            Assert.Contains(name,untouched.Tags);Assert.Null(untouched.Collection);
            Click(rootView,"BulkTagCancel");await pending.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal(clip.IndexId,Assert.Single((await session.PageAsync(0,"",true,false,"folder",folder.Id.ToString("D"),default)).Items).IndexId);
            Assert.Equal(sa,MediaSource.Capture(a));Assert.Equal(sb,MediaSource.Capture(b));
            Assert.Equal(ha,SHA256.HashData(File.ReadAllBytes(a)));Assert.Equal(hb,SHA256.HashData(File.ReadAllBytes(b)));
            Assert.Equal(2,Directory.GetFiles(root).Length);
        }
        finally
        {
            if(window!=null)typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    });

    [Fact]
    public Task Native_game_folder_manager_corrects_variant_and_preserves_source()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("ac-native-group-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        NativeWindow? window=null;
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string a=Path.Combine(root,"variant.mp4"),b=Path.Combine(root,"other.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1","-c:v","libx264","-threads","1",a]);
            File.Copy(a,b);
            string game="steam:987654321",otherGame="steam:987654322";
            ClipDetailsStore.Write(a,new ClipDetails(DateTimeOffset.UtcNow,"Same display","Variant clip"){GameId=game,Tags=["Original"]});
            ClipDetailsStore.Write(b,new ClipDetails(DateTimeOffset.UtcNow,"Same display","Other clip"){GameId=otherGame});
            var original=MediaSource.Capture(a);var hash=SHA256.HashData(File.ReadAllBytes(a));
            settings.ClipsFolder=root;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            window=new NativeWindow();
            const BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic;
            var session=(NativeLibrarySession)typeof(NativeWindow).GetField("session",fields)!.GetValue(window)!;
            var page=await session.PageAsync(0,"",true,false,"all","",default);
            Assert.Equal(2,page.Items.Length);
            var clip=page.Items.Single(x=>x.Title=="Variant clip");
            var other=page.Items.Single(x=>x.Title=="Other clip");
            typeof(NativeWindow).GetField("libraryReady",fields)!.SetValue(window,true);
            var rootView=(FrameworkElement)window.Content;
            void Arrange(){rootView.Measure(new Size(1100,850));rootView.Arrange(new Rect(0,0,1100,850));rootView.UpdateLayout();}
            var pending=(Task)typeof(NativeWindow).GetMethod("ManageCollectionsAsync",fields)!.Invoke(window,new object[]{clip.Id})!;
            await WaitFor(()=>{Arrange();return Children<TextBox>(rootView).Any(x=>AutomationProperties.GetAutomationId(x)=="CollectionName");});
            var name=Find<TextBox>(rootView,"CollectionName");var list=Find<ListBox>(rootView,"CollectionList");
            string suffix=Guid.NewGuid().ToString("N")[..8],first="Multiplayer "+suffix,second="Singleplayer "+suffix;
            async Task CreateAndAssign(string label)
            {
                name.Text=label;
                Click(rootView,"CreateScopedFolder");
                await WaitFor(()=>list.IsEnabled&&name.Text==label);
                var definition=(await session.CollectionsAsync(default)).Single(x=>x.Name==label);
                Assert.Equal(game,definition.GameId);
                Click(rootView,"AssignCollection");
                await WaitFor(()=>list.IsEnabled);
                var details=await PersonalLibrary.Current.ReadAsync(a);
                Assert.Equal(definition.Id,details!.Collection!.Id);
                Assert.Equal(game,details.GameId);
                Assert.Equal(new[]{"Original"},details.Tags);
            }
            await CreateAndAssign(first);
            await CreateAndAssign(second);
            var corrected=(await PersonalLibrary.Current.ReadAsync(a))!;
            Assert.Equal(second,corrected.Collection!.Name);
            Assert.Equal(clip.IndexId,corrected.IndexId);
            Assert.Null((await PersonalLibrary.Current.ReadAsync(b))!.Collection);
            Click(rootView,"ViewGameFolderClips");await pending.WaitAsync(TimeSpan.FromSeconds(8));
            var filtered=await session.PageAsync(0,"",true,false,"folder",corrected.Collection.Id.ToString("D"),default);
            Assert.Equal(clip.IndexId,Assert.Single(filtered.Items).IndexId);
            var scoped=await session.PageAsync(0,"",true,false,"game-id",game,default);
            Assert.Equal(clip.IndexId,Assert.Single(scoped.Items).IndexId);
            Assert.Equal(other.Id,(await session.PageAsync(0,"",true,false,"game-id",otherGame,default)).Items.Single().Id);
            var stats=await session.GameStatisticsAsync(game,true,default);
            Assert.Equal(1,stats.Count);Assert.Equal(original.Stamp.Bytes,stats.LogicalBytes);Assert.Equal(stats.LogicalBytes,stats.UniqueBytes);
            Assert.Equal(original,MediaSource.Capture(a));Assert.Equal(hash,SHA256.HashData(File.ReadAllBytes(a)));
            Assert.Equal(2,Directory.GetFiles(root).Length);
        }
        finally
        {
            if(window!=null)typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    });
    [Fact]
    public Task Native_tag_picker_and_color_managers_use_exact_persisted_memberships()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);
        var scratch=Directory.CreateTempSubdirectory("native-tag-org-");
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        NativeWindow? window=null;
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string a=Path.Combine(root,"a.mp4"),b=Path.Combine(root,"b.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1","-c:v","libx264","-threads","1",a]);
            File.Copy(a,b);
            string ga="steam:987654331",gb="steam:987654332",suffix=Guid.NewGuid().ToString("N")[..8];
            ClipDetailsStore.Write(a,new ClipDetails(DateTimeOffset.UtcNow,"Mixed group","A"){GameId=ga,IsFavorite=true});
            ClipDetailsStore.Write(b,new ClipDetails(DateTimeOffset.UtcNow,"Mixed group","B"){GameId=gb});
            var sa=MediaSource.Capture(a);var sb=MediaSource.Capture(b);
            byte[] ha=SHA256.HashData(File.ReadAllBytes(a)),hb=SHA256.HashData(File.ReadAllBytes(b));
            settings.ClipsFolder=root;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            window=new NativeWindow();
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
            var session=(NativeLibrarySession)typeof(NativeWindow).GetField("session",flags)!.GetValue(window)!;
            var page=await session.PageAsync(0,"",true,false,"all","",default);
            var ca=page.Items.Single(x=>x.Title=="A");var cb=page.Items.Single(x=>x.Title=="B");
            var ta=await session.CreateTagAsync("Same "+suffix,ga,default);
            var tb=await session.CreateTagAsync(ta.Name,gb,default,"#F87171");
            var shared=await session.CreateTagAsync("Shared "+suffix,null,default);
            await session.ApplyTagDefinitionAsync([ca.Id],ta,true,default);
            await session.ApplyTagDefinitionAsync([cb.Id],tb,true,default);
            await session.ApplyTagDefinitionAsync([ca.Id,cb.Id],shared,true,default);
            var folder=await session.CreateCollectionAsync("Variant "+suffix,default,ga);
            await session.AssignGameFolderAsync([ca.Id],folder,false,default);
            typeof(NativeWindow).GetField("libraryReady",flags)!.SetValue(window,true);
            typeof(NativeWindow).GetField("filter",flags)!.SetValue(window,"game");
            typeof(NativeWindow).GetField("filterValue",flags)!.SetValue(window,"Mixed group");
            var rootView=(FrameworkElement)window.Content;
            void Arrange(){rootView.Measure(new Size(1200,900));rootView.Arrange(new Rect(0,0,1200,900));rootView.UpdateLayout();}
            Task Invoke(string name,params object[] args)=>(Task)typeof(NativeWindow).GetMethod(name,flags)!.Invoke(window,args)!;
            async Task Open(Task pending,string id)
            {
                await WaitFor(()=>{Arrange();return Children<FrameworkElement>(rootView).Any(x=>AutomationProperties.GetAutomationId(x)==id);});
                Assert.False(pending.IsCompleted);
            }
            void SelectDefinition(ListBox list,object id)
            {
                list.SelectedItem=list.Items.Cast<object>().Single(x=>{
                    var definition=x.GetType().GetProperty("Definition")!.GetValue(x);
                    return definition!=null&&Equals(definition.GetType().GetProperty("Id")!.GetValue(definition),id);
                });
            }
            void Color(ComboBox picker,string? hex)=>picker.SelectedItem=TagPalette.Choices.Single(c=>c.Hex==hex);
            var pending=Invoke("BulkTagsAsync",ca.Id);
            await Open(pending,"TagDefinitionList");
            var tags=Find<ListBox>(rootView,"TagDefinitionList");SelectDefinition(tags,ta.Id);
            var tagColor=Find<ComboBox>(rootView,"TagColor");
            Color(tagColor,"#60A5FA");Click(rootView,"ApplyTagColor");
            await WaitFor(()=>tags.IsEnabled);
            var blue=(await session.TagsAsync(default)).Single(x=>x.Id==ta.Id);
            Assert.Equal("#60A5FA",blue.Color);
            var colored=(await session.PageAsync(0,"",true,false,"game-id",ga,default)).Items.Single();
            Assert.Equal("#60A5FA",colored.TagDefinitions.Single(t=>t.Id==ta.Id).Color);
            var badgePanel=new StackPanel();
            typeof(NativeWindow).GetMethod("AppendGalleryOrganizationBadges",flags)!.Invoke(window,new object[]{badgePanel,colored});
            Assert.Contains(badgePanel.Children.OfType<Border>(),badge=>badge.Child is TextBlock text&&text.Text=="#"+ta.Name&&
                badge.Background is SolidColorBrush brush&&brush.Color==(System.Windows.Media.Color)ColorConverter.ConvertFromString("#60A5FA"));
            Assert.Equal("#F87171",(await session.TagsAsync(default)).Single(x=>x.Id==tb.Id).Color);
            Color(tagColor,null);Click(rootView,"ApplyTagColor");await WaitFor(()=>tags.IsEnabled);
            Assert.Null((await session.TagsAsync(default)).Single(x=>x.Id==ta.Id).Color);
            Click(rootView,"BulkTagCancel");await pending.WaitAsync(TimeSpan.FromSeconds(8));
            pending=Invoke("ManageCollectionsAsync",ca.Id);await Open(pending,"CollectionList");
            var folders=Find<ListBox>(rootView,"CollectionList");SelectDefinition(folders,folder.Id);
            var folderColor=Find<ComboBox>(rootView,"FolderColor");
            Color(folderColor,"#FB923C");Click(rootView,"ApplyFolderColor");await WaitFor(()=>folders.IsEnabled);
            Assert.Equal("#FB923C",(await session.CollectionsAsync(default)).Single(x=>x.Id==folder.Id).Color);
            var folderDto=(await session.PageAsync(0,"",true,false,"folder",folder.Id.ToString("D"),default)).Items.Single();
            Assert.Equal("#FB923C",folderDto.FolderDefinition!.Color);
            Color(folderColor,null);Click(rootView,"ApplyFolderColor");await WaitFor(()=>folders.IsEnabled);
            Assert.Null((await session.CollectionsAsync(default)).Single(x=>x.Id==folder.Id).Color);
            Click(rootView,"CloseCollections");await pending.WaitAsync(TimeSpan.FromSeconds(8));

            (GalleryTagFilter[] Tags,bool MatchAll) Snapshot()=>
                ((GalleryTagFilter[],bool))typeof(NativeWindow).GetMethod("CaptureGalleryTagFilters",flags)!.Invoke(window,null)!;
            async Task<Guid[]> Matching()
            {
                var snapshot=Snapshot();
                return (await session.PageAsync(0,"",true,false,"game","Mixed group",snapshot.Tags,snapshot.MatchAll,default))
                    .Items.Select(x=>x.IndexId!.Value).Order().ToArray();
            }
            void Check(string id,bool value)
            {
                var box=Find<CheckBox>(rootView,id);box.IsChecked=value;box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            }
            // Use the actual persistent header action and inspect the Gallery's
            // own result, not only a second direct query through the session.
            await Invoke("RefreshAsync",false,false,false);Arrange();
            var filterButton=Find<Button>(rootView,"GalleryTagFilter");
            ClipDto[] Displayed()=>(ClipDto[])typeof(NativeWindow).GetField("clips",flags)!.GetValue(window)!;
            Click(rootView,"GalleryTagFilter");
            await WaitFor(()=>{Arrange();return Children<TextBox>(rootView).Any(x=>AutomationProperties.GetAutomationId(x)=="GalleryTagSearch");});
            Find<TextBox>(rootView,"GalleryTagSearch").Text=suffix;Arrange();
            Check("GalleryTagChoice:"+ta.Id,true);Check("GalleryTagChoice:"+tb.Id,true);
            Click(rootView,"GalleryApplyTags");
            await WaitFor(()=>Snapshot().Tags.Length==2&&Displayed().Length==0&&
                !(bool)typeof(NativeWindow).GetField("loading",flags)!.GetValue(window)!);
            Assert.Empty(await Matching());Arrange();
            Assert.Same(filterButton,Find<Button>(rootView,"GalleryTagFilter"));
            pending=Invoke("ShowGalleryTagFilterAsync");await Open(pending,"GalleryTagSearch");
            Check("GalleryTagMatchAll",false);Click(rootView,"GalleryApplyTags");await pending.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal(new[]{ca.IndexId!.Value,cb.IndexId!.Value}.Order(),await Matching());
            Assert.Equal(new[]{ca.IndexId!.Value,cb.IndexId!.Value}.Order(),Displayed().Select(x=>x.IndexId!.Value).Order());
            // Exercise the production offset correction with the same frozen
            // tag selection for both queries.
            typeof(NativeWindow).GetField("offset",flags)!.SetValue(window,LibraryPageQuery.MaxLimit);
            await Invoke("RefreshAsync",false,false,false);Arrange();
            Assert.Equal(0,(int)typeof(NativeWindow).GetField("offset",flags)!.GetValue(window)!);
            Assert.Equal(2,Displayed().Length);
            Assert.Same(filterButton,Find<Button>(rootView,"GalleryTagFilter"));
            await session.EditTagAsync(ta,ta.Name+" renamed",default);
            await Invoke("ReconcileGalleryTagFiltersAsync",CancellationToken.None);
            Assert.Contains(Snapshot().Tags,x=>x.Id==ta.Id&&x.Name==ta.Name+" renamed");
            Assert.Equal(new[]{ca.IndexId!.Value,cb.IndexId!.Value}.Order(),await Matching());
            pending=Invoke("ShowGalleryTagFilterAsync");await Open(pending,"GalleryTagSearch");
            Click(rootView,"GalleryClearTags");Click(rootView,"GalleryCancelTags");await pending.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal(2,Snapshot().Tags.Length);Assert.False(Snapshot().MatchAll);
            pending=Invoke("ShowGalleryTagFilterAsync");await Open(pending,"GalleryTagSearch");
            Click(rootView,"GalleryClearTags");Click(rootView,"GalleryApplyTags");await pending.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Empty(Snapshot().Tags);Assert.False(Snapshot().MatchAll);Assert.Equal(2,(await Matching()).Length);
            var search=(TextBox)window.FindName("Search");
            search.Text="not-in-fixture";
            ((System.Windows.Threading.DispatcherTimer)typeof(NativeWindow).GetField("searchTimer",flags)!.GetValue(window)!).Stop();
            typeof(NativeWindow).GetField("favoritesOnly",flags)!.SetValue(window,true);
            await Invoke("RefreshAsync",false,false,false);Arrange();
            Assert.Empty(Displayed());
            var rows=((System.Windows.Controls.ItemsControl)window.FindName("GalleryList")).ItemsSource.Cast<NativeGalleryRow>();
            var empty=window.RenderRow(rows.Single(x=>x.Kind=="empty"));
            empty.Measure(new Size(900,340));empty.Arrange(new Rect(0,0,900,340));empty.UpdateLayout();
            Click(empty,"GalleryClearFilters");
            await WaitFor(()=>Snapshot().MatchAll&&search.Text.Length==0&&Displayed().Length==2&&
                !(bool)typeof(NativeWindow).GetField("loading",flags)!.GetValue(window)!);
            Assert.Empty(Snapshot().Tags);
            Assert.False((bool)typeof(NativeWindow).GetField("favoritesOnly",flags)!.GetValue(window)!);
            Assert.Equal("all",(string)typeof(NativeWindow).GetField("filter",flags)!.GetValue(window)!);
            Assert.Equal(ca.IndexId,(await PersonalLibrary.Current.ReadAsync(a))!.IndexId);
            Assert.Equal(folder.Id,(await PersonalLibrary.Current.ReadAsync(a))!.Collection!.Id);
            Assert.Contains(ta.Id,(await PersonalLibrary.Current.ReadAsync(a))!.TagDefinitions.Select(t=>t.Id));
            Assert.Contains(tb.Id,(await PersonalLibrary.Current.ReadAsync(b))!.TagDefinitions.Select(t=>t.Id));
            Assert.Equal(sa,MediaSource.Capture(a));Assert.Equal(sb,MediaSource.Capture(b));
            Assert.Equal(ha,SHA256.HashData(File.ReadAllBytes(a)));Assert.Equal(hb,SHA256.HashData(File.ReadAllBytes(b)));
        }
        finally
        {
            if(window!=null)typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    });
}
