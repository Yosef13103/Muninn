using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Muninn.Media;
using Muninn.NativeUi;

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
                // The one-time rail offer starts an isolated preview.
                Click(Find<Button>(window, "StartMediaTour"));
                var stops = NativeWindow.MediaTourStops;
                Assert.Equal(["parts", "crop", "export"], stops.TakeLast(3).Select(s => s.Key));
                for (int i = 0; i < stops.Length; i++)
                {
                    string title = GuideText.Get($"tour.media.{stops[i].Key}.title");
                    await Until(() => window.MediaTourStopIndex == i && Card(window).Heading == title && window.MediaTourCoach!.MarkerCount == stops[i].Anchors.Length,
                        $"stop {stops[i].Key} with every marker");
                    Assert.Null(Get(window, "activeClip"));
                    Assert.Null(Get(window, "watch"));
                    if (i > 0)
                    {
                        var movie = Assert.Single(NativeWindow.MediaTourDescendants(window.Body).OfType<MediaElement>());
                        Assert.True(movie.IsMuted);
                        if (movie.Source != null)
                        {
                            Assert.Equal("Lake.mp4", Path.GetFileName(movie.Source.LocalPath));
                            Assert.True(File.Exists(movie.Source.LocalPath));
                        }
                    }
                    if (i > 1) Assert.True(Find<Button>(window, "TourExport").IsVisible);
                    await CheckNextHit(window);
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
                        await Until(() => Card(window).Heading == GuideText.Get("tour.media.player.title") && window.MediaTourStopIndex == 1, "back to the player");
                        Click(Card(window).Next);
                        await Until(() => Card(window).Heading == title && window.MediaTourCoach!.MarkerCount == stops[2].Anchors.Length, "trim again");
                    }
                    Assert.Equal(i == stops.Length - 1 ? GuideText.Get("tour.media.finish") : GuideText.Format("tour.next", GuideText.Get($"tour.media.{stops[i + 1].Key}.title")),
                        (string)card.Next.Content);
                    Click(card.Next);
                }
                await Until(() => !window.MediaTourActive && (string?)Get(window, "page") == "Clips", "finish on Clips");
                Assert.False(window.MediaTourCoach!.IsVisible);

                Assert.Null(Get(window, "tourPreview"));
                Assert.True(AppSettings.Current.MediaTourOffered);
                Assert.DoesNotContain(NativeWindow.MediaTourDescendants(window.Root).OfType<Button>(),
                    b => AutomationProperties.GetAutomationId(b) == "StartMediaTour");

                // Escape on the video step returns to the original gallery.
                await window.StartMediaTourAsync();
                Click(Card(window).Next);
                await Until(() => Card(window).Heading == GuideText.Get("tour.media.player.title"), "player stop");
                var start = Card(window).Next;
                var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(start), Environment.TickCount, Key.Escape)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                start.RaiseEvent(escape);
                Assert.True(escape.Handled);
                Assert.False(window.MediaTourActive);
                Assert.Equal("Clips", Get(window, "page"));

                // Settings retains the tour once the rail offer has gone.
                Click(Find<Button>(window, "NavSettings"));
                await Until(() => window.OtherWorkspace.Content is NativeSettingsView, "settings");
                ((NativeSettingsView)window.OtherWorkspace.Content).SelectFromShell("general");
                window.UpdateLayout();
                Click(Find<Button>(window, "StartMediaTourFromSettings"));
                await Until(() => window.MediaTourStopIndex == 0 && Card(window).Heading == GuideText.Get("tour.media.clips.title"), "restart");
                Click(Card(window).End);
                Assert.False(window.MediaTourActive);
                Assert.Equal("Clips", Get(window, "page"));
            });
            Assert.Equal(before, Snapshot(dir));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Tour_without_clips_reaches_all_eight_stops_and_leaves_an_empty_library()
    {
        string dir = NewFolder();
        try
        {
            await WithWindow(dir, async window =>
            {
                window.Width = 900;
                window.Height = 600;
                window.UpdateLayout();
                Click(Find<Button>(window, "StartMediaTour"));
                await Until(() => window.MediaTourActive && Card(window).Heading.Length > 0, "empty tour");
                var card = Card(window);
                Assert.False(card.Back.IsEnabled);
                for (int i = 0; i < NativeWindow.MediaTourStops.Length; i++)
                {
                    var stop = NativeWindow.MediaTourStops[i];
                    await Until(() => card.Heading == GuideText.Get($"tour.media.{stop.Key}.title"), stop.Key);
                    Assert.Null(Get(window, "activeClip"));
                    await CheckNextHit(window);
                    Click(card.Next);
                }
                Assert.Empty(Directory.GetFiles(dir, "*", SearchOption.AllDirectories));
                await Until(() => !window.MediaTourActive, "finish");
                Assert.Equal("Clips", Get(window, "page"));
            });
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    private static async Task CheckNextHit(NativeWindow window)
    {
        var next = Card(window).Next;
        await Task.Delay(400);
        window.UpdateLayout();
        var center = next.TranslatePoint(new Point(next.ActualWidth / 2, next.ActualHeight / 2), window.Root);
        Assert.True(new Rect(window.Root.RenderSize).Contains(center), $"Step {window.MediaTourStopIndex} Next is offscreen");
        var hit = Assert.IsAssignableFrom<DependencyObject>(window.Root.InputHitTest(center));
        Assert.True(hit == next || next.IsAncestorOf(hit), $"Step {window.MediaTourStopIndex} hit {hit}");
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
        var saved = (settings.MediaTourOffered, settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex, settings.GalleryEditorAutoplay);
        NativeWindow? window = null;
        try
        {
            settings.ClipsFolder = dir; settings.AdditionalClipSources = []; settings.LibraryExclusions = []; settings.EnableLibraryIndex = true;
            settings.GalleryEditorAutoplay = false;
            settings.MediaTourOffered = false;
            window = new NativeWindow
            {
                PlaybackEngineFactory = _ => throw new InvalidOperationException("Tour must never open a native playback window."),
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
            (settings.MediaTourOffered, settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex, settings.GalleryEditorAutoplay) = saved;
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
