namespace QuickClip.Recording;

internal sealed record AudioRoutingPreferences(bool Exact, bool RecordMic, bool SeparateMic, List<string> Mics, List<EndpointTrack> Tracks)
{
    internal static AudioRoutingPreferences Read(AppSettings settings) =>
        new(settings.UseAudioEndpoints, settings.RecordMic, settings.SeparateMicTracks, settings.MicDeviceIds ?? [], settings.EndpointTracks ?? []);

    internal AudioRoutingPreferences Copy() => this with { Mics = [.. Mics], Tracks = [.. Tracks] };

    internal bool Equivalent(AudioRoutingPreferences other) =>
        Exact == other.Exact && RecordMic == other.RecordMic && SeparateMic == other.SeparateMic &&
        Mics.SequenceEqual(other.Mics, StringComparer.OrdinalIgnoreCase) && Tracks.SequenceEqual(other.Tracks);

    // Mix defaults affect newly saved metadata, not captured stems. Dormant
    // mode preferences and disabled endpoints likewise need no graph restart.
    internal bool GraphEquivalent(AudioRoutingPreferences other)
    {
        if (Exact != other.Exact) return false;
        if (Exact)
            return Tracks.Where(t => t.Enabled).Select(t => t with { DefaultMixPercent = 100 })
                .SequenceEqual(other.Tracks.Where(t => t.Enabled).Select(t => t with { DefaultMixPercent = 100 }));
        return RecordMic == other.RecordMic &&
            (!RecordMic || SeparateMic == other.SeparateMic && Mics.SequenceEqual(other.Mics, StringComparer.OrdinalIgnoreCase));
    }

    internal void Write(AppSettings settings)
    {
        settings.UseAudioEndpoints = Exact;
        settings.RecordMic = RecordMic;
        settings.SeparateMicTracks = SeparateMic;
        settings.MicDeviceIds = Mics;
        settings.EndpointTracks = Tracks;
    }

    internal static bool Valid(AudioRoutingPreferences value) =>
        value.Mics.All(id => id != null && !id.Contains('\0')) &&
        value.Mics.Distinct(StringComparer.OrdinalIgnoreCase).Count() == value.Mics.Count &&
        EndpointAudio.Normalize(value.Tracks).SequenceEqual(value.Tracks);
}
