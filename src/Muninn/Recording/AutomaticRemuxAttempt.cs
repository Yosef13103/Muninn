using Muninn.Library;
using Muninn.Media;

namespace Muninn.Recording;

// Distinguish recorder refusal from a failed media operation or a user cancellation.
internal sealed class AutomaticRemuxDeferredException : OperationCanceledException { }

// Only the dispatcher interrupts/disposes. The worker claims publication atomically.
// Cancellation callbacks run off the dispatcher; disposal waits for them to drain.
internal sealed class AutomaticRemuxAttempt((long Capture, long Save) idle) : IAsyncDisposable
{
    private const int Preparing = 0;
    private const int Interrupted = 1;
    private const int Committing = 2;
    private const int Busy = 3;
    private readonly CancellationTokenSource _stop = new();
    private Task _cancellation = Task.CompletedTask;
    private int _phase = Preparing;

    internal (long Capture, long Save) Idle { get; } = idle;
    internal CancellationToken Token => _stop.Token;
    internal bool WasInterrupted => Volatile.Read(ref _phase) is Interrupted or Busy;
    internal bool TryBeginCommit() =>
        Interlocked.CompareExchange(ref _phase, Committing, Preparing) == Preparing;

    // The worker can lose either idle check between dispatcher ticks. Never cancel
    // from inside the recorder gate or retry a claim that already won.
    internal void RequireAdmission(bool admitted)
    {
        if (admitted) return;
        if (Interlocked.CompareExchange(ref _phase, Busy, Preparing) == Committing)
            throw new InvalidOperationException("Automatic remux already claimed publication.");
        throw new AutomaticRemuxDeferredException();
    }

    internal bool RecorderBusy => Volatile.Read(ref _phase) == Busy;

    internal bool ShouldRetry(LibraryIndex.RemuxResult? result) =>
        RecorderBusy && result is { RecoveryPending: false } &&
        (result.Status == LibraryIndex.RemuxStatus.NotStarted ||
         result is { Status: LibraryIndex.RemuxStatus.Cancelled, Deferred: true });

    internal void Interrupt(bool recorderBusy = false)
    {
        if (Interlocked.CompareExchange(ref _phase, recorderBusy ? Busy : Interrupted, Preparing) == Preparing)
            _cancellation = _stop.CancelAsync();
    }

    public async ValueTask DisposeAsync()
    {
        try { await _cancellation.ConfigureAwait(false); }
        finally { _stop.Dispose(); }
    }
}

// Dispatcher-confined; no background work or timer when the queue is empty.
internal sealed class AutomaticRemuxQueue<T> where T : struct
{
    // Bound retained receipt data independently of the single media worker.
    internal const int Capacity = 256;
    private readonly Queue<T> _pending = new();
    private (long Capture, long Save)? _idle;
    internal int Count => _pending.Count;
    internal bool TryEnqueue(T item, bool active)
    {
        if (_pending.Count + (active ? 1 : 0) >= Capacity) return false;
        _pending.Enqueue(item);
        return true;
    }
    internal bool TryTake((long Capture, long Save)? idle, out T item, Func<T, bool>? ready = null)
    {
        item = default;
        if (_pending.Count == 0 || idle == null || _idle != idle)
        {
            _idle = _pending.Count == 0 ? null : idle;
            return false;
        }
        _idle = null;
        for (int remaining = _pending.Count; remaining > 0; remaining--)
        {
            var candidate = _pending.Dequeue();
            if (ready == null || ready(candidate)) { item = candidate; return true; }
            _pending.Enqueue(candidate);
        }
        return false;
    }
    internal void Clear() { _pending.Clear(); _idle = null; }
}

// Dispatcher-owned. A running receipt keeps its slot until cancellation callbacks
// drain, so even a full backlog can put it back without evicting another save.
internal sealed class AutomaticRemuxScheduler
{
    private readonly AutomaticRemuxQueue<(ReplaySaveReceipt Receipt, long Queued)> _queue = new();
    private readonly HashSet<MediaSource> _accepted = [];
    private (ReplaySaveReceipt Receipt, long Queued) _running;
    private bool _stopped;
    internal AutomaticRemuxAttempt? Active { get; private set; }
    internal int Count => _accepted.Count;
    internal MediaSource? Running => Active == null ? null : _running.Receipt.PublishedMedia;

    internal bool TryEnqueue(ReplaySaveReceipt receipt, long queued)
    {
        if (_stopped || receipt.PublishedMedia is not { Stamp.Identity: not null } media ||
            receipt.PublishedDetails?.RecordingSessionId != receipt.SessionId || receipt.SessionId == Guid.Empty ||
            !SavedRecordingFolders.Paths.Equals(receipt.Path, media.Path) ||
            !Path.GetExtension(media.Path).Equals(".mkv", StringComparison.OrdinalIgnoreCase))
            return false;
        if (_accepted.Contains(media)) return true;
        if (!_queue.TryEnqueue((receipt, queued), Active != null)) return false;
        _accepted.Add(media);
        return true;
    }

    internal AutomaticRemuxAttempt? TryStart((long Capture, long Save)? idle,
        out (ReplaySaveReceipt Receipt, long Queued) work, Func<Guid, bool>? ready = null,
        Func<MediaSource, bool>? viewed = null)
    {
        work = default;
        if (Active != null || !_queue.TryTake(idle, out work, entry => (ready == null || ready(entry.Receipt.SessionId)) &&
            viewed?.Invoke(entry.Receipt.PublishedMedia!) != true) || idle is not { } stamp) return null;
        _running = work;
        return Active = new AutomaticRemuxAttempt(stamp);
    }

    internal void Finish(bool retry)
    {
        if (!_stopped && retry && Active!.RecorderBusy)
        {
            if (!_queue.TryEnqueue(_running, active: false))
                throw new InvalidOperationException("Lost the reserved automatic remux slot.");
        }
        else
            _accepted.Remove(_running.Receipt.PublishedMedia!);
        _running = default;
        Active = null;
    }

    internal void Stop()
    {
        _stopped = true;
        _queue.Clear();
        _accepted.Clear();
        Active?.Interrupt();
    }
}
