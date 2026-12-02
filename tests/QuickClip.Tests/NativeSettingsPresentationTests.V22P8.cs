using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickClip.NativeUi;
using QuickClip.Shell;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace QuickClip.Tests;

public sealed partial class NativeSettingsPresentationTests
{
    // Exact pre-V2.2 IDs (case-sensitive); the design's descriptive IDs are not
    // authority to break existing automation clients. Live-only device/asset
    // controls have a separate gate and must not be instantiated by QA.
    [Fact]
    public Task P8_feedback_control_inventory_and_actual_validation_preserve_existing_behavior() => WithSettings(settings =>
    {
        var view = View();
        var expected = new List<string> {
            "Clipnotifications", "Windowsnotification", "Showanoticeingame",
            "PreviewConfiguredSaveFeedback", "Playasound", "Soundvolume",
            "NotificationSoundSample", "AuditionDefaultSound", "AuditionCustomSound", "TestClipSound",
            "Notifywhenreplayisenabled", "Notifywhengamerecordingstarts", "Notifywhenclipissaved",
            "Notifywhendesktoprecordingstarts", "Notifywhendesktoprecordingstops", "Notifyoncapturefailure",
            "Notifywhensaveisinactive", "SettingsUnavailable:Alertmeifrecordingstops",
            "RecordingHudSample", "SampleHudHealthy", "SampleHudQuiet", "SampleHudWarning",
            "PreviewRecordingIcons", "PreviewCaptureHealthWarning", "Showrecordingstatusicons",
            "Showmicrophonestatus", "Statusiconplacement", "SavedBannerSample", "PlayBannerSample",
            "BannerSampleMotion", "PreviewCompactBanner", "PreviewSavedBanner", "Showsavedbannerinrecordings",
            "Detailedsavedbanner", "Showcliptitle", "Showgame", "Showcapturesource", "Showclipduration",
            "Showresolution", "ShowFPS", "Showsavehotkey", "Bannerplacement", "Banneranimation",
            "Bannersize", "Bannersize:Apply", "Banneropacity", "Bannerduration", "Bannerduration:Apply",
            "ResetFeedbackAppearance", "SavedImageSample", "PreviewSavedImage", "FeedbackPlacementWarning",
            "Showsavedimage", "Imagefit", "Imageplacement", "Imageanimation", "Imagesize",
            "Imagesize:Apply", "Imageopacity", "Imageduration", "Imageduration:Apply"
        };
        foreach (var anchor in Enum.GetValues<OverlayAnchor>())
        {
            expected.Add("Imageplacement:" + anchor);
            if (anchor != OverlayAnchor.Center)
            {
                expected.Add("Bannerplacement:" + anchor);
                expected.Add("Statusiconplacement:" + anchor);
            }
        }
        var ids = Walk(view).OfType<FrameworkElement>().Select(AutomationProperties.GetAutomationId).ToHashSet(StringComparer.Ordinal);
        var missing = expected.Where(id => !ids.Contains(id)).ToArray();
        Assert.True(missing.Length == 0, "Missing existing control IDs: " + string.Join(", ", missing));
        foreach (string id in new[] {"PreviewConfiguredSaveFeedback","AuditionDefaultSound","AuditionCustomSound",
            "TestClipSound","PreviewRecordingIcons","PreviewCaptureHealthWarning","PreviewCompactBanner",
            "PreviewSavedBanner","PreviewSavedImage"})
        {
            var button = Find<Button>(view,id);
            Assert.False(button.IsEnabled);
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(button)));
        }
        // Exercise the real preference validation/commit handlers, not just presence.
        var before = settings.ClipOverlay;
        var size = Find<TextBox>(view,"Bannersize:Apply");
        var slider = Find<Slider>(view,"Bannersize");
        size.Text = "241";
        size.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
        Assert.Equal(before,settings.ClipOverlay);
        Assert.Equal(before.Size,slider.Value);
        size.Text = "113";
        size.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
        Assert.Equal(113,settings.ClipOverlay.Size);
        Assert.Equal(113,slider.Value);
        var restored = AppSettings.Parse(settings.ToJson());
        Assert.Equal(113,restored.ClipOverlay.Size);
        var duration = Find<TextBox>(view,"Bannerduration:Apply");
        var valid = settings.ClipOverlay;
        duration.Text = "0.1";
        duration.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
        Assert.Equal(valid,settings.ClipOverlay);
        Assert.Equal(valid.Seconds,Find<Slider>(view,"Bannerduration").Value);
    });

    [Fact]
    public Task P8_notification_decoder_accepts_exact_gif_frame_budget_and_rejects_one_extra() => Sta(() =>
    {
        Assert.True(AppSettings.SaveDisabled);
        var scratch = Directory.CreateTempSubdirectory("v22-image-");
        try
        {
            // Valid 1x1 GIF89a with alternating red/blue frames. No real media.
            byte[] header = Convert.FromHexString("47494638396101000100800000FF00000000FF");
            byte[] red = Convert.FromHexString("21F904000A0000002C0000000001000100000202440100");
            byte[] blue = Convert.FromHexString("21F90400190000002C00000000010001000002024C0100");
            string path = Path.Combine(scratch.FullName,"budget.gif");
            void Write(int count)
            {
                using var file = File.Create(path);
                file.Write(header);
                for (int i=0;i<count;i++) file.Write(i%2==0?red:blue);
                file.WriteByte(0x3b);
            }
            Write(120);
            var asset = Assert.IsType<ClipOverlayImage.Asset>(ClipOverlayImage.LoadAsset(path));
            Assert.Equal(120,asset.Frames.Length);
            Assert.Equal(TimeSpan.FromMilliseconds(100),asset.Frames[0].Delay);
            Assert.Equal(TimeSpan.FromMilliseconds(250),asset.Frames[119].Delay);
            Assert.All(asset.Frames,f=>Assert.True(f.Bitmap.IsFrozen));
            Write(121);
            Assert.Null(ClipOverlayImage.LoadAsset(path));
            string jpeg = Path.Combine(scratch.FullName,"fixture.jpg");
            var bitmap=BitmapSource.Create(16,8,96,96,PixelFormats.Bgr24,null,new byte[16*8*3],16*3);
            var encoder=new JpegBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using(var file=File.Create(jpeg)) encoder.Save(file);
            var still=Assert.IsType<ClipOverlayImage.Asset>(ClipOverlayImage.LoadAsset(jpeg));
            Assert.Single(still.Frames);
            Assert.Equal(16,still.First.PixelWidth);
            Assert.Equal(8,still.First.PixelHeight);
            using(var file=File.Create(jpeg)) file.SetLength(ClipOverlayImage.MaxBytes+1);
            Assert.Null(ClipOverlayImage.LoadAsset(jpeg));
        }
        finally { scratch.Delete(true); }
    });
}
