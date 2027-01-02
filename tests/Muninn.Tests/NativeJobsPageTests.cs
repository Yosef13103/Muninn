using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Muninn.Media;
using Muninn.NativeUi;
using Muninn.Recording;

namespace Muninn.Tests;

// The Jobs page is a layer inside the shell, not a dialog: what is underneath keeps its state, Back and Escape close it,
// and nothing it builds outlives it. The popout is the title bar's quick view of the same job state.
[Collection("WPF controls")]
public sealed class NativeJobsPageTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static T Field<T>(NativeWindow window, string name) =>
        (T)typeof(NativeWindow).GetField(name, Private)!.GetValue(window)!;

    private static async Task Settle(UIElement root)
    {
        for (int i = 0; i < 3; i++)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            root.UpdateLayout();
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        // WPF often exposes the same control in both trees. Visit each instance once.
        var seen = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance) { root };
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.TryDequeue(out var parent))
        {
            foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
                if (seen.Add(child)) { queue.Enqueue(child); yield return child; }
            if (parent is not (Visual or System.Windows.Media.Media3D.Visual3D)) continue;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (seen.Add(child)) { queue.Enqueue(child); yield return child; }
            }
        }
    }

    private static T? TryFind<T>(DependencyObject root, string id) where T : DependencyObject =>
        Descendants(root).OfType<T>().FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject =>
        TryFind<T>(root, id) ?? throw new InvalidOperationException("Missing " + id);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static NativeWindow Shown(double width, out Grid workspace, out ContentControl other, out Panel content, out TextBox draft, out ScrollViewer scroll)
    {
        var window = new NativeWindow { Width = width, Height = 760 };
        typeof(NativeWindow).GetField("libraryReady", Private)!.SetValue(window, true);
        workspace = (Grid)window.FindName("Workspace");
        other = (ContentControl)window.FindName("OtherWorkspace");
        draft = new TextBox { Text = "unsaved draft", Height = 30 };
        scroll = new ScrollViewer { Height = 200, Content = new Border { Height = 3000 } };
        var panel = new StackPanel { Children = { draft, scroll } };
        content = panel;
        other.Content = panel;
        other.Visibility = Visibility.Visible;
        typeof(NativeWindow).GetField("page", Private)!.SetValue(window, "Settings");
        window.Show();
        return window;
    }

    private static MediaJobView Job(string name, MediaJobState state, bool retry = false, bool reveal = false, string? message = null, bool share = false) =>
        new(Guid.NewGuid(), name, share, state, state == MediaJobState.Running ? .4 : null, TimeSpan.FromSeconds(3), null, null, message, retry) { CanReveal = reveal };

    [Fact]
    public Task The_rail_opens_a_nonmodal_page_that_leaves_the_workspace_underneath_untouched() => NativeOverlayTests.Sta(async () =>
    {
        var window = Shown(1100, out var workspace, out var other, out var content, out var draft, out var scroll);
        try
        {
            await Settle(window);
            scroll.ScrollToVerticalOffset(300);
            await Settle(window);
            draft.Focus();
            var rails = Field<Dictionary<string, Button>>(window, "rails");
            var jobs = (StackPanel)rails["Jobs"].Content;
            var settings = (StackPanel)rails["Settings"].Content;
            Assert.Equal(settings.Children[0].RenderSize, jobs.Children[0].RenderSize);
            Assert.Equal(settings.Children[1].TranslatePoint(new Point(), settings).Y,
                jobs.Children[1].TranslatePoint(new Point(), jobs).Y, precision: 6);

            Click(rails["Jobs"]);
            await Settle(window);

            Assert.True(window.JobsPageOpen);
            Assert.Equal(0, Field<int>(window, "modalDepth"));
            var layer = window.JobsPageLayerForTest!;
            Assert.Contains(layer, workspace.Children.Cast<UIElement>());
            Assert.Equal("JobsPage", AutomationProperties.GetAutomationId(layer));
            Assert.Null(TryFind<FrameworkElement>(window, "InWindowOverlay"));
            // Underneath: the same content, still loaded, same scroll and same unsaved text.
            Assert.Same(content, other.Content);
            Assert.True(content.IsLoaded);
            Assert.Equal(300, scroll.VerticalOffset, 1);
            Assert.Equal("unsaved draft", draft.Text);
            Assert.Equal("Settings", Field<string>(window, "page"));
            var activity = new ShellActivitySummary(2, 2, 0, 0, 0, 0, null, false, null, false,
                null, false, null, null, default, default);
            typeof(NativeWindow).GetMethod("UpdateJobsRail", Private)!.Invoke(window, [activity]);
            Assert.Equal("Current workspace", AutomationProperties.GetItemStatus(rails["Jobs"]));
            Assert.Contains("2 active", AutomationProperties.GetHelpText(rails["Jobs"]));
            Assert.True(string.IsNullOrEmpty(AutomationProperties.GetItemStatus(rails["Clips"])));
            Assert.NotNull(TryFind<FrameworkElement>(layer, "JobsWorkspace"));
            var tab = Find<TabItem>(layer, "JobsActiveTab");
            var filter = Find<Button>(layer, "JobsFilterAll");
            var surface = Assert.IsType<Border>(tab.Template.FindName("TabSurface", tab));
            var button = Assert.IsType<Border>(filter.Template.FindName("Bd", filter));
            Assert.Equal(new CornerRadius(8), surface.CornerRadius);
            Assert.Equal(surface.CornerRadius, button.CornerRadius);
            // The filters are sidebar rows like the Clips sidebar's, left of the page content.
            var side = Find<FrameworkElement>(layer, "JobsSidebar");
            Assert.Equal(0, side.TranslatePoint(new Point(), layer).X);
            Assert.False(string.IsNullOrWhiteSpace(Find<TextBlock>(layer, "JobsPageSummary").Text));

            // A second open (rail again, or the Activity action) finds the page rather than stacking another.
            Click(rails["Jobs"]);
            await Settle(window);
            Assert.Single(workspace.Children.Cast<UIElement>(), c => AutomationProperties.GetAutomationId(c) == "JobsPage");

            Click(window.JobsPageBackForTest!);
            await Settle(window);

            Assert.False(window.JobsPageOpen);
            Assert.DoesNotContain(layer, workspace.Children.Cast<UIElement>());
            Assert.Same(content, other.Content);
            Assert.Equal(300, scroll.VerticalOffset, 1);
            Assert.Equal("unsaved draft", draft.Text);
            Assert.Equal("Current workspace", AutomationProperties.GetItemStatus(rails["Settings"]));
            Assert.True(string.IsNullOrEmpty(AutomationProperties.GetItemStatus(rails["Jobs"])));
            Assert.True(rails["Jobs"].IsKeyboardFocusWithin || window.IsKeyboardFocusWithin);
        }
        finally { typeof(NativeWindow).GetMethod("DisposeWindow", Private)!.Invoke(window, null); }
    });

    [Fact]
    public Task Escape_is_Back_unless_a_text_edit_owns_it_and_the_page_gives_the_keys_back() => NativeOverlayTests.Sta(async () =>
    {
        var window = Shown(1100, out _, out _, out _, out _, out _);
        try
        {
            await Settle(window);
            Assert.True(window.OpenJobsPage());
            await Settle(window);
            var layer = window.JobsPageLayerForTest!;
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            window.RaiseEvent(key);
            await Settle(window);
            Assert.True(key.Handled);
            Assert.False(window.JobsPageOpen);
            Assert.DoesNotContain(layer, ((Grid)window.FindName("Workspace")).Children.Cast<UIElement>());

            // Escape with nothing open is not claimed by the page.
            var idle = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            window.RaiseEvent(idle);
            Assert.False(window.JobsPageOpen);
        }
        finally { typeof(NativeWindow).GetMethod("DisposeWindow", Private)!.Invoke(window, null); }
    });

    [Fact]
    public Task Rail_tracks_Jobs_Deleted_and_rapid_workspace_switches() => NativeOverlayTests.Sta(async () =>
    {
        var window = Shown(1100, out _, out _, out _, out _, out _);
        var rails = Field<Dictionary<string, Button>>(window, "rails");
        var indicator = (Border)window.FindName("RailIndicator");
        var transform = (TranslateTransform)indicator.RenderTransform;
        var rail = (Grid)window.FindName("Rail");
        void Check(string name)
        {
            Assert.True(indicator.IsVisible);
            var button = rails[name];
            Assert.Equal("Current workspace", AutomationProperties.GetItemStatus(button));
            Assert.Single(rails.Values, b => AutomationProperties.GetItemStatus(b).StartsWith("Current workspace"));
            double center = button.TranslatePoint(new Point(0, button.ActualHeight / 2), rail).Y;
            Assert.Equal(center, (double)transform.GetAnimationBaseValue(TranslateTransform.YProperty) +
                VisualTreeHelper.GetOffset(indicator).Y + indicator.ActualHeight / 2, 5);
        }
        try
        {
            await Settle(window);
            Click(rails["Jobs"]);
            if (!LayoutMotion.ReducedMotion) Assert.True(transform.HasAnimatedProperties);
            await Settle(window);
            Check("Jobs");
            var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("Details"));
            Find<Grid>(window, "JobsPage").Children.Add(new TextBlock { Inlines = { link } });
            FocusManager.SetFocusedElement(window, link);
            Assert.Same(link, FocusManager.GetFocusedElement(window));
            Click(rails["Deleted"]);
            await Settle(window);
            Assert.NotSame(link, FocusManager.GetFocusedElement(window));
            Check("Deleted");
            foreach (string name in new[] { "Games", "Settings", "Deleted" })
            {
                Click(rails[name]);
                var host = (ContentControl)window.FindName("OtherWorkspace");
                var page = Assert.IsAssignableFrom<FrameworkElement>(host.Content);
                Assert.True(page.RenderTransform.Value.IsIdentity);
                Assert.False(page.RenderTransform.HasAnimatedProperties);
                Assert.Equal(1, page.Opacity);
                await Settle(window);
                Check(name);
            }
            Click(rails["Jobs"]);
            Click(Find<Button>(window, "JobsPageBack"));
            await Settle(window);
            Check("Deleted");
            for (int i = 0; i < 5; i++)
            {
                foreach (var name in new[] { "Clips", "Settings", "Jobs", "Deleted", "Settings", "Clips", "Jobs" })
                    Click(rails[name]);
                await Settle(window);
                Check("Jobs");
                Assert.True(window.JobsPageOpen);
            }
            Click(rails["Clips"]);
            await Settle(window);
            Check("Clips");
            Assert.False(window.JobsPageOpen);
        }
        finally { typeof(NativeWindow).GetMethod("DisposeWindow", Private)!.Invoke(window, null); }
    }, timeoutSeconds: 90);

    [Fact]
    public Task Navigating_elsewhere_closes_the_page_and_Jobs_from_the_page_does_not_stack_a_dialog() => NativeOverlayTests.Sta(async () =>
    {
        var window = Shown(1100, out var workspace, out _, out _, out _, out _);
        try
        {
            await Settle(window);
            var navigate = typeof(NativeWindow).GetMethod("Navigate", Private)!;
            Assert.True(window.OpenJobsPage());
            await Settle(window);

            navigate.Invoke(window, ["Jobs"]);
            await Settle(window);
            Assert.True(window.JobsPageOpen);
            Assert.Equal(0, Field<int>(window, "modalDepth"));
            Assert.Null(TryFind<FrameworkElement>(window, "InWindowOverlay"));

            navigate.Invoke(window, ["Settings"]);
            await Settle(window);
            Assert.False(window.JobsPageOpen);
            Assert.Empty(workspace.Children.Cast<UIElement>().Where(c => AutomationProperties.GetAutomationId(c) == "JobsPage"));
            Assert.Equal("Settings", Field<string>(window, "page"));
        }
        finally { typeof(NativeWindow).GetMethod("DisposeWindow", Private)!.Invoke(window, null); }
    });

    [Fact]
    public Task The_original_modal_entry_still_opens_the_dialog_when_no_page_is_open() => NativeOverlayTests.Sta(async () =>
    {
        var window = Shown(1100, out _, out _, out _, out _, out _);
        try
        {
            await Settle(window);
            typeof(NativeWindow).GetMethod("Navigate", Private)!.Invoke(window, ["Jobs"]);
            await Settle(window);
            Assert.False(window.JobsPageOpen);
            Assert.Equal(1, Field<int>(window, "modalDepth"));
            Assert.NotNull(TryFind<FrameworkElement>(window, "InWindowDialog"));
            Click(Find<Button>(window, "CloseJobs"));
            await Settle(window);
            Assert.Equal(0, Field<int>(window, "modalDepth"));
        }
        finally { typeof(NativeWindow).GetMethod("DisposeWindow", Private)!.Invoke(window, null); }
    });

    [Fact]
    public Task Opening_and_closing_the_page_repeatedly_releases_it() => NativeOverlayTests.Sta(async () =>
    {
        var window = Shown(1100, out _, out _, out _, out _, out _);
        try
        {
            await Settle(window);
            var weak = new List<WeakReference>();
            for (int i = 0; i < 5; i++)
            {
                Assert.True(window.OpenJobsPage());
                await Settle(window);
                weak.Add(new WeakReference(window.JobsPageLayerForTest));
                Click(window.JobsPageBackForTest!);
                await Settle(window);
                Assert.False(window.JobsPageOpen);
            }
            // Every page but the most recent one must be gone. (WPF itself can still reference the last closed element
            // until its next input or layout turn, so the newest one is not asserted: a real leak would keep all five.)
            Field<Dictionary<string, Button>>(window, "rails")["Clips"].Focus();
            for (int i = 0; i < 4 && weak.Take(weak.Count - 1).Any(w => w.IsAlive); i++)
            {
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                await Settle(window);
            }
            string focus = $"keyboard={Keyboard.FocusedElement?.GetType().Name} logical={FocusManager.GetFocusedElement(window)?.GetType().Name} pageOpen={window.JobsPageOpen}";
            Assert.True(weak.Take(weak.Count - 1).All(w => !w.IsAlive), focus + " alive=" + string.Join(",", weak.Select(w => w.IsAlive)));
        }
        finally { typeof(NativeWindow).GetMethod("DisposeWindow", Private)!.Invoke(window, null); }
    });

    [Fact]
    public Task The_popout_opens_from_the_title_bar_closes_on_Escape_and_hands_off_to_history_and_the_page() => NativeOverlayTests.Sta(async () =>
    {
        var window = Shown(1366, out _, out _, out _, out _, out _);
        try
        {
            await Settle(window);
            window.OpenJobsPopout();
            await Settle(window);
            Assert.True(window.JobsPopoutOpen);
            var popout = window.JobsPopoutForTest!;
            Assert.Equal("JobsPopout", AutomationProperties.GetAutomationId(popout));
            Click(popout.CloseButton);
            await Settle(window);
            Assert.False(window.JobsPopoutOpen);

            window.OpenJobsPopout();
            await Settle(window);
            Click(window.JobsPopoutForTest!.HistoryButton);
            await Settle(window);
            Assert.False(window.JobsPopoutOpen);
            Assert.True(window.JobsPageOpen);
            Click(window.JobsPageBackForTest!);
            await Settle(window);
            Assert.False(window.JobsPageOpen);
        }
        finally { typeof(NativeWindow).GetMethod("DisposeWindow", Private)!.Invoke(window, null); }
    });

    [Fact]
    public Task Title_warning_opens_the_full_message_and_links_to_audio_routing() => NativeOverlayTests.Sta(async () =>
    {
        var window = Shown(1366, out _, out var other, out _, out _, out _);
        try
        {
            await Settle(window);
            var model = new NativeSettingsModel("Dark", false, 1, "Watch", 60,
                RecordingPresets.FrameRates.ToArray(), "Separate", ["Separate"]);
            var settings = new NativeSettingsView(model, _ => {}, _ => {}, _ => {}, _ => {}, _ => {}, _ => {});
            other.Content = settings;
            await Settle(window);
            typeof(NativeWindow).GetField("activityRecordingWarning", Private)!.SetValue(window, AudioRouting.AppAudioUnsupportedMessage);
            Click(Field<Button>(window, "titleJobsButton"));
            Assert.True(window.JobsPopoutOpen);
            var popup = window.JobsPopoutForTest!;
            var detail = Find<TextBlock>(popup, "JobsPopoutRecordingWarning");
            Assert.Equal(AudioRouting.AppAudioUnsupportedMessage, detail.Text);
            Assert.Equal(TextWrapping.Wrap, detail.TextWrapping);
            Assert.Equal(detail.Text, AutomationProperties.GetName(detail));
            Assert.DoesNotContain(popup.Body.Children.OfType<TextBlock>(), t => t.Text == RecordingText.Get("jobs.popout.empty"));
            var action = Find<Button>(popup, "JobsPopoutAudioSettings");
            Assert.Same(action, popup.InitialFocus);
            Click(action);
            await Settle(window);
            Assert.False(window.JobsPopoutOpen);
            Assert.True(Find<RadioButton>(settings, "SettingsCategory:audio").IsChecked);
        }
        finally { typeof(NativeWindow).GetMethod("DisposeWindow", Private)!.Invoke(window, null); }
    });

    [Fact]
    public Task Popout_keeps_current_jobs_and_clears_a_resolved_warning() => NativeOverlayTests.Sta(async () =>
    {
        string? warning = "The selected monitor is unavailable. Choose a connected display to start recording.";
        var running = Job("Trim", MediaJobState.Running);
        var popup = new NativeJobsPopout(() => [running], _ => Task.FromResult(false), _ => false, _ => false,
            () => true, () => {}, () => {}, () => {}, () => warning, () => throw new InvalidOperationException());
        var detail = Find<TextBlock>(popup, "JobsPopoutRecordingWarning");
        Assert.Equal(warning, detail.Text);
        Assert.Null(TryFind<Button>(popup, "JobsPopoutAudioSettings"));
        Assert.NotNull(TryFind<FrameworkElement>(popup, "JobsPopoutJob" + running.Id.ToString("N")));
        popup.Refresh();
        Assert.Same(detail, Find<TextBlock>(popup, "JobsPopoutRecordingWarning"));
        warning = null;
        popup.Refresh();
        Assert.Null(TryFind<TextBlock>(popup, "JobsPopoutRecordingWarning"));
        Assert.NotNull(TryFind<FrameworkElement>(popup, "JobsPopoutJob" + running.Id.ToString("N")));
        Assert.Same(popup.HistoryButton, popup.InitialFocus);
        await Task.CompletedTask;
    });

    [Fact]
    public Task The_popout_lists_work_and_failures_and_routes_each_action_to_the_real_callbacks() => NativeOverlayTests.Sta(async () =>
    {
        var running = Job("Weekend export", MediaJobState.Running);
        var failed = Job("Share to Discord", MediaJobState.Failed, retry: true, message: "The file was in use.");
        var done = Job("Trim", MediaJobState.Completed, reveal: true, message: "Saved with a warning.");
        var idle = Job("Old", MediaJobState.Completed);
        var jobs = new List<MediaJobView> { idle, done, failed, running };
        Guid? retried = null, cancelled = null, revealed = null;
        int history = 0, activity = 0, closed = 0;
        bool allowed = true;
        var popout = new NativeJobsPopout(() => jobs, id => { retried = id; return Task.FromResult(true); }, id => { cancelled = id; return true; },
            id => { revealed = id; return true; }, () => allowed, () => history++, () => activity++, () => closed++);
        var host = new Grid { Width = 340, Height = 520, Children = { popout } };
        host.Measure(new Size(340, 520)); host.Arrange(new Rect(0, 0, 340, 520)); host.UpdateLayout();
        popout.Refresh();
        host.UpdateLayout();

        Assert.NotNull(TryFind<FrameworkElement>(popout, "JobsPopoutWorking"));
        Assert.NotNull(TryFind<FrameworkElement>(popout, "JobsPopoutAttention"));
        Assert.NotNull(TryFind<FrameworkElement>(popout, "JobsPopoutJob" + running.Id.ToString("N")));
        Assert.NotNull(TryFind<FrameworkElement>(popout, "JobsPopoutJob" + failed.Id.ToString("N")));
        Assert.Null(TryFind<FrameworkElement>(popout, "JobsPopoutJob" + idle.Id.ToString("N")));
        Assert.Contains("1", popout.SummaryText);

        Click(Find<Button>(popout, "JobsPopoutCancel" + running.Id.ToString("N")));
        Assert.Equal(running.Id, cancelled);
        Click(Find<Button>(popout, "JobsPopoutRetry" + failed.Id.ToString("N")));
        await Dispatcher.Yield(DispatcherPriority.Background);
        Assert.Equal(failed.Id, retried);
        Click(Find<Button>(popout, "JobsPopoutOpen" + done.Id.ToString("N")));
        Assert.Equal(done.Id, revealed);
        Click(popout.HistoryButton); Click(popout.ActivityButton); Click(popout.CloseButton);
        Assert.Equal((1, 1, 1), (history, activity, closed));

        // Work that the shell blocks (a library operation) cannot be retried from here either.
        allowed = false;
        popout.Refresh();
        Assert.False(Find<Button>(popout, "JobsPopoutRetry" + failed.Id.ToString("N")).IsEnabled);
    });

    [Fact]
    public void The_popout_shows_a_bounded_set_with_a_count_of_the_rest()
    {
        var jobs = Enumerable.Range(0, 9).Select(i => Job("Active " + i, MediaJobState.Running))
            .Concat(Enumerable.Range(0, 6).Select(i => Job("Failed " + i, MediaJobState.Failed, retry: true))).ToArray();
        var (working, moreWorking, attention, moreAttention) = NativeJobsPopout.Choose(jobs);
        Assert.Equal(NativeJobsPopout.MaxWorking, working.Count);
        Assert.Equal(9 - NativeJobsPopout.MaxWorking, moreWorking);
        Assert.Equal(NativeJobsPopout.MaxAttention, attention.Count);
        Assert.Equal(6 - NativeJobsPopout.MaxAttention, moreAttention);
        Assert.Empty(NativeJobsPopout.Choose([]).Working);
    }

    [Theory]
    [InlineData(560)]
    [InlineData(728)]
    [InlineData(950)]
    [InlineData(1100)]
    [InlineData(1366)]
    [InlineData(1500)]
    public Task Replay_and_Record_lanes_form_one_pill_and_the_title_actions_never_overlap(double width) => NativeOverlayTests.Sta(async () =>
    {
        var window = Shown(width, out _, out _, out _, out _, out _);
        try
        {
            await Settle(window);
            var pill = Field<NativeCaptureStatus>(window, "capturePill");
            var lane = window.RecordLaneForTest!;
            var actions = (Panel)window.FindName("TitleActions");
            var title = (Panel)window.FindName("TitleBar");
            Assert.NotNull(pill);

            foreach (var view in new[]
            {
                new FullRecordingPresentation("Not recording", FullRecordingInk.Quiet, FullRecordingMark.Hollow, true, false, null),
                new FullRecordingPresentation("Recording 01:02:03", FullRecordingInk.Rec, FullRecordingMark.Live, false, true, null),
                new FullRecordingPresentation("Saved · 04:59 · 229 MB", FullRecordingInk.Ok, FullRecordingMark.Saved, true, false, null),
                new FullRecordingPresentation("Not saved. Recording stopped early", FullRecordingInk.Err, FullRecordingMark.Failed, true, false, "The disk is full."),
            })
            {
                window.ShowRecordLaneForTest(view);
                await Settle(window);
                Assert.Equal(Visibility.Visible, lane.Visibility);
                var recordButton = Field<System.Windows.Controls.Button>(window, "recordButton");
                Assert.Same(window.FindResource("ButtonTemplateR12"), recordButton.Template);
                var manual = Field<Grid>(window, "recordMark");
                var replay = Field<Grid>(window, "captureMark");
                Assert.Equal(view.Mark == FullRecordingMark.Live, manual.IsVisible);
                Assert.NotEqual(replay.IsVisible, manual.IsVisible);
                if (view.Mark == FullRecordingMark.Live)
                {
                    Assert.False(Field<TextBlock>(window, "captureLabel").IsVisible);
                    Assert.Equal(width > 1100, Field<TextBlock>(window, "recordLabel").IsVisible);
                }
                if (view.Mark is FullRecordingMark.Hollow or FullRecordingMark.Saved)
                {
                    Assert.Equal(Visibility.Collapsed, Field<TextBlock>(window, "recordLabel").Visibility);
                    Assert.Equal(width > 1100, Field<TextBlock>(window, "captureLabel").IsVisible);
                    Assert.DoesNotContain("229 MB", AutomationProperties.GetName(lane));
                }
                var boxes = actions.Children.Cast<FrameworkElement>().Where(c => c.IsVisible)
                    .Select(c => (Name: c.GetType().Name + AutomationProperties.GetAutomationId(c), Box: c.TransformToAncestor(window).TransformBounds(new Rect(c.RenderSize)))).ToList();
                for (int i = 0; i < boxes.Count; i++)
                    for (int j = i + 1; j < boxes.Count; j++)
                        Assert.False(boxes[i].Box.IntersectsWith(Shrink(boxes[j].Box)) && Shrink(boxes[i].Box).IntersectsWith(boxes[j].Box),
                            $"{width}: {boxes[i].Name} {boxes[i].Box} overlaps {boxes[j].Name} {boxes[j].Box}");
                // One pill: the lanes touch, share the outer corners and a single divider.
                var pillBox = pill.TransformToAncestor(window).TransformBounds(new Rect(pill.RenderSize));
                var laneBox = lane.TransformToAncestor(window).TransformBounds(new Rect(lane.RenderSize));
                Assert.Equal(pillBox.Right, laneBox.Left, 1);
                Assert.Equal(pillBox.Top, laneBox.Top, 1);
                Assert.Equal(pill.ActualHeight, lane.ActualHeight, 1);
                Assert.Equal(0, pill.CornerRadius.TopRight);
                Assert.Equal(0, lane.CornerRadius.TopLeft);
                Assert.Equal(0, lane.BorderThickness.Left);
                // Nothing in the action area leaves the window or crowds out the other title controls.
                var actionsBox = actions.TransformToAncestor(window).TransformBounds(new Rect(actions.RenderSize));
                Assert.True(actionsBox.Right <= window.ActualWidth + .5, $"{width}: actions run past the window");
                foreach (var other in title.Children.Cast<FrameworkElement>().Where(c => c.IsVisible && !ReferenceEquals(c, actions) && c.ActualWidth > 0))
                {
                    var box = other.TransformToAncestor(window).TransformBounds(new Rect(other.RenderSize));
                    Assert.False(Shrink(box).IntersectsWith(Shrink(actionsBox)) && actions.Children.Cast<FrameworkElement>().Any(a => a.IsVisible
                        && Shrink(a.TransformToAncestor(window).TransformBounds(new Rect(a.RenderSize))).IntersectsWith(Shrink(box))),
                        $"{width}: {AutomationProperties.GetAutomationId(other)} overlaps the title actions");
                }
            }
        }
        finally { typeof(NativeWindow).GetMethod("DisposeWindow", Private)!.Invoke(window, null); }
    });

    private static readonly string[] JobTokens = ["WorkspaceCanvas", "Raised", "Raised2", "Line", "Fg1", "Fg2", "Fg3", "Err", "Warn", "Ok", "AccentFg", "Rec"];

    private static double Luminance(Color c)
    {
        static double L(byte v) { double s = v / 255d; return s <= .03928 ? s / 12.92 : Math.Pow((s + .055) / 1.055, 2.4); }
        return .2126 * L(c.R) + .7152 * L(c.G) + .0722 * L(c.B);
    }

    private static double Contrast(Brush a, Brush b)
    {
        double x = Luminance(((SolidColorBrush)a).Color), y = Luminance(((SolidColorBrush)b).Color);
        return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
    }

    [Fact]
    public Task The_page_and_popout_use_theme_tokens_that_stay_readable_and_fit_narrow_widths_in_every_theme() => NativeOverlayTests.Sta(async () =>
    {
        var window = Shown(900, out _, out _, out _, out _, out _);
        var theme = typeof(NativeWindow).GetMethod("SetTheme", Private)!;
        try
        {
            await Settle(window);
            Assert.True(window.OpenJobsPage());
            foreach (var name in new[] { "Dark", "Light", "Onyx" })
            {
                theme.Invoke(window, [name]);
                foreach (double width in new[] { 560d, 900d })
                {
                    window.Width = width;
                    await Settle(window);
                    var layer = window.JobsPageLayerForTest!;
                    var content = Find<FrameworkElement>(layer, "JobsWorkspace");
                    var box = content.TransformToAncestor(layer).TransformBounds(new Rect(content.RenderSize));
                    Assert.True(box.Left >= -.5 && box.Right <= layer.ActualWidth + .5, $"{name} {width}: the jobs content leaves the page ({box} in {layer.ActualWidth})");
                    Assert.True(Find<Button>(layer, "JobsPageBack").ActualHeight >= 27);
                }
                foreach (var key in JobTokens) Assert.True(window.TryFindResource(key) is Brush, $"{name}: missing token {key}");
                // Body and status text stay readable on the surfaces the page and popout paint them on.
                var canvas = (Brush)window.FindResource("WorkspaceCanvas");
                var raised = (Brush)window.FindResource("Raised2");
                Assert.True(Contrast((Brush)window.FindResource("Fg1"), canvas) >= 4.5, $"{name}: Fg1 on canvas");
                Assert.True(Contrast((Brush)window.FindResource("Fg2"), raised) >= 4.5, $"{name}: Fg2 on card");
                Assert.True(Contrast((Brush)window.FindResource("Err"), raised) >= 3, $"{name}: Err on card");
                Assert.True(Contrast((Brush)window.FindResource("Warn"), raised) >= 3, $"{name}: Warn on card");
            }
        }
        finally { typeof(NativeWindow).GetMethod("DisposeWindow", Private)!.Invoke(window, null); }
    });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void The_high_contrast_brush_set_defines_every_token_the_jobs_surfaces_use(string name)
    {
        var choice = Enum.Parse<Muninn.Themes.ThemeChoice>(name);
        var document = new Muninn.Themes.ThemeDocument(choice.ToString(), Muninn.Themes.ThemePalette.Get(choice));
        var normal = NativeThemePreferences.BrushesFor(document);
        Assert.NotEqual(((SolidColorBrush)normal["Err"]).Color, ((SolidColorBrush)normal["Rec"]).Color);
        var brushes = NativeThemePreferences.BrushesFor(document, highContrast: true);
        foreach (var key in JobTokens) Assert.True(brushes.ContainsKey(key), $"High contrast {choice}: missing token {key}");
    }

    private static Rect Shrink(Rect r) => new(r.X + .5, r.Y + .5, Math.Max(0, r.Width - 1), Math.Max(0, r.Height - 1));

    [Fact]
    public Task The_Record_lane_keeps_the_pill_whole_while_it_is_hidden() => NativeOverlayTests.Sta(async () =>
    {
        var window = Shown(1366, out _, out _, out _, out _, out _);
        try
        {
            await Settle(window);
            var pill = Field<NativeCaptureStatus>(window, "capturePill");
            Assert.Equal(Visibility.Collapsed, window.RecordLaneForTest!.Visibility);
            Assert.Equal(15, pill.CornerRadius.TopRight);
            window.ShowRecordLaneForTest(new FullRecordingPresentation("Not recording", FullRecordingInk.Quiet, FullRecordingMark.Hollow, true, false, null));
            await Settle(window);
            Assert.Equal(0, pill.CornerRadius.TopRight);
            window.RecordLaneForTest.Visibility = Visibility.Collapsed;
            await Settle(window);
            Assert.Equal(15, pill.CornerRadius.TopRight);
        }
        finally { typeof(NativeWindow).GetMethod("DisposeWindow", Private)!.Invoke(window, null); }
    });
}
