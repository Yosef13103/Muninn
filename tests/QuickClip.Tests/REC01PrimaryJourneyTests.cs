using QuickClip.NativeUi;
using QuickClip.Recording;
using QuickClip.Shell;

namespace QuickClip.Tests;

public sealed class REC01PrimaryJourneyTests
{
    [Theory]
    [InlineData("10", false, true, 10)]
    [InlineData("77", false, true, 77)]
    [InlineData("300", false, true, 300)]
    [InlineData("1", true, true, 60)]
    [InlineData("5", true, true, 300)]
    [InlineData("6", true, false, 0)]
    [InlineData("99", true, false, 0)]
    [InlineData("301", false, false, 0)]
    [InlineData("1.5", true, false, 0)]
    [InlineData("2147483647", true, false, 0)]
    public void Duration_units_obey_existing_engine_limit(string input, bool minutes, bool valid, int expected)
    {
        Assert.Equal(valid, NativeReplayDuration.TrySeconds(input, minutes, out int seconds));
        if (valid) Assert.Equal(expected, seconds);
    }

    [Fact]
    public void Manual_default_choices_keep_disconnected_identity_and_do_not_grant_permission()
    {
        var a = new MonitorInfo("DISPLAY1", "Fixture A", 0, 0, 1920, 1080) { CaptureIdentity = "physical-a" };
        var b = new MonitorInfo("DISPLAY2", "Fixture B", 1920, 0, 1920, 1080) { CaptureIdentity = "physical-b" };
        var settings = new AppSettings { RecordingEnabled = false, DesktopCaptureEnabled = false,
            AllowRecordingDisplaysByDefault = false, AllowedRecordingDisplays = ["physical-a"] };
        var (choices, index) = NativeSettingsView.ManualTargetChoices(settings, [a, b]);
        Assert.Equal(0, index);
        Assert.Equal("No preferred display", choices[0].Label);
        Assert.DoesNotContain("not allowed", choices[1].Label);
        Assert.Contains("not allowed", choices[2].Label);
        Assert.False(choices[2].Selectable);
        Assert.False(CaptureSourcePolicy.TrySelectManualTarget(settings, b, _ => true));
        CaptureSourcePolicy.SetDisplayPermission(settings, "physical-b", true);
        Assert.True(CaptureSourcePolicy.TrySelectManualTarget(settings, b, _ => true));
        CaptureSourcePolicy.SetDisplayPermission(settings, "physical-b", false);
        settings = AppSettings.Parse(settings.ToJson());
        var selected = NativeSettingsView.ManualTargetChoices(settings, [a, b]);
        Assert.Equal("physical-b", selected.Choices[selected.Selected].Identity);
        Assert.False(CaptureSourcePolicy.AllowsRecordingDisplay(settings, "physical-b"));
        Assert.False(settings.RecordingEnabled);
        Assert.False(settings.DesktopCaptureEnabled);
        var disconnected = NativeSettingsView.ManualTargetChoices(settings, [a]);
        Assert.False(disconnected.Choices[disconnected.Selected].Selectable);
        Assert.Equal("physical-b", settings.RecordMonitorIdentity);
        var ambiguous = NativeSettingsView.ManualTargetChoices(settings, [a, b, a with { DeviceName = "DISPLAY3" }]);
        Assert.DoesNotContain(ambiguous.Choices, choice => choice.Identity == "physical-a");
        Assert.True(CaptureSourcePolicy.TryClearManualTarget(settings, _ => true));
        Assert.Equal(0, NativeSettingsView.ManualTargetChoices(settings, [a,b]).Selected);
        Assert.Equal(new[] {"physical-a"}, settings.AllowedRecordingDisplays);
    }
}
