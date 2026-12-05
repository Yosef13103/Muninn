using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using QuickClip.NativeUi;
using QuickClip.Shell;

namespace QuickClip.Tests;

[Collection("Exclusive routing settings file")]
public sealed class NativeNotificationRichTests
{
    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var descendant in Walk(child)) yield return descendant;
    }

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject =>
        Walk(root).OfType<T>().Single(e => AutomationProperties.GetAutomationId(e) == id);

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

    private static AppSettings Reload() =>
        (AppSettings)typeof(AppSettings).GetMethod("Load", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null)!;

    private static void CopyFeedback(AppSettings to, AppSettings from)
    {
        to.ClipOverlay = from.ClipOverlay;
        to.ClipEvents = from.ClipEvents;
        to.ClipNotificationsEnabled = from.ClipNotificationsEnabled;
        to.ClipWindowsNotification = from.ClipWindowsNotification;
        to.ClipSound = from.ClipSound;
        to.ClipSoundVolume = from.ClipSoundVolume;
        to.ClipSoundFilePath = from.ClipSoundFilePath;
        to.ClipSoundOutputId = from.ClipSoundOutputId;
        to.ShowGameRecordingIndicator = from.ShowGameRecordingIndicator;
        to.AllowRecordingIconsInCapture = from.AllowRecordingIconsInCapture;
        to.ShowRecordingMicrophoneIndicator = from.ShowRecordingMicrophoneIndicator;
        to.GameRecordingIndicatorAnchor = from.GameRecordingIndicatorAnchor;
        to.GameRecordingIndicatorOpacity = from.GameRecordingIndicatorOpacity;
        to.ShowInactiveSaveNotifications = from.ShowInactiveSaveNotifications;
    }

    private static NativeSettingsView View()
    {
        var model = new NativeSettingsModel("Dark", false, 1, "Watch", 60, [30, 60], "Separate", ["Separate"]);
        return new NativeSettingsView(model, _ => {}, _ => {}, _ => {}, _ => {}, _ => {}, _ => {});
    }

    [Fact]
    public async Task Rich_controls_change_real_preferences_and_samples_without_admitting_capture_or_audition()
    {
        await Sta(() =>
        {
            var settings = AppSettings.Current;
            var before = AppSettings.Parse(settings.ToJson());
            bool savedDisabled = AppSettings.SaveDisabled;
            string path = AppSettings.FilePath;
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
            byte[]? original = File.Exists(path) ? File.ReadAllBytes(path) : null;
            try
            {
                Assert.True(savedDisabled);
                Assert.False(NativeWindow.LiveRecorderAllowed);
                CopyFeedback(settings, new AppSettings
                {
                    ClipNotificationsEnabled = true, ClipSound = true, ClipSoundVolume = 100, ClipWindowsNotification = true,
                    ClipOverlay = new() { Enabled = true, ImageAppearance = new() }, ClipEvents = new(),
                    ShowGameRecordingIndicator = false, AllowRecordingIconsInCapture = false, ShowRecordingMicrophoneIndicator = true
                });
                var view = View();
                void Toggle(string id, bool value) => Find<ToggleButton>(view, id).IsChecked = value;
                // Segments and drop-downs are both selectors; the old id stays on the choosing control.
                void Select(string id, string item) => Find<Selector>(view, id).SelectedItem = item;
                void Click(string id) => Find<Button>(view, id).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                void Number(string id, double value)
                {
                    var box = Find<TextBox>(view, id + ":Apply");
                    box.Text = value.ToString(CultureInfo.CurrentCulture);
                    box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
                }
                Toggle("Showsavedimage", true);
                Select("Detailedsavedbanner", "Detailed");
                Toggle("Showcliptitle", false);
                Toggle("Showgame", false);
                Toggle("Showcapturesource", false);
                Toggle("Showclipduration", false);
                Toggle("Showresolution", false);
                Toggle("ShowFPS", false);
                Toggle("Showsavehotkey", true);
                Select("Bannerplacement", "TopRight");
                Select("Banneranimation", "Fade");
                Number("Bannersize", 96);
                Number("Bannerduration", 4.5);
                Select("Banneropacity", .5.ToString("P0"));
                Select("Imagefit", "Cover");
                Select("Imageplacement", "TopRight");
                Select("Imageanimation", "Grow");
                Number("Imagesize", 120);
                Number("Imageduration", 6.5);
                Select("Imageopacity", .7.ToString("P0"));
                Assert.Contains("may cover", Find<TextBlock>(view, "FeedbackPlacementWarning").Text);
                var image = Find<Image>(view, "SavedImageSamplePixels");
                Assert.Equal(240, image.Width);
                Assert.Equal(120, image.Height);
                Assert.Equal(Stretch.UniformToFill, image.Stretch);
                Assert.Equal(.7, image.Opacity);
                Toggle("Showrecordingstatusicons", true);
                Toggle("Showmicrophonestatus", false);
                Select("Statusiconplacement", "BottomLeft");
                var hud = Find<NativeFeedbackSample>(view, "RecordingHudSample");
                var hudView = Walk(hud).OfType<RecordingHudView>().Single();
                Assert.Empty(Walk(hudView).OfType<TextBlock>());
                Assert.Contains(hudView.Children.Cast<Border>(), p => AutomationProperties.GetName(p) == "Recording health: healthy");
                Select("Statusiconopacity", .5.ToString("P0"));
                Assert.Equal(.5, settings.GameRecordingIndicatorOpacity);
                Find<RadioButton>(view, "SampleHudWarning").IsChecked = true;
                Assert.Contains(Walk(hud).OfType<TextBlock>(), t => t.Text.Contains("missed frames"));
                Toggle("Showmicrophonestatus", true);
                Find<RadioButton>(view, "SampleHudQuiet").IsChecked = true;
                Assert.Contains(Walk(hud).OfType<TextBlock>(), t => t.Text.Contains("mic not heard"));
                Find<Slider>(view, "Soundvolume").Value = 37;
                Toggle("Notifywhenreplayisenabled", false);
                Toggle("Notifywhengamerecordingstarts", false);
                Toggle("Notifywhendesktoprecordingstarts", false);
                Toggle("Notifywhendesktoprecordingstops", false);
                Toggle("Notifyoncapturefailure", false);
                Toggle("Notifywhensaveisinactive", false);
                Toggle("Notifywhenclipissaved", false);
                var feedback = ClipFeedback.From(settings, ClipEvent.Saved, "fixture");
                Assert.Null(feedback.BannerOverlay);
                Assert.Null(feedback.ImageOverlay);
                Assert.False(feedback.Windows);
                Assert.False(feedback.Sound);
                var accepted = ClipFeedback.From(settings, ClipEvent.SaveAccepted, "fixture");
                Assert.NotNull(accepted.ImageOverlay);
                Assert.True(accepted.Sound);
                Assert.False(accepted.Windows);
                Toggle("Clipnotifications", false);
                Assert.Null(ClipFeedback.From(settings, ClipEvent.SaveAccepted, "fixture").ImageOverlay);
                Assert.True(ClipFeedback.From(settings, ClipEvent.SaveAccepted, "fixture").Sound);
                Assert.False(ClipFeedback.From(settings, ClipEvent.Saved, "fixture").Sound);
                Toggle("Clipnotifications", true);
                Toggle("Notifywhenclipissaved", true);
                Toggle("Windowsnotification", false);
                Assert.False(ClipFeedback.From(settings, ClipEvent.Saved, "fixture").Windows);
                Assert.True(settings.ShowGameRecordingIndicator && settings.AllowRecordingIconsInCapture);
                Assert.Equal(OverlayAnchor.BottomLeft, settings.GameRecordingIndicatorAnchor);
                Assert.Equal(OverlayAnimation.Fade, settings.ClipOverlay.Animation);
                Assert.Equal(96, settings.ClipOverlay.Size);
                Assert.Equal(4.5, settings.ClipOverlay.Seconds);
                Assert.Equal(.5, settings.ClipOverlay.Opacity);
                Assert.Equal(OverlayAnimation.Grow, settings.ClipOverlay.Image().Animation);
                Assert.Equal(6.5, settings.ClipOverlay.Image().Seconds);
                Assert.Equal(OverlayStyle.Detailed, settings.ClipOverlay.Style);
                Assert.False(settings.ClipOverlay.ShowTitle || settings.ClipOverlay.ShowGame ||
                    settings.ClipOverlay.ShowSource || settings.ClipOverlay.ShowDuration ||
                    settings.ClipOverlay.ShowResolution || settings.ClipOverlay.ShowFps);
                Assert.True(settings.ClipOverlay.ShowHotkey);
                Assert.Equal(37, settings.ClipSoundVolume);
                foreach (string id in new[] { "AuditionDefaultSound", "AuditionCustomSound",
                    "PreviewConfiguredSaveFeedback", "PreviewCompactBanner", "PreviewSavedBanner", "PreviewSavedImage",
                    "PreviewRecordingIcons", "PreviewCaptureHealthWarning" })
                {
                    Assert.False(Find<Button>(view, id).IsEnabled);
                    Click(id); // guarded even when a synthetic routed event bypasses WPF input.
                }
                Assert.Equal(before.RecordingEnabled, settings.RecordingEnabled);
                // Use the real atomic settings save and cold-load function in this disposable profile.
                AppSettings.SaveDisabled = false;
                Assert.True(settings.TrySave());
                var loaded = Reload();
                Assert.Equal(settings.ClipOverlay, loaded.ClipOverlay);
                Assert.Equal(settings.ClipEvents, loaded.ClipEvents);
                Assert.Equal(settings.ClipSoundVolume, loaded.ClipSoundVolume);
                Assert.Equal(settings.ClipSound, loaded.ClipSound);
                Assert.Equal(settings.ClipWindowsNotification, loaded.ClipWindowsNotification);
                Assert.Equal(settings.GameRecordingIndicatorAnchor, loaded.GameRecordingIndicatorAnchor);
                Assert.Equal(.5, loaded.GameRecordingIndicatorOpacity);
                Assert.True(loaded.ShowGameRecordingIndicator && loaded.AllowRecordingIconsInCapture);
                Assert.Equal(settings.ShowRecordingMicrophoneIndicator, loaded.ShowRecordingMicrophoneIndicator);
                // Protected host with disk saves enabled must reject UI mutations, and restore the control.
                Find<Slider>(view, "Soundvolume").Value = 38;
                Assert.Equal(37, settings.ClipSoundVolume);
                Assert.Equal(37, Find<Slider>(view, "Soundvolume").Value);
                // Force an actual replacement failure, not a mocked save result.
                byte[] persisted = File.ReadAllBytes(path);
                using (var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Assert.False(NativeSettingCommit.TrySet(() => settings.ClipOverlay, v => settings.ClipOverlay = v,
                        settings.ClipOverlay with { Size = 77 }, () => settings.TrySave()));
                }
                Assert.Equal(96, settings.ClipOverlay.Size);
                Assert.Equal(persisted, File.ReadAllBytes(path));
                AppSettings.SaveDisabled = true;
                Number("Imagesize", 999);
                Assert.Equal(120, settings.ClipOverlay.Image().Size);
                Assert.Equal("120", Find<TextBox>(view, "Imagesize:Apply").Text);
                Click("ResetFeedbackAppearance");
                Assert.Equal(72, settings.ClipOverlay.Size);
                Assert.Equal(72, settings.ClipOverlay.Image().Size);
                Assert.True(settings.ClipOverlay.WantsImage);
                Assert.Equal(37, settings.ClipSoundVolume);
            }
            finally
            {
                CopyFeedback(settings, before);
                AppSettings.SaveDisabled = savedDisabled;
                if (original == null) { if (File.Exists(path)) File.Delete(path); } else File.WriteAllBytes(path, original);
            }
        });
    }

    [Fact]
    public void Silent_waveform_has_real_pcm_scaling_and_overlap_respects_event_and_actual_display_resolution()
    {
        byte[] wav = ClipSound.Load();
        var full = NativeFeedbackSample.SoundPeaks(wav, 100);
        var half = NativeFeedbackSample.SoundPeaks(wav, 50);
        Assert.Equal(48, full.Length);
        Assert.True(full.Max() > .01);
        Assert.All(NativeFeedbackSample.SoundPeaks(wav, 0), value => Assert.Equal(0, value));
        for (int i = 0; i < full.Length; i++) Assert.InRange(Math.Abs(half[i] - full[i] / 2), 0, 1d / 32768);
        var settings = new AppSettings
        {
            ClipNotificationsEnabled = true, ClipEvents = new(),
            ClipOverlay = new() { Enabled = true, ImageOnly = true, Anchor = OverlayAnchor.TopRight,
                Display = null, ImageAppearance = new() { Anchor = OverlayAnchor.TopRight, Display = "fixture" } }
        };
        var displays = new[] { new ClipNotificationOverlay.Display(IntPtr.Zero, "fixture", new Rect(0, 0, 1920, 1080), true) };
        Assert.False(NativeFeedbackSample.PlacementOverlap(settings, null));
        Assert.True(NativeFeedbackSample.PlacementOverlap(settings, displays));
        settings.ClipEvents = settings.ClipEvents with { Saved = false };
        Assert.False(NativeFeedbackSample.PlacementOverlap(settings, displays));
        settings.ClipEvents = new();
        settings.ClipOverlay = settings.ClipOverlay with { HideSavedBannerFromCapture = true };
        Assert.False(NativeFeedbackSample.PlacementOverlap(settings, displays));
    }
}
