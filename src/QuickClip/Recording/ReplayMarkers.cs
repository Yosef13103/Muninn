namespace QuickClip.Recording;

/// <summary>Session-relative monotonic timestamps and the encoded frame that anchors the bookmark.</summary>
public sealed record LiveReplayMarker(Guid Id, Guid SessionId, long SourceId, TimeSpan EventTime,
    TimeSpan AnchorTime, string IntendedGame, string IntendedSource, string? Label);

public sealed record SavedReplayMarker(LiveReplayMarker Marker, TimeSpan Offset);

public enum ReplayCaptureBackend { DesktopDuplication, WindowsGraphicsCapture }

/// <summary>Source identity verified by the fixed monitor policy. An unknown legacy source is left unset.</summary>
public sealed record ReplayDesktopSource(string DisplayDevice, ReplayCaptureBackend Backend);

public sealed record ReplayVideoOutput(int Width, int Height, double? AverageFps);

/// <summary>Metadata for a published clip. The available span runs from the oldest usable keyframe to the latest retained video frame.</summary>
public sealed record ReplaySaveReceipt(string Path, string Game, Guid SessionId, int RequestedSeconds,
    TimeSpan? ActualVideoDuration, TimeSpan AvailableVideoSpan, TimeSpan FirstFrameTime, TimeSpan LastFrameTime,
    long FirstSourceId, long LastSourceId, DateTimeOffset? CapturedAt, IReadOnlyList<SavedReplayMarker> Markers)
{
    public ReplayDesktopSource? DesktopSource { get; init; }
    public bool GameWindowSource { get; init; }
    // OBS is a game-window source, but not Windows Graphics Capture.
    public bool ObsGameWindowSource { get; init; }
    public bool UtilityWindowSource { get; init; }
    public bool DiscordWindowSource { get; init; }
    public string? GameContext { get; init; }
    public string? GameContextId { get; init; }
    public string SourceDescription => DescribeSource(DesktopSource, SpansCaptureEpochs, GameWindowSource, UtilityWindowSource, DiscordWindowSource, ObsGameWindowSource);

    internal static string DescribeSource(ReplayDesktopSource? desktop, bool spansEpochs, bool gameWindow = false, bool utilityWindow = false, bool discordWindow = false, bool obsGameWindow = false) =>
        discordWindow ? (spansEpochs ? "Mixed or unverified sources" : "Authorized Discord windows") :
        desktop != null ? desktop.Backend == ReplayCaptureBackend.DesktopDuplication
            ? "Entire display (Desktop Duplication)" : "Entire display (Windows Graphics Capture)"
        : utilityWindow ? "Application window (Windows Graphics Capture)"
        : obsGameWindow ? "Game window (OBS Game Capture)"
        : gameWindow ? "Game window (Windows Graphics Capture)"
        : spansEpochs ? "Mixed or unverified sources" : "Unverified source";
    public ReplayVideoOutput? VideoOutput { get; init; }
    internal bool ArchivePending { get; init; }
    internal long? ClipBytesAfterSave { get; init; }
    // Absent in historical archive manifests. Keep the original byte representation on reserialization.
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal ReplayPolicy? FollowUp { get; init; }
    // In-memory notification identity from the verified archive job. Never persisted in the receipt.
    internal Guid? ArchiveJobId { get; init; }
    // Gallery placement is complete, but retirement still needs the exact public MKV.
    internal bool ArchiveCleanupPending { get; init; }
    internal bool ShortenedAtSessionStart { get; init; }
    // Exact durable publication, never reconstructed from a later path occupant.
    internal QuickClip.Media.MediaSource? PublishedMedia { get; init; }
    internal QuickClip.Gallery.ClipDetails? PublishedDetails { get; init; }
    public bool SpansCaptureEpochs => FirstSourceId != LastSourceId;
    public bool? IsShorterThanRequested => ActualVideoDuration is TimeSpan duration ? duration < TimeSpan.FromSeconds(RequestedSeconds) : null;
}

