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
    public void Manual_default_choices_fall_back_without_granting_permission()
    {
        var a = new MonitorInfo("DISPLAY1", "Fixture A", 0, 0, 1920, 1080) { CaptureIdentity = "physical-a" };
        var b = new MonitorInfo("DISPLAY2", "Fixture B", 1920, 0, 1920, 1080) { CaptureIdentity = "physical-b" };
        var settings = new AppSettings { RecordingEnabled = false, DesktopCaptureEnabled = false,
            AllowRecordingDisplaysByDefault = false, AllowedRecordingDisplays = ["physical-a"] };
        var (choices, index) = NativeSettingsView.ManualTargetChoices(settings, [a, b]);
        Assert.Equal(0, index);
        Assert.Equal(2, choices.Length);
        Assert.Equal("physical-a", choices[0].Identity);
        Assert.True(choices[0].Selectable);
        Assert.Contains("not allowed", choices[1].Label);
        Assert.False(choices[1].Selectable);
        Assert.False(CaptureSourcePolicy.TrySelectManualTarget(settings, b, _ => true));
        CaptureSourcePolicy.SetDisplayPermission(settings, "physical-b", true);
        Assert.True(CaptureSourcePolicy.TrySelectManualTarget(settings, b, _ => true));
        CaptureSourcePolicy.SetDisplayPermission(settings, "physical-b", false);
        settings = AppSettings.Parse(settings.ToJson());
        var selected = NativeSettingsView.ManualTargetChoices(settings, [a, b]);
        Assert.Equal("physical-a", selected.Choices[selected.Selected].Identity);
        Assert.False(CaptureSourcePolicy.AllowsRecordingDisplay(settings, "physical-b"));
        Assert.False(settings.RecordingEnabled);
        Assert.False(settings.DesktopCaptureEnabled);
        var disconnected = NativeSettingsView.ManualTargetChoices(settings, [a]);
        Assert.True(disconnected.Choices[disconnected.Selected].Selectable);
        Assert.Equal("physical-b", settings.RecordMonitorIdentity);
        var ambiguous = NativeSettingsView.ManualTargetChoices(settings, [a, b, a with { DeviceName = "DISPLAY3" }]);
        Assert.DoesNotContain(ambiguous.Choices, choice => choice.Identity == "physical-a");
        Assert.Equal(-1, ambiguous.Selected);
        Assert.True(CaptureSourcePolicy.TryNormalizeManualDefault(settings, [a, b], _ => true));
        Assert.Equal("physical-a", AppSettings.Parse(settings.ToJson()).RecordMonitorIdentity);
        Assert.True(CaptureSourcePolicy.TryClearManualTarget(settings, _ => true));
        Assert.Equal(0, NativeSettingsView.ManualTargetChoices(settings, [a,b]).Selected);
        Assert.Equal(new[] {"physical-a"}, settings.AllowedRecordingDisplays);
    }

    [Fact]
    public void Migration_and_permission_fallback_persist_atomically_and_preserve_explicit_choice()
    {
        var a = new MonitorInfo("DISPLAY1", "Main", 0, 0, 1920, 1080) { CaptureIdentity = "a" };
        var b = a with { DeviceName = "DISPLAY2", Left = 1920, CaptureIdentity = "b" };
        var s = new AppSettings { AllowedRecordingDisplays = ["a", "b"], AllowRecordingDisplaysByDefault = false };
        string? saved = null;
        bool Persist(AppSettings state) { saved = state.ToJson(); return true; }
        Assert.True(CaptureSourcePolicy.TryNormalizeManualDefault(s, [b, a], Persist));
        s = AppSettings.Parse(saved!);
        Assert.Equal("a", s.RecordMonitorIdentity);
        Assert.True(CaptureSourcePolicy.TrySelectManualTarget(s, b, Persist));
        s = AppSettings.Parse(saved!);
        Assert.True(CaptureSourcePolicy.TryNormalizeManualDefault(s, [a, b], _ => throw new Exception("No redundant write")));
        Assert.Equal("b", s.RecordMonitorIdentity);
        Assert.False(Recorder.TrySetConnectedDisplayPermission(s, "b", false, [a, b], _ => false));
        Assert.Equal("b", s.RecordMonitorIdentity);
        Assert.Contains("b", s.AllowedRecordingDisplays);
        Assert.Throws<IOException>(() => Recorder.TrySetConnectedDisplayPermission(s, "b", false, [a, b], _ => throw new IOException()));
        Assert.Equal("b", s.RecordMonitorIdentity);
        Assert.Contains("b", s.AllowedRecordingDisplays);
        Assert.True(Recorder.TrySetConnectedDisplayPermission(s, "b", false, [a, b], Persist));
        s = AppSettings.Parse(saved!);
        Assert.Equal("a", s.RecordMonitorIdentity);
        Assert.Equal(new[] { "a" }, s.AllowedRecordingDisplays);
        Assert.Null(CaptureSourcePolicy.ResolveManualDefault(s, [b]));
        Assert.True(CaptureSourcePolicy.TryNormalizeManualDefault(s, [b], _ => throw new Exception("No unauthorized fallback")));
        Assert.Equal("a", s.RecordMonitorIdentity);
        Assert.Same(a, CaptureSourcePolicy.ResolveManualDefault(s, [a, b]));
        CaptureSourcePolicy.SetDisplayPermission(s, "b", true);
        Assert.True(CaptureSourcePolicy.TryNormalizeManualDefault(s, [b], Persist));
        Assert.Equal("b", AppSettings.Parse(saved!).RecordMonitorIdentity);
    }

    [Fact]
    public void Unset_default_prefers_permitted_main_then_stable_verified_identity()
    {
        var main = new MonitorInfo("DISPLAY1", "Main", 0, 0, 1920, 1080) { CaptureIdentity = "physical-z" };
        var a = main with { DeviceName = "DISPLAY2", Left = 1920, CaptureIdentity = "physical-a" };
        var b = main with { DeviceName = "DISPLAY3", Left = 3840, CaptureIdentity = "physical-b" };
        var settings = new AppSettings { AllowRecordingDisplaysByDefault = true,
            AllowedRecordingDisplays = ["physical-a", "physical-b", "physical-z"] };
        Assert.Same(main, CaptureSourcePolicy.ResolveManualDefault(settings, [b, a, main]));
        CaptureSourcePolicy.SetDisplayPermission(settings, "physical-z", false);
        Assert.Same(a, CaptureSourcePolicy.ResolveManualDefault(settings, [b, a, main]));
        Assert.Same(a, CaptureSourcePolicy.ResolveManualDefault(settings, [main, a, b]));
        Assert.Same(b, CaptureSourcePolicy.ResolveManualDefault(settings, [main, a, b, a with { DeviceName = "DISPLAY4" }]));
        settings.AllowedRecordingDisplays = [];
        Assert.Null(CaptureSourcePolicy.ResolveManualDefault(settings, [main, a, b]));
        Assert.Equal(-1, NativeSettingsView.ManualTargetChoices(settings, [main, a, b]).Selected);
        Assert.Null(settings.RecordMonitorIdentity);
        Assert.Equal("", settings.RecordMonitor);
    }
}
