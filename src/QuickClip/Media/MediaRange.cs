using System.Text.Json.Serialization;

namespace QuickClip.Media;

/// <summary>One kept span of the source timeline, in source seconds.</summary>
public readonly record struct MediaRange(double Start, double End)
{
    [JsonIgnore]
    public double Length => End - Start;
}

/// <summary>Validation and deterministic normalization for an ordered set of kept ranges.</summary>
public static class MediaRanges
{
    public const int MaxCount = 64;
    public const double MinLength = 0.05;
    // Rounding slack for values that went through text boxes, JSON and mpv.
    private const double Epsilon = 0.000001;
    // Only neighbours that differ by rounding are one continuous span. Any wider positive gap is
    // real excluded footage and stays a cut, however short: joining it would silently export it.
    // Shared by the export graph and metadata mapping so both see the same kept ranges.
    internal const double ExactTouch = Epsilon;

    /// <summary>Null when the ranges are chronological, non-overlapping, finite, long enough
    /// and inside <paramref name="duration"/> (when it is known); otherwise a user-facing reason.</summary>
    public static string? Validate(IReadOnlyList<MediaRange>? ranges, double duration = double.PositiveInfinity)
    {
        if (ranges is not { Count: > 0 }) return "Select at least one range to keep.";
        if (ranges.Count > MaxCount) return $"Keep at most {MaxCount} ranges.";
        double previous = 0;
        for (int i = 0; i < ranges.Count; i++)
        {
            var range = ranges[i];
            if (!double.IsFinite(range.Start) || !double.IsFinite(range.End))
                return "A selected range has no valid time.";
            if (range.Start < -Epsilon || range.End > duration + 0.001)
                return "A selected range is outside the clip.";
            if (range.Length < MinLength - Epsilon)
                return "A selected range is empty or too short.";
            if (i > 0 && range.Start < previous - Epsilon)
                return "Selected ranges overlap or are out of order.";
            previous = range.End;
        }
        return null;
    }

    public static bool IsValid(IReadOnlyList<MediaRange>? ranges, double duration = double.PositiveInfinity) =>
        Validate(ranges, duration) == null;

    /// <summary>Insert a distinct kept part into the nearest available gap.
    /// Prefer the gap containing the playhead; leave a millisecond between
    /// adjacent parts so export normalization cannot merge their boundaries.</summary>
    internal static bool TryAddInGap(IReadOnlyList<MediaRange> ranges,double duration,double playhead,
        out MediaRange[] result,out int index)
    {
        result=ranges.ToArray();index=-1;
        if(!double.IsFinite(duration)||duration<=0||!IsValid(ranges,duration)||ranges.Count>=MaxCount)return false;
        playhead=double.IsFinite(playhead)?Math.Clamp(playhead,0,duration):0;
        const double separation=.001;
        double distance=double.PositiveInfinity;
        MediaRange chosen=default;
        for(int i=0;i<=ranges.Count;i++)
        {
            double start=i==0?0:ranges[i-1].End+separation;
            double end=i==ranges.Count?duration:ranges[i].Start-separation;
            if(end-start<MinLength-Epsilon)continue;
            double gapStart=i==0?0:ranges[i-1].End;
            double gapEnd=i==ranges.Count?duration:ranges[i].Start;
            double cost=playhead<gapStart?gapStart-playhead:playhead>gapEnd?playhead-gapEnd:0;
            if(cost>distance)continue;
            distance=cost;index=i;chosen=new(start,end);
        }
        if(index<0)return false;
        var next=ranges.ToList();next.Insert(index,chosen);
        if(!IsValid(next,duration)){index=-1;return false;}
        result=next.ToArray();return true;
    }

    public static double TotalDuration(IReadOnlyList<MediaRange> ranges)
    {
        double total = 0;
        foreach (var range in ranges) total += range.Length;
        return total;
    }

    /// <summary>Validated ranges with exactly-touching neighbours (within rounding) joined, every
    /// positive gap kept as a cut, and values clamped
    /// to [0, duration]. Throws <see cref="ExportException"/> for anything ambiguous.</summary>
    public static MediaRange[] Normalize(IReadOnlyList<MediaRange>? ranges, double duration = double.PositiveInfinity)
    {
        if (Validate(ranges, duration) is { } error) throw new ExportException(error);
        var result = new List<MediaRange>(ranges!.Count);
        foreach (var raw in ranges!)
        {
            var range = new MediaRange(Math.Max(0, raw.Start), Math.Min(duration, raw.End));
            if (result.Count > 0 && range.Start - result[^1].End <= ExactTouch)
                result[^1] = result[^1] with { End = Math.Max(result[^1].End, range.End) };
            else result.Add(range);
        }
        return result.ToArray();
    }

    /// <summary>
    /// The export span for an editor selection. One kept range: the legacy active In/Out with no ranges, so
    /// single-range exports (and their keyframe-snapped copies) are unchanged. Several: the outer kept bounds
    /// and an independent copy of the ranges, so the excluded gaps are never exported.
    /// </summary>
    public static (double Start, double End, MediaRange[]? Ranges) ForExport(
        IReadOnlyList<MediaRange> ranges, double inPoint, double outPoint)
    {
        if (ranges is not { Count: > 1 }) return (inPoint, outPoint, null);
        var copy = ranges.ToArray();
        return (copy[0].Start, copy[^1].End, copy);
    }

    /// <summary>
    /// Output time of a source time using the same half-open [Start, End) rule as a single-range
    /// trim's bookmarks, or null when it falls in a gap, outside every range or is not finite.
    /// </summary>
    public static double? ToOutputTime(IReadOnlyList<MediaRange> ranges, double sourceTime)
    {
        if (!double.IsFinite(sourceTime)) return null;
        double offset = 0;
        foreach (var range in ranges)
        {
            if (sourceTime >= range.Start && sourceTime < range.End) return offset + (sourceTime - range.Start);
            offset += range.Length;
        }
        return null;
    }
}
