namespace Muninn.Recording;

public enum RecordingMode { Off, Armed, GameTriggered, ManualDesktop, Unavailable, Recovering, Companion, Utility }

// This timer applies only to verified game-window captures that can safely
// keep running while minimized. It never grants a display or starts a graph.
internal sealed class MinimizedGameSuspension
{
    internal const int MaxCustomSeconds=3600;
    internal static bool ValidCustomSeconds(int seconds)=>seconds is >=1 and <=MaxCustomSeconds;
    // Applications, utility rules and Discord have independent capture
    // policies; the default game timeout never applies to those sources.
    internal static bool AppliesTo(GameCaptureObservation? game)=>game?.VerifiedTarget!=null;
    internal static int TimeoutSeconds(AppSettings s)=>s.LinkMinimizedTimeoutToReplay
        ?Math.Clamp(s.BufferSeconds,1,RecordingPresets.MaxBufferSeconds)
        :Math.Clamp(s.MinimizedGameTimeoutSeconds,1,MaxCustomSeconds);

    internal WindowOwner? Owner { get; private set; }
    internal WindowOwner? RetainOwner(AppSettings settings, string? manualDisplay, WindowOwner? activeGame) =>
        settings.RecordingEnabled && settings.SuspendMinimizedGames && manualDisplay == null
            ? activeGame ?? Owner : null;
    private long since;
    private bool suspended;
    internal bool Observe(WindowOwner? owner,bool minimized,bool enabled,long now,int seconds)
    {
        if(!enabled||!minimized||owner==null){Reset();return false;}
        if(Owner!=owner){Reset();Owner=owner;since=now;}
        else if(now<since) since=now;
        // A timeout edit must not restart a retired graph for the same still-
        // minimized window. Only restore, policy disable or a new owner resets it.
        suspended |= now-since >= (long)Math.Clamp(seconds,1,MaxCustomSeconds)*1000;
        return suspended;
    }
    internal void Reset(){Owner=null;since=0;suspended=false;}
}

internal sealed record CaptureDisplay(string Device, string Identity);

internal sealed record CaptureActivation(CaptureDisplay Display, WindowOwner? GameOwner = null, string? GameId = null)
{
    public RecordingMode Mode => GameOwner.HasValue ? RecordingMode.GameTriggered : RecordingMode.ManualDesktop;
}

