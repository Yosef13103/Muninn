using System.Globalization;
using System.Text.RegularExpressions;
using Muninn.Mpv;

namespace Muninn.Media;

internal sealed record FrameAnalysis(EditCrop? Fixed, FrameSpan[] Spans, bool Overflow)
{
    internal EditorParts Apply(EditorParts parts, bool dynamicZoom, VideoStreamInfo video, bool separate = false)
    {
        var part = parts.Selected;
        if (part.Framing is { Dynamic: null })
            throw new ExportException("Turn off Manual Zoom first. Your framing is unchanged.");
        if (dynamicZoom)
        {
            if (Overflow) throw new ExportException("Too many scene changes. Select a shorter Part.");
            part = part with { Framing = PartFraming.Auto(Spans) };
            var canvas = separate ? (part.Crop?.W ?? video.Width,part.Crop?.H ?? video.Height)
                : parts.Canvas(video.Width,video.Height);
            if (FrameFilters.Zoom(part,video.Width,video.Height,canvas,0).Length == 0)
                throw new ExportException("No stable zoom would enlarge the picture on this canvas.");
        }
        else
        {
            if (part.Crop != null) throw new ExportException("Clear this Part’s crop first.");
            if (Fixed == null) throw new ExportException("No stable bars to remove. Manual crops and the original are unchanged.");
            part = part.WithCrop(Fixed);
        }
        return parts with { Parts = parts.Parts.Select(p => p.Id == part.Id ? part : p).ToArray() };
    }
}

// bbox runs before downsampling. Keep only the current run, fixed union and bounded span list.
internal sealed partial class FrameScan(int width, int height, MediaRange range, bool preserve)
{
    private readonly List<FrameSpan> spans = [];
    private AutoCropRect? fixedUnion, run;
    private bool veto, overflow;
    private int frames, count;
    private double first, last = -1;

    [GeneratedRegex(@"\] n:(\d+) pts:(-?\d+) pts_time:\S+(?: x1:(\d+) x2:(\d+) y1:(\d+) y2:(\d+))?")]
    private static partial Regex Bounds();

    internal double Read(string metadata, AutoCropFrame frame)
    {
        var m = Bounds().Match(metadata);
        int Value(int i) => int.Parse(m.Groups[i].Value,CultureInfo.InvariantCulture);
        if (!m.Success || Value(1) != frames) throw new ExportException("Could not match analysis timestamps.");
        double time = range.Start + long.Parse(m.Groups[2].Value,CultureInfo.InvariantCulture) / 1_000_000d;
        if (time <= last || time < range.Start-.000002) throw new ExportException("Invalid video timestamps.");
        var observation = AutoCropDetector.Analyze(frame,preserveOverlays:preserve);
        AutoCropRect? active = null;
        if (observation.Kind == AutoCropKind.Bars && m.Groups[3].Success)
        {
            var safe = AutoCropDetector.ToSource(observation.Active,frame.Width,frame.Height,width,height);
            // At reduced resolution refine only a verified edge within the detector's
            // safety margin. Never chase a distant bright object into a dark picture.
            int Edge(int margin,int observed,int size,int sampled)
            {
                int exact = observed & ~1;
                if (preserve && exact < margin) return exact;
                return margin > 0 && size > sampled && exact >= margin &&
                    exact-margin <= Math.Ceiling(3d*size/sampled)+2 ? exact : margin;
            }
            int x = Edge(safe.X,Value(3),width,frame.Width);
            int y = Edge(safe.Y,Value(5),height,frame.Height);
            int right = Edge(width-safe.Right,width-Value(4)-1,width,frame.Width);
            int bottom = Edge(height-safe.Bottom,height-Value(6)-1,height,frame.Height);
            if ((x|y|right|bottom)!=0) active = new(x,y,width-x-right,height-y-bottom);
        }
        Observe(time,active);
        return Math.Clamp((time-range.Start)/range.Length,0,.99);
    }

    internal void Observe(double time, AutoCropRect? active)
    {
        frames++;
        if (active is not {} picture)
        {
            veto = true;
            FinishRun();
        }
        else
        {
            fixedUnion = Union(fixedUnion,picture);
            if (run is {} previous && !previous.Near(picture,AutoCropTracker.Tolerance*2)) FinishRun();
            if (count++ == 0) first = time;
            run = Union(run,picture);
        }
        last = time;
    }

    private static AutoCropRect Union(AutoCropRect? prior, AutoCropRect r)
    {
        if (prior is not {} a) return r;
        int x=Math.Min(a.X,r.X), y=Math.Min(a.Y,r.Y);
        return new(x,y,Math.Max(a.Right,r.Right)-x,Math.Max(a.Bottom,r.Bottom)-y);
    }

    private void FinishRun()
    {
        // Offline confirmation can backdate a stable run to its first safe frame.
        if (run is {} r && count >= AutoCropTracker.Needed && last-first >= AutoCropTracker.MinSpanKnown)
        {
            if (spans.Count == PartFraming.MaxSpans) overflow = true;
            else spans.Add(new(first,last,new(r.X,r.Y,r.W,r.H)));
        }
        count = 0;
        run = null;
    }

    internal FrameAnalysis Finish()
    {
        FinishRun();
        EditCrop? crop = !veto && frames >= AutoCropTracker.Needed && fixedUnion is {} r &&
            (r.W != width || r.H != height) ? new(r.X,r.Y,r.W,r.H) : null;
        return new(crop,spans.ToArray(),overflow);
    }
}
