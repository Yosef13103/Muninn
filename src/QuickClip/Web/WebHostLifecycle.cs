namespace QuickClip.Web;

internal enum WebHostPhase { Idle, Creating, Navigating, Ready, Suspended, Closing, Closed, Failed }

/// <summary>
/// Pure lifecycle owner for one web UI instance. Enforces legal transitions
/// (create → navigate → ready ⇄ suspended → closing → closed; recreate only
/// after closed/failed) and that core subscriptions are attached exactly once
/// per instance and always detached on close. Closing the UI never touches the
/// recorder, AppHost or background jobs: it only releases what the UI owns.
/// </summary>
internal sealed class WebHostLifecycle
{
    private readonly object _gate = new();
    private readonly List<Action> _detach = [];
    private int _generation;

    public WebHostPhase Phase { get; private set; } = WebHostPhase.Idle;
    public int Generation { get { lock (_gate) return _generation; } }
    public int SubscriptionCount { get { lock (_gate) return _detach.Count; } }
    public event Action<WebHostPhase>? PhaseChanged;

    public bool TryBeginCreate()
    {
        lock (_gate)
        {
            if (Phase is not (WebHostPhase.Idle or WebHostPhase.Closed or WebHostPhase.Failed)) return false;
            if (_detach.Count != 0) return false; // a previous instance leaked subscriptions
            _generation++;
            SetLocked(WebHostPhase.Creating);
        }
        Raise();
        return true;
    }

    public bool BeginNavigate() => Move(WebHostPhase.Creating, WebHostPhase.Navigating);
    public bool MarkReady() => Move(WebHostPhase.Navigating, WebHostPhase.Ready);
    public bool Suspend() => Move(WebHostPhase.Ready, WebHostPhase.Suspended);
    public bool Resume() => Move(WebHostPhase.Suspended, WebHostPhase.Ready);

    /// <summary>A navigation away from the allowed document returns to Navigating until ui.ready arrives again.</summary>
    public bool Renavigate()
    {
        lock (_gate)
        {
            if (Phase is not (WebHostPhase.Ready or WebHostPhase.Suspended)) return false;
            SetLocked(WebHostPhase.Navigating);
        }
        Raise();
        return true;
    }

    public void Fail()
    {
        lock (_gate)
        {
            if (Phase is WebHostPhase.Closed or WebHostPhase.Failed) return;
            SetLocked(WebHostPhase.Failed);
        }
        DetachAll();
        Raise();
    }

    /// <summary>Attaches a core subscription for this instance; the detach action runs exactly once on close.</summary>
    public bool Attach(Action attach, Action detach)
    {
        lock (_gate)
        {
            if (Phase is not (WebHostPhase.Creating or WebHostPhase.Navigating or WebHostPhase.Ready or WebHostPhase.Suspended))
                return false;
            attach();
            _detach.Add(detach);
            return true;
        }
    }

    /// <summary>Idempotent. Returns true only for the call that performed the close.</summary>
    public bool Close()
    {
        lock (_gate)
        {
            if (Phase is WebHostPhase.Closing or WebHostPhase.Closed) return false;
            SetLocked(WebHostPhase.Closing);
        }
        Raise();
        DetachAll();
        lock (_gate) SetLocked(WebHostPhase.Closed);
        Raise();
        return true;
    }

    private void DetachAll()
    {
        Action[] detach;
        lock (_gate)
        {
            detach = [.. _detach];
            _detach.Clear();
        }
        foreach (var action in detach)
            try { action(); }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.General, "Web host could not detach a subscription", ex); }
    }

    private bool Move(WebHostPhase from, WebHostPhase to)
    {
        lock (_gate)
        {
            if (Phase != from) return false;
            SetLocked(to);
        }
        Raise();
        return true;
    }

    private void SetLocked(WebHostPhase phase) => Phase = phase;
    private void Raise() => PhaseChanged?.Invoke(Phase);
}
