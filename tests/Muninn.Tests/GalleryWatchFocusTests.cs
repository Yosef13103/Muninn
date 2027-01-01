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
        var other = watch.Queue.Items.Cast<WatchView.QueueEntry>().Single(item => item.Clip.Id != clip.Id);
        watch.Queue.SelectedItem = other;
        await Until(() => !(bool)Field("transition").GetValue(window)! && ((ClipDto?)Field("activeClip").GetValue(window))?.Id == other.Clip.Id);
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

    [Fact]
    public Task Add_audio_keeps_editor_responsive_and_imports_selected_sound() => WithGallery(async (window, clip) =>
    {
        await window.OpenClipAsync(clip, "Advanced");
        var edit = Assert.IsType<NativeEditView>(Field("edit").GetValue(window));
        var tab = Visuals(window).OfType<RadioButton>().Single(b => AutomationProperties.GetAutomationId(b)=="InspectorTabAudio");
        tab.IsChecked = true;
        window.UpdateLayout();
        var button = FindButton(window,"AddExternalSound");
        var timelineAdd = FindButton(window,"TimelineAddAudio");
        Assert.Equal(AutomationProperties.GetName(button), AutomationProperties.GetName(timelineAdd));
        Assert.True(timelineAdd.IsEnabled && timelineAdd.IsVisible);
        edit.SelectTab("Export");
        Assert.False(tab.IsChecked);
        using var release = new ManualResetEventSlim();
        int opened = 0;
        window.SoundPicker = () =>
        {
            Interlocked.Increment(ref opened);
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            return [media.TwoTracks];
        };
        Click(timelineAdd);
        await Until(() => Volatile.Read(ref opened)==1);
        try
        {
            Click(button);
            await window.Dispatcher.InvokeAsync(() => Assert.False((bool)Field("transition").GetValue(window)!));
            Assert.Empty(edit.Selection.ExternalSounds);
        }
        finally { release.Set(); }
        await Until(() => !(bool)Field("pickingSound").GetValue(window)! && !(bool)Field("transition").GetValue(window)!);
        Assert.Equal(1,opened);
        Assert.Single(edit.Selection.ExternalSounds);
        Assert.True(tab.IsChecked);
    });

    [Fact]
    public Task Up_next_scrolls_across_pages_without_changing_playback() => WithGallery(async (window, clip) =>
    {
        await window.OpenClipAsync(clip, "Watch");
        var queue = ((WatchView)Field("watch").GetValue(window)!).Queue;
        window.UpdateLayout();
        var scroll = Visuals(queue).OfType<ScrollViewer>().First();
        Assert.True(queue.Items.Count >= 100);
        scroll.ScrollToBottom();
        await Until(() => queue.Items.Count == 115);
        scroll.ScrollToBottom();
        await Until(() => queue.ItemContainerGenerator.ContainerFromIndex(114) is ListBoxItem {Content: Grid});
        Assert.True(Visuals(queue).OfType<ListBoxItem>().Count() < 50);
        Assert.Equal(clip.Id, ((WatchView.QueueEntry)queue.SelectedItem).Clip.Id);
        scroll.ScrollToTop();
        await Until(() => queue.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem {Content: Grid});
        Assert.Equal(clip.Id, ((ClipDto)Field("activeClip").GetValue(window)!).Id);
    }, extra: 113, timeoutSeconds: 60);

    [Fact]
    public Task Up_next_autoplays_until_explicit_pause_then_follows_resume() => WithGallery(async (window, clip) =>
    {
        await window.OpenClipAsync(clip, "Watch");
        var queue = ((WatchView)Field("watch").GetValue(window)!).Queue;
        var first = queue.SelectedIndex;
        PlaybackStateDto? State() => (PlaybackStateDto?)Field("playback").GetValue(window);
        async Task Switch(int index, bool paused)
        {
            queue.SelectedIndex = index;
            string id = ((WatchView.QueueEntry)queue.Items[index]).Clip.Id;
            await Until(() => !(bool)Field("transition").GetValue(window)! &&
                State() is { Status: PlaybackStateDto.Ready } state && state.Id == id && state.Paused == paused &&
                (paused || state.PositionSeconds > 0));
        }
        await Switch(1-first, false);
        KeyDown(FindButton(window,"Backtolibrary"), Key.Space);
        await Until(() => State()?.Paused == true);
        await Switch(first, true);
        await Switch(1-first, true);
        KeyDown(FindButton(window,"Backtolibrary"), Key.Space);
        await Until(() => State()?.Paused == false);
        await Switch(first, false);
    }, timeoutSeconds: 60);

    private async Task WithGallery(Func<NativeWindow, ClipDto, Task> run, string? mixerSource = null, Func<IntPtr, IPlaybackEngine>? engine = null, int timeoutSeconds = 25, int extra = 0)
    {
        var dir = Directory.CreateDirectory(Path.Combine(media.Dir, "focus-" + Guid.NewGuid().ToString("N")));
        for(int i=0;i<extra;i++)
        {
            var path=Path.Combine(dir.FullName,$"older-{i}.mp4");
            File.Copy(media.TwoTracks,path);
            File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-i-1));
        }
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
