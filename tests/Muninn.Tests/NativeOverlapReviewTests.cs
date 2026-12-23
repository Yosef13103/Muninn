using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.NativeUi;
using Muninn.Recording;
using Muninn.Web;

namespace Muninn.Tests;

// These real Library journeys temporarily replace the process-wide clips root.
[CollectionDefinition(nameof(NativeOverlapReviewTests), DisableParallelization = true)]
public sealed class NativeOverlapReviewCollection { }

[Collection(nameof(NativeOverlapReviewTests))]
public sealed class NativeOverlapReviewTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static ReplayOverlap.Candidate Clip(Guid session, long epoch, double start, double end, string path,
        double capturedOffset = double.NaN, long bytes = 0)
    {
        var captured = new DateTimeOffset(2026, 11, 30, 21, 40, 0, TimeSpan.Zero)
            .AddSeconds(double.IsNaN(capturedOffset) ? start : capturedOffset);
        var details = new ClipDetails(captured, "Fixture") { IndexId = Guid.NewGuid() };
        var stamp = new FileStamp(1, 1, bytes, "fixture");
        return new(new(path, default, details, end - start, null), new(path, stamp),
            new(SharedReplayManifest.CurrentVersion, Guid.NewGuid(), session, epoch, captured, "Fixture",
                (long)(start * 1_000_000), (long)(end * 1_000_000), []));
    }

    [Fact]
    public void Shared_axis_marks_only_ranges_covered_by_another_selected_clip()
    {
        var session = Guid.NewGuid();
        var a = Clip(session, 1, 0, 40, "a.mkv", bytes: 40_000);
        var b = Clip(session, 1, 30, 60, "b.mkv", bytes: 30_000);
        var c = Clip(session, 1, 50, 100, "c.mkv", bytes: 50_000);
        var group = Assert.Single(ReplayOverlap.Find([c, a, b]));

        var plan = NativeOverlapModel.Build(group, group.Clips, true);

        Assert.Equal([(0d, .3d, false), (.3d, .1d, true)], Parts(plan.Lanes[0]));
        Assert.Equal([(.3d, .1d, true), (.4d, .1d, false), (.5d, .1d, true)], Parts(plan.Lanes[1]));
        Assert.Equal([(.5d, .1d, true), (.6d, .4d, false)], Parts(plan.Lanes[2]));
        Assert.Equal(20_000_000, plan.RepeatedUs);
        Assert.Equal(100_000_000, plan.UnionUs);
        Assert.Equal(100_000, plan.EstimatedBytes);
        Assert.Equal((0d, 1d), (plan.Result!.Value.Left, plan.Result.Value.Width));

        // Deselecting a clip removes its shared claim; the axis itself stays fixed.
        var pair = NativeOverlapModel.Build(group, [a, b], true);
        Assert.False(pair.Lanes[2].Included);
        Assert.Equal(0, pair.Lanes[2].SharedUs);
        Assert.Equal([(.3d, .1d, true), (.4d, .2d, false)], Parts(pair.Lanes[1]));
        Assert.Equal(.6, pair.Result!.Value.Width, 6);
        Assert.Equal(10_000_000, pair.RepeatedUs);

        var refused = NativeOverlapModel.Build(group, [a, c], false);
        Assert.Null(refused.Result);
        Assert.Null(refused.EstimatedBytes);

        static (double, double, bool)[] Parts(NativeOverlapModel.Lane lane) =>
            lane.Segments.Select(s => (Math.Round(s.Left, 6), Math.Round(s.Width, 6), s.Shared)).ToArray();
    }

    [Fact]
    public void Same_time_footage_from_another_recording_is_listed_but_never_offered()
    {
        var session = Guid.NewGuid();
        var a = Clip(session, 1, 0, 40, "a.mkv");
        var b = Clip(session, 1, 30, 60, "b.mkv");
        var otherStream = Clip(Guid.NewGuid(), 1, 500, 520, "other.mkv", capturedOffset: 15);
        var otherEpoch = Clip(session, 2, 900, 910, "epoch.mkv", capturedOffset: 55);
        var elsewhere = Clip(Guid.NewGuid(), 1, 0, 10, "later.mkv", capturedOffset: 600);
        var group = Assert.Single(ReplayOverlap.Find([a, b, otherStream, otherEpoch, elsewhere]));
        Assert.Equal([a, b], group.Clips);

        var rows = NativeOverlapModel.SeparateRows(group, [a, b, otherStream, otherEpoch, elsewhere]);

        Assert.Equal(["other.mkv", "epoch.mkv"], rows.Select(r => r.Clip.Media.Path));
        Assert.All(rows, r => Assert.Equal("Separate recording", r.Reason));
        Assert.Equal(.25, rows[0].Segment.Left, 6);
        Assert.Equal(1d / 3, rows[0].Segment.Width, 6);
        // A range that runs past the axis is clipped to it.
        Assert.Equal(1, rows[1].Segment.Left + rows[1].Segment.Width, 6);
        Assert.Single(NativeOverlapModel.SeparateRows(group, [otherStream, otherEpoch], maximum: 1));
    }

    [Theory]
    [InlineData(1920, 1080, null)]
    [InlineData(480, 270, null)]
    [InlineData(3440, 1440, "21:9")]
    [InlineData(480, 200, "21:9")]
    [InlineData(2560, 1080, "21:9")]
    [InlineData(5120, 1440, "32:9")]
    [InlineData(1080, 1920, "9:16")]
    [InlineData(480, 300, "16:10")]
    [InlineData(640, 480, "4:3")]
    [InlineData(500, 250, "2.00:1")]
    [InlineData(0, 250, null)]
    public void Aspect_label_follows_actual_proportions(int width, int height, string? expected) =>
        Assert.Equal(expected, NativeOverlapModel.AspectLabel(width, height));

    [Fact]
    public void Duration_units_round_trip_every_supported_second_and_reject_invalid_limits()
    {
        var prior=CultureInfo.CurrentCulture;
        try
        {
            foreach(var culture in new[]{"en-US","de-DE"})
            {
                CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo(culture);
                for(int seconds=30;seconds<=3600;seconds++)
                {
                    Assert.True(OverlapDuration.TrySeconds(OverlapDuration.Format(seconds,true),true,out var converted));
                    Assert.Equal(seconds,converted);
                    Assert.True(OverlapDuration.TrySeconds(OverlapDuration.Format(converted,false),false,out var restored));
                    Assert.Equal(seconds,restored);
                }
                Assert.True(OverlapDuration.TrySeconds("2",true,out var twoMinutes));
                Assert.Equal(120,twoMinutes);
                Assert.True(OverlapDuration.TrySeconds("120",false,out var twoMinutesInSeconds));
                Assert.Equal(twoMinutes,twoMinutesInSeconds);
                Assert.False(OverlapDuration.TrySeconds("29",false,out _));
                Assert.False(OverlapDuration.TrySeconds("3601",false,out _));
                Assert.False(OverlapDuration.TrySeconds("0",true,out _));
                Assert.False(OverlapDuration.TrySeconds("61",true,out _));
                Assert.False(OverlapDuration.TrySeconds("NaN",true,out _));
            }
            Assert.Equal(120,AppSettings.Parse("{\"ReplayCombinationLimitSeconds\":120}").ReplayCombinationLimitSeconds);
        }
        finally{CultureInfo.CurrentCulture=prior;}
    }

    [Fact]
    public Task Delayed_artwork_cannot_replace_newer_rendered_frame_or_publish_after_close()=>Run(async()=>
    {
        var oldStarted=new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var newStarted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closeStarted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldFrame=new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var newFrame=new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closeFrame=new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool ended=false;
        var host=new Border();
        static BitmapSource Frame(byte blue,byte red)
        {
            var frame=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,new byte[]{blue,0,red,255},4);
            frame.Freeze();return frame;
        }
        byte[] Render()
        {
            host.Measure(new Size(20,20));host.Arrange(new Rect(0,0,20,20));
            var bitmap=new RenderTargetBitmap(20,20,96,96,PixelFormats.Pbgra32);
            bitmap.Render(host);
            var pixel=new byte[4];bitmap.CopyPixels(new Int32Rect(10,10,1,1),pixel,4,0);return pixel;
        }
        using var requests=new OverlapReviewArtwork(default,(id,token)=>
        {
            // Intentionally ignore cancellation, like an already completing native decode.
            if(id=="old"){oldStarted.SetResult(token);return oldFrame.Task;}
            if(id=="new"){newStarted.SetResult();return newFrame.Task;}
            closeStarted.SetResult();return closeFrame.Task;
        },()=>ended);
        var old=requests.Begin([new("old",host)]);
        var oldToken=await oldStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var latest=requests.Begin([new("new",host)]);
        await newStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(oldToken.IsCancellationRequested);
        newFrame.SetResult(Frame(255,0));await latest;
        Assert.Equal(new byte[]{255,0,0,255},Render());
        oldFrame.SetResult(Frame(0,255));await old;
        Assert.Equal(new byte[]{255,0,0,255},Render());
        var closing=requests.Begin([new("close",host)]);
        await closeStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        ended=true;requests.Dispose();
        closeFrame.SetResult(Frame(0,255));await closing;
        Assert.Equal(new byte[]{255,0,0,255},Render());
    });

    private static IEnumerable<T> Tree<T>(DependencyObject node) where T : DependencyObject
    {
        if (node is T found) yield return found;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            foreach (var child in Tree<T>(VisualTreeHelper.GetChild(node, i))) yield return child;
    }
    private static FrameworkElement[] All(DependencyObject root, string id) =>
        Tree<FrameworkElement>(root).Where(e => AutomationProperties.GetAutomationId(e) == id).ToArray();
    private static T Find<T>(DependencyObject root, string id) where T : FrameworkElement =>
        Assert.IsAssignableFrom<T>(Assert.Single(All(root, id)));
    private static void Click(DependencyObject root, string id)
    {
        var button = Find<Button>(root, id);
        Assert.True(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }
    private static object? Field(NativeWindow window, string name) =>
        typeof(NativeWindow).GetField(name, Private)!.GetValue(window);
    private static void Set(NativeWindow window, string name, object value) =>
        typeof(NativeWindow).GetField(name, Private)!.SetValue(window, value);
    private static object? Call(NativeWindow window, string name, params object?[] args) =>
        typeof(NativeWindow).GetMethod(name, Private)!.Invoke(window, args);
    private static async Task Wait(Func<bool> ready, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while (!ready() && DateTime.UtcNow < until) await Task.Delay(20);
        Assert.True(ready(), what);
    }
    private static void Arrange(FrameworkElement root, double width, double height)
    {
        // The second pass applies the dialog's size-dependent reflow.
        for (int pass = 0; pass < 2; pass++)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
        }
    }
    private static Rect Bounds(FrameworkElement item, FrameworkElement root) =>
        item.TransformToAncestor(root).TransformBounds(new Rect(0, 0, item.ActualWidth, item.ActualHeight));
    private static string Text(DependencyObject root, string id) => Find<TextBlock>(root, id).Text;
    private static void Screenshot(FrameworkElement root, string name)
    {
        var directory = Environment.GetEnvironmentVariable("MUNINN_ENG_SCREENSHOTS");
        if (!Directory.Exists(directory)) return;
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(directory!, name + ".png"));
        encoder.Save(file);
    }

    /// <summary>Generated replay originals with real native packet proofs, published the way the
    /// recorder publishes standard saves, then driven through the actual window controls.</summary>
    [Fact]
    public Task Real_review_selects_combines_reports_and_undoes_generated_replays() => Run(async () =>
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MUNINN_DATA_DIR")));
        var scratch = Directory.CreateTempSubdirectory("muninn-overlap-review-");
        var settings = AppSettings.Current;
        var previous = (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions,
            settings.EnableLibraryIndex, settings.ReplayCombinationLimitSeconds);
        NativeWindow? window = null;
        HwndSource? host = null;
        try
        {
            string clipsRoot = Directory.CreateDirectory(Path.Combine(scratch.FullName, "clips")).FullName;
            string directory = Directory.CreateDirectory(Path.Combine(clipsRoot, "Fixture")).FullName;
            string master = Path.Combine(scratch.FullName, "master.mp4");
            // 168x72 is a true 21:9 frame, so the Gallery label has real footage to measure.
            await MediaFixture.Run(["-f", "lavfi", "-i", "testsrc2=size=168x72:rate=30:duration=9",
                "-f", "lavfi", "-i", "sine=frequency=439:sample_rate=48000:duration=9", "-map", "0:v", "-map", "1:a",
                "-metadata:s:a:0", "handler_name=Game", "-c:a", "aac", "-aac_pns", "0", "-c:v", "libx264", "-g", "30",
                "-sc_threshold", "0", "-bf", "0", "-threads", "2", "-video_track_timescale", "30", master]);
            var clock = DateTimeOffset.UtcNow.Date.AddHours(12);
            var gate = new object();
            var catalog = ReplaySegmentCatalog.Current;
            var originals = new List<string>();
            string Save(Guid session, string name, string title, long first, long last)
            {
                string staged = ClipNaming.ReserveStagingPath(directory, ".mkv");
                var span = ReplayOverlapMediaTests.Snapshot(master, staged, first, last);
                var captured = clock.AddTicks(span.First * 10);
                var receipt = new ReplaySaveReceipt(staged, "Fixture", session, 15, null, TimeSpan.Zero,
                    TimeSpan.FromTicks(span.First * 10), TimeSpan.FromTicks(span.Last * 10), 17, 17, captured, [])
                    { VideoOutput = new(168, 72, 30) };
                CaptureEngine.ProofOwnership ownership;
                using (var handle = File.OpenHandle(SharedReplayStore.ProofPath(staged), FileMode.Open, FileAccess.Read, FileShare.Read))
                    Assert.True(StandardReplayPublication.TryDescribeCreatedProof(handle, out ownership));
                string published = StandardReplayPublication.Publish(receipt, directory, name, () => true, gate, catalog, ownership);
                ClipDetailsStore.Write(published, new(captured, "Fixture", title)
                {
                    RecordingSessionId = session,
                    RecordedDurationSeconds = (span.Last - span.First) / 1_000_000d,
                });
                originals.Add(published);
                return published;
            }
            var main = Guid.NewGuid();
            Save(main, "first", "First save", 1, 4_043_000);
            Save(main, "second", "Second save", 2_043_000, 6_043_000);
            Save(main, "third", "Third save", 3_043_000, 7_043_000);
            var combinedOriginals = originals.Select(MediaSource.Capture).ToArray();
            var other = Guid.NewGuid();
            Save(other, "other one", "Other recording A", 1_043_000, 3_043_000);
            Save(other, "other two", "Other recording B", 2_043_000, 5_043_000);
            // A third group on a distant capture clock has fewer visible lanes, exercising
            // group-size changes that used to move the centered dialog's hit targets.
            clock=clock.AddMinutes(10);
            var distant=Guid.NewGuid();
            Save(distant,"distant one","Distant recording A",1_043_000,3_043_000);
            Save(distant,"distant two","Distant recording B",2_043_000,5_043_000);

            settings.ClipsFolder = clipsRoot;
            settings.AdditionalClipSources = [];
            settings.LibraryExclusions = [];
            settings.EnableLibraryIndex = true;
            settings.ReplayCombinationLimitSeconds = 600;
            var index = LibraryIndex.ForCurrentProfile();
            await index.ReconcileAsync(await index.RegisterRootAsync(clipsRoot, exclusions: []));

            window = new NativeWindow();
            var root = (FrameworkElement)window.Content;
            window.Width = 1440; window.Height = 900;
            Call(window, "ApplyViewport", false);
            Set(window, "libraryReady", true);
            await window.RefreshAsync(true);
            ClipDto[] Clips() => (ClipDto[])Field(window, "clips")!;
            Assert.Equal(7, Clips().Length);
            NativeGalleryRow[] Rows() => ((ListBox)window.FindName("GalleryList")).ItemsSource.Cast<NativeGalleryRow>().ToArray();
            NativeOverlaySession? Overlay() => (NativeOverlaySession?)Field(window, "activeOverlay");
            Task Find() => (Task)Call(window, "FindOverlapsAsync", new object?[] { null })!;

            // Contextual offers come from the same verified search.
            await window.RefreshOverlapContextAsync();
            var offers = Rows().Where(r => r.Kind == "overlap-offer").ToArray();
            Assert.Single(offers);
            Assert.Contains("contain the same moment", offers[0].Label);
            Assert.DoesNotContain(Rows(), r => r.Kind == "overlap-combined");

            // Cancel changes nothing.
            var cancelled = Find();
            await Wait(() => Overlay() != null, "review opened");
            Arrange(root, 1440, 900);
            var groups = Find<ListBox>(root, "OverlapGroups");
            Assert.Equal(3, groups.Items.Count);
            Find<TextBox>(root,"OverlapDurationCap").Text="120";
            Click(root, "CancelOverlap");
            await cancelled;
            Assert.Empty(await index.ReadCombinedSummariesAsync(default));
            Assert.Equal(600,settings.ReplayCombinationLimitSeconds);

            var pending = Find();
            await Wait(() => Overlay() != null, "review reopened");
            Arrange(root, 1440, 900);
            groups = Find<ListBox>(root, "OverlapGroups");
            var galleryItems=((ListBox)window.FindName("GalleryList")).ItemsSource;
            await window.RefreshOverlapContextAsync();
            Assert.Same(galleryItems,((ListBox)window.FindName("GalleryList")).ItemsSource);
            var items=groups.Items.Cast<ListBoxItem>().ToArray();
            int mainGroup=Array.FindIndex(items,i=>((ReplayOverlap.Group)i.Tag).Clips.Length==3);
            int distantGroup=Array.FindIndex(items,i=>((ReplayOverlap.Group)i.Tag).Clips[0].Title.StartsWith("Distant",StringComparison.Ordinal));
            Assert.True(mainGroup>=0&&distantGroup>=0);
            // Reproduce the original disconnected fixture before changing its host.
            // A manually arranged, unshown Window can have geometry but no visible input tree.
            var detachedPeers=new ListBoxAutomationPeer(groups).GetChildren();
            Assert.NotNull(detachedPeers);
            int initialGroup=groups.SelectedIndex;
            Assert.IsAssignableFrom<ISelectionItemProvider>(detachedPeers[mainGroup].GetPattern(PatternInterface.SelectionItem)).Select();
            Arrange(root,1440,900);
            string HitState()
            {
                var rows=items.Select(item=>
                {
                    var bounds=Bounds(item,root);
                    var center=new Point(bounds.X+bounds.Width/2,bounds.Y+bounds.Height/2);
                    return $"{bounds}; visible={item.IsVisible}; enabled={item.IsEnabled}; hit={root.InputHitTest(center)?.GetType().Name??"null"}";
                });
                return $"source={PresentationSource.FromVisual(root)!=null}; root visible={root.IsVisible}; "+string.Join(" | ",rows);
            }
            var detachedState=HitState();
            // Attach the very same controls to a non-visible, non-activated native
            // presentation source. Preserve resources and inherited Window styling.
            // No Window.Show, physical pointer, recording, or desktop focus is needed.
            window.Content=null;
            root.Resources.MergedDictionaries.Add(window.Resources);
            root.SetValue(TextElement.FontFamilyProperty,window.FontFamily);
            root.SetValue(TextElement.FontSizeProperty,window.FontSize);
            root.SetValue(TextElement.ForegroundProperty,window.Foreground);
            root.UseLayoutRounding=window.UseLayoutRounding;
            root.SnapsToDevicePixels=window.SnapsToDevicePixels;
            root.SetValue(TextOptions.TextFormattingModeProperty,TextOptions.GetTextFormattingMode(window));
            host=new HwndSource(new HwndSourceParameters("Disposable overlap review",1440,900){WindowStyle=0});
            host.RootVisual=root;
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            Arrange(root,1440,900);
            var attachedState=HitState();
            var evidence=Environment.GetEnvironmentVariable("MUNINN_ENG_SCREENSHOTS");
            if(Directory.Exists(evidence))
                File.WriteAllText(Path.Combine(evidence!,"overlap-hit-source.txt"),"Detached: "+detachedState+Environment.NewLine+"Attached: "+attachedState);
            Assert.Same(host,PresentationSource.FromVisual(root));
            Assert.True(root.IsLoaded&&root.IsVisible,attachedState);
            Assert.False(window.IsVisible);
            // Restore the initial selection through the control before measuring the
            // original first-group transition and all subsequent rapid transitions.
            var peers=new ListBoxAutomationPeer(groups).GetChildren();
            Assert.NotNull(peers);
            Assert.Equal(items.Length,peers.Count);
            Assert.IsAssignableFrom<ISelectionItemProvider>(peers[initialGroup].GetPattern(PatternInterface.SelectionItem)).Select();
            Arrange(root,1440,900);
            var targets=items.Select(i=>Bounds(i,root)).ToArray();
            var timings=new List<double>();
            var selectionEvents=new List<object?>();
            groups.SelectionChanged+=(_,e)=>{if(ReferenceEquals(e.Source,groups))selectionEvents.Add(groups.SelectedItem);};
            void SelectRendered(int index)
            {
                var stopwatch=Stopwatch.StartNew();
                var provider=Assert.IsAssignableFrom<ISelectionItemProvider>(peers[index].GetPattern(PatternInterface.SelectionItem));
                int eventCount=selectionEvents.Count;
                bool changed=!ReferenceEquals(items[index],groups.SelectedItem);
                provider.Select();
                Arrange(root,1440,900);
                timings.Add(stopwatch.Elapsed.TotalMilliseconds);
                Assert.True(provider.IsSelected);
                Assert.Equal(eventCount+(changed?1:0),selectionEvents.Count);
                if(changed)Assert.Same(items[index],selectionEvents[^1]);
                Assert.Same(items[index],groups.SelectedItem);
                Assert.Equal(((ReplayOverlap.Group)items[index].Tag).Clips.Length,
                    Tree<CheckBox>(Find<StackPanel>(root,"OverlapClips")).Count());
                for(int j=0;j<items.Length;j++)
                {
                    var actual=Bounds(items[j],root);
                    Assert.InRange(Math.Abs(actual.X-targets[j].X),0,1);
                    Assert.InRange(Math.Abs(actual.Y-targets[j].Y),0,1);
                    var center=new Point(actual.X+actual.Width/2,actual.Y+actual.Height/2);
                    Assert.True(actual.Width>0&&actual.Height>0&&items[j].IsVisible&&items[j].IsEnabled,HitState());
                    Assert.True(new Rect(root.RenderSize).Contains(center),HitState());
                    var hit=root.InputHitTest(center) as DependencyObject;
                    Assert.True(hit!=null,$"Group {j} input hit returned null. {HitState()}");
                    Assert.True(ReferenceEquals(items[j],hit)||items[j].IsAncestorOf(hit!),$"Group {j} hit {hit!.GetType().Name}; {HitState()}");
                }
                var selectedBorder=Assert.IsType<Border>(items[index].Template.FindName("Bd",items[index]));
                Assert.Equal(((SolidColorBrush)window.FindResource("AccentTint")).Color,
                    ((SolidColorBrush)selectedBorder.Background).Color);
            }
            SelectRendered(mainGroup);
            var firstControl=Find<CheckBox>(root,"OverlapInclude0");
            SelectRendered(distantGroup);
            SelectRendered(mainGroup);
            Assert.Same(firstControl,Find<CheckBox>(root,"OverlapInclude0"));
            for(int repeat=0;repeat<5;repeat++)
                for(int groupIndex=0;groupIndex<items.Length;groupIndex++)SelectRendered(groupIndex);
            SelectRendered(mainGroup);
            var settledEvents=selectionEvents.Count;
            await Task.Delay(550);
            Assert.Equal(settledEvents,selectionEvents.Count);
            Assert.Same(items[mainGroup],groups.SelectedItem);
            var timingPath=Environment.GetEnvironmentVariable("MUNINN_ENG_SCREENSHOTS");
            if(Directory.Exists(timingPath))
                File.WriteAllText(Path.Combine(timingPath!,"overlap-group-selection-ms.json"),System.Text.Json.JsonSerializer.Serialize(timings));
            Arrange(root, 1440, 900);
            Assert.Contains("byte for byte", Text(root, "OverlapExplanation") ?? "");
            var includes = Enumerable.Range(0, 3).Select(i => Find<CheckBox>(root, "OverlapInclude" + i)).ToArray();
            Assert.All(includes, box => Assert.True(box.IsChecked));
            Assert.Equal("Include First save", AutomationProperties.GetName(includes[0]));
            Assert.Equal(2, All(root, "OverlapSeparate").Length);
            Assert.All(All(root, "OverlapSeparate"), row => Assert.Contains("not combined", AutomationProperties.GetName(row)));
            var apply = Find<Button>(root, "ConfirmOverlap");
            var outputName = Find<TextBox>(root, "OverlapOutputName");
            Assert.Equal("third__Combined", outputName.Text);
            outputName.Text = @"..\escape";
            Assert.False(apply.IsEnabled);
            outputName.Text = "Final play";
            Assert.True(apply.IsEnabled);
            SelectRendered(distantGroup);
            Assert.NotEqual("Final play", outputName.Text);
            SelectRendered(mainGroup);
            Assert.Equal("Final play", outputName.Text);
            Arrange(root, 1440, 900);
            Assert.Equal("Combine 3 clips", AutomationProperties.GetName(apply));
            Assert.Contains("Recorded packet proofs", Text(root, "OverlapProof"));
            Assert.Contains("frees no space", AutomationProperties.GetName(Find<Border>(root, "OverlapRetention")));
            Assert.Contains("new file", Text(root, "OverlapEstimate"));
            string[] Fills(string id) => Tree<Border>(Find<Grid>(root, id)).Select(b => b.Tag).OfType<string>().ToArray();
            Assert.Contains("Shared", Fills("OverlapTrack0"));
            Assert.Contains("Unique", Fills("OverlapTrack0"));

            await Wait(() => All(root, "OverlapGroup").Length == 3, "group items");
            await Wait(() => Tree<Border>(Find<StackPanel>(root, "OverlapClips"))
                .Count(b => b.Background is ImageBrush) == 5, "generated thumbnails");

            // 900x620 is the window minimum; 760 exercises the stacked layout used under interface scaling.
            foreach (var (width, height) in new[] { (1440d, 900d), (900d, 620d), (760d, 620d) })
            {
                Arrange(root, width, height);
                var card = Find<Border>(root, "InWindowDialog");
                var box = Bounds(card, root);
                Assert.InRange(Math.Abs(box.X + box.Width / 2 - width / 2), 0, 1.1);
                Assert.True(box.Left >= 15 && box.Right <= width - 15 && box.Top >= 23 && box.Bottom <= height - 23, box.ToString());
                // One shared axis: every lane and the result occupy the same horizontal span.
                var tracks = Enumerable.Range(0, 3).Select(i => Bounds(Find<Grid>(root, "OverlapTrack" + i), root)).ToArray();
                Assert.True(tracks[0].Width >= 180, $"axis width {tracks[0].Width} at {width}");
                Assert.All(tracks, t => { Assert.Equal(tracks[0].X, t.X, 1); Assert.Equal(tracks[0].Width, t.Width, 1); });
                var footer = Bounds(Find<Border>(root, "OverlapFooter"), root);
                var confirm = Bounds(apply, root);
                footer.Inflate(.5, .5);
                Assert.True(footer.Contains(confirm.TopLeft) && footer.Contains(confirm.BottomRight), $"footer {footer}, {confirm}");
                var side = Bounds(Find<Border>(root, "OverlapSide"), root);
                if (width >= 900) Assert.True(side.Right <= tracks[0].Left, $"side beside lanes {side} {tracks[0]}");
                else Assert.True(side.Bottom <= tracks[0].Top, $"side above lanes {side} {tracks[0]}");
                Screenshot(root, $"overlap-review-{(int)width}");
            }

            // Real selection rules: one clip, a short cap, then a valid pair.
            Arrange(root,1440,900);
            var clipTarget=Bounds(includes[1],root);
            void VerifyClipHit()
            {
                var bounds=Bounds(includes[1],root);
                Assert.InRange(Math.Abs(bounds.X-clipTarget.X),0,1);
                Assert.InRange(Math.Abs(bounds.Y-clipTarget.Y),0,1);
                var center=new Point(bounds.X+bounds.Width/2,bounds.Y+bounds.Height/2);
                var hit=root.InputHitTest(center) as DependencyObject;
                Assert.True(hit!=null&&(ReferenceEquals(includes[1],hit)||includes[1].IsAncestorOf(hit)),
                    $"Clip checkbox hit target {bounds} returned {hit?.GetType().Name??"null"}.");
            }
            VerifyClipHit();
            var firstToggle=Assert.IsAssignableFrom<IToggleProvider>(new CheckBoxAutomationPeer(includes[1]).GetPattern(PatternInterface.Toggle));
            var secondToggle=Assert.IsAssignableFrom<IToggleProvider>(new CheckBoxAutomationPeer(includes[2]).GetPattern(PatternInterface.Toggle));
            for(int i=0;i<10;i++)
            {
                firstToggle.Toggle();Arrange(root,1440,900);
                Assert.Equal(i%2==1,includes[1].IsChecked==true);
                Assert.Same(includes[1],Find<CheckBox>(root,"OverlapInclude1"));
                VerifyClipHit();
            }
            firstToggle.Toggle();secondToggle.Toggle();
            Assert.False(includes[1].IsChecked);Assert.False(includes[2].IsChecked);
            Assert.False(apply.IsEnabled);
            Assert.Equal("Choose 2 clips", AutomationProperties.GetName(apply));
            Assert.NotEmpty(Text(root, "OverlapProof"));
            firstToggle.Toggle();
            Assert.Equal("Combine 2 clips", AutomationProperties.GetName(apply));
            secondToggle.Toggle();
            var cap = Find<TextBox>(root, "OverlapDurationCap");
            cap.Text = "10";
            Assert.False(apply.IsEnabled);
            Assert.Contains("30 to 3600", Text(root, "OverlapProof"));
            cap.Text = "121";
            var units=Find<ComboBox>(root,"OverlapDurationUnit");
            units.SelectedIndex=1;
            Assert.Equal(OverlapDuration.Format(121,true),cap.Text);
            Assert.True(apply.IsEnabled);
            units.SelectedIndex=0;
            Assert.Equal("121",cap.Text);
            cap.Text="120";
            units.SelectedIndex=1;
            Assert.Equal("2",cap.Text);
            Assert.True(apply.IsEnabled);
            cap.Text="0";
            Assert.False(apply.IsEnabled);
            units.SelectedIndex=0;
            Assert.Equal(1,units.SelectedIndex);
            cap.Text="2";
            Assert.True(apply.IsEnabled);
            // Actual successful publication persists the canonical value; use only the
            // module-initialized disposable test profile, and restore its settings bytes.
            var settingsPath=Path.GetFullPath(AppSettings.FilePath);
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()),settingsPath,StringComparison.OrdinalIgnoreCase);
            var priorBytes=File.Exists(settingsPath)?File.ReadAllBytes(settingsPath):null;
            try
            {
                AppSettings.SaveDisabled=false;
                Click(root, "ConfirmOverlap");
                await pending;
                Assert.Equal(120,settings.ReplayCombinationLimitSeconds);
                Assert.Equal(120,AppSettings.Parse(File.ReadAllText(settingsPath)).ReplayCombinationLimitSeconds);
            }
            finally
            {
                AppSettings.SaveDisabled=true;
                if(priorBytes==null)File.Delete(settingsPath);
                else File.WriteAllBytes(settingsPath,priorBytes);
            }
            Assert.Contains(ShellActivityHistory.Current.Snapshot(),e=>e.Title.Contains("Packet check passed. Combined 3 clips"));
            Assert.Equal(Visibility.Collapsed,((FrameworkElement)window.FindName("Toast")).Visibility);
            var summary = Assert.Single(await index.ReadCombinedSummariesAsync(default));
            Assert.Equal(3, summary.Members.Length);
            // Standard originals are now retained outside the visible recording folder.
            var retained = await index.ReadRetainedReplayInputsAsync(summary.ResultId, default);
            Assert.Equal(3, retained.Count);
            foreach (var original in combinedOriginals)
            {
                Assert.False(File.Exists(original.Path), "superseded originals must leave the public clip folder");
                var kept = retained[original.Path];
                Assert.Equal(original.Stamp, kept.Stamp);
                Assert.Equal(Path.Combine(clipsRoot, ManagedLibraryArea.PreferredName, ReplayStorageJournal.Folder), Path.GetDirectoryName(kept.Path));
                kept.Verify();
            }
            Assert.All(originals.Skip(3), path => Assert.True(File.Exists(path), "unrelated saves must remain public"));
            await window.RefreshOverlapContextAsync();
            Assert.Equal(5, Clips().Length);
            var combined = Assert.Single(Clips(), c => c.Combined);
            Assert.Equal("Final play", combined.Title);
            Assert.True(File.Exists(Path.Combine(directory, "Final play.mp4")));

            var notice = Assert.Single(Rows(), r => r.Kind == "overlap-combined");
            Assert.StartsWith("Clips combined. 3 saves from Fixture became 1 clip", notice.Label);
            var offer = Assert.Single(Rows(), r => r.Kind == "overlap-offer");
            Assert.StartsWith("2 clips contain the same moment.", offer.Label);

            // Count comes from published membership; shape from the decoded generated frame.
            var cards = (Grid)window.RenderRow(new NativeGalleryRow(window, "cards", "Fixture", "", [combined], 320, 260, 1));
            cards.Measure(new Size(320, 260)); cards.Arrange(new Rect(0, 0, 320, 260)); cards.UpdateLayout();
            Assert.Equal("3 combined", Text(cards, "CombinedBadgeText" + combined.Id));
            var session = (NativeLibrarySession)Field(window, "session")!;
            var frame = await session.ThumbnailAsync(combined.Id, 480, default);
            Assert.NotNull(frame);
            var badge = (Border)typeof(NativeWindow).GetMethod("GalleryBadge", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null)!;
            typeof(NativeWindow).GetMethod("ShowAspect", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [badge, combined, frame]);
            Assert.Equal(Visibility.Visible, badge.Visibility);
            Assert.Equal("21:9", ((TextBlock)badge.Child).Text);

            Arrange(root, 1440, 900);
            Screenshot(root, "overlap-gallery-notices");

            var banner = window.RenderRow(notice);
            banner.Measure(new Size(900, 200)); banner.Arrange(new Rect(0, 0, 900, banner.DesiredSize.Height)); banner.UpdateLayout();
            Click(banner, "ReviewCombinedNotice");
            await Wait(() => Overlay() != null, "combined review");
            Arrange(root, 900, 620);
            Assert.Equal(3, Find<StackPanel>(root, "CombinedOriginals").Children.Count);
            Assert.Contains("packet check passed", Text(root, "CombinedVerification"), StringComparison.OrdinalIgnoreCase);
            Screenshot(root, "overlap-combined-review");
            Click(root, "CloseCombinedReview");
            await Wait(() => Overlay() == null, "review closed");
            Assert.Single(await index.ReadCombinedSummariesAsync(default));

            // Reopening review uses the newly saved seconds, and changing units
            // without combining must not change that canonical preference.
            var reopened=Find();
            await Wait(()=>Overlay()!=null,"review reopened with saved duration");
            Arrange(root,1440,900);
            var reopenedCap=Find<TextBox>(root,"OverlapDurationCap");
            var reopenedUnits=Find<ComboBox>(root,"OverlapDurationUnit");
            Assert.Equal("120",reopenedCap.Text);
            Assert.Equal(0,reopenedUnits.SelectedIndex);
            reopenedUnits.SelectedIndex=1;
            Assert.Equal("2",reopenedCap.Text);
            Click(root,"CancelOverlap");
            await reopened;
            Assert.Equal(120,settings.ReplayCombinationLimitSeconds);

            // A banner represents one group. This fixture now contains two
            // remaining groups, so dismissing the first reveals the other.
            Assert.Contains("1 more group found",offer.Label);
            void DismissOffer(NativeGalleryRow row)
            {
                var offerBanner=window.RenderRow(row);
                offerBanner.Measure(new Size(900,200));
                offerBanner.Arrange(new Rect(0,0,900,offerBanner.DesiredSize.Height));
                offerBanner.UpdateLayout();
                Click(offerBanner,"DismissOverlapNotice");
                Assert.DoesNotContain(Rows(),r=>r.Kind=="overlap-offer"&&r.Meta==row.Meta);
            }
            DismissOffer(offer);
            var remaining=Assert.Single(Rows(),r=>r.Kind=="overlap-offer");
            Assert.NotEqual(offer.Meta,remaining.Meta);
            Assert.DoesNotContain("more group",remaining.Label);
            DismissOffer(remaining);
            Assert.DoesNotContain(Rows(),r=>r.Kind=="overlap-offer");
            Assert.Equal(5,Clips().Length);
            Assert.Single(await index.ReadCombinedSummariesAsync(default));
            Assert.All(originals.Skip(3),path=>Assert.True(File.Exists(path)));

            // Undo keeps the existing confirmation and restores the originals.
            banner = window.RenderRow(notice);
            banner.Measure(new Size(900, 200)); banner.Arrange(new Rect(0, 0, 900, banner.DesiredSize.Height)); banner.UpdateLayout();
            Click(banner, "UndoCombinedNotice");
            await Wait(() => Overlay() != null, "undo confirmation");
            Arrange(root, 900, 620);
            Click(root, "ConfirmLibraryOperation");
            await Wait(() => Overlay() == null && !(bool)Field(window, "libraryMutation")! && Clips().Length == 7, "originals restored");
            await window.RefreshOverlapContextAsync();
            Assert.Empty(await index.ReadCombinedSummariesAsync(default));
            Assert.DoesNotContain(Clips(), c => c.Combined);
            Assert.DoesNotContain(Rows(), r => r.Kind == "overlap-combined");
            foreach (var original in combinedOriginals) original.Verify();
            Assert.All(originals, path => Assert.True(File.Exists(path), "Undo restores every original public file"));
        }
        finally
        {
            if(host!=null){host.RootVisual=null;host.Dispose();}
            if (window != null) Call(window, "DisposeWindow");
            (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions,
                settings.EnableLibraryIndex, settings.ReplayCombinationLimitSeconds) = previous;
            try { scratch.Delete(true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    });

    [Fact]
    public Task Actual_remux_toolbar_confirms_and_replaces_only_eligible_selected_clips() => Run(async () =>
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(NativeWindow.LiveRecorderAllowed);
        var scratch = Directory.CreateTempSubdirectory("v22-remux-");
        var settings = AppSettings.Current;
        var prior = (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex);
        NativeWindow? window = null;
        try
        {
            string folder = Directory.CreateDirectory(Path.Combine(scratch.FullName, "clips")).FullName;
            string source = Path.Combine(folder, "ordinary.mkv");
            string blocked = Path.Combine(folder, "protected.mkv");
            await MediaFixture.Run(["-f", "lavfi", "-i", "testsrc2=size=160x90:rate=30:duration=1",
                "-c:v", "libx264", "-g", "30", "-bf", "0", "-threads", "2", source]);
            File.Copy(source, blocked);
            File.WriteAllText(SharedReplayStore.ProofPath(blocked), "fixture proof marker");
            var original = MediaSource.Capture(source);
            var protectedSource = MediaSource.Capture(blocked);
            settings.ClipsFolder = folder;
            settings.AdditionalClipSources = [];
            settings.LibraryExclusions = [];
            settings.EnableLibraryIndex = true;
            var index = LibraryIndex.ForCurrentProfile();
            var rootId = await index.RegisterRootAsync(folder, exclusions: []);
            await index.ReconcileAsync(rootId);
            var rows = await index.ReadGalleryAsync(rootId, null);
            var id = Assert.Single(rows, row => row.Path == source).Details.IndexId;
            bool foreground=false;
            window = new NativeWindow { RemuxForegroundProbe=()=>foreground };
            var root = (FrameworkElement)window.Content;
            window.Width = 1440; window.Height = 900;
            Set(window, "libraryReady", true);
            await window.RefreshAsync(true);
            Arrange(root, 1440, 900);
            var toolbar = (Panel)window.FindName("GalleryActions");
            var remux = Find<Button>(toolbar, "RemuxClips");
            Assert.True(toolbar.Children.IndexOf(remux) < toolbar.Children.IndexOf(Find<Button>(toolbar, "MarkAllNewSeen")));
            var clips = (ClipDto[])Field(window, "clips")!;
            Assert.Equal(2, clips.Length);
            Set(window, "selectMode", true);
            ((HashSet<string>)Field(window, "selection")!).UnionWith(clips.Select(c => c.Id));
            Call(window, "UpdateGallerySelection");
            NativeOverlaySession? Overlay() => (NativeOverlaySession?)Field(window, "activeOverlay");
            // Wait for both the independent remux batch and the published Gallery refresh.
            bool Idle() => Overlay() == null && Field(window, "manualRemuxWork") == null &&
                !(bool)Field(window, "libraryMutation")! && !(bool)Field(window, "loading")!;
            Click(toolbar, "RemuxClips");
            await Wait(Idle, "background planning returned without confirmation");
            Assert.Null(Overlay());
            original.Verify();
            Assert.False(File.Exists(Path.ChangeExtension(source, ".mp4")));
            foreground=true;
            Click(toolbar, "RemuxClips");
            await Wait(() => Overlay() != null, "remux confirmation opened");
            Arrange(root, 1440, 900);
            Assert.Equal("Remux 1 clip", AutomationProperties.GetName(Find<Button>(root, "ConfirmRemux")));
            Click(root, "CancelOperation");
            await Wait(Idle, "cancel returned");
            original.Verify();
            Assert.False(File.Exists(Path.ChangeExtension(source, ".mp4")));
            Click(toolbar, "RemuxClips");
            await Wait(() => Overlay() != null, "remux confirmation reopened");
            Arrange(root, 1440, 900);
            Click(root, "ConfirmRemux");
            string output = Path.ChangeExtension(source, ".mp4");
            // A confirmed batch reports in Recent activity; it never opens a results dialog over the gallery.
            await Wait(() => Idle() && File.Exists(output), "verified remux published");
            Assert.Null(Overlay());
            Assert.Contains(ShellActivityHistory.Current.Snapshot(), e => e.Title.StartsWith("1 completed") && e.Title.Contains("1 rejected"));
            var after = await index.ReadGalleryAsync(rootId, null);
            Assert.Equal(2, after.Count);
            Assert.Equal(id, Assert.Single(after, row => row.Path == output).Details.IndexId);
            Assert.False(File.Exists(source));
            protectedSource.Verify();
            Assert.False(File.Exists(Path.ChangeExtension(blocked, ".mp4")));
            var retained = Assert.Single(Directory.GetFiles(Path.Combine(folder, ManagedLibraryArea.PreferredName, ReplayStorageJournal.Folder), "*.mkv"));
            (original with { Path = retained }).Verify();
            var blockedIndexId = Assert.Single(after, row => row.Path == blocked).Details.IndexId;
            // With no results dialog to close, wait for the Gallery itself to show the converted MP4.
            await Wait(() => Idle() && ((ClipDto[])Field(window, "clips")!).Any(clip => clip.IndexId == id && !clip.IsMatroska), "gallery shows the converted clip");
            var blockedClip = ((ClipDto[])Field(window, "clips")!).Single(clip => clip.IndexId == blockedIndexId);
            Set(window, "selectMode", true);
            var selected = (HashSet<string>)Field(window, "selection")!;
            selected.Clear();
            selected.Add(((ClipDto[])Field(window, "clips")!).Single(clip => clip.IndexId == id).Id);
            Call(window, "UpdateGallerySelection");
            Assert.False(remux.IsEnabled);
            selected.Clear(); selected.Add(blockedClip.Id);
            Call(window, "UpdateGallerySelection");
            Click((Panel)window.FindName("GalleryActions"), "RemuxClips");
            await Wait(() => Overlay() != null, "all-rejected remux results opened");
            Arrange(root, 1440, 900);
            var rejected = Find<TextBox>(root, "RemuxFailureDetails");
            Assert.Contains("Rejected during preflight", rejected.Text);
            Assert.Contains("Source: " + blocked, rejected.Text);
            Assert.Contains("Destination (not verified): " + Path.ChangeExtension(blocked, ".mp4"), rejected.Text);
            Assert.DoesNotContain(Tree<Button>(root), button => AutomationProperties.GetAutomationId(button) == "ConfirmRemux");
            Click(root, "CloseRemuxResults");
            await Wait(Idle, "all-rejected results closed without conversion");
            protectedSource.Verify();
        }
        finally
        {
            if (window != null) Call(window, "DisposeWindow");
            (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex) = prior;
            try { scratch.Delete(true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    });

    [Fact]
    public Task Publication_during_recovery_refresh_cannot_cancel_the_awaited_gallery_read() => Run(async () =>
    {
        var window = new NativeWindow();
        var disk = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Set(window, "libraryReady", true);
            Set(window, "diskRefresh", disk.Task);
            Func<CancellationToken, Task<bool>> changed = _ => Task.FromResult(true);
            var recovery = (Task)Call(window, "RunGalleryRecoveryAsync", "Combine", changed)!;
            await Wait(() => (bool)Field(window, "backgroundGalleryRefresh")!, "recovery query entered");
            var generation = Field(window, "queryGeneration");
            // A queued Published callback arrives after the mutation completes
            // but before the refreshed cards can be installed.
            var publication = (Task)Call(window, "RefreshAfterPublicationAsync")!;
            bool superseded = !Equals(generation, Field(window, "queryGeneration"));
            disk.SetResult();
            await Task.WhenAll(recovery, publication);
            Assert.False(superseded, "The publication cancelled the gallery read awaited by recovery.");
            Assert.False((bool)Field(window, "backgroundGalleryRefresh")!);
            Assert.False((bool)Field(window, "recoveryPublicationPending")!);
        }
        finally
        {
            disk.TrySetResult();
            Call(window, "DisposeWindow");
        }
    });

    // Media generation, native combine and thumbnails exceed the short shared STA helper's limit.
    private static async Task Run(Func<Task> action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await action(); done.TrySetResult(); }
                catch (Exception e) { done.TrySetException(e); }
                finally { dispatcher.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Background); }
            }));
            System.Windows.Threading.Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(100));
    }
}
