using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;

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

        internal bool CanAdd(Save next)
        {
            var first = Saves[0];
            long last = Saves.Max(save => save.Manifest.LastUs);
            int countLimit = first.IsStandard && first.Mode == ReplayOverlapMode.ExtendPrevious && !DeferredForBudget
                ? ReplayOverlapService.MaxLiveStandardClips : ReplayOverlap.MaxClips;
            return Saves.Count < countLimit && !Saves.Any(save => save.Media == next.Media) && first.IsStandard == next.IsStandard && first.Desktop == next.Desktop &&
                first.Manifest.Session == next.Manifest.Session && first.Manifest.Epoch == next.Manifest.Epoch &&
                first.Mode == next.Mode && first.Limit == next.Limit &&
                SavedRecordingFolders.Paths.Equals(first.Root, next.Root) &&
                next.Manifest.FirstUs <= last && next.Manifest.LastUs >= Saves.Min(save => save.Manifest.FirstUs) &&
                Math.Max(last, next.Manifest.LastUs) - Math.Min(next.Manifest.FirstUs,
                    Saves.Min(save => save.Manifest.FirstUs)) <= next.Limit * 1_000_000L;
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
        ReplayOverlapMode Mode, int Limit, string Root, CancellationToken Cancellation, bool Desktop);

    private sealed record Work(Guid Session, Save? Clip, long Version, bool End, StandardAdmission? Standard = null,
        bool Abort = false, bool ViewerReleased = false);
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
        ReplayOverlapMode mode, int limit, string root, long version, CancellationToken cancellation = default, bool desktop = false)
    {
        if (session == Guid.Empty) return;
        if (mode is not (ReplayOverlapMode.ExtendPrevious or ReplayOverlapMode.CombineAfterRecording) || details.RecordingSessionId != session)
        {
            Break(session, version);
            return;
        }
        Enqueue(new(session, null, version, false, new(media, details, mode, limit, root, cancellation, desktop)));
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
        ReplayOverlapMode mode, int limit, string root, long version, CancellationToken cancellation, bool desktop) =>
        SavedStandard(session, media, details, mode, limit, root, version, cancellation, desktop);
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
            if (_stopped) return;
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
                return;
            }
            _queue.Enqueue(work);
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
            try { await ProcessAsync(work, _shutdown.Token).ConfigureAwait(false); }
            catch (Exception ex)
            {
                ClearSession();
                if (ex is not OperationCanceledException)
                    Log.Failure(DiagnosticCategory.Library, "Automatic replay combination left clips separate", ex);
            }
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
                        admitted = admitted with { Cancellation = standard.Cancellation, Desktop = standard.Desktop };
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested &&
                    standard.Cancellation.IsCancellationRequested) { }
            }
            // Refused admission breaks the current pending group, just like a failed save.
            // Already durable media remains independent; End cannot overtake this work item.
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
            if (_pending is { ViewerBusy: true }) RetirePending();
            ClearSession();
            return;
        }
        if (!await service().IndexRecordedAsync(next, settings(), token).ConfigureAwait(false))
        {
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
            if (previous.CanAdd(next))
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
    }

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
        group.ViewerBusy = false;
        var first = group.Saves[0];
        var paths = Paths(group).ToArray();
        if (WasInvalidated(group.Version, paths) || group.Saves.Any(save => !Eligible(save))) return false;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(
            group.Saves.Select(save => save.Cancellation).Append(shutdown).ToArray());
        try
        {
            await ReplayDiskAdmission.Current.WaitForBackgroundAsync(first.Root,
                "automatic replay combination", lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!shutdown.IsCancellationRequested) { return false; }
        bool liveStandard = first.IsStandard && first.Mode == ReplayOverlapMode.ExtendPrevious &&
            !group.DeferredForBudget && !group.Ended;
        bool BudgetRefused()
        {
            group.DeferredForBudget = true;
            return false;
        }
        if (liveStandard)
        {
            if (ReplayOverlapService.LiveStandardDeadline(group.Saves.Select(save => save.Media.Stamp.Bytes)) is not { } budget)
                return BudgetRefused();
            lifetime.CancelAfter(budget);
        }
        var token = lifetime.Token;
        try
        {
            group.Verify();
            var replay = service();
            var selection = await replay.ReadRecordedAsync(group.Saves, token, group.Previous).ConfigureAwait(false);
            if (liveStandard && !ReplayOverlapService.WithinLiveStandardBudget(selection)) return BudgetRefused();
            if (WasInvalidated(group.Version, paths)) return false;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(SaveDeadline.Duration + TimeSpan.FromSeconds(2));
            var affected = selection.Clips.Select(clip => clip.Media).ToList();
            if (group.Previous is { } previous) affected.Add(previous.Media);
            if (ReleaseViewersAsync is { } release)
            {
                if (!await release(affected, deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false))
                {
                    group.ViewerBusy = true;
                    Log.Event(DiagnosticCategory.Library, "Automatic replay combination deferred while playback is busy");
                    return false;
                }
                if (WasInvalidated(group.Version, paths)) return false;
                // Draft/metadata autosave may have changed the catalog revision.
                selection = await replay.ReadRecordedAsync(group.Saves, token, group.Previous).ConfigureAwait(false);
                if (liveStandard && !ReplayOverlapService.WithinLiveStandardBudget(selection)) return BudgetRefused();
            }
            paths = paths.Concat(selection.Clips.Select(c=>c.Media.Path)).Distinct(SavedRecordingFolders.Paths).ToArray();
            if (WasInvalidated(group.Version, paths)) return false;
            var result = await replay.CombineRecordedAsync(selection, group.Previous, settings(), first.Limit,
                Commit, token).ConfigureAwait(false);
            group.Previous = result;
            try { Combined?.Invoke(result.Media.Path); }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Library, "Replay combination notification failed", ex); }
            return true;
        }
        catch (OperationCanceledException) when (!shutdown.IsCancellationRequested) { return false; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Failure(DiagnosticCategory.Library, "Automatic replay combination left clips separate", ex);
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

    private bool Eligible(Save save)
    {
        var current = settings();
        return !save.Cancellation.IsCancellationRequested && AppProfile.IsPersonal && current.EnableLibraryIndex &&
            // The captured mode determines when this save combines. A later switch between
            // combining modes must not reinterpret or discard accepted groups. Separate still opts out.
            save.Mode is ReplayOverlapMode.ExtendPrevious or ReplayOverlapMode.CombineAfterRecording &&
            current.OverlapMode is ReplayOverlapMode.ExtendPrevious or ReplayOverlapMode.CombineAfterRecording &&
            current.MaximumCombinedReplaySeconds == save.Limit &&
            SavedRecordingFolders.Paths.Equals(current.ClipsFolder, save.Root) &&
            SavedRecordingFolders.ContainsMedia(current, save.Media.Path);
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
