using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Muninn.NativeUi;
using Muninn.Recording;
using Muninn.Shell;
using Muninn.Themes;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Image = System.Windows.Controls.Image;
using ListBox = System.Windows.Controls.ListBox;
using RadioButton = System.Windows.Controls.RadioButton;

namespace Muninn.Tests;

/// <summary>V2.2 Settings &gt; Notifications on the real WPF view, never shown on screen. The live
/// host is replaced by a recording fake: no device, file dialog, sound, window or capture.</summary>
[Collection("Exclusive routing settings file")]
public sealed class NativeNotificationPageTests
{
    private sealed class FakeHost : IFeedbackHost, IFeedbackPreview, IDeviceCatalog
    {
        public bool Live = true;
        public readonly List<string> Calls = new();
        public List<CatalogDevice> Displays = [];
        public List<CatalogDevice> Outputs = [];
        public bool Fail;
        public string? Picked;
        public IFeedbackPreview Preview => this;
        public IDeviceCatalog Devices => this;
        bool IFeedbackPreview.Available => Live;
        bool IDeviceCatalog.Available => Live;
        public bool AssetsAdmitted(FrameworkElement page) => Live;
        public string? PickFile(FrameworkElement page, string title, string filter) { Calls.Add("pick " + title); return Picked; }
        public void ConfiguredSave() => Calls.Add("configured");
        public void CompactBanner() => Calls.Add("compact");
        public void SavedBanner() => Calls.Add("saved");
        public void SavedImage() => Calls.Add("image");
        public void EventBanner(BannerKind kind) => Calls.Add("event " + kind);
        public string RecordingIcons(bool warning) { Calls.Add("icons " + warning); return "Preview on fixture for four seconds."; }
        public string IconStatus { get; set; } = "Fixture status.";
        public Task<bool> AuditionAsync(string? endpointId, int volume, string? customPath)
        {
            Calls.Add($"audition {endpointId ?? "default"} {volume} {customPath ?? "bundled"}");
            return Task.FromResult(true);
        }
        public Task<IReadOnlyList<CatalogDevice>> ListAsync(FeedbackDeviceKind kind, CancellationToken cancellationToken)
        {
            Calls.Add("list " + kind);
            if (Fail) throw new InvalidOperationException("fixture");
            return Task.FromResult<IReadOnlyList<CatalogDevice>>((kind == FeedbackDeviceKind.Display ? Displays : Outputs).ToArray());
        }
    }