/// <summary>Bounded session metadata. The caller serializes access with recorder lifecycle changes.</summary>
internal sealed class ReplayMarkers
{
    internal const int Capacity = 128; // matches the native receipt ABI
    internal const int MaxLabelLength = 128;
    internal sealed record Candidate(long Sequence, LiveReplayMarker Marker);

    private readonly List<Candidate> _markers = [];

    public void Clear() => _markers.Clear();

    public LiveReplayMarker? Add(CaptureEngine.ReplayPosition position, Guid sessionId, string game, string source, string? label)
    {
        label = label?.Trim();
        if (label?.Length > MaxLabelLength)
            throw new ArgumentException($"A replay marker label can have up to {MaxLabelLength} characters.", nameof(label));
        if (position.Sequence == 0) return null;
        Prune(position, sessionId);
        if (_markers.Count == Capacity) _markers.RemoveAt(0);
        var marker = new LiveReplayMarker(Guid.NewGuid(), sessionId, position.Source, Time(position.EventUs),
            Time(position.FrameUs), game, source, string.IsNullOrEmpty(label) ? null : label);
        _markers.Add(new(position.Sequence, marker));
        return marker;
    }

    /// <summary>Only a successfully published clip creates a marker for future overlapping saves.
    /// Its position is the original save request, not the later completion sound.</summary>
    internal LiveReplayMarker? AddSavedClip(CaptureEngine.ReplayPosition savedAt,
        CaptureEngine.ReplayPosition active, Guid sessionId, string game, string source)
    {
        if (savedAt.Sequence == 0 || savedAt.Session != active.Session ||
            savedAt.Sequence < active.FirstSequence || savedAt.Sequence > active.Sequence)
            return null;
        Prune(active, sessionId);
        return Add(savedAt, sessionId, game, source, "Clip saved");
    }

    public Candidate[] Snapshot(CaptureEngine.ReplayPosition position, Guid sessionId)
    {
        Prune(position, sessionId);
        return _markers.ToArray();
    }

    private void Prune(CaptureEngine.ReplayPosition position, Guid sessionId) =>
        _markers.RemoveAll(item => item.Marker.SessionId != sessionId || item.Sequence < position.FirstSequence);

    internal static IReadOnlyList<SavedReplayMarker> Match(Candidate[] candidates, CaptureEngine.ReplayAnchor[] anchors, TimeSpan? duration)
    {
        var markers = new List<SavedReplayMarker>();
        for (int i = 0; i < candidates.Length; i++)
        {
            if (anchors[i].Sequence != candidates[i].Sequence || anchors[i].OffsetUs < 0) continue;
            TimeSpan offset = Time(anchors[i].OffsetUs);
            if (duration.HasValue && offset >= duration.Value) continue;
            markers.Add(new(candidates[i].Marker, offset));
        }
        return markers.AsReadOnly();
    }

    internal static TimeSpan Time(long microseconds) => TimeSpan.FromTicks(microseconds * 10);
}

/// <summary>Current-epoch retained video interval, not elapsed recording time or a guaranteed export duration.</summary>
internal sealed record RecordingBufferStatus(long ReadyEpoch, TimeSpan Available, int TargetSeconds)
{
    internal static RecordingBufferStatus? Create(long? epoch, CaptureEngine.ReplayPosition? position,
        long retainedStart, int targetSeconds) =>
        epoch.HasValue && position is { } p && retainedStart >= 0 && p.FrameUs > retainedStart && targetSeconds > 0
            ? new(epoch.Value, ReplayMarkers.Time(p.FrameUs - retainedStart), targetSeconds) : null;
}

internal enum ReplaySaveStage { Saving, Succeeded, Failed, Cancelled }
internal sealed record ReplaySaveActivity(long Sequence, ReplaySaveStage Stage, int RequestedSeconds, TimeSpan? ActualDuration,
    long? CompletedAtMilliseconds = null);

/// <summary>Only the admitted worker changes this snapshot; a rejected duplicate cannot overwrite it.</summary>
internal sealed class ReplaySaveActivityTracker
{
    private readonly Func<long> _now;
    private long _sequence;

