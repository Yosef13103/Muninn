namespace Muninn.Recording;

/// <summary>A fixed-window capture that works but has no new picture. <see cref="Retained"/> is earlier video still in
/// memory. Only an explicit replay save can use the retained epoch. Markers and recording starts need live video.</summary>
internal sealed record QuietReplay(TimeSpan Retained)
{
    internal long? SaveEpoch { get; init; }

    // Shorter gaps are ordinary low frame rates or a graph that is still starting.
    internal const long MinimumQuietUs = 250_000;

    internal static QuietReplay? From(bool ready, CaptureEngine.WindowCaptureStatus? status) =>
        !ready && status is { Frames: > 0, QuietUs: >= MinimumQuietUs } quiet
            ? new(ReplayMarkers.Time(Math.Max(0, quiet.RetainedUs))) : null;
}

/// <summary>
/// Windows Graphics Capture is silent both for an unchanged window and for a session that died. After a long silence
/// this takes the existing bounded motion sample of the same authorized window: only a window that visibly kept changing
/// while the capture received nothing is a failure. Unchanged content just backs off. One probe runs at a time, off the
/// caller's thread. Not thread-safe; the Recorder serializes calls.
/// </summary>
internal sealed class QuietWindowWatch
{
    internal const long ProbeAfterQuietUs = 10_000_000;
    internal const long BackoffMs = 30_000, MaxBackoffMs = 300_000;

    private (long Session, long Source) _source;
    private long _nextProbeAt = long.MinValue;
    private long _backoff = BackoffMs;
    private Task<CaptureRecoveryPolicy.Motion?>? _probe;
    private (CaptureRecoveryPolicy.Target Target, long Frames) _probed;

    internal bool ProbePending => _probe is { IsCompleted: false };

    /// <summary>True once when the capture is confirmed dead. The caller retires the graph through its lifecycle.</summary>
    internal bool Observe(long nowMs, CaptureEngine.WindowCaptureStatus? status, bool permitted, WindowOwner owner,
        string displayIdentity, Func<CaptureRecoveryPolicy.Target, CaptureRecoveryPolicy.Motion?> probe)
    {
        if (status is not { Session: > 0, Source: > 0 } current) return false;
        if (_source != (current.Session, current.Source))
        {
            _source = (current.Session, current.Source);
            (_nextProbeAt, _backoff) = (long.MinValue, BackoffMs);
        }
        var target = new CaptureRecoveryPolicy.Target(new(current.Session, current.Source, 0), owner, displayIdentity);
        bool quiet = permitted && target.Valid && current is { Frames: > 0, QuietUs: >= ProbeAfterQuietUs };

        if (_probe is { } pending)
        {
            if (!pending.IsCompleted) return false;
            _probe = null;
            // A result belongs to one owner, display and source; a retired graph's probe says nothing about this one.
            if (_probed.Target != target) return false;
            var motion = pending.IsCompletedSuccessfully ? pending.Result : null;
            if (pending.IsFaulted) _ = pending.Exception;
            // Any real frame since the probe started proves the capture alive.
            if (quiet && _probed.Frames == current.Frames &&
                motion is { Complete: true, Changes: >= 2 } seen && seen.Target == target)
                return true;
            _nextProbeAt = nowMs + _backoff;
            _backoff = Math.Min(_backoff * 2, MaxBackoffMs);
            return false;
        }

        if (!quiet || nowMs < _nextProbeAt) return false;
        _probed = (target, current.Frames);
        _probe = Task.Run(() => probe(target));
        return false;
    }
}
