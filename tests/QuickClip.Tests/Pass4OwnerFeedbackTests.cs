using QuickClip.NativeUi;
using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class Pass4OwnerFeedbackTests
{
    [Fact]
    public void Camera_standby_is_distinct_from_live_and_missing_device()
    {
        Assert.Contains("when recording starts", NativeSettingsView.CameraStatusMessage(CameraStatus.Waiting, false, true, true));
        Assert.Contains("configured", NativeSettingsView.CameraStatusMessage(CameraStatus.Waiting, false, true, false));
        Assert.Contains("Waiting for camera video", NativeSettingsView.CameraStatusMessage(CameraStatus.Waiting, false, false, true));
        Assert.Contains("unavailable", NativeSettingsView.CameraStatusMessage(CameraStatus.Unavailable, false));
        Assert.Contains("suspended", NativeSettingsView.CameraStatusMessage(CameraStatus.Waiting, true, true, true));
    }

    [Fact]
    public void Desktop_preference_is_not_a_second_permission_or_master_switch()
    {
        var display = new MonitorInfo("DISPLAY1", "Fixture", 0, 0, 1280, 720) { CaptureIdentity = "fixture-a" };
        var settings = new AppSettings { RecordingEnabled = false, DesktopCaptureEnabled = false };
        ManualDesktopStatus Read() => ManualDesktopStatus.ProjectPersistent(settings, true, true, () => [display], null, false);
        Assert.False(Read().CanStart);
        Assert.Contains("Allow recording", Read().Reason);
        settings.AllowedRecordingDisplays = ["fixture-a"];
        Assert.True(Read().CanStart);
        Assert.False(Read().Requested);
        settings.PersistentDesktopDisplay = "fixture-a";
        settings.DesktopCaptureEnabled = true;
        Assert.True(Read().Requested);
        Assert.True(Read().CanStop);
        Assert.False(Read().Running);
        Assert.Contains("Instant Replay is off", Read().Reason);
        settings.AllowedRecordingDisplays = [];
        Assert.True(Read().CanStop);
        Assert.False(Read().CanStart);
        Assert.Equal(ManualDesktopAvailability.DisplayPermissionRequired, Read().Availability);
    }

    [Fact]
    public void Discord_first_enable_choice_is_windows10_only_and_persists_standard_too()
    {
        var settings = new AppSettings { DiscordCaptureEnabled = false, DiscordCloakedMirror = false };
        Assert.True(NativeDiscordSettings.ShouldOfferBorderChoice(settings, true));
        Assert.False(NativeDiscordSettings.ShouldOfferBorderChoice(settings, false));
        var before = DiscordConfiguration.FromSettings(settings);
        var requested = before with { BorderChoiceMade = true };
        Assert.False(Recorder.TryUpdateDiscordConfiguration(settings, before, requested, _ => false));
        Assert.True(NativeDiscordSettings.ShouldOfferBorderChoice(settings, true));
        Assert.True(Recorder.TryUpdateDiscordConfiguration(settings, before, requested, _ => true));
        Assert.False(NativeDiscordSettings.ShouldOfferBorderChoice(AppSettings.Parse(settings.ToJson()), true));
        Assert.False(settings.DiscordCloakedMirror);
    }
}
