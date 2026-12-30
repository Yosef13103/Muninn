using System.Runtime.InteropServices;
using Muninn.Recording;

namespace Muninn.Tests;

public sealed class AppAudioRoutingTests
{
    // No process enumeration, devices or real engine. These PIDs cannot identify test targets.
    private static readonly AppAudioProcess Game = new(int.MaxValue, 123, "game");
    private static readonly AppAudioProcess Chat = new(int.MaxValue - 1, 456, "chat");
    private static readonly AppAudioProcess Music = new(int.MaxValue - 2, 789, "music");

    private static AppSettings Settings() => new()
    {
        UseAudioEndpoints = true,
        RecordMic = true,
        MicDeviceIds = ["old-mic"],
        EndpointTracks = [new(EndpointFlow.Playback, "old-desktop", "Sonar"), new(EndpointFlow.Microphone, "old-mic", "Mic")],
        AppAudio = new(true, Game, Chat, Music, "mic")
    };

    [Fact]
    public void Inclusion_is_stamped_and_ordered_without_desktop_or_legacy_mics()
    {
        var settings = Settings();
        var plan = AudioSourcePlan.Create(settings, () => throw new InvalidOperationException());
        Assert.Equal(settings.AppAudio, plan.Apps);
        Assert.Empty(plan.Mics);
        Assert.False(plan.SplitChat || plan.SplitMusic || plan.SeparateMics);
        Assert.Equal(4, RecordingPresets.AudioTrackCount(settings));
        Assert.Equal(4, plan.AudioTracks);
        Assert.Equal(new EndpointTrack(EndpointFlow.Microphone, "mic", "Microphone"), Assert.Single(plan.Endpoints!));
        Assert.Equal(["Game", "Chat", "Music", "Microphone"], plan.Lanes!.Select(t => t.Label));
        Assert.Equal(16, Marshal.SizeOf<CaptureEngine.AppSourceV1>());
        Assert.Equal(new CaptureEngine.AppSourceV1[] { new(1, (uint)Game.Pid, 123), new(2, (uint)Chat.Pid, 456),
            new(3, (uint)Music.Pid, 789) }, CaptureEngine.AppSources(settings.AppAudio));
    }

    [Fact]
    public void A_single_chat_app_never_selects_the_first_role_or_any_endpoint()
    {
        var settings = Settings();
        settings.UseAudioEndpoints = false;
        settings.AppAudio = new(true, Chat: Chat);
        var plan = AudioSourcePlan.Create(settings, () => throw new InvalidOperationException());
        Assert.Empty(plan.Endpoints!);
        Assert.Equal("Chat", Assert.Single(plan.Lanes!).Label);
        Assert.Equal(1, plan.AudioTracks);
        Assert.Equal(2u, Assert.Single(CaptureEngine.AppSources(settings.AppAudio)).Role);
        Assert.Empty(new AudioRouteWarnings().Project(AudioRoutingPreferences.Read(Settings()), []));
    }

    [Fact]
    public void Stale_app_or_endpoint_substitution_is_refused_before_native_call()
    {
        var plan = Settings().AppAudio;
        CaptureEngine.StartResult TryStart(IReadOnlyList<EndpointTrack>? endpoints) =>
            CaptureEngine.StartWithStatus("fixture", "16:9", 30, 1280, 720, "test", 1000, 128, 30, false,
                false, false, [], false, endpoints, default, "display", null, null, appAudio: plan);
        Assert.NotNull(TryStart(null).Error);
        Assert.NotNull(TryStart([new(EndpointFlow.Playback, "desktop", "Playback")]).Error);
        Assert.NotNull(TryStart(AudioSourcePlan.ForApps(plan).Endpoints).Error);
    }

