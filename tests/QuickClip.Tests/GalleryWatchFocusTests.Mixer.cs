using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using QuickClip.Media;
using QuickClip.Mpv;
using QuickClip.NativeUi;
using QuickClip.Web;

namespace QuickClip.Tests;

public sealed partial class GalleryWatchFocusTests
{
    [Fact]
    public async Task Advanced_inspector_controls_change_preview_PCM_and_exported_audio()
    {
        string source = media.Out("editor-controls.mkv"), wav = media.Out("editor-controls.wav");
        await MediaFixture.WriteMixerTonesAsync(source, hybrid: true);
        var info = await MediaInfo.ProbeAsync(source, default, localOnly: true);
        Assert.NotNull(info.PlaybackMix);
        Assert.Equal(2, info.EditableAudio.Count);
        int first = info.EditableAudio[0].Index;
        string? exported = null;
        MpvPlayer? player = null;
        await WithGallery(async (window, clip) =>
        {
            var settings = AppSettings.Current;
            Assert.Equal(AppSettings.ExportNothing, settings.NativeAfterExport);
            Assert.Equal(AppSettings.NewClipExport, settings.NativeDefaultExportAction);
            Assert.True(settings.NativeExportMixAudio);
            await OpenCard(window, clip);
            Click(FindButton(window, "ModeAdvanced"));
            await Until(() => Equals(Field("mode").GetValue(window), "Advanced") &&
                !(bool)Field("transition").GetValue(window)!);
            window.UpdateLayout();
            T Control<T>(string id) where T : FrameworkElement => Visuals(window).OfType<T>()
                .Single(c => c.IsVisible && AutomationProperties.GetAutomationId(c) == id);
            Control<RadioButton>("InspectorTabAudio").IsChecked = true;
            window.UpdateLayout();
            var gain = Control<Slider>("InspectorGain" + first);
            var mute = Control<ToggleButton>("InspectorMute" + first);
            Assert.Equal(100, gain.Value);
            Assert.False(mute.IsChecked);
            Assert.Equal("yes", player!.GetString("pause"));
            var play = FindButton(window, "PlaybackplayPause");
            Click(play);

            async Task At(double seconds)
            {
                await Until(() => player.GetDouble("time-pos") >= seconds);
                Assert.InRange(player.GetDouble("time-pos")!.Value, seconds, seconds + .7);
                Assert.Equal("no", player.GetString("pause"));
            }

            await At(4);
            gain.Value = 25;
            await At(8);
            mute.IsChecked = true;
            await At(12);
            mute.IsChecked = false;
            Assert.Equal(25, gain.Value);
            gain.Value = 100;
            await At(16);
            gain.Value = 200;
            await At(20);
            Click(play);
            mute.IsChecked = true;
            Assert.False(gain.IsEnabled);
            Click(FindButton(window, "ExportClip"));
            string directory = settings.ClipsFolder;
            await Until(() => (exported = Directory.EnumerateFiles(directory, "* (edited).*")
                .SingleOrDefault(p => Path.GetExtension(p) is ".mkv" or ".mp4")) != null);
        }, source, _ => new MpvPlaybackEngine(player = new MpvPlayer(IntPtr.Zero, new Dictionary<string, string>
        {
            ["vo"] = "null", ["hwdec"] = "no", ["force-window"] = "no",
            ["ao"] = "pcm", ["ao-pcm-file"] = wav, ["ao-pcm-waveheader"] = "yes"
        })), timeoutSeconds: 90);

        async Task<(double Target, double Companion, double Sentinel)> Measure(string file, int seconds)
        {
            double target = await MediaFixture.BandLevel(file, 0, 300, seconds, 1);
            double companion = await MediaFixture.BandLevel(file, 0, 2000, seconds, 1);
            double sentinel = await MediaFixture.BandLevel(file, 0, 5000, seconds, 1);
            output.WriteLine($"{Path.GetExtension(file)} at {seconds}s: 300/2000/5000 Hz = {target}/{companion}/{sentinel} dBFS");
            return (target, companion, sentinel);
        }

        var baseline = await Measure(wav, 2);
        Assert.InRange(baseline.Target, -32, -15);
        Assert.InRange(baseline.Companion, -32, -15);
        Assert.True(baseline.Sentinel < -50);
        foreach (var (seconds, low, high) in new[] { (6, -13, -11), (10, -120, -30), (14, -1, 1), (18, 5, 7) })
        {
            var phase = await Measure(wav, seconds);
            Assert.InRange(phase.Target - baseline.Target, low, high);
            Assert.InRange(phase.Companion - baseline.Companion, -.6, .6);
            Assert.True(phase.Sentinel < -50);
        }
        var result = await MediaInfo.ProbeAsync(exported!, default, localOnly: true);
        Assert.Single(result.Audio);
        Assert.InRange(result.Duration, info.Duration - .1, info.Duration + .1);
        double original = await MediaFixture.BandLevel(source, 2, 2000, 2, 1);
        Assert.InRange(await MediaFixture.BandLevel(source, 0, 5000, 2, 1), -32, -15);
        var mixed = await Measure(exported!, 2);
        Assert.InRange(mixed.Companion - original, -1, 1);
        Assert.True(mixed.Target < original - 30 && mixed.Sentinel < original - 30);
    }
}
