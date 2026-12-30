using Muninn.Recording;

namespace Muninn.Tests;

public sealed class DirectDesktopTests
{
    private static readonly MonitorInfo Primary = new("first", "Primary", 0, 0, 1920, 1080) { CaptureIdentity = "A" };
    private static readonly MonitorInfo Other = new("second", "Other", -1920, 0, 1920, 1080) { CaptureIdentity = "B" };
    private static AppSettings Settings() => new()
    {
        RecordingEnabled = true, DesktopCaptureEnabled = false, AllowedRecordingDisplays = ["A", "B"]
    };

    [Fact]
    public void An_idle_command_uses_only_the_approved_primary_without_changing_settings()
    {
        var s = Settings();
        string json = s.ToJson();
        var request = DirectDesktop.Select(s, s.RecordingDisableRevision, s.ManualDesktopPolicyRevision, [Other, Primary]);
        Assert.Equal(Primary, request!.Display);
        Assert.True(request.Current(s));
        Assert.False(s.AllowsManualDesktop(s.RecordingDisableRevision));
        Assert.True(request.OwnsSource(s, RecordingMode.ManualDesktop, "A", "first"));
        Assert.False(request.OwnsSource(s, RecordingMode.ManualDesktop, "B", "first"));
        Assert.False(request.OwnsSource(s, RecordingMode.ManualDesktop, "A", "second"));
        Assert.False(request.OwnsSource(s, RecordingMode.GameTriggered, "A", "first"));
        Assert.Equal(json, s.ToJson());
        s.InvalidateManualDesktopIntents();
        Assert.False(request.Current(s));
        Assert.False(request.OwnsSource(s, RecordingMode.ManualDesktop, "A", "first"));
    }

    [Fact]
    public void Ambiguous_disconnected_excluded_or_implicitly_allowed_primary_is_never_admitted()
    {
        var s = Settings();
        DirectDesktop? Select(params MonitorInfo[] monitors) =>
            DirectDesktop.Select(s, s.RecordingDisableRevision, s.ManualDesktopPolicyRevision, monitors);
        Assert.Null(Select(Other));
        Assert.Null(Select(Primary, Other with { Left = 0 }));
        Assert.Null(Select(Primary, Other with { CaptureIdentity = "A" }));
        Assert.Null(Select(Primary, Other with { DeviceName = "first" }));
        s.ExcludedGameDisplays = ["A"];
        Assert.Null(Select(Primary, Other));
        s.ExcludedGameDisplays = [];
        s.AllowedRecordingDisplays = ["B"];
        s.AllowRecordingDisplaysByDefault = true;
        Assert.Null(Select(Primary, Other));
    }

    [Fact]
    public void Never_replace_an_active_or_recovering_capture()
    {
        RecorderState idle = new(false, null, "", [], []) { Mode = RecordingMode.Armed };
        Assert.True(DirectDesktop.CanOffer(idle));
        Assert.False(DirectDesktop.CanOffer(idle with { Error = "failed" }));
        Assert.False(DirectDesktop.CanOffer(idle with { DisplayDenied = true }));
        foreach (var mode in Enum.GetValues<RecordingMode>())
        {
            Assert.False(DirectDesktop.CanOffer(idle with { Running = true, Mode = mode }));
            if (mode != RecordingMode.Armed) Assert.False(DirectDesktop.CanOffer(idle with { Mode = mode }));
        }
    }

    [Fact]
    public void Lab_recording_needs_a_current_grant_but_no_desktop_replay_switch()
    {
        var s = Settings();
        int revision = s.RecordingDisableRevision;
        var direct = DirectDesktop.Select(s, revision, s.ManualDesktopPolicyRevision, [Primary])!;
        Assert.True(LabDesktopRecording.RecordingAllowed(s, revision));
        Assert.Null(LabDesktopRecording.BlockedReason(true, s, 2, true));
        Assert.Equal(LabDesktopRecording.Block.Selection, LabDesktopRecording.BlockedReason(true, s, 0, true));
        Assert.Equal(LabDesktopRecording.Block.Layout, LabDesktopRecording.BlockedReason(true, s, 2, false));
        Assert.Equal(LabDesktopRecording.Block.Unavailable, LabDesktopRecording.BlockedReason(false, s, 1, true));
        s.RecordingEnabled = false;
        Assert.Equal(LabDesktopRecording.Block.Disabled, LabDesktopRecording.BlockedReason(true, s, 1, true));
        s.RecordingEnabled = true;
        Assert.False(LabDesktopRecording.RecordingAllowed(s, revision));
        Assert.False(direct.Current(s));
    }
}
