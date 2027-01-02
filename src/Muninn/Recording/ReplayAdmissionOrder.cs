using Muninn.Gallery;
using Muninn.Media;
using Muninn.Library;

namespace Muninn.Recording;

/// <summary>The cheap, ordered queue operations a recorder may perform while holding its gate.</summary>
internal interface IReplayAdmissionQueue
{
    long Version { get; }
    void SavedStandard(Guid session, MediaSource media, ClipDetails details,
        ReplayOverlapMode mode, int limit, string root, long version, CancellationToken cancellation = default, bool desktop = false,
        Guid diagnosticId = default, Task<MediaSource?>? placement = null, bool discord = false);
    void Break(Guid session, long version);
    void End(Guid session);
    void Abort(Guid session);
    void Advance(ReplayFrontier frontier);
    /// <summary>A saved clip that no later save can combine with.</summary>
    void Closed(Guid session, MediaSource media, Task<MediaSource?>? placement);
}

// Equality can still share the last video packet. The retained start must be strictly later.
internal readonly record struct ReplayFrontier(Guid Session, long Epoch, long RetainedStartUs, long NowUs = 0)
{
    // The combine limit is only passed once the newest captured frame is clearly beyond it,
    // so a save requested just before this sample still finds its group open.
    private const long LimitMarginUs = 2_000_000;

    /// <summary>
    /// True once no later save can combine with a group captured from <paramref name="firstUs"/> to
    /// <paramref name="lastUs"/>: the source restarted, the replay buffer has dropped its last moment,
    /// or its first moment is further back than a combined clip may reach. Capture time only.
    /// </summary>
    internal bool ClosesGroup(long epoch, long firstUs, long lastUs, int limitSeconds) =>
        Session != Guid.Empty && epoch > 0 && (Epoch > epoch || Epoch == epoch &&
            (RetainedStartUs >= 0 && lastUs < RetainedStartUs ||
             NowUs - firstUs > limitSeconds * 1_000_000L + LimitMarginUs));

}

/// <summary>
/// Session-scoped ordering of recorder saves into the automatic replay queue. Every method is
/// called under the recorder gate and only enqueues; admission, indexing and merging run on the
/// queue worker. A session that never queued work (Separate default, no library index) never
/// touches the queue. An ordinary stop drains exact, already completed snapshots
/// before End; no new or unregistered snapshot may enqueue after stopping.
/// </summary>
internal sealed class ReplayAdmissionOrder(IReplayAdmissionQueue queue)
{
    /// <summary>Settings and queue state captured at the accepted save boundary.</summary>
    internal sealed record Boundary(Guid Session, long Generation, ReplayOverlapMode Mode, int Limit,
        string Root, long Version, bool Indexed, bool Desktop = false)
    {
        internal (long Policy, int Disable, int Display) Permission { get; init; }
        internal bool Current(AppSettings settings) => Permission ==
            (settings.PublicationRevision, settings.RecordingDisableRevision, settings.ManualDesktopPolicyRevision) &&
            SavedRecordingFolders.Paths.Equals(settings.ClipsFolder, Root);
        internal int Topology { get; init; }
        internal bool Discord { get; init; }
        internal Guid DiagnosticId { get; } = Guid.NewGuid();
        internal bool Combines => Indexed && Mode == ReplayOverlapMode.CombineAfterRecording;
        // A staged save is followed to its archived file when it can join later saves (which needs its
        // packet proof) or when it never can, so that it closes on the final file.
        internal bool TracksPlacement(bool proof) => !Combines || proof;
    }

    private readonly HashSet<Guid> _queued = [];
    private ReplayFrontier? _frontier;
    // Generations increase monotonically. Keep only outstanding sessions, never a
    // tombstone per graph for the lifetime of the tray process.
    private long _closedThrough = -1;
    private readonly Dictionary<Guid, long> _generations = [];
    private readonly HashSet<Guid> _closing = [];
    private readonly Dictionary<Guid, HashSet<Guid>> _pending = [];

    internal void RegisterPending(Boundary boundary)
    {
        if (boundary.Session == Guid.Empty || boundary.Generation <= _closedThrough ||
            _closing.Contains(boundary.Session)) return;
        if (!_pending.TryGetValue(boundary.Session, out var ids))
            _pending.Add(boundary.Session, ids = []);
        ids.Add(boundary.DiagnosticId);
        _generations[boundary.Session] = boundary.Generation;
    }

    internal void SettlePending(Boundary boundary)
    {
        if (!_pending.TryGetValue(boundary.Session, out var ids) ||
            !ids.Remove(boundary.DiagnosticId) || ids.Count != 0) return;
        _pending.Remove(boundary.Session);
        if (_closing.Remove(boundary.Session)) Close(boundary.Session, stopped: true);
    }