    internal ReplaySaveActivityTracker(Func<long>? now = null) =>
        _now = now ?? (() => Environment.TickCount64);
    private ReplaySaveActivity? _current;
    internal ReplaySaveActivity? Current => Volatile.Read(ref _current);

    internal async Task<(SavedClip Clip, ReplaySaveReceipt Receipt)?> RunAsync(int requestedSeconds,
        Func<Task<(SavedClip Clip, ReplaySaveReceipt Receipt)?>> save)
    {
        long sequence = Interlocked.Increment(ref _sequence);
        var started = new ReplaySaveActivity(sequence, ReplaySaveStage.Saving, requestedSeconds, null);
        Volatile.Write(ref _current, started);
        void Finish(ReplaySaveActivity value) => Interlocked.CompareExchange(ref _current, value, started);
        try
        {
            var result = await save().ConfigureAwait(false);
            long completedAt = _now();
            Finish(result is { } completed
                ? new(sequence, ReplaySaveStage.Succeeded, completed.Receipt.RequestedSeconds, completed.Receipt.ActualVideoDuration, completedAt)
                : new(sequence, ReplaySaveStage.Failed, requestedSeconds, null, completedAt));
            return result;
        }
        catch (OperationCanceledException)
        {
            Finish(new(sequence, ReplaySaveStage.Cancelled, requestedSeconds, null, _now()));
            throw;
        }
        catch
        {
            Finish(new(sequence, ReplaySaveStage.Failed, requestedSeconds, null, _now()));
            throw;
        }
    }
}

/// <summary>Terminal feedback expires from completion, even if a window was closed or suspended.</summary>
internal static class ReplaySaveFeedback
{
    internal static bool ShouldShow(ReplaySaveActivity? activity, long now) =>
        activity is { Stage: not ReplaySaveStage.Saving, CompletedAtMilliseconds: long completed }
        && now >= completed && now - completed < 3000;
}

/// <summary>Serializes native snapshot/mux work independently of ordered publication.
/// A slow flush or catalog write must not occupy the native replay retention slot.</summary>
internal sealed class ReplaySaveGate(long maxStagedBytes = 8L << 30, int maxOutstanding = ReplayOverlap.MaxClips)
{
    internal enum Rejection { Capacity, RetentionExpired, StagingPressure, ShuttingDown }

    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _retainedRequests;
    private bool _closing;
    private TaskCompletionSource? _snapshotsDone;
    internal (int Pending, long Bytes) Pressure
    {
        get { lock (_remuxIdleGate) return (_remuxSaveRequests, Interlocked.Read(ref _stagedBytes)); }
    }

