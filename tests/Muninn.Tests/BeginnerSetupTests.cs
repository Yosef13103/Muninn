using Muninn.Media;
using Muninn.Recording;

namespace Muninn.Tests;

[Collection("Exclusive routing settings file")]
public sealed class BeginnerSetupTests : IDisposable
{
    private readonly bool saveDisabled = AppSettings.SaveDisabled;

    public BeginnerSetupTests() => AppSettings.SaveDisabled = false;

    public void Dispose() => AppSettings.SaveDisabled = saveDisabled;

    [Theory]
    [InlineData("h264_nvenc", 60, 1080)] // Discrete GPU
    [InlineData("h264_qsv", 60, 1080)] // Hybrid: the discrete encoder failed
    [InlineData("h264_mf", 60, 1080)] // Integrated GPU exposed through Windows hardware encoding
    [InlineData("h264_qsv", 30, 720)] // Could sustain the smaller encode
    [InlineData("libx264", 60, 0)] // Software only
    [InlineData("", 0, 0)] // Probe failure
    public async Task Recommendation_uses_measured_encoder_route(string encoder, int fps, int height)
    {
        var result = await RecordingQualityCheck.CheckAsync(1, (adapter, id, _, rate) =>
            Task.FromResult(adapter == 1 && id == encoder && rate == fps));
        if (height == 0) Assert.Null(result.Recommendation);
        else
        {
            var quality = Assert.IsType<RecordingQualityPreferences>(result.Recommendation);
            Assert.Equal((height, fps, encoder), (quality.Resolution, quality.Fps, quality.EncoderId));
        }
    }

    [Fact]
    public async Task An_unresolved_display_adapter_does_not_fall_back_to_the_wrong_adapter()
    {
        var result = await RecordingQualityCheck.CheckAsync(-1, (_, _, _, _) =>
            throw new InvalidOperationException("No encoder probe should run without a display adapter."));
        Assert.Null(result.Recommendation);
    }