    internal static Boundary Capture(IReplayAdmissionQueue queue, Guid session, long generation,
        AppSettings settings, bool personal) =>
        new(session, generation, settings.OverlapMode, settings.MaximumCombinedReplaySeconds,
            settings.ClipsFolder, queue.Version, personal && settings.EnableLibraryIndex)
        {
            Permission = (settings.PublicationRevision, settings.RecordingDisableRevision, settings.ManualDesktopPolicyRevision)
        };

    internal Boundary Capture(Guid session, long generation, AppSettings settings, bool personal) =>
        Capture(queue, session, generation, settings, personal);

    /// <summary>
    /// A durable save with verified media and written metadata. <paramref name="active"/> is the
    /// caller's check, under the same gate, that the exact session/generation is still live and
    /// the source is still authorized. Returns whether SavedStandard was queued.
    /// </summary>
    internal bool Saved(Boundary boundary, bool active, MediaSource? media, ClipDetails? details,
        Task<MediaSource?>? placement = null)
    {
        if (!Live(boundary, active)) { Trace(boundary, "not-live"); return false; }
        if (media == null || details == null || !boundary.Combines ||
            details.RecordingSessionId != boundary.Session)
        {
            // Saved with combining off: nothing will ever join it, so it is closed as soon as published.
            if (media != null && details != null && !boundary.Combines &&
                details.RecordingSessionId == boundary.Session)
                queue.Closed(boundary.Session, media, placement);
            Trace(boundary, media == null ? "media-unverified" : details == null ? "metadata-unavailable" :
                !boundary.Indexed ? "index-disabled" : !boundary.Combines ? "mode-separate" : "session-mismatch");
            Refused(boundary, active);
            return false;
        }
        _generations[boundary.Session] = boundary.Generation;
        _queued.Add(boundary.Session);
        // The durable save no longer honors its request token; the queue owns its own shutdown.
        queue.SavedStandard(boundary.Session, media, details, boundary.Mode, boundary.Limit,
            boundary.Root, boundary.Version, desktop: boundary.Desktop, diagnosticId: boundary.DiagnosticId, placement: placement,
            discord: boundary.Discord);
        Trace(boundary, "queued");
        return true;
    }

    // Called after the save gate confirms no accepted snapshot is still in flight.
    internal bool Advance(ReplayFrontier next)
    {
        if (next.Epoch <= 0 || next.RetainedStartUs < 0 || !_queued.Contains(next.Session) ||
            _closing.Contains(next.Session) || _pending.ContainsKey(next.Session) ||
            _frontier is { } prior && prior.Session == next.Session &&
                (prior.Epoch > next.Epoch || prior.Epoch == next.Epoch &&
                    (next.RetainedStartUs < prior.RetainedStartUs ||
                     next.RetainedStartUs == prior.RetainedStartUs && next.NowUs - prior.NowUs < 1_000_000)))
            return false;

        _frontier = next;
        queue.Advance(next);
        return true;
    }

    /// <summary>A failed, refused or cancelled accepted save breaks only its own live session.</summary>
    internal void Refused(Boundary boundary, bool active)
    {
        Trace(boundary, "accepted-save-not-admitted");
        if (Live(boundary, active) && _queued.Contains(boundary.Session))
            queue.Break(boundary.Session, boundary.Version);
    }

    private static void Trace(Boundary boundary, string reason) => Log.Structured(DiagnosticCategory.Library, "overlap",
        new { stage = "save-admission", reason, saveId = boundary.DiagnosticId, session = boundary.Session,
            graph = boundary.Generation, mode = boundary.Mode.ToString(), boundary.Limit, boundary.Indexed, boundary.Desktop });

    /// <summary>
    /// Called once the graph is invalidated. A successful stop ends the session (deferred groups may
    /// combine); an unsuccessful stop aborts it and discards pending and deferred groups.
    /// </summary>
    internal void Ended(Guid session, bool stopped, bool drainPending = false)
    {
        if (session == Guid.Empty || _closing.Contains(session)) return;
        if (stopped && drainPending && _pending.ContainsKey(session))
        {
            _closing.Add(session);
            return;
        }
        Close(session, stopped);
    }

    private void Close(Guid session, bool stopped)
    {
        if (_generations.Remove(session, out long generation))
            _closedThrough = Math.Max(_closedThrough, generation);
        if (_frontier?.Session == session) _frontier = null;
        if (!_queued.Remove(session)) return;
        if (stopped) queue.End(session);
        else queue.Abort(session);
    }

    private bool Live(Boundary boundary, bool active) =>
        active && boundary.Session != Guid.Empty && (_closing.Contains(boundary.Session)
            ? _pending.TryGetValue(boundary.Session, out var ids) && ids.Contains(boundary.DiagnosticId)
            : boundary.Generation > _closedThrough);
}
