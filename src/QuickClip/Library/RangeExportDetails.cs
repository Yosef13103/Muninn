using QuickClip.Gallery;
using QuickClip.Media;

namespace QuickClip.Library;

/// <summary>
/// Source-to-output metadata mapping for an export. A single span keeps the legacy
/// <see cref="ClipDetails.ForExport"/> behavior exactly. Several disjoint kept ranges map each
/// timeline-positioned item (bookmarks, including saved-clip event marks) by the sum of the
/// preceding kept durations; items inside an excluded gap are dropped, never clamped onto a
/// neighbouring range. Capture time and all non-timeline details are inherited unchanged, so the
/// output stays anchored at the original capture just like a single-range trim.
/// </summary>
internal static class RangeExportDetails
{
    internal static ClipDetails ForExport(ClipDetails details, ExportRequest request) =>
        request.Ranges is IReadOnlyList<MediaRange> { Count: > 1 } ranges
            ? request.OrderedPartCrops!=null?ForOrderedParts(details,ranges):ForRanges(details, ranges)
            : details.ForExport(request.Start, request.End);

    private static ClipDetails ForOrderedParts(ClipDetails details,IReadOnlyList<MediaRange> ranges)
    {
        if(EditorParts.ValidateRanges(ranges) is {} error)throw new ExportException(error);
        var inherited=details.ForExport(ranges.Min(r=>r.Start),ranges.Max(r=>r.End));
        var marks=new List<Gallery.ClipBookmark>();
        double offset=0;
        foreach(var r in ranges)
        {
            foreach(var mark in details.Bookmarks.Where(m=>m.Seconds>=r.Start&&m.Seconds<r.End).OrderBy(m=>m.Seconds))
                marks.Add(mark with{Seconds=offset+mark.Seconds-r.Start});
            offset+=r.Length;
        }
        return inherited with{Bookmarks=marks.ToArray()};
    }

    /// <summary>Throws <see cref="ExportException"/> for invalid ranges; never falls back to the outer span.</summary>
    internal static ClipDetails ForRanges(ClipDetails details, IReadOnlyList<MediaRange> ranges)
    {
        var kept = MediaRanges.Normalize(ranges);
        // Inherit every non-timeline field and clear the cached duration exactly as a single trim does.
        var inherited = details.ForExport(kept[0].Start, kept[^1].End);
        // Inside QuickClip.Library the bare name binds to the library index's bookmark; clip
        // details carry the gallery sidecar bookmark.
        var marks = new List<Gallery.ClipBookmark>(details.Bookmarks.Length);
        foreach (var mark in details.Bookmarks)
            if (OutputTime(kept, mark.Seconds) is { } seconds) marks.Add(mark with { Seconds = seconds });
        return inherited with { Bookmarks = marks.ToArray() };
    }

    /// <summary>
    /// Output position of a source time using the same half-open [Start, End) rule as a single-range
    /// trim, or null when it falls in a gap or outside every kept range.
    /// </summary>
    internal static double? OutputTime(IReadOnlyList<MediaRange> kept, double sourceTime) =>
        MediaRanges.ToOutputTime(kept, sourceTime);
}
