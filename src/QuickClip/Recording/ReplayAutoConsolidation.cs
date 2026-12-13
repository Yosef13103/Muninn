using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using System.Diagnostics;

namespace QuickClip.Recording;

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
        internal Guid DiagnosticId { get; init; }
    }

    internal static bool IsCandidatePath(string path) =>
        SharedReplayManifest.IsManifest(path) ||
        Path.GetExtension(path).Equals(".mkv", StringComparison.OrdinalIgnoreCase) ||
        Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase);

    private sealed class Group(Save first, long version)
    {
        internal List<Save> Saves { get; } = [first];
        internal long Version { get; } = version;
        internal ReplayOverlapService.Published? Previous { get; set; }
        internal bool DeferredForBudget { get; set; }
        internal bool ViewerBusy { get; set; }
        internal bool Ended { get; set; }
        internal Guid Session => Saves[0].Manifest.Session;

        internal string? Refusal(Save next)
        {
            var first = Saves[0];
            long last = Saves.Max(save => save.Manifest.LastUs);
            int countLimit = first.IsStandard && first.Mode == ReplayOverlapMode.ExtendPrevious && !DeferredForBudget
                ? ReplayOverlapService.MaxLiveStandardClips : ReplayOverlap.MaxClips;
            if (Saves.Count >= countLimit) return "group-clip-limit";
            if (Saves.Any(save => save.Media == next.Media)) return "duplicate-media";
            if (first.IsStandard != next.IsStandard) return "format-mismatch";
            if (first.Desktop != next.Desktop) return "capture-scope-mismatch";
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
            // After a standard extension, the active predecessor authorizes the
            // retained paths. ReadRecordedAsync re-verifies every packet input.
            if (!first.IsStandard)
                foreach (var save in Saves) save.Media.Verify();
            Previous?.Media.Verify();
            Previous?.Playback.Verify();
        }
    }

    private sealed record StandardAdmission(MediaSource Media, ClipDetails Details,
        ReplayOverlapMode Mode, int Limit, string Root, CancellationToken Cancellation, bool Desktop, Guid DiagnosticId);

    private sealed record Work(Guid Session, Save? Clip, long Version, bool End, StandardAdmission? Standard = null,
        bool Abort = false, bool ViewerReleased = false)
    {
        internal long QueuedAt { get; } = Stopwatch.GetTimestamp();
    }
    private readonly object _queueGate = new();
    private readonly object _publicationGate = new();
    private readonly Queue<Work> _queue = new();
    private readonly Dictionary<string, long> _deleted = new(SavedRecordingFolders.Paths);
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _worker;
    private long _version;
    private long _retiredBefore;
    private bool _resetRequested;
    private bool _stopped;
    private bool _viewerReleaseQueued;
    private Guid _session;
    private Group? _pending;
    private readonly List<Group> _deferred = [];
    private readonly List<Group> _viewerDeferred = [];

    internal long Version => Interlocked.Read(ref _version);
    internal Func<IReadOnlyList<MediaSource>, CancellationToken, Task<bool>>? ReleaseViewersAsync { get; set; }
    internal event Action<string>? Combined;

    // A UI caller may signal this after releasing playback and settling its transition.
    // One queued signal serves all deferred groups. There is no polling or scheduled retry.
    internal void NotifyViewerReleased() => Enqueue(new(Guid.Empty, null, Version, false, ViewerReleased: true));

    internal void Saved(Save save, long version) => Enqueue(new(save.Manifest.Session, save, version, false));

    // The recorder enqueues the durable save before End under its session gate.
    // Catalog admission runs here on the queue worker, never under the capture gate.
    internal void SavedStandard(Guid session, MediaSource media, ClipDetails details,
        ReplayOverlapMode mode, int limit, string root, long version, CancellationToken cancellation = default, bool desktop = false,
        Guid diagnosticId = default)
    {
        if (session == Guid.Empty) return;
        if (mode is not (ReplayOverlapMode.ExtendPrevious or ReplayOverlapMode.CombineAfterRecording) || details.RecordingSessionId != session)
        {
            Log.Structured(DiagnosticCategory.Library, "overlap", new { stage = "enqueue-standard", session,
                saveId = diagnosticId, reason = details.RecordingSessionId != session ? "session-mismatch" : "mode-separate" });
            Break(session, version);
            return;
        }
        Enqueue(new(session, null, version, false, new(media, details, mode, limit, root, cancellation, desktop, diagnosticId)));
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
        ReplayOverlapMode mode, int limit, string root, long version, CancellationToken cancellation, bool desktop, Guid diagnosticId) =>
        SavedStandard(session, media, details, mode, limit, root, version, cancellation, desktop, diagnosticId);
    void IReplayAdmissionQueue.Break(Guid session, long version) => Break(session, version);
    void IReplayAdmissionQueue.End(Guid session) => End(session);
    void IReplayAdmissionQueue.Abort(Guid session) => Abort(session);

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
            if (work.ViewerReleased)
            {
                if (_viewerReleaseQueued || _queue.Count >= ReplayOverlap.MaxClips) return;
                _viewerReleaseQueued = true;
            }
            if (_queue.Count >= ReplayOverlap.MaxClips)
            {
                // Fail open to independent saves during an unusually large backlog.
                _queue.Clear();
                _viewerReleaseQueued = false;
                _resetRequested = true;
                TraceWork(work, "queue-overflow-reset");
                return;
            }
            _queue.Enqueue(work);
            TraceWork(work, "enqueued");
            _worker ??= Task.Run(DrainAsync);
        }
    }

    private async Task DrainAsync()
    {
        while (true)
        {
            Work work;
            lock (_queueGate)
            {
                if (_resetRequested)
                {
                    ClearSession();
                    _viewerDeferred.Clear();
                    _resetRequested = false;
                }
                if (!_queue.TryDequeue(out work!))
                {
                    _worker = null;
                    return;
                }
                if (work.ViewerReleased) _viewerReleaseQueued = false;
            }
            long execution = Stopwatch.GetTimestamp();
            TraceWork(work, "execution-start");
            try { await ProcessAsync(work, _shutdown.Token).ConfigureAwait(false); }
            catch (Exception ex)
            {
                ClearSession();
                if (ex is not OperationCanceledException)
                    Log.Failure(DiagnosticCategory.Library, "Automatic replay combination left clips separate", ex);
                TraceWork(work, ex is OperationCanceledException ? "cancelled" : "execution-failed", ex.HResult);
            }
            finally { TraceWork(work, "execution-finished", executionMs: Stopwatch.GetElapsedTime(execution).TotalMilliseconds); }
        }
    }

    private async Task ProcessAsync(Work work, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (work.ViewerReleased)
        {
            if (_pending is { ViewerBusy: true } pending &&
                !await TryCombineAsync(pending, token).ConfigureAwait(false) &&
                !pending.ViewerBusy && !pending.DeferredForBudget)
                _pending = new(pending.Saves[^1], pending.Version);
            await RetryViewerGroupsAsync(token).ConfigureAwait(false);
            return;
        }
        if (work.Abort)
        {
            _viewerDeferred.RemoveAll(group => !group.Ended && group.Session == work.Session);
            if (_session == work.Session) ClearSession();
            return;
        }
        if (work.Standard is { } standard)
        {
            Save? admitted = null;
            if (!standard.Cancellation.IsCancellationRequested &&
                !WasInvalidated(work.Version, [standard.Media.Path]))
            {
                using var admissionLifetime = CancellationTokenSource.CreateLinkedTokenSource(token, standard.Cancellation);
                try
                {
                    await ReplayDiskAdmission.Current.WaitForBackgroundAsync(standard.Root,
                        "automatic replay indexing", admissionLifetime.Token).ConfigureAwait(false);
                    admitted = await service().AdmitStandardAsync(standard.Media, standard.Details, standard.Mode,
                        standard.Limit, standard.Root, admissionLifetime.Token).ConfigureAwait(false);
                    if (admitted != null)
                        admitted = admitted with { Cancellation = standard.Cancellation, Desktop = standard.Desktop,
                            DiagnosticId = standard.DiagnosticId };
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested &&
                    standard.Cancellation.IsCancellationRequested) { }
            }
            // Refused admission breaks the current pending group, just like a failed save.
            // Already durable media remains independent; End cannot overtake this work item.
            TraceWork(work, admitted != null ? "proof-admitted" : standard.Cancellation.IsCancellationRequested ? "admission-cancelled" :
                WasInvalidated(work.Version, [standard.Media.Path]) ? "admission-invalidated" : "proof-admission-refused");
            work = work with { Clip = admitted, Standard = null };
        }
        if (work.Clip is not { } next)
        {
            bool current = _session == work.Session;
            if (!current && !work.End) return;
            if (!work.End)
            {
                if (_pending is { ViewerBusy: true }) RetirePending();
                else _pending = null;
                return;
            }
            if (!current && !_viewerDeferred.Any(group => group.Session == work.Session)) return;
            Group[] groups = [];
            if (current)
            {
                RetirePending();
                groups = _deferred.ToArray();
                ClearSession();
            }
            foreach (var group in _viewerDeferred.Where(group => group.Session == work.Session))
                group.Ended = true;
            await RetryViewerGroupsAsync(token, work.Session).ConfigureAwait(false);
            foreach (var group in groups)
            {
                group.Ended = true;
                await TryCombineAsync(group, token).ConfigureAwait(false);
                if (group.ViewerBusy) KeepViewerGroup(group);
            }
            // Keep proof inputs during live extension. Once this session has
            // successfully stopped its published combinations can expire.
            if (!_viewerDeferred.Any(group => group.Session == work.Session))
                await service().CleanupDueAsync(settings(), token, session: work.Session).ConfigureAwait(false);
            return;
        }

        if (_session != work.Session)
        {
            if (_pending is { ViewerBusy: true }) RetirePending();
            ClearSession();
            _session = work.Session;
        }
        if (WasInvalidated(work.Version, [next.Media.Path]) || !Eligible(next))
        {
            TraceSave(next, WasInvalidated(work.Version, [next.Media.Path]) ? "invalidated" : EligibilityReason(next) ?? "eligibility-changed");
            if (_pending is { ViewerBusy: true }) RetirePending();
            ClearSession();
            return;
        }
        if (!await service().IndexRecordedAsync(next, settings(), token).ConfigureAwait(false))
        {
            TraceSave(next, "index-registration-refused");
            if (_pending is { ViewerBusy: true }) RetirePending();
            ClearSession();
            return;
        }
        await RetryViewerGroupsAsync(token).ConfigureAwait(false);
        if (_pending is { } previous && !WasInvalidated(previous.Version, Paths(previous)))
        {
            try { previous.Verify(); }
            catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExportException)
            {
                // A moved/deleted file is never found again by identity or repaired here.
                _pending = new(next, work.Version);
                return;
            }
            string? refused = previous.Refusal(next);
            TraceSave(next, refused ?? "group-eligible", new { previousSaveIds = previous.Saves.Select(s => s.DiagnosticId).ToArray(),
                previousFirstUs = previous.Saves.Min(s => s.Manifest.FirstUs), previousLastUs = previous.Saves.Max(s => s.Manifest.LastUs),
                previousEpoch = previous.Saves[0].Manifest.Epoch, previous.DeferredForBudget, previous.ViewerBusy });
            if (refused == null)
            {
                previous.Saves.Add(next);
                if (next.Mode == ReplayOverlapMode.ExtendPrevious && !previous.DeferredForBudget &&
                    !await TryCombineAsync(previous, token).ConfigureAwait(false) &&
                    !previous.ViewerBusy && !previous.DeferredForBudget)
                    _pending = new(next, work.Version);
                return;
            }
            if (previous.ViewerBusy) await TryCombineAsync(previous, token).ConfigureAwait(false);
            RetirePending();
        }
        _pending = new(next, work.Version);
        TraceSave(next, "waiting-for-overlapping-save");
    }

    private static void TraceSave(Save save, string reason, object? detail = null) =>
        Log.Structured(DiagnosticCategory.Library, "overlap", new { stage = "group-admission", reason,
            saveId = save.DiagnosticId, session = save.Manifest.Session, sourceEpoch = save.Manifest.Epoch,
            sourceId = save.Manifest.Id, firstUs = save.Manifest.FirstUs, lastUs = save.Manifest.LastUs,
            save.IsStandard, save.Desktop, mode = save.Mode.ToString(), save.Limit, detail });

    private static void TraceWork(Work work, string reason, int? code = null, double? executionMs = null) =>
        Log.Structured(DiagnosticCategory.Library, "overlap", new { stage = "queue", reason, work.Session,
            saveId = work.Standard?.DiagnosticId ?? work.Clip?.DiagnosticId, work.Version, work.End, work.Abort,
            queueWaitMs = reason == "execution-start" ? Stopwatch.GetElapsedTime(work.QueuedAt).TotalMilliseconds : (double?)null,
            executionMs, code });

    private void RetirePending()
    {
        if (_pending is { ViewerBusy: true } busy) KeepViewerGroup(busy);
        else if (_pending is { Saves.Count: > 1 } group &&
            (group.Saves[0].Mode == ReplayOverlapMode.CombineAfterRecording || group.DeferredForBudget) &&
            _deferred.Sum(pending => pending.Saves.Count) + group.Saves.Count <= ReplayOverlap.MaxClips)
            _deferred.Add(group);
        _pending = null;
    }

    private void KeepViewerGroup(Group group)
    {
        const int maxViewerGroups = 4;
        // The oldest excess group settles as independent, durable media.
        while (_viewerDeferred.Count >= maxViewerGroups ||
            _viewerDeferred.Sum(pending => pending.Saves.Count) + group.Saves.Count > ReplayOverlap.MaxClips)
            _viewerDeferred.RemoveAt(0);
        _viewerDeferred.Add(group);
    }

    private async Task RetryViewerGroupsAsync(CancellationToken token, Guid? ending = null)
    {
        foreach (var group in _viewerDeferred.ToArray())
        {
            if (ending.HasValue && group.Session != ending) continue;
            await TryCombineAsync(group, token).ConfigureAwait(false);
            if (group.ViewerBusy) continue;
            _viewerDeferred.Remove(group);
            if (group.Ended && !ending.HasValue && !_viewerDeferred.Any(other => other.Session == group.Session))
                await service().CleanupDueAsync(settings(), token, session: group.Session).ConfigureAwait(false);
        }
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
                mode = group.Saves[0].Mode.ToString(), group.Ended, group.DeferredForBudget, group.ViewerBusy,
                clips = group.Saves.Count, inputBytes = group.Saves.Sum(s => (double)s.Media.Stamp.Bytes),
                elapsedMs = Stopwatch.GetElapsedTime(attemptStarted).TotalMilliseconds, resultId, code });
        group.ViewerBusy = false;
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
                "automatic replay combination", lifetime.Token).ConfigureAwait(false);
            Observe("wait-finished");
        }
        catch (OperationCanceledException) when (!shutdown.IsCancellationRequested) { Observe("save-cancelled"); return false; }
        bool liveStandard = first.IsStandard && first.Mode == ReplayOverlapMode.ExtendPrevious &&
            !group.DeferredForBudget && !group.Ended;
        bool BudgetRefused(string reason)
        {
            group.DeferredForBudget = true;
            Observe(reason);
            return false;
        }
        if (liveStandard)
        {
            if (ReplayOverlapService.LiveStandardDeadline(group.Saves.Select(save => save.Media.Stamp.Bytes)) is not { } budget)
                return BudgetRefused("live-deadline-input-budget");
            Log.Structured(DiagnosticCategory.Library, "overlap", new { stage = "live-budget", attemptId,
                session = group.Session, deadlineMs = budget.TotalMilliseconds, outcome = "admitted" });
            lifetime.CancelAfter(budget);
        }
        var token = lifetime.Token;
        try
        {
            stage = "proof-selection"; Observe("start");
            group.Verify();
            var replay = service();
            var selection = await replay.ReadRecordedAsync(group.Saves, token, group.Previous).ConfigureAwait(false);
            Observe("verified-selection");
            if (liveStandard && ReplayOverlapService.LiveStandardBudgetReason(selection) is {} budgetReason) return BudgetRefused(budgetReason);
            if (WasInvalidated(group.Version, paths)) { Observe("invalidated"); return false; }
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(SaveDeadline.Duration + TimeSpan.FromSeconds(2));
            var affected = selection.Clips.Select(clip => clip.Media).ToList();
            if (group.Previous is { } previous) affected.Add(previous.Media);
            if (ReleaseViewersAsync is { } release)
            {
                stage = "viewer-release"; Observe("wait-start");
                if (!await release(affected, deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false))
                {
                    group.ViewerBusy = true;
                    Log.Event(DiagnosticCategory.Library, "Automatic replay combination deferred while playback is busy");
                    Observe("viewer-busy-deferred");
                    return false;
                }
                Observe("wait-finished");
                if (WasInvalidated(group.Version, paths)) { Observe("invalidated"); return false; }
                // Draft/metadata autosave may have changed the catalog revision.
                stage = "proof-recheck";
                selection = await replay.ReadRecordedAsync(group.Saves, token, group.Previous).ConfigureAwait(false);
                if (liveStandard && ReplayOverlapService.LiveStandardBudgetReason(selection) is {} recheckReason) return BudgetRefused(recheckReason);
            }
            paths = paths.Concat(selection.Clips.Select(c=>c.Media.Path)).Distinct(SavedRecordingFolders.Paths).ToArray();
            if (WasInvalidated(group.Version, paths)) { Observe("invalidated"); return false; }
            stage = "union"; Observe("start");
            var result = await replay.CombineRecordedAsync(selection, group.Previous, settings(), first.Limit,
                Commit, token).ConfigureAwait(false);
            group.Previous = result;
            resultId = result.Id;
            Observe("published");
            try { Combined?.Invoke(result.Media.Path); }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Library, "Replay combination notification failed", ex); }
            return true;
        }
        catch (OperationCanceledException) when (!shutdown.IsCancellationRequested)
        {
            // A live budget miss is a deferral, not a lost group. Keep the exact
            // admitted inputs for one revalidated attempt at normal session end.
            // Save cancellation and shutdown still take precedence.
            if (group.Saves.Any(save => save.Cancellation.IsCancellationRequested))
                Observe("save-cancelled");
            else if (liveStandard && lifetime.IsCancellationRequested)
                return BudgetRefused("live-deadline-expired");
            else
                Observe(stage == "viewer-release" ? "viewer-deadline-expired" : "cancelled-unclassified");
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Failure(DiagnosticCategory.Library, "Automatic replay combination left clips separate", ex);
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
        if (group.Previous is { } result) yield return result.Media.Path;
    }

    private bool Eligible(Save save) => EligibilityReason(save) == null;

    private string? EligibilityReason(Save save)
    {
        var current = settings();
        if (save.Cancellation.IsCancellationRequested) return "save-cancelled";
        if (!AppProfile.IsPersonal) return "profile-not-admitted";
        if (!current.EnableLibraryIndex) return "index-disabled";
            // The captured mode determines when this save combines. A later switch between
            // combining modes must not reinterpret or discard accepted groups. Separate still opts out.
        if (save.Mode is not (ReplayOverlapMode.ExtendPrevious or ReplayOverlapMode.CombineAfterRecording)) return "captured-mode-separate";
        if (current.OverlapMode is not (ReplayOverlapMode.ExtendPrevious or ReplayOverlapMode.CombineAfterRecording)) return "current-mode-separate";
        if (current.MaximumCombinedReplaySeconds != save.Limit) return "duration-setting-changed";
        if (!SavedRecordingFolders.Paths.Equals(current.ClipsFolder, save.Root)) return "root-changed";
        if (!SavedRecordingFolders.ContainsMedia(current, save.Media.Path)) return "outside-recording-scope";
        return null;
    }

    private void ClearSession()
    {
        _session = Guid.Empty;
        _pending = null;
        _deferred.Clear();
    }

    internal Task WhenIdle()
    {
        lock (_queueGate) return _worker ?? Task.CompletedTask;
    }

    internal async Task FinishAsync(Task priorSave)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            await priorSave.WaitAsync(deadline.Token).ConfigureAwait(false);
            lock (_queueGate) _stopped = true;
            await WhenIdle().WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            lock (_queueGate)
            {
                _stopped = true;
                _queue.Clear();
                _viewerReleaseQueued = false;
            }
            Reset();
            _ = _shutdown.CancelAsync();
        }
    }
}
