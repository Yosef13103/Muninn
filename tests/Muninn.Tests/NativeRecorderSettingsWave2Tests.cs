using Muninn.NativeUi;
using Muninn.Recording.Companion;
using Muninn.Shell;
using Muninn.Recording;

namespace Muninn.Tests;

public sealed class NativeRecorderSettingsWave2Tests
{
    private static MonitorInfo Display(string identity) => new("fixture", "Fixture", 0, 0, 1920, 1080) { CaptureIdentity = identity };

    [Fact]
    public void Editor_preferences_are_additive_and_invalid_values_fail_safe()
    {
        var settings = AppSettings.Parse("""{"NativeOpenMode":"Watch","NativeDefaultEditorMode":"Advanced","NativeDefaultExportAction":"Replace original"}""");
        Assert.Equal("Watch", settings.NativeOpenMode);
        Assert.Equal("Advanced", settings.NativeDefaultEditorMode);
        Assert.Equal("Replace original", settings.NativeDefaultExportAction);
        var restored = AppSettings.Parse(settings.ToJson());
        Assert.Equal(settings.NativeDefaultEditorMode, restored.NativeDefaultEditorMode);
        Assert.Equal(settings.NativeDefaultExportAction, restored.NativeDefaultExportAction);
        restored = AppSettings.Parse("""{"NativeOpenMode":"Advanced","NativeDefaultEditorMode":null,"NativeDefaultExportAction":"Delete"}""");
        Assert.Equal("Advanced", restored.NativeOpenMode);
        Assert.Equal("Quick Edit", restored.NativeDefaultEditorMode);
        Assert.Equal("New clip", restored.NativeDefaultExportAction);
        restored = AppSettings.Parse("{}");
        Assert.Equal("Quick Edit", restored.NativeDefaultEditorMode);
        Assert.Equal("New clip", restored.NativeDefaultExportAction);
    }

    [Fact]
    public void Native_export_audio_default_round_trips_without_legacy_editor_state()
    {
        var settings=AppSettings.Parse("{}");
        Assert.True(settings.NativeExportMixAudio);
        Assert.Equal(AppSettings.ExportReveal,settings.NativeAfterExport);
        settings.NativeAfterExport=AppSettings.ExportNothing;
        Assert.Equal(AppSettings.ExportNothing,AppSettings.Parse(settings.ToJson()).NativeAfterExport);
        settings.ShareFolder=@"D:\Prepared videos";
        Assert.Equal(settings.ShareFolder,AppSettings.Parse(settings.ToJson()).ShareFolder);
        settings.ShareFolder=@"C:\";
        Assert.Null(settings.ShareFolder);
        settings.NativeExportMixAudio=false;
        settings.NativeAfterExport=AppSettings.ExportCopy;
        settings.MergeAudio=true;
        var restored=AppSettings.Parse(settings.ToJson());
        Assert.False(restored.NativeExportMixAudio);
        Assert.Equal(AppSettings.ExportCopy,restored.NativeAfterExport);
        restored.NativeAfterExport="invalid";
        Assert.Equal(AppSettings.ExportNothing,restored.NativeAfterExport);
    }

    [Fact]
    public void Display_grant_revalidates_identity_and_revocation_works_after_disconnect()
    {
        var settings = new AppSettings { AllowRecordingDisplaysByDefault = false };
        int saves = 0;
        bool Save(AppSettings s) { saves++; return true; }
        Assert.False(Recorder.TrySetConnectedDisplayPermission(settings, "stale", true, [Display("connected")], Save));
        Assert.Equal(0, saves);
        Assert.True(Recorder.TrySetConnectedDisplayPermission(settings, "connected", true, [Display("connected")], Save));
        Assert.True(CaptureSourcePolicy.AllowsRecordingDisplay(settings, "connected"));
        Assert.True(Recorder.TrySetConnectedDisplayPermission(settings, "connected", false, [], Save));
        Assert.False(CaptureSourcePolicy.AllowsRecordingDisplay(settings, "connected"));
        Assert.Equal(2, saves);
    }

    [Fact]
    public void Failed_display_persistence_restores_previous_grant_and_denial()
    {
        var settings = new AppSettings { AllowedRecordingDisplays = ["existing"], ExcludedGameDisplays = ["blocked"] };
        Assert.False(Recorder.TrySetConnectedDisplayPermission(settings, "blocked", true, [Display("blocked")], _ => false));
        Assert.Equal(["existing"], settings.AllowedRecordingDisplays);
        Assert.Equal(["blocked"], settings.ExcludedGameDisplays);
        Assert.Throws<IOException>(() => Recorder.TrySetConnectedDisplayPermission(settings, "existing", false, [], _ => throw new IOException()));
        Assert.Equal(["existing"], settings.AllowedRecordingDisplays);
        Assert.Equal(["blocked"], settings.ExcludedGameDisplays);
    }