    [Fact]
    public void New_setup_starts_video_only_but_existing_simple_audio_is_preserved()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var settings = AppSettings.Load(file);
            Assert.True(settings.ShouldStartSetupTour);
            Assert.Equal(0, AudioSourcePlan.Create(settings, () => throw new Exception("Unexpected mic enumeration")).AudioTracks);
            settings.GuidedSetupStep = Recorder.FirstSetupStep;
            Assert.True(settings.TrySave());
            Assert.Empty(EndpointAudio.Plan(AppSettings.Load(file))!);
            settings.UseAudioEndpoints = false;
            Assert.True(settings.TrySave());
            Assert.Null(EndpointAudio.Plan(AppSettings.Load(file)));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void New_profile_saves_setup_once_and_keeps_private_audio_disabled()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string file = Path.Combine(directory, "settings.json");
            var settings = AppSettings.Load(file);
            var quality = new RecordingQualityPreferences(1080, 60, RecordingQuality.High, "h264_nvenc");
            var preferences = new BeginnerSetupPreferences(directory, "fixture-display", quality);
            Assert.True(settings.CanRunBeginnerSetup);
            Assert.True(settings.TrySave());
            settings = AppSettings.Load(file);
            Assert.True(settings.CanRunBeginnerSetup);
            Assert.True(settings.TrySave(beginnerSetup: preferences));
            settings = AppSettings.Load(file);
            Assert.True(settings.RecordingEnabled);
            Assert.True(settings.ReplayOnboardingCompleted);
            Assert.False(settings.CanRunBeginnerSetup);
            Assert.False(settings.DesktopCaptureEnabled);
            Assert.False(settings.DiscordCaptureEnabled);
            Assert.False(settings.RecordMic);
            Assert.Empty(EndpointAudio.Plan(settings)!);
            Assert.Equal(AutomaticGameCaptureSource.GameWindowOnly, settings.AutomaticGameCaptureSource);
            Assert.Equal(directory, settings.ClipsFolder);
            Assert.Equal(quality, RecordingQualityPreferences.Read(settings));
            Assert.False(settings.TrySave(beginnerSetup: preferences with { Folder = Path.GetTempPath() }));
            Assert.Equal(directory, AppSettings.Load(file).ClipsFolder);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void QuickClip_transfer_review_does_not_reset_existing_audio_capture_or_folder()
    {
        string directory = Directory.CreateTempSubdirectory("muninn-transfer-setup-").FullName;
        try
        {
            string file = Path.Combine(directory, "settings.json");
            var transferred = new AppSettings
            {
                ClipsFolder = directory, HotkeyKey = 0x78, HotkeyModifiers = 3,
                RecordingEnabled = true, EnableReplayOnStartup = true, LegacyMigrationReview = true,
                RecordMic = true, DiscordCaptureEnabled = true,
            };
            File.WriteAllText(file, transferred.ToJson());
            var settings = AppSettings.Load(file);
            settings.ApplyReplayStartupPreference(windowsStartup: true);
            Assert.True(settings.CanRunBeginnerSetup);
            Assert.False(settings.RecordingEnabled);
            Assert.Equal(directory, settings.ClipsFolder);
            Assert.Equal(0x78, settings.HotkeyKey);
            var quality = new RecordingQualityPreferences(1080, 60, RecordingQuality.High, "h264_nvenc");
            Assert.False(FirstClipGuideState.CanArm(settings));
            Assert.False(settings.TrySave(beginnerSetup: new(settings.ClipsFolder, "fixture-display", quality)));
            // The setup tour opens by itself once; a paused tour waits in Settings and every transferred
            // choice stays as it was.
            Assert.True(settings.ShouldStartSetupTour);
            settings.GuidedSetupStep = Recorder.FirstSetupStep;
            Assert.True(settings.TrySave());
            var restarted = AppSettings.Load(file);
            restarted.ApplyReplayStartupPreference(windowsStartup: true);
            Assert.False(restarted.ShouldStartSetupTour);
            Assert.True(restarted.LegacyMigrationReview);
            Assert.False(restarted.RecordingEnabled);
            Assert.True(restarted.DiscordCaptureEnabled);
            Assert.True(restarted.RecordMic);
            Assert.Equal(0x78, restarted.HotkeyKey);
            Assert.Equal(3, restarted.HotkeyModifiers);
            Assert.Equal(directory, restarted.ClipsFolder);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void Failed_beginner_save_does_not_apply_preferences_or_complete_setup_in_memory()
    {
        string directory = Directory.CreateTempSubdirectory("muninn-failed-setup-").FullName;
        try
        {
            string file = Path.Combine(directory, "settings.json");
            var settings = AppSettings.Load(file);
            string originalFolder = settings.ClipsFolder;
            // Another process created the profile after this instance loaded it.
            File.WriteAllText(file, "{}");
            var quality = new RecordingQualityPreferences(1080, 60, RecordingQuality.High, "h264_nvenc");
            Assert.False(settings.TrySave(beginnerSetup: new(directory, "fixture-display", quality)));
            Assert.True(settings.CanRunBeginnerSetup);
            Assert.False(settings.RecordingEnabled);
            Assert.Equal(originalFolder, settings.ClipsFolder);
            Assert.Equal("{}", File.ReadAllText(file));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void Existing_profile_does_not_adopt_beginner_defaults()
    {
        string file = Path.GetTempFileName();
        try
        {
            const string json = """{"RecordingEnabled":true,"RecordFps":120,"RecordMic":true,"DiscordCaptureEnabled":true}""";
            File.WriteAllText(file, json);
            var settings = AppSettings.Load(file);
            var quality = new RecordingQualityPreferences(1080, 60, RecordingQuality.High, "h264_nvenc");
            Assert.False(settings.CanRunBeginnerSetup);
            Assert.False(settings.TrySave(beginnerSetup: new(Path.GetTempPath(), "fixture-display", quality)));
            Assert.Equal(json, File.ReadAllText(file));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Destination_checks_preserve_recovery_type()
    {
        Assert.Equal(BeginnerSetupRecovery.Folder, Recorder.CheckBeginnerDestination(@"\\invalid\clips", 60).Recovery);
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string cache = Directory.CreateDirectory(Path.Combine(directory, "Cache")).FullName;
            Assert.Equal(BeginnerSetupRecovery.Folder, Recorder.CheckBeginnerDestination(cache, 60).Recovery);
            Assert.Equal(BeginnerSetupRecovery.Space, Recorder.CheckBeginnerDestination(directory, 60,
                (_, _) => throw new ExportException("Fixture: disk full")).Recovery);
            Assert.Equal(BeginnerSetupRecovery.Folder, Recorder.CheckBeginnerDestination(directory, 60,
                (_, _) => throw new UnauthorizedAccessException("Fixture: access denied")).Recovery);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
