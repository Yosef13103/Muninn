using QuickClip.Media;

namespace QuickClip.Views;

/// <summary>One-shot stop at a selected Out point. Explicit navigation or a new range
/// starts a new pass; resuming after the stop must not immediately stop again.</summary>
internal sealed class EditorTrimPlayback
{
    private bool _armed;
    internal bool PausedAtOut { get; private set; }

    internal void Reset(double position, double end)
    {
        _armed = position < end;
        PausedAtOut = false;
    }

    internal bool ShouldPause(double position, double end, double duration,
        bool playing, bool looping, bool seeking) =>
        _armed && playing && !looping && !seeking && end < duration && position >= end;

    internal void MarkPaused()
    {
        _armed = false;
        PausedAtOut = true;
    }

    /// <summary>Sequential multi-range preview: when playback has run into the gap between two
    /// kept ranges, the start of the next kept range; otherwise null (keep playing). The lead-in
    /// before the first range and the tail after the final Out keep the single-range behaviour.</summary>
    internal static double? GapJumpTarget(IReadOnlyList<MediaRange> ranges, double position)
    {
        if (ranges.Count < 2 || !double.IsFinite(position)) return null;
        for (int i = 0; i < ranges.Count; i++)
        {
            if (position < ranges[i].Start)
                return i == 0 || ranges[i].Start - position < GapTolerance ? null : ranges[i].Start;
            if (position < ranges[i].End) return null;
        }
        return null;
    }

    /// <summary>Multi-range loop: the first kept start once playback reaches the final Out
    /// (mpv's A-B loop covers a single span only); otherwise null.</summary>
    internal static double? LoopRestartTarget(IReadOnlyList<MediaRange> ranges, double position, bool looping) =>
        looping && ranges.Count > 1 && position >= ranges[^1].End - GapTolerance ? ranges[0].Start : null;

    private const double GapTolerance = 0.001;
}
