using Muninn.Recording;

namespace Muninn.Tests;

public sealed class AudioRoutingTransactionTests
{
    [Fact]
    public async Task Incompatible_audio_waits_for_clip_save_and_manual_recording_before_retiring_replay()
    {
        var saves = new ReplaySaveGate();
        int retired = 0;
        bool TryRestart(bool recording) => Recorder.TryRetireAudioLayout(saves, recording, () => retired++);
        var finish = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = saves.RunAsync<int>(() => finish.Task, CancellationToken.None);
        Assert.False(TryRestart(false));
        finish.SetResult(1);
        Assert.Equal(1, await pending);
        Assert.False(TryRestart(true));
        Assert.Equal(0, retired);
        Assert.True(TryRestart(false));
        Assert.Equal(1, retired);
    }

    [Fact]
    public void Idle_change_persists_without_starting_capture()
    {
        var s = new AppSettings();
        var requested = AudioRoutingPreferences.Read(s).Copy() with { Exact = true };
        int saves = 0;
        var result = Recorder.ApplyAudioRouting(s, requested, candidate =>
        {
            saves++;
            return s.TrySave(audioRouting: candidate);
        }, false, () => throw new InvalidOperationException("idle must not start capture"),
            () => throw new InvalidOperationException("must not stop"));
        Assert.Equal(AudioRoutingApplyResult.SavedDeferred, result);
        Assert.True(s.UseAudioEndpoints);
        Assert.Equal(1, saves);
        Assert.True(AudioRoutingPreferences.Read(AppSettings.Parse(s.ToJson())).Equivalent(requested));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Active_changes_persist_before_replacing_inputs_even_if_some_tracks_are_pending(bool pending)
    {
        var s = new AppSettings { UseAudioEndpoints = false };
        var requested = AudioRoutingPreferences.Read(s) with { Exact = true };
        var calls = new List<string>();
        var expected = pending ? AudioRoutingApplyResult.SavedPendingLayout : AudioRoutingApplyResult.SavedWithoutRestart;
        var result = Recorder.ApplyAudioRouting(s, requested,
            candidate => { calls.Add("save"); return s.TrySave(audioRouting: candidate); },
            true, () => { Assert.True(s.UseAudioEndpoints); calls.Add("replace"); return expected; },
            () => throw new InvalidOperationException("must not stop"));
        Assert.Equal(expected, result);
        Assert.Equal(["save", "replace"], calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unchanged_or_failed_save_does_not_change_sources(bool change)
    {
        var s = new AppSettings { UseAudioEndpoints = false };
        var requested = AudioRoutingPreferences.Read(s).Copy() with { Exact = change };
        int saves = 0;
        var result = Recorder.ApplyAudioRouting(s, requested, _ => { saves++; return false; }, true,
            () => throw new InvalidOperationException("must not replace"),
            () => throw new InvalidOperationException("must not stop"));
        Assert.Equal(change ? AudioRoutingApplyResult.Rejected : AudioRoutingApplyResult.Unchanged, result);
        Assert.Equal(change ? 1 : 0, saves);
        Assert.False(s.UseAudioEndpoints);
    }

    [Fact]
    public void Live_meters_keep_stream_order_across_reorder_and_replacement()
    {
        var s = new AppSettings { UseAudioEndpoints = true, EndpointTracks = [
            new(EndpointFlow.Playback, "a", "Game"), new(EndpointFlow.Playback, "b", "Chat")] };
        var output = AudioSourcePlan.Create(s, () => []);
        s.EndpointTracks = [new(EndpointFlow.Playback, "b", "Chat"), new(EndpointFlow.Playback, "c", "Game")];
        var mapped = Recorder.MapLiveLanes(output, AudioSourcePlan.Create(s, () => []));
        Assert.Equal(["c", "b"], mapped.Select(l => l.DeviceId));
    }

    [Fact]
    public void Different_solo_app_with_same_name_cannot_inherit_a_live_meter()
    {
        static AudioSourcePlan Solo(string key) => AudioSourcePlan.ForApps(new AppAudioSelection(true)
            { Mixer = new(true, [new(key, "Player", "Solo")]) });
        var lanes = Recorder.MapLiveLanes(Solo("first"), Solo("second"));
        Assert.True(lanes[0].Enabled);
        Assert.False(lanes[1].Enabled);
        Assert.Equal("muninn:mixer:solo:first", lanes[1].DeviceId);
    }

    [System.Runtime.InteropServices.DllImport("ReplayStopFixture.dll", ExactSpelling = true)]
    private static extern int qc_test_audio_replace_v1();

    [Fact]
    public void Native_audio_replacement_keeps_replay_packet_and_session()
    {
        CaptureEngine.Initialize(); // Resolve FFmpeg dependencies even when this fixture runs first.
        Assert.Equal(1, qc_test_audio_replace_v1());
    }

    [Fact]
    public void Mix_weight_and_dormant_settings_save_without_discarding_active_replay()
    {
        var s = new AppSettings { UseAudioEndpoints = true, EndpointTracks = [
            new(EndpointFlow.Playback, "render-a", "Game"), new(EndpointFlow.Playback, "render-b", "Disabled", false)] };
        var draft = AudioRoutingPreferences.Read(s).Copy() with { RecordMic = !s.RecordMic };
        draft.Tracks[0] = draft.Tracks[0] with { DefaultMixPercent = 65 };
        draft.Tracks[1] = draft.Tracks[1] with { Label = "Still disabled" };
        var result = Recorder.ApplyAudioRouting(s, draft, candidate => s.TrySave(audioRouting: candidate),
            true, () => throw new InvalidOperationException("must not restart"),
            () => throw new InvalidOperationException("must not stop"));
        Assert.Equal(AudioRoutingApplyResult.SavedWithoutRestart, result);
        Assert.Equal(65, s.EndpointTracks[0].DefaultMixPercent);
        Assert.Equal("Still disabled", s.EndpointTracks[1].Label);
    }

}
