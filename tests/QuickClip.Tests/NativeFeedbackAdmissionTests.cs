using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QuickClip.NativeUi;
using QuickClip.Recording;
using QuickClip.Recording.Companion;
using QuickClip.Shell;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Image = System.Windows.Controls.Image;
using ListBox = System.Windows.Controls.ListBox;
using RadioButton = System.Windows.Controls.RadioButton;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class NativeFeedbackAdmissionTests
{
    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var descendant in Walk(child)) yield return descendant;
    }
    private static T Find<T>(DependencyObject root,string id) where T:DependencyObject =>
        Walk(root).OfType<T>().Single(e=>AutomationProperties.GetAutomationId(e)==id);
    private static void Invoke(DependencyObject root,string id) =>
        ((IInvokeProvider)new ButtonAutomationPeer(Find<Button>(root,id)).GetPattern(PatternInterface.Invoke)).Invoke();
    private static async Task Drain()=>await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

    // Records every request that would leave the page; performs none of them.
    private sealed class RecordingHost : IFeedbackHost, IFeedbackPreview, IDeviceCatalog
    {
        public readonly List<string> Calls = new();
        public IFeedbackPreview Preview => this;
        public IDeviceCatalog Devices => this;
        bool IFeedbackPreview.Available => true;
        bool IDeviceCatalog.Available => true;
        public bool AssetsAdmitted(FrameworkElement page) => true;
        public string? PickFile(FrameworkElement page, string title, string filter) { Calls.Add("pick"); return null; }
        public void ConfiguredSave() => Calls.Add("configured");
        public void CompactBanner() => Calls.Add("compact");
        public void SavedBanner() => Calls.Add("saved");
        public void SavedImage() => Calls.Add("image");
        public void EventBanner(BannerKind kind) => Calls.Add("event " + kind);
        public string RecordingIcons(bool warning) { Calls.Add("icons"); return ""; }
        public string IconStatus => "Fixture status.";
        public Task<bool> AuditionAsync(string? endpointId, int volume, string? customPath)
        {
            Calls.Add("audition");
            return Task.FromResult(true);
        }
        public Task<IReadOnlyList<CatalogDevice>> ListAsync(FeedbackDeviceKind kind, CancellationToken cancellationToken)
        {
            Calls.Add("list");
            return Task.FromResult<IReadOnlyList<CatalogDevice>>([]);
        }
    }

    private static Task Page(Func<AppSettings, NativeSettingsView, RecordingHost, Task> test) => NativeOverlayTests.Sta(async () =>
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(NativeWindow.LiveRecorderAllowed);
        var settings = AppSettings.Current;
        var before = (settings.ClipOverlay, settings.ClipEvents, settings.ClipNotificationsEnabled, settings.ClipSound,
            settings.ClipSoundVolume, settings.ClipSoundFilePath, settings.ShowGameRecordingIndicator,
            settings.AllowRecordingIconsInCapture, settings.GameRecordingIndicatorAnchor, settings.ShowInactiveSaveNotifications, settings.GameRecordingIndicatorOpacity);
        try
        {
            settings.ClipOverlay = new() { Enabled = true, ImageOnly = true, ImageAppearance = new() };
            settings.ClipEvents = new();
            settings.ClipNotificationsEnabled = settings.ClipSound = true;
            settings.ClipSoundVolume = 100;
            settings.ClipSoundFilePath = null;
            settings.ShowGameRecordingIndicator = settings.AllowRecordingIconsInCapture = true;
            settings.GameRecordingIndicatorAnchor = OverlayAnchor.BottomRight;
            settings.GameRecordingIndicatorOpacity = 1;
            settings.ShowInactiveSaveNotifications = false;
            var host = new RecordingHost();
            NativeSettingsView view;
            NativeSettingsView.FeedbackHostOverride = host;
            try
            {
                var model = new NativeSettingsModel("Dark", false, 1, "Watch", 60, [30, 60], "Separate", ["Separate"]);
                view = new NativeSettingsView(model, _ => {}, _ => {}, _ => {}, _ => {}, _ => {}, _ => {});
            }
            finally { NativeSettingsView.FeedbackHostOverride = null; }
            await test(settings, view, host);
        }
        finally
        {
            (settings.ClipOverlay, settings.ClipEvents, settings.ClipNotificationsEnabled, settings.ClipSound,
                settings.ClipSoundVolume, settings.ClipSoundFilePath, settings.ShowGameRecordingIndicator,
                settings.AllowRecordingIconsInCapture, settings.GameRecordingIndicatorAnchor, settings.ShowInactiveSaveNotifications, settings.GameRecordingIndicatorOpacity) = before;
        }
    });

    private static void Press(DependencyObject root, string id) =>
        Find<RadioButton>(root, id).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    [Fact]
    public Task Three_by_three_placement_persists_each_supported_cell_of_each_channel() => Page((settings, view, _) =>
    {
        AppSettings Saved() => AppSettings.Parse(settings.ToJson());
        foreach (var (layer, id, read, centre) in new (string, string, Func<AppSettings, OverlayAnchor>, bool)[]
        {
            ("Banner", "Bannerplacement", s => s.ClipOverlay.Banner().Anchor, false),
            ("Image", "Imageplacement", s => s.ClipOverlay.Image().Anchor, true),
            ("Hud", "Statusiconplacement", s => s.GameRecordingIndicatorAnchor, false),
        })
        {
            Find<RadioButton>(view, "NotificationLayer:" + layer).IsChecked = true;
            var grid = Assert.IsType<UniformGrid>(Find<RadioButton>(view, id + ":Center").Parent);
            Assert.Equal((3, 3), (grid.Rows, grid.Columns));
            Assert.Equal(Enum.GetValues<OverlayAnchor>().Select(a => id + ":" + a),
                grid.Children.Cast<RadioButton>().Select(AutomationProperties.GetAutomationId));
            foreach (string prefix in new[] { id, "NotificationStage" })
            foreach (var anchor in Enum.GetValues<OverlayAnchor>())
            {
                var previous = read(settings);
                Press(view, prefix + ":" + anchor);
                bool supported = centre || anchor != OverlayAnchor.Center;
                Assert.Equal(supported, Find<RadioButton>(view, prefix + ":" + anchor).IsEnabled);
                var expected = supported ? anchor : previous;
                Assert.Equal(expected, read(Saved()));
                Assert.True(Find<RadioButton>(view, id + ":" + expected).IsChecked);
                Assert.True(Find<RadioButton>(view, "NotificationStage:" + expected).IsChecked);
            }
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Banner_image_and_status_icon_opacity_are_independent_and_round_trip() => Page((settings, view, _) =>
    {
        var stage = Find<NativeFeedbackStage>(view, "NotificationStage");
        double Drawn(FeedbackLayer layer) => stage.Layers.Single(l => l.Item.Layer == layer).Item.Element.Opacity;
        Find<ListBox>(view, "Banneropacity").SelectedItem = .3.ToString("P0");
        Find<ListBox>(view, "Imageopacity").SelectedItem = .7.ToString("P0");
        var saved = AppSettings.Parse(settings.ToJson()).ClipOverlay;
        Assert.Equal(.3, saved.Opacity);
        Assert.Equal(.7, saved.Image().Opacity);
        Assert.Equal(.3, Drawn(FeedbackLayer.Banner));
        Assert.Equal(.7, Drawn(FeedbackLayer.Image));
        Assert.Equal(1, Drawn(FeedbackLayer.Hud));
        var opacity = Find<ListBox>(view, "Statusiconopacity");
        foreach (double value in new[] { .3, .5, .7, .9, 1 })
        {
            opacity.SelectedItem = value.ToString("P0");
            Assert.Equal(value, AppSettings.Parse(settings.ToJson()).GameRecordingIndicatorOpacity);
            Assert.Equal(value, Drawn(FeedbackLayer.Hud));
            Assert.Equal(.3, Drawn(FeedbackLayer.Banner));
            Assert.Equal(.7, Drawn(FeedbackLayer.Image));
            Assert.Equal(value, NativeFeedbackSample.Hud(settings, false, false, out var ignoredAnchor).Opacity);
        }
        Assert.Equal(1, AppSettings.Parse("{}").GameRecordingIndicatorOpacity);
        Assert.Equal(.3, AppSettings.Parse("{\"GameRecordingIndicatorOpacity\":0}").GameRecordingIndicatorOpacity);
        Assert.Equal(1, AppSettings.Parse("{\"GameRecordingIndicatorOpacity\":2}").GameRecordingIndicatorOpacity);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Hud_examples_are_local_and_draw_the_same_icons_as_the_live_renderer() => Page((settings, view, host) =>
    {
        bool original = settings.ShowRecordingMicrophoneIndicator;
        try
        {
            settings.ShowRecordingMicrophoneIndicator = true;
            int calls = host.Calls.Count;
            var actual = Find<NativeBannerSample>(view, "SavedBannerSample");
            foreach (var (id, camera, mic, health) in new[]
            {
                ("SampleHudHealthy", CameraStatus.Off, MicrophoneIndicatorState.Active, CaptureHealthState.Healthy),
                ("SampleHudWaiting", CameraStatus.Off, MicrophoneIndicatorState.Checking, CaptureHealthState.Healthy),
                ("SampleHudQuiet", CameraStatus.Off, MicrophoneIndicatorState.Quiet, CaptureHealthState.Healthy),
                ("SampleHudWarning", CameraStatus.Off, MicrophoneIndicatorState.Active, CaptureHealthState.MissingFrames),
                ("SampleHudCameraLive", CameraStatus.Live, MicrophoneIndicatorState.Active, CaptureHealthState.Healthy),
                ("SampleHudCameraMissing", CameraStatus.Unavailable, MicrophoneIndicatorState.Active, CaptureHealthState.Healthy),
            })
            {
                Find<RadioButton>(view, "NotificationLayer:Hud").IsChecked = true;
                Find<RadioButton>(view, id).IsChecked = true;
                var hud = Assert.IsType<RecordingHudView>(actual.Content);
                Assert.Contains("Synthetic HUD", actual.Caption);
                Assert.Equal(health == CaptureHealthState.MissingFrames, hud.WarningShown);
                Assert.Empty(Walk(hud).OfType<TextBlock>());
                var cameraPill = hud.Children.Cast<Border>().Single(p => AutomationProperties.GetName(p).StartsWith("Webcam"));
                Assert.Equal(ClipNotificationOverlay.WebcamLabel(camera), AutomationProperties.GetName(cameraPill));
                Assert.Equal(camera == CameraStatus.Off ? Visibility.Hidden : Visibility.Visible, cameraPill.Visibility);
                var micPill = hud.Children.Cast<Border>().Single(p => AutomationProperties.GetName(p).StartsWith("Microphone:"));
                Assert.All(Walk(micPill).OfType<System.Windows.Shapes.Path>(), path =>
                    Assert.Equal(ClipNotificationOverlay.MicrophoneStatusBrush(mic), path.Tag as string == "fill" ? path.Fill : path.Stroke));
            }
            Assert.Equal(calls, host.Calls.Count);
        }
        finally { settings.ShowRecordingMicrophoneIndicator = original; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Preview_words_stay_beside_the_stage_and_only_real_events_are_offered_by_default() => Page((settings, view, _) =>
    {
        var stage = Find<NativeFeedbackStage>(view, "NotificationStage");
        Assert.NotEqual("", stage.Label);
        Find<ToggleButton>(view, "Notifywhenclipissaved").IsChecked = false;
        Assert.Contains("notice is off", stage.Status);
        Assert.Equal(stage.Status, Find<TextBlock>(view, "NotificationStage:Status").Text);
        Assert.StartsWith(stage.Label, Find<TextBlock>(view, "NotificationStage:Display").Text);
        var drawn = Walk(stage).OfType<TextBlock>().ToArray();
        Assert.DoesNotContain(stage.StatusLine, drawn);
        Assert.DoesNotContain(drawn, text => text.Text.Contains(stage.Label) || text.Text == stage.Status);
        // The banner preview owns its inline animation action; no standalone audition remains.
        var local = Find<NativeBannerSample>(view, "LocalBannerAppearance");
        Assert.Single(Walk(local).OfType<Button>(), b => AutomationProperties.GetAutomationId(b) == "PlayBannerSample");
        Assert.DoesNotContain(Walk(view).OfType<Button>(), b => AutomationProperties.GetAutomationId(b) == "TestClipSound");
        Assert.DoesNotContain(Walk(view).OfType<Button>(), b => AutomationProperties.GetAutomationId(b) == "PlayBannerSectionSample");

        var row = (WrapPanel)Find<RadioButton>(view, "NotificationEvent:Saved").Parent;
        Assert.DoesNotContain(row.Children.Cast<RadioButton>(), chip =>
            AutomationProperties.GetAutomationId(chip).Contains("Proposed", StringComparison.Ordinal));
        var previewRows = Find<StackPanel>(view,"JobStorageBannerPreviews");
        Assert.Equal(6, Walk(previewRows).OfType<StackPanel>().Count(p => AutomationProperties.GetAutomationId(p).StartsWith("NoticeExample:")));
        foreach (var (id, read) in new (string, Func<AppSettings, bool>)[]
        {
            ("Notifywhenclipissaved", s => s.ClipEvents.Saved), ("Notifywhenreplayisenabled", s => s.ClipEvents.ReplayEnabled),
            ("Notifywhengamerecordingstarts", s => s.ClipEvents.GameStarted),
            ("Notifywhendesktoprecordingstarts", s => s.ClipEvents.DesktopStarted),
            ("Notifywhendesktoprecordingstops", s => s.ClipEvents.DesktopStopped),
            ("Notifyoncapturefailure", s => s.ClipEvents.Failed), ("Notifywhensaveisinactive", s => s.ShowInactiveSaveNotifications),
        })
        {
            bool previous = read(settings);
            Find<ToggleButton>(view, id).IsChecked = !previous;
            Assert.Equal(!previous, read(AppSettings.Parse(settings.ToJson())));
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Choosing_preferences_and_local_samples_never_reach_a_live_service() => Page(async (settings, view, host) =>
    {
        Find<RadioButton>(view, "SettingsCategory:notifications").IsChecked = true;
        await Drain();
        Assert.All(host.Calls, call => Assert.Equal("list", call));
        int listed = host.Calls.Count;
        Press(view, "Bannerplacement:TopLeft");
        Find<ListBox>(view, "Imageopacity").SelectedItem = .5.ToString("P0");
        Find<ListBox>(view, "Statusiconopacity").SelectedItem = .7.ToString("P0");
        Find<ToggleButton>(view, "Playasound").IsChecked = false;
        Find<ToggleButton>(view, "Playasound").IsChecked = true;
        Find<Slider>(view, "Soundvolume").Value = 40;
        Find<RadioButton>(view, "SampleHudWarning").IsChecked = true;
        foreach (var value in Enum.GetValues<BannerKind>().Where(v=>v<=BannerKind.Recovered)) Find<RadioButton>(view, "NotificationEvent:" + value).IsChecked = true;
        Invoke(view, "PlayBannerSample");
        await Drain();
        Assert.Equal(listed, host.Calls.Count);
        Assert.Equal(40, settings.ClipSoundVolume);
        Invoke(view, "AuditionDefaultSound");
        await Drain();
        Assert.Equal("audition", Assert.Single(host.Calls.Skip(listed)));
    });

    [Fact]
    public Task Deferred_asset_validation_rechecks_admission_and_saved_path_before_persistence()=>NativeOverlayTests.Sta(async()=>
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(NativeWindow.LiveRecorderAllowed);
        var folder=Directory.CreateTempSubdirectory("feedback-admission-");
        try
        {
            var profile=Path.Combine(folder.FullName,"settings.json");
            var settings=new AppSettings{ClipSoundFilePath=Path.Combine(folder.FullName,"old.wav")};
            string next=Path.Combine(folder.FullName,"new.wav"),other=Path.Combine(folder.FullName,"external.wav");
            bool admitted=true;int picks=0,decodes=0,writes=0;
            bool Persist(){File.WriteAllText(profile,settings.ToJson());writes++;return true;}
            bool Commit(string? path)=>NativeSettingCommit.TrySet(()=>settings.ClipSoundFilePath,v=>settings.ClipSoundFilePath=v,path,Persist);
            Persist();
            var pending=new TaskCompletionSource<Func<bool>?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var model=new NativeSettingsModel("Dark",false,1,"Watch",settings.RecordFps,RecordingPresets.FrameRates.ToArray(),"Separate",["Separate"]);
            var view=new NativeSettingsView(model,_=>{},_=>{},_=>{},_=>{},_=>{},_=>{});
            var panel=view.CreateFeedbackAssetPicker("Custom sound",()=>admitted,()=>settings.ClipSoundFilePath,
                ()=>{picks++;return next;},_=>{decodes++;return pending.Task;},()=>Commit(null),_=>{});
            var choose=Find<Button>(panel,"Customsound:Choose");
            var reset=Find<Button>(panel,"Customsound:Reset");
            Assert.Equal(0,picks+decodes);
            Invoke(panel,"Customsound:Choose");await Drain();
            Assert.Equal(1,decodes);Assert.False(choose.IsEnabled);Assert.False(reset.IsEnabled);
            Assert.Throws<ElementNotEnabledException>(()=>Invoke(panel,"Customsound:Reset"));
            admitted=false;pending.SetResult(()=>Commit(next));await Drain();
            Assert.Equal(1,writes);Assert.DoesNotContain("new.wav",File.ReadAllText(profile));
            admitted=true;pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
            Invoke(panel,"Customsound:Choose");await Drain();
            Commit(other);pending.SetResult(()=>Commit(next));await Drain();
            Assert.Equal(other,AppSettings.Parse(File.ReadAllText(profile)).ClipSoundFilePath);
            Assert.Equal(2,writes);
            pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
            Invoke(panel,"Customsound:Choose");await Drain();
            settings.ClipSoundVolume=37;pending.SetResult(()=>Commit(next));await Drain();
            var saved=AppSettings.Parse(File.ReadAllText(profile));
            Assert.Equal(next,saved.ClipSoundFilePath);Assert.Equal(37,saved.ClipSoundVolume);
            Assert.Equal(3,picks);Assert.Equal(3,decodes);
            Invoke(panel,"Customsound:Reset");await Drain();
            Assert.Null(AppSettings.Parse(File.ReadAllText(profile)).ClipSoundFilePath);
        }
        finally{folder.Delete(true);}
    });

    [Fact]
    public Task Minimized_example_uses_explicit_placeholder_decode_without_saving_preview()=>NativeOverlayTests.Sta(async()=>
    {
        var folder=Directory.CreateTempSubdirectory("discord-preview-");
        try
        {
            string path=Path.Combine(folder.FullName,"fixture.png"),profile=Path.Combine(folder.FullName,"settings.json");
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(32,16,96,96,PixelFormats.Bgra32,null,Enumerable.Repeat((byte)255,32*16*4).ToArray(),32*4)));
            using(var stream=File.Create(path))png.Save(stream);
            var settings=new AppSettings{RecordingEnabled=false,DiscordPlaceholderMode="CustomImage",DiscordPlaceholderImagePath=path};
            File.WriteAllText(profile,settings.ToJson());var original=File.ReadAllBytes(profile);
            int decodes=0,writes=0;
            var root=NativeDiscordSettings.Create(settings,(expected,requested)=>Task.FromResult(Recorder.TryUpdateDiscordConfiguration(settings,expected,requested,s=>{writes++;File.WriteAllText(profile,s.ToJson());return true;})),
                null,null,()=>path,p=>{decodes++;return DiscordPlaceholderImage.TryLoad(p);},true);
            var scenario=Find<ComboBox>(root,"DiscordLayoutScenario");
            var canvas=Find<Canvas>(root,"DiscordLayoutCanvas");
            scenario.SelectedIndex=4;
            Assert.Empty(canvas.Children.OfType<Border>());
            Assert.Equal(DiscordCompositionOptions.PlaceholderTitle,AutomationProperties.GetName(Find<Grid>(canvas,"DiscordPreviewPlaceholder")));
            Assert.Equal(0,decodes);
            Invoke(root,"DiscordPreviewImage");await Drain();
            Assert.Equal(1,decodes);Assert.NotNull(Find<Image>(canvas,"DiscordPreviewPlaceholderImage").Source);
            Assert.Equal(original,File.ReadAllBytes(profile));Assert.Equal(0,writes);
            scenario.SelectedIndex=3;Assert.Equal(4,canvas.Children.OfType<Border>().Count());
            var toggle=Find<ToggleButton>(root,"DiscordIncludePopouts");
            ((IToggleProvider)new ToggleButtonAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)).Toggle();
            Assert.Empty(canvas.Children.OfType<Border>());Assert.NotNull(Find<Image>(canvas,"DiscordPreviewPlaceholderImage"));
            Invoke(root,"DiscordRemoveImage");await Drain();
            Assert.Empty(Walk(canvas).OfType<Image>());
            Invoke(root,"ApplyDiscordPolicy");await Drain();
            Assert.Equal(1,writes);
            var saved=AppSettings.Parse(File.ReadAllText(profile));
            Assert.False(saved.DiscordIncludePopouts);Assert.Empty(saved.DiscordPlaceholderImagePath);
            Assert.Equal(1,decodes);
        }
        finally{folder.Delete(true);}
    });
}
