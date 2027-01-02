using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using System.Diagnostics;

namespace Muninn.Recording;

/// <summary>One bounded, process-local queue. The saved clips are already durable when queued.</summary>
internal sealed class ReplayAutoConsolidation(
    Func<ReplayOverlapService> service, Func<AppSettings> settings) : IReplayAdmissionQueue
{
    internal static ReplayAutoConsolidation Current { get; } =
        new(() => PersonalLibrary.Current.ReplayOverlaps, () => AppSettings.Current);

    internal sealed record Save(MediaSource Media, SharedReplayManifest Manifest, ClipDetails Details,
        ReplayOverlapMode Mode, int Limit, string Root, CancellationToken Cancellation = default)
    {
        /// <summary>
        /// A durable standard MKV admitted by <see cref="ReplayOverlapService.AdmitStandard"/>. Its
        /// <see cref="Manifest"/> is in-memory timeline values from the private catalog packet proof;
        /// no manifest file exists and the media is never parsed as one.
        /// </summary>
        internal bool IsStandard { get; init; }
        internal bool Desktop { get; init; }
        internal bool? Discord { get; init; } = false;
        internal Guid DiagnosticId { get; init; }
    }

    internal static bool IsCandidatePath(string path) =>
        SharedReplayManifest.IsManifest(path) ||
        Path.GetExtension(path).Equals(".mkv", StringComparison.OrdinalIgnoreCase) ||
        Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase);

    private enum Deferral { None, Viewer, Archive }

    private sealed class Group(Save first, long version)
    {
        internal List<Save> Saves { get; } = [first];
        internal long Version { get; } = version;
        internal Deferral WaitingFor { get; set; }
        internal Guid Session => Saves[0].Manifest.Session;
        /// <summary>No later save can join, so it may combine while its session still records.</summary>
        internal bool Closed { get; set; }

        internal bool IsClosedBy(ReplayFrontier frontier) =>
            Session == frontier.Session && Saves.All(save => save.IsStandard) &&
            frontier.ClosesGroup(Saves[0].Manifest.Epoch, Saves.Min(save => save.Manifest.FirstUs),
                Saves.Max(save => save.Manifest.LastUs), Saves[0].Limit);

        internal string? Refusal(Save next)
        {
            var first = Saves[0];
            long last = Saves.Max(save => save.Manifest.LastUs);
            if (Saves.Count >= ReplayOverlap.MaxClips) return "group-clip-limit";
            if (Saves.Any(save => save.Media == next.Media)) return "duplicate-media";
            if (first.IsStandard != next.IsStandard) return "format-mismatch";
            if (first.Desktop != next.Desktop || first.Discord != next.Discord) return "capture-scope-mismatch";
            if (first.Manifest.Session != next.Manifest.Session) return "session-mismatch";
            if (first.Manifest.Epoch != next.Manifest.Epoch) return "source-epoch-mismatch";
            if (first.Mode != next.Mode) return "mode-mismatch";
            if (first.Limit != next.Limit) return "duration-setting-mismatch";
            if (!SavedRecordingFolders.Paths.Equals(first.Root, next.Root)) return "root-mismatch";
            if (next.Manifest.FirstUs > last || next.Manifest.LastUs < Saves.Min(save => save.Manifest.FirstUs)) return "no-timeline-overlap";
            if (Math.Max(last, next.Manifest.LastUs) - Math.Min(next.Manifest.FirstUs,
                Saves.Min(save => save.Manifest.FirstUs)) > next.Limit * 1_000_000L) return "combined-duration-limit";
            return null;
        }

        internal void Verify()
        {
            // For a historical extension, the active predecessor authorizes the
            // retained paths. ReadRecordedAsync re-verifies every packet input.
            if (!first.IsStandard)
                foreach (var save in Saves) save.Media.Verify();
        }
    }

    private sealed record StandardAdmission(MediaSource Media, ClipDetails Details,
        ReplayOverlapMode Mode, int Limit, string Root, CancellationToken Cancellation, bool Desktop, Guid DiagnosticId,
        Task<MediaSource?>? Placement, bool? Discord);

    private sealed record Work(Guid Session, Save? Clip, long Version, bool End, StandardAdmission? Standard = null,
        bool Abort = false, bool ViewerReleased = false, ReplayFrontier? Frontier = null)
    {
        internal long QueuedAt { get; } = Stopwatch.GetTimestamp();
    }
    private readonly object _queueGate = new();
    private readonly object _publicationGate = new();
    private readonly List<Work> _queue = [];
    private TaskCompletionSource? _wake;
    private readonly HashSet<Guid> _admitted = [];
    // Clips no later save can combine with, by path. A clip not listed here waits for its session to end.
    private readonly Dictionary<string, Guid> _closedClips = new(SavedRecordingFolders.Paths);
    private readonly HashSet<Guid> _ended = [];
    private readonly Dictionary<string, long> _deleted = new(SavedRecordingFolders.Paths);
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _worker;
    private long _version;
    private long _retiredBefore;
    private bool _stopped;
    private bool _viewerReleaseQueued;
    // A switch may admit the next session before the prior archive has settled.
    private readonly Dictionary<Guid, List<Group>> _sessions = [];
    private readonly HashSet<Guid> _breaks = [];
    private readonly List<Group> _viewerDeferred = [];

    internal long Version => Interlocked.Read(ref _version);
    internal Func<IReadOnlyList<MediaSource>, CancellationToken, Task<bool>>? ReleaseViewersAsync { get; set; }
    internal event Action<string>? Combined;
    internal event Action<string>? Pending;
    /// <summary>A combination attempt failed for good: the saved clips stay separate. Success and deferrals do not raise it.</summary>
    internal event Action? LeftSeparate;

    private void ReportLeftSeparate(Exception ex, bool announce = true)
    {
        Log.Failure(DiagnosticCategory.Library, announce ? "Automatic replay combination left clips separate" : "Replay processing failed for a clip with nothing to combine", ex);
        if (!announce) return;
        try { LeftSeparate?.Invoke(); }
        catch (Exception notify) { Log.Failure(DiagnosticCategory.Library, "Replay separation notification failed", notify); }
    }

    // A UI caller may signal this after releasing playback and settling its transition.
    // One queued signal serves all deferred groups. There is no polling or scheduled retry.
    internal void NotifyViewerReleased() => Enqueue(new(Guid.Empty, null, Version, false, ViewerReleased: true));

    internal void Saved(Save save, long version) => Enqueue(new(save.Manifest.Session, save, version, false));

    // The recorder enqueues the durable save before End under its session gate.
    // Catalog admission runs here on the queue worker, never under the capture gate.
    internal void SavedStandard(Guid session, MediaSource media, ClipDetails details,
        ReplayOverlapMode mode, int limit, string root, long version, CancellationToken cancellation = default, bool desktop = false,
        Guid diagnosticId = default, Task<MediaSource?>? placement = null, bool? discord = false)
    {
        if (session == Guid.Empty) return;
        if (mode != ReplayOverlapMode.CombineAfterRecording || details.RecordingSessionId != session)
        {
            Log.Structured(DiagnosticCategory.Library, "overlap", new { stage = "enqueue-standard", session,
                saveId = diagnosticId, reason = details.RecordingSessionId != session ? "session-mismatch" : "mode-separate" });
            Break(session, version);
            return;
        }
        Enqueue(new(session, null, version, false, new(media, details, mode, limit, root, cancellation, desktop, diagnosticId, placement, discord)));
    }
    internal void Break(Guid session, long version) => Enqueue(new(session, null, version, false));
    internal void End(Guid session)
    {
        if (session != Guid.Empty) Enqueue(new(session, null, Version, true));
    }

    /// <summary>
    /// An unsuccessful stop: discard this session's pending and deferred groups without combining.
    /// Saved clips stay independent; another session's state is untouched.
    /// </summary>
    internal void Abort(Guid session)
    {
        if (session != Guid.Empty) Enqueue(new(session, null, Version, false, Abort: true));
    }

    long IReplayAdmissionQueue.Version => Version;
    void IReplayAdmissionQueue.SavedStandard(Guid session, MediaSource media, ClipDetails details,
        ReplayOverlapMode mode, int limit, string root, long version, CancellationToken cancellation, bool desktop, Guid diagnosticId,
        Task<MediaSource?>? placement, bool discord) =>
        SavedStandard(session, media, details, mode, limit, root, version, cancellation, desktop, diagnosticId, placement, discord);
    void IReplayAdmissionQueue.Break(Guid session, long version) => Break(session, version);
    void IReplayAdmissionQueue.End(Guid session) => End(session);
    void IReplayAdmissionQueue.Abort(Guid session) => Abort(session);
    void IReplayAdmissionQueue.Advance(ReplayFrontier frontier) =>
        Enqueue(new(frontier.Session, null, Version, false, Frontier: frontier));
    void IReplayAdmissionQueue.Closed(Guid session, MediaSource media, Task<MediaSource?>? placement) =>
        Closed(session, media, placement);

    /// <summary>Whether no later save can combine with this clip, so it may be converted now.</summary>
    internal bool IsClosedClip(string path)
    {
        lock (_queueGate) return _closedClips.ContainsKey(path);
    }

    private void Closed(Guid session, MediaSource media, Task<MediaSource?>? placement)
    {
        if (placement == null) Release(session, media.Path);
        else _ = placement.ContinueWith(placed =>
        {
            if (placed.IsCompletedSuccessfully && placed.Result is { } final) Release(session, final.Path);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void Release(Guid session, string path)
    {
        lock (_queueGate)
        {
            if (_closedClips.Count >= 4096) _closedClips.Clear(); // those clips wait for their session instead
            _closedClips[path] = session;
        }
    }

    private void Release(Group group)
    {
        foreach (var save in group.Saves) Release(group.Session, save.Media.Path);
    }

    // Called after delete confirmation, before the shell job or any await.
    // Retire matching candidates even if Undo restores their file identities.
    internal void Invalidate(IReadOnlyList<string> paths)
    {
        if (!paths.Any(IsCandidatePath)) return;
        lock (_publicationGate)
        {
            long version = Interlocked.Increment(ref _version);
            foreach (string path in paths.Where(IsCandidatePath)) _deleted[path] = version;
            if (_deleted.Count > 4096) ResetUnderLock();
        }
    }

    internal void Reset()
    {
        lock (_publicationGate) ResetUnderLock();
    }

    private void ResetUnderLock()
    {
        _retiredBefore = Interlocked.Increment(ref _version);
        _deleted.Clear();
    }

    private bool WasInvalidated(long version, IEnumerable<string> paths)
    {
        lock (_publicationGate)
            return version < _retiredBefore ||
                paths.Any(path => _deleted.GetValueOrDefault(path) > version);
    }

    private void Enqueue(Work work)
    {
        lock (_queueGate)
        {
            if (_stopped) { TraceWork(work, "queue-stopped"); return; }
            if (work.Frontier.HasValue)
            {
                if (!_admitted.Contains(work.Session)) return;
                // Only the latest watermark is needed. Append it after the saves and
                // break markers that were already queued for this session.
                _queue.RemoveAll(item => item.Session == work.Session && item.Frontier.HasValue);
            }
            if (work.ViewerReleased)
            {
                if (_viewerReleaseQueued || _worker == null && _viewerDeferred.Count == 0) return;
                _viewerReleaseQueued = true;
            }
            if (_queue.Count >= ReplayOverlap.MaxClips && (work.Clip != null || work.Standard != null))
            {
                // Fail open to independent saves during an unusually large backlog.
                // Existing placements, session ends and deferred viewers keep their ownership.
                TraceWork(work, "queue-capacity-left-separate");
                return;
            }
            if (work.Clip != null || work.Standard != null) _admitted.Add(work.Session);
            _queue.Add(work);
            _wake?.TrySetResult();
            TraceWork(work, "enqueued");
            _worker ??= Task.Run(DrainAsync);
        }
    }

    private async Task DrainAsync()
    {
        while (true)
        {
            Work? work = null;
            Task? waiting = null;
            lock (_queueGate)
            {
                if (_queue.Count == 0)
                {
                    _worker = null;
                    return;
                }
                // Preserve FIFO within each session. A slow archive on one volume must
                // not hold the end marker for an unrelated game behind its placement.
                HashSet<Guid> blocked = [];
                List<Task> placements = [];
                for (int i = 0; i < _queue.Count; i++)
                {
                    var candidate = _queue[i];
                    if (blocked.Contains(candidate.Session)) continue;
                    if (candidate.Standard?.Placement is { IsCompleted: false } pending)
                    {
                        blocked.Add(candidate.Session);
                        placements.Add(pending);
                        continue;
                    }
                    work = candidate;
                    _queue.RemoveAt(i);
                    if (work.ViewerReleased) _viewerReleaseQueued = false;
                    break;
                }
                if (work == null)
                {
                    _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    placements.Add(_wake.Task);
                    waiting = Task.WhenAny(placements);
                }
            }
            if (work == null)
            {
                await waiting!.ConfigureAwait(false);
                continue;
            }
            long execution = Stopwatch.GetTimestamp();
            TraceWork(work, "execution-start");
            try { await ProcessAsync(work, _shutdown.Token).ConfigureAwait(false); }
            catch (Exception ex)
            {
                // A lone clip with no earlier clip waiting to join it was never being combined.
                bool combining = _sessions.ContainsKey(work.Session);
                _breaks.Add(work.Session);
                if (ex is not OperationCanceledException) ReportLeftSeparate(ex, announce: combining);
                TraceWork(work, ex is OperationCanceledException ? "cancelled" : "execution-failed", ex.HResult);
            }
            finally
            {
                if (work.End || work.Abort || work.ViewerReleased)
                    lock (_queueGate)
                        _admitted.RemoveWhere(id => !_sessions.ContainsKey(id) && !_queue.Any(w => w.Session == id) &&
                            !_viewerDeferred.Any(group => group.Session == id));
                TraceWork(work, "execution-finished", executionMs: Stopwatch.GetElapsedTime(execution).TotalMilliseconds);
            }
        }
    }

    private async Task ProcessAsync(Work work, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (work.ViewerReleased)
        {
            foreach (var deferred in _viewerDeferred.ToArray())
            {
                await TryCombineAsync(deferred, token).ConfigureAwait(false);
                if (deferred.WaitingFor != Deferral.None) continue;
                Release(deferred);
                _viewerDeferred.Remove(deferred);
                // Originals of a session that still records are kept until it ends.
                if (_ended.Contains(deferred.Session))
                    await CleanupSessionAsync(deferred.Session, token).ConfigureAwait(false);
            }
            return;
        }
        if (work.Frontier is { } frontier)
        {
            if (settings().OverlapMode != ReplayOverlapMode.CombineAfterRecording || !_sessions.TryGetValue(work.Session, out var open))
                return;
            foreach (var group in open.Where(group => group.IsClosedBy(frontier)).ToArray())
            {
                open.Remove(group);
                await CloseAsync(group, token).ConfigureAwait(false);
            }
            return;
        }
        if (work.Abort)
        {
            _sessions.Remove(work.Session);
            _viewerDeferred.RemoveAll(group => group.Session == work.Session);
            _breaks.Remove(work.Session);
            return;
        }
        if (work.Standard is { } standard)
        {
            Save? admitted = null;
            var media = standard.Placement == null ? standard.Media :
                await standard.Placement.WaitAsync(token).ConfigureAwait(false);
            if (media != null && !standard.Cancellation.IsCancellationRequested &&
                !WasInvalidated(work.Version, [media.Path]))
            {
                using var admissionLifetime = CancellationTokenSource.CreateLinkedTokenSource(token, standard.Cancellation);
                try
                {
                    await ReplayDiskAdmission.Current.WaitForBackgroundAsync(standard.Root,
                        "automatic replay indexing", admissionLifetime.Token, deferUntilIdle: true).ConfigureAwait(false);
                    admitted = await service().AdmitStandardAsync(media, standard.Details, standard.Mode,
                        standard.Limit, standard.Root, admissionLifetime.Token).ConfigureAwait(false);
                    if (admitted != null)
                        admitted = admitted with { Cancellation = standard.Cancellation, Desktop = standard.Desktop, Discord = standard.Discord,
                            DiagnosticId = standard.DiagnosticId };
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested &&
                    standard.Cancellation.IsCancellationRequested) { }
            }
            // Refused admission breaks the current pending group, just like a failed save.
            // Already durable media remains independent; End cannot overtake this work item.
            TraceWork(work, admitted != null ? "proof-admitted" : standard.Cancellation.IsCancellationRequested ? "admission-cancelled" :
                media == null ? "archive-pending" :
                WasInvalidated(work.Version, [media.Path]) ? "admission-invalidated" : "proof-admission-refused");
            work = work with { Clip = admitted, Standard = null };
        }
        if (work.Clip is not { } next)
        {
            if (!work.End)
            {
                if (_sessions.TryGetValue(work.Session, out var interrupted) && interrupted.Count != 0)
                {
                    Release(interrupted[^1]);
                    interrupted.RemoveAt(interrupted.Count - 1);
                }
                return;
            }
            _breaks.Remove(work.Session);
            _ended.Add(work.Session);
            if (!_sessions.Remove(work.Session, out var ready)) return;
            foreach (var group in ready)
                await CombineOrDeferAsync(group, token).ConfigureAwait(false);
            await CleanupSessionAsync(work.Session, token).ConfigureAwait(false);
            return;
        }
        if (WasInvalidated(work.Version, [next.Media.Path]) || !Eligible(next))
        {
            TraceSave(next, WasInvalidated(work.Version, [next.Media.Path]) ? "invalidated" : EligibilityReason(next) ?? "eligibility-changed");
            _breaks.Add(work.Session);
            Release(work.Session, next.Media.Path);
            return;
        }
        bool indexed;
        try { indexed = await service().IndexRecordedAsync(next, settings(), token).ConfigureAwait(false); }
        catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
        {
            // The connection's busy timeout elapsed. Retry only idempotent admission,
            // never media placement or a partially completed union transaction.
            TraceWork(work, "index-busy-retry", ex.SqliteExtendedErrorCode);
            token.ThrowIfCancellationRequested();
            indexed = !WasInvalidated(work.Version, [next.Media.Path]) && Eligible(next) &&
                await service().IndexRecordedAsync(next, settings(), token).ConfigureAwait(false);
        }
        if (!indexed)
        {
            TraceSave(next, "index-registration-refused");
            _breaks.Add(work.Session);
            Release(work.Session, next.Media.Path);
            return;
        }
        if (!_sessions.TryGetValue(work.Session, out var groups))
            _sessions.Add(work.Session, groups = []);
        if (!_breaks.Remove(work.Session) && groups.LastOrDefault() is { } previous &&
            !WasInvalidated(previous.Version, Paths(previous)))
        {
            string? refused = previous.Refusal(next);
            TraceSave(next, refused ?? "group-eligible", new { previousSaveIds = previous.Saves.Select(s => s.DiagnosticId).ToArray(),
                previousEpoch = previous.Saves[0].Manifest.Epoch });
            if (refused == "duplicate-media") return;
            if (refused == null)
            {
                previous.Saves.Add(next);
                if (previous.Saves.Count == 2)
                    Pending?.Invoke("Overlapping clips will be checked once no later save can join them.");
                if (previous.Saves.Count >= ReplayOverlap.MaxClips)
                {
                    groups.Remove(previous);
                    await CloseAsync(previous, token).ConfigureAwait(false);
                }
                return;
            }
        }
        // Only the newest group can grow: every earlier one is closed now.
        var earlier = groups.ToArray();
        groups.Clear();
        groups.Add(new(next, work.Version));
        TraceSave(next, "waiting-for-overlapping-save");
        foreach (var group in earlier)
            await CloseAsync(group, token).ConfigureAwait(false);
    }

    private Task CloseAsync(Group group, CancellationToken token)
    {
        group.Closed = true;
        return CombineOrDeferAsync(group, token);
    }

    private static void TraceSave(Save save, string reason, object? detail = null) =>
        Log.Structured(DiagnosticCategory.Library, "overlap", new { stage = "group-admission", reason,
            saveId = save.DiagnosticId, session = save.Manifest.Session, sourceEpoch = save.Manifest.Epoch,
            sourceId = save.Manifest.Id, firstUs = save.Manifest.FirstUs, lastUs = save.Manifest.LastUs,
            save.IsStandard, save.Desktop, mode = save.Mode.ToString(), save.Limit, detail });

    private static void TraceWork(Work work, string reason, int? code = null, double? executionMs = null)
    {
        if (work.Frontier.HasValue && code == null) return; // sampled about once a second while recording
        Log.Structured(DiagnosticCategory.Library, "overlap", new { stage = "queue", reason, work.Session,
            saveId = work.Standard?.DiagnosticId ?? work.Clip?.DiagnosticId, work.Version, work.End, work.Abort,
            queueWaitMs = reason == "execution-start" ? Stopwatch.GetElapsedTime(work.QueuedAt).TotalMilliseconds : (double?)null,
            executionMs, code });
    }

    private Task CleanupSessionAsync(Guid session, CancellationToken token) =>
        _viewerDeferred.Any(group => group.Session == session) ? Task.CompletedTask :
            service().CleanupDueAsync(settings(), token, session: session);

    private async Task CombineOrDeferAsync(Group group, CancellationToken token)
    {
        if (group.Saves.Count < 2) { Release(group); return; }
        await TryCombineAsync(group, token).ConfigureAwait(false);
        if (group.WaitingFor == Deferral.None) { Release(group); return; }
        _viewerDeferred.Add(group);
        Pending?.Invoke(group.WaitingFor == Deferral.Archive
            ? "Waiting for archive cleanup. Original clips remain available."
            : "Waiting for playback to finish. Original clips remain available.");
    }

    private async Task<bool> TryCombineAsync(Group group, CancellationToken shutdown)
    {
        Guid attemptId = Guid.NewGuid();
        long attemptStarted = Stopwatch.GetTimestamp();
        Guid? resultId = null;
        string stage = "eligibility";
        void Observe(string reason, int? code = null) => Log.Structured(DiagnosticCategory.Library, "overlap",
            new { stage, reason, attemptId, session = group.Session, saveIds = group.Saves.Select(s => s.DiagnosticId).ToArray(),
                sourceIds = group.Saves.Select(s => s.Manifest.Id).ToArray(), sourceEpoch = group.Saves[0].Manifest.Epoch,
                mode = group.Saves[0].Mode.ToString(), Ended = !group.Closed, ViewerBusy = group.WaitingFor == Deferral.Viewer,
                clips = group.Saves.Count, inputBytes = group.Saves.Sum(s => (double)s.Media.Stamp.Bytes),
                elapsedMs = Stopwatch.GetElapsedTime(attemptStarted).TotalMilliseconds, resultId, code });
        group.WaitingFor = Deferral.None;
        var first = group.Saves[0];
        var paths = Paths(group).ToArray();
        if (WasInvalidated(group.Version, paths)) { Observe("invalidated"); return false; }
        if (group.Saves.Select(EligibilityReason).FirstOrDefault(reason => reason != null) is {} ineligible)
        { Observe(ineligible); return false; }
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(
            group.Saves.Select(save => save.Cancellation).Append(shutdown).ToArray());
        try
        {
            stage = "disk-admission"; Observe("wait-start");
            await ReplayDiskAdmission.Current.WaitForBackgroundAsync(first.Root,
                "automatic replay combination", lifetime.Token, deferUntilIdle: true).ConfigureAwait(false);
            Observe("wait-finished");
        }
        catch (OperationCanceledException) when (!shutdown.IsCancellationRequested) { Observe("save-cancelled"); return false; }
        var token = lifetime.Token;
        try
        {
            stage = "proof-selection"; Observe("start");
            var replay = service();
            if (await replay.HasConsumedAsync(group.Saves.Select(s => s.Media), token).ConfigureAwait(false))
            {
                Observe("already-combined");
                return true;
            }
            if (replay.ArchivePending(group.Saves.Select(s => s.Media)))
            {
                group.WaitingFor = Deferral.Archive;
                Observe("archive-cleanup-deferred");
                return false;
            }
            group.Verify();
            var selection = await replay.ReadRecordedAsync(group.Saves, token).ConfigureAwait(false);
            Observe("verified-selection");

            if (WasInvalidated(group.Version, paths)) { Observe("invalidated"); return false; }
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(SaveDeadline.Duration + TimeSpan.FromSeconds(2));
            var affected = selection.Clips.Select(clip => clip.Media).ToList();

            if (ReleaseViewersAsync is { } release)
            {
                stage = "viewer-release"; Observe("wait-start");
                bool released;
                try { released = await release(affected, deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested && !token.IsCancellationRequested)
                {
                    group.WaitingFor = Deferral.Viewer;
                    Observe("viewer-deadline-deferred");
                    return false;
                }
                if (!released)
                {
                    group.WaitingFor = Deferral.Viewer;
                    Log.Event(DiagnosticCategory.Library, "Automatic replay combination deferred while playback is busy");
                    Observe("viewer-busy-deferred");
                    return false;
                }
                Observe("wait-finished");
                if (WasInvalidated(group.Version, paths)) { Observe("invalidated"); return false; }
                // Draft/metadata autosave may have changed the catalog revision.
                stage = "proof-recheck";
                selection = await replay.ReadRecordedAsync(group.Saves, token).ConfigureAwait(false);
            }
            paths = paths.Concat(selection.Clips.Select(c=>c.Media.Path)).Distinct(SavedRecordingFolders.Paths).ToArray();
            if (WasInvalidated(group.Version, paths)) { Observe("invalidated"); return false; }
            stage = "union"; Observe("start");
            var result = await replay.CombineRecordedAsync(selection, null, settings(), first.Limit,
                Commit, token, group.Closed, preserveOriginals: first.Discord != false).ConfigureAwait(false);
            resultId = result.Id;
            Observe("published");
            try { Combined?.Invoke(result.Media.Path); }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Library, "Replay combination notification failed", ex); }
            return true;
        }
        catch (OperationCanceledException) when (!shutdown.IsCancellationRequested)
        {
            // Playback can defer an ended group without invalidating the original clips.
            // Only an explicit release signal can resume those exact admitted inputs.
            // Save cancellation and shutdown still take precedence.
            if (group.Saves.Any(save => save.Cancellation.IsCancellationRequested))
                Observe("save-cancelled");
            else
                Observe(stage == "viewer-release" ? "viewer-deadline-expired" : "cancelled-unclassified");
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A manual publication can win after selection but before visibility reservation.
            if (WasInvalidated(group.Version, paths) ||
                await service().HasConsumedAsync(group.Saves.Select(s => s.Media), token).ConfigureAwait(false))
            {
                Observe("superseded");
                return true;
            }
            ReportLeftSeparate(ex);
            Observe(ex is LibraryConflictException ? "provenance-or-ownership-refused" : ex is ExportException ? "union-or-proof-refused" : "failed", ex.HResult);
            return false;
        }

        void Commit(Action publish)
        {
            lock (_publicationGate)
            {
                token.ThrowIfCancellationRequested();
                if (WasInvalidated(group.Version, paths) || group.Saves.Any(save => !Eligible(save)))
                    throw new LibraryConflictException("The pending replay group was invalidated.");
                publish();
            }
        }
    }

    private static IEnumerable<string> Paths(Group group)
    {
        foreach (var save in group.Saves) yield return save.Media.Path;

    }

    private bool Eligible(Save save) => EligibilityReason(save) == null;

    private string? EligibilityReason(Save save)
    {
        var current = settings();
        if (save.Cancellation.IsCancellationRequested) return "save-cancelled";
        if (!AppProfile.IsPersonal) return "profile-not-admitted";
        if (!current.EnableLibraryIndex) return "index-disabled";
        // The captured policy and current settings must both permit this group.
        // Switching to Separate opts out even if the session was admitted earlier.
        if (save.Mode != ReplayOverlapMode.CombineAfterRecording) return "captured-mode-separate";
        if (current.OverlapMode != ReplayOverlapMode.CombineAfterRecording) return "current-mode-separate";
        if (current.MaximumCombinedReplaySeconds != save.Limit) return "duration-setting-changed";
        if (!SavedRecordingFolders.Paths.Equals(current.ClipsFolder, save.Root)) return "root-changed";
        if (!SavedRecordingFolders.ContainsMedia(current, save.Media.Path)) return "outside-recording-scope";
        return null;
    }

    internal bool BlocksSession(Guid session)
    {
        lock (_queueGate) return _admitted.Contains(session);
    }

    internal bool BlocksRemux
    {
        get
        {
            // Only the worker mutates groups. Read them after it relinquishes
            // ownership under this same lock, including viewer-deferred groups.
            lock (_queueGate) return _worker != null || _sessions.Count != 0 || _viewerDeferred.Count != 0;
        }
    }

    internal Task WhenIdle()
    {
        lock (_queueGate) return _worker ?? Task.CompletedTask;
    }

    internal async Task FinishAsync(Task priorSave)
    {
        // Core saves already own captured footage. Never use the optional
        // auto-join shutdown budget to abandon their publication.
        await priorSave.ConfigureAwait(false);
        // Viewer release alone can take SaveDeadline + 2 seconds. Give the
        // worker its full budget to settle ended sessions and any deferred viewers.
        // The application owns the interactive stall deadline. A second
        // timeout here could overtake a slow transfer or silently drop End.
        NotifyViewerReleased();
        lock (_queueGate) _stopped = true;
        await WhenIdle().ConfigureAwait(false);
        if (_viewerDeferred.Count != 0)
            Log.Essential(DiagnosticCategory.Library, "Viewer still busy at exit. Saved clips retained separately.");
    }

    internal void CancelForExplicitExit()
    {
        lock (_queueGate)
        {
            _stopped = true;
            _queue.Clear();
            _admitted.Clear();
            _wake?.TrySetResult();
            _viewerReleaseQueued = false;
        }
        _ = _shutdown.CancelAsync();
    }
}
