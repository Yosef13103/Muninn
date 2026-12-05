using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class AudioSourcePlanTests
{
    [Fact]
    public void Simple_mode_with_mic_off_only_plans_desktop()
    {
        var settings = new AppSettings
        {
            UseAudioEndpoints = false,
            RecordMic = false,
            SeparateMicTracks = true,
            MicDeviceIds = ["", "mic-a"],
            EndpointTracks = [new(EndpointFlow.Playback, "render-a", "Game", DefaultMixPercent: 75)]
        };
        var before = AudioRoutingPreferences.Read(settings).Copy();

        var plan = AudioSourcePlan.Create(settings, UnexpectedMicrophoneRequest);

        Assert.Null(plan.Endpoints);
        Assert.Empty(plan.Mics);
        Assert.False(plan.SeparateMics);
        Assert.False(plan.SplitChat);
        Assert.False(plan.SplitMusic);
        Assert.Equal(1, plan.AudioTracks);
        Assert.True(before.Equivalent(AudioRoutingPreferences.Read(settings)));
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 3)]
    public void Simple_mode_keeps_default_alias_and_explicit_selection_when_they_collide(
        bool separateMics, int expectedAudioTracks)
    {
        var settings = new AppSettings
        {
            UseAudioEndpoints = false,
            RecordMic = true,
            SeparateMicTracks = separateMics,
            MicDeviceIds = ["", "MIC-A"]
        };
        int microphoneRequests = 0;

        var plan = AudioSourcePlan.Create(settings, () =>
        {
            microphoneRequests++;
            return
            [
                new CaptureEngine.AudioDevice
                {
                    Id = "mic-a",
                    Name = "Microphone (Yeti)",
                    IsDefault = 1
                }
            ];
        });

        Assert.Equal(1, microphoneRequests);
        Assert.Null(plan.Endpoints);
        Assert.Collection(plan.Mics,
            mic => Assert.Equal(new Microphones.Input("", "Mic 1"), mic),
            mic => Assert.Equal(new Microphones.Input("MIC-A", "Mic (Yeti)"), mic));
        Assert.Equal(separateMics, plan.SeparateMics);
        Assert.Equal(expectedAudioTracks, plan.AudioTracks);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 3)]
    public void Simple_mode_retains_missing_explicit_mics_without_adding_a_mix_track(
        bool separateMics, int expectedAudioTracks)
    {
        var settings = new AppSettings
        {
            UseAudioEndpoints = false,
            RecordMic = true,
            SeparateMicTracks = separateMics,
            MicDeviceIds = ["missing-a", "missing-b"]
        };

        var plan = AudioSourcePlan.Create(settings, () => []);

        Assert.Null(plan.Endpoints);
        Assert.Collection(plan.Mics,
            mic => Assert.Equal(new Microphones.Input("missing-a", "Mic 1"), mic),
            mic => Assert.Equal(new Microphones.Input("missing-b", "Mic 2"), mic));
        Assert.Equal(separateMics, plan.SeparateMics);
        Assert.Equal(expectedAudioTracks, plan.AudioTracks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Exact_mode_with_no_enabled_endpoints_plans_video_only(bool includeDisabledTrack)
    {
        var settings = new AppSettings
        {
            UseAudioEndpoints = true,
            RecordMic = true,
            SeparateMicTracks = true,
            MicDeviceIds = ["", "mic-a"],
            EndpointTracks = []
        };
        if (includeDisabledTrack)
            settings.EndpointTracks.Add(new(EndpointFlow.Playback, "render-a", "Disabled", false));

        var plan = AudioSourcePlan.Create(settings, UnexpectedMicrophoneRequest);

        Assert.NotNull(plan.Endpoints);
        Assert.Empty(plan.Endpoints!);
        Assert.Empty(plan.Mics);
        Assert.False(plan.SeparateMics);
        Assert.False(plan.SplitChat);
        Assert.False(plan.SplitMusic);
        Assert.Equal(0, plan.AudioTracks);
    }

    [Fact]
    public void Exact_mode_uses_normalized_endpoint_titles_and_preserves_saved_preferences()
    {
        var settings = new AppSettings
        {
            UseAudioEndpoints = true,
            RecordMic = true,
            SeparateMicTracks = true,
            MicDeviceIds = ["", "mic-a"],
            EndpointTracks =
            [
                new(EndpointFlow.Playback, "render-disabled", "Game", false, 25),
                new(EndpointFlow.Playback, "render-a", " \tGame\n ", DefaultMixPercent: 75),
                new(EndpointFlow.Microphone, "mic-b", "game", DefaultMixPercent: 150),
                new(EndpointFlow.Microphone, "mic-c", "\r\n")
            ]
        };
        var before = AudioRoutingPreferences.Read(settings).Copy();

        var plan = AudioSourcePlan.Create(settings, UnexpectedMicrophoneRequest);

        Assert.NotNull(plan.Endpoints);
        Assert.Collection(plan.Endpoints!,
            track => Assert.Equal(new EndpointTrack(EndpointFlow.Playback, "render-a", "Game", DefaultMixPercent: 75), track),
            track => Assert.Equal(new EndpointTrack(EndpointFlow.Microphone, "mic-b", "game (2)", DefaultMixPercent: 150), track),
            track => Assert.Equal(new EndpointTrack(EndpointFlow.Microphone, "mic-c", "Mic"), track));
        Assert.Empty(plan.Mics);
        Assert.False(plan.SeparateMics);
        Assert.False(plan.SplitChat);
        Assert.False(plan.SplitMusic);
        Assert.Equal(3, plan.AudioTracks);
        Assert.True(before.Equivalent(AudioRoutingPreferences.Read(settings)));
    }

    [Fact]
    public void Exact_route_keeps_missing_chat_lane_and_stem_gains_across_inventory_and_preference_changes()
    {
        var settings = AppSettings.Parse(new AppSettings
        {
            UseAudioEndpoints = true,
            RecordMic = true,
            MicDeviceIds = [""],
            EndpointTracks =
            [
                new(EndpointFlow.Playback, "render-game", "Game", DefaultMixPercent: 125),
                new(EndpointFlow.Microphone, "capture-voice", "Mic", DefaultMixPercent: 0),
                new(EndpointFlow.Playback, "render-chat", "Chat", DefaultMixPercent: 40)
            ]
        }.ToJson());
        var plan = AudioSourcePlan.Create(settings, UnexpectedMicrophoneRequest);
        var tracks = Assert.IsAssignableFrom<IReadOnlyList<EndpointTrack>>(plan.Endpoints);
        AudioEndpoint[] inventory =
        [
            new(EndpointFlow.Playback, "render-default", "Chat", true),
            new(EndpointFlow.Microphone, "render-chat", "Chat", false),
            new(EndpointFlow.Microphone, "capture-voice", "Mic", false),
            new(EndpointFlow.Playback, "RENDER-GAME", "Game", false)
        ];
        Assert.Equal(3, plan.AudioTracks);
        Assert.Empty(plan.Mics);
        Assert.Equal("RENDER-GAME", EndpointAudio.FindEndpoint(tracks[0], inventory)?.Id);
        Assert.Equal("capture-voice", EndpointAudio.FindEndpoint(tracks[1], inventory)?.Id);
        Assert.Null(EndpointAudio.FindEndpoint(tracks[2], inventory));
        AudioEndpoint restored = new(EndpointFlow.Playback, "render-chat", "Chat (reconnected)", false);
        Assert.Same(restored, EndpointAudio.FindEndpoint(tracks[2], [.. inventory, restored]));

        EndpointStatus missing = new(2, EndpointFlow.Playback, EndpointStage.EndpointLookup,
            unchecked((int)0x88890004), 0, 0, 0, 0, null, null);
        EndpointStatus streaming = missing with
        {
            Stage = EndpointStage.Streaming, HResult = 0, CaptureRate = 48000, PacketCount = 1
        };
        Assert.Equal(missing, EndpointAudio.RunningLanes(tracks, [missing])[2].Status);
        var recovered = EndpointAudio.RunningLanes(tracks, [streaming]);
        Assert.Equal(streaming, recovered[2].Status);
        Assert.Equal(["Game", "Mic", "Chat"], recovered.Select(lane => lane.Track.Label));

        var preferences = EndpointAudio.MoveWithinFlow(settings.EndpointTracks, tracks[2], tracks[0], after: false);
        preferences[0] = preferences[0] with { Label = "Discord", DefaultMixPercent = 55 };
        var mix = RecordingAudioMix.Capture(tracks, preferences)!;
        Assert.Equal([0, 1, 2], mix.Select(level => level.Ordinal));
        Assert.Equal(["Game", "Mic", "Chat"], mix.Select(level => level.StreamTitle));
        Assert.Equal([125, 0, 55], mix.Select(level => level.Percent));
    }

    private static IReadOnlyList<CaptureEngine.AudioDevice> UnexpectedMicrophoneRequest() =>
        throw new InvalidOperationException("Microphone enumeration was not expected.");
}
