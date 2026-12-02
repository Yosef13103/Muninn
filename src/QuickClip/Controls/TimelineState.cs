using QuickClip.Media;

namespace QuickClip.Controls;

/// <summary>Shared time model for the ruler and the waveform lanes: duration, playhead, kept ranges and the zoomed view.
/// <see cref="In"/>/<see cref="Out"/> always describe the active range; the familiar single-range
/// edits act on it and stay between its neighbours, so ranges remain chronological and non-overlapping.</summary>
public sealed class TimelineState
{
    public const double MinSelection = MediaRanges.MinLength;
    private const double MinSpan = 0.25;
    private const double DefaultAddedRange = 5;

    private readonly List<MediaRange> _ranges = [new(0, 1)];

    public TimelineState() => Ranges = _ranges.AsReadOnly();

    public double Duration { get; private set; }
    public double Position { get; private set; }
    public double In
    {
        get => _ranges[ActiveIndex].Start;
        private set => _ranges[ActiveIndex] = _ranges[ActiveIndex] with { Start = value };
    }
    public double Out
    {
        get => _ranges[ActiveIndex].End;
        private set => _ranges[ActiveIndex] = _ranges[ActiveIndex] with { End = value };
    }
    /// <summary>Kept ranges in chronological order; never empty.</summary>
    public IReadOnlyList<MediaRange> Ranges { get; }
    public int ActiveIndex { get; private set; }
    public bool HasMultipleRanges => _ranges.Count > 1;
    public double KeptStart => _ranges[0].Start;
    public double KeptEnd => _ranges[^1].End;
    public double KeptDuration => MediaRanges.TotalDuration(_ranges);
    private double LowerBound => ActiveIndex > 0 ? _ranges[ActiveIndex - 1].End : 0;
    private double UpperBound => ActiveIndex < _ranges.Count - 1 ? _ranges[ActiveIndex + 1].Start : Duration;
    public double ViewStart { get; private set; }
    public double ViewEnd { get; private set; } = 1;
    public double ViewSpan => ViewEnd - ViewStart;

    /// <summary>View, duration or in/out changed: everything must redraw.</summary>
    public event Action? Changed;
    /// <summary>Only the playhead moved.</summary>
    public event Action? PositionChanged;
    /// <summary>In or out point changed (by the user or programmatically).</summary>
    public event Action? SelectionChanged;

    public void Reset(double duration)
    {
        Duration = Math.Max(duration, 0.001);
        Position = 0;
        SingleRange();
        ViewStart = 0;
        ViewEnd = Duration;
        Changed?.Invoke();
        SelectionChanged?.Invoke();
        PositionChanged?.Invoke();
    }

    public void UpdateDuration(double duration)
    {
        if (duration <= 0 || Math.Abs(duration - Duration) < 0.0005) return;
        bool outAtEnd = Math.Abs(KeptEnd - Duration) < 0.0005;
        bool fullView = ViewStart <= 0 && Math.Abs(ViewEnd - Duration) < 0.0005;
        Duration = duration;
        if (outAtEnd) _ranges[^1] = _ranges[^1] with { End = Duration };
        // A shorter source drops ranges that no longer fit; the survivors keep their order.
        for (int i = _ranges.Count - 1; i >= 0; i--)
        {
            double end = Math.Min(_ranges[i].End, Duration);
            var range = new MediaRange(Math.Min(_ranges[i].Start, end), end);
            if (range.Length < MinSelection && _ranges.Count > 1)
            {
                _ranges.RemoveAt(i);
                if (i < ActiveIndex) ActiveIndex--;
            }
            else _ranges[i] = range;
        }
        ActiveIndex = Math.Clamp(ActiveIndex, 0, _ranges.Count - 1);
        if (_ranges.Count == 1 && _ranges[0].Length < MinSelection)
            _ranges[0] = new(0, Duration); // the single-range behaviour: fall back to the whole clip
        if (fullView) ViewEnd = Duration;
        ClampView();
        Changed?.Invoke();
        SelectionChanged?.Invoke();
    }

