using System.Text.Json;

namespace QuickClip.Web;

/// <summary>Outbound side of a transport. Implementations must be safe to call from any thread.</summary>
internal interface IBridgeTransport
{
    void Send(string json);
}

internal delegate Task<object> BridgeHandler(JsonElement parameters, CancellationToken token);

/// <summary>
/// Transport-independent request router: strict schema, bounded outstanding
/// requests, replay/duplicate rejection, cancellation of own pending requests,
/// monotonically increasing revisions and coalesced events. Owns no jobs; on
/// close it cancels pending work and stops sending.
/// </summary>
internal sealed class BridgeDispatcher : IDisposable
{
    public const int MaxOutstanding = 16;
    public const int RememberedIds = 512;

    private readonly IBridgeTransport _transport;
    private readonly Dictionary<string, BridgeHandler> _handlers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CancellationTokenSource> _pending = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly Queue<string> _seenOrder = new();
    private readonly Dictionary<string, Func<object>> _queuedEvents = new(StringComparer.Ordinal);
    private readonly List<string> _queuedOrder = [];
    private readonly Action<Action> _post;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private long _revision;
    private bool _flushScheduled;
    private bool _closed;

    /// <param name="post">Schedules an event flush (UI dispatcher in the host, inline in tests).</param>
    public BridgeDispatcher(IBridgeTransport transport, Action<Action>? post = null)
    {
        _transport = transport;
        _post = post ?? (action => action());
    }

    public long Revision => Interlocked.Read(ref _revision);
    public bool IsClosed { get { lock (_gate) return _closed; } }
    public CancellationToken Lifetime => _lifetime.Token;

    /// <summary>Exact method names currently routable, in registration order.</summary>
    public IReadOnlyList<string> Methods
    {
        get { lock (_gate) return [.. _handlers.Keys]; }
    }

    public int PendingCount { get { lock (_gate) return _pending.Count; } }

    public void Register(string method, BridgeHandler handler)
    {
        if (method == BridgeProtocol.CancelMethod) throw new ArgumentException("Reserved method.", nameof(method));
        lock (_gate)
        {
            if (_closed) throw new ObjectDisposedException(nameof(BridgeDispatcher));
            if (!_handlers.TryAdd(method, handler)) throw new InvalidOperationException("Method already registered.");
        }
    }

    /// <summary>Advances the revision for a state change and returns it.</summary>
    public long NextRevision() => Interlocked.Increment(ref _revision);

    /// <summary>
    /// Handles one inbound message. Messages from any other source are
    /// dropped without a reply so a foreign document learns nothing.
    /// </summary>
    public Task HandleAsync(string json, string? source)
    {
        if (!BridgeProtocol.IsAllowedSource(source))
        {
            Log.Event(DiagnosticCategory.General, "Web bridge dropped a message from a foreign source");
            return Task.CompletedTask;
        }
        if (IsClosed) return Task.CompletedTask;
        if (!BridgeProtocol.TryParse(json, out var request, out var parseError, out string? replyId))
        {
            if (replyId != null) Send(BridgeProtocol.Failure(replyId, parseError!));
            return Task.CompletedTask;
        }
        return request!.Method == BridgeProtocol.CancelMethod ? Task.FromResult(Cancel(request)) : RunAsync(request);
    }

    private bool Cancel(BridgeRequest request)
    {
        string target;
        try { target = new BridgeParams(request.Params, "id").String("id", BridgeProtocol.MaxIdLength); }
        catch (BridgeException ex)
        {
            Send(BridgeProtocol.Failure(request.Id, ex.Error));
            return false;
        }
        CancellationTokenSource? cts = null;
        bool fresh;
        lock (_gate)
        {
            fresh = Remember(request.Id);
            if (fresh) _pending.TryGetValue(target, out cts);
        }
        if (!fresh)
        {
            Send(BridgeProtocol.Failure(request.Id, BridgeError.DuplicateId()));
            return false;
        }
        if (!BridgeProtocol.IsValidId(target) || cts == null)
        {
            Send(BridgeProtocol.Failure(request.Id, BridgeError.NotFound()));
            return false;
        }
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        Send(BridgeProtocol.Success(request.Id, new { }));
        return true;
    }