    [Fact]
    public void Master_persists_before_applying_and_noop_does_not_restart()
    {
        var settings = new AppSettings { RecordingEnabled = false };
        var calls = new List<string>();
        bool Save(bool enabled) { calls.Add("save"); settings.RecordingEnabled = enabled; return true; }
        void Apply() { calls.Add(settings.RecordingEnabled ? "enable" : "disable"); }
        Assert.True(Recorder.TryChangeMaster(settings, false, Save, Apply));
        Assert.Empty(calls);
        Assert.False(Recorder.TryChangeMaster(settings, true, _ => false, Apply));
        Assert.Empty(calls);
        Assert.False(settings.RecordingEnabled);
        Assert.True(Recorder.TryChangeMaster(settings, true, Save, Apply));
        Assert.True(Recorder.TryChangeMaster(settings, true, Save, Apply));
        Assert.True(Recorder.TryChangeMaster(settings, null, Save, Apply));
        Assert.Equal(["save", "enable", "save", "disable"], calls);
        Assert.False(settings.RecordingEnabled);
    }

    [Fact]
    public void Save_readiness_requires_a_nonempty_decodable_current_epoch()
    {
        var p = new CaptureEngine.ReplayPosition { Session = 1, Source = 1, FrameUs = 1000 };
        Assert.False(Recorder.HasDecodableReplay(null, 0));
        Assert.False(Recorder.HasDecodableReplay(p, -1));
        Assert.False(Recorder.HasDecodableReplay(p, 1000));
        Assert.False(Recorder.HasDecodableReplay(p, 1001));
        Assert.True(Recorder.HasDecodableReplay(p, 999));
        p.Source = 0;
        Assert.False(Recorder.HasDecodableReplay(p, 999));
        p.Source = 1; p.Session = 0;
        Assert.False(Recorder.HasDecodableReplay(p, 999));
    }
    [Fact]
    public void Discord_edition_is_explicit_and_invalid_policy_does_not_mutate()
    {
        var s = AppSettings.Parse("{}");
        Assert.Equal("Discord", s.DiscordEdition);
        Assert.False(Recorder.TryUpdateDiscordPolicy(s, true, DiscordCaptureMode.DuringCalls, "DiscordDevelopment", _ => throw new Exception("Not allowed")));
        Assert.False(s.DiscordCaptureEnabled);
        Assert.False(Recorder.TryUpdateDiscordPolicy(s, true, DiscordCaptureMode.DuringCalls, "DiscordCanary", _ => false));
        Assert.Equal("Discord", s.DiscordEdition);
        Assert.False(s.DiscordCaptureEnabled);
        Assert.True(Recorder.TryUpdateDiscordPolicy(s, true, DiscordCaptureMode.DuringCalls, "DiscordPTB", _ => true));
        Assert.Equal("DiscordPTB", AppSettings.Parse(s.ToJson()).DiscordEdition);
        Assert.Equal("", AppSettings.Parse("""{"DiscordEdition":"DiscordDevelopment","DiscordCaptureEnabled":true}""").DiscordEdition);
        Assert.Throws<IOException>(() => Recorder.TryUpdateDiscordPolicy(s, false, DiscordCaptureMode.Disabled, "DiscordCanary", _ => throw new IOException()));
        Assert.True(s.DiscordCaptureEnabled);
        Assert.Equal("DiscordPTB", s.DiscordEdition);
        Assert.Equal(DiscordCaptureMode.DuringCalls, s.DiscordCaptureMode);
    }