    public void SetPosition(double t)
    {
        t = Math.Clamp(t, 0, Duration);
        if (t == Position) return;
        Position = t;
        PositionChanged?.Invoke();
    }

    public void SetIn(double t)
    {
        // The active range never crosses its neighbours.
        double lower = LowerBound, upper = UpperBound;
        if (upper - lower < MinSelection) { FillSlot(lower, upper); return; }
        t = Math.Clamp(double.IsFinite(t) ? t : lower, lower, upper);
        if (t > Out - MinSelection) Out = upper;
        In = Math.Max(lower, Math.Min(t, Out - MinSelection));
        NotifySelection();
    }

    public void SetOut(double t)
    {
        double lower = LowerBound, upper = UpperBound;
        if (upper - lower < MinSelection) { FillSlot(lower, upper); return; }
        t = Math.Clamp(double.IsFinite(t) ? t : upper, lower, upper);
        if (t < In + MinSelection) In = lower;
        Out = Math.Min(upper, Math.Max(t, In + MinSelection));
        NotifySelection();
    }

    /// <summary>Drag helpers that never push the other handle around.</summary>
    public void DragIn(double t)
    {
        double lower = LowerBound, max = Out - MinSelection;
        if (!double.IsFinite(t)) return;
        In = max < lower ? lower : Math.Clamp(t, lower, max);
        NotifySelection();
    }

    public void DragOut(double t)
    {
        double upper = UpperBound, min = In + MinSelection;
        if (!double.IsFinite(t)) return;
        Out = min > upper ? upper : Math.Clamp(t, min, upper);
        NotifySelection();
    }

    // Media shorter than the minimum selection: the active range is the whole available slot.
    private void FillSlot(double lower, double upper)
    {
        _ranges[ActiveIndex] = new(lower, Math.Max(lower, upper));
        NotifySelection();
    }

    /// <summary>Back to one range covering the whole clip.</summary>
    public void ResetSelection()
    {
        SingleRange();
        NotifySelection();
    }

    /// <summary>Inside a range, splits it at the playhead (both halves stay at least
    /// <see cref="MinSelection"/>); in a gap, adds a range there. The new range becomes active.</summary>
    public bool AddRange()
    {
        if (_ranges.Count >= MediaRanges.MaxCount) return false;
        double t = Position;
        int inside = RangeAt(t);
        if (inside >= 0)
        {
            var range = _ranges[inside];
            if (t - range.Start < MinSelection || range.End - t < MinSelection) return false;
            _ranges[inside] = range with { End = t };
            _ranges.Insert(inside + 1, new(t, range.End));
            ActiveIndex = inside + 1;
        }
        else
        {
            int next = _ranges.FindIndex(r => r.Start > t);
            if (next < 0) next = _ranges.Count;
            double lower = next > 0 ? _ranges[next - 1].End : 0;
            double upper = next < _ranges.Count ? _ranges[next].Start : Duration;
            if (upper - lower < MinSelection) return false;
            double start = Math.Clamp(t, lower, upper - MinSelection);
            _ranges.Insert(next, new(start, Math.Min(upper, start + DefaultAddedRange)));
            ActiveIndex = next;
        }
        NotifySelection();
        return true;
    }

    /// <summary>Removes the active range; the last remaining range cannot be removed.</summary>
    public bool RemoveActiveRange()
    {
        if (_ranges.Count <= 1) return false;
        _ranges.RemoveAt(ActiveIndex);
        ActiveIndex = Math.Min(ActiveIndex, _ranges.Count - 1);
        NotifySelection();
        return true;
    }

    public void SelectRange(int index)
    {
        if (index < 0 || index >= _ranges.Count || index == ActiveIndex) return;
        ActiveIndex = index;
        NotifySelection();
    }

    /// <summary>Index of the kept range containing <paramref name="t"/>, or -1 in a gap.
    /// A shared boundary belongs to the later range.</summary>
    public int RangeAt(double t)
    {
        for (int i = _ranges.Count - 1; i >= 0; i--)
            if (t >= _ranges[i].Start && t <= _ranges[i].End) return i;
        return -1;
    }

