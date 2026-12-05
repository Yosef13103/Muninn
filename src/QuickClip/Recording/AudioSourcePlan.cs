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
            ? PlanLegacyMicrophones(settings.MicDeviceIds, getMicrophones())
            : [];
        bool separateMics = settings.SeparateMicTracks && mics.Count > 1;
        bool splitChat = RecordingPresets.SplitChat(settings);
        bool splitMusic = RecordingPresets.SplitMusic(settings);
        int audioTracks = 1 + (splitChat ? 1 : 0) + (splitMusic ? 1 : 0)
            + (separateMics ? mics.Count : Math.Min(mics.Count, 1));

        return new(null, mics, separateMics, splitChat, splitMusic, audioTracks);
    }

    private static IReadOnlyList<Microphones.Input> PlanLegacyMicrophones(
        IReadOnlyList<string> selections, IReadOnlyList<CaptureEngine.AudioDevice> devices)
    {
        if (!selections.Contains("")) return Microphones.Plan(selections, devices);

        // Native capture reserves explicit IDs when resolving the default alias. Keep both
        // slots, and give the reserved device's name to the explicit track.
        var explicitIds = new HashSet<string>(selections, StringComparer.OrdinalIgnoreCase);
        if (devices.Any(device => device.IsDefault != 0 && explicitIds.Contains(device.Id)))
        {
            devices = devices.Select(device =>
            {
                if (explicitIds.Contains(device.Id)) device.IsDefault = 0;
                return device;
            }).ToArray();
        }
        return Microphones.Plan(selections, devices);
    }
}
