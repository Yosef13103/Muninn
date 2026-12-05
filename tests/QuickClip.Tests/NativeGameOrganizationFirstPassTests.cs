using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("Exclusive routing settings file")]
public sealed class NativeGameOrganizationFirstPassTests
{
    [Fact]
    public Task Native_save_location_rejects_escape_and_saves_only_the_physical_preference()=>NativeOverlayTests.Sta(async()=>
    {
        Assert.True(AppSettings.SaveDisabled);
        var temp = Directory.CreateTempSubdirectory("save-location-");
        var settings = AppSettings.Current;
        var old = (settings.ClipsFolder, settings.RecordingCollections);
        const string gameId = "steam:1281930", gameName = "tModLoader";
        var virtualFolder = Guid.NewGuid();
        settings.ClipsFolder = temp.FullName;
        settings.RecordingCollections = System.Collections.Immutable.ImmutableDictionary<string, GameCollectionPreference>.Empty
            .Add(gameId, new() { ManualCollection = virtualFolder });
        NativeWindow? window = null;
        try
        {
            window = new NativeWindow();
            var pending = window.EditGameSaveLocationAsync(gameId, gameName);
            var input = Find<TextBox>("GameSaveSubfolder");
            var submit = Find<Button>("SaveGameSaveLocation");
            Assert.False(submit.IsEnabled);
            Assert.True(Find<RadioButton>("DefaultGameSaveLocation").IsChecked);
            Assert.Equal("Clips / tModLoader", Find<TextBlock>("GameSaveLocationBreadcrumb").Text);
            Assert.NotNull(Find<ScrollViewer>("GameSaveLocationBody"));
            Find<RadioButton>("CustomGameSaveLocation").IsChecked = true;
            input.Text = @"..\escape";
            Assert.False(submit.IsEnabled);
            Assert.NotEmpty(Find<TextBlock>("GameSaveLocationError").Text);
            Assert.Empty(Find<TextBlock>("GameSaveLocationPreview").Text);
            Assert.Empty(Find<TextBlock>("GameSaveLocationBreadcrumb").Text);
            input.Text = @"Terraria\CON";
            Assert.False(submit.IsEnabled);
            Assert.NotEmpty(Find<TextBlock>("GameSaveLocationError").Text);
            input.Text = @"Terraria\tModLoader";
            Assert.True(submit.IsEnabled);
            Assert.Empty(Find<TextBlock>("GameSaveLocationError").Text);
            Assert.Equal("Clips / Terraria / tModLoader", Find<TextBlock>("GameSaveLocationBreadcrumb").Text);
            string destination = Path.Combine(temp.FullName, "Terraria", "tModLoader");
            Assert.Equal(destination, Find<TextBlock>("GameSaveLocationPreview").Text);
            Click(submit);
            Assert.True(await pending);
            Assert.False(Directory.Exists(destination));
            Assert.Equal(@"Terraria\tModLoader", settings.RecordingCollections[gameId].SaveSubfolder);

            pending = window.EditGameSaveLocationAsync(gameId, gameName);
            Assert.False(Find<Button>("SaveGameSaveLocation").IsEnabled);
            Click(Find<Button>("ResetGameSaveLocation"));
            Assert.Equal(Path.Combine(temp.FullName, gameName), Find<TextBlock>("GameSaveLocationPreview").Text);
            Click(Find<Button>("SaveGameSaveLocation"));
            Assert.True(await pending);
            var saved = AppSettings.Parse(settings.ToJson()).RecordingCollections[gameId];
            Assert.Null(saved.SaveSubfolder);
            Assert.Equal(virtualFolder, saved.ManualCollection);

            pending = window.EditGameSaveLocationAsync(gameId, gameName);
            Find<RadioButton>("CustomGameSaveLocation").IsChecked = true;
            Find<TextBox>("GameSaveSubfolder").Text = @"Terraria\Draft";
            var overlay = (NativeOverlaySession)typeof(NativeWindow).GetField("activeOverlay", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            Assert.False(overlay.RequestDismiss(false)); // Escape uses this same dismissal path.
            Assert.False(pending.IsCompleted);
            Assert.Equal(Visibility.Visible, Find<StackPanel>("GameSaveLocationDirtyGuard").Visibility);
            Click(Find<Button>("KeepEditingGameSaveLocation"));
            Assert.Equal(Visibility.Collapsed, Find<StackPanel>("GameSaveLocationDirtyGuard").Visibility);
            Click(Find<Button>("CancelGameSaveLocation"));
            Assert.False(pending.IsCompleted);
            Click(Find<Button>("DiscardGameSaveLocation"));
            Assert.False(await pending);
            Assert.Null(settings.RecordingCollections[gameId].SaveSubfolder);
            Assert.False(Directory.Exists(Path.Combine(temp.FullName, "Terraria", "Draft")));

            pending = window.EditGameSaveLocationAsync(gameId, gameName);
            Find<RadioButton>("CustomGameSaveLocation").IsChecked = true;
            settings.ClipsFolder = Path.Combine(temp.FullName, "ChangedRoot");
            Find<TextBox>("GameSaveSubfolder").Text = "Future";
            Assert.False(Find<Button>("SaveGameSaveLocation").IsEnabled);
            Assert.Contains("Clips folder changed", Find<TextBlock>("GameSaveLocationError").Text);
            Assert.Empty(Find<TextBlock>("GameSaveLocationBreadcrumb").Text);
            Click(Find<Button>("CancelGameSaveLocation"));
            Click(Find<Button>("DiscardGameSaveLocation"));
            Assert.False(await pending);
            Assert.Null(settings.RecordingCollections[gameId].SaveSubfolder);
            Assert.False(Directory.Exists(settings.ClipsFolder));
        }
        finally
        {
            if (window != null) typeof(NativeWindow).GetMethod("DisposeWindow", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
            (settings.ClipsFolder, settings.RecordingCollections) = old;
            temp.Delete(true);
        }

        T Find<T>(string id) where T : DependencyObject => Walk(window!).OfType<T>()
            .Single(item => AutomationProperties.GetAutomationId(item) == id);
        static IEnumerable<DependencyObject> Walk(DependencyObject root)
        {
            yield return root;
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                foreach (var item in Walk(child)) yield return item;
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    });

    [Fact]
    public Task Actual_gallery_game_branches_keep_identity_folders_tags_references_and_statistics()=>NativeOverlayTests.Sta(async()=>
    {
        Assert.True(AppSettings.SaveDisabled);
        var settings=AppSettings.Current;
        var old=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        var scratch=Directory.CreateTempSubdirectory("org-");
        NativeWindow? window=null;
        try
        {
            string root=scratch.CreateSubdirectory("clips").FullName;
            string physical=Directory.CreateDirectory(Path.Combine(root,"Physical")).FullName;
            string nested=Directory.CreateDirectory(Path.Combine(physical,"Nested")).FullName;
            string alternate=Directory.CreateDirectory(Path.Combine(physical,"Alternate")).FullName;
            string deep=Directory.CreateDirectory(Path.Combine(nested,"Calamity")).FullName;
            string a=Path.Combine(nested,"a.mp4"),b=Path.Combine(deep,"b.mp4"),c=Path.Combine(root,"c.mp4"),d=Path.Combine(alternate,"d.mp4");
            await MediaFixture.Run(["-f","lavfi","-i","testsrc2=size=160x90:rate=10","-t","1","-c:v","libx264","-threads","1",a]);
            foreach(string path in new[]{b,c,d})File.Copy(a,path);
            string ga="steam:987654611",gb="steam:987654612",suffix=Guid.NewGuid().ToString("N")[..8];
            ClipDetailsStore.Write(a,new ClipDetails(DateTimeOffset.UtcNow,"Same game","A"){GameId=ga,IsFavorite=true,Bookmarks=[new(.2,"Keep")]});
            ClipDetailsStore.Write(b,new ClipDetails(DateTimeOffset.UtcNow,"Same game","B"){GameId=gb});
            ClipDetailsStore.Write(c,new ClipDetails(DateTimeOffset.UtcNow,"Same game","C"));
            ClipDetailsStore.Write(d,new ClipDetails(DateTimeOffset.UtcNow,"Same game","D"){GameId=ga});
            var original=new[]{a,b,c,d}.ToDictionary(p=>p,p=>(MediaSource.Capture(p),SHA256.HashData(File.ReadAllBytes(p))));
            settings.ClipsFolder=root;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            window=new NativeWindow();
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
            T Get<T>(string name)=>(T)typeof(NativeWindow).GetField(name,flags)!.GetValue(window)!;
            void Set(string name,object value)=>typeof(NativeWindow).GetField(name,flags)!.SetValue(window,value);
            var session=Get<NativeLibrarySession>("session");
            var page=await session.PageAsync(0,"",true,false,"all","",default);
            var ca=page.Items.Single(x=>x.Title=="A");var cb=page.Items.Single(x=>x.Title=="B");
            var cc=page.Items.Single(x=>x.Title=="C");var cd=page.Items.Single(x=>x.Title=="D");
            var folder=await session.CreateCollectionAsync("Episode "+suffix,default,ga,"#60A5FA");
            var other=await session.CreateCollectionAsync(folder.Name,default,gb);
            var empty=await session.CreateCollectionAsync("Empty "+suffix,default,ga);
            var ta=await session.CreateTagAsync("Mode "+suffix,ga,default);
            var tb=await session.CreateTagAsync(ta.Name,gb,default);
            var shared=await session.CreateReferenceCollectionAsync("Together "+suffix,default);
            Assert.Equal(1,await session.AssignGameFolderAsync([ca.Id],folder,false,default));
            Assert.Equal(1,await session.AssignGameFolderAsync([cb.Id],other,false,default));
            Assert.Equal(1,await session.ApplyTagDefinitionAsync([ca.Id],ta,true,default));
            Assert.Equal(1,await session.ApplyTagDefinitionAsync([cb.Id],tb,true,default));
            Assert.Equal(2,await session.AssignReferenceCollectionAsync([ca.Id,cb.Id],shared,true,default));
            await Assert.ThrowsAsync<LibraryConflictException>(()=>session.AssignGameFolderAsync([cc.Id],folder,false,default));
            var summary=await session.SummaryAsync(default);
            Assert.Equal(3,summary.NativeGames.Length);
            var group=summary.NativeGames.Single(x=>x.GameId==ga);
            Assert.Equal(2,group.Count);Assert.Equal(1,group.RootCount);
            Assert.Equal(0,group.Folders.Single(x=>x.Id==empty.Id.ToString("D")).Count);
            Assert.Equal(ta.Id,Assert.Single(group.Tags).Id);
            Assert.Equal(tb.Id,Assert.Single(summary.NativeGames.Single(x=>x.GameId==gb).Tags).Id);
            Assert.Equal(3,summary.NativeGames.Select(x=>NativeWindow.GameOrganizationLabel(x,summary.NativeGames)).Distinct().Count());
            Set("libraryReady",true);
            await (Task)typeof(NativeWindow).GetMethod("RefreshAsync",flags)!.Invoke(window,[true,false,false])!;
            var side=(Panel)window.FindName("SideItems");
            IEnumerable<DependencyObject> Walk(DependencyObject root)
            {
                yield return root;
                foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                    foreach(var item in Walk(child))yield return item;
            }
            async Task ClickFilter(string id,params string[] expected)
            {
                foreach(var section in side.Children.OfType<NativeShellSection>())
                    if(!section.Expanded){section.Header.IsChecked=true;section.Header.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));}
                var button=Walk(side).OfType<Button>().SingleOrDefault(x=>AutomationProperties.GetAutomationId(x)==id);
                if(button==null)
                {
                    var gallery=(ItemsControl)window.FindName("GalleryList");
                    var overview=gallery.Items.OfType<NativeGalleryRow>().Single(r=>r.Kind=="folder-overview");
                    button=Walk(window.RenderRow(overview)).OfType<Button>().Single(x=>AutomationProperties.GetAutomationId(x)==id);
                }
                Assert.True(button.IsEnabled);
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                for(int i=0;i<150&&Get<bool>("loading");i++)await Task.Delay(20);
                Assert.False(Get<bool>("loading"));
                Assert.Equal(expected.Order(),Get<ClipDto[]>("clips").Select(x=>x.Title).Order());
            }
            var physicalParent=summary.NativeDiskFolders.Single(f=>f.Name=="Physical");
            await ClickFilter("Filterphysical-folder"+physicalParent.Id,"A","B","D");
            Assert.DoesNotContain(Walk(side).OfType<Button>(),x=>AutomationProperties.GetAutomationId(x)=="Filtergame-id"+ga);
            await ClickFilter("FolderIdentity:"+ga,"A","D");
            await ClickFilter("Filterfolder"+folder.Id.ToString("D"),"A");
            await ClickFilter("Filtergame-root"+ga,"D");
            await ClickFilter("Filtertag-definition"+ta.Id,"A");
            await ClickFilter("Filterphysical-folder"+physicalParent.Id,"A","B","D");
            await ClickFilter("FolderIdentity:"+gb,"B");
            await ClickFilter("Filtertag-definition"+tb.Id,"B");
            await ClickFilter("Filterunfoldered-legacySame game","C");
            await ClickFilter("Filterreference"+shared.Id.ToString("D"),"A","B");
            var diskRoot=summary.NativeDiskFolders.Single(f=>f.ParentId==null);
            var diskGame=summary.NativeDiskFolders.Single(f=>f.Name=="Physical");
            var diskNested=summary.NativeDiskFolders.Single(f=>f.Name=="Nested");
            var diskAlternate=summary.NativeDiskFolders.Single(f=>f.Name=="Alternate");
            Assert.Equal(diskRoot.Id,diskGame.ParentId);Assert.Equal(diskGame.Id,diskNested.ParentId);
            Assert.Equal(4,diskRoot.Count);Assert.Equal(3,diskGame.Count);Assert.Equal(2,diskNested.Count);
            var calamity=summary.NativeDiskFolders.Single(f=>f.Name=="Calamity");
            Assert.Equal(diskNested.Id,calamity.ParentId);Assert.Equal(1,calamity.Count);
            await ClickFilter("Filterphysical-folder"+diskGame.Id,"A","B","D");
            await ClickFilter("Filterphysical-folder"+diskNested.Id,"A","B");
            await ClickFilter("Filterphysical-folder"+calamity.Id,"B");
            Assert.Equal("Physical / Nested / Calamity",Get<string>("filterLabel"));
            Assert.Throws<ArgumentException>(()=>NativeLibrarySession.CreatePageQuery(0,"",true,false,"physical-folder",nested));
            await ClickFilter("Filterdisk-folder"+diskRoot.Id,"A","B","C","D");
            await ClickFilter("FolderChild:"+diskGame.Id,"A","B","D");
            var sort=Walk(side).OfType<Button>().Single(x=>AutomationProperties.GetAutomationId(x)=="SortLibraryGames");
            string[] OrderedChildren()=>Walk(side).OfType<Button>().Select(x=>AutomationProperties.GetAutomationId(x))
                .Where(x=>x=="Filterphysical-folder"+diskNested.Id||x=="Filterphysical-folder"+diskAlternate.Id).ToArray();
            Assert.Equal(["Filterphysical-folder"+diskAlternate.Id,"Filterphysical-folder"+diskNested.Id],OrderedChildren());
            sort.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(["Filterphysical-folder"+diskNested.Id,"Filterphysical-folder"+diskAlternate.Id],OrderedChildren());
            await ClickFilter("FolderChild:"+diskNested.Id,"A","B");
            Assert.Throws<ArgumentException>(()=>NativeLibrarySession.CreatePageQuery(0,"",true,false,"disk-folder",root));
            var exact=await session.GameStatisticsAsync(ga,true,default);
            var legacy=await session.GameStatisticsAsync("Same game",false,default,true);
            Assert.Equal(2,exact.Count);Assert.Equal(original[a].Item1.Stamp.Bytes+original[d].Item1.Stamp.Bytes,exact.UniqueBytes);
            Assert.Equal(1,legacy.Count);Assert.Equal(original[c].Item1.Stamp.Bytes,legacy.UniqueBytes);
            // Manual correction between game-local folders and explicit unknown
            // association are metadata-only, with reference membership intact.
            Assert.Equal(1,await session.AssignGameFolderAsync([ca.Id],empty,false,default));
            Assert.Equal(1,await session.AssignGameFolderAsync([cc.Id],folder,true,default));
            using var reopened=new NativeLibrarySession();
            Assert.Equal("C",Assert.Single((await reopened.PageAsync(0,"",true,false,"folder",folder.Id.ToString("D"),default)).Items).Title);
            Assert.Equal("A",Assert.Single((await reopened.PageAsync(0,"",true,false,"folder",empty.Id.ToString("D"),default)).Items).Title);
            Assert.Equal(2,(await reopened.PageAsync(0,"",true,false,"reference",shared.Id.ToString("D"),default)).Total);
            Assert.Empty((await reopened.PageAsync(0,"",true,false,"game-legacy","Same game",default)).Items);
            var metadata=await PersonalLibrary.Current.ReadAsync(a);
            Assert.True(metadata!.IsFavorite);Assert.Equal("Keep",Assert.Single(metadata.Bookmarks).Label);
            foreach(var (path,pair) in original){Assert.Equal(pair.Item1,MediaSource.Capture(path));Assert.Equal(pair.Item2,SHA256.HashData(File.ReadAllBytes(path)));}
        }
        finally
        {
            if(window!=null)typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=old;
            scratch.Delete(true);
        }
    });
}