    private static CatalogDevice Screen(string id, int width, int height, bool primary) => new(id, $"{id} · {width} × {height}",
        new ClipNotificationOverlay.Display(IntPtr.Zero, id, new Rect(0, 0, width, height), primary));

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var next in Walk(child)) yield return next;
    }

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject =>
        Walk(root).OfType<T>().Single(e => AutomationProperties.GetAutomationId(e) == id);

    private static void Click(DependencyObject root, string id) =>
        Find<Button>(root, id).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static void Press(DependencyObject root, string id) =>
        Find<RadioButton>(root, id).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static string Text(DependencyObject root, string id) => Find<TextBlock>(root, id).Text;

    private static void Enter(DependencyObject root, string id, string value)
    {
        var box = Find<TextBox>(root, id);
        box.Text = value;
        box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
    }

    private static async Task Until(Func<bool> condition, string what)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), "Timed out: " + what);
            await Task.Delay(20);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
    }

    private static NativeSettingsView View(FakeHost? host, NativeSettingsView.Location? location = null)
    {
        NativeSettingsView.FeedbackHostOverride = host;
        try
        {
            var model = new NativeSettingsModel("Dark", false, 1, "Watch", 60, [30, 60], "Separate", ["Separate"]);
            return new NativeSettingsView(model, _ => {}, _ => {}, _ => {}, _ => {}, _ => {}, _ => {}, location: location);
        }
        finally { NativeSettingsView.FeedbackHostOverride = null; }
    }

    private static void Open(NativeSettingsView view) =>
        Find<RadioButton>(view, "SettingsCategory:notifications").IsChecked = true;

    private static void OpenRow(NativeSettingsView view, string id) =>
        Find<ToggleButton>(view, "NotificationSection:" + id).IsChecked = true;

    private static readonly string[] Rows = ["Banner", "Image", "Sound", "Hud", "Events", "Problems", "Jobs"];

    // The one real switch of each kind of notice, in page order.
    private static readonly string[] Switches =
        ["Showanoticeingame", "Showsavedimage", "Playasound", "Windowsnotification", "Showrecordingstatusicons"];

    private static void Theme(FrameworkElement view, string theme)
    {
        foreach (string dictionary in new[] { "Design", "EditorControls", "SettingsControls" })
            view.Resources.MergedDictionaries.Add(new ResourceDictionary
                { Source = new Uri($"/Muninn;component/NativeUi/{dictionary}.xaml", UriKind.Relative) });
        var document = new ThemeDocument(theme, ThemePalette.Get(theme == "Custom" ? ThemeChoice.Slate : ThemeResources.ThemeChoiceFrom(theme)));
        var legacy = new ResourceDictionary();
        new ThemeResources().ApplyPreview(legacy, document, false);
        view.Resources.MergedDictionaries.Add(legacy);
        foreach (var (key, brush) in NativeThemePreferences.BrushesFor(document)) view.Resources[key] = brush;
        ((Control)view).Background = (Brush)view.Resources["Panel"];
    }

    private static void Arrange(FrameworkElement view, double width, double height)
    {
        for (int pass = 0; pass < 4; pass++)
        {
            view.Measure(new Size(width, height));
            view.Arrange(new Rect(0, 0, width, height));
            view.UpdateLayout();
        }
    }

    private static bool Visible(FrameworkElement element)
    {
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0) return false;
        for (DependencyObject? node = element; node != null; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement { Visibility: not Visibility.Visible }) return false;
        return true;
    }

    // Session-only profile: saves are disabled, and every feedback preference is restored.
    private static Task WithSettings(Func<AppSettings, Task> test) => NativeOverlayTests.Sta(async () =>
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(NativeWindow.LiveRecorderAllowed);
        var settings = AppSettings.Current;
        var before = AppSettings.Parse(settings.ToJson());
        try
        {
            Reset(settings, new AppSettings
            {
                ClipNotificationsEnabled = true, ClipSound = true, ClipSoundVolume = 100,
                ClipOverlay = new() { Enabled = true, ImageAppearance = new() }, ClipEvents = new(),
                ShowRecordingMicrophoneIndicator = true,
            });
            await test(settings);
        }
        finally
        {
            AppSettings.SaveDisabled = true;
            Reset(settings, before);
        }
    });

    private static void Reset(AppSettings to, AppSettings from)
    {
        (to.ClipOverlay, to.ClipEvents, to.ClipNotificationsEnabled, to.ClipWindowsNotification, to.ClipSound, to.ClipSoundVolume,
            to.ClipSoundFilePath, to.ClipSoundOutputId, to.ShowGameRecordingIndicator, to.AllowRecordingIconsInCapture,
            to.ShowRecordingMicrophoneIndicator, to.GameRecordingIndicatorAnchor, to.ShowInactiveSaveNotifications,
            to.UseAudioEndpoints, to.EndpointTracks) =
        (from.ClipOverlay, from.ClipEvents, from.ClipNotificationsEnabled, from.ClipWindowsNotification, from.ClipSound,
            from.ClipSoundVolume, from.ClipSoundFilePath, from.ClipSoundOutputId, from.ShowGameRecordingIndicator,
            from.AllowRecordingIconsInCapture, from.ShowRecordingMicrophoneIndicator, from.GameRecordingIndicatorAnchor,
            from.ShowInactiveSaveNotifications, from.UseAudioEndpoints, from.EndpointTracks);
    }

    // The complete inventory of the handoff matrix (N, S, E, P, H, B, I rows).
    private static readonly string[] Inventory =
    [
        "Clipnotifications", "Windowsnotification", "Showanoticeingame", "PreviewConfiguredSaveFeedback",
        "Playasound", "Soundvolume", "NotificationSoundSample", "AuditionDefaultSound", "AuditionCustomSound",
        "Soundoutput", "Soundoutput:Refresh", "Customsound:Choose", "Customsound:Reset", "Customsound:Status",
        "Notifywhenreplayisenabled", "Notifywhengamerecordingstarts", "Notifywhenclipissaved", "Notifywhendesktoprecordingstarts",
        "Notifywhendesktoprecordingstops", "Notifyoncapturefailure", "Notifywhensaveisinactive",
        "SettingsUnavailable:Alertmeifrecordingstops", "JobStorageBannerPreviews",
        "RecordingHudSample", "SampleHudHealthy", "SampleHudWaiting", "SampleHudQuiet", "SampleHudWarning",
        "SampleHudCameraLive", "SampleHudCameraMissing", "Statusiconopacity", "PreviewRecordingIcons",
        "PreviewCaptureHealthWarning", "Showrecordingstatusicons", "Showmicrophonestatus", "Statusiconplacement",
        "Statusiconplacement:TopLeft", "Statusiconplacement:TopCenter", "Statusiconplacement:TopRight", "Statusiconplacement:MiddleLeft",
        "Statusiconplacement:MiddleRight", "Statusiconplacement:BottomLeft", "Statusiconplacement:BottomCenter",
        "Statusiconplacement:BottomRight", "RecordingIconStatus",
        "SavedBannerSample", "LocalBannerAppearance", "LocalImageAppearance", "PlayBannerSample", "PlayImageSample", "BannerSampleMotion", "ImageSampleMotion", "PreviewCompactBanner", "PreviewSavedBanner",
        "Showsavedbannerinrecordings", "Detailedsavedbanner", "Showcliptitle", "Showgame", "Showcapturesource", "Showclipduration",
        "Showresolution", "ShowFPS", "Showsavehotkey", "Bannerplacement", "Bannerplacement:TopLeft", "Bannerplacement:TopCenter",
        "Bannerplacement:TopRight", "Bannerplacement:MiddleLeft", "Bannerplacement:MiddleRight", "Bannerplacement:BottomLeft",
        "Bannerplacement:BottomCenter", "Bannerplacement:BottomRight", "Banneranimation", "Bannersize", "Bannersize:Apply",
        "Banneropacity", "Bannerduration", "Bannerduration:Apply", "Bannerdisplay", "Bannerdisplay:Refresh", "ResetFeedbackAppearance",
        "SavedImageSample", "SavedImageSamplePixels", "PreviewSavedImage", "FeedbackPlacementWarning", "Showsavedimage", "Imagefit",
        "Imageplacement", "Imageplacement:TopLeft", "Imageplacement:TopCenter", "Imageplacement:TopRight", "Imageplacement:MiddleLeft",
        "Imageplacement:Center", "Imageplacement:MiddleRight", "Imageplacement:BottomLeft", "Imageplacement:BottomCenter",
        "Imageplacement:BottomRight", "Imageanimation", "Imagesize", "Imagesize:Apply", "Imageopacity", "Imageduration",
        "Imageduration:Apply", "Imagedisplay", "Imagedisplay:Refresh", "Customimage:Choose", "Customimage:Reset", "Customimage:Status",
    ];

    [Fact]
    public Task Every_inventory_control_keeps_exactly_one_identity_and_a_name() => WithSettings(_ =>
    {
        foreach (var host in new[] { new FakeHost(), new FakeHost { Live = false } })
        {
            var view = View(host);
            Open(view);
            var ids = Walk(view).OfType<FrameworkElement>().Select(AutomationProperties.GetAutomationId)
                .Where(id => id.Length > 0).ToArray();
            Assert.Empty(ids.GroupBy(id => id).Where(g => g.Count() > 1).Select(g => g.Key));
            Assert.Empty(Inventory.Except(ids));
            foreach (var control in Walk(view).OfType<Control>().Where(c => c is ButtonBase or Selector or Slider or TextBox)
                .Where(c => Inventory.Contains(AutomationProperties.GetAutomationId(c))))
                Assert.True(AutomationProperties.GetName(control).Length > 0, AutomationProperties.GetAutomationId(control));
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Restored_notifications_and_all_settings_build_controls_and_list_each_device_kind_once() => WithSettings(_ =>
    {
        foreach (var category in new[] { "notifications", "all" })
        {
            var host = new FakeHost();
            var view = View(host, new(category, "", 0));
            Assert.Equal(category, view.RememberLocation().Category);
            Assert.NotNull(Find<ToggleButton>(view, "Clipnotifications"));
            Assert.Single(host.Calls, c => c == "list Display");
            Assert.Single(host.Calls, c => c == "list AudioOutput");
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Notifications_build_once_on_first_use_and_search_does_not_query_devices() => WithSettings(_ =>
    {
        var host = new FakeHost();
        var view = View(host);
        const string id = "BannerDisplayDrawer";
        bool HasDrawer() => Walk(view).OfType<FrameworkElement>().Any(e => AutomationProperties.GetAutomationId(e) == id);
        Assert.False(HasDrawer());
        view.SelectFromShell("quality");
        Assert.False(HasDrawer());
        var search = Find<TextBox>(view, "SettingsSearch");
        search.Text = "Banner display";
        var drawer = Find<ToggleButton>(view, id);
        Assert.True(drawer.IsChecked);
        Assert.Empty(host.Calls);
        search.Clear();
        Assert.False(drawer.IsChecked);
        Open(view);
        Assert.Same(drawer, Find<ToggleButton>(view, id));
        Assert.Contains("list Display", host.Calls);
        view.SelectFromShell("recording");
        Open(view);
        Assert.Same(drawer, Find<ToggleButton>(view, id));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Search_finds_every_label_and_opens_a_closed_drawer_or_section() => WithSettings(_ =>
    {
        var view = View(new FakeHost());
        Theme(view, "Dark");
        var search = Find<TextBox>(view, "SettingsSearch");
        Open(view);
        foreach (var (query, id) in new[]
        {
            ("Clip notifications", "Clipnotifications"), ("Windows notification", "Windowsnotification"),
            ("Show a notice in game", "Showanoticeingame"), ("Preview configured save feedback", "PreviewConfiguredSaveFeedback"),
            ("Play a sound", "Playasound"), ("Volume", "Soundvolume"), ("Custom sound", "Customsound:Choose"),
            ("Sound output", "Soundoutput"), ("Play Muninn default", "AuditionDefaultSound"), ("Play custom sound", "AuditionCustomSound"),
            ("Notify when replay is enabled", "Notifywhenreplayisenabled"), ("Notify when game recording starts", "Notifywhengamerecordingstarts"),
            ("Notify when clip is saved", "Notifywhenclipissaved"), ("Notify when saving fails", "Notifyoncapturefailure"),
            ("Notify when save is inactive", "Notifywhensaveisinactive"), ("Alert me if recording stops", "SettingsUnavailable:Alertmeifrecordingstops"),
            ("Show recording status icons", "Showrecordingstatusicons"), ("Show microphone status", "Showmicrophonestatus"),
            ("Status icon placement", "Statusiconplacement"), ("Current icon status", "RecordingIconStatus"),
            ("Mic not heard", "SampleHudQuiet"), ("Preview recording icons", "PreviewRecordingIcons"),
            ("Show saved banner in recordings", "Showsavedbannerinrecordings"), ("Detailed saved banner", "Detailedsavedbanner"),
            ("Show clip title", "Showcliptitle"), ("Show save hotkey", "Showsavehotkey"), ("Banner placement", "Bannerplacement"),
            ("Banner animation", "Banneranimation"), ("Banner size", "Bannersize"), ("Banner opacity", "Banneropacity"),
            ("Banner duration", "Bannerduration"), ("Banner display", "Bannerdisplay"), ("Reset appearance", "ResetFeedbackAppearance"),
            ("Show saved image", "Showsavedimage"), ("Image fit", "Imagefit"), ("Image placement", "Imageplacement"),
            ("Image animation", "Imageanimation"), ("Image size", "Imagesize"), ("Image opacity", "Imageopacity"),
            ("Image duration", "Imageduration"), ("Image display", "Imagedisplay"), ("Custom image", "Customimage:Choose"),
            ("Preview saved image", "PreviewSavedImage"), ("Saved banner sample", "SavedBannerSample"),
            ("Preview compact banner", "PreviewCompactBanner"), ("Preview capture health warning", "PreviewCaptureHealthWarning"),
        })
        {
            search.Text = query;
            Arrange(view, 1212, 900);
            Assert.True(Visible(Find<FrameworkElement>(view, id)), $"{query} → {id}");
        }
        search.Text = "Banner duration";
        Arrange(view, 1212, 900);
        Assert.False(Visible(Find<FrameworkElement>(view, "Imageduration")));
        Assert.False(Visible(Find<FrameworkElement>(view, "Bannerdisplay")));
        search.Text = "";
        Open(view);
        Arrange(view, 1212, 900);
        // Rows opened only by search close again.
        Assert.All(Rows, id => Assert.False(Find<ToggleButton>(view, "NotificationSection:" + id).IsChecked, id));
        OpenRow(view, "Banner");
        Arrange(view, 1212, 900);
        // So does a drawer.
        Assert.False(Visible(Find<FrameworkElement>(view, "Bannerdisplay")));
        Find<ToggleButton>(view, "BannerDisplayDrawer").IsChecked = true;
        Arrange(view, 1212, 900);
        Assert.True(Visible(Find<FrameworkElement>(view, "Bannerdisplay")));
        Find<ToggleButton>(view, "NotificationSection:Banner").IsChecked = false;
        Arrange(view, 1212, 900);
        Assert.False(Visible(Find<FrameworkElement>(view, "Bannersize")));
        Assert.True(Visible(Find<FrameworkElement>(view, "Showanoticeingame")));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Every_preference_commits_through_one_path_and_rolls_back_when_refused() => WithSettings(settings =>
    {
        var view = View(new FakeHost { Live = false });
        Open(view);
        var changes = new (string Name, Action Change, Func<object?> Read)[]
        {
            ("master", () => Find<ToggleButton>(view, "Clipnotifications").IsChecked ^= true, () => settings.ClipNotificationsEnabled),
            ("windows", () => Find<ToggleButton>(view, "Windowsnotification").IsChecked ^= true, () => settings.ClipWindowsNotification),
            ("banner", () => Find<ToggleButton>(view, "Showanoticeingame").IsChecked ^= true, () => settings.ClipOverlay.Enabled),
            ("image", () => Find<ToggleButton>(view, "Showsavedimage").IsChecked ^= true, () => settings.ClipOverlay.WantsImage),
            ("sound", () => Find<ToggleButton>(view, "Playasound").IsChecked ^= true, () => settings.ClipSound),
            ("volume", () => Find<Slider>(view, "Soundvolume").Value = settings.ClipSoundVolume - 7, () => settings.ClipSoundVolume),
            ("hud", () => Find<ToggleButton>(view, "Showrecordingstatusicons").IsChecked ^= true,
                () => (settings.ShowGameRecordingIndicator, settings.AllowRecordingIconsInCapture)),
            ("microphone", () => Find<ToggleButton>(view, "Showmicrophonestatus").IsChecked ^= true, () => settings.ShowRecordingMicrophoneIndicator),
            ("hud grid", () => Press(view, "Statusiconplacement:TopLeft"), () => settings.GameRecordingIndicatorAnchor),
            ("hud list", () => Find<ComboBox>(view, "Statusiconplacement").SelectedItem = "MiddleRight", () => settings.GameRecordingIndicatorAnchor),
            ("replay", () => Find<ToggleButton>(view, "Notifywhenreplayisenabled").IsChecked ^= true, () => settings.ClipEvents.ReplayEnabled),
            ("game", () => Find<ToggleButton>(view, "Notifywhengamerecordingstarts").IsChecked ^= true, () => settings.ClipEvents.GameStarted),
            ("saved", () => Find<ToggleButton>(view, "Notifywhenclipissaved").IsChecked ^= true, () => settings.ClipEvents.Saved),
            ("desktop start", () => Find<ToggleButton>(view, "Notifywhendesktoprecordingstarts").IsChecked ^= true, () => settings.ClipEvents.DesktopStarted),
            ("desktop stop", () => Find<ToggleButton>(view, "Notifywhendesktoprecordingstops").IsChecked ^= true, () => settings.ClipEvents.DesktopStopped),
            ("failed", () => Find<ToggleButton>(view, "Notifyoncapturefailure").IsChecked ^= true, () => settings.ClipEvents.Failed),
            ("inactive", () => Find<ToggleButton>(view, "Notifywhensaveisinactive").IsChecked ^= true, () => settings.ShowInactiveSaveNotifications),
            ("recorded", () => Find<ToggleButton>(view, "Showsavedbannerinrecordings").IsChecked ^= true, () => settings.ClipOverlay.HideSavedBannerFromCapture),
            ("style", () => Find<ListBox>(view, "Detailedsavedbanner").SelectedItem = settings.ClipOverlay.Style == OverlayStyle.Detailed ? "Compact" : "Detailed",
                () => settings.ClipOverlay.Style),
            ("title", () => Find<ToggleButton>(view, "Showcliptitle").IsChecked ^= true, () => settings.ClipOverlay.ShowTitle),
            ("game name", () => Find<ToggleButton>(view, "Showgame").IsChecked ^= true, () => settings.ClipOverlay.ShowGame),
            ("source", () => Find<ToggleButton>(view, "Showcapturesource").IsChecked ^= true, () => settings.ClipOverlay.ShowSource),
            ("duration shown", () => Find<ToggleButton>(view, "Showclipduration").IsChecked ^= true, () => settings.ClipOverlay.ShowDuration),
            ("resolution", () => Find<ToggleButton>(view, "Showresolution").IsChecked ^= true, () => settings.ClipOverlay.ShowResolution),
            ("fps", () => Find<ToggleButton>(view, "ShowFPS").IsChecked ^= true, () => settings.ClipOverlay.ShowFps),
            ("hotkey", () => Find<ToggleButton>(view, "Showsavehotkey").IsChecked ^= true, () => settings.ClipOverlay.ShowHotkey),
            ("banner grid", () => Press(view, "Bannerplacement:TopCenter"), () => settings.ClipOverlay.Anchor),
            ("banner motion", () => Find<ComboBox>(view, "Banneranimation").SelectedItem =
                settings.ClipOverlay.Animation == OverlayAnimation.Lift ? "Grow" : "Lift", () => settings.ClipOverlay.Animation),
            ("banner opacity", () => Find<ListBox>(view, "Banneropacity").SelectedItem =
                (settings.ClipOverlay.Opacity == .3 ? .7 : .3).ToString("P0"), () => settings.ClipOverlay.Opacity),
            ("banner size slider", () => Find<Slider>(view, "Bannersize").Value = settings.ClipOverlay.Size + 12, () => settings.ClipOverlay.Size),
            ("banner size field", () => Enter(view, "Bannersize:Apply", (settings.ClipOverlay.Size + 5).ToString(CultureInfo.CurrentCulture)),
                () => settings.ClipOverlay.Size),
            ("banner time slider", () => Find<Slider>(view, "Bannerduration").Value = settings.ClipOverlay.Seconds + 2, () => settings.ClipOverlay.Seconds),
            ("banner time field", () => Enter(view, "Bannerduration:Apply", (settings.ClipOverlay.Seconds + 1).ToString(CultureInfo.CurrentCulture)),
                () => settings.ClipOverlay.Seconds),
            ("fit", () => Find<ListBox>(view, "Imagefit").SelectedItem = settings.ClipOverlay.ImageFit == OverlayImageFit.Cover ? "Contain" : "Cover",
                () => settings.ClipOverlay.ImageFit),
            ("image grid", () => Press(view, "Imageplacement:Center"), () => settings.ClipOverlay.Image().Anchor),
            ("image motion", () => Find<ComboBox>(view, "Imageanimation").SelectedItem =
                settings.ClipOverlay.Image().Animation == OverlayAnimation.Lift ? "Grow" : "Lift", () => settings.ClipOverlay.Image().Animation),
            ("image opacity", () => Find<ListBox>(view, "Imageopacity").SelectedItem =
                (settings.ClipOverlay.Image().Opacity == .5 ? .9 : .5).ToString("P0"), () => settings.ClipOverlay.Image().Opacity),
            ("image size", () => Enter(view, "Imagesize:Apply", (settings.ClipOverlay.Image().Size + 5).ToString(CultureInfo.CurrentCulture)),
                () => settings.ClipOverlay.Image().Size),
            ("image time", () => Find<Slider>(view, "Imageduration").Value = settings.ClipOverlay.Image().Seconds + 2,
                () => settings.ClipOverlay.Image().Seconds),
            ("reset", () => Click(view, "ResetFeedbackAppearance"), () => settings.ClipOverlay),
        };
        // Reset is only a change once appearance differs from the default.
        foreach (var (name, change, read) in changes)
        {
            var before = read();
            change();
            Assert.False(Equals(before, read()), name + " did not commit");
        }
        // The protected host refuses writes while disk saves are enabled: value and control stay.
        foreach (var (name, change, read) in changes)
        {
            if (name == "reset")
            {
                AppSettings.SaveDisabled = true;
                Press(view, "Bannerplacement:TopRight");
            }
            var before = read();
            AppSettings.SaveDisabled = false;
            try { change(); }
            finally { AppSettings.SaveDisabled = true; }
            Assert.True(Equals(before, read()), name + " was written while refused");
            Assert.Contains("was not changed", Text(view, "SettingsStatus"));
        }
        // Every control shows the value in effect after the refusals.
        Assert.Equal(settings.ClipSoundVolume, Find<Slider>(view, "Soundvolume").Value);
        Assert.Equal(settings.ClipNotificationsEnabled, Find<ToggleButton>(view, "Clipnotifications").IsChecked);
        Assert.Equal(settings.ClipOverlay.Image().Anchor.ToString(), Find<ComboBox>(view, "Imageplacement").SelectedItem);
        Assert.Equal(settings.ClipOverlay.Size, Find<Slider>(view, "Bannersize").Value);
        Assert.Equal(settings.ClipOverlay.ShowTitle, Find<ToggleButton>(view, "Showcliptitle").IsChecked);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Invalid_size_and_duration_keep_the_previous_value_with_the_rejection_message() => WithSettings(settings =>
    {
        var view = View(new FakeHost());
        Open(view);
        foreach (var (id, invalid, shown) in new[]
        {
            ("Bannersize:Apply", "241", "72"), ("Bannersize:Apply", "abc", "72"), ("Bannerduration:Apply", "0.1", 1.5.ToString()),
            ("Imagesize:Apply", "23", "72"), ("Imageduration:Apply", "61", 2.59.ToString()),
        })
        {
            var before = settings.ClipOverlay;
            Enter(view, id, invalid);
            Assert.Equal(before, settings.ClipOverlay);
            Assert.Equal(shown, Find<TextBox>(view, id).Text);
            Assert.Contains("was not changed", Text(view, "SettingsStatus"));
        }
        Enter(view, "Bannersize:Apply", "240");
        Assert.Equal(240, settings.ClipOverlay.Size);
        Assert.Equal(240, Find<Slider>(view, "Bannersize").Value);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Reset_appearance_can_be_undone_and_keeps_channels_and_assets() => WithSettings(settings =>
    {
        settings.ClipOverlay = settings.ClipOverlay with { Size = 150, ImageOnly = true, ImagePath = @"C:\fixture\kept.gif" };
        var view = View(new FakeHost { Live = false });
        Open(view);
        var undo = Find<Button>(view, "UndoResetFeedbackAppearance");
        Assert.Equal(Visibility.Collapsed, undo.Visibility);
        Click(view, "ResetFeedbackAppearance");
        Assert.Equal(72, settings.ClipOverlay.Size);
        Assert.Equal(@"C:\fixture\kept.gif", settings.ClipOverlay.ImagePath);
        Assert.True(settings.ClipOverlay.Enabled && settings.ClipOverlay.WantsImage);
        Assert.Equal(Visibility.Visible, undo.Visibility);
        Click(view, "UndoResetFeedbackAppearance");
        Assert.Equal(150, settings.ClipOverlay.Size);
        Assert.Equal(Visibility.Collapsed, undo.Visibility);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Devices_list_on_opening_commit_once_and_keep_a_disconnected_choice_with_a_warning() => WithSettings(async settings =>
    {
        settings.ClipSoundOutputId = "fixture-headset";
        settings.ClipOverlay = settings.ClipOverlay with { Display = "DISPLAY2" };
        var host = new FakeHost
        {
            Displays = [Screen("DISPLAY1", 3440, 1440, true)],
            Outputs = [new("fixture-speakers", "Speakers (fixture)")],
        };
        var view = View(host);
        Assert.DoesNotContain(host.Calls, call => call.StartsWith("list", StringComparison.Ordinal));
        Open(view);
        await Until(() => Text(view, "Soundoutput:Status").Contains("found"), "listing");
        Assert.Equal(1, host.Calls.Count(c => c == "list Display"));
        Assert.Equal(1, host.Calls.Count(c => c == "list AudioOutput"));
        var output = Find<ComboBox>(view, "Soundoutput");
        var banner = Find<ComboBox>(view, "Bannerdisplay");
        Assert.Equal("Saved selection (unavailable)", output.SelectedItem);
        Assert.Equal("Saved selection (unavailable)", banner.SelectedItem);
        Assert.Equal("fixture-headset", settings.ClipSoundOutputId);
        Assert.Equal("DISPLAY2", settings.ClipOverlay.Display);
        Assert.Contains("isn’t connected", Text(view, "Soundoutput:Unavailable"));
        Assert.Contains("main display is used", Text(view, "Bannerdisplay:Unavailable"));
        // A change of another preference re-renders the picker without writing the stand-in.
        Find<ToggleButton>(view, "Windowsnotification").IsChecked ^= true;
        Assert.Equal("fixture-headset", settings.ClipSoundOutputId);
        // The stage falls back to the main display's true aspect.
        var stage = Find<NativeFeedbackStage>(view, "NotificationStage");
        Assert.Equal(3440d / 1440, stage.Aspect, 4);
        Assert.Contains("3440 × 1440", stage.Label);

        output.SelectedItem = "Speakers (fixture)";
        Assert.Equal("fixture-speakers", settings.ClipSoundOutputId);
        Assert.Contains("Speakers (fixture)", Text(view, "NotificationSection:Sound:Summary"));

        // A failed refresh keeps the choice; the next one recovers the returned display.
        host.Fail = true;
        Click(view, "Bannerdisplay:Refresh");
        await Until(() => Text(view, "Bannerdisplay:Status").Contains("Could not list"), "failure");
        Assert.Equal("DISPLAY2", settings.ClipOverlay.Display);
        host.Fail = false;
        host.Displays.Add(Screen("DISPLAY2", 1920, 1200, false));
        Click(view, "Bannerdisplay:Refresh");
        await Until(() => Text(view, "Bannerdisplay:Status").Contains("2 displays found"), "recovery");
        Assert.Equal("DISPLAY2 · 1920 × 1200", banner.SelectedItem);
        Assert.Equal(1.6, stage.Aspect, 4);
        Assert.Equal("DISPLAY2", settings.ClipOverlay.Display);
        banner.SelectedItem = "Default (main display)";
        Assert.Null(settings.ClipOverlay.Display);
    });

    [Fact]
    public Task Protected_preview_lists_nothing_plays_nothing_and_opens_no_chosen_file() => WithSettings(async settings =>
    {
        settings.ClipSoundOutputId = "fixture-headset";
        settings.ClipOverlay = settings.ClipOverlay with { ImageOnly = true, ImagePath = @"C:\fixture\private.gif" };
        var host = new FakeHost { Live = false, Picked = @"C:\fixture\other.gif" };
        var view = View(host);
        Open(view);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        foreach (string id in new[] { "AuditionDefaultSound", "AuditionCustomSound", "PreviewConfiguredSaveFeedback",
            "PreviewCompactBanner", "PreviewSavedBanner", "PreviewSavedImage", "PreviewRecordingIcons", "PreviewCaptureHealthWarning",
            "PreviewOnDisplay", "Customsound:Choose", "Customimage:Choose", "Customimage:Reset", "Soundoutput:Refresh",
            "Bannerdisplay:Refresh", "Imagedisplay:Refresh" })
        {
            var button = Find<Button>(view, id);
            Assert.False(button.IsEnabled, id);
            Assert.NotNull(button.ToolTip);
            Click(view, id);
        }
        Assert.Empty(host.Calls);
        Assert.Equal("Not opened in preview", Walk(view).OfType<TextBlock>().Select(t => t.Text).Single(t => t == "Not opened in preview"));
        Assert.Contains("custom asset not opened here", Text(view, "SavedImageSample:Caption"));
        Assert.False(Find<ComboBox>(view, "Soundoutput").IsEnabled);
        Assert.Contains("live recorder", Text(view, "SettingsUnavailable:Soundoutputandcustomsound"));
        Assert.Equal("Saved selection (not checked yet)", Find<ComboBox>(view, "Soundoutput").SelectedItem);
    });

    [Fact]
    public Task Live_previews_and_auditions_reach_only_the_host_and_unsupported_examples_stay_local() => WithSettings(async settings =>
    {
        var host = new FakeHost();
        var view = View(host);
        Open(view);
        foreach (string id in new[] { "PreviewConfiguredSaveFeedback", "PreviewCompactBanner", "PreviewSavedBanner",
            "PreviewSavedImage", "PreviewRecordingIcons", "PreviewCaptureHealthWarning", "AuditionDefaultSound" })
            Click(view, id);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        foreach (string call in new[] { "configured", "compact", "saved", "image", "icons False", "icons True", "audition default 100 bundled" })
            Assert.Contains(call, host.Calls);
        Assert.Contains("Last preview: Preview on fixture", Text(view, "RecordingIconStatus"));
        Assert.Contains("Current icon status: Fixture status.", Text(view, "RecordingIconStatus"));
        host.IconStatus = "30/60 fps; recent missed slots.";
        Find<Slider>(view, "Soundvolume").Value = 99;
        Assert.Contains("Current icon status: 30/60 fps", Text(view, "RecordingIconStatus"));
        Assert.Contains("Last preview: Preview on fixture", Text(view, "RecordingIconStatus"));
        Assert.False(Find<Button>(view, "AuditionCustomSound").IsEnabled);
        Find<Slider>(view, "Soundvolume").Value = 0;
        Assert.False(Find<Button>(view, "AuditionDefaultSound").IsEnabled);
        Assert.Contains("Volume 0%", Text(view, "NotificationSoundSample:Caption"));

        var preview = Find<Button>(view, "PreviewOnDisplay");
        Assert.True(preview.IsEnabled);
        Find<RadioButton>(view, "NotificationEvent:GameStarted").IsChecked = true;
        Assert.True(preview.IsEnabled);
        int calls = host.Calls.Count;
        Click(view, "PreviewOnDisplay");
        Assert.Equal("event GameStarted", host.Calls[^1]);
        Assert.Equal(calls+1,host.Calls.Count);
        var examples=Find<StackPanel>(view,"JobStorageBannerPreviews");
        Assert.Equal(4, examples.Children.Count);
        Assert.Equal(6, Walk(examples).OfType<StackPanel>().Count(p => AutomationProperties.GetAutomationId(p).StartsWith("NoticeExample:")));
        Assert.All(examples.Children.Cast<DockPanel>(), row => Assert.Single(Walk(row).OfType<ToggleButton>()));
        Assert.All(Walk(examples).OfType<Button>(),b=>Assert.False(b.IsEnabled));
        Assert.Equal(calls+1,host.Calls.Count);
        Find<RadioButton>(view, "NotificationEvent:ReplayEnabled").IsChecked = true;
        Click(view, "PreviewOnDisplay");
        Assert.Equal("compact", host.Calls[^1]);
        Find<RadioButton>(view, "NotificationLayer:Image").IsChecked = true;
        Click(view, "PreviewOnDisplay");
        Assert.Equal("image", host.Calls[^1]);
    });

    [Fact]
    public Task Stage_and_actual_size_follow_the_layer_event_and_channel_state() => WithSettings(settings =>
    {
        settings.ClipOverlay = settings.ClipOverlay with { ImageOnly = true, Anchor = OverlayAnchor.BottomRight,
            ImageAppearance = new() { Anchor = OverlayAnchor.TopRight } };
        var view = View(new FakeHost { Live = false });
        Open(view);
        Theme(view, "Dark");
        Arrange(view, 1212, 900);
        var stage = Find<NativeFeedbackStage>(view, "NotificationStage");
        var actual = Find<NativeBannerSample>(view, "SavedBannerSample");
        Assert.Equal(16d / 9, stage.Aspect, 4);
        Assert.Equal(new[] { FeedbackLayer.Banner, FeedbackLayer.Image }, stage.Layers.Select(l => l.Item.Layer));
        Assert.True(stage.Layers[0].Item.Active);
        Assert.False(stage.Layers[1].Item.Active);
        Assert.Equal("", stage.Status);
        // True proportions: the banner shrinks by stage width over display width.
        Assert.InRange(stage.Layers[0].Scale, .2, .36);
        Assert.Equal(BannerKind.Saved, actual.Banner!.Kind);
        foreach (var value in Enum.GetValues<BannerKind>().Where(v=>v<=BannerKind.Recovered))
        {
            Find<RadioButton>(view, "NotificationEvent:" + value).IsChecked = true;
            Assert.Equal(value, actual.Banner!.Kind);
        }
        Assert.NotNull(Find<StackPanel>(view,"JobStorageBannerPreviews"));
        Find<ToggleButton>(view, "Notifywhengamerecordingstarts").IsChecked = false;
        Find<RadioButton>(view, "NotificationEvent:GameStarted").IsChecked = true;
        Assert.Contains("notice is off", stage.Status);
        Click(view, "NotificationEventPreview:Failed");
        Assert.Equal(BannerKind.Failed, actual.Banner!.Kind);
        Find<ToggleButton>(view, "Clipnotifications").IsChecked = false;
        Assert.Contains("On-screen notices are off", stage.Status);
        Find<RadioButton>(view, "NotificationEvent:Interrupted").IsChecked = true;
        Assert.Equal("", stage.Status); // Critical alerts use the enabled channels regardless of the master.
        Find<ToggleButton>(view, "Clipnotifications").IsChecked = true;

        Find<RadioButton>(view, "NotificationEvent:Saved").IsChecked = true;
        Press(view, "NotificationStage:TopRight");
        Assert.Equal(OverlayAnchor.TopRight, settings.ClipOverlay.Anchor);
        Assert.Contains("may cover", Text(view, "FeedbackPlacementWarning"));
        Assert.Equal(Visibility.Visible, Find<TextBlock>(view, "NotificationStage:Overlap").Visibility);

        Find<RadioButton>(view, "NotificationLayer:Image").IsChecked = true;
        Assert.True(Find<RadioButton>(view, "NotificationStage:Center").IsEnabled);
        Press(view, "NotificationStage:Center");
        Assert.Equal(OverlayAnchor.Center, settings.ClipOverlay.Image().Anchor);
        Assert.Null(actual.Banner);
        Assert.IsType<Image>(actual.Content);
        Assert.Contains("Preview only", Text(view, "ImageSampleMotion"));
        Click(view, "PlayImageSample");
        Assert.Contains(SystemParameters.ClientAreaAnimation ? "this sample only" : "appears immediately", Text(view, "ImageSampleMotion"));
        Assert.IsType<Image>(Find<NativeBannerSample>(view, "LocalImageAppearance").Content);

        Find<RadioButton>(view, "NotificationLayer:Hud").IsChecked = true;
        Assert.IsType<RecordingHudView>(actual.Content);
        Assert.False(Find<RadioButton>(view, "NotificationStage:Center").IsEnabled);
        Assert.Contains("Status icons are off", stage.Status);
        Press(view, "NotificationStage:TopLeft");
        Assert.Equal(OverlayAnchor.TopLeft, settings.GameRecordingIndicatorAnchor);
        Find<RadioButton>(view, "SampleHudWarning").IsChecked = true;
        Assert.True(((RecordingHudView)actual.Content!).WarningShown);
        Click(view, "PlayBannerSample");
        Assert.IsType<RecordingHudView>(actual.Content);
        Assert.NotNull(Find<NativeBannerSample>(view, "LocalBannerAppearance").Banner);
        Assert.Contains(SystemParameters.ClientAreaAnimation ? "this sample only" : "appears immediately", Text(view, "BannerSampleMotion"));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Chosen_files_are_decoded_before_saving_and_rejected_files_keep_the_previous_choice() => WithSettings(async settings =>
    {
        var folder = Directory.CreateTempSubdirectory("fb-page-");
        try
        {
            string png = Path.Combine(folder.FullName, "first.png"), broken = Path.Combine(folder.FullName, "broken.gif"),
                huge = Path.Combine(folder.FullName, "huge.png"), gif = Path.Combine(folder.FullName, "spin.gif"),
                noise = Path.Combine(folder.FullName, "noise.wav");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(40, 20, 96, 96, PixelFormats.Bgra32, null,
                Enumerable.Repeat((byte)200, 40 * 20 * 4).ToArray(), 160)));
            using (var file = File.Create(png)) encoder.Save(file);
            File.WriteAllText(broken, "not a gif");
            File.WriteAllText(noise, "not audio");
            using (var file = File.Create(huge)) file.SetLength(ClipOverlayImage.MaxBytes + 1);
            // Two one-pixel frames of 100 and 250 ms.
            File.WriteAllBytes(gif, Convert.FromHexString("47494638396101000100800000FF00000000FF" +
                "21F904000A0000002C0000000001000100000202440100" + "21F90400190000002C00000000010001000002024C01003B"));
            var host = new FakeHost { Picked = png };
            var view = View(host);
            Open(view);
            var facts = () => Text(view, "SavedImageAsset:Facts");
            if (ClipOverlayImage.HasDefault)
            {
                await Until(() => facts().Contains("85 frames"), "bundled animation");
                Assert.Contains("2.59 s per loop", facts());
                Assert.Equal("Decoded here", Text(view, "SavedImageFormat:GIF"));
            }
            Assert.Equal("In source · not verified here", Text(view, "SavedImageFormat:PNG"));
            Assert.Equal("Acceptance pending", Text(view, "SavedImageFormat:WebM"));

            Click(view, "Customimage:Choose");
            await Until(() => settings.ClipOverlay.ImagePath == png, "png commit");
            await Until(() => facts().Contains("still image"), "png facts");
            Assert.Equal("PNG · decoded at 40 × 20 · still image", facts());
            Assert.Equal("first.png", Text(view, "SavedImageAsset:Name"));
            Assert.Equal("Decoded here", Text(view, "SavedImageFormat:PNG"));
            Assert.Equal(40, ((BitmapSource)Find<Image>(view, "SavedImageSamplePixels").Source).PixelWidth);
            Assert.Equal(2.59, settings.ClipOverlay.Image().Seconds);

            foreach (var (path, reason) in new[] { (broken, "could not be decoded"), (huge, "over the 16 MiB limit") })
            {
                host.Picked = path;
                Click(view, "Customimage:Choose");
                await Until(() => Text(view, "Customimage:Status").Contains(Path.GetFileName(path) + " wasn’t used"), "rejection " + path);
                Assert.Contains(reason, Text(view, "Customimage:Status"));
                Assert.Contains("Previous choice kept", Text(view, "Customimage:Status"));
                Assert.Equal(png, settings.ClipOverlay.ImagePath);
            }
            host.Picked = gif;
            Click(view, "Customimage:Choose");
            await Until(() => facts().Contains("2 frames"), "gif facts");
            Assert.Equal(.6, settings.ClipOverlay.Image().Seconds); // 0.35 s of frames, clamped to the minimum.
            Click(view, "Customimage:Reset");
            Assert.Null(settings.ClipOverlay.ImagePath);
            Assert.Equal(2.59, settings.ClipOverlay.Image().Seconds);

            string previousSound=Path.Combine(folder.FullName,"previous.wav");
            settings.ClipSoundFilePath = previousSound;
            host.Picked = noise;
            Click(view, "Customsound:Choose");
            await Until(() => Text(view, "Customsound:Status").Contains("wasn’t used"), "sound rejection");
            Assert.Equal(previousSound, settings.ClipSoundFilePath);
            Assert.DoesNotContain(host.Calls, call => call.StartsWith("audition", StringComparison.Ordinal));
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task Beta_custom_sound_picker_decodes_actual_PCM_and_draws_vector_at_selected_volume()=>WithSettings(async settings=>
    {
        using var fixture=new SoundFixture();
        var host=new FakeHost{Picked=fixture.Path};
        var view=View(host);Theme(view,"Dark");Open(view);
        Assert.Contains("Muninn default",Text(view,"Customsound:Status"));
        Assert.DoesNotContain(Walk(view).OfType<Button>(), b => AutomationProperties.GetAutomationId(b) == "TestClipSound");
        Assert.Single(Walk(Find<NativeBannerSample>(view,"LocalBannerAppearance")).OfType<Button>(), b => AutomationProperties.GetAutomationId(b) == "PlayBannerSample");
        Assert.Single(Walk(Find<NativeBannerSample>(view,"LocalImageAppearance")).OfType<Button>(), b => AutomationProperties.GetAutomationId(b) == "PlayImageSample");
        Click(view,"Customsound:Choose");
        await Until(()=>settings.ClipSoundFilePath==fixture.Path,"sound persisted selection");
        await Until(()=>Text(view,"NotificationSoundSample:Caption").Contains("Selected sound PCM"),"real custom waveform");
        var path=Find<System.Windows.Shapes.Path>(view,"NotificationSoundWaveform");
        var bounds=path.Data.Bounds;
        Assert.InRange(bounds.Height,17.9,18.1);
        Assert.True(bounds.Right<330); // second half is exactly silent
        Find<Slider>(view,"Soundvolume").Value=50;
        await Until(()=>Text(view,"NotificationSoundSample:Caption").Contains("Volume 50%"),"volume applied");
        var half=Find<System.Windows.Shapes.Path>(view,"NotificationSoundWaveform").Data.Bounds;
        Assert.InRange(half.Height,8.9,9.1);
        var sample=Find<NativeFeedbackSample>(view,"NotificationSoundSample");
        Arrange(view,1100,3600);
        string? evidence=Environment.GetEnvironmentVariable("MUNINN_FEEDBACK_EVIDENCE");
        if(evidence!=null)Render(sample,Path.Combine(evidence,"beta-custom-sound-waveform.png"),sample.ActualWidth,sample.ActualHeight);
        Click(view,"Customsound:Reset");
        Assert.Null(settings.ClipSoundFilePath);
        Assert.Contains("Muninn default PCM",Text(view,"NotificationSoundSample:Caption"));
        Assert.DoesNotContain(host.Calls,c=>c.StartsWith("audition",StringComparison.Ordinal));
    });

    private sealed class SoundFixture:IDisposable
    {
        private readonly DirectoryInfo folder=Directory.CreateTempSubdirectory("beta-wave-");
        internal string Path=>System.IO.Path.Combine(folder.FullName,"actual.wav");
        internal SoundFixture()
        {
            byte[] pcm=new byte[48000*2];
            for(int i=0;i<24000;i++)
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i*2,2),(short)(i%2==0?16384:-16384));
            File.WriteAllBytes(Path,ClipSoundCustom.CanonicalWav(pcm));
        }
        public void Dispose()=>folder.Delete(true);
    }

    [Fact]
    public Task Routing_warning_appears_only_when_a_recorded_track_uses_the_chosen_output() => WithSettings(settings =>
    {
        settings.ClipSoundOutputId = "fixture-out";
        settings.UseAudioEndpoints = false;
        settings.EndpointTracks = [new(EndpointFlow.Playback, "fixture-out", "Game")];
        var view = View(new FakeHost { Live = false });
        Open(view);
        var warning = Find<TextBlock>(view, "SoundRoutingWarning");
        var frame = (FrameworkElement)((FrameworkElement)warning.Parent).Parent;
        Assert.Equal(Visibility.Collapsed, frame.Visibility);
        settings.UseAudioEndpoints = true;
        Find<ToggleButton>(view, "Windowsnotification").IsChecked ^= true;
        Assert.Equal(Visibility.Visible, frame.Visibility);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Page_fits_reference_window_sizes_in_every_theme() => WithSettings(async settings =>
    {
        settings.ClipOverlay = settings.ClipOverlay with { ImageOnly = true };
        settings.ShowGameRecordingIndicator = settings.AllowRecordingIconsInCapture = true;
        string? evidence = Environment.GetEnvironmentVariable("MUNINN_FEEDBACK_EVIDENCE");
        foreach (string theme in new[] { "Dark", "Light", "Onyx", "Custom" })
        {
            var host = new FakeHost
            {
                Displays = [Screen("DISPLAY1", 2560, 1440, true)],
                Outputs = [new("fixture-speakers", "Speakers (fixture)"), new("fixture-headset", "Headset (fixture)")],
            };
            // The live fake shows enabled live actions, as the admitted app would.
            var view = View(host);
            Theme(view, theme);
            Open(view);
            await Until(() => Text(view, "Soundoutput:Status").Contains("found") &&
                (!ClipOverlayImage.HasDefault || Text(view, "SavedImageAsset:Facts").Contains("frames")), "page ready");
            var page = Find<StackPanel>(view, "SettingsPage");
            foreach (var (window, height) in new[] { (900, 620), (1100, 720), (1440, 900), (1920, 1080), (3440, 1440) })
            {
                double width = window - (window <= 950 ? 56 : 68);
                Rect Bounds(FrameworkElement element) => element.TransformToAncestor(page).TransformBounds(new Rect(element.RenderSize));
                // Every row once; the other themes share the same layout, so they check the densest one.
                foreach (string open in theme == "Dark" ? Rows : ["Banner"])
                {
                    string at = $"{theme}/{window}/{open}";
                    OpenRow(view, open);
                    Arrange(view, width, height - 40);
                    foreach (string id in Inventory.Concat(["NotificationStage", "PreviewOnDisplay", "BannerDisplayDrawer", "ImageDisplayDrawer"]))
                    {
                        var element = Find<FrameworkElement>(view, id);
                        if (!Visible(element)) continue; // Closed rows and drawers.
                        var bounds = Bounds(element);
                        Assert.True(bounds.Left >= -1 && bounds.Right <= page.ActualWidth + 1, $"{at}/{id}: {bounds} / {page.ActualWidth}");
                    }
                    // Five switches, always visible, in one column.
                    Assert.All(Switches, id => Assert.True(Visible(Find<FrameworkElement>(view, id)), $"{at}/{id}"));
                    Assert.Single(Switches.Select(id => Math.Round(Bounds(Find<FrameworkElement>(view, id)).Right)).Distinct());
                    if (open is "Banner" or "Image" or "Hud")
                    {
                        var stage = Bounds(Find<FrameworkElement>(view, "NotificationStage"));
                        var sample = Bounds(Find<FrameworkElement>(view, open switch
                            { "Banner" => "LocalBannerAppearance", "Image" => "LocalImageAppearance", _ => "RecordingHudSample" }));
                        Assert.Equal(16d / 9, stage.Width / stage.Height, 1);
                        Assert.True(stage.Right <= sample.Left + .5, $"{at}: {stage} {sample}");
                    }
                    if (evidence != null)
                        Render(view, Path.Combine(evidence, $"p2-{theme}-{window}x{height}-{open}.png"), width, height - 40);
                }
                if (evidence == null || window is not (1440 or 900)) continue;
                // The full page height for review, with the densest row and its drawer open.
                OpenRow(view, "Banner");
                Find<ToggleButton>(view, "BannerDisplayDrawer").IsChecked = true;
                Arrange(view, width, 2400);
                Render(view, Path.Combine(evidence, $"p2-{theme}-{window}-full.png"), width,
                    Math.Min(2400, page.ActualHeight + page.Margin.Top + page.Margin.Bottom));
                Find<ToggleButton>(view, "BannerDisplayDrawer").IsChecked = false;
            }
        }
    });

    [Fact]
    public Task Each_notice_has_one_switch_and_one_row_is_open_at_a_time() => WithSettings(settings =>
    {
        var view = View(new FakeHost { Live = false });
        Theme(view, "Dark");
        Open(view);
        Arrange(view, 1372, 900);
        var ids = Walk(view).OfType<FrameworkElement>().Select(AutomationProperties.GetAutomationId).ToHashSet();
        Assert.DoesNotContain(ids, id => id.StartsWith("NotificationSectionSwitch:", StringComparison.Ordinal) ||
            id is "SoundSection:Playasound" or "RecordingStatusIconsChannel");
        // Everything starts closed: the switches are there, the options and the preview are not.
        Assert.All(Switches, id => Assert.True(Visible(Find<FrameworkElement>(view, id)), id));
        Assert.All(Rows, id => Assert.False(Find<ToggleButton>(view, "NotificationSection:" + id).IsChecked, id));
        Assert.False(Visible(Find<FrameworkElement>(view, "NotificationStage")));
        // Windows has no options, so it has no chevron.
        Assert.DoesNotContain("NotificationSection:Windowsnotification", ids);

        var before = settings.ToJson();
        foreach (string id in Rows)
        {
            OpenRow(view, id);
            Arrange(view, 1372, 900);
            Assert.Equal([id], Rows.Where(r => Find<ToggleButton>(view, "NotificationSection:" + r).IsChecked == true));
            Assert.Equal([id], Rows.Where(r => Find<ToggleButton>(view, $"NotificationSection:{r}:Title").IsChecked == true));
        }
        // The title is the same action, and the chevron names its row.
        Find<ToggleButton>(view, "NotificationSection:Sound:Title").IsChecked = true;
        Arrange(view, 1372, 900);
        Assert.True(Visible(Find<FrameworkElement>(view, "Soundvolume")));
        Assert.Equal("Sound options", AutomationProperties.GetName(Find<ToggleButton>(view, "NotificationSection:Sound")));
        Assert.False(Find<ToggleButton>(view, "NotificationSection:Sound:Title").IsTabStop);
        Find<ToggleButton>(view, "NotificationSection:Sound").IsChecked = false;
        Arrange(view, 1372, 900);
        Assert.False(Visible(Find<FrameworkElement>(view, "Soundvolume")));
        // Opening and closing rows is navigation only.
        Assert.Equal(before, settings.ToJson());
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_one_preview_follows_the_open_row_and_shows_what_that_row_changes() => WithSettings(settings =>
    {
        var view = View(new FakeHost { Live = false });
        Theme(view, "Dark");
        Open(view);
        var stage = Find<NativeFeedbackStage>(view, "NotificationStage");
        var actual = Find<NativeBannerSample>(view, "SavedBannerSample");
        bool Shown(string id) => Visible(Find<FrameworkElement>(view, id));
        void Row(string id) { OpenRow(view, id); Arrange(view, 1372, 900); }

        foreach (var (id, layer) in new[] { ("Hud", FeedbackLayer.Hud), ("Image", FeedbackLayer.Image), ("Banner", FeedbackLayer.Banner) })
        {
            Row(id);
            Assert.True(Visible(stage), id);
            Assert.Equal(layer, stage.Layers.Single(l => l.Item.Active).Item.Layer);
            // The row names the layer and has its own actual-size sample: no tabs, chips or second sample.
            Assert.False(Shown("NotificationLayer:" + id) || Shown("NotificationEvent:Saved") || Visible(actual) || Shown("PreviewOnDisplay"), id);
        }
        // The preview places the open row's notice; the exact selector follows.
        Press(view, "NotificationStage:TopLeft");
        Assert.Equal(OverlayAnchor.TopLeft, settings.ClipOverlay.Anchor);
        Assert.Equal("TopLeft", Find<ComboBox>(view, "Bannerplacement").SelectedItem);
        Assert.True(Shown("Bannerplacement"));
        Assert.False(Shown("Bannerplacement:TopLeft"));

        // Event rows offer their own events as examples.
        Row("Events");
        Assert.True(Visible(stage) && Visible(actual) && Shown("PreviewOnDisplay"));
        Assert.True(Shown("NotificationEvent:GameStarted"));
        Assert.False(Shown("NotificationEvent:Failed"));
        Click(view, "NotificationEventPreview:GameStarted");
        Assert.Equal(BannerKind.GameStarted, actual.Banner!.Kind);
        Row("Problems");
        Assert.Equal(BannerKind.Failed, actual.Banner!.Kind);
        Assert.True(Shown("NotificationEvent:Interrupted"));
        Assert.False(Shown("NotificationEvent:GameStarted"));
        Assert.True(Shown("SettingsUnavailable:Alertmeifrecordingstops"));
        Row("Banner");
        Assert.Equal(BannerKind.Saved, actual.Banner!.Kind);

        // Rows with nothing to draw leave the preview out.
        foreach (string id in new[] { "Sound", "Jobs" }) { Row(id); Assert.False(Visible(stage), id); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Search_shows_matches_alone_and_gives_back_the_open_row() => WithSettings(_ =>
    {
        var view = View(new FakeHost());
        Theme(view, "Dark");
        Open(view);
        OpenRow(view, "Sound");
        var search = Find<TextBox>(view, "SettingsSearch");
        void Query(string text) { search.Text = text; Arrange(view, 1372, 900); }
        bool Shown(string id) => Visible(Find<FrameworkElement>(view, id));

        // A match on the switch alone shows the switch, with nothing to open below it.
        Query("Show a notice in game");
        Assert.True(Shown("Showanoticeingame"));
        Assert.False(Shown("NotificationSection:Banner") || Shown("Bannersize") || Shown("Playasound") || Shown("NotificationStage"));
        // A match inside opens the row, keeps its switch in sight and leaves the other options out.
        Query("Banner size");
        Assert.True(Shown("Bannersize") && Shown("Showanoticeingame") && Shown("NotificationSection:Banner"));
        Assert.False(Shown("Banneropacity"));
        // Old names still work, and several rows may be open at once.
        Query("Notification sound sample");
        Assert.True(Shown("NotificationSoundSample"));
        Query("Feedback channels");
        Assert.All(Switches, id => Assert.True(Shown(id), id));
        // The preview stands alone in results, with its tabs.
        Query("Preview stage");
        Assert.True(Shown("NotificationLayer:Hud"));

        Query("");
        Open(view);
        Arrange(view, 1372, 900);
        Assert.Equal(["Sound"], Rows.Where(id => Find<ToggleButton>(view, "NotificationSection:" + id).IsChecked == true));
        Assert.True(Shown("Soundvolume"));
        Assert.False(Shown("NotificationLayer:Hud") || Shown("NotificationStage"));
        OpenRow(view, "Banner");
        Arrange(view, 1372, 900);
        Assert.True(Shown("NotificationStage"));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Closed_rows_keep_recording_warnings_and_say_when_they_are_paused() => WithSettings(settings =>
    {
        var view = View(new FakeHost { Live = false });
        Open(view);
        string Summary(string id) => Text(view, $"NotificationSection:{id}:Summary");
        // The warning is there before and after the notice is turned on.
        Assert.Contains("visible in display recordings", Summary("Banner"));
        Find<ToggleButton>(view, "Showanoticeingame").IsChecked = false;
        Assert.Contains("visible in display recordings", Summary("Banner"));
        Assert.Contains("recordings of it show them", Summary("Hud"));
        Find<ToggleButton>(view, "Showrecordingstatusicons").IsChecked = true;
        Assert.Contains("Visible in display recordings", Summary("Hud"));

        Find<ToggleButton>(view, "Showanoticeingame").IsChecked = true;
        Find<ToggleButton>(view, "Windowsnotification").IsChecked = true;
        Find<ToggleButton>(view, "Clipnotifications").IsChecked = false;
        Assert.StartsWith("Paused", Summary("Banner"));
        Assert.StartsWith("Paused", Text(view, "NotificationChannelStatus:Windowsnotification"));
        // Sound and status icons do not belong to the master, and no stored choice changes.
        Assert.DoesNotContain("Paused", Summary("Sound") + Summary("Hud"));
        Assert.True(settings.ClipOverlay.Enabled && settings.ClipWindowsNotification);
        Assert.Contains("always use your enabled notices", Summary("Problems"));
        return Task.CompletedTask;
    });

    [Fact]
    public void Layout_strings_resolve_and_keep_contiguous_placeholders()
    {
        var manager = new System.Resources.ResourceManager("Muninn.NativeUi.NotificationsLayout", typeof(NotificationsLayoutText).Assembly);
        var all = manager.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false)!
            .Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
        Assert.NotEmpty(all);
        foreach (var (key, value) in all)
        {
            Assert.False(string.IsNullOrWhiteSpace(value), key);
            var used = System.Text.RegularExpressions.Regex.Matches(value, @"\{(\d)\}")
                .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).Distinct().Order();
            Assert.Equal(Enumerable.Range(0, used.Count()), used);
        }
        Assert.Equal("missing.key", NotificationsLayoutText.Get("missing.key"));
    }

    private static void Render(FrameworkElement view, string path, double width, double height)
    {
        var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        png.Save(file);
    }
}
