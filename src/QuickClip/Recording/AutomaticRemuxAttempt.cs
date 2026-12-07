namespace QuickClip.Recording;

// Only the dispatcher interrupts/disposes. The worker claims publication atomically.
// Cancellation callbacks run off the dispatcher; disposal waits for them to drain.
internal sealed class AutomaticRemuxAttempt((long Capture, long Save) idle) : IAsyncDisposable
{
    private const int Preparing = 0;
    private const int Interrupted = 1;
    private const int Committing = 2;
    private readonly CancellationTokenSource _stop = new();
    private Task _cancellation = Task.CompletedTask;
    private int _phase = Preparing;

    internal (long Capture, long Save) Idle { get; } = idle;
    internal CancellationToken Token => _stop.Token;
    internal bool WasInterrupted => Volatile.Read(ref _phase) == Interrupted;
    internal bool TryBeginCommit() =>
        Interlocked.CompareExchange(ref _phase, Committing, Preparing) == Preparing;

    internal void Interrupt()
    {
        if (Interlocked.CompareExchange(ref _phase, Interrupted, Preparing) == Preparing)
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
    private readonly Queue<T> _pending = new();
    private (long Capture, long Save)? _idle;
    internal int Count => _pending.Count;
    internal bool TryEnqueue(T item, bool active)
    {
        if (_pending.Count + (active ? 1 : 0) >= 4) return false;
        _pending.Enqueue(item);
        return true;
    }
    internal bool TryTake((long Capture, long Save)? idle, out T item)
    {
        item = default;
        if (_pending.Count == 0 || idle == null || _idle != idle)
        {
            _idle = idle;
            return false;
        }
        _idle = null;
        return _pending.TryDequeue(out item);
    }
    internal void Clear() { _pending.Clear(); _idle = null; }
}