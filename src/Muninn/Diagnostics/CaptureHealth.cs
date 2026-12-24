using Muninn.Recording;

namespace Muninn;

internal readonly record struct AudioCaptureHealth(long Revision, int OutputTracks, bool SplitChat,
    bool InputsMuted, bool LayoutPending, string[] LaneRoles);

// Observations for the existing opt-in sampler only. Never initiate a probe,
// decide whether capture is permitted, or retain a recorder snapshot here.
internal readonly record struct CaptureHealth(string Picture, long? DroppedSinceSample, string DiscordWindow)
{
    // Expose only our own fixed roles. Mixer keys may include executable names.
    internal static string Role(EndpointTrack lane) => lane switch
    {
        { Enabled: false } => "disabled",
        { Flow: EndpointFlow.Microphone } => "microphone",
        { DeviceId: "muninn:app:game" } => "game",
        { DeviceId: "muninn:app:chat" } => "chat",
        { DeviceId: "muninn:app:music" } => "music",
        _ => "playback"
    };

    internal static string DiscordGate(int? gate) => gate switch
    {
        1 => "higher-priority-source",
        2 => "awaiting-probe",
        3 => "awaiting-call-evidence",
        4 => "window-or-policy-ineligible",
        5 => "retry-backoff",
        6 => "starting",
        7 => "capturing",
        8 => "display-denied",
        9 => "awaiting-drawable-window",
        _ => "unavailable"
    };

    internal static string AudioInput(EndpointStatus lane) => lane switch
    {
        { HResult: < 0 } => "error",
        { Stage: EndpointStage.Complete } => "complete",
        { PacketCount: 0 } => "no-packets-yet",
        { MillisecondsSincePacket: null or < 0 } => "age-unknown",
        { MillisecondsSincePacket: >= 2000 } => "no-recent-packet",
        _ => "recent-packet"
    };

    internal static string PictureStatus(RecorderDiagnosticsSnapshot row) => row switch
    {
        { Busy: true } => "busy",
        { State: null } => "unavailable",
        { State.Running: false } => "inactive",
        { State.AwaitingFrames: true } => "awaiting-frames",
        { Position: null } => "unavailable",
        { Position.Sequence: > 0 } => "recent-marker",
        { ReplayMemory.VideoPackets: > 0 } => "retained-without-recent-marker",
        { ReplayMemory.VideoPackets: 0 } => "no-buffered-video",
        _ => "no-recent-marker"
    };
}

internal struct CaptureHealthSampler
{
    private Guid session;
    private long generation;
    private long? previousDrops;

    internal CaptureHealth Observe(RecorderDiagnosticsSnapshot row)
    {
        long? delta = null;
        if (!row.Busy && row.State is { Running: true } && row.RecordingSession is { } id &&
            id != Guid.Empty && row.GraphGeneration is long graph &&
            row.Stats is { Running: not 0, DroppedFrames: >= 0 } stats)
        {
            if (session == id && generation == graph && previousDrops is long last && stats.DroppedFrames >= last)
                delta = stats.DroppedFrames - last;
            session = id;
            generation = graph;
            previousDrops = stats.DroppedFrames;
        }
        else this = default;

        return new(CaptureHealth.PictureStatus(row), delta,
            CaptureHealth.DiscordGate(row.Busy || row.State == null ? null : row.LastDiscordGate));
    }
}
