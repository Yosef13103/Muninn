using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Muninn.Media;
using Muninn.NativeUi;

namespace Muninn.Tests;

[Collection("WPF controls")]
public sealed class NativeA2PlayerEditorContinuityTests
{
    [Fact]
    public Task Player_volume_and_transport_still_dispatch_once_after_a_mode_round_trip() => OnSta(() =>
    {
        var watch = Player();
        using var edit = new NativeEditView(new EditSourceInfo(120, 1920, 1080, []),
            new EditSelection([new(0, 120)], null, [], "mp4", "high", null),
            null!, "synthetic", default);
        var calls = new List<(string Command, double? Value)>();
        watch.Requested += (command, value) => calls.Add((command, value));
        var volume = Find<Slider>(watch, "PlaybackVolume");
        Assert.Same(watch.FindResource("EdScrub"), volume.Style);
        volume.Value = 35;
        Assert.Equal(("volume", (double?)35), Assert.Single(calls));
        calls.Clear();
        watch.Present("", 120, 50, true, 35, false, true, "", "100%", false, true, true);
        watch.SetMode("Advanced", edit);
        Layout(watch, 1136);
        Assert.Equal(35d, Find<Slider>(watch, "PreviewVolume").Value);
        watch.SetMode("Watch", null);
        Layout(watch, 1136);
        Assert.Same(volume, Find<Slider>(watch, "PlaybackVolume"));
        Assert.Same(watch.Queue, Find<ListBox>(watch, "WatchQueue"));
        Assert.Empty(calls);
        var play = Find<Button>(watch, "PlaybackplayPause");
        Assert.Equal("Space", AutomationProperties.GetAcceleratorKey(play));
        play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("playPause", Assert.Single(calls).Command);
        watch.ReleaseMediaSession();
    });

    [Fact]
    public Task Quick_trim_survives_advanced_crop_watch_and_return_with_the_same_history() => OnSta(() =>
    {
        var watch = Player();
        using var edit = new NativeEditView(new EditSourceInfo(120, 1920, 1080, []),
            new EditSelection([new(0, 20), new(40, 80)], null, [], "mp4", "high", null),
            null!, "synthetic", default);
        var slot = watch.FindName("VideoSlot");
        var timeline = edit.Timeline;
        var requests = new List<string>();
        watch.Requested += (command, _) => requests.Add(command);
        watch.SetPlaybackOptions(true, true);
        watch.SetSpeed(.5);
        watch.SetMode("Quick Edit", edit);
        edit.SelectPart(1, false);
        edit.SetPosition(47.5);
        edit.ZoomIn();
        edit.SetPreview(true, false);
        Layout(watch, 1020);
        var lead = edit.QuickLead.Content;
        var trim = Find<Button>(watch, "SetIn");
        Assert.Equal("I", AutomationProperties.GetAcceleratorKey(trim));
        trim.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var trimmed = edit.Selection;
        var selected = edit.Parts.SelectedId;
        var view = (timeline.ViewStart, timeline.ViewEnd);
        Assert.Equal(47.5, trimmed.Ranges[1].Start);

        edit.SetAdvanced(true);
        watch.SetMode("Advanced", edit);
        Layout(watch, 1136);
        Assert.Null(edit.QuickLead.Content);
        Assert.Same(trimmed, edit.Selection);
        Assert.True(Find<RadioButton>(watch, "PlaybackSpeed:0.5").IsChecked);
        Assert.True(Find<ToggleButton>(watch, "PreviewEdits").IsChecked);
        edit.SelectTab("Crop");
        Assert.True(edit.SetCrop(new EditCrop(100, 50, 1280, 720)));
        var cropped = edit.Selection;

        edit.SetAdvanced(false);
        watch.SetMode("Quick Edit", edit);
        Layout(watch, 820);
        Assert.Same(lead, edit.QuickLead.Content);
        Assert.Same(cropped, edit.Selection);
        Assert.True(Find<ToggleButton>(watch, "QuickPreviewEdits").IsChecked);
        Assert.True(Find<RadioButton>(watch, "QuickPlaybackSpeed:0.5").IsChecked);
        edit.Undo();
        Assert.Null(edit.Selection.Crop);
        Assert.Equal(47.5, edit.SelectedRange.Start);
        edit.ClearPreview();
        watch.SetMode("Watch", null);
        Layout(watch, 1136);
        Assert.Same(slot, watch.FindName("VideoSlot"));
        Assert.Null(edit.QuickLead.Content);
        Assert.Same(watch.Seek, Find<Slider>(watch, "PlaybackSeek"));

        edit.SetPreview(true, false);
        edit.SetAdvanced(true);
        watch.SetMode("Advanced", edit);
        Layout(watch, 1136);
        Assert.Equal("Crop", edit.SelectedTab);
        Assert.True(edit.CanRedo);
        edit.Redo();
        Assert.Equal(cropped.Crop, edit.Selection.Crop);
        Assert.Equal(selected, edit.Parts.SelectedId);
        Assert.Same(timeline, edit.Timeline);
        Assert.Equal(view, (timeline.ViewStart, timeline.ViewEnd));
        Assert.Equal(47.5, timeline.Position);
        Assert.True(watch.EntireSource && watch.Loop);
        Assert.Empty(requests);
        watch.ReleaseMediaSession();
    });