    /// <summary>The excluded spans of the source: before, between and after the kept ranges.</summary>
    public IEnumerable<MediaRange> ExcludedSpans()
    {
        double previous = 0;
        foreach (var range in _ranges)
        {
            if (range.Start > previous) yield return new(previous, range.Start);
            previous = Math.Max(previous, range.End);
        }
        if (previous < Duration) yield return new(previous, Duration);
    }

    /// <summary>The range handle under <paramref name="x"/>. The active range's handles win,
    /// matching the single-range behaviour; otherwise the nearest handle of another range.</summary>
    public (int Index, bool IsOut)? HandleAt(double x, double width, double grab)
    {
        double xi = TimeToX(In, width), xo = TimeToX(Out, width);
        if (Math.Abs(x - xo) <= grab && Math.Abs(x - xo) <= Math.Abs(x - xi)) return (ActiveIndex, true);
        if (Math.Abs(x - xi) <= grab) return (ActiveIndex, false);
        (int, bool)? best = null;
        double distance = grab;
        for (int i = 0; i < _ranges.Count; i++)
        {
            if (i == ActiveIndex) continue;
            double a = Math.Abs(x - TimeToX(_ranges[i].Start, width)), b = Math.Abs(x - TimeToX(_ranges[i].End, width));
            if (a <= distance) { distance = a; best = (i, false); }
            if (b < distance) { distance = b; best = (i, true); }
        }
        return best;
    }

    /// <summary>Replaces all ranges when they are valid for this duration; otherwise leaves the selection unchanged.</summary>
    public bool SetRanges(IReadOnlyList<MediaRange> ranges, int active = 0)
    {
        if (!MediaRanges.IsValid(ranges, Duration)) return false;
        _ranges.Clear();
        foreach (var range in ranges) _ranges.Add(new(Math.Max(0, range.Start), Math.Min(Duration, range.End)));
        ActiveIndex = Math.Clamp(active, 0, _ranges.Count - 1);
        NotifySelection();
        return true;
    }

    private void SingleRange()
    {
        _ranges.Clear();
        _ranges.Add(new(0, Duration));
        ActiveIndex = 0;
    }

    private void NotifySelection()
    {
        Changed?.Invoke();
        SelectionChanged?.Invoke();
    }

    public void SetView(double start, double end)
    {
        double span = Math.Clamp(end - start, Math.Min(MinSpan, Duration), Duration);
        ViewStart = start;
        ViewEnd = start + span;
        ClampView();
        Changed?.Invoke();
    }

    public void ZoomAt(double anchorTime, double factor)
    {
        double span = Math.Clamp(ViewSpan * factor, Math.Min(MinSpan, Duration), Duration);
        double ratio = ViewSpan > 0 ? (anchorTime - ViewStart) / ViewSpan : 0.5;
        SetView(anchorTime - ratio * span, anchorTime - ratio * span + span);
    }

    public void Pan(double seconds) => SetView(ViewStart + seconds, ViewEnd + seconds);

    public void Fit() => SetView(0, Duration);

    /// <summary>Pages the view so the playhead stays visible while playing.</summary>
    public void Follow(double t)
    {
        if (ViewSpan >= Duration - 0.001) return;
        if (t > ViewEnd || t < ViewStart)
            SetView(t - ViewSpan * 0.05, t + ViewSpan * 0.95);
    }

    private void ClampView()
    {
        double span = ViewEnd - ViewStart;
        if (ViewStart < 0) { ViewStart = 0; ViewEnd = span; }
        if (ViewEnd > Duration) { ViewEnd = Duration; ViewStart = Math.Max(0, Duration - span); }
    }

    public double TimeToX(double t, double width) => ViewSpan <= 0 ? 0 : (t - ViewStart) / ViewSpan * width;

    public double XToTime(double x, double width) => width <= 0 ? 0 : Math.Clamp(ViewStart + x / width * ViewSpan, 0, Duration);

    internal static double ClampEditorHeight(double available, double requested)
    {
        double minimum = Math.Min(available, 112);
        return Math.Clamp(requested, minimum, Math.Max(minimum, available - 145));
    }
}
