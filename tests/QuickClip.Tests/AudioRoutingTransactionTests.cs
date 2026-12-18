using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class AudioRoutingTransactionTests
{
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
        }, false, false, () => throw new InvalidOperationException("idle must not start capture"),
            () => throw new InvalidOperationException("must not stop"));
        Assert.Equal(AudioRoutingApplyResult.SavedDeferred, result);
        Assert.True(s.UseAudioEndpoints);
        Assert.Equal(1, saves);
        Assert.True(AudioRoutingPreferences.Read(AppSettings.Parse(s.ToJson())).Equivalent(requested));
    }

    [Fact]
    public void Active_change_restarts_only_after_successful_persistence()
    {
        var s = new AppSettings();
        var requested = AudioRoutingPreferences.Read(s).Copy() with { Exact = true };
        var calls = new List<string>();
        var result = Recorder.ApplyAudioRouting(s, requested, candidate =>
        {
            calls.Add("save"); return s.TrySave(audioRouting: candidate);
        }, true, false, () =>
        {
            Assert.True(s.UseAudioEndpoints); calls.Add("restart"); return true;
        }, () => throw new InvalidOperationException("must not stop"));
        Assert.Equal(AudioRoutingApplyResult.Saved, result);
        Assert.Equal(["save", "restart"], calls);
    }

    [Theory]
    [InlineData(true, (int)AudioRoutingApplyResult.Restored)]
    [InlineData(false, (int)AudioRoutingApplyResult.RestoredRecorderUnavailable)]
    public void Failed_restart_restores_previous_preferences_and_attempts_previous_graph(bool oldAvailable, int expected)
    {
        var s = new AppSettings { RecordMic = true, MicDeviceIds = ["mic-a"] };
        var before = AudioRoutingPreferences.Read(s).Copy();
        var requested = before.Copy() with { Exact = true };
        requested.Tracks.Add(new(EndpointFlow.Playback, "render-a", "Game"));
        var calls = new List<string>();
        var result = Recorder.ApplyAudioRouting(s, requested, candidate =>
        {
            calls.Add(candidate.Exact ? "save-new" : "save-old");
            return s.TrySave(audioRouting: candidate);
        }, true, false, () =>
        {
            calls.Add(s.UseAudioEndpoints ? "start-new" : "start-old");
            return !s.UseAudioEndpoints && oldAvailable;
        }, () => throw new InvalidOperationException("restore was persisted"));
        Assert.Equal((AudioRoutingApplyResult)expected, result);
        Assert.Equal(["save-new", "start-new", "save-old", "start-old"], calls);
        Assert.True(before.Equivalent(AudioRoutingPreferences.Read(s)));
    }

    [Fact]
    public void Failed_restore_persistence_stops_recording_instead_of_claiming_rollback()
    {
        var s = new AppSettings();
        var requested = AudioRoutingPreferences.Read(s).Copy() with { Exact = true };
        int attempts = 0, stops = 0;
        var result = Recorder.ApplyAudioRouting(s, requested, candidate =>
            candidate.Exact && s.TrySave(audioRouting: candidate),
            true, false, () => { attempts++; return false; }, () => stops++);
        Assert.Equal(AudioRoutingApplyResult.RestoreSaveFailed, result);
        Assert.Equal(1, attempts);
        Assert.Equal(1, stops);
        Assert.True(s.UseAudioEndpoints);
    }

    [Theory]
    [InlineData(false, false, (int)AudioRoutingApplyResult.Unchanged)]
    [InlineData(true, true, (int)AudioRoutingApplyResult.Rejected)]
    [InlineData(true, false, (int)AudioRoutingApplyResult.Rejected)]
    public void Unchanged_or_failed_save_does_not_restart(bool change, bool companion, int expected)
    {
        var s = new AppSettings { UseAudioEndpoints = false };
        var requested = AudioRoutingPreferences.Read(s).Copy() with { Exact = change };
        int saves = 0;
        var result = Recorder.ApplyAudioRouting(s, requested, _ => { saves++; return false; }, true, companion,
            () => throw new InvalidOperationException("must not restart"),
            () => throw new InvalidOperationException("must not stop"));
        Assert.Equal((AudioRoutingApplyResult)expected, result);
        Assert.Equal((AudioRoutingApplyResult)expected == AudioRoutingApplyResult.Rejected ? 1 : 0, saves);
        Assert.False(s.UseAudioEndpoints);
    }

    [Theory]
    [InlineData(false, (int)AudioRoutingApplyResult.Saved)]
    [InlineData(true, (int)AudioRoutingApplyResult.WaitingForSource)]
    public void Active_graph_change_saves_before_one_automatic_restart(bool discord, int expected)
    {
        var s = new AppSettings { UseAudioEndpoints = false };
        var requested = AudioRoutingPreferences.Read(s).Copy() with { Exact = true };
        int attempts = 0;
        var result = Recorder.ApplyAudioRouting(s, requested, value => s.TrySave(audioRouting: value),
            true, discord, () => { Assert.True(s.UseAudioEndpoints); attempts++; return true; },
            () => throw new InvalidOperationException("must not stop"));
        Assert.Equal((AudioRoutingApplyResult)expected, result);
        Assert.Equal(1, attempts);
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
            true, true, () => throw new InvalidOperationException("must not restart"),
            () => throw new InvalidOperationException("must not stop"));
        Assert.Equal(AudioRoutingApplyResult.SavedWithoutRestart, result);
        Assert.Equal(65, s.EndpointTracks[0].DefaultMixPercent);
        Assert.Equal("Still disabled", s.EndpointTracks[1].Label);
    }

}
