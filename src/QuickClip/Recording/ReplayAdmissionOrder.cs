using QuickClip.Gallery;
using QuickClip.Media;

namespace QuickClip.Recording;

/// <summary>The cheap, ordered queue operations a recorder may perform while holding its gate.</summary>
internal interface IReplayAdmissionQueue
{
    long Version { get; }
    void SavedStandard(Guid session, MediaSource media, ClipDetails details,
        ReplayOverlapMode mode, int limit, string root, long version, CancellationToken cancellation = default, bool desktop = false,
        Guid diagnosticId = default);
    void Break(Guid session, long version);
    void End(Guid session);
    void Abort(Guid session);
}

/// <summary>
/// Session-scoped ordering of recorder saves into the automatic replay queue. Every method is
/// called under the recorder gate and only enqueues; admission, indexing and merging run on the
/// queue worker. A session that never queued work (Separate default, no library index) never
/// touches the queue, and a session that ended can never enqueue again.
/// </summary>
internal sealed class ReplayAdmissionOrder(IReplayAdmissionQueue queue)
{
    /// <summary>Settings and queue state captured at the accepted save boundary.</summary>
    internal sealed record Boundary(Guid Session, long Generation, ReplayOverlapMode Mode, int Limit,
        string Root, long Version, bool Indexed, bool Desktop = false)
    {
        internal Guid DiagnosticId { get; } = Guid.NewGuid();
        internal bool Combines => Indexed && Mode is ReplayOverlapMode.ExtendPrevious or ReplayOverlapMode.CombineAfterRecording;
    }

    private Guid _queued;
    private Guid _ended;

    internal static Boundary Capture(IReplayAdmissionQueue queue, Guid session, long generation,
        AppSettings settings, bool personal) =>
        new(session, generation, settings.OverlapMode, settings.MaximumCombinedReplaySeconds,
            settings.ClipsFolder, queue.Version, personal && settings.EnableLibraryIndex);

    internal Boundary Capture(Guid session, long generation, AppSettings settings, bool personal) =>
        Capture(queue, session, generation, settings, personal);

    /// <summary>
    /// A durable save with verified media and written metadata. <paramref name="active"/> is the
    /// caller's check, under the same gate, that the exact session/generation is still live and
    /// the source is still authorized. Returns whether SavedStandard was queued.
    /// </summary>
    internal bool Saved(Boundary boundary, bool active, MediaSource? media, ClipDetails? details)
    {
        if (!Live(boundary, active)) { Trace(boundary, "not-live"); return false; }
        if (media == null || details == null || !boundary.Combines ||
            details.RecordingSessionId != boundary.Session)
        {
            Trace(boundary, media == null ? "media-unverified" : details == null ? "metadata-unavailable" :
                !boundary.Indexed ? "index-disabled" : !boundary.Combines ? "mode-separate" : "session-mismatch");
            Refused(boundary, active);
            return false;
        }
        _queued = boundary.Session;
        // The durable save no longer honors its request token; the queue owns its own shutdown.
        queue.SavedStandard(boundary.Session, media, details, boundary.Mode, boundary.Limit,
            boundary.Root, boundary.Version, desktop: boundary.Desktop, diagnosticId: boundary.DiagnosticId);
        Trace(boundary, "queued");
        return true;
    }

    /// <summary>A failed, refused or cancelled accepted save breaks only its own live session.</summary>
    internal void Refused(Boundary boundary, bool active)
    {
        Trace(boundary, "accepted-save-not-admitted");
        if (Live(boundary, active) && _queued == boundary.Session)
            queue.Break(boundary.Session, boundary.Version);
    }

    private static void Trace(Boundary boundary, string reason) => Log.Structured(DiagnosticCategory.Library, "overlap",
        new { stage = "save-admission", reason, saveId = boundary.DiagnosticId, session = boundary.Session,
            graph = boundary.Generation, mode = boundary.Mode.ToString(), boundary.Limit, boundary.Indexed, boundary.Desktop });

    /// <summary>
    /// Called once the graph is invalidated. A successful stop ends the session (deferred groups may
    /// combine); an unsuccessful stop aborts it and discards pending and deferred groups.
    /// </summary>
    internal void Ended(Guid session, bool stopped)
    {
        if (session == Guid.Empty || _ended == session) return;
        _ended = session;
        if (_queued != session) return;
        _queued = Guid.Empty;
        if (stopped) queue.End(session);
        else queue.Abort(session);
    }

    private bool Live(Boundary boundary, bool active) =>
        active && boundary.Session != Guid.Empty && boundary.Session != _ended;
}
