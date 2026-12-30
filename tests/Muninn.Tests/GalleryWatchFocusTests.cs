using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Muninn.Media;
using Muninn.NativeUi;
using Muninn.Web;

namespace Muninn.Tests;

[Collection("Exclusive routing settings file")]
public sealed partial class GalleryWatchFocusTests(MediaFixture media, Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<MediaFixture>
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    [Theory]
    [InlineData("retain", false)]
    [InlineData("remove", false)]
    [InlineData("retain", true)]
    public Task Delayed_search_preserves_the_current_clip_action_or_search(string query, bool moveFocus) =>
        WithGallery(async (window, clip) =>
        {
            var select = FindButton(window, "Select" + clip.Id);
            var search = (TextBox)window.FindName("Search");
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Field("diskRefresh").SetValue(window, gate.Task);
            search.Text = query;
            FocusManager.SetFocusedElement(window, select);
            try
            {
                await Until(() => (bool)Field("loading").GetValue(window)!);
                await Task.Delay(320);
                window.UpdateLayout();
                Assert.Same(select, FindButton(window, "Select" + clip.Id));
                Assert.Same(select, FocusManager.GetFocusedElement(window));
                if (moveFocus) FocusManager.SetFocusedElement(window, FindButton(window, "Sort"));
            }
            finally { gate.TrySetResult(); }
            await Until(() => !(bool)Field("loading").GetValue(window)!);
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (moveFocus) Assert.Same(FindButton(window, "Sort"), FocusManager.GetFocusedElement(window));
            else if (query == "remove") Assert.Same(search, FocusManager.GetFocusedElement(window));
            else
            {
                var current = FindButton(window, "Select" + clip.Id);
                Assert.Same(current, FocusManager.GetFocusedElement(window));
                Assert.True(current.IsLoaded);
                Click(current);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                current = FindButton(window, "Select" + clip.Id);
                Assert.Equal("Deselect " + clip.Title, AutomationProperties.GetName(current));
                Assert.Equal("Selected", AutomationProperties.GetItemStatus(current));
                Assert.Equal("Selected", AutomationProperties.GetItemStatus(FindButton(window, "Clip" + clip.Id)));
            }
        });

    [Fact]
    public Task Background_reconciliation_retains_action_by_identity() => WithGallery(async (window, clip) =>
    {
        var favorite = FindButton(window, "Favorite" + clip.Id);
        FocusManager.SetFocusedElement(window, favorite);
        Field("newest").SetValue(window, false);
        await window.RefreshAsync(false, preserveScroll: true, background: true);
        var replacement = FindButton(window, "Favorite" + clip.Id);
        Assert.NotSame(favorite, replacement);
        Assert.Same(replacement, FocusManager.GetFocusedElement(window));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Pending_return_yields_to_new_focus_or_superseding_refresh(bool moveFocus) => WithGallery(async (window, clip) =>
    {
        await OpenCard(window, clip);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Field("diskRefresh").SetValue(window, gate.Task);
        var search = (UIElement)window.FindName("Search");
        UIElement expected = search;
        Task? newer = null;
        try
        {
            Click(FindButton(window, "Backtolibrary"));
            await Until(() => window.IsGallery && (bool)Field("loading").GetValue(window)!);
            if (moveFocus) FocusManager.SetFocusedElement(window, expected = FindButton(window, "Sort"));
            else newer = window.RefreshAsync(false);
        }
        finally { gate.TrySetResult(); }
        if (newer != null) await newer;
        await Until(() => !(bool)Field("loading").GetValue(window)!);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Same(expected, FocusManager.GetFocusedElement(window));
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task Watch_returns_to_launch_card(bool escape, bool filteredOut) => WithGallery(async (window, clip) =>
    {
        await OpenCard(window, clip);
        if (filteredOut)
        {
            ((TextBox)window.FindName("Search")).Text = "remove";
            await Task.Delay(250);
        }
        if (escape) KeyDown(FindButton(window, "Backtolibrary"), Key.Escape);
        else Click(FindButton(window, "Backtolibrary"));
        await Until(() => window.IsGallery && !(bool)Field("loading").GetValue(window)! &&
            ((ListBox)window.FindName("GalleryList")).Items.Cast<NativeGalleryRow>().Any(r => r.Kind == "cards"));
        var expected = filteredOut ? (FrameworkElement)window.FindName("Search") : FindButton(window, "Clip" + clip.Id);
        Assert.Same(expected, FocusManager.GetFocusedElement(window));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Only_gallery_card_entry_tracks_an_origin_across_watch_queue_changes(bool cardEntry) => WithGallery(async (window, clip) =>
    {
        if (cardEntry) await OpenCard(window, clip);
        else await window.OpenClipAsync(clip, "Watch");
        var watch = (WatchView)Field("watch").GetValue(window)!;
        var back = FindButton(window, "Backtolibrary");
        var other = watch.Queue.Items.OfType<ListBoxItem>().Single(item => item.Tag is ClipDto c && c.Id != clip.Id);
        watch.Queue.SelectedItem = other;
        await Until(() => !(bool)Field("transition").GetValue(window)! && ((ClipDto?)Field("activeClip").GetValue(window))?.Id == ((ClipDto)other.Tag).Id);
        Assert.Same(watch, Field("watch").GetValue(window));
        Assert.Same(back, FindButton(window, "Backtolibrary"));
        Click(back);
        await Until(() => window.IsGallery && !(bool)Field("loading").GetValue(window)! &&
            ((ListBox)window.FindName("GalleryList")).Items.Cast<NativeGalleryRow>().Any(r => r.Kind == "cards"));
        var original = FindButton(window, "Clip" + clip.Id);
        if (cardEntry) Assert.Same(original, FocusManager.GetFocusedElement(window));
        else Assert.NotSame(original, FocusManager.GetFocusedElement(window));
    });

    [Fact]
    public Task Fullscreen_keys_update_action_trim_and_displaced_focus() => WithGallery(async (window, clip) =>
    {
        await OpenCard(window, clip);
        var back = FindButton(window, "Backtolibrary");
        var full = FindButton(window, "Playbackfullscreen");
        var trim = FindButton(window, "Playbackquick");
        // Opening the workspace can finish before the decoder enables playback controls.
        await Until(() => full.IsEnabled);
        var initial = AutomationProperties.GetName(full);
        Assert.Equal(initial, full.ToolTip);
        FocusManager.SetFocusedElement(window, back);
        KeyDown(back, Key.F11);
        Assert.False(back.IsVisible);
        Assert.False(trim.IsVisible);
        Assert.Contains("Exit", AutomationProperties.GetName(full));
        Assert.Equal(AutomationProperties.GetName(full), full.ToolTip);
        var video = ((WatchView)Field("watch").GetValue(window)!).VideoSlot;
        Assert.Same(video, FocusManager.GetFocusedElement(window));
        KeyDown(video, Key.Escape);
        Assert.True(back.IsVisible && trim.IsVisible);
        Assert.Equal(initial, AutomationProperties.GetName(full));
        Assert.Equal(initial, full.ToolTip);
        Assert.Same(back, FocusManager.GetFocusedElement(window));
        FocusManager.SetFocusedElement(window, full);
        Assert.Same(full, FocusManager.GetFocusedElement(window));
        KeyDown(full, Key.F11);
        Assert.Same(full, FocusManager.GetFocusedElement(window));
        KeyDown(full, Key.Escape);
        Assert.Same(full, FocusManager.GetFocusedElement(window));
        FocusManager.SetFocusedElement(window, back);
        KeyDown(back, Key.F11);
        FocusManager.SetFocusedElement(window, full);
        KeyDown(full, Key.Escape);
        Assert.Same(full, FocusManager.GetFocusedElement(window));
    });

    private async Task WithGallery(Func<NativeWindow, ClipDto, Task> run, string? mixerSource = null, Func<IntPtr, IPlaybackEngine>? engine = null, int timeoutSeconds = 25)
    {
        var dir = Directory.CreateDirectory(Path.Combine(media.Dir, "focus-" + Guid.NewGuid().ToString("N")));
        string retained = mixerSource ?? media.TwoTracks;
        File.Copy(retained, Path.Combine(dir.FullName, "retain" + Path.GetExtension(retained)));
        if (mixerSource == null) File.Copy(media.TwoTracks, Path.Combine(dir.FullName, "remove.mp4"));
        await NativeOverlayTests.Sta(async () =>
        {
            Assert.True(AppSettings.SaveDisabled);
            Assert.False(NativeWindow.LiveRecorderAllowed);
            var settings = AppSettings.Current;
            var prior = (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex);
            NativeWindow? window = null;
            try
            {
                settings.ClipsFolder = dir.FullName;
                settings.AdditionalClipSources = [];
                settings.LibraryExclusions = [];
                settings.EnableLibraryIndex = true;
                window = new NativeWindow
                {
                    PlaybackEngineFactory = engine ?? (_ => new MpvPlaybackEngine(SharedReplayPlaybackSafetyTests.Headless())),
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000, Top = -16000,
                    Width = 1440, Height = 900, ShowActivated = false, ShowInTaskbar = false
                };
                // Exercise the normal F11 monitor-size command. Pin this fixture HWND off-screen
                // during every move, including the native SetWindowPos inside that command.
                window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).AddHook(KeepOffscreen);
                Field("libraryReady").SetValue(window, true);
                window.Show();
                await window.RefreshAsync(true);
                window.UpdateLayout();
                var clip = ((ClipDto[])Field("clips").GetValue(window)!).Single(c => c.Title.Contains("retain"));
                await run(window, clip);
            }
            finally
            {
                if (window != null)
                {
                    await (Task)typeof(NativeWindow).GetMethod("DisposeMediaAsync", Private)!.Invoke(window, [false])!;
                    typeof(NativeWindow).GetMethod("DisposeWindow", Private)!.Invoke(window, null);
                    window.Close();
                }
                (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex) = prior;
            }
        }, timeoutSeconds);
    }

    private static IntPtr KeepOffscreen(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0046) // WM_WINDOWPOSCHANGING, WINDOWPOS.x/y after the two handles
        {
            Marshal.WriteInt32(lParam, 2 * IntPtr.Size, -16000);
            Marshal.WriteInt32(lParam, 2 * IntPtr.Size + sizeof(int), -16000);
        }
        return IntPtr.Zero;
    }

    private static async Task OpenCard(NativeWindow window, ClipDto clip)
    {
        var card = FindButton(window, "Clip" + clip.Id);
        FocusManager.SetFocusedElement(window, card);
        Click(card);
        await Until(() => !window.IsGallery && !(bool)Field("transition").GetValue(window)!);
    }

    private static FieldInfo Field(string name) => typeof(NativeWindow).GetField(name, Private)!;
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void KeyDown(UIElement source, Key key)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(source), Environment.TickCount, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        source.RaiseEvent(args);
        Assert.True(args.Handled);
    }
    private static Button FindButton(NativeWindow window, string id) =>
        Visuals(window).OfType<Button>().Single(b => b.IsVisible && AutomationProperties.GetAutomationId(b) == id);
    private static IEnumerable<DependencyObject> Visuals(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Visuals(child)) yield return nested;
        }
    }
    private static async Task Until(Func<bool> ready)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!ready() && DateTime.UtcNow < deadline) await Task.Delay(20);
        Assert.True(ready());
    }
}
