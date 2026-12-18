using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Web;
using Xunit.Abstractions;

namespace QuickClip.Tests;

/// <summary>
/// The real Watch page in a real <see cref="NativeWindow"/>, shown off-screen without activation (no focus, taskbar or
/// desktop change), isolated settings (save disabled), generated clip, headless decoder: auto-fit engages from the
/// setting, the badge says so, the Shift+C action toggles and persists it, preserve-overlays reaches the controller,
/// and window resizes re-evaluate the benefit. Physical key routing (Keyboard.Modifiers) and true fullscreen (which would
/// cover the owner's monitor) are deliberately not driven; a monitor-sized off-screen resize stands in for the latter.
/// </summary>
[Collection("media")]
public sealed class AutoFitWatchControlsTests(MediaFixture media, ITestOutputHelper output)
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public void Preserve_overlays_setting_persists_and_defaults_off()
    {
        Assert.False(new AppSettings().AutoFitPreserveOverlays);
        Assert.False(new AppSettings().AutoFitPlayback);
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
                window = new NativeWindow
                {
                    PlaybackEngineFactory = _ => new MpvPlaybackEngine(SharedReplayPlaybackSafetyTests.Headless()),
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000, Top = -16000, Width = 1720, Height = 760,
                    ShowActivated = false, ShowInTaskbar = false,
                };
                window.Show();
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
                    Assert.Fail($"{label}: autofit={Player().AutoFit} badge='{Badge()}' confirmed={Player().AutoFitConfirmed} surface {sv} lastRect={Get("lastRect")} slot={watch.VideoSlot.ActualWidth}x{watch.VideoSlot.ActualHeight} playback={Get("playback")}");
                }
                void Resize(double w, double h) { window.Width = w; window.Height = h; window.UpdateLayout(); }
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
                // Monitor-sized (fullscreen-like) and back to wide: engaged again without a new acquisition.
                Resize(3440, 1440);
                await Until(() => Player().AutoFit.Active, "monitor-sized window engages");
                Resize(1720, 760);
                await Until(() => Player().AutoFit.Active && Shaped(fitted), "wide window engaged");

                // Preserve overlays reaches the controller through the Watch update path (no overlay here: same view).
                settings.AutoFitPreserveOverlays = true;
                typeof(NativeWindow).GetMethod("UpdatePlayback", Hidden, Type.EmptyTypes)!.Invoke(window, null);
                Assert.True((bool)typeof(PlaybackController).GetField("_autoPreserveOverlays", Hidden)!.GetValue(Player())!);
                await Task.Delay(1200);
                Assert.True(Player().AutoFit.Active);

                var crop = Assert.IsType<Button>(Get("automaticCropButton"));
                Assert.False(crop.IsVisible);
                Assert.Equal("EditorAutomaticCrop", AutomationProperties.GetAutomationId(crop));
                // Edit modes never auto-fit.
                await (Task)typeof(NativeWindow).GetMethod("ChangeModeAsync", Hidden)!.Invoke(window, ["Quick Edit"])!;
                await Until(() => !Player().AutoFit.Enabled, "edit mode disables auto-fit");
                output.WriteLine($"cost {Player().AutoFitCost}");

                await Until(() => crop.IsVisible && crop.IsEnabled && crop.ActualWidth > 0, "Quick Edit crop action");
                var view = Assert.IsType<NativeEditView>(Get("edit"));
                var draft = view.Selection;
                Assert.Equal(AppSettings.ExportNothing, settings.NativeAfterExport);
                var existing = MediaJobs.Current.Snapshot().Select(job => job.Id).ToHashSet();
                MediaJobView[] NewJobs() => MediaJobs.Current.Snapshot().Where(job => !existing.Contains(job.Id)).ToArray();
                Task<AutomaticCropPlan?> Preview() => (Task<AutomaticCropPlan?>)typeof(NativeWindow)
                    .GetMethod("PreviewAutomaticCropAsync", Hidden)!.Invoke(window, [id, draft, CancellationToken.None])!;
                Button ActionButton(string name)
                {
                    var overlay = Assert.IsType<NativeOverlaySession>(Get("activeOverlay"));
                    var buttons = Assert.IsType<WrapPanel>(overlay.FixedActions).Children.OfType<Button>();
                    return buttons.Single(b => AutomationProperties.GetAutomationId(b) == name);
                }

                var cancelled = Preview();
                Assert.False(ActionButton("ConfirmAutomaticCrop").IsEnabled);
                ActionButton("CancelAutomaticCrop").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Null(await cancelled);
                Assert.Same(draft, view.Selection);
                var preview = Preview();
                var confirm = ActionButton("ConfirmAutomaticCrop");
                await Until(() => confirm.IsEnabled || preview.IsCompleted, "crop preview");
                if (preview.IsFaulted) await preview;
                Assert.True(confirm.IsEnabled);
                confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var result = Assert.IsType<AutomaticCropPlan>(await preview);
                Assert.Equal((640, 276), result.Canvas);
                Assert.Single(result.Previews);
                Assert.Same(draft, view.Selection);
                Assert.Empty(NewJobs());

                typeof(NativeWindow).GetMethod("StartVideoCrop",Hidden)!.Invoke(window,null);
                Assert.NotNull(Get("videoCrop"));
                crop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => Get("activeOverlay") != null, "Auto crop opens preview");
                var apply = ActionButton("ConfirmAutomaticCrop");
                await Until(() => apply.IsEnabled, "crop ready to apply");
                Assert.Empty(NewJobs());
                apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => view.Selection.Crop != null, "crop applied to draft");
                Assert.Equal(result.Selection.Crop,view.Selection.Crop);
                Assert.True((bool)Get("previewEdits")!);
                Assert.Null(Get("videoCrop"));
                Assert.Empty(NewJobs());
                view.Undo();
                Assert.Null(view.Selection.Crop);
                Resize(900,760);
                await Until(() => crop.IsVisible && crop.ActualWidth > 0 && 
                    Get("mediaShare") is Button { IsVisible:true, ActualWidth:>0 }, "compact crop and Share");
                await (Task)typeof(NativeWindow).GetMethod("ChangeModeAsync", Hidden)!.Invoke(window, ["Advanced"])!;
                await Until(() => crop.IsVisible && crop.IsEnabled && crop.ActualWidth > 0, "Advanced crop action");
                crop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => Get("activeOverlay") != null, "Advanced crop opens preview");
                ActionButton("CancelAutomaticCrop").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => Get("activeOverlay") == null, "Advanced crop cancelled");
                Assert.Empty(NewJobs());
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