    private async Task RunAsync(BridgeRequest request)
    {
        BridgeHandler? handler = null;
        CancellationTokenSource? cts = null;
        BridgeError? rejected = null;
        lock (_gate)
        {
            if (!Remember(request.Id)) rejected = BridgeError.DuplicateId();
            else if (!_handlers.TryGetValue(request.Method, out handler)) rejected = BridgeError.UnsupportedMethod();
            else if (_pending.Count >= MaxOutstanding) rejected = BridgeError.TooManyRequests();
            else
            {
                cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                _pending[request.Id] = cts;
            }
        }
        if (rejected != null || handler == null || cts == null)
        {
            Send(BridgeProtocol.Failure(request.Id, rejected ?? BridgeError.Internal()));
            return;
        }

        string reply;
        try
        {
            var result = await handler(request.Params, cts.Token);
            reply = cts.IsCancellationRequested
                ? BridgeProtocol.Failure(request.Id, BridgeError.Cancelled())
                : BridgeProtocol.Success(request.Id, result);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            reply = BridgeProtocol.Failure(request.Id, BridgeError.Cancelled());
        }
        catch (BridgeException ex)
        {
            reply = BridgeProtocol.Failure(request.Id, ex.Error);
        }
        catch (Exception ex)
        {
            // Never forward exception text: it can contain paths or private names.
            Log.Failure(DiagnosticCategory.General, "Web bridge method failed", ex);
            reply = BridgeProtocol.Failure(request.Id, BridgeError.Internal());
        }
        finally
        {
            lock (_gate) _pending.Remove(request.Id);
            cts.Dispose();
        }
        Send(reply);
    }

    // Bounded replay window: an id may never be reused while remembered.
    private bool Remember(string id)
    {
        if (!_seen.Add(id)) return false;
        _seenOrder.Enqueue(id);
        while (_seenOrder.Count > RememberedIds) _seen.Remove(_seenOrder.Dequeue());
        return true;
    }

    /// <summary>
    /// Queues an event. Repeated publishes of the same event before the flush
    /// coalesce to the latest data; each delivered event gets a new revision.
    /// </summary>
    public void Publish(string name, Func<object> data)
    {
        bool schedule;
        lock (_gate)
        {
            if (_closed) return;
            if (!_queuedEvents.ContainsKey(name)) _queuedOrder.Add(name);
            _queuedEvents[name] = data;
            schedule = !_flushScheduled;
            _flushScheduled = true;
        }
        if (schedule) _post(Flush);
    }

    private void Flush()
    {
        List<(string Name, Func<object> Data)> events;
        lock (_gate)
        {
            _flushScheduled = false;
            if (_closed) return;
            events = [.. _queuedOrder.Select(name => (name, _queuedEvents[name]))];
            _queuedOrder.Clear();
            _queuedEvents.Clear();
        }
        foreach (var (name, data) in events)
        {
            object payload;
            try { payload = data(); }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.General, "Web bridge event could not be built", ex);
                continue;
            }
            Send(BridgeProtocol.Event(name, NextRevision(), payload));
        }
    }

    private void Send(string json)
    {
        if (IsClosed) return;
        try { _transport.Send(json); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            Log.Failure(DiagnosticCategory.General, "Web bridge could not deliver a message", ex);
        }
    }

    /// <summary>Cancels pending requests, drops queued events and stops all delivery. Idempotent.</summary>
    public void Close()
    {
        CancellationTokenSource[] pending;
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            pending = [.. _pending.Values];
            _queuedEvents.Clear();
            _queuedOrder.Clear();
        }
        try { _lifetime.Cancel(); } catch (ObjectDisposedException) { }
        foreach (var cts in pending)
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        Close();
        _lifetime.Dispose();
    }
}
