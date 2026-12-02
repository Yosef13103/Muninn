using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Recording;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("WPF controls")]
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
        Assert.False(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("QUICKCLIP_PERSONAL_DATA_DIR")));
        var scratch = Directory.CreateTempSubdirectory("muninn-overlap-review-");
        var settings = AppSettings.Current;
        var previous = (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions,
            settings.EnableLibraryIndex, settings.ReplayCombinationLimitSeconds);
        NativeWindow? window = null;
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
            Assert.Equal(5, Clips().Length);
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
            Assert.Equal(2, groups.Items.Count);
            Click(root, "CancelOverlap");
            await cancelled;
            Assert.Empty(await index.ReadCombinedSummariesAsync(default));

            var pending = Find();
            await Wait(() => Overlay() != null, "review reopened");
            Arrange(root, 1440, 900);
            groups = Find<ListBox>(root, "OverlapGroups");
            groups.SelectedIndex = Enumerable.Range(0, 2).Single(i =>
                ((ReplayOverlap.Group)((ListBoxItem)groups.Items[i]).Tag).Clips.Length == 3);
            Arrange(root, 1440, 900);
            Assert.Contains("byte for byte", Text(root, "OverlapExplanation") ?? "");
            var includes = Enumerable.Range(0, 3).Select(i => Find<CheckBox>(root, "OverlapInclude" + i)).ToArray();
            Assert.All(includes, box => Assert.True(box.IsChecked));
            Assert.Equal("Include First save", AutomationProperties.GetName(includes[0]));
            Assert.Equal(2, All(root, "OverlapSeparate").Length);
            Assert.All(All(root, "OverlapSeparate"), row => Assert.Contains("not combined", AutomationProperties.GetName(row)));
            var apply = Find<Button>(root, "ConfirmOverlap");
            Assert.Equal("Combine 3 clips", AutomationProperties.GetName(apply));
            Assert.Contains("Recorded packet proofs", Text(root, "OverlapProof"));
            Assert.Contains("frees no space", AutomationProperties.GetName(Find<Border>(root, "OverlapRetention")));
            Assert.Contains("new file", Text(root, "OverlapEstimate"));
            string[] Fills(string id) => Tree<Border>(Find<Grid>(root, id)).Select(b => b.Tag).OfType<string>().ToArray();
            Assert.Contains("Shared", Fills("OverlapTrack0"));
            Assert.Contains("Unique", Fills("OverlapTrack0"));

            await Wait(() => All(root, "OverlapGroup").Length == 2, "group items");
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
            includes[1].IsChecked = false;
            includes[2].IsChecked = false;
            Assert.False(apply.IsEnabled);
            Assert.Equal("Choose 2 clips", AutomationProperties.GetName(apply));
            Assert.NotEmpty(Text(root, "OverlapProof"));
            includes[1].IsChecked = true;
            Assert.Equal("Combine 2 clips", AutomationProperties.GetName(apply));
            includes[2].IsChecked = true;
            var cap = Find<TextBox>(root, "OverlapDurationCap");
            cap.Text = "10";
            Assert.False(apply.IsEnabled);
            Assert.Contains("30 to 3600", Text(root, "OverlapProof"));
            cap.Text = "600";
            Assert.True(apply.IsEnabled);

            Click(root, "ConfirmOverlap");
            await pending;
            Assert.Contains("Packet check passed. Combined 3 clips", ((TextBlock)window.FindName("ToastText")).Text);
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
            Assert.Equal(3, Clips().Length);
            var combined = Assert.Single(Clips(), c => c.Combined);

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

            // Dismissing the offer only hides it.
            var offerBanner = window.RenderRow(offer);
            offerBanner.Measure(new Size(900, 200)); offerBanner.Arrange(new Rect(0, 0, 900, offerBanner.DesiredSize.Height)); offerBanner.UpdateLayout();
            Click(offerBanner, "DismissOverlapNotice");
            Assert.DoesNotContain(Rows(), r => r.Kind == "overlap-offer");

            // Undo keeps the existing confirmation and restores the originals.
            banner = window.RenderRow(notice);
            banner.Measure(new Size(900, 200)); banner.Arrange(new Rect(0, 0, 900, banner.DesiredSize.Height)); banner.UpdateLayout();
            Click(banner, "UndoCombinedNotice");
            await Wait(() => Overlay() != null, "undo confirmation");
            Arrange(root, 900, 620);
            Click(root, "ConfirmLibraryOperation");
            await Wait(() => Overlay() == null && !(bool)Field(window, "libraryMutation")! && Clips().Length == 5, "originals restored");
            await window.RefreshOverlapContextAsync();
            Assert.Empty(await index.ReadCombinedSummariesAsync(default));
            Assert.DoesNotContain(Clips(), c => c.Combined);
            Assert.DoesNotContain(Rows(), r => r.Kind == "overlap-combined");
            foreach (var original in combinedOriginals) original.Verify();
            Assert.All(originals, path => Assert.True(File.Exists(path), "Undo restores every original public file"));
        }
        finally
        {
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
            window = new NativeWindow();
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
            bool Idle() => Overlay() == null && !(bool)Field(window, "libraryMutation")!;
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
            await Wait(() => Idle() && File.Exists(output), "verified remux published");
            var after = await index.ReadGalleryAsync(rootId, null);
            Assert.Equal(2, after.Count);
            Assert.Equal(id, Assert.Single(after, row => row.Path == output).Details.IndexId);
            Assert.False(File.Exists(source));
            protectedSource.Verify();
            Assert.False(File.Exists(Path.ChangeExtension(blocked, ".mp4")));
            var retained = Assert.Single(Directory.GetFiles(Path.Combine(folder, ManagedLibraryArea.PreferredName, ReplayStorageJournal.Folder), "*.mkv"));
            (original with { Path = retained }).Verify();
        }
        finally
        {
            if (window != null) Call(window, "DisposeWindow");
            (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex) = prior;
            try { scratch.Delete(true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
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
