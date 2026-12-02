using QuickClip.NativeUi;
using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class NativeAudioPreferencesTests
{
    [Fact]
    public void Exact_mode_reuses_existing_plan_and_preserves_dormant_microphones()
    {
        var settings = new AppSettings { RecordMic = true, MicDeviceIds = ["", "mic-a"], EndpointTracks = [
            new(EndpointFlow.Playback, "render-a", "Game"), new(EndpointFlow.Microphone, "mic-b", "Chat mic"),
            new(EndpointFlow.Playback, "render-b", "Disabled", false)] };
        var before = AudioRoutingPreferences.Read(settings);
        var draft = before.Copy() with { Exact = true };
        Assert.True(AudioRoutingPreferences.Valid(draft));
        Assert.Null(EndpointAudio.Plan(settings));
        Assert.True(NativeSettingCommit.TrySet(() => AudioRoutingPreferences.Read(settings), value => value.Write(settings),
            draft, () => true, AudioRoutingPreferences.Valid));
        var loaded = AppSettings.Parse(settings.ToJson());
        Assert.Equal(["render-a", "mic-b"], EndpointAudio.Plan(loaded)!.Select(t => t.DeviceId));
        Assert.Equal(["", "mic-a"], loaded.MicDeviceIds);
        Assert.True(loaded.RecordMic);
        draft = AudioRoutingPreferences.Read(loaded).Copy() with { Exact = false };
        draft.Write(loaded);
        Assert.Null(EndpointAudio.Plan(loaded));
        Assert.Equal(3, loaded.EndpointTracks.Count);
    }

    [Fact]
    public void Draft_does_not_mutate_saved_lists_and_failed_save_restores_both_modes()
    {
        var settings = new AppSettings { MicDeviceIds = [""], EndpointTracks = [new(EndpointFlow.Playback, "a", "Game")] };
        var before = AudioRoutingPreferences.Read(settings);
        var draft = before.Copy() with { Exact = true, RecordMic = true };
        draft.Mics.Add("mic");
        draft.Tracks.Clear();
        Assert.Single(settings.MicDeviceIds);
        Assert.Single(settings.EndpointTracks);
        Assert.False(NativeSettingCommit.TrySet(() => AudioRoutingPreferences.Read(settings), value => value.Write(settings),
            draft, () => false, AudioRoutingPreferences.Valid));
        Assert.Equal(before, AudioRoutingPreferences.Read(settings));
        Assert.True(before.Equivalent(before.Copy()));
        Assert.False(before.Equivalent(draft));
    }

    [Fact]
    public void Duplicate_endpoint_ids_and_microphones_rejected_before_write()
    {
        var settings = new AppSettings { MicDeviceIds = ["mic"], EndpointTracks = [new(EndpointFlow.Playback, "a", "Game")] };
        var before = AudioRoutingPreferences.Read(settings);
        var draft = before.Copy();
        draft.Tracks.Add(new(EndpointFlow.Microphone, "A", "Duplicate"));
        Assert.False(AudioRoutingPreferences.Valid(draft));
        draft = before.Copy();
        draft.Mics.Add("MIC");
        Assert.False(AudioRoutingPreferences.Valid(draft));
        Assert.False(NativeSettingCommit.TrySet(() => AudioRoutingPreferences.Read(settings), value => value.Write(settings),
            draft, () => throw new InvalidOperationException("must not save invalid routing"), AudioRoutingPreferences.Valid));
        Assert.Equal(before, AudioRoutingPreferences.Read(settings));
    }

    [Fact]
    public void Empty_exact_mode_is_explicit_video_only_not_default_audio()
    {
        var settings = new AppSettings();
        var draft = AudioRoutingPreferences.Read(settings).Copy() with { Exact = true, Tracks = [] };
        Assert.True(AudioRoutingPreferences.Valid(draft));
        draft.Write(settings);
        Assert.Empty(EndpointAudio.Plan(settings)!);
    }
    [Fact]
    public void Malformed_microphone_list_never_adds_an_implicit_default()
    {
        var loaded = AppSettings.Parse("""{"MicDeviceIds":null,"RecordMic":true}""");
        Assert.Empty(loaded.MicDeviceIds);
        loaded = AppSettings.Parse("""{"MicDeviceIds":["fixture-mic","FIXTURE-MIC",null,"",""]}""");
        Assert.Equal(["fixture-mic", ""], loaded.MicDeviceIds);
        Assert.Equal(["legacy-mic"], AppSettings.Parse("""{"MicDeviceId":"legacy-mic"}""").MicDeviceIds);
    }

}
