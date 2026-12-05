using System.Security.Cryptography;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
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

    private static ClipDto Clip(int id,string? title=null,double? duration=65)=>
        new($"source-{id}",title??$"Clip {id}","Fixture game","2026-12-05T10:20:00.000Z",duration,100,false,false,[],null);

    private static NativeProjectClipChooser Chooser(Func<LibraryPageQuery,CancellationToken,Task<LibraryPageDto>> read,
        Func<string[],CancellationToken,Task<int>>? add=null,Func<Func<CancellationToken,Task>,Task>? run=null)
    {
        var chooser=new NativeProjectClipChooser(read,add??((ids,_)=>Task.FromResult(ids.Length)),run??(work=>work(CancellationToken.None)));
        chooser.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/Design.xaml",UriKind.Relative)});
        chooser.IsExpanded=true;Arrange(chooser,690);return chooser;
    }

    private static void Arrange(FrameworkElement element,double width)
    {
        element.Measure(new Size(width,700));element.Arrange(new Rect(0,0,width,700));element.UpdateLayout();
    }

    private sealed class DetachedKeySource:PresentationSource
    {
        public override Visual RootVisual{get;set;}=null!;
        public override bool IsDisposed=>false;
        protected override CompositionTarget GetCompositionTargetCore()=>null!;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(101)]
    [InlineData(200)]
    [InlineData(201)]
    public Task Pages_are_bounded_and_buttons_follow_exact_boundaries(int total)=>NativeOverlayTests.Sta(async()=>{
        var requests=new List<LibraryPageQuery>();
        var chooser=Chooser((q,_)=>{
            requests.Add(q);return Task.FromResult(new LibraryPageDto(1,total,
                Enumerable.Range(0,total).Skip(q.Offset).Take(q.Limit).Select(i=>Clip(i)).ToArray()));
        });
        var list=Find<ListBox>(chooser,"ProjectClipChoices");
        var previous=Find<Button>(chooser,"ProjectClipPrevious");var next=Find<Button>(chooser,"ProjectClipNext");
        Assert.False(previous.IsEnabled);Assert.Equal(Math.Min(total,100),list.Items.Count);
        if(total==0)Assert.Contains("No library clips",Find<TextBlock>(chooser,"ProjectClipChooserStatus").Text);
        int at=0;
        while(next.IsEnabled)
        {
            list.SelectedIndex=0;Click(chooser,"ProjectClipNext");at+=100;
            await WaitFor(()=>Find<TextBox>(chooser,"ProjectClipSearch").IsEnabled);
            Assert.Empty(list.SelectedItems);Assert.True(previous.IsEnabled);
            Assert.Equal(Math.Min(total-at,100),list.Items.Count);
            Assert.StartsWith($"{at+1:N0}–{Math.Min(at+100,total):N0} of {total:N0}",Find<TextBlock>(chooser,"ProjectClipChooserStatus").Text);
        }
        Assert.Equal(total>100,next.IsEnabled||previous.IsEnabled);
        Assert.All(requests,q=>{Assert.Equal(LibraryPageQuery.MaxLimit,q.Limit);Assert.Equal(0,q.Offset%100);});
        int count=requests.Count;Click(chooser,"ProjectClipNext");Assert.Equal(count,requests.Count);
        if(previous.IsEnabled){Click(chooser,"ProjectClipPrevious");await WaitFor(()=>Find<TextBox>(chooser,"ProjectClipSearch").IsEnabled);Assert.Equal(at-100,requests[^1].Offset);}
    });

    [Fact]
    public Task Shrinking_library_recovers_last_page_with_one_bounded_retry()=>NativeOverlayTests.Sta(async()=>{
        int total=101;var offsets=new List<int>();
        var chooser=Chooser((q,_)=>{
            offsets.Add(q.Offset);return Task.FromResult(new LibraryPageDto(1,total,
                Enumerable.Range(0,total).Skip(q.Offset).Take(q.Limit).Select(i=>Clip(i)).ToArray()));
        });
        total=3;Click(chooser,"ProjectClipNext");
        await WaitFor(()=>Find<TextBox>(chooser,"ProjectClipSearch").IsEnabled);
        Assert.Equal(new[]{0,100,0},offsets);Assert.Equal(3,Find<ListBox>(chooser,"ProjectClipChoices").Items.Count);
        Assert.False(Find<Button>(chooser,"ProjectClipPrevious").IsEnabled);Assert.False(Find<Button>(chooser,"ProjectClipNext").IsEnabled);
        Assert.StartsWith("1–3 of 3",Find<TextBlock>(chooser,"ProjectClipChooserStatus").Text);
    });

    [Fact]
    public Task Search_changes_invalidate_selection_and_ignore_late_results_then_clear_search()=>NativeOverlayTests.Sta(async()=>{
        var pending=new TaskCompletionSource<LibraryPageDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests=new List<LibraryPageQuery>();
        var chooser=Chooser((q,_)=>{
            requests.Add(q);return requests.Count==2?pending.Task:Task.FromResult(new LibraryPageDto(1,1,[Clip(1)]));
        });
        var list=Find<ListBox>(chooser,"ProjectClipChoices");var search=Find<TextBox>(chooser,"ProjectClipSearch");
        list.SelectedIndex=0;search.Text="old";
        Assert.Empty(list.Items);Assert.False(Find<Button>(chooser,"ProjectAddChosenClips").IsEnabled);
        Click(chooser,"ProjectClipFind");Assert.False(search.IsEnabled);Assert.False(list.IsEnabled);
        Assert.Contains("Reading",Find<TextBlock>(chooser,"ProjectClipChooserStatus").Text);
        Click(chooser,"ProjectClipFind");Assert.Equal(2,requests.Count);
        search.Text="new";pending.SetResult(new LibraryPageDto(1,1,[Clip(99)]));
        await WaitFor(()=>search.IsEnabled);Assert.Empty(list.Items);
        Assert.Contains("Search changed",Find<TextBlock>(chooser,"ProjectClipChooserStatus").Text);
        Click(chooser,"ProjectClipFind");await WaitFor(()=>search.IsEnabled);
        Assert.Single(list.Items);Assert.Equal("new",requests[^1].Query);
        Click(chooser,"ProjectClipClearSearch");await WaitFor(()=>search.IsEnabled);
        Assert.Equal("",search.Text);Assert.Equal("",requests[^1].Query);Assert.Equal(0,requests[^1].Offset);
        Assert.False(Find<Button>(chooser,"ProjectClipClearSearch").IsEnabled);
    });

    [Fact]
    public Task Load_errors_survive_project_runner_handling_and_clear_search_recovers_empty_results()=>NativeOverlayTests.Sta(async()=>{
        bool fail=false;
        async Task Run(Func<CancellationToken,Task> work){try{await work(default);}catch(IOException){}}
        var chooser=Chooser((q,_)=>{
            if(fail)throw new IOException("Fixture unavailable");
            return Task.FromResult(new LibraryPageDto(1,q.Query.Length==0?1:0,q.Query.Length==0?[Clip(1)]:[]));
        },run:Run);
        var list=Find<ListBox>(chooser,"ProjectClipChoices");var search=Find<TextBox>(chooser,"ProjectClipSearch");
        list.SelectedIndex=0;fail=true;Click(chooser,"ProjectClipFind");await WaitFor(()=>search.IsEnabled);
        Assert.Empty(list.Items);Assert.Contains("Could not read",Find<TextBlock>(chooser,"ProjectClipChooserStatus").Text);
        Assert.False(Find<Button>(chooser,"ProjectAddChosenClips").IsEnabled);
        Assert.False(Find<Button>(chooser,"ProjectClipNext").IsEnabled);
        fail=false;search.Text="missing";Click(chooser,"ProjectClipFind");await WaitFor(()=>search.IsEnabled);
        Assert.Empty(list.Items);Assert.Contains("No matching",Find<TextBlock>(chooser,"ProjectClipChooserStatus").Text);
        Click(chooser,"ProjectClipClearSearch");await WaitFor(()=>search.IsEnabled);Assert.Single(list.Items);
    });

    [Fact]
    public Task Add_uses_exact_ids_in_display_order_reports_actual_count_and_blocks_reentry()=>NativeOverlayTests.Sta(async()=>{
        string[]? added=null;int calls=0;
        var pending=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var chooser=Chooser((_,_)=>Task.FromResult(new LibraryPageDto(1,3,[Clip(3),Clip(1),Clip(2)])),(ids,_)=>{
            added=ids;calls++;return pending.Task;
        });
        var list=Find<ListBox>(chooser,"ProjectClipChoices");
        list.SelectedItems.Add(list.Items[2]);list.SelectedItems.Add(list.Items[0]);
        Assert.Contains("2 clips selected",Find<TextBlock>(chooser,"ProjectClipSelectionStatus").Text);
        Click(chooser,"ProjectAddChosenClips");Assert.Equal(new[]{"source-3","source-2"},added);
        Assert.False(list.IsEnabled);Assert.False(Find<Button>(chooser,"ProjectAddChosenClips").IsEnabled);
        Click(chooser,"ProjectAddChosenClips");Assert.Equal(1,calls);
        pending.SetResult(1);await WaitFor(()=>list.IsEnabled);
        Assert.Empty(list.SelectedItems);Assert.Contains("1 clips added",Find<TextBlock>(chooser,"ProjectClipChooserStatus").Text);
        Click(chooser,"ProjectClipSelectPage");Assert.Equal(3,list.SelectedItems.Count);
        Click(chooser,"ProjectClipClearSelection");Assert.Empty(list.SelectedItems);
    });

    [Fact]
    public Task Add_failure_does_not_claim_success_when_project_runner_handles_error()=>NativeOverlayTests.Sta(async()=>{
        async Task Run(Func<CancellationToken,Task> work){try{await work(default);}catch(IOException){}}
        var chooser=Chooser((_,_)=>Task.FromResult(new LibraryPageDto(1,1,[Clip(1)])),
            (_,_)=>throw new IOException("Fixture partial add"),Run);
        var list=Find<ListBox>(chooser,"ProjectClipChoices");list.SelectedIndex=0;Click(chooser,"ProjectAddChosenClips");
        await WaitFor(()=>list.IsEnabled);
        Assert.Contains("Add incomplete",Find<TextBlock>(chooser,"ProjectClipChooserStatus").Text);
        Assert.DoesNotContain("clips added",Find<TextBlock>(chooser,"ProjectClipChooserStatus").Text);
    });

    [Theory]
    [InlineData(240)]
    [InlineData(920)]
    public Task Rows_fit_narrow_and_wide_layout_with_long_names_metadata_and_theme_tokens(double width)=>NativeOverlayTests.Sta(()=>{
        string title=new('W',180);
        var chooser=Chooser((_,_)=>Task.FromResult(new LibraryPageDto(1,2,[Clip(1,title),Clip(2,"",double.NaN) with{Game="",CapturedAt=""}])));
        chooser.Resources["Fg1"]=Brushes.Black;chooser.Resources["Fg2"]=Brushes.DarkSlateGray;
        chooser.Resources["Sunken"]=Brushes.White;chooser.Resources["AccentTint"]=Brushes.LightBlue;
        var list=Find<ListBox>(chooser,"ProjectClipChoices");Arrange(chooser,width);
        var row=Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
        Assert.Contains(title,AutomationProperties.GetName(row));Assert.Contains("Fixture game",AutomationProperties.GetName(row));
        Assert.Contains("1:05",AutomationProperties.GetName(row));
        var other=Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(1));
        Assert.Contains("Untitled clip",AutomationProperties.GetName(other));Assert.Contains("Unknown game",AutomationProperties.GetName(other));
        Assert.Contains("Date unavailable",AutomationProperties.GetName(other));Assert.Contains("Duration unavailable",AutomationProperties.GetName(other));
        Assert.Same(Brushes.White,row.Background);row.IsSelected=true;Assert.Same(Brushes.LightBlue,row.Background);
        var texts=Children<TextBlock>(row).ToArray();Assert.Contains(texts,t=>t.Text==title&&t.TextTrimming==TextTrimming.CharacterEllipsis);
        Assert.All(texts,t=>Assert.True(t.ActualWidth<=list.ActualWidth));
        Assert.True(Find<TextBox>(chooser,"ProjectClipSearch").ActualWidth<=width);
        Assert.Equal(ScrollBarVisibility.Disabled,ScrollViewer.GetHorizontalScrollBarVisibility(list));
        var keyboard=new KeyEventArgs(Keyboard.PrimaryDevice,new DetachedKeySource(),0,Key.Space);
        // Raise a routed key on the row; no physical input or application window.
        keyboard.RoutedEvent=Keyboard.PreviewKeyDownEvent;row.RaiseEvent(keyboard);
        Assert.True(keyboard.Handled);Assert.False(row.IsSelected);
        return Task.CompletedTask;
    });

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
            Assert.Equal("2 tag(s) selected",Find<TextBlock>(rootView,"GalleryTagSelectedCount").Text);
            var tagSearch=Find<TextBox>(rootView,"GalleryTagSearch");
            tagSearch.Text="no-label-in-this-fixture";Arrange();
            Assert.Empty(Children<CheckBox>(rootView).Where(x=>AutomationProperties.GetAutomationId(x).StartsWith("GalleryTagChoice:")));
            Assert.Equal("2 tag(s) selected",Find<TextBlock>(rootView,"GalleryTagSelectedCount").Text);
            tagSearch.Text=suffix;Arrange();
            Assert.True(Find<CheckBox>(rootView,"GalleryTagChoice:"+ta.Id).IsChecked);
            Assert.True(Find<CheckBox>(rootView,"GalleryTagChoice:"+tb.Id).IsChecked);
            foreach(var size in new[]{(650d,420d),(1100d,600d)})
            {
                rootView.Measure(new Size(size.Item1,size.Item2));rootView.Arrange(new Rect(0,0,size.Item1,size.Item2));rootView.UpdateLayout();
                var header=Find<StackPanel>(rootView,"GalleryTagFilterHeader");
                var footer=Find<Border>(rootView,"GalleryTagFilterFooter");
                var scroll=Find<ScrollViewer>(rootView,"GalleryTagFilterBody");
                var apply=Find<Button>(rootView,"GalleryApplyTags");
                Rect Bounds(FrameworkElement element)=>element.TransformToAncestor(rootView).TransformBounds(new Rect(0,0,element.ActualWidth,element.ActualHeight));
                var headerBounds=Bounds(header);var footerBounds=Bounds(footer);var actionBounds=Bounds(apply);
                Assert.True(headerBounds.Height>0&&footerBounds.Height>0&&scroll.ActualHeight>0);
                Assert.True(footerBounds.Contains(actionBounds.TopLeft)&&footerBounds.Contains(actionBounds.BottomRight));
                Assert.InRange(footerBounds.Bottom,0,size.Item2-23);
                if(size.Item2==420)
                {
                    Assert.True(scroll.ScrollableHeight>0);scroll.ScrollToEnd();rootView.UpdateLayout();
                    Assert.True(scroll.VerticalOffset>0);
                    Assert.InRange(Math.Abs(Bounds(header).Y-headerBounds.Y),0,.1);
                    Assert.InRange(Math.Abs(Bounds(footer).Y-footerBounds.Y),0,.1);
                }
            }
            Arrange();
            Click(rootView,"GalleryApplyTags");
            await WaitFor(()=>Snapshot().Tags.Length==2&&Displayed().Length==0&&
                !(bool)typeof(NativeWindow).GetField("loading",flags)!.GetValue(window)!);
            Assert.Empty(await Matching());Arrange();
            Assert.Same(filterButton,Find<Button>(rootView,"GalleryTagFilter"));
            pending=Invoke("ShowGalleryTagFilterAsync");await Open(pending,"GalleryTagSearch");
            Check("GalleryTagMatchAll",false);
            Assert.Contains("at least one selected tag",Find<TextBlock>(rootView,"GalleryTagMatchMeaning").Text);
            Click(rootView,"GalleryApplyTags");await pending.WaitAsync(TimeSpan.FromSeconds(8));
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
