namespace Muninn.Recording;

// One status read of the running graph. A null generation means no exact graph is running.
internal sealed record AudioGraphReading(long? Generation, RunningEndpointLane[] Lanes)
{
    internal AppAudioSelection? AppAudio { get; init; }
}

// A null HResult means a successful device list did not contain the endpoint.
internal sealed record AudioRouteWarning(EndpointFlow Flow, string DeviceId, EndpointStage? Stage, int? HResult)
{
    internal bool Busy => HResult == unchecked((int)0x8889000A); // AUDCLNT_E_DEVICE_IN_USE

    internal string Message => HResult is not int result ? "Not found in the last device list."
        : Busy ? "In use by another app (0x8889000A)."
        : Stage == EndpointStage.EndpointLookup && result == unchecked((int)0x80070490) ? "Device not found (0x80070490)."
        : Stage == EndpointStage.EndpointLookup && result == unchecked((int)0x88890004) ? "Device unavailable (0x88890004)."
        : $"Capture failed at {Stage} (0x{result:X8}).";
}

// Read-only view of confirmed failures on selected exact sources. It opens nothing and changes no routing.
internal sealed class AudioRouteWarnings
{
    private readonly Dictionary<(EndpointFlow, string), EndpointStatus> failures = [];
    private readonly HashSet<(EndpointFlow, string)> missing = [];
    private readonly HashSet<(EndpointFlow, string)> streaming = [];
    private AudioRoutingPreferences? selected;
    private long? generation;
    private long retiredThrough = long.MinValue;
    internal long Revision { get; private set; }

    // While idle there is no retrying lane to corroborate an older listing.
    internal void InventoryFailed()
    {
        if (generation == null) missing.Clear();
    }

    private static (EndpointFlow, string) Key(EndpointTrack track) => (track.Flow, track.DeviceId.ToUpperInvariant());

    // A null reading, or a lane without status, says nothing new: the last verified result stands.
    private void Observe(AudioRoutingPreferences selection, AudioGraphReading? reading)
    {
        if (reading?.Generation == null) return;
        foreach (var lane in reading.Lanes)
        {
            if (!lane.Track.Enabled || lane.Status is not { } status) continue;
            if (!selection.Tracks.Any(t => t.Enabled &&
                EndpointAudio.SameDevice(t.Flow, t.DeviceId, lane.Track.Flow, lane.Track.DeviceId))) continue;
            var key = Key(lane.Track);
            streaming.Remove(key);
            if (status.Stage == EndpointStage.Pending) continue;
            if (status.HResult < 0)
            {
                failures[key] = status;
            }
            else if (status.Stage == EndpointStage.Streaming)
            {
                // Silence and missing packets are not failures.
                failures.Remove(key);
                missing.Remove(key);
                streaming.Add(key);
            }
        }
    }

    // Supply inventory only once, when a fresh listing succeeds. Never replay a cached absence
    // after a graph restart or a subsequent successful stream.
    internal IReadOnlyList<AudioRouteWarning> Project(AudioRoutingPreferences selection,
        IReadOnlyList<AudioEndpoint>? inventory, AudioGraphReading? reading = null)
    {
        bool changed = selected == null || !selected.GraphEquivalent(selection);
        // Recorder generations increase across starts and stops. A changed route cannot borrow
        // even an overlapping lane from the previous graph while its replacement starts.
        if (changed && generation is long old)
        {
            retiredThrough = old;
            generation = null;
        }
        if (reading?.Generation is long next && (next <= retiredThrough || next < generation)) reading = null;
        if (changed || (reading != null && generation != reading.Generation))
        {
            failures.Clear();
            missing.Clear();
            streaming.Clear();
            Revision++;
            if (changed) selected = selection.Copy();
        }
        if (reading != null)
        {
            if (generation is long previous && reading.Generation != previous) retiredThrough = previous;
            generation = reading.Generation;
        }
        if (!selection.Exact || selection.AppAudio.Enabled || reading?.AppAudio != null) return [];
        Observe(selection, reading);
        var result = new List<AudioRouteWarning>();
        foreach (var track in selection.Tracks.Where(t => t.Enabled))
        {
            var key = Key(track);
            if (inventory != null)
            {
                if (!streaming.Contains(key) && EndpointAudio.FindEndpoint(track, inventory) == null)
                    missing.Add(key);
                else missing.Remove(key);
            }
            if (failures.TryGetValue(key, out var failed))
                result.Add(new(track.Flow, track.DeviceId, failed.Stage, failed.HResult));
            else if (missing.Contains(key))
                result.Add(new(track.Flow, track.DeviceId, null, null));
        }
        return result;
    }
}
