using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Muninn.Media;
using Muninn.NativeUi;
using Muninn.Web;
using Xunit.Abstractions;

namespace Muninn.Tests;

/// <summary>
/// The real Watch page in a real <see cref="NativeWindow"/>, shown off-screen without activation (no focus, taskbar or
/// desktop change), isolated settings (save disabled), generated clip, headless decoder: auto-fit engages from the
/// setting, the badge says so, the Shift+C action toggles and persists it, preserve-overlays reaches the controller,
/// and window resizes re-evaluate the benefit. Physical key routing (Keyboard.Modifiers) and true fullscreen (which would
/// cover the owner's monitor) are deliberately not driven. An ultrawide off-screen layout stands in for the latter.
/// </summary>
[Collection("media")]
public sealed class AutoFitWatchControlsTests(MediaFixture media, ITestOutputHelper output)
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public void Live_preview_detects_bars_in_source_coordinates()
    {
        var pixels = new byte[1920 * 1080];
        Array.Fill(pixels, (byte)180, 138 * 1920, 804 * 1920);
        var result = Mpv.AutoCropDetector.AnalyzePreview(new(pixels, 1920, 1080, 1920), false);
        // The detector keeps one pixel and rounds each margin down to even. 46 becomes 44 at 1:3.
        Assert.Equal(new Mpv.AutoCropRect(0,132,1920,816),result.Active);
    }

    [Fact]
    public void Preserve_overlays_setting_persists_and_defaults_off()
    {
        Assert.False(new AppSettings().AutoFitPreserveOverlays);
        Assert.False(new AppSettings().AutoFitPlayback);
        Assert.False(new AppSettings().AutoCropNewRecordings);
        Assert.True(AppSettings.Parse(new AppSettings { AutoCropNewRecordings = true }.ToJson()).AutoCropNewRecordings);
        var s = new AppSettings { AutoFitPlayback = true, AutoFitPreserveOverlays = true };
        var back = AppSettings.Parse(s.ToJson());
        Assert.True(back.AutoFitPlayback && back.AutoFitPreserveOverlays);
        Assert.False(AppSettings.Parse("{}").AutoFitPreserveOverlays);
    }

    [Fact]
    public async Task Watch_badge_toggle_preserve_and_resize_drive_the_real_player()
    {
        string dir = Path.Combine(media.Dir, "watch-autofit");
        Directory.CreateDirectory(dir);
        await MediaFixture.Run(["-f", "lavfi", "-i", "testsrc2=size=640x272:rate=10", "-vf", "pad=640:360:0:44:black,format=yuv420p",
            "-t", "8", "-c:v", "libx264", "-crf", "20", "-g", "10", Path.Combine(dir, "scope.mp4")]);
        var sourceFile = MediaSource.Capture(Path.Combine(dir, "scope.mp4"));
        var proposed = await AutomaticCropExport.AnalyzeRecordingAsync(sourceFile,
            new Muninn.Gallery.ClipDetails(DateTimeOffset.UtcNow, "Test"), true, CancellationToken.None);
        Assert.True(proposed?.IsValid);
        Assert.Equal(276, proposed!.Crop!.Height);
        var database = Path.Combine(media.Dir, "auto-crop.sqlite3");
        var index = new Muninn.Library.LibraryIndex(database);
        await index.SaveEditDraftAsync(sourceFile.Path,sourceFile.Stamp,null,proposed);
        var reopened = await new Muninn.Library.LibraryIndex(database).ReadEditDraftAsync(sourceFile.Path,sourceFile.Stamp);
        Assert.Equal(proposed.Crop,reopened?.State?.Crop);
        await Assert.ThrowsAsync<Muninn.Library.LibraryConflictException>(() =>
            index.SaveEditDraftAsync(sourceFile.Path,sourceFile.Stamp,null,proposed));
        sourceFile.Verify();
        await NativeOverlayTests.Sta(async () =>
        {
            Assert.True(AppSettings.SaveDisabled); Assert.False(NativeWindow.LiveRecorderAllowed);
            var settings = AppSettings.Current;
            var saved = (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex,
                settings.GalleryEditorAutoplay, settings.AutoFitPlayback, settings.AutoFitPreserveOverlays);
            NativeWindow? window = null;
            try
            {
                settings.ClipsFolder = dir; settings.AdditionalClipSources = []; settings.LibraryExclusions = []; settings.EnableLibraryIndex = true;
                settings.GalleryEditorAutoplay = false; settings.AutoFitPlayback = true; settings.AutoFitPreserveOverlays = false;
                MpvPlaybackEngine? engine = null;
                window = new NativeWindow
                {
                    PlaybackEngineFactory = _ => engine = new MpvPlaybackEngine(SharedReplayPlaybackSafetyTests.Headless()),
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000, Top = -16000, Width = 1720, Height = 760,
                    ShowActivated = false, ShowInTaskbar = false,
                };
                window.Show();
                void Resize(double width, double height)
                {
                    window.Width = width;
                    window.Height = height;
                    window.UpdateLayout();

                    // Windows can cap the two HWND dimensions independently. Preserve the
                    // requested layout in DIPs and uniformly fit it inside the actual client.
                    // The Watch page still measures its own stage and places the native surface.
                    var root = window.Root;
                    double scale = Math.Min(1, Math.Min(window.ActualWidth / width, window.ActualHeight / height));
                    Assert.True(scale > 0);
                    root.Width = scale < 1 ? width : double.NaN;
                    root.Height = scale < 1 ? height : double.NaN;
                    root.LayoutTransform = scale < 1 ? new ScaleTransform(scale, scale) : Transform.Identity;
                    window.UpdateLayout();
                    output.WriteLine($"requested {width}x{height}, host {window.RenderSize}, layout {root.RenderSize}, scale {scale:F3}");
                    Assert.InRange(Math.Abs(root.ActualWidth - width), 0, 1);
                    Assert.InRange(Math.Abs(root.ActualHeight - height), 0, 1);
                }
                Resize(1720, 760);
                object? Get(string name) => typeof(NativeWindow).GetField(name, Hidden)!.GetValue(window);
                void Set(string name, object? value) => typeof(NativeWindow).GetField(name, Hidden)!.SetValue(window, value);
                var session = Assert.IsType<NativeLibrarySession>(Get("session"));
                var clips = (await session.Library.PageAsync(new(0, 100, "", true, false), 0, default)).Items;
                Set("clips", clips); Set("libraryReady", true);
                await window.OpenClipAsync(clips.Single(), "Watch");
                PlaybackController Player() => Assert.IsType<PlaybackController>(Get("player"));
                var watch = Assert.IsType<WatchView>(Get("watch"));
                string Badge() => watch.MediaGeometry.Text;
                async Task Until(Func<bool> condition, string label, double seconds = 15)
                {
                    var deadline = DateTime.UtcNow.AddSeconds(seconds);
                    while (DateTime.UtcNow < deadline) { if (condition()) return; await Task.Delay(30); }
                    var surf = typeof(PlaybackController).GetField("_surface", Hidden)!.GetValue(Player())!;
                    string sv = $"visible={surf.GetType().GetProperty("Visible", Hidden | BindingFlags.Public)?.GetValue(surf)} bounds={surf.GetType().GetProperty("Bounds", Hidden | BindingFlags.Public)?.GetValue(surf)}";
                    Assert.Fail($"{label}: autofit={Player().AutoFit} badge='{Badge()}' confirmed={Player().AutoFitConfirmed} surface {sv} lastRect={Get("lastRect")} fit={watch.Fit.RenderSize} slot={watch.VideoSlot.RenderSize} playback={Get("playback")}");
                }
                double SlotAspect() => watch.VideoSlot.ActualHeight > 0 ? watch.VideoSlot.ActualWidth / watch.VideoSlot.ActualHeight : 0;
                bool Shaped(double aspect) => Math.Abs(SlotAspect() - aspect) < .02;
                const double source = 640d / 360, fitted = 640d / 276;

                await Until(() => Player().AutoFit.Active, "auto-fit engages in Watch");
                await Until(() => Badge().StartsWith("Video Auto ", StringComparison.Ordinal), "badge shows the automatic view");
                Assert.Equal(Visibility.Visible, watch.ResolutionBadge.Visibility);
                // The real slot takes the fitted picture's shape, so the bars are actually gone from the screen.
                await Until(() => Shaped(fitted), "slot takes the fitted aspect");
                output.WriteLine($"engaged: {Player().AutoFit}, badge '{Badge()}', confirmed {Player().AutoFitConfirmed}, slot {watch.VideoSlot.ActualWidth}x{watch.VideoSlot.ActualHeight}");

                // Manual zoom from the automatic view keeps the slot (no jump); reset returns to the automatic view.
                var id = ((ClipDto)Get("activeClip")!).Id;
                Player().ZoomAt(200, 100, 120);
                Assert.False(Player().AutoFit.Active); window.UpdateLayout();
                Assert.True(Shaped(fitted), $"manual zoom keeps the slot: {SlotAspect()}");
                Player().ResetViewport(id);
                await Until(() => Player().AutoFit.Active && Shaped(fitted), "reset from manual returns to auto-fit");

                // Shift+C action: off (persisted setting, view released, badge back to 100 %), then on again.
                typeof(NativeWindow).GetMethod("ToggleAutoFitPlayback", Hidden)!.Invoke(window, null);
                Assert.False(settings.AutoFitPlayback);
                await Until(() => !Player().AutoFit.Active && Badge().StartsWith("Video 100%", StringComparison.Ordinal) && Shaped(source), "toggle off releases");
                typeof(NativeWindow).GetMethod("ToggleAutoFitPlayback", Hidden)!.Invoke(window, null);
                Assert.True(settings.AutoFitPlayback);
                await Until(() => Player().AutoFit.Active, "toggle on re-engages");

                // Narrow window: the letterboxed frame is already width limited, so nothing is gained: released.
                Resize(900, 760);
                await Until(() => !Player().AutoFit.Active && Shaped(source), "narrow window releases");
                // The available stage must actually be wide enough to enlarge the picture.
                // Resizing reuses the confirmed crop without a new acquisition.
                var confirmed = Player().AutoFitConfirmed;
                Assert.NotNull(confirmed);
                Resize(3440, 1440);
                await Until(() => watch.Fit.ActualHeight > 0 && watch.Fit.ActualWidth > 2 * watch.Fit.ActualHeight &&
                    Player().AutoFit.Active && Shaped(fitted), "ultrawide Watch layout engages");
                Assert.Equal(confirmed, Player().AutoFitConfirmed);
                Resize(1720, 760);
                await Until(() => Player().AutoFit.Active && Shaped(fitted), "wide window engaged");

                // Preserve overlays reaches the controller through the Watch update path (no overlay here: same view).
                settings.AutoFitPreserveOverlays = true;
                typeof(NativeWindow).GetMethod("UpdatePlayback", Hidden, Type.EmptyTypes)!.Invoke(window, null);
                Assert.True((bool)typeof(PlaybackController).GetField("_autoPreserveOverlays", Hidden)!.GetValue(Player())!);
                await Task.Delay(1200);
                Assert.True(Player().AutoFit.Active);

                // Edit modes never auto-fit.
                await (Task)typeof(NativeWindow).GetMethod("ChangeModeAsync", Hidden)!.Invoke(window, ["Quick Edit"])!;
                await Until(() => !Player().AutoFit.Enabled, "edit mode disables auto-fit");
                output.WriteLine($"cost {Player().AutoFitCost}");

                var view = Assert.IsType<NativeEditView>(Get("edit"));
                Button FindButton(DependencyObject root, string name)
                {
                    return FindButtons(root).Single(b => AutomationProperties.GetAutomationId(b) == name);
                    static IEnumerable<Button> FindButtons(DependencyObject node)
                    {
                        if(node is Button button)yield return button;
                        for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)
                            foreach(var child in FindButtons(System.Windows.Media.VisualTreeHelper.GetChild(node,i)))yield return child;
                    }
                }
                var quick = FindButton(view.QuickFooter,"QuickAspect");
                Assert.True(quick.IsVisible);
                Assert.Equal(AppSettings.ExportReveal, settings.NativeAfterExport);
                var existing = MediaJobs.Current.Snapshot().Select(job => job.Id).ToHashSet();
                MediaJobView[] NewJobs() => MediaJobs.Current.Snapshot().Where(job => !existing.Contains(job.Id)).ToArray();
                var samples = Player().AutoFitCost.Samples;
                typeof(NativeWindow).GetMethod("StartVideoCrop",Hidden)!.Invoke(window,null);
                Assert.NotNull(Get("videoCrop"));
                var quickMenu=view.BuildAspectMenu(quick);
                var auto = quickMenu.Items.OfType<MenuItem>().Single(i => AutomationProperties.GetAutomationId(i) == "QuickAutoFrame");
                Assert.NotEmpty(auto.Items);
                var action = quickMenu.Items.OfType<MenuItem>().Single(i => AutomationProperties.GetAutomationId(i) == "FrameCropBars");
                action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Null(Get("activeOverlay"));
                await Until(() => view.Selection.Crop != null, "live crop applied to draft");
                Assert.Equal(samples,Player().AutoFitCost.Samples);
                Assert.Equal(new EditCrop(0,42,640,276),view.Selection.Crop);
                await Until(() => Player().VideoOutputSize()==(640,276), "player shows cropped pixels");
                Assert.True((bool)Get("previewEdits")!);
                Assert.Null(Get("videoCrop"));
                Assert.Empty(NewJobs());
                view.Undo();
                Assert.Null(view.Selection.Crop);
                Resize(900,760);
                await Until(() => quick.IsVisible && quick.ActualWidth > 0 &&
                    Get("mediaShare") is Button { IsVisible:true, ActualWidth:>0 }, "compact crop and Share");
                await (Task)typeof(NativeWindow).GetMethod("ChangeModeAsync", Hidden)!.Invoke(window, ["Advanced"])!;
                watch.ShowInspector();
                view.SelectTab("Crop");
                await Until(() => view.Inspector.IsVisible && view.Inspector.ActualWidth > 0, "Advanced inspector open");
                window.UpdateLayout();
                var crop = FindButton(view.Inspector,"AdvancedAutoCrop");
                await Until(() => crop.IsVisible && crop.IsEnabled && crop.ActualWidth > 0, "Advanced crop action");
                crop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                MenuItem FrameAction(string id) => crop.ContextMenu!.Items.OfType<MenuItem>().Single(i => AutomationProperties.GetAutomationId(i)==id);
                FrameAction("FrameCropBars").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.NotNull(Get("cropSampling"));
                crop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => Get("cropSampling") == null, "Advanced crop cancelled");
                Assert.Null(view.Selection.Crop);
                crop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                FrameAction("FrameCropBars").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Until(() => view.Selection.Crop != null, "Advanced selected range crop");
                Assert.Equal(new EditCrop(0,42,640,276),view.Selection.Crop);
                Assert.Empty(NewJobs());
                async Task<byte[]> PausedPixels(string name)
                {
                    Player().Command(new(id, PlaybackAction.Pause, null));
                    Player().Command(new(id, PlaybackAction.Seek, 1));
                    await Until(() => Player().TryReadSettledPosition(id, out var position) &&
                        Math.Abs(position - 1) < .01, "same paused source frame");
                    string pixels = Path.Combine(dir, name + ".rgb");
                    string picture = Path.Combine(dir, name + ".png");
                    Assert.True(engine!.Command("screenshot-to-file", picture, "video"));
                    await MediaFixture.Run(["-i", picture, "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "rgb24", pixels]);
                    return File.ReadAllBytes(pixels);
                }
                var beforeZoom = await PausedPixels("before-manual-zoom");
                crop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var manual = FrameAction("FrameManual");
                var controls = Assert.IsType<StackPanel>(((MenuItem)manual.Items[0]).Header);
                var zoom = controls.Children.OfType<Slider>().First();
                zoom.Value = 1.5;
                Assert.Equal(1.5,view.Parts.Selected.Framing!.Start.Scale);
                Assert.True(view.PreviewingEdits);
                Assert.Equal(new EditCrop(0,42,640,276),view.Selection.Crop);
                var afterZoom = await PausedPixels("after-manual-zoom");
                Assert.Equal(beforeZoom.Length, afterZoom.Length);
                Assert.False(beforeZoom.AsSpan().SequenceEqual(afterZoom), "Manual zoom must change decoded pixels.");
                controls.Children.OfType<ComboBox>().Single().SelectedIndex=2;
                zoom.Value=2;
                Assert.Equal(2,view.Parts.Selected.Framing!.End!.Value.Scale);
                Assert.True(view.PreviewingEdits);
                await Until(()=>Player().VideoOutputSize()==(640,276),"animated manual zoom keeps canvas");
                view.AddRangeAt(2);
                Assert.Null(view.Parts.Selected.Framing);
                view.SelectPart(0,false);
                Assert.Equal(2,view.Parts.Selected.Framing!.End!.Value.Scale);
                view.SetFraming(null);
                Assert.Null(view.Parts.Selected.Framing);
                view.Undo();
                Assert.Equal(2,view.Parts.Selected.Framing!.End!.Value.Scale);
                view.SelectPart(1,false);
                crop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                FrameAction("FrameDynamic").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                view.SelectPart(0,false);
                await Until(()=>Get("cropSampling")==null,"stale analysis drained after Part switch");
                Assert.Null(view.Parts.Parts[1].Framing);
                Assert.Equal(2,view.Parts.Selected.Framing!.End!.Value.Scale);
            }
            finally
            {
                if (window != null)
                {
                    await (Task)typeof(NativeWindow).GetMethod("DisposeMediaAsync", Hidden)!.Invoke(window, [false])!;
                    typeof(NativeWindow).GetMethod("DisposeWindow", Hidden)!.Invoke(window, null);
                    window.Close();
                }
                (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex,
                    settings.GalleryEditorAutoplay, settings.AutoFitPlayback, settings.AutoFitPreserveOverlays) = saved;
            }
        });
    }
}
