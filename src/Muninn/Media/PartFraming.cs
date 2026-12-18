using System.Globalization;
using Muninn.Mpv;

namespace Muninn.Media;

// Pan is the fraction of available travel, -1 at left/top and +1 at right/bottom.
internal readonly record struct ZoomPoint(double Scale, double X = 0, double Y = 0)
{
    internal bool Valid => Scale is >= 1 and <= 3 && X is >= -1 and <= 1 && Y is >= -1 and <= 1;
}

// Both ends are decoded source PTS, inclusive. No zoom in unobserved gaps.
internal readonly record struct FrameSpan(double First, double Last, EditCrop Picture);
internal sealed record PartFraming(ZoomPoint Start, ZoomPoint? End = null, FrameSpan[]? Dynamic = null)
{
    internal const int MaxSpans = 48;
    internal static PartFraming Auto(FrameSpan[] spans) => new(new(1), Dynamic: spans);

    internal bool Valid(int width, int height)
    {
        if (!Start.Valid || End is { Valid: false }) return false;
        if (Dynamic == null) return true;
        if (Dynamic.Length is 0 or > MaxSpans || End != null || Start != new ZoomPoint(1)) return false;
        double last = -1;
        foreach (var span in Dynamic)
        {
            if (!double.IsFinite(span.First) || !double.IsFinite(span.Last) || span.First < 0 ||
                span.First <= last || span.Last < span.First || span.Picture == null ||
                !EditorParts.ValidCrop(span.Picture, width, height)) return false;
            last = span.Last;
        }
        return true;
    }
}

internal static class FrameFilters
{
    private static string F(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    // Same lavfi chain for mpv and FFmpeg. Apply after the retained crop and canvas fit,
    // before rebasing timestamps for concat. Only the input's seek origin differs.
    internal static string Zoom(EditorPart part, int width, int height, (int W,int H) canvas, double origin)
    {
        if (part.Framing is not {} framing) return "";
        var (w,h) = canvas;
        string scale, x, y;
        double maximum;
        if (framing.Dynamic is {} spans)
        {
            int sw = part.Crop?.W ?? width, sh = part.Crop?.H ?? height;
            var steps = new List<(string Gate, double Gain, int X, int Y)>();
            foreach (var span in spans)
            {
                if (span.Last < part.Range.Start || span.First >= part.Range.End) continue;
                var p = span.Picture;
                var active = new AutoCropRect(p.X,p.Y,p.W,p.H);
                if (!AutoCropGeometry.Beneficial(sw,sh,1,active,w,h,false)) continue;
                var fit = AutoCropGeometry.Evaluate(sw,sh,1,active,w,h);
                // Leave two output pixels per edge for chroma alignment and scale rounding.
                double gain = Math.Min(3, fit.Gain * (1 - 4d / Math.Min(w,h)));
                if (gain <= 1) continue;
                int Offset(int size, int source, double center)
                {
                    int scaledWidth = (int)Math.Round(w * gain / 2,MidpointRounding.AwayFromZero) * 2;
                    int scaled = (int)Math.Round(size * (double)scaledWidth / w / 2,MidpointRounding.AwayFromZero) * 2;
                    int fitted = (int)Math.Floor(source * fit.SourceScale + 1e-6) / 2 * 2;
                    double pos = ((size - fitted) / 4 * 2 + center * fitted / source) * scaled / size;
                    return Math.Clamp((int)Math.Round((pos - size / 2d) / 2) * 2, 0, scaled - size);
                }
                string gate = $"between(t,{F(span.First-origin-.000002)},{F(span.Last-origin+.000002)})";
                steps.Add((gate,gain,Offset(w,sw,p.X+p.W/2d),Offset(h,sh,p.Y+p.H/2d)));
            }
            if (steps.Count == 0) return "";
            maximum = steps.Max(s => s.Gain);
            scale = "1" + string.Concat(steps.Select(s => $"+{F(s.Gain-1)}*{s.Gate}"));
            x = "0" + string.Concat(steps.Select(s => $"+{s.X}*{s.Gate}"));
            y = "0" + string.Concat(steps.Select(s => $"+{s.Y}*{s.Gate}"));
        }
        else
        {
            var a = framing.Start;
            var b = framing.End ?? a;
            maximum = Math.Max(a.Scale,b.Scale);
            if (maximum == 1) return "";
            string progress = $"clip((t-({F(part.Range.Start-origin)}))/{F(part.Range.Length)},0,1)";
            string Mix(double start, double end) => start == end ? F(start) : $"({F(start)}+({F(end-start)})*{progress})";
            scale = Mix(a.Scale,b.Scale);
            string scaledWidth = $"round({w/2}*({scale}))";
            string Offset(string travel, double start, double end) =>
                $"2*round(({travel})*{Mix((start+1)/2,(end+1)/2)})";
            x = Offset($"{scaledWidth}-{w/2}",a.X,b.X);
            y = Offset($"round({scaledWidth}*{h}/{w})-{h/2}",a.Y,b.Y);
        }
        // crop clamps against the link dimensions negotiated at graph configuration,
        // when t is NaN. Negotiate the maximum, then use exact per-frame offsets.
        if ((long)w*h*maximum*maximum > 67_108_864 || ((w|h)&1)!=0)
            throw new ExportException("Zoom needs an even canvas and a smaller zoom or resolution.");
        string size = $"2*round({w/2}*if(isnan(t),{F(maximum)},({scale})))";
        return $"scale=w='{size}':h=-2:eval=frame:flags=bilinear,crop={w}:{h}:'{x}':'{y}',setsar=1";
    }
}
