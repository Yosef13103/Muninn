namespace QuickClip.Recording;

internal sealed record AudioSourcePlan(
    IReadOnlyList<EndpointTrack>? Endpoints,
    IReadOnlyList<Microphones.Input> Mics,
    bool SeparateMics,
    bool SplitChat,
    bool SplitMusic,
    int AudioTracks)
{
    internal static AudioSourcePlan Create(
        AppSettings settings,
        Func<IReadOnlyList<CaptureEngine.AudioDevice>> getMicrophones)
    {
        var endpoints = EndpointAudio.Plan(settings);
        if (endpoints is not null)
            return new(endpoints, [], false, false, false, endpoints.Count);

        IReadOnlyList<Microphones.Input> mics = settings.RecordMic
            ? Microphones.Plan(settings.MicDeviceIds, getMicrophones())
            : [];
        bool separateMics = settings.SeparateMicTracks && mics.Count > 1;
        bool splitChat = RecordingPresets.SplitChat(settings);
        bool splitMusic = RecordingPresets.SplitMusic(settings);
        int audioTracks = 1 + (splitChat ? 1 : 0) + (splitMusic ? 1 : 0)
            + (separateMics ? mics.Count : Math.Min(mics.Count, 1));

        return new(null, mics, separateMics, splitChat, splitMusic, audioTracks);
    }
}
