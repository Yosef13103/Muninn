using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Muninn.NativeUi;
using Muninn.Recording;
using Muninn.Themes;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using ToggleButton = System.Windows.Controls.Primitives.ToggleButton;
using TextBox = System.Windows.Controls.TextBox;

namespace Muninn.Tests;

[Collection("Exclusive routing settings file")]
public sealed class NativeAudioSourcesTests
{
    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var descendant in Walk(child)) yield return descendant;
    }

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject =>
        Walk(root).OfType<T>().Single(e => AutomationProperties.GetAutomationId(e) == id);

    private static void Click(DependencyObject root, string id) =>
        Find<Button>(root, id).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static string Status(DependencyObject root) => Find<TextBlock>(root, "AudioRoutingStatus").Text;
    private static string Summary(DependencyObject root) => Find<TextBlock>(root, "AudioDraftSummary").Text;
    private static void Mode(DependencyObject root, bool advanced) => Find<ComboBox>(root, "AudioRoutingMode").SelectedIndex = advanced ? 1 : 0;

    private static NativeSettingsView View()
    {
        var model = new NativeSettingsModel("Dark", false, 1, "Watch", 60, [30, 60], "Separate", ["Separate"]);
        return new NativeSettingsView(model, _ => {}, _ => {}, _ => {}, _ => {}, _ => {}, _ => {});
    }

    private static Task Sta(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); done.SetResult(); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(40));
    }

    private static AppSettings Load() =>
        AppSettings.Load(AppSettings.FilePath);

    private static AudioEndpoint[] Devices() =>
    [
        new(EndpointFlow.Playback, "render-a", "Fixture speakers", true),
        new(EndpointFlow.Playback, "render-b", "Fixture headset", false),
        new(EndpointFlow.Microphone, "mic-a", "Microphone (Fixture A)", true),
        new(EndpointFlow.Microphone, "mic-b", "Microphone (Fixture B)", false)
    ];

    [Fact]
    public async Task Actual_controls_preserve_dormant_routes_and_persist_exact_and_simple_through_real_file()
    {
        await Sta(() =>
        {
            Assert.True(AppSettings.SaveDisabled);
            Assert.False(NativeWindow.LiveRecorderAllowed);
            string path = Path.GetFullPath(AppSettings.FilePath);
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), path, StringComparison.OrdinalIgnoreCase);
            byte[]? old = File.Exists(path) ? File.ReadAllBytes(path) : null;
            var settings = new AppSettings { UseAudioEndpoints = false, RecordMic = false, MicDeviceIds = [""],
                EndpointTracks = [new(EndpointFlow.Playback, "render-a", "Original speakers", DefaultMixPercent: 90),
                    new(EndpointFlow.Microphone, "missing", "Saved input", false)] };
            var before = AudioRoutingPreferences.Read(settings).Copy();
            var view = View();
            AudioEndpoint[] devices = Devices();
            int enumerations = 0, saves = 0;
            bool enumFails = false;
            var panel = view.CreateAudioRoutingPanel(settings,
                () => { enumerations++; return enumFails ? Task.FromException<IReadOnlyList<AudioEndpoint>>(new IOException("fixture enumeration failure"))
                    : Task.FromResult<IReadOnlyList<AudioEndpoint>>(devices); },
                (baseline, candidate) => Task.FromResult(!AudioRoutingPreferences.Read(settings).Equivalent(baseline)
                    ? AudioRoutingApplyResult.StaleDraft
                    : Recorder.ApplyAudioRouting(settings, candidate,
                        next => { saves++; return settings.TrySave(audioRouting: next); }, false, false,
                        () => throw new InvalidOperationException("Idle must not restart"),
                        () => throw new InvalidOperationException("Idle must not stop"))));
            try
            {
                Assert.Equal(0, enumerations);
                Assert.Contains("Desktop only", Summary(panel));
                Assert.False(Find<Button>(panel, "AudioApplyRouting").IsEnabled);
                Find<ToggleButton>(panel, "RecordMicrophone").IsChecked = true;
                Click(panel, "AudioRefreshDevices");
                Assert.Equal(1, enumerations);
                var picker = Find<ComboBox>(panel, "AudioMicrophonePicker");
                Assert.Equal(-1, picker.SelectedIndex);
                Assert.DoesNotContain(Walk(panel).OfType<Button>(), b => AutomationProperties.GetAutomationId(b).EndsWith(":Add", StringComparison.Ordinal));
                picker.SelectedIndex = 0; // explicit mic-a aliases default.
                const string collisionNote = "In the last device list, Windows default matched an explicitly selected microphone. Capture uses that device only once. The default slot remains available if it resolves to a different device on reactivation.";
                Assert.Equal("Draft: Simple: Desktop + 1 planned microphone track(s), 2 reserved microphone input slot(s). " + collisionNote, Summary(panel));
                picker = Find<ComboBox>(panel, "AudioMicrophonePicker");
                Assert.Equal(-1, picker.SelectedIndex);
                picker.SelectedIndex = 0; // mic-b
                Find<ToggleButton>(panel, "SeparateMicrophoneTracks").IsChecked = true;
                const string separatePlan = "Draft: Simple: Desktop + 3 planned microphone track(s), 3 reserved microphone input slot(s).";
                Assert.Equal(separatePlan + " " + collisionNote, Summary(panel));
                devices = [.. Devices().Select(e => e.Flow == EndpointFlow.Microphone ? e with { IsDefault = false } : e),
                    new(EndpointFlow.Microphone, "mic-c", "Microphone (Fixture C)", true)];
                Click(panel, "AudioRefreshDevices");
                Assert.Equal(separatePlan, Summary(panel));
                devices = Devices();
                Click(panel, "AudioRefreshDevices");
                Assert.Equal(separatePlan + " " + collisionNote, Summary(panel));
                Assert.True(before.Equivalent(AudioRoutingPreferences.Read(settings)));
                Assert.Equal(0, saves);
                Mode(panel, true);
                Assert.Equal("Playback outputs", Find<TextBlock>(panel, "AudioPlaybackGroup").Text);
                Assert.Equal("Microphones", Find<TextBlock>(panel, "AudioMicrophoneGroup").Text);
                Assert.False(Find<Button>(panel, "AudioTrackUp:0").IsEnabled);
                Assert.False(Find<Button>(panel, "AudioTrackUp:1").IsEnabled);
                Assert.False(Find<Button>(panel, "AudioTrackDown:1").IsEnabled);
                Assert.Contains("1 enabled exact endpoint", Summary(panel));
                Assert.Contains("Disconnected", Find<TextBlock>(panel, "AudioTrackAvailability:1").Text);
                // Enumeration failure invalidates old availability, not the saved selection.
                enumFails = true;
                Click(panel, "AudioRefreshDevices");
                Assert.Contains("Could not list", Status(panel));
                Assert.Contains("not checked", Find<TextBlock>(panel, "AudioTrackAvailability:1").Text);
                enumFails = false;
                devices = [.. Devices(), new(EndpointFlow.Microphone, "missing", "Reconnected fixture", false)];
                Click(panel, "AudioRefreshDevices");
                Assert.Contains("Reconnected fixture", Find<TextBlock>(panel, "AudioTrackAvailability:1").Text);
                var exact = Find<ComboBox>(panel, "AudioEndpointPicker");
                Assert.Equal(-1, exact.SelectedIndex);
                exact.SelectedIndex = 0;
                Click(panel, "AudioTrackUp:2");
                Find<TextBox>(panel, "AudioTrackLabel:0").Text = "Headset";
                Find<Slider>(panel, "AudioTrackMix:0").Value = 65;
                Find<ToggleButton>(panel, "AudioTrackEnabled:1").IsChecked = true;
                Assert.Contains("3 enabled exact endpoint", Summary(panel));
                AppSettings.SaveDisabled = false;
                Click(panel, "AudioApplyRouting");
                Assert.Contains("Routing saved", Status(panel));
                Assert.Equal(1, saves);
                var loaded = Load();
                Assert.True(loaded.UseAudioEndpoints);
                Assert.Equal(["render-b", "missing", "render-a"], EndpointAudio.Plan(loaded)!.Select(x => x.DeviceId));
                Assert.Equal("Headset", loaded.EndpointTracks[0].Label);
                Assert.Equal(65, loaded.EndpointTracks[0].DefaultMixPercent);
                Assert.Equal(["", "mic-a", "mic-b"], loaded.MicDeviceIds);
                Assert.True(loaded.RecordMic && loaded.SeparateMicTracks);
                Assert.True(AudioRoutingPreferences.Read(settings).Equivalent(AudioRoutingPreferences.Read(loaded)));
                // Explicit failed disk replacement: draft remains, actual committed state unchanged.
                byte[] persisted = File.ReadAllBytes(path);
                Mode(panel, false);
                using (var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Click(panel, "AudioApplyRouting");
                    Assert.Contains("not saved", Status(panel));
                }
                Assert.True(settings.UseAudioEndpoints);
                Assert.Equal(persisted, File.ReadAllBytes(path));
                Assert.True(Find<Button>(panel, "AudioApplyRouting").IsEnabled);
                Click(panel, "AudioDiscardRouting");
                Assert.Equal(1, Find<ComboBox>(panel, "AudioRoutingMode").SelectedIndex);
                Mode(panel, false);
                Click(panel, "AudioApplyRouting");
                loaded = Load();
                Assert.False(loaded.UseAudioEndpoints);
                Assert.Equal(3, loaded.EndpointTracks.Count);
                var plan = AudioSourcePlan.Create(loaded, () => Devices().Where(e => e.Flow == EndpointFlow.Microphone)
                    .Select(e => new CaptureEngine.AudioDevice { Id = e.Id, Name = e.Name, IsDefault = e.IsDefault ? 1 : 0 }).ToArray());
                Assert.Null(plan.Endpoints);
                Assert.True(plan.SeparateMics);
                Assert.Equal(4, plan.AudioTracks);
                Assert.Collection(plan.Mics,
                    mic => Assert.Equal(new Microphones.Input("", "Mic 1"), mic),
                    mic => Assert.Equal(new Microphones.Input("mic-a", "Mic (Fixture A)"), mic),
                    mic => Assert.Equal(new Microphones.Input("mic-b", "Mic (Fixture B)"), mic));
                Mode(panel, true);
                Assert.Contains("3 enabled exact endpoint", Summary(panel));
                Click(panel, "AudioDiscardRouting");
                Assert.False(settings.UseAudioEndpoints);
            }
            finally
            {
                AppSettings.SaveDisabled = true;
                if (old == null) { if (File.Exists(path)) File.Delete(path); }
                else File.WriteAllBytes(path, old);
            }
        });
    }

    [Fact]
    public async Task Transaction_results_restore_controls_and_never_claim_capture_readiness()
    {
        await Sta(() =>
        {
            Assert.True(AppSettings.SaveDisabled);
            var settings = new AppSettings { UseAudioEndpoints = false, RecordMic = false, MicDeviceIds = [""] };
            var view = View();
            bool oldAvailable = true;
            int restarts = 0, saves = 0;
            var panel = view.CreateAudioRoutingPanel(settings, null, (baseline, candidate) =>
                Task.FromResult(!AudioRoutingPreferences.Read(settings).Equivalent(baseline) ? AudioRoutingApplyResult.StaleDraft
                    : Recorder.ApplyAudioRouting(settings, candidate, next =>
                    { saves++; return settings.TrySave(audioRouting: next); }, true, false,
                        () => { restarts++; return !settings.UseAudioEndpoints && oldAvailable; },
                        () => throw new InvalidOperationException("restore should save"))));
            Assert.False(Find<Button>(panel, "AudioRefreshDevices").IsEnabled);
            Click(panel, "AudioRefreshDevices");
            Mode(panel, true);
            Assert.Contains("video only", Summary(panel));
            Click(panel, "AudioApplyRouting");
            Assert.Contains("Previous audio routing restored", Status(panel));
            Assert.Equal(2, saves);
            Assert.Equal(2, restarts);
            Assert.False(settings.UseAudioEndpoints);
            Assert.Equal(0, Find<ComboBox>(panel, "AudioRoutingMode").SelectedIndex);
            Mode(panel, true);
            oldAvailable = false;
            Click(panel, "AudioApplyRouting");
            Assert.Contains("not currently available", Status(panel));
            Assert.False(settings.UseAudioEndpoints);
            Mode(panel, true);
            settings.RecordMic = true; // another settings writer changes the baseline.
            Click(panel, "AudioApplyRouting");
            Assert.Contains("changed elsewhere", Status(panel));
            Assert.Equal(0, Find<ComboBox>(panel, "AudioRoutingMode").SelectedIndex);
            Assert.True(Find<ToggleButton>(panel, "RecordMicrophone").IsChecked);
            Assert.Equal(4, saves);
            Assert.Equal(4, restarts);
        });
    }

    // The production transaction and an in-memory save: no recorder, device or stream.
    private sealed class DirectRoute(AppSettings settings)
    {
        internal int Saves, Restarts;
        internal bool Active, Companion, SaveFails, RestartFails;
        internal Task<AudioRoutingApplyResult> Apply(AudioRoutingPreferences baseline, AudioRoutingPreferences candidate) =>
            Task.FromResult(!AudioRoutingPreferences.Read(settings).Equivalent(baseline) ? AudioRoutingApplyResult.StaleDraft
                : Recorder.ApplyAudioRouting(settings, candidate, next =>
                {
                    if (SaveFails) return false;
                    Saves++;
                    return settings.TrySave(audioRouting: next);
                }, Active, Companion, () => { Restarts++; return !RestartFails || Restarts % 2 == 0; },
                    () => throw new InvalidOperationException("must not stop")));
    }

    private static string[] Offered(DependencyObject root, string picker) =>
        Find<ComboBox>(root, picker).Items.Cast<string>().ToArray();

    private static bool DecisionShown(DependencyObject root) =>
        ((FrameworkElement)Find<Button>(root, "AudioApplyRouting").Parent).Visibility == Visibility.Visible;

    [Fact]
    public Task Settings_rail_warns_before_navigation_and_shares_recovery_with_audio() =>
        NativeOverlayTests.Sta(async () =>
        {
            Assert.True(AppSettings.SaveDisabled);
            Assert.False(NativeWindow.LiveRecorderAllowed);
            var settings = AppSettings.Current;
            var before = AudioRoutingPreferences.Read(settings);
            var track = new EndpointTrack(EndpointFlow.Playback, "render-a", "Speakers");
            AudioGraphReading Reading(EndpointStage stage, int result = 0) =>
                new(7, [new(track, new EndpointStatus(0, track.Flow, stage, result, 48000, 2, 48000, 0, null, null))]);
            NativeWindow? window = null;
            try
            {
                settings.UseAudioEndpoints = true;
                settings.EndpointTracks = [track];
                window = new NativeWindow();
                var rail = (Panel)window.FindName("RailBottom");
                var workspace = (ContentControl)window.FindName("OtherWorkspace");
                var button = Find<Button>(rail, "NavSettings");
                var badge = Find<TextBlock>(button, "SettingsAudioWarning");
                Assert.IsNotType<NativeSettingsView>(workspace.Content);
                Assert.Equal(Visibility.Collapsed, badge.Visibility);
                window.RefreshAudioWarnings(Reading(EndpointStage.Initialize, unchecked((int)0x8889000A)));
                Assert.Equal("!", badge.Text);
                Assert.Equal(Visibility.Visible, badge.Visibility);
                Assert.False(badge.IsHitTestVisible);
                Assert.False(badge.Focusable);
                Assert.True(button.Focusable);
                Assert.True(button.IsTabStop);
                Assert.Equal("Settings", AutomationProperties.GetName(button));
                Assert.Equal("Audio needs attention", AutomationProperties.GetItemStatus(button));
                Assert.Contains("Audio needs attention", Assert.IsType<string>(button.ToolTip));

                var apply = typeof(NativeWindow).GetMethod("ApplyViewport", BindingFlags.Instance | BindingFlags.NonPublic)!;
                foreach (double width in new[] { 900d, 1440d })
                {
                    window.Width = width;
                    apply.Invoke(window, [false]);
                    var root = (FrameworkElement)window.Content;
                    root.Measure(new Size(width, 900));
                    root.Arrange(new Rect(0, 0, width, 900));
                    root.UpdateLayout();
                    Assert.Same(button, Find<Button>(rail, "NavSettings"));
                    Assert.True(badge.ActualWidth > 0);
                    var bounds = badge.TransformToAncestor(button).TransformBounds(new Rect(badge.RenderSize));
                    Assert.InRange(bounds.Left, 0, button.ActualWidth - bounds.Width + 0.5);
                }

                window.RefreshAudioWarnings(Reading(EndpointStage.Pending));
                Click(rail, "NavSettings");
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var view = Assert.IsType<NativeSettingsView>(workspace.Content);
                var category = Find<RadioButton>(view, "SettingsCategory:audio");
                Assert.Equal("Audio, needs attention", AutomationProperties.GetName(category));
                category.IsChecked = true;
                var line = Find<TextBlock>(view, "AudioTrackWarning:0");
                Assert.Contains("0x8889000A", line.Text);
                Assert.Equal("Current workspace, Audio needs attention", AutomationProperties.GetItemStatus(button));
                window.RefreshAudioWarnings(Reading(EndpointStage.Streaming));
                Assert.Same(button, Find<Button>(rail, "NavSettings"));
                Assert.Same(line, Find<TextBlock>(view, "AudioTrackWarning:0"));
                Assert.Equal(Visibility.Collapsed, line.Visibility);
                Assert.Equal(Visibility.Collapsed, badge.Visibility);
                Assert.Equal("Settings", AutomationProperties.GetName(button));
                Assert.Equal("Audio", AutomationProperties.GetName(category));
                Assert.Equal("Current workspace", AutomationProperties.GetItemStatus(button));
            }
            finally
            {
                if (window != null)
                    typeof(NativeWindow).GetMethod("DisposeWindow", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
                before.Write(settings);
            }
        });

    [Fact]
    public Task Available_update_marks_settings_rail_and_general_category_until_it_clears() =>
        NativeOverlayTests.Sta(async () =>
        {
            NativeWindow? window = null;
            var show = typeof(NativeWindow).GetMethod("ShowSettingsUpdate", BindingFlags.Instance | BindingFlags.NonPublic)!;
            try
            {
                window = new NativeWindow();
                var rail = (Panel)window.FindName("RailBottom");
                var workspace = (ContentControl)window.FindName("OtherWorkspace");
                var button = Find<Button>(rail, "NavSettings");
                var badge = Find<TextBlock>(button, "SettingsAudioWarning");
                Assert.Equal(Visibility.Collapsed, badge.Visibility);

                show.Invoke(window, ["0.2.3"]);
                Assert.Equal(Visibility.Visible, badge.Visibility);
                Assert.Equal("Update 0.2.3 available", AutomationProperties.GetItemStatus(button));
                Assert.Equal("Settings — Update 0.2.3 available", button.ToolTip);

                // A Settings page opened later picks up the update that is already known.
                Click(rail, "NavSettings");
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var view = Assert.IsType<NativeSettingsView>(workspace.Content);
                var general = Find<RadioButton>(view, "SettingsCategory:general");
                var mark = Find<TextBlock>(general, "SettingsGeneralUpdate");
                Assert.Equal("!", mark.Text);
                Assert.Equal(Visibility.Visible, mark.Visibility);
                Assert.Equal("General, update 0.2.3 available", AutomationProperties.GetName(general));
                Assert.Equal("Current workspace, Update 0.2.3 available", AutomationProperties.GetItemStatus(button));

                show.Invoke(window, [null]);
                Assert.Equal(Visibility.Collapsed, badge.Visibility);
                Assert.Equal(Visibility.Collapsed, mark.Visibility);
                Assert.Equal("General", AutomationProperties.GetName(general));
                Assert.Equal("Settings", button.ToolTip);
                Assert.Equal("Current workspace", AutomationProperties.GetItemStatus(button));
            }
            finally
            {
                if (window != null)
                    typeof(NativeWindow).GetMethod("DisposeWindow", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            }
        });

    [Fact]
    public Task Settings_categories_start_at_the_same_x_with_or_without_a_scrollbar() =>
        NativeOverlayTests.Sta(async () =>
        {
            NativeWindow? window = null;
            try
            {
                window = new NativeWindow();
                var rail = (Panel)window.FindName("RailBottom");
                Click(rail, "NavSettings");
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var view = Assert.IsType<NativeSettingsView>(((ContentControl)window.FindName("OtherWorkspace")).Content);
                var root = (FrameworkElement)window.Content;
                var scroller = Find<ScrollViewer>(view, "SettingsContentScroll");
                var page = Find<StackPanel>(view, "SettingsPage");
                (double Left, Visibility Bar) Measure(string category)
                {
                    Find<RadioButton>(view, "SettingsCategory:" + category).IsChecked = true;
                    for (int pass = 0; pass < 3; pass++)
                    {
                        root.Measure(new Size(1440, 900));
                        root.Arrange(new Rect(0, 0, 1440, 900));
                        root.UpdateLayout();
                    }
                    return (page.TransformToAncestor(root).Transform(new Point()).X, scroller.ComputedVerticalScrollBarVisibility);
                }
                // The inline shortcut reference now makes the unfiltered page scroll.
                Assert.Equal(Visibility.Visible, Measure("hotkeys").Bar);
                Find<System.Windows.Controls.TextBox>(view, "KeysSearch").Text = "Focus search";
                var hotkeys = Measure("hotkeys");
                var notifications = Measure("notifications");
                Assert.Equal(Visibility.Collapsed, hotkeys.Bar);
                Assert.Equal(Visibility.Visible, notifications.Bar);
                Assert.Equal(hotkeys.Left, notifications.Left, 1);
                Assert.Equal(hotkeys.Left, Measure("hotkeys").Left, 1);
            }
            finally
            {
                if (window != null)
                    typeof(NativeWindow).GetMethod("DisposeWindow", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            }
        });

    [Fact]
    public async Task Only_fresh_complete_inventory_for_the_saved_route_can_mark_it_missing()
    {
        await Sta(() =>
        {
            var track = new EndpointTrack(EndpointFlow.Playback, "render-a", "Speakers");
            var settings = new AppSettings { UseAudioEndpoints = true, EndpointTracks = [track] };
            var view = View();
            bool failed = true;
            AudioEndpoint[] devices = [new(track.Flow, "render-b", track.Label, true)];
            var panel = view.CreateAudioRoutingPanel(settings, () => failed
                ? Task.FromException<IReadOnlyList<AudioEndpoint>>(new IOException("Fixture listing failed"))
                : Task.FromResult<IReadOnlyList<AudioEndpoint>>(devices), new DirectRoute(settings).Apply);
            bool warned = false;
            view.AttachAudioWarnings(new(), value => warned = value);
            Click(panel, "AudioRefreshDevices");
            Assert.False(warned);
            failed = false;
            Click(panel, "AudioRefreshDevices");
            Assert.True(warned);
            Assert.Contains("Not found", Find<TextBlock>(panel, "AudioTrackWarning:0").Text);
            failed = true;
            Click(panel, "AudioRefreshDevices");
            Assert.False(warned);
            failed = false;
            Click(panel, "AudioRefreshDevices");
            Assert.True(warned);
            devices = Devices();
            Click(panel, "AudioRefreshDevices");
            Assert.False(warned);
            Assert.Equal(track, Assert.Single(settings.EndpointTracks));
        });
    }

    [Fact]
    public Task A_listing_started_on_a_retired_graph_cannot_mark_the_replacement_missing() =>
        NativeOverlayTests.Sta(async () =>
        {
            var track = new EndpointTrack(EndpointFlow.Playback, "render-a", "Speakers");
            var settings = new AppSettings { UseAudioEndpoints = true, EndpointTracks = [track] };
            var listing = new TaskCompletionSource<IReadOnlyList<AudioEndpoint>>();
            var view = View();
            var panel = view.CreateAudioRoutingPanel(settings, () => listing.Task, new DirectRoute(settings).Apply);
            bool warned = false;
            view.AttachAudioWarnings(new(), value => warned = value);
            view.RefreshAudioWarnings(new(1, [new(track, null)]));
            Click(panel, "AudioRefreshDevices");
            Assert.False(Find<Button>(panel, "AudioRefreshDevices").IsEnabled);
            view.RefreshAudioWarnings(new(2, [new(track, null)]));
            listing.SetResult([]);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.True(Find<Button>(panel, "AudioRefreshDevices").IsEnabled);
            Assert.False(warned);
            Assert.Equal(Visibility.Collapsed, Find<TextBlock>(panel, "AudioTrackWarning:0").Visibility);
        });

    [Fact]
    public async Task A_stale_panel_cannot_project_a_failure_for_a_previously_selected_route()
    {
        await Sta(() =>
        {
            var track = new EndpointTrack(EndpointFlow.Playback, "render-a", "Speakers");
            var settings = new AppSettings { UseAudioEndpoints = true, EndpointTracks = [track] };
            var view = View();
            var panel = view.CreateAudioRoutingPanel(settings, () => Task.FromResult<IReadOnlyList<AudioEndpoint>>(Devices()),
                new DirectRoute(settings).Apply, direct: true);
            view.RefreshAudioWarnings(new(1, [new(track, new EndpointStatus(0, track.Flow, EndpointStage.Initialize,
                unchecked((int)0x8889000A), 0, 0, 0, 0, null, null))]));
            Assert.Equal(Visibility.Visible, Find<TextBlock>(panel, "AudioTrackWarning:0").Visibility);
            settings.EndpointTracks = [track with { DeviceId = "render-b" }];
            Click(panel, "AudioRefreshDevices");
            Assert.Equal(Visibility.Collapsed, Find<TextBlock>(panel, "AudioTrackWarning:0").Visibility);
            Assert.Equal("Audio", AutomationProperties.GetName(Find<RadioButton>(view, "SettingsCategory:audio")));
        });
    }

    [Fact]
    public async Task Confirmed_route_failure_marks_the_card_and_audio_category_until_streaming()
    {
        await Sta(() =>
        {
            Assert.True(AppSettings.SaveDisabled);
            var settings = new AppSettings { UseAudioEndpoints = true,
                EndpointTracks = [new(EndpointFlow.Playback, "render-a", "Speakers")] };
            var lane = new EndpointStatus(0, EndpointFlow.Playback, EndpointStage.Initialize,
                unchecked((int)0x8889000A), 0, 0, 0, 0, null, null);
            var view = View();
            var panel = view.CreateAudioRoutingPanel(settings, () => Task.FromResult<IReadOnlyList<AudioEndpoint>>(Devices()),
                new DirectRoute(settings).Apply, direct: true);
            view.RefreshAudioWarnings(new(1, [new(settings.EndpointTracks[0], lane)]));
            var nav = Find<RadioButton>(view, "SettingsCategory:audio");
            var warning = Find<TextBlock>(panel, "AudioTrackWarning:0");
            Assert.Equal(Visibility.Visible, warning.Visibility);
            Assert.StartsWith("! ", warning.Text);
            Assert.Contains("0x8889000A", AutomationProperties.GetName(warning));
            Assert.Equal(Visibility.Visible, Find<TextBlock>(nav, "AudioCategoryWarning").Visibility);
            Assert.Equal("Audio, needs attention", AutomationProperties.GetName(nav));

            lane = lane with { Stage = EndpointStage.Streaming, HResult = 0 };
            view.RefreshAudioWarnings(new(1, [new(settings.EndpointTracks[0], lane)]));
            Assert.Equal(Visibility.Collapsed, warning.Visibility);
            Click(panel, "AudioRefreshDevices");
            Assert.Equal(Visibility.Collapsed, Find<TextBlock>(panel, "AudioTrackWarning:0").Visibility);
            Assert.Equal(Visibility.Collapsed, Find<TextBlock>(nav, "AudioCategoryWarning").Visibility);
            Assert.Equal("Audio", AutomationProperties.GetName(nav));
        });
    }

    [Fact]
    public async Task Direct_choices_persist_once_each_without_add_apply_or_duplicates()
    {
        await Sta(() =>
        {
            Assert.True(AppSettings.SaveDisabled);
            var settings = new AppSettings { UseAudioEndpoints = true, RecordMic = false, MicDeviceIds = [""],
                EndpointTracks = [new(EndpointFlow.Playback, "RENDER-A", "Saved speakers", DefaultMixPercent: 90),
                    new(EndpointFlow.Microphone, "missing", "Unplugged input", false, 70)] };
            var missing = settings.EndpointTracks[1];
            var route = new DirectRoute(settings);
            var panel = View().CreateAudioRoutingPanel(settings, () => Task.FromResult<IReadOnlyList<AudioEndpoint>>(
                [.. Devices(), new(EndpointFlow.Playback, "render-b", "Repeated id", false), new(EndpointFlow.Playback, " ", "No id", false)]),
                route.Apply, direct: true);
            Assert.Equal(0, route.Saves);
            Assert.False(DecisionShown(panel));
            Assert.Empty(Offered(panel, "AudioEndpointPicker"));
            Click(panel, "AudioRefreshDevices");
            Assert.Equal(0, route.Saves);
            // Saved identity matches case-insensitively, and nothing beyond enumerated devices is offered.
            Assert.Equal(["Fixture headset"], Offered(panel, "AudioEndpointPicker"));
            Assert.Equal(["Microphone (Fixture A)", "Microphone (Fixture B)"], Offered(panel, "AudioExactMicrophonePicker"));
            Assert.Contains("selection retained", Find<TextBlock>(panel, "AudioTrackAvailability:1").Text);

            Find<ComboBox>(panel, "AudioEndpointPicker").SelectedIndex = 0;
            Assert.Equal(1, route.Saves);
            Assert.Equal(["RENDER-A", "missing", "render-b"], settings.EndpointTracks.Select(t => t.DeviceId));
            Assert.Equal(missing, settings.EndpointTracks[1]);
            Assert.Equal("Fixture headset", settings.EndpointTracks[2].Label);
            Assert.Empty(Offered(panel, "AudioEndpointPicker"));
            Assert.False(Find<ComboBox>(panel, "AudioEndpointPicker").IsEnabled);
            Assert.Contains("next recording", Status(panel));

            Click(panel, "AudioTrackUp:2");
            Assert.Equal(["render-b", "missing", "RENDER-A"], settings.EndpointTracks.Select(t => t.DeviceId));
            Find<ToggleButton>(panel, "AudioTrackEnabled:1").IsChecked = true;
            Assert.True(settings.EndpointTracks[1].Enabled);
            Assert.Equal(3, route.Saves);

            // Typing and dragging save once, when finished, and keep the same control.
            var label = Find<TextBox>(panel, "AudioTrackLabel:0");
            foreach (string text in new[] { "H", "He", "Headset" }) label.Text = text;
            var mix = Find<Slider>(panel, "AudioTrackMix:0");
            foreach (int level in new[] { 90, 80, 65 }) mix.Value = level;
            Assert.Equal(3, route.Saves);
            mix.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            label.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal(4, route.Saves);
            Assert.Equal(("Headset", 65), (settings.EndpointTracks[0].Label, settings.EndpointTracks[0].DefaultMixPercent));
            Assert.Same(label, Find<TextBox>(panel, "AudioTrackLabel:0"));

            Click(panel, "AudioRemoveTrack:0");
            Assert.Equal(["missing", "RENDER-A"], settings.EndpointTracks.Select(t => t.DeviceId));
            Assert.Equal(["Fixture headset"], Offered(panel, "AudioEndpointPicker"));

            // The other route's configuration survives a direct switch.
            Find<RadioButton>(panel, "AudioRouteChoice:Simple").IsChecked = true;
            Assert.False(settings.UseAudioEndpoints);
            Find<ToggleButton>(panel, "RecordMicrophone").IsChecked = true;
            Find<ComboBox>(panel, "AudioMicrophonePicker").SelectedIndex = 1; // mic-b
            Assert.True(settings.RecordMic);
            Assert.Equal(["", "mic-b"], settings.MicDeviceIds);
            Assert.Equal(["Microphone (Fixture A)"], Offered(panel, "AudioMicrophonePicker"));
            Click(panel, "AudioRemoveMic:0");
            Assert.Equal(["mic-b"], settings.MicDeviceIds);
            Assert.Equal(9, route.Saves);
            Assert.Equal(0, route.Restarts);
            Assert.Equal(2, settings.EndpointTracks.Count);
            Assert.False(DecisionShown(panel));
            Assert.True(AudioRoutingPreferences.Read(AppSettings.Parse(settings.ToJson())).Equivalent(AudioRoutingPreferences.Read(settings)));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Active_routing_edit_automatically_restarts_once_without_a_reset_prompt(bool discord)
    {
        await Sta(() =>
        {
            var settings = new AppSettings { UseAudioEndpoints = true,
                EndpointTracks = [new(EndpointFlow.Playback, "render-a", "Speakers")] };
            var route = new DirectRoute(settings) { Active = true, Companion = discord };
            var panel = View().CreateAudioRoutingPanel(settings, null, route.Apply, direct: true);
            Find<ToggleButton>(panel, "AudioTrackEnabled:0").IsChecked = false;
            Assert.Equal((1, 1), (route.Saves, route.Restarts));
            Assert.False(DecisionShown(panel));
            Assert.False(settings.EndpointTracks[0].Enabled);
            Assert.Contains(discord ? "authorization" : "restarted", Status(panel));
        });
    }

    [Fact]
    public async Task Direct_mix_preserves_replay_and_failed_graph_changes_roll_back()
    {
        await Sta(() =>
        {
            Assert.True(AppSettings.SaveDisabled);
            var settings = new AppSettings { UseAudioEndpoints = true,
                EndpointTracks = [new(EndpointFlow.Playback, "render-a", "Speakers")] };
            var route = new DirectRoute(settings) { Active = true };
            var panel = View().CreateAudioRoutingPanel(settings, null, route.Apply, direct: true);

            // Mix defaults leave the running graph alone.
            Find<Slider>(panel, "AudioTrackMix:0").Value = 65;
            Find<Slider>(panel, "AudioTrackMix:0").RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal((1, 0), (route.Saves, route.Restarts));
            Assert.Contains("without restarting", Status(panel));

            // A failed automatic restart restores both the preferences and the control.
            route.RestartFails = true;
            Find<ToggleButton>(panel, "AudioTrackEnabled:0").IsChecked = false;
            Assert.Contains("Previous audio routing restored", Status(panel));
            Assert.True(settings.EndpointTracks[0].Enabled);
            Assert.True(Find<ToggleButton>(panel, "AudioTrackEnabled:0").IsChecked);
            Assert.False(DecisionShown(panel));

            route.RestartFails = false;
            Find<ToggleButton>(panel, "AudioTrackEnabled:0").IsChecked = false;
            Assert.False(settings.EndpointTracks[0].Enabled);
            Assert.Equal(3, route.Restarts);

            // A failed save keeps the previous preferences and offers retry or discard.
            route.Active = false;
            route.SaveFails = true;
            Find<ToggleButton>(panel, "AudioTrackEnabled:0").IsChecked = true;
            Assert.Contains("not saved", Status(panel));
            Assert.False(settings.EndpointTracks[0].Enabled);
            Assert.True(DecisionShown(panel));
            route.SaveFails = false;
            Click(panel, "AudioApplyRouting");
            Assert.True(settings.EndpointTracks[0].Enabled);
            Assert.False(DecisionShown(panel));

            // Another settings writer wins; the panel reloads instead of overwriting it.
            settings.RecordMic = !settings.RecordMic;
            bool recordMic = settings.RecordMic;
            Find<ToggleButton>(panel, "AudioTrackEnabled:0").IsChecked = false;
            Assert.Contains("changed elsewhere", Status(panel));
            Assert.Equal(recordMic, settings.RecordMic);
            Assert.True(settings.EndpointTracks[0].Enabled);
            Assert.True(Find<ToggleButton>(panel, "AudioTrackEnabled:0").IsChecked);
        });
    }

    [Fact]
    public async Task Direct_idle_to_active_race_uses_current_graph_and_restarts_once()
    {
        await Sta(() =>
        {
            var settings = new AppSettings { UseAudioEndpoints = true,
                EndpointTracks = [new(EndpointFlow.Playback, "render-a", "Speakers")] };
            var route = new DirectRoute(settings);
            var panel = View().CreateAudioRoutingPanel(settings, null, (baseline, candidate) =>
            {
                // Recorder begins after the UI observed an idle graph.
                route.Active = true;
                return route.Apply(baseline, candidate);
            }, direct: true);
            Find<ToggleButton>(panel, "AudioTrackEnabled:0").IsChecked = false;
            Assert.Equal((1, 1), (route.Saves, route.Restarts));
            Assert.False(settings.EndpointTracks[0].Enabled);
            Assert.False(DecisionShown(panel));
        });
    }

    [Fact]
    public async Task Direct_edits_during_a_transaction_are_kept_and_sent_once_afterwards()
    {
        await Sta(() =>
        {
            var settings = new AppSettings { UseAudioEndpoints = false, RecordMic = false, SeparateMicTracks = false };
            var calls = new List<AudioRoutingPreferences>();
            // Continuations run inline on this thread; no dispatcher is needed to observe ordering.
            var first = new TaskCompletionSource<AudioRoutingApplyResult>();
            var panel = View().CreateAudioRoutingPanel(settings, null, (baseline, candidate) =>
            {
                Assert.True(AudioRoutingPreferences.Read(settings).Equivalent(baseline));
                calls.Add(candidate.Copy());
                if (calls.Count == 1) return first.Task;
                candidate.Copy().Write(settings);
                return Task.FromResult(AudioRoutingApplyResult.SavedDeferred);
            }, direct: true);
            Find<ToggleButton>(panel, "RecordMicrophone").IsChecked = true;
            Assert.True(Find<ComboBox>(panel, "AudioRoutingMode").IsEnabled);
            Find<ToggleButton>(panel, "SeparateMicrophoneTracks").IsChecked = true;
            Assert.Single(calls);
            calls[0].Copy().Write(settings);
            first.SetResult(AudioRoutingApplyResult.SavedDeferred);
            Assert.Equal(2, calls.Count);
            Assert.False(calls[0].SeparateMic);
            Assert.True(settings.RecordMic && settings.SeparateMicTracks);
            Assert.True(Find<ToggleButton>(panel, "SeparateMicrophoneTracks").IsChecked);
        });
    }

    [Fact]
    public async Task First_visible_entry_lists_devices_once_and_invents_none()
    {
        await Sta(() =>
        {
            var settings = new AppSettings { UseAudioEndpoints = true,
                EndpointTracks = [new(EndpointFlow.Playback, "gone", "Unplugged")] };
            var before = AudioRoutingPreferences.Read(settings).Copy();
            int enumerations = 0;
            var panel = View().CreateAudioRoutingPanel(settings,
                () => { enumerations++; return Task.FromResult<IReadOnlyList<AudioEndpoint>>([]); },
                (_, _) => throw new InvalidOperationException("Listing must not save"), direct: true);
            var page = new Grid();
            page.Children.Add(panel);
            panel.Visibility = Visibility.Collapsed;
            // Never-shown presentation source, as in the gallery hover tests.
            using var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Audio entry fixture")
                { Width = 1, Height = 1, WindowStyle = unchecked((int)0x80000000) });
            source.RootVisual = page;
            void Settle() => panel.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Settle();
            Assert.True(page.IsVisible);
            Assert.Equal(0, enumerations); // another category is showing
            panel.Visibility = Visibility.Visible;
            Settle();
            Assert.True(panel.IsVisible);
            Assert.Equal(1, enumerations);
            Assert.Empty(Offered(panel, "AudioEndpointPicker"));
            Assert.Empty(Offered(panel, "AudioExactMicrophonePicker"));
            Assert.Contains("selection retained", Find<TextBlock>(panel, "AudioTrackAvailability:0").Text);
            panel.Visibility = Visibility.Collapsed;
            panel.Visibility = Visibility.Visible;
            Settle();
            Assert.Equal(1, enumerations);
            Click(panel, "AudioRefreshDevices");
            Assert.Equal(2, enumerations);
            Assert.True(before.Equivalent(AudioRoutingPreferences.Read(settings)));
        });
    }

    [Fact]
    public async Task Protected_native_panel_is_session_only_and_renders_both_routes_at_three_widths()
    {
        await Sta(() =>
        {
            Assert.True(AppSettings.SaveDisabled);
            Assert.False(NativeWindow.LiveRecorderAllowed);
            var settings = AppSettings.Current;
            var before = AudioRoutingPreferences.Read(settings).Copy();
            var fixture = new AppSettings { UseAudioEndpoints = false, RecordMic = true, MicDeviceIds = ["", "fixture-mic"],
                EndpointTracks = [new(EndpointFlow.Playback, "fixture-render", "Fixture playback"),
                    new(EndpointFlow.Microphone, "fixture-mic", "Fixture input")] };
            string? evidence = Environment.GetEnvironmentVariable("MUNINN_AUDIO_EVIDENCE");
            try
            {
                AudioRoutingPreferences.Read(fixture).Copy().Write(settings);
                foreach (string theme in new[] { "Dark", "Light", "Onyx", "Custom" })
                {
                    var view = View();
                    view.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Muninn;component/NativeUi/Design.xaml", UriKind.Relative) });
                    view.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Muninn;component/NativeUi/SettingsControls.xaml", UriKind.Relative) });
                    var choice = ThemeResources.ThemeChoiceFrom(theme);
                    var document = new ThemeDocument(theme, ThemePalette.Get(theme == "Custom" ? ThemeChoice.Slate : choice));
                    var legacy = new ResourceDictionary();
                    new ThemeResources().ApplyPreview(legacy, document, false);
                    view.Resources.MergedDictionaries.Add(legacy);
                    foreach (var (key, brush) in NativeThemePreferences.BrushesFor(document)) view.Resources[key] = brush;
                    view.Background = (Brush)view.Resources["Panel"];
                    Find<RadioButton>(view, "SettingsCategory:audio").IsChecked = true;
                    var panel = Find<StackPanel>(view, "AudioSourcesPanel");
                    Assert.False(Find<Button>(panel, "AudioRefreshDevices").IsEnabled);
                    foreach (bool advanced in new[] { false, true })
                    {
                        Mode(panel, advanced);
                        foreach (int width in new[] { 1500, 1032, 864 })
                        {
                            for (int pass = 0; pass < 4; pass++)
                            {
                                view.Measure(new Size(width, 900)); view.Arrange(new Rect(0, 0, width, 900)); view.UpdateLayout();
                            }
                            Assert.True(panel.ActualWidth > 0 && panel.ActualWidth <= width);
                            foreach (var control in Walk(panel).OfType<FrameworkElement>()
                                .Where(e => e is Button or ComboBox or TextBox or ToggleButton or Slider))
                            {
                                var bounds = control.TransformToAncestor(panel).TransformBounds(new Rect(control.RenderSize));
                                Assert.True(bounds.Left >= -1 && bounds.Right <= panel.ActualWidth + 1, $"{theme}/{width}: {AutomationProperties.GetAutomationId(control)} {bounds}");
                            }
                            if (evidence != null)
                            {
                                var bitmap = new RenderTargetBitmap(width, 900, 96, 96, PixelFormats.Pbgra32);
                                bitmap.Render(view);
                                var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
                                using var file = File.Create(Path.Combine(evidence, $"{theme}-{width}-{(advanced ? "advanced" : "simple")}.png"));
                                png.Save(file);
                            }
                        }
                    }
                    Assert.False(settings.UseAudioEndpoints);
                    Click(panel, "AudioApplyRouting");
                    Assert.True(settings.UseAudioEndpoints);
                    Assert.Contains("Session routing applied", Status(panel));
                    AudioRoutingPreferences.Read(fixture).Copy().Write(settings);
                }
            }
            finally { before.Write(settings); }
        });
    }
}
