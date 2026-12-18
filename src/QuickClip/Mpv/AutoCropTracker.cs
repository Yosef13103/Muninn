namespace QuickClip.Mpv;

/// <summary>
/// Temporal policy over <see cref="AutoCropObservation"/>s. Asymmetric by design: revealing picture is
/// immediate (any dense content outside the crop, any full-frame observation, any seek), while removing bars
/// needs several agreeing, well-spaced observations. Uncertain frames (fade, black, dark, subtitle) hold state.
/// </summary>
internal sealed class AutoCropTracker
{
    internal const int Needed = 3;
    internal const int NeededKnown = 2;
    internal const double MinSpan = 1.0;
    internal const double MinSpanKnown = .4;
    internal const int Tolerance = 2;

    private (AutoCropRect Rect, int Count, double Since)? _pending;
    private AutoCropRect? _last;
    private readonly Queue<double> _reveals = new();
    /// <summary>Reveals inside this window lengthen the next confirmation (rapidly alternating content must not flicker the view).</summary>
    internal const double FlickerWindow = 20;
    internal const double MaxBackoff = 3;
    /// <summary>
    /// Longest an applied crop is held through unusable frames (fade, black, dark scene, ambiguous edges). Past it the
    /// full frame is shown: a dark picture that replaced the letterboxed one must not stay clipped for long.
    /// </summary>
    internal const double HoldMax = 2.0;
    private double? _unsureSince;

    /// <summary>Picture rectangle currently confirmed as bars-free, or null for the whole frame.</summary>
    internal AutoCropRect? Confirmed { get; private set; }

    /// <summary>Feeds one observation taken at <paramref name="now"/> (seconds, monotonic). Returns true when <see cref="Confirmed"/> changed.</summary>
    internal bool Observe(AutoCropObservation o, double now)
    {
        var before = Confirmed;
        if (Confirmed is { } held && o.Revealed)
        {
            _pending = null; _unsureSince = null;
            // Still verified bars around everything now visible (an overlay to keep): widen at once instead of flashing the full frame.
            if (o.Kind == AutoCropKind.Bars && o.Active.Contains(held)) { Confirmed = _last = o.Active; return true; }
            _last = held; Confirmed = null; // real picture is outside the crop: show it now
            _reveals.Enqueue(now);
            return true;
        }
        switch (o.Kind)
        {
            case AutoCropKind.Blank:
            case AutoCropKind.Ambiguous:
                // Hold briefly (fade, black frame, subtitle), but never indefinitely: ambiguity favours the full picture.
                _unsureSince ??= now;
                if (Confirmed is { } c1 && now - _unsureSince.Value > HoldMax)
                {
                    _last = c1; Confirmed = null; _pending = null; _unsureSince = null;
                }
                return Confirmed != before;
            case AutoCropKind.NoBars:
                _pending = null;
                if (Confirmed is { } c0) { _last = c0; Confirmed = null; _reveals.Enqueue(now); }
                break;
            case AutoCropKind.Bars:
                OnBars(o.Active, now);
                break;
        }
        _unsureSince = null;
        return Confirmed != before;
    }

    private void OnBars(AutoCropRect r, double now)
    {
        if (Confirmed is { } c)
        {
            if (c.Near(r, Tolerance)) { _pending = null; return; }
            if (r.Contains(c)) { Confirmed = r; _last = r; _pending = null; return; } // outward only: safe at once
        }
        _pending = _pending is { } p && p.Rect.Near(r, Tolerance) ? (p.Rect, p.Count + 1, p.Since) : (r, 1, now);
        var pend = _pending.Value;
        while (_reveals.Count > 0 && now - _reveals.Peek() > FlickerWindow) _reveals.Dequeue();
        double backoff = Math.Min(MaxBackoff, .5 * _reveals.Count);
        bool known = _last is { } l && l.Near(r, Tolerance) && _reveals.Count < 2;
        if (pend.Count >= (known ? NeededKnown : Needed) && now - pend.Since >= (known ? MinSpanKnown : MinSpan) + backoff)
        {
            Confirmed = pend.Rect; _last = pend.Rect; _pending = null;
        }
    }

    /// <summary>A seek or source change: the old crop proves nothing about the new picture, so release it.</summary>
    internal bool Seek()
    {
        bool had = Confirmed != null;
        if (had) _last = Confirmed;
        Confirmed = null; _pending = null; _unsureSince = null;
        return had;
    }

    internal void Reset() { Confirmed = null; _pending = null; _last = null; _unsureSince = null; _reveals.Clear(); }
}