    [Fact]
    public Task Quick_commands_and_mixer_stay_reachable_when_width_and_tier_change() => OnSta(() =>
    {
        var watch = Player();
        var source = new EditSourceInfo(120, 1920, 1080,
            Enumerable.Range(1, 6).Select(i => new EditTrackInfo(i, "Game audio " + i, 2)).ToArray());
        using var edit = new NativeEditView(source, new EditSelection([new(0, 30), new(20, 60)], null,
            source.Tracks.Select(t => new EditTrack(t.Index, 1)).ToArray(), "mp4", "high", null),
            null!, "synthetic", default);
        watch.SetMode("Quick Edit", edit);
        var parent = edit.QuickMixer.Parent;
        foreach (var (width, tier) in new[] { (1800, EditorTier.Wide), (1036, EditorTier.Medium),
                     (820, EditorTier.Compact), (1136, EditorTier.Wide), (1800, EditorTier.Wide) })
        {
            watch.SetTier(tier);
            Layout(watch, width);
            foreach (string id in new[] { "QuickPlaybackSpeed:2", "SetIn", "SetOut", "QuickTimelineZoomIn",
                         "QuickAspect", "QuickRemovePart", "ResetRanges", "QuickPreviewEdits", "QuickMixer" })
                Inside(watch, Find<FrameworkElement>(watch, id));
            Assert.Same(parent, edit.QuickMixer.Parent);
            Assert.True(edit.QuickMixer.Shown > 0);
            edit.QuickMixer.Reveal(5);
            Layout(watch, width);
            Assert.Equal(6, edit.QuickMixer.First + edit.QuickMixer.Shown);
            Inside(edit.QuickMixer.Viewport, Find<TextBox>(watch, "QuickGainDb6"));
        }
        watch.ReleaseMediaSession();
    });

    [Fact]
    public Task Narrow_inspector_retains_text_and_player_controls_reflow_with_long_audio_names() => OnSta(() =>
    {
        const string name = "Desktop audio with a very long synthetic application name";
        var watch = Player();
        using var edit = new NativeEditView(new EditSourceInfo(120, 1920, 1080, [new(1, name, 2)]),
            new EditSelection([new(0, 120)], null, [new(1, 1)], "mp4", "high", null),
            null!, "synthetic", default);
        watch.SetTier(EditorTier.Medium);
        watch.SetMode("Advanced", edit);
        edit.SelectTab("Audio");
        Layout(watch, 900);
        var transport = (FrameworkElement)watch.FindName("TransportHost");
        foreach (double drag in new[] { 500d, -500d, 500d })
        {
            watch.BeginInspectorDrag();
            watch.MoveInspectorDrag(drag);
            watch.FinishInspectorDrag();
            Layout(watch, 900);
            foreach (string id in new[] { "PlaybackplayPause", "PreviewVolume", "Playbackfullscreen",
                         "PlaybacksetIn", "PlaybacksetOut", "InspectorToggle" })
                Inside(transport, Find<FrameworkElement>(transport, id));
            foreach (string key in new[] { "Clip", "Part", "Audio", "Crop", "Export" })
            {
                var tab = Find<RadioButton>(watch, "InspectorTab" + key);
                Inside(edit.Inspector, tab);
                Assert.Equal(Visibility.Visible, Tree(tab).OfType<TextBlock>().Single().Visibility);
            }
            var mute = Find<ToggleButton>(watch, "InspectorMute1");
            Assert.Contains(name, AutomationProperties.GetName(mute));
            Assert.Contains(name, AutomationProperties.GetName(Find<ToggleButton>(watch, "InspectorSolo1")));
            Assert.Equal("Ctrl+.", AutomationProperties.GetAcceleratorKey(Find<ToggleButton>(watch, "InspectorToggle")));
            Inside(edit.Inspector, mute);
        }
        watch.ReleaseMediaSession();
    });