    // Stop admitting requests before shutdown observes idle. Only already accepted
    // snapshots can still need native state. Publication drains independently.
    internal Task CloseIntake()
    {
        lock (_remuxIdleGate)
        {
            _closing = true;
            return _retainedRequests == 0 ? Task.CompletedTask :
                (_snapshotsDone ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
    }

    private void ReleaseRequest(bool entered)
    {
        lock (_remuxIdleGate)
        {
            if (entered) _gate.Release();
            if (--_retainedRequests == 0) _snapshotsDone?.TrySetResult();
        }
    }
    private readonly object _remuxIdleGate = new();
    private int _remuxSaveRequests;
    private long _remuxSaveVersion;
    private TaskCompletionSource? _idle;
    private Task _publicationTail = Task.CompletedTask;
    private long _stagedBytes;

    // Created under the snapshot gate, so publications remain ordered across
    // captures and failures. Only staging has a ring-retention deadline.
    internal sealed class SnapshotLease : IAsyncDisposable
    {
        private readonly ReplaySaveGate _owner;
        private readonly Task _previous;
        private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _released;
        private int _disposed;
        private long _bytes;

        internal SnapshotLease(ReplaySaveGate owner)
        {
            _owner = owner;
            _previous = owner._publicationTail;
            owner._publicationTail = _finished.Task;
        }

        internal Task BeginPublicationAsync(long stagedBytes = 0)
        {
            lock (_owner._remuxIdleGate)
            {
                if (_released) return _previous;
                _released = true;
                // Minimum charge bounds tiny snapshots too. The soft byte
                // budget never discards an already admitted snapshot.
                _bytes = Math.Max(1L << 20, stagedBytes);
                Interlocked.Add(ref _owner._stagedBytes, _bytes);
                _owner.ReleaseRequest(entered: true);
            }
            return _previous;
        }

        public async ValueTask DisposeAsync()
        {
            await BeginPublicationAsync().ConfigureAwait(false);
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Interlocked.Add(ref _owner._stagedBytes, -_bytes);
            _finished.TrySetResult();
        }
    }

    private sealed class RemuxSaveScope(ReplaySaveGate owner) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._remuxIdleGate)
            {
                if (--owner._remuxSaveRequests == 0)
                {
                    owner._idle?.TrySetResult();
                    owner._idle = null;
                }
            }
        }
    }

    private IDisposable TrackRemuxSave()
    {
        lock (_remuxIdleGate)
        {
            if (_remuxSaveRequests++ == 0)
                _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _remuxSaveVersion++;
        }
        return new RemuxSaveScope(this);
    }

    internal bool TryWithRemuxIdleVersion(Func<long, bool> action)
    {
        lock (_remuxIdleGate)
            return _remuxSaveRequests == 0 && action(_remuxSaveVersion);
    }

    internal Task<T?> RunRetainedAsync<T>(Func<Task<T?>> save, CancellationToken cancellationToken,
        Action onAccepted, Action<Rejection> onBusy) where T : struct =>
        RunRetainedAsync<T>(_ => save(), cancellationToken, onAccepted, onBusy);

    internal async Task<T?> RunRetainedAsync<T>(Func<SnapshotLease, Task<T?>> save, CancellationToken cancellationToken,
        Action onAccepted, Action<Rejection> onBusy) where T : struct
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task<bool>? pending = null;
        Rejection? rejection;
        IDisposable? scope = null;
        lock (_remuxIdleGate)
        {
            rejection = _closing ? Rejection.ShuttingDown :
                _retainedRequests >= 2 ? Rejection.Capacity :
                _remuxSaveRequests >= maxOutstanding || Interlocked.Read(ref _stagedBytes) >= maxStagedBytes
                    ? Rejection.StagingPressure : null;
            if (rejection == null)
            {
                // Enqueue the native wait in the same critical section as admission.
                pending = _gate.WaitAsync(TimeSpan.FromMilliseconds(750), cancellationToken);
                _retainedRequests++;
                scope = TrackRemuxSave();
            }
        }
        using var remuxSave = scope;
        if (rejection is { } reason)
        {
            onBusy(reason);
            return null;
        }
        bool entered = false;
        SnapshotLease? lease = null;
        try
        {
            try { onAccepted(); }
            finally { entered = await pending!.ConfigureAwait(false); }
            if (!entered) { onBusy(Rejection.RetentionExpired); return null; }
            if (Interlocked.Read(ref _stagedBytes) >= maxStagedBytes)
            {
                onBusy(Rejection.StagingPressure);
                return null;
            }
            lease = new SnapshotLease(this);
            return await Task.Run(() => save(lease), CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            if (lease != null) await lease.DisposeAsync().ConfigureAwait(false);
            else ReleaseRequest(entered);
        }
    }

    // Includes staged publications, not just the native snapshot slot.
    internal Task WhenIdleAsync()
    {
        lock (_remuxIdleGate) return _idle?.Task ?? Task.CompletedTask;
    }

    internal async Task<T?> RunAsync<T>(Func<Task<T?>> save, CancellationToken cancellationToken, Action? onBusy = null, Func<bool>? admit = null)
        where T : struct
    {
        using var remuxSave = TrackRemuxSave();
        if (!await _gate.WaitAsync(0, cancellationToken))
        {
            onBusy?.Invoke();
            return null;
        }
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (admit != null && !admit()) return null;
            return await Task.Run(save, admit == null ? cancellationToken : CancellationToken.None).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
}
