using QuickClip.NativeUi;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickClip.Themes;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class NativeResponsiveWaveTests
{
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    private static void Call(NativeWindow w,string method,params object[] args)=>typeof(NativeWindow).GetMethod(method,Private)!.Invoke(w,args);
    private static void Field(NativeWindow w,string name,object? value)=>typeof(NativeWindow).GetField(name,Private)!.SetValue(w,value);

    // Geometry-only seam: model the actual loaded prefix and projected
    // total without scanning or mapping a million real recordings.
    // Ordered holds placeholders solely for its length; these tests never
    // invoke a continuation or access its members.
    private static void SeedContinuation(NativeWindow w,int total,int loaded)
    {
        var ordered=new QuickClip.Gallery.ClipItem[total];
        var dtos=Enumerable.Range(0,loaded).Select(i=>new QuickClip.Web.ClipDto(
            "m_"+i.ToString("x32"),"Clip "+i,"Fixture","2026-12-05T00:00:00Z",1,42,false,false,[],null)).ToArray();
        Field(w,"total",total);Field(w,"offset",Math.Max(0,loaded-QuickClip.Web.LibraryPageQuery.MaxLimit));
        Field(w,"clips",dtos);
        Field(w,"galleryWindow",new QuickClip.Web.NativeGalleryWindow(new QuickClip.Web.LibrarySnapshot(ordered,1),
            new QuickClip.Web.LibraryPageQuery(0,QuickClip.Web.LibraryPageQuery.MaxLimit,"",true,false),[],ordered,loaded,dtos));
    }
    private static IEnumerable<T> Tree<T>(DependencyObject node) where T:DependencyObject
    {
        if(node is T t)yield return t;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            foreach(var child in Tree<T>(VisualTreeHelper.GetChild(node,i)))yield return child;
    }
    private static T Find<T>(DependencyObject node,string id) where T:FrameworkElement=>Tree<T>(node).First(e=>AutomationProperties.GetAutomationId(e)==id);
    private static Rect Bounds(FrameworkElement e,Visual root)=>e.TransformToAncestor(root).TransformBounds(new Rect(0,0,e.ActualWidth,e.ActualHeight));
    private static void Arrange(FrameworkElement root,double width,double height)
    {root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();}
    private static void Capture(FrameworkElement root,string file)
    {
        if(Environment.GetEnvironmentVariable("MUNINN_ENG_SCREENSHOTS") is not {Length:>0} path)return;
        var bounds=root.LayoutTransform.TransformBounds(new Rect(0,0,root.ActualWidth,root.ActualHeight));
        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(bounds.Width),(int)Math.Ceiling(bounds.Height),96,96,PixelFormats.Pbgra32);
        bitmap.Render(root);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output=System.IO.File.Create(System.IO.Path.Combine(path,file));encoder.Save(output);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(300)]
    public Task Gallery_selection_uses_one_compact_action_row_and_preserves_bulk_limits(int count)=>NativeOverlayTests.Sta(()=>{
        var window=new NativeWindow();
        try
        {
            var root=(FrameworkElement)window.Content;
            var top=(Panel)window.FindName("GalleryActions");
            var bottom=(Panel)window.FindName("SelectionActions");
            var bar=(FrameworkElement)window.FindName("SelectionBar");
            Field(window,"libraryReady",true);
            Field(window,"loading",false);
            SeedContinuation(window,400,350);
            var selected=(HashSet<string>)typeof(NativeWindow).GetField("selection",Private)!.GetValue(window)!;
            selected.UnionWith(Enumerable.Range(0,count).Select(i=>"m_"+i.ToString("x32")));
            Field(window,"selectMode",true);
            Call(window,"BuildHeader");Call(window,"UpdateGallerySelection");
            foreach(var width in new[]{692d,900d,1440d})
            {
                Arrange(root,width,620);
                Assert.Equal(Visibility.Visible,bar.Visibility);
                Assert.Equal(Visibility.Collapsed,Find<Button>(top,"ImportClip").Visibility);
                Assert.Equal(Visibility.Collapsed,Find<Button>(top,"FindLibraryOverlaps").Visibility);
                var done=Find<Button>(top,"SelectMode");
                Assert.Equal("Done",AutomationProperties.GetName(done));
                Assert.Equal(Visibility.Collapsed,((Border)typeof(NativeWindow).GetField("gallerySizeSelector",Private)!.GetValue(window)!).Visibility);
                var filter=Find<Button>(top,"GalleryTagFilter");
                Assert.True(Math.Abs(Bounds(done,top).Y-Bounds(filter,top).Y)<=2,$"Selection tools wrapped at {width} DIPs.");
                var buttons=bottom.Children.OfType<Button>().ToArray();
                Assert.Equal(count<=256?4:3,buttons.Length);
                Assert.All(buttons,b=>Assert.True(Math.Abs(Bounds(b,bar).Y-Bounds(buttons[0],bar).Y)<=2,
                    $"{width} DIPs, {count} selected: {AutomationProperties.GetName(b)} drifted from the action row; {Bounds(b,bar)}."));
                Capture(root,$"selection-{count}-{width}.png");
                Assert.Equal($"{count} selected",bottom.Children.OfType<TextBlock>().First().Text);
                var more=Find<Button>(bottom,"SelectedClipMore");
                Assert.Equal("More selected clip actions",AutomationProperties.GetName(more));
                var menu=window.PrepareSelectedClipMenu(more);
                var labels=menu.Items.OfType<MenuItem>().Select(i=>AutomationProperties.GetName(i)).ToArray();
                Assert.Contains("Add to favorites",labels);
                Assert.Contains("Remove from favorites",labels);
                Assert.Contains("Manage cross-game collections",labels);
                Assert.Contains("Select loaded clips",labels);
                Assert.Equal(count<=32,labels.Contains("Copy selected clips to folder"));
                Assert.Equal(count<=128,labels.Contains("Find overlaps"));
                Assert.Equal(count<=256,buttons.Any(b=>AutomationProperties.GetAutomationId(b)=="TrashSelected"));
                window.CloseGalleryMenu();
            }
            selected.Clear();Field(window,"selectMode",false);Call(window,"UpdateGallerySelection");Arrange(root,900,620);
            Assert.Equal(Visibility.Collapsed,bar.Visibility);
            Assert.Equal(Visibility.Visible,Find<Button>(top,"ImportClip").Visibility);
            Assert.Equal(Visibility.Visible,Find<Button>(top,"FindLibraryOverlaps").Visibility);
            Assert.Equal("Select",AutomationProperties.GetName(Find<Button>(top,"SelectMode")));
            Assert.Equal(Visibility.Visible,((Border)typeof(NativeWindow).GetField("gallerySizeSelector",Private)!.GetValue(window)!).Visibility);
        }
        finally{Call(window,"DisposeWindow");}
        return Task.CompletedTask;
    });

    [Fact]
    public Task Gallery_header_preserves_controls_across_counts_no_results_and_rapid_resize()=>NativeOverlayTests.Sta(()=>{
        var window=new NativeWindow();
        try
        {
            var root=(FrameworkElement)window.Content;
            var actions=(Panel)window.FindName("GalleryActions");
            var heading=(Panel)window.FindName("Heading");
            Field(window,"libraryReady",true);
            Field(window,"loading",false);
            Field(window,"total",123);
            Call(window,"BuildHeader");
            Arrange(root,1440,900);
            var original=actions.Children.Cast<UIElement>().ToArray();
            var headingOriginal=heading.Children.Cast<UIElement>().ToArray();
            var import=Find<Button>(actions,"ImportClip");
            var overlap=Find<Button>(actions,"FindLibraryOverlaps");
            var seen=Find<Button>(actions,"MarkAllNewSeen");
            var favorite=Find<Button>(actions,"FavoritesOnly");
            Assert.True(actions.Children.IndexOf(seen)<actions.Children.IndexOf(overlap));
            Assert.True(actions.Children.IndexOf(overlap)<actions.Children.IndexOf(favorite));
            Assert.DoesNotContain(Tree<Button>((Panel)window.FindName("SideItems")),
                button=>AutomationProperties.GetAutomationId(button)=="FindLibraryOverlaps");
            System.Windows.Input.FocusManager.SetFocusedElement(window,import);
            foreach(var width in new[]{1440d,1100,900,692,832,1101,1440})
            {
                Field(window,"total",width<1000?0:123);
                Field(window,"filterLabel","An exceptionally long game library title");
                Call(window,"BuildHeader");
                Arrange(root,width,620);
                Assert.Equal(original,actions.Children.Cast<UIElement>().ToArray());
                Assert.Equal(headingOriginal,heading.Children.Cast<UIElement>().ToArray());
                Assert.Same(import,Find<Button>(actions,"ImportClip"));
                Assert.Same(import,System.Windows.Input.FocusManager.GetFocusedElement(window));
                var header=(FrameworkElement)window.FindName("GalleryHeader");
                Assert.True(Bounds(actions,header).Right<=header.ActualWidth+1);
                var geometry=$"width={width}; header={header.ActualWidth}; heading={Bounds(heading,header)}; headingSlot={System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(heading)}; headingDesired={heading.DesiredSize}; headingClip={VisualTreeHelper.GetClip(heading)?.Bounds}; actions={Bounds(actions,header)}; actionsSlot={System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(actions)}; actionsDesired={actions.DesiredSize}; actionsClip={VisualTreeHelper.GetClip(actions)?.Bounds}";
                var hb=Bounds(heading,header);var ab=Bounds(actions,header);
                Assert.True(hb.Right<=ab.Left+1||hb.Bottom<=ab.Top+1,geometry);
                AssertHeaderGeometry(header,heading,actions,$"original width={width}");
                Capture(root,$"responsive-gallery-{width}.png");
            }
        }
        finally{Call(window,"DisposeWindow");}
        return Task.CompletedTask;
    });

    private static void AssertHeaderGeometry(FrameworkElement header,Panel heading,Panel actions,string tag)
    {
        var hb=Bounds(heading,header);var ab=Bounds(actions,header);
        string Describe(FrameworkElement item)=>$"{AutomationProperties.GetAutomationId(item)}:{Bounds(item,header)} slot={System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(item)} clip={VisualTreeHelper.GetClip(item)?.Bounds}";
        var diagnosis=$"{tag}; header={header.ActualWidth}x{header.ActualHeight}; {Describe(heading)}; {Describe(actions)}";
        Assert.True(hb.Right<=header.ActualWidth+1,diagnosis);
        Assert.True(ab.Right<=header.ActualWidth+1,diagnosis);
        Assert.True(hb.Bottom<=header.ActualHeight+1&&ab.Bottom<=header.ActualHeight+1,diagnosis);
        // Both side-by-side and stacked header rows must remain disjoint.
        // Check containment, clipping, focus and minimum actionable sizes.
        var intersection=Rect.Intersect(hb,ab);
        Assert.True(intersection.IsEmpty||intersection.Width<=1||intersection.Height<=1,diagnosis);
        foreach(var panel in new[]{heading,actions})
        foreach(var child in panel.Children.OfType<FrameworkElement>().Where(c=>c.Visibility==Visibility.Visible))
        {
            var cb=Bounds(child,header);var pb=Bounds(panel,header);
            Assert.True(cb.Left>=pb.Left-1&&cb.Right<=pb.Right+1&&cb.Top>=pb.Top-1&&cb.Bottom<=pb.Bottom+1,diagnosis+"; "+Describe(child));
            var clip=VisualTreeHelper.GetClip(child)?.Bounds;
            Assert.True(clip==null||(clip.Value.Width>=child.ActualWidth-1&&clip.Value.Height>=child.ActualHeight-1),diagnosis+"; clipped "+Describe(child));
        }
        var count=Find<TextBlock>(heading,"GalleryCount");
        var text=new TextBlock{Text=count.Text,FontFamily=count.FontFamily,FontSize=count.FontSize,FontWeight=count.FontWeight,FontStyle=count.FontStyle};
        text.Measure(new Size(double.PositiveInfinity,40));
        Assert.True(count.ActualWidth>=text.DesiredSize.Width-1,diagnosis+"; count "+Describe(count));
        var title=Find<TextBlock>(heading,"GalleryTitle");
        Assert.True(title.ActualWidth>=24,diagnosis+"; title "+Describe(title));
        Assert.Equal(TextTrimming.CharacterEllipsis,title.TextTrimming);
        Assert.True(Bounds(title,header).Right<=Bounds(count,header).Left+1,diagnosis+"; title/count collision");
        Assert.Equal(title.Text,AutomationProperties.GetName(title));
        Assert.Equal(count.Text,AutomationProperties.GetName(count));
        var workspace=Assert.IsType<Grid>(header.Parent);
        Assert.True(Math.Abs(workspace.RowDefinitions[0].ActualHeight-header.ActualHeight)<=1,diagnosis+"; wrong workspace row");
        if(hb.Bottom<=ab.Top+1)Assert.True(header.ActualHeight>52,diagnosis+"; stacked row not reserved");
        else Assert.InRange(header.ActualHeight,51,53);
        var visibleButtons=Tree<Button>(actions).Where(b=>b.Visibility==Visibility.Visible&&b.ActualWidth>0&&b.ActualHeight>0).ToArray();
        foreach(var b in visibleButtons)
        {
            var brect=Bounds(b,header);
            Assert.True(brect.Width>=24&&brect.Height>=24,diagnosis+"; undersized "+Describe(b));
            Assert.True(brect.Left>=ab.Left-1&&brect.Right<=ab.Right+1&&brect.Top>=ab.Top-1&&brect.Bottom<=ab.Bottom+1,diagnosis+"; action outside "+Describe(b));
            // Only enabled buttons participate in WPF input; rendered hit test
            // on the disconnected tree is not an OS pointer event.
            if(b.IsEnabled)
            {
                var hit=VisualTreeHelper.HitTest(header,new Point(brect.X+brect.Width/2,brect.Y+brect.Height/2))?.VisualHit;
                while(hit!=null&&!ReferenceEquals(hit,b))hit=VisualTreeHelper.GetParent(hit);
                Assert.Same(b,hit);
            }
        }
        for(int i=0;i<visibleButtons.Length;i++)
        for(int j=i+1;j<visibleButtons.Length;j++)
        {
            var overlap=Rect.Intersect(Bounds(visibleButtons[i],header),Bounds(visibleButtons[j],header));
            Assert.True(overlap.IsEmpty||overlap.Width<=1||overlap.Height<=1,diagnosis+"; action overlap "+Describe(visibleButtons[i])+" / "+Describe(visibleButtons[j]));
        }
        if(Environment.GetEnvironmentVariable("MUNINN_ENG_SCREENSHOTS") is {Length:>0} evidence)
            System.IO.File.AppendAllText(System.IO.Path.Combine(evidence,"header-geometry.txt"),diagnosis+Environment.NewLine);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.15)]
    [InlineData(1.3)]
    public Task Gallery_header_allocates_real_slots_with_drawer_continuation_cancel_and_scale(double scale)=>NativeOverlayTests.Sta(()=>{
        var window=new NativeWindow();
        try
        {
            var root=(FrameworkElement)window.Content;
            var header=(FrameworkElement)window.FindName("GalleryHeader");
            var heading=(Panel)window.FindName("Heading");
            var actions=(Panel)window.FindName("GalleryActions");
            Field(window,"libraryReady",true);Field(window,"loading",false);
            Field(window,"filterLabel","An exceptionally long game library title with more text");
            SeedContinuation(window,1234567,200);
            Field(window,"libraryMutation",true);
            Call(window,"SetRecoveryBusy",true);Call(window,"BuildHeader");
            var original=actions.Children.Cast<UIElement>().ToArray();
            var identity=heading.Children.Cast<UIElement>().ToArray();
            foreach(bool drawer in new[]{false,true})
            {
                Field(window,"drawer",drawer);
                foreach(var physical in new[]{1440d,1100,900,960,900,1440})
                {
                    window.Width=physical;window.Height=620;
                    Call(window,"SetScale",scale);
                    // root layout transform simulates interface scale; no HWND.
                    Arrange(root,physical,620);
                    Assert.Equal(original,actions.Children.Cast<UIElement>().ToArray());
                    Assert.Equal(identity,heading.Children.Cast<UIElement>().ToArray());
                    Assert.Equal(Visibility.Visible,Find<Button>(actions,"CancelLibraryRecovery").Visibility);
                    var more=Find<Button>(actions,"LoadMoreGallery");
                    Assert.Equal(Visibility.Collapsed,more.Visibility);
                    Assert.False(more.IsEnabled);
                    Assert.Equal($"200 / {1234567:N0} clips",Find<TextBlock>(heading,"GalleryCount").Text);
                    Assert.DoesNotContain(Tree<Button>(actions),b=>AutomationProperties.GetAutomationId(b)=="Previouspage");
                    AssertHeaderGeometry(header,heading,actions,$"scale={scale} drawer={drawer} physical={physical}");
                    if(physical==900)Capture(root,$"gallery-{scale}-{drawer}-{physical}.png");
                }
            }
            Field(window,"libraryMutation",false);Call(window,"SetRecoveryBusy",false);
            Field(window,"galleryAppendFailed",true);Call(window,"BuildHeader");Arrange(root,900,620);
            var retry=Find<Button>(actions,"LoadMoreGallery");
            Assert.True(retry.IsEnabled);Assert.Equal("Retry loading",AutomationProperties.GetName(retry));
            AssertHeaderGeometry(header,heading,actions,$"scale={scale} retry");
            Field(window,"galleryAppendFailed",false);SeedContinuation(window,0,0);Call(window,"BuildHeader");
            Arrange(root,900,620);
            Assert.Equal("0 clips",Find<TextBlock>(heading,"GalleryCount").Text);
            Assert.Equal(Visibility.Collapsed,Find<Button>(actions,"CancelLibraryRecovery").Visibility);
            Assert.Equal(Visibility.Collapsed,Find<Button>(actions,"LoadMoreGallery").Visibility);
            AssertHeaderGeometry(header,heading,actions,$"scale={scale} zero");
        }
        finally{Call(window,"DisposeWindow");}
        return Task.CompletedTask;
    });

    [Fact]
    public Task Gallery_header_restores_same_children_after_workspace_detach_seams()=>NativeOverlayTests.Sta(async()=>{
        var window=new NativeWindow();
        try
        {
            var root=(FrameworkElement)window.Content;
            var heading=(Panel)window.FindName("Heading");
            var actions=(Panel)window.FindName("GalleryActions");
            var header=(FrameworkElement)window.FindName("GalleryHeader");
            Field(window,"libraryReady",true);Field(window,"loading",false);
            SeedContinuation(window,234,200);Field(window,"newest",false);
            Field(window,"favoritesOnly",true);Field(window,"selectMode",true);
            Call(window,"SetRecoveryBusy",true);Call(window,"BuildHeader");Arrange(root,1440,900);
            var original=actions.Children.Cast<UIElement>().ToArray();
            var identity=heading.Children.Cast<UIElement>().ToArray();
            var sort=Find<Button>(actions,"Sort");
            var cancel=Find<Button>(actions,"CancelLibraryRecovery");
            var favorite=Find<Button>(actions,"FavoritesOnly");
            var select=Find<Button>(actions,"SelectMode");
            var size=Find<Button>(actions,"SizeM");
            foreach(var target in new[]{"Editor","Settings","Games","Recently Deleted"})
            {
                if(target=="Settings")
                {
                    // Exercise actual headless workspace construction (existing
                    // Settings tests use this same isolated, non-HWND path).
                    await (Task)typeof(NativeWindow).GetMethod("ShowNativeWorkspaceAsync",Private)!.Invoke(window,[target])!;
                }
                else
                {
                    // The two real cross-workspace clear sites are in Media and
                    // Workspaces. Reproduce the exact seam without media/scan.
                    Field(window,"page",target);
                    heading.Children.Clear();actions.Children.Clear();
                    if(target!="Editor")heading.Children.Add(new TextBlock{Text=target});
                    header.Visibility=target=="Recently Deleted"?Visibility.Visible:Visibility.Collapsed;
                    Call(window,"ApplyViewport",false);
                }
                Assert.DoesNotContain(sort,actions.Children.Cast<UIElement>());
                Assert.Equal(new GridLength(52),((Grid)window.FindName("Workspace")).RowDefinitions[0].Height);
                Assert.DoesNotContain(identity[0],heading.Children.Cast<UIElement>());
                // ReturnToLibrary's synchronous seam before its service query.
                Call(window,"StopDiscoveryView");Field(window,"page","Clips");
                var other=(ContentControl)window.FindName("OtherWorkspace");other.Content=null;other.Visibility=Visibility.Collapsed;
                ((FrameworkElement)window.FindName("GalleryList")).Visibility=Visibility.Visible;
                Call(window,"ApplyViewport",false);Arrange(root,1440,900);
                Assert.Equal(original,actions.Children.Cast<UIElement>().ToArray());
                Assert.Equal(identity,heading.Children.Cast<UIElement>().ToArray());
                Assert.Same(sort,Find<Button>(actions,"Sort"));Assert.Same(cancel,Find<Button>(actions,"CancelLibraryRecovery"));
                Assert.Same(size,Find<Button>(actions,"SizeM"));
                Assert.Equal("Oldest",AutomationProperties.GetName(sort));
                Assert.Equal("Selected",AutomationProperties.GetItemStatus(favorite));
                Assert.Equal("Selection mode on",AutomationProperties.GetItemStatus(select));
                Assert.Equal(Visibility.Visible,cancel.Visibility);
                Assert.Equal("200 / 234 clips",Find<TextBlock>(heading,"GalleryCount").Text);
                Assert.Equal(Visibility.Collapsed,Find<Button>(actions,"LoadMoreGallery").Visibility);
                AssertHeaderGeometry(header,heading,actions,target+" return");
            }
            Field(window,"loading",true);Call(window,"BuildHeader");Assert.Equal("Loading\u2026",Find<TextBlock>(heading,"GalleryCount").Text);
            Field(window,"loading",false);Field(window,"backgroundGalleryRefresh",true);Call(window,"BuildHeader");Assert.Equal("Refreshing\u2026",Find<TextBlock>(heading,"GalleryCount").Text);
            Field(window,"backgroundGalleryRefresh",false);SeedContinuation(window,0,0);Call(window,"BuildHeader");
            Assert.Equal("0 clips",Find<TextBlock>(heading,"GalleryCount").Text);
            Assert.Equal(original,actions.Children.Cast<UIElement>().ToArray());
        }
        finally{Call(window,"DisposeWindow");}
    });

    [Fact]
    public Task Empty_index_find_overlaps_and_workspace_return_preserve_real_gallery_controls()=>NativeOverlayTests.Sta(async()=>{
        // The strict runner supplies an isolated Personal profile and short
        // contained TEMP. Never inspect an owner library or change saved settings.
        Assert.True(AppSettings.SaveDisabled);
        Assert.Equal("1",Environment.GetEnvironmentVariable("QUICKCLIP_CI"));
        var profile=Environment.GetEnvironmentVariable("QUICKCLIP_PERSONAL_DATA_DIR");
        Assert.False(string.IsNullOrWhiteSpace(profile));
        var dir=System.IO.Directory.CreateTempSubdirectory("muninn-header-empty-");
        var settings=AppSettings.Current;
        var previous=(settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex);
        NativeWindow? window=null;
        try
        {
            settings.ClipsFolder=dir.FullName;settings.AdditionalClipSources=[];settings.LibraryExclusions=[];settings.EnableLibraryIndex=true;
            window=new NativeWindow();Field(window,"libraryReady",true);
            var root=(FrameworkElement)window.Content;
            var heading=(Panel)window.FindName("Heading");
            var actions=(Panel)window.FindName("GalleryActions");
            await window.RefreshAsync(true);
            Arrange(root,1440,900);
            Assert.Equal("0 clips",Find<TextBlock>(heading,"GalleryCount").Text);
            Assert.Equal("",typeof(NativeWindow).GetField("error",Private)!.GetValue(window));
            var buttons=actions.Children.Cast<UIElement>().ToArray();
            var identity=heading.Children.Cast<UIElement>().ToArray();
            var rows=((ListBox)window.FindName("GalleryList")).ItemsSource;
            // Real service path over an empty contained index; it must not
            // publish a mutation or replace the rows/header.
            await (Task)typeof(NativeWindow).GetMethod("FindOverlapsAsync",Private)!.Invoke(window,new object?[]{null})!;
            Assert.Contains(ShellActivityHistory.Current.Snapshot(),e=>e.Title.Contains("No verified overlapping replay footage found"));
            Assert.Equal(Visibility.Collapsed,((FrameworkElement)window.FindName("Toast")).Visibility);
            Assert.Same(rows,((ListBox)window.FindName("GalleryList")).ItemsSource);
            Assert.Equal(buttons,actions.Children.Cast<UIElement>().ToArray());
            Assert.Equal(identity,heading.Children.Cast<UIElement>().ToArray());
            foreach(var target in new[]{"Settings","Recently Deleted"})
            {
                await (Task)typeof(NativeWindow).GetMethod("ShowNativeWorkspaceAsync",Private)!.Invoke(window,[target])!;
                Assert.DoesNotContain(buttons[0],actions.Children.Cast<UIElement>());
                await (Task)typeof(NativeWindow).GetMethod("ReturnToLibraryAsync",Private)!.Invoke(window,null)!;
                Arrange(root,1440,900);
                Assert.Equal(buttons,actions.Children.Cast<UIElement>().ToArray());
                Assert.Equal(identity,heading.Children.Cast<UIElement>().ToArray());
                Assert.Equal("0 clips",Find<TextBlock>(heading,"GalleryCount").Text);
                Assert.Equal("",typeof(NativeWindow).GetField("error",Private)!.GetValue(window));
            }
        }
        finally
        {
            if(window!=null)Call(window,"DisposeWindow");
            (settings.ClipsFolder,settings.AdditionalClipSources,settings.LibraryExclusions,settings.EnableLibraryIndex)=previous;
            dir.Delete(true);
        }
    });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    [InlineData("Onyx")]
    [InlineData("Custom")]
    public Task Default_action_search_and_dropdown_surfaces_are_visible_in_live_theme_resources(string theme)=>NativeOverlayTests.Sta(()=>{
        var window=new NativeWindow();
        try
        {
            if(theme=="Custom")
            {
                var document=new ThemeDocument("Fixture",ThemePalette.Get(ThemeChoice.Slate));
                foreach(var (key,brush) in NativeThemePreferences.BrushesFor(document))window.Resources[key]=brush;
            }
            else Call(window,"SetTheme",theme);
            var root=(FrameworkElement)window.Content;Arrange(root,1440,900);
            var actions=(Panel)window.FindName("GalleryActions");
            var import=Find<Button>(actions,"ImportClip");
            var search=(Border)window.FindName("SearchChrome");
            Assert.False(import.IsMouseOver);Assert.False(search.IsMouseOver);
            Assert.True(import.BorderThickness.Left>=1);
            Assert.True(search.BorderThickness.Left>=1);
            Assert.True(((SolidColorBrush)search.BorderBrush).Color.A>0);
            var sample=new StackPanel{Background=(Brush)window.FindResource("Panel")};
            sample.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Muninn;component/NativeUi/Design.xaml",UriKind.Relative)});
            foreach(var key in new[]{"Frame","Panel","Raised","Raised2","Sunken","Line","Line2","Fg1","Fg2","Fg3","Accent","OnAccent","AccentFg"})
                sample.Resources[key]=window.FindResource(key);
            var button=new Button{Content="Secondary",Style=(Style)sample.FindResource("TextActionButton")};
            var combo=new ComboBox{ItemsSource=new[]{"Example"},SelectedIndex=0};
            var field=new TextBox{Style=(Style)sample.FindResource("SearchTextBox"),Tag="Search games"};
            foreach(var c in new Control[]{button,combo,field}){c.Margin=new Thickness(12,6,12,6);sample.Children.Add(c);}
            Arrange(sample,340,160);
            foreach(var c in new Control[]{button,combo,field})
            {
                Assert.True(c.BorderThickness.Left>=1);
                Assert.True(((SolidColorBrush)c.BorderBrush).Color.A>0);
            }
            var chevron=Tree<System.Windows.Shapes.Path>(combo).Single(p=>p.Name=="Chevron");
            Assert.NotNull(chevron.Stroke);
            Capture(sample,$"responsive-controls-{theme}.png");Capture(root,$"responsive-shell-{theme}.png");
        }
        finally{Call(window,"DisposeWindow");}
        return Task.CompletedTask;
    });
}
