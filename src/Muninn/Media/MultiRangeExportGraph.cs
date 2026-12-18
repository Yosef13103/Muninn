using System.Globalization;
using System.Text;

namespace Muninn.Media;

/// <summary>
/// Resolves an export's kept ranges and builds the filtergraph that joins several of them:
/// every range is trimmed independently from one decoded input, its timestamps restart at zero,
/// and all ranges are concatenated in order so nothing from the gaps reaches the output.
/// </summary>
internal static class MultiRangeExportGraph
{
    // Only values that differ by rounding are one continuous span. Anything wider is a real
    // excluded gap and stays a cut, however short.
    private const double ExactTouch = MediaRanges.ExactTouch;
    // Agreement allowed between an explicit Start/End and the outer bounds of the ranges.
    private const double BoundsSlack = 0.001;

    private static string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>
    /// The request in the form the builder works with. Null ranges: the request as it is (legacy Start/End).
    /// One effective range: a legacy request over that range, so the existing single-span arguments are used.
    /// Several: Start/End are set to the outer bounds and <see cref="ExportRequest.Ranges"/> holds the
    /// normalized ranges. Throws <see cref="ExportException"/> for invalid or ambiguous ranges.
    /// </summary>
    public static ExportRequest Resolve(ExportRequest r)
    {
        if(r.Ranges==null)
        {
            if(r.OrderedPartCrops!=null)throw new ExportException("Part crops require multiple ranges.");
            return r;
        }
        double duration = r.Media.Duration > 0 && double.IsFinite(r.Media.Duration) ? r.Media.Duration : double.PositiveInfinity;
        // The same normalization the metadata mapping uses, so bookmarks and media agree on every cut.
        MediaRange[] kept;
        if(r.OrderedPartCrops is {} crops)
        {
            if(crops.Count!=r.Ranges.Count||crops.Count<2||r.Crop!=null||r.Media.Video is not {} v||
                crops.Any(c=>!EditorParts.ValidCrop(c,v.Width,v.Height))||
                EditorParts.ValidateRanges(r.Ranges,duration)!=null)
                throw new ExportException("Invalid ordered part ranges or crops.");
            kept=r.Ranges.Select(x=>new MediaRange(Math.Max(0,x.Start),Math.Min(duration,x.End))).ToArray();
        }
        else kept=MediaRanges.Normalize(r.Ranges,duration);

        double first=kept.Min(x=>x.Start),last=kept.Max(x=>x.End);
        bool legacyUnset = Math.Abs(r.Start) < ExactTouch && Math.Abs(r.End) < ExactTouch;
        bool legacyMatches = Math.Abs(r.Start - first) <= BoundsSlack && Math.Abs(r.End - last) <= BoundsSlack;
        if (!legacyUnset && !legacyMatches)
            throw new ExportException("The in and out points don't match the selected ranges. Reselect the ranges and export again.");

        if (kept.Length == 1) return r with { Start = first, End = last, Ranges = null };
        return r with { Start = first, End = last, Ranges = kept };
    }

    /// <summary>Resolve without throwing: invalid ranges leave the request as it was.</summary>
    public static ExportRequest ResolveOrSelf(ExportRequest r)
    {
        try { return Resolve(r); }
        catch (ExportException) { return r; }
    }

    /// <summary>True when the export joins more than one separate range (invalid ranges count by their raw number).</summary>
    public static bool JoinsRanges(ExportRequest r) =>
        r.Ranges != null && ResolveOrSelf(r).Ranges is { Count: > 1 };