    [Fact]
    public void Feedback_normalizes_independent_channels_without_losing_appearance()
    {
        var normalized = NativeSettingsView.NormalizeFeedbackOverlay(new ClipOverlayOptions
        {
            Enabled = true, Style = OverlayStyle.Detailed, ImageOnly = true,
            Anchor = OverlayAnchor.Center, Animation = OverlayAnimation.Slide,
            Size = 100, Opacity = .7, Seconds = 3,
            ImageAppearance = new() { Anchor = OverlayAnchor.Center, Animation = OverlayAnimation.Slide, Seconds = 100, Size = 180, Opacity = .5 }
        });
        Assert.Equal(OverlayAnimation.Grow, normalized.Animation);
        Assert.Equal(OverlayAnimation.Grow, normalized.ImageAppearance!.Animation);
        Assert.Equal(60, normalized.ImageAppearance.Seconds);
        Assert.Equal(180, normalized.ImageAppearance.Size);
        Assert.Equal(3, normalized.Seconds);
        Assert.Equal(100, normalized.Size);
        var s = new AppSettings { ClipOverlay = normalized, ClipNotificationsEnabled = true, ClipWindowsNotification = true,
            ClipSound = true, ClipEvents = new(Saved: false, GameStarted: false) };
        var saved = ClipFeedback.From(s, ClipEvent.Saved, "fixture");
        Assert.Null(saved.BannerOverlay);
        Assert.NotNull(saved.ImageOverlay);
        Assert.Null(ClipFeedback.From(s, ClipEvent.SaveAccepted, "fixture").ImageOverlay);
        Assert.Null(ClipFeedback.From(s, ClipEvent.GameStarted, "fixture").BannerOverlay);
        Assert.NotNull(ClipFeedback.From(s, ClipEvent.DesktopStarted, "fixture").BannerOverlay);
    }
    [Fact]
    public void Native_setup_completion_commits_only_after_success_and_rolls_back_master()
    {
        var s = new AppSettings { GuidedSetupStep = 8, RecordingEnabled = false };
        var calls = new List<string>();
        bool Master(bool value) { calls.Add(value ? "enable" : "disable"); s.RecordingEnabled = value; return true; }
        string? Apply() { calls.Add("apply"); return null; }
        Assert.NotNull(Recorder.CompleteSetupTransaction(s, Master, Apply, _ => false, () => throw new Exception("Unexpected forced stop")));
        Assert.False(s.RecordingEnabled);
        Assert.False(s.ReplayOnboardingCompleted);
        Assert.Equal(8, s.GuidedSetupStep);
        Assert.Equal(["enable", "apply", "disable", "apply"], calls);
        calls.Clear();
        Assert.Null(Recorder.CompleteSetupTransaction(s, Master, Apply, _ => true, () => throw new Exception("Unexpected forced stop")));
        Assert.True(s.RecordingEnabled);
        Assert.True(s.ReplayOnboardingCompleted);
        Assert.Null(s.GuidedSetupStep);
        Assert.Equal(["enable", "apply"], calls);
    }

    [Fact]
    public void Failed_setup_rollback_forces_recording_off_and_never_claims_completion()
    {
        var s = new AppSettings { GuidedSetupStep = 8, RecordingEnabled = false };
        bool Master(bool enabled) { if (!enabled) return false; s.RecordingEnabled = true; return true; }
        bool stopped = false;
        string? error = Recorder.CompleteSetupTransaction(s, Master, () => "Capture error", _ => throw new Exception("Must not save completion"),
            () => { stopped = true; s.RecordingEnabled = false; });
        Assert.Contains("off state could not be saved", error);
        Assert.True(stopped);
        Assert.False(s.RecordingEnabled);
        Assert.Equal(8, s.GuidedSetupStep);
        Assert.False(s.ReplayOnboardingCompleted);
    }

    [Fact]
    public void Completed_setup_review_persists_step_without_changing_master_or_completion()
    {
        foreach (bool enabled in new[] { false, true })
        {
            var s = new AppSettings { ReplayOnboardingCompleted = true, GuidedSetupStep = null, RecordingEnabled = enabled };
            Assert.False(Recorder.TryBeginSetupReview(s, _ => false));
            Assert.Null(s.GuidedSetupStep);
            Assert.True(Recorder.TryBeginSetupReview(s, _ => true));
            Assert.Equal(Recorder.FirstSetupStep, s.GuidedSetupStep);
            s.GuidedSetupStep = 5;
            Assert.True(Recorder.TryBeginSetupReview(s, _ => throw new Exception("Resume must not write")));
            Assert.Equal(5, s.GuidedSetupStep);
            Assert.False(Recorder.TryFinishSetupReview(s, _ => true));
            s.GuidedSetupStep = 8;
            Assert.False(Recorder.TryFinishSetupReview(s, _ => false));
            Assert.Equal(8, s.GuidedSetupStep);
            Assert.True(Recorder.TryFinishSetupReview(s, _ => true));
            Assert.Null(s.GuidedSetupStep);
            Assert.True(s.ReplayOnboardingCompleted);
            Assert.Equal(enabled, s.RecordingEnabled);
        }
        Assert.False(Recorder.TryBeginSetupReview(new AppSettings { ReplayOnboardingCompleted = false }, _ => true));
    }

    [Fact]
    public void Recording_folder_change_preserves_old_library_source_and_rolls_back_failed_save()
    {
        string root = Path.Combine(Path.GetTempPath(), "folders-" + Guid.NewGuid().ToString("N")[..8]);
        string old = Path.Combine(root, "old"), next = Path.Combine(root, "new");
        Directory.CreateDirectory(old); Directory.CreateDirectory(next);
        try
        {
            var s = new AppSettings { ClipsFolder = old, AdditionalClipSources = [] };
            Assert.False(Recorder.TryChangeRecordingFolder(s, next, _ => false));
            Assert.Equal(old, s.ClipsFolder);
            Assert.Empty(s.AdditionalClipSources);
            Assert.True(Recorder.TryChangeRecordingFolder(s, next, _ => true));
            Assert.Equal(next, s.ClipsFolder);
            Assert.Equal([old], s.AdditionalClipSources);
            Assert.Empty(Directory.EnumerateFiles(next));
        }
        finally { Directory.Delete(root, true); }
    }
}
