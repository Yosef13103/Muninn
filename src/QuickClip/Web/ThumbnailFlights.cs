namespace QuickClip.Web;

// A request acquires its usual admission slots and verified handles before
// joining. Only the origin's producer takes an additional reference; each
// caller can cancel independently without releasing a live decoder's leases.
internal sealed class ThumbnailReadLeases : IDisposable
{
    private readonly object gate = new();
    private readonly List<Action> releases = [];
    private int references = 1;
    private bool ownerReleased;
    internal void Add(Action release)
    {
        lock (gate)
        {
            if (ownerReleased || references != 1) throw new InvalidOperationException("Lease already shared or released.");
            releases.Add(release);
        }
    }
    internal IDisposable Retain()
    {
        lock (gate)
        {
            if (ownerReleased) throw new ObjectDisposedException(nameof(ThumbnailReadLeases));
            references++;
            return new Share(this);
        }
    }
    private sealed class Share(ThumbnailReadLeases owner) : IDisposable
    {
        private ThumbnailReadLeases? held = owner;
        public void Dispose() => Interlocked.Exchange(ref held, null)?.Release();
    }
    public void Dispose()
    {
        lock (gate)
        {
            if (ownerReleased) return;
            ownerReleased = true;
        }
        Release();
    }
    private void Release()
    {
        lock (gate) { if (--references != 0) return; }
        Exception? failure = null;
        for (int i = releases.Count - 1; i >= 0; i--)
        {
            try { releases[i](); }
            catch (Exception ex) { failure ??= ex; }
        }
        releases.Clear();
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}

internal sealed class ThumbnailFlights<TKey, T> where TKey : notnull
{
    private sealed class Flight
    {
        internal readonly CancellationTokenSource Stop = new();
        internal readonly TaskCompletionSource<T> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Waiters;
        internal Task Cancellation = Task.CompletedTask;
    }
    private readonly object gate = new();
    private readonly Dictionary<TKey, Flight> active = [];

    internal Task<T> JoinAsync(TKey key, ThumbnailReadLeases leases,
        Func<CancellationToken, Task<T>> produce, CancellationToken token)
    {
        Flight flight;
        IDisposable? producerLease = null;
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (!active.TryGetValue(key, out var existing))
            {
                producerLease = leases.Retain();
                flight = new Flight();
                active.Add(key, flight);
            }
            else flight = existing;
            flight.Waiters++;
        }
        if (producerLease != null) _ = ProduceAsync(producerLease);
        return WaitAsync();

        async Task<T> WaitAsync()
        {
            try { return await flight.Result.Task.WaitAsync(token).ConfigureAwait(false); }
            finally
            {
                lock (gate)
                {
                    if (--flight.Waiters == 0 && RemoveCurrent())
                        flight.Cancellation = flight.Stop.CancelAsync();
                }
            }
        }

        // Called under gate. A cancelled flight may finish after a new flight
        // for this key starts; it must never remove the replacement.
        bool RemoveCurrent() =>
            active.TryGetValue(key, out var current) && ReferenceEquals(current, flight) && active.Remove(key);

        async Task ProduceAsync(IDisposable retained)
        {
            try
            {
                T result;
                try { result = await produce(flight.Stop.Token).ConfigureAwait(false); }
                finally
                {
                    Task cancellation;
                    lock (gate) { RemoveCurrent(); cancellation = flight.Cancellation; }
                    try { await cancellation.ConfigureAwait(false); }
                    finally { try { flight.Stop.Dispose(); } finally { retained.Dispose(); } }
                }
                flight.Result.TrySetResult(result);
            }
            catch (OperationCanceledException ex) { flight.Result.TrySetCanceled(ex.CancellationToken); }
            catch (Exception ex)
            {
                flight.Result.TrySetException(ex);
                _ = flight.Result.Task.Exception;
            }
        }
    }
}