    [Fact]
    public void Explicit_clear_serializes_as_silence_and_never_as_desktop()
    {
        var s = new AppSettings { AppAudio = new(true) { AllowEmpty = true } };
        var restored = AppSettings.Parse(s.ToJson());
        Assert.True(restored.AppAudio.IsCurrent());
        var plan = AudioSourcePlan.Create(restored, () => throw new InvalidOperationException());
        Assert.Empty(plan.Endpoints!);
        Assert.Equal(0, plan.AudioTracks);
        Assert.True(plan.Apps!.Empty);
    }

    [Fact]
    public void Empty_duplicate_and_unstamped_plans_cannot_be_applied()
    {
        foreach (var selection in new AppAudioSelection[] { new(true), new(true, Game, Game),
            new(true, Game with { Started = 0 }), new(true, Game, MicrophoneId: "") })
        {
            var settings = new AppSettings();
            var request = AudioRoutingPreferences.Read(settings) with { AppAudio = selection };
            Assert.Empty(CaptureEngine.AppSources(selection));
            Assert.Equal(AudioRoutingApplyResult.Rejected, Recorder.ApplyAudioRouting(settings, request,
                _ => throw new InvalidOperationException(), true, () => throw new InvalidOperationException(),
                () => throw new InvalidOperationException()));
        }
    }

    [Fact]
    public void Unconfirmed_revocation_never_restores_desktop()
    {
        var settings = Settings();
        settings.AppAudio = new();
        var before = AudioRoutingPreferences.Read(settings);
        var request = before with { AppAudio = new(true, Game) };
        int saves = 0, stops = 0, starts = 0;
        var result = Recorder.ApplyAudioRouting(settings, request,
            value => { saves++; value.Write(settings); return true; }, true,
            () => { starts++; throw new InvalidOperationException(); }, () => stops++, appAudioSupported: true);
        Assert.Equal(AudioRoutingApplyResult.AppUnavailable, result);
        Assert.Equal((1, 1, 1), (saves, starts, stops));
        Assert.True(request.Equivalent(AudioRoutingPreferences.Read(settings)));
        Assert.True(before.Tracks.SequenceEqual(settings.EndpointTracks));
    }

    [Fact]
    public void Unsupported_windows_blocks_saved_and_new_app_sources_without_widening_capture()
    {
        var settings = Settings();
        var saved = AudioRoutingPreferences.Read(settings).Copy();
        Assert.True(AudioRouting.RequiresUnavailableAppAudio(saved.AppAudio, false));
        Assert.False(AudioRouting.RequiresUnavailableAppAudio(saved.AppAudio, true));
        Assert.False(AudioRouting.RequiresUnavailableAppAudio(saved.AppAudio with { Enabled = false }, false));
        Assert.False(AudioRouting.RequiresUnavailableAppAudio(new(true) { AllowEmpty = true }, false));
        foreach (var selection in new[] { new AppAudioSelection(true, Chat), new AppAudioSelection(true) { Mixer = new(true) } })
        {
            Assert.Equal(AudioRoutingApplyResult.Rejected, Recorder.ApplyAudioRouting(settings,
                saved with { AppAudio = selection }, _ => throw new InvalidOperationException(), true,
                () => throw new InvalidOperationException(), () => throw new InvalidOperationException(),
                appAudioSupported: false));
            Assert.True(saved.Equivalent(AudioRoutingPreferences.Read(settings)));
        }
    }

    [Fact]
    public void New_incarnation_and_mic_require_a_fresh_epoch_but_dormant_settings_do_not()
    {
        var prefs = AudioRoutingPreferences.Read(Settings());
        Assert.True(prefs.GraphEquivalent(prefs with { Exact = false, RecordMic = false, Tracks = [] }));
        Assert.False(prefs.GraphEquivalent(prefs with { AppAudio = prefs.AppAudio with { Game = Game with { Started = 999 } } }));
        Assert.False(prefs.GraphEquivalent(prefs with { AppAudio = prefs.AppAudio with { MicrophoneId = null } }));
        Assert.False(prefs.GraphEquivalent(prefs with { AppAudio = new() }));
        Assert.True(prefs.Equivalent(prefs.Copy()));
    }
}