/// <summary>Owns one graph and its replay buffer. The recorder serializes commands and observations.</summary>
internal sealed class RecordingLifecycle(Func<CaptureActivation, string?> start, Action stop, TimeProvider? clock = null,
    Func<bool>? canRetry = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private CaptureActivation? _active;
    private CaptureActivation? _lastGame;
    private CaptureActivation? _failed;
    private string? _failure;
    private long _failedAt;
    private int _retrySeconds;
    public RecordingMode Mode { get; private set; }
    public string? Error { get; private set; }
    internal bool DisplayDenied { get; private set; }
    internal WindowOwner? ActiveGame => _active?.GameOwner;

    // A retired graph cannot be recreated from a minimized observation. A retained
    // graph must match every original binding, including the physical display.
    internal bool CanKeepPaused(GameCaptureObservation game, IReadOnlyList<MonitorInfo> displays,
        Func<WindowOwner, string?> windowDisplay, Func<string, bool> permits) =>
        _active is { GameOwner: not null } active && permits(active.Display.Identity) &&
        CaptureSourcePolicy.MatchesGameActivation(active, game, displays, windowDisplay);

    public void Reconcile(bool enabled, string? manualIdentity, GameCaptureObservation? game,
        IReadOnlyList<MonitorInfo> displays, Func<WindowOwner, string?> windowDisplay, Func<string, bool> allowsGameDisplay, bool retainGameAcrossDisplays = false)
    {
        CaptureActivation? desired = null;
        string? unavailable = null;
        DisplayDenied = false;
        if (!enabled || (game?.VerifiedTarget != null && _lastGame?.GameOwner is { } prior &&
            (prior.ProcessId != game.Owner.ProcessId || prior.Started != game.Owner.Started || _lastGame.GameId != game.Match.Entry?.Id)))
            _lastGame = null;

        if (enabled && manualIdentity != null)
        {
            if (Monitors.FindPhysicalDisplay(displays, manualIdentity) is { } display)
                desired = new(new(display.DeviceName, manualIdentity));
            else unavailable = "The authorized desktop display is disconnected.";
        }
        else if (enabled && game?.VerifiedTarget != null)
        {
            // Windows may relocate a game when its display disconnects. Hold the prior
            // physical identity until it returns or this game session ends.
            if (_lastGame is { } last && Monitors.FindPhysicalDisplay(displays, last.Display.Identity) == null)
                unavailable = "The game display disconnected. Reconnect it or restart the game to resume capture.";
            else if (CaptureSourcePolicy.ResolveGameDisplay(game, displays, windowDisplay) is not { CaptureIdentity: { } identity } display)
                unavailable = $"{AppProfile.Name} cannot verify which physical display contains the game.";
            else if (!allowsGameDisplay(identity))
            {
                DisplayDenied = true;
                unavailable = "The game's display needs permission. Open Settings → Recording and allow recording on that display.";
            }
            else desired = new(new(display.DeviceName, identity), game.Owner, game.Match.Entry?.Id);
        }

        // Game-hook sessions follow the same verified owner across authorized displays.
        if (retainGameAcrossDisplays && _active is { GameOwner: not null } active &&
            desired is { GameOwner: not null } next && active.GameOwner == next.GameOwner &&
            active.GameId == next.GameId && allowsGameDisplay(active.Display.Identity))
            _active = next;
        if (desired != _active) StopGraph();
        if (desired != _failed) ClearFailure();
        Error = unavailable;

        if (!enabled) Mode = RecordingMode.Off;
        else if (desired == null) Mode = unavailable == null ? RecordingMode.Armed : RecordingMode.Unavailable;
        else if (desired == _failed && _active == null &&
            (_retrySeconds < 0 || _clock.GetElapsedTime(_failedAt) < TimeSpan.FromSeconds(_retrySeconds)))
        {
            Error = _failure;
            Mode = _retrySeconds < 0 ? RecordingMode.Unavailable : RecordingMode.Recovering;
        }
        else
        {
            if (_active == null)
            {
                Error = start(desired);
                if (Error == null) _active = desired;
                else ScheduleRetry(desired, Error);
            }
            if (_active?.GameOwner != null) _lastGame = _active;
            if (Error == null) Mode = desired.Mode;
        }
    }

    // A source can move away and back between polls. Native video invalidates the
    // old graph on the first mismatch, so even the same desired source needs a new buffer.
    public void InvalidateGraph() => StopGraph();

    // The target can disappear and return between two observations. Retire all
    // packets, then let normal reconciliation recheck the owner and display.
    internal bool RetireHiddenWindow(CaptureEngine.VideoLoss loss)
    {
        if (_active?.GameOwner == null ||
            loss is not (CaptureEngine.VideoLoss.WindowMinimized or CaptureEngine.VideoLoss.WindowHidden)) return false;
        InvalidateGraph();
        ClearFailure();
        return true;
    }

    public void FailActive(string message)
    {
        if (_active == null) return;
        var failed = _active;
        StopGraph();
        ScheduleRetry(failed, message);
    }

    public void MarkHealthy() => ClearFailure();

    private void ScheduleRetry(CaptureActivation failed, string message)
    {
        _retrySeconds = canRetry?.Invoke() == false ? -1 : Math.Min(_retrySeconds <= 0 ? 2 : _retrySeconds * 2, 30);
        (_failed, _failure, _failedAt) = (failed, message, _clock.GetTimestamp());
        Error = message;
        Mode = _retrySeconds < 0 ? RecordingMode.Unavailable : RecordingMode.Recovering;
    }

    private void ClearFailure() => (_failed, _failure, _retrySeconds) = (null, null, 0);

    public void Reset(bool forgetGame = true)
    {
        StopGraph();
        ClearFailure();
        if (forgetGame) _lastGame = null;
        Error = null;
        Mode = RecordingMode.Off;
        DisplayDenied = false;
    }

    private void StopGraph()
    {
        if (_active == null) return;
        stop();
        _active = null;
    }
}