    // Shared by automatic crop previews and the final ordered export.
    internal static string PartFilters(VideoStreamInfo video, EditCrop? crop, (int W, int H) canvas)
    {
        string filters = crop is { } c ? $",crop={c.W}:{c.H}:{c.X}:{c.Y}" : "";
        int w = crop?.W ?? video.Width, h = crop?.H ?? video.Height;
        double scale = Math.Min(canvas.W / (double)w, canvas.H / (double)h);
        int fw = Math.Clamp((int)Math.Floor(w * scale + 1e-6) / 2 * 2, 2, canvas.W);
        int fh = Math.Clamp((int)Math.Floor(h * scale + 1e-6) / 2 * 2, 2, canvas.H);
        if (fw != w || fh != h) filters += $",scale={fw}:{fh}:flags=lanczos";
        // Align chroma to even offsets; the difference is at most one pixel.
        if (fw != canvas.W || fh != canvas.H)
            filters += $",pad={canvas.W}:{canvas.H}:{(canvas.W-fw)/4*2}:{(canvas.H-fh)/4*2}:black";
        return filters + ",setsar=1";
    }

    /// <summary>
    /// Adds the trim/concat stage for a resolved multi-range request. The input is opened at
    /// <see cref="ExportRequest.Start"/> for the full outer span, so range times are relative to it.
    /// Outputs <c>[mvcat]</c> for the video (when <paramref name="video"/> is set) and
    /// <c>[macat{i}]</c> for each of <paramref name="audioStreams"/>, in order; each label must be consumed once.
    /// </summary>
    public static void AddSegments(ExportRequest r, VideoStreamInfo? video, IReadOnlyList<int> audioStreams, List<string> graph, IReadOnlyDictionary<int,string[]>? external = null)
    {
        var ranges = r.Ranges ?? throw new InvalidOperationException("The request has no ranges to join.");
        int n = ranges.Count;
        if (n < 2) throw new InvalidOperationException("Joining needs at least two ranges.");
        if (video == null && audioStreams.Count == 0)
            throw new ExportException("Nothing to export: no video, and every audio track is unchecked.");
        double origin = r.Start;

        string Bounds(MediaRange range) => $"start={F(range.Start - origin)}:end={F(range.End - origin)}";

        if (video != null)
        {
            var split = new StringBuilder($"[0:{video.Index}]split={n}");
            for (int k = 0; k < n; k++) split.Append($"[mv{k}]");
            graph.Add(split.ToString());
            for(int k=0;k<n;k++)
            {
                string filters="";
                if(r.OrderedPartCrops is {} crops&&r.PartCanvas is {} canvas)
                    filters = PartFilters(video, crops[k], canvas);
                if (r.FramedParts is {} parts && r.PartCanvas is {} output)
                {
                    string zoom = FrameFilters.Zoom(parts.Parts[k], video.Width, video.Height, output, origin);
                    if (zoom.Length != 0) filters += "," + zoom;
                }
                graph.Add($"[mv{k}]trim={Bounds(ranges[k])}{filters},setpts=PTS-STARTPTS[mvs{k}]");
            }
        }
        for (int o = 0; o < audioStreams.Count; o++)
        {
            if (external != null && external.TryGetValue(o, out var placements))
            {
                for (int k = 0; k < n; k++) graph.Add($"{placements[k]}[mas{o}_{k}]");
                continue;
            }
            var split = new StringBuilder($"[0:{audioStreams[o]}]asplit={n}");
            for (int k = 0; k < n; k++) split.Append($"[ma{o}_{k}]");
            graph.Add(split.ToString());
            for (int k = 0; k < n; k++)
                graph.Add($"[ma{o}_{k}]atrim={Bounds(ranges[k])},asetpts=PTS-STARTPTS[mas{o}_{k}]");
        }

        // One concat over every stream keeps each segment's video and audio together: concat
        // takes each segment's longest stream and pads a shorter audio stream with silence, so
        // the streams cannot drift apart across cuts.
        var concat = new StringBuilder();
        for (int k = 0; k < n; k++)
        {
            if (video != null) concat.Append($"[mvs{k}]");
            for (int o = 0; o < audioStreams.Count; o++) concat.Append($"[mas{o}_{k}]");
        }
        concat.Append($"concat=n={n}:v={(video != null ? 1 : 0)}:a={audioStreams.Count}");
        if (video != null) concat.Append("[mvcat]");
        for (int o = 0; o < audioStreams.Count; o++) concat.Append($"[macat{o}]");
        graph.Add(concat.ToString());
    }
}
