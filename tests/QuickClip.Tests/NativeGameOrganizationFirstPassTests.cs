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
            string a=Path.Combine(nested,"a.mp4"),b=Path.Combine(nested,"b.mp4"),c=Path.Combine(root,"c.mp4"),d=Path.Combine(alternate,"d.mp4");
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
                var button=Walk(side).OfType<Button>().Single(x=>AutomationProperties.GetAutomationId(x)==id);
                Assert.True(button.IsEnabled);
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                for(int i=0;i<150&&Get<bool>("loading");i++)await Task.Delay(20);
                Assert.False(Get<bool>("loading"));
                Assert.Equal(expected.Order(),Get<ClipDto[]>("clips").Select(x=>x.Title).Order());
            }
            await ClickFilter("Filtergame-id"+ga,"A","D");
            await ClickFilter("Filterfolder"+folder.Id.ToString("D"),"A");
            await ClickFilter("Filtergame-root"+ga,"D");
            await ClickFilter("Filtertag-definition"+ta.Id,"A");
            await ClickFilter("Filtergame-id"+gb,"B");
            await ClickFilter("Filtertag-definition"+tb.Id,"B");
            await ClickFilter("Filtergame-legacySame game","C");
            await ClickFilter("Filterreference"+shared.Id.ToString("D"),"A","B");
            var diskRoot=summary.NativeDiskFolders.Single(f=>f.ParentId==null);
            var diskGame=summary.NativeDiskFolders.Single(f=>f.Name=="Physical");
            var diskNested=summary.NativeDiskFolders.Single(f=>f.Name=="Nested");
            var diskAlternate=summary.NativeDiskFolders.Single(f=>f.Name=="Alternate");
            Assert.Equal(diskRoot.Id,diskGame.ParentId);Assert.Equal(diskGame.Id,diskNested.ParentId);
            Assert.Equal(4,diskRoot.Count);Assert.Equal(3,diskGame.Count);Assert.Equal(2,diskNested.Count);
            await ClickFilter("Filterdisk-folder"+diskRoot.Id,"A","B","C","D");
            await ClickFilter("Filterdisk-folder"+diskGame.Id,"A","B","D");
            var sort=Walk(side).OfType<Button>().Single(x=>AutomationProperties.GetAutomationId(x)=="SortDiskFolders");
            string[] OrderedChildren()=>Walk(side).OfType<Button>().Select(x=>AutomationProperties.GetAutomationId(x))
                .Where(x=>x=="Filterdisk-folder"+diskNested.Id||x=="Filterdisk-folder"+diskAlternate.Id).ToArray();
            Assert.Equal(["Filterdisk-folder"+diskAlternate.Id,"Filterdisk-folder"+diskNested.Id],OrderedChildren());
            sort.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(["Filterdisk-folder"+diskNested.Id,"Filterdisk-folder"+diskAlternate.Id],OrderedChildren());
            await ClickFilter("Filterdisk-folder"+diskNested.Id,"A","B");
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