    [Fact]
    public Task Watch_queue_can_be_reopened_at_narrow_width_without_changing_playback() => OnSta(() =>
    {
        var watch = Player();
        var calls = new List<string>();
        watch.Requested += (command, _) => calls.Add(command);
        var queue = watch.Queue;
        var toggle = Find<ToggleButton>(watch, "WatchQueueToggle");
        var provider = Assert.IsAssignableFrom<IToggleProvider>(
            new ToggleButtonAutomationPeer(toggle).GetPattern(PatternInterface.Toggle));
        Assert.True(toggle.IsChecked);
        watch.SetTier(EditorTier.Medium);
        Layout(watch, 1036);
        Assert.False(toggle.IsChecked);
        Assert.Null(watch.SideHost.Content);
        provider.Toggle();
        using var edit = new NativeEditView(new EditSourceInfo(120, 1920, 1080, []),
            new EditSelection([new(0, 120)], null, [], "mp4", "high", null),
            null!, "synthetic", default);
        watch.SetMode("Quick Edit", edit);
        watch.SetMode("Advanced", edit);
        watch.SetMode("Watch", null);
        foreach (var (width, tier) in new[] { (1036, EditorTier.Medium), (820, EditorTier.Compact), (1136, EditorTier.Wide) })
        {
            watch.SetTier(tier);
            Layout(watch, width);
            Assert.Same(queue, Find<ListBox>(watch, "WatchQueue"));
            Inside(watch, queue);
            Inside(watch, toggle);
            var trim = Find<Button>(watch, "Playbackquick");
            Inside(watch, trim);
            Inside(trim, (FrameworkElement)trim.Content);
            var trimContent = Assert.IsType<StackPanel>(trim.Content);
            foreach (FrameworkElement child in trimContent.Children) Inside(trim, child);
        }
        watch.SetFullscreen(true);
        Assert.Null(watch.SideHost.Content);
        Assert.Equal(Visibility.Collapsed, toggle.Visibility);
        watch.SetFullscreen(false);
        Layout(watch, 1136);
        Assert.Same(queue, Find<ListBox>(watch, "WatchQueue"));
        provider.Toggle();
        Assert.Null(watch.SideHost.Content);
        Assert.Empty(calls);
        watch.ReleaseMediaSession();
    });

    private static WatchView Player()
    {
        var watch = new WatchView();
        foreach (string name in new[] { "Design", "EditorInspectorControls", "EditorControls" })
            watch.Resources.MergedDictionaries.Add(new ResourceDictionary
                { Source = new Uri($"/Muninn;component/NativeUi/{name}.xaml", UriKind.Relative) });
        watch.Present("", 120, 47.5, true, 100, false, true, "", "100%", false, true, true);
        Layout(watch, 1136);
        return watch;
    }

    private static void Layout(FrameworkElement element, double width)
    {
        element.Measure(new Size(width, 620));
        element.Arrange(new Rect(0, 0, width, 620));
        element.UpdateLayout();
    }

    private static void Inside(FrameworkElement host, FrameworkElement control)
    {
        var bounds = control.TransformToAncestor(host).TransformBounds(new Rect(control.RenderSize));
        Assert.True(bounds.Width > 0 && bounds.Height > 0 && bounds.Left >= -1 && bounds.Top >= -1 &&
            bounds.Right <= host.ActualWidth + 1 && bounds.Bottom <= host.ActualHeight + 1,
            $"{AutomationProperties.GetAutomationId(control)} at {bounds} outside {host.RenderSize}");
    }

    private static T Find<T>(DependencyObject root, string id) where T : FrameworkElement =>
        Tree(root).OfType<T>().Single(item => AutomationProperties.GetAutomationId(item) == id);

    private static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var item in Tree(VisualTreeHelper.GetChild(root, i))) yield return item;
    }

    private static Task OnSta(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); done.SetResult(); }
            catch (Exception error) { done.SetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
}
