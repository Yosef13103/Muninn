using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Muninn.Media;
using Muninn.NativeUi;
using Muninn.Web;

namespace Muninn.Tests;

// The clips and editor tour, on a real window over synthetic clips.
// The window reads AppSettings.Current asynchronously while the gallery loads.
[Collection("Exclusive profile settings")]
public sealed class NativeMediaTourTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task Tour_walks_the_library_player_and_editor_on_real_controls_and_changes_nothing()
    {
        string dir = NewFolder();
        try
        {
            foreach (var name in new[] { "first", "second" })
                await MediaFixture.Run(["-f", "lavfi", "-i", "testsrc2=size=640x360:rate=30", "-f", "lavfi", "-i", "sine=frequency=400:sample_rate=48000",
                    "-t", "3", "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", Path.Combine(dir, name + ".mp4")]);
            var before = Snapshot(dir);
            await WithWindow(dir, async window =>
            {
                await Until(() => NativeWindow.MediaTourDescendants(window.Root).OfType<Button>()
                    .Count(b => b.IsVisible && AutomationProperties.GetAutomationId(b) is { Length: > 4 } id && id.StartsWith("Clip", StringComparison.Ordinal)) >= 2, "clip tiles");
                // The Clips header button starts the tour.
                Click(Find<Button>(window, "StartMediaTour"));
                var stops = NativeWindow.MediaTourStops;
                Assert.Equal(["parts", "crop", "export"], stops.TakeLast(3).Select(s => s.Key));
                for (int i = 0; i < stops.Length; i++)
                {
                    string title = GuideText.Get($"tour.media.{stops[i].Key}.title");
                    await Until(() => window.MediaTourStopIndex == i && Card(window).Heading == title && window.MediaTourCoach!.MarkerCount == stops[i].Anchors.Length,
                        $"stop {stops[i].Key} with every marker");
                    Assert.Equal(stops[i].Mode, Get(window, stops[i].Mode == "Clips" ? "page" : "mode"));
                    if (stops[i].Mode != "Watch" && stops[i].Mode != "Clips")
                    {
                        window.UpdateLayout();
                        var menu = Find<Button>(window, "ExportMenu");
                        var right = menu.TranslatePoint(new Point(menu.ActualWidth, 0), window.MediaHeader).X;
                        Assert.InRange(right, window.MediaHeader.ActualWidth - 2, window.MediaHeader.ActualWidth + 1);
                    }
                    var card = Card(window);
                    if (stops[i].InspectorTab is { } tab)
                        Assert.True(Find<RadioButton>(window, "InspectorTab" + tab).IsChecked);
                    if (stops[i].Key == "parts")
                    {
                        await Task.Delay(500);
                        var part = Find<StackPanel>(window, "KeptParts");
                        Assert.NotEmpty(part.Children.Cast<UIElement>());
                        var bounds = part.TransformToVisual(card).TransformBounds(new Rect(part.RenderSize));
                        Assert.False(bounds.IntersectsWith(new Rect(card.RenderSize)), "The card hides the parts list");
                    }
                    Assert.Equal(stops[i].Anchors.Length, card.Legend.Children.Count);
                    Assert.Equal(i > 0, card.Back.IsEnabled);
                    if (i == 2)
                    {
                        // Back returns to the player; Next comes back here.
                        Click(card.Back);
                        await Until(() => Card(window).Heading == GuideText.Get("tour.media.player.title") && (string?)Get(window, "mode") == "Watch", "back to the player");
                        Click(Card(window).Next);
                        await Until(() => Card(window).Heading == title && window.MediaTourCoach!.MarkerCount == stops[2].Anchors.Length, "trim again");
                    }
                    Assert.Equal(i == stops.Length - 1 ? GuideText.Get("tour.media.finish") : GuideText.Format("tour.next", GuideText.Get($"tour.media.{stops[i + 1].Key}.title")),
                        (string)card.Next.Content);
                    Click(card.Next);
                }
                await Until(() => !window.MediaTourActive && (string?)Get(window, "page") == "Clips", "finish on Clips");
                Assert.False(window.MediaTourCoach!.IsVisible);

                // Leaving the tour's page by hand ends it where the user went.
                await window.StartMediaTourAsync();
                Click(Card(window).Next);
                await Until(() => Card(window).Heading == GuideText.Get("tour.media.player.title"), "player stop");
                Click(Find<Button>(window, "Backtolibrary"));
                await Until(() => !window.MediaTourActive && (string?)Get(window, "page") == "Clips", "ended by navigation");

                // A manual mode switch must not leave the player card over the editor.
                await window.StartMediaTourAsync();
                Click(Card(window).Next);
                await Until(() => Card(window).Heading == GuideText.Get("tour.media.player.title"), "player before mode switch");
                Click(Find<Button>(window, "Playbackquick"));
                await Until(() => (string?)Get(window, "page") == "Editor", "manual editor entry");
                Assert.False(window.MediaTourActive);
                Click(Find<Button>(window, "Backtolibrary"));
                await Until(() => (string?)Get(window, "page") == "Clips", "return from editor");

                // Escape from a gallery control must not clear selection and leave the tour running.
                await window.StartMediaTourAsync();
                var start = Find<Button>(window, "StartMediaTour");
                var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(start), Environment.TickCount, Key.Escape)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                start.RaiseEvent(escape);
                Assert.True(escape.Handled);
                Assert.False(window.MediaTourActive);
                Assert.Equal("Clips", Get(window, "page"));

                // End closes it in place.
                await window.StartMediaTourAsync();
                await Until(() => window.MediaTourStopIndex == 0, "restart");
                Click(Card(window).End);
                Assert.False(window.MediaTourActive);
                Assert.Equal("Clips", Get(window, "page"));
            });
            Assert.Equal(before, Snapshot(dir));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Tour_without_clips_is_one_step_that_says_how_to_get_one()
    {
        string dir = NewFolder();
        try
        {
            await WithWindow(dir, async window =>
            {
                Click(Find<Button>(window, "StartMediaTour"));
                await Until(() => window.MediaTourActive && Card(window).Heading.Length > 0, "empty tour");
                var card = Card(window);
                Assert.Equal(GuideText.Get("tour.media.empty.title"), card.Heading);
                Assert.Equal(GuideText.Get("tour.media.finish"), (string)card.Next.Content);
                Assert.Equal(0, window.MediaTourCoach!.MarkerCount);
                Assert.False(card.Back.IsEnabled);
                Click(card.Next);
                await Until(() => !window.MediaTourActive, "finish");
                Assert.Equal("Clips", Get(window, "page"));
            });
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    private static string NewFolder()
    {
        string dir = Path.Combine(Path.GetTempPath(), "media-tour-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string Snapshot(string dir) => string.Join("|", Directory.GetFiles(dir, "*.mp4", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal).Select(f => $"{Path.GetFileName(f)}:{new FileInfo(f).Length}:{File.GetLastWriteTimeUtc(f).Ticks}"));

    private static Task WithWindow(string dir, Func<NativeWindow, Task> body) => NativeOverlayTests.Sta(async () =>
    {
        var settings = AppSettings.Current;
        var saved = (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex, settings.GalleryEditorAutoplay);
        NativeWindow? window = null;
        try
        {
            settings.ClipsFolder = dir; settings.AdditionalClipSources = []; settings.LibraryExclusions = []; settings.EnableLibraryIndex = true;
            settings.GalleryEditorAutoplay = false;
            window = new NativeWindow
            {
                PlaybackEngineFactory = _ => new MpvPlaybackEngine(SharedReplayPlaybackSafetyTests.Headless()),
                Left = -20000, Top = -20000, Width = 1440, Height = 900, ShowActivated = false, ShowInTaskbar = false,
            };
            window.Show();
            await Until(() => Get(window, "libraryReady") is true, "library");
            await body(window);
        }
        finally
        {
            if (window != null)
            {
                await (Task)typeof(NativeWindow).GetMethod("DisposeMediaAsync", Flags)!.Invoke(window, [false])!;
                typeof(NativeWindow).GetMethod("DisposeWindow", Flags)!.Invoke(window, null);
                window.Close();
            }
            (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex, settings.GalleryEditorAutoplay) = saved;
        }
    }, 120);

    private static object? Get(NativeWindow window, string field) => typeof(NativeWindow).GetField(field, Flags)!.GetValue(window);

    private static NativeTourCard Card(NativeWindow window) => (NativeTourCard)window.MediaTourCoach!.HostedContent;

    private static T Find<T>(NativeWindow window, string id) where T : FrameworkElement =>
        NativeWindow.MediaTourDescendants(window.Root).OfType<T>().FirstOrDefault(e => e.IsVisible && AutomationProperties.GetAutomationId(e) == id)
        ?? throw new InvalidOperationException(id + " not found");

    private static void Click(ButtonBase button)
    {
        Assert.True(button.IsEnabled, AutomationProperties.GetAutomationId(button) + " is enabled");
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    private static async Task Until(Func<bool> done, string what, int timeoutMs = 15000)
    {
        for (int waited = 0; !done(); waited += 25)
        {
            if (waited > timeoutMs) throw new TimeoutException("Timed out waiting for " + what);
            await Task.Delay(25);
        }
    }
}
