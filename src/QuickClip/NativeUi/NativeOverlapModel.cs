using System.Globalization;
using QuickClip.Recording;

namespace QuickClip.NativeUi;

/// <summary>Presentation facts for the overlap review. Everything here is derived from the recorded
/// packet-proof timelines already returned by the search; it authorizes nothing. Packet equality is
/// checked natively when the owner combines.</summary>
internal static class NativeOverlapModel
{
    /// <summary>Position and length as fractions of the shared axis.</summary>
    internal readonly record struct Segment(double Left,double Width,bool Shared);
    internal sealed record Lane(ReplayOverlap.Candidate Clip,bool Included,Segment[] Segments,long SharedUs);
    internal sealed record Plan(Lane[] Lanes,Segment? Result,long RepeatedUs,long UnionUs,long? EstimatedBytes);
    internal sealed record Separate(ReplayOverlap.Candidate Clip,Segment Segment,string Reason);

    /// <summary>Stable identity of one offered group, independent of offer order.</summary>
    internal static string Key(ReplayOverlap.Group group)=>string.Join("|",group.Clips
        .Select(c=>c.Row.Details.IndexId?.ToString("N")??c.Media.Path).Order(StringComparer.Ordinal));

    private static long Length(ReplayOverlap.Candidate clip)=>Math.Max(0,clip.Manifest.LastUs-clip.Manifest.FirstUs);

    private static long Union(IEnumerable<ReplayOverlap.Candidate> clips)
    {
        long total=0,end=long.MinValue;
        foreach(var clip in clips.OrderBy(c=>c.Manifest.FirstUs))
        {
            long from=Math.Max(clip.Manifest.FirstUs,end),to=clip.Manifest.LastUs;
            if(to>from){total+=to-from;end=to;}
        }
        return total;
    }

    /// <summary>Footage present in more than one of these clips, counted once per extra copy.</summary>
    internal static long RepeatedUs(IReadOnlyCollection<ReplayOverlap.Candidate> clips)=>clips.Sum(Length)-Union(clips);

    /// <param name="valid">Whether the existing selection rule accepted the included clips. A result
    /// bar and size estimate are shown only for an accepted selection.</param>
    internal static Plan Build(ReplayOverlap.Group group,IReadOnlyCollection<ReplayOverlap.Candidate> included,bool valid)
    {
        long start=group.FirstUs,span=Math.Max(1,group.LastUs-start);
        var chosen=group.Clips.Where(c=>included.Contains(c,ReferenceEqualityComparer.Instance)).ToArray();
        Segment At(long from,long to,bool shared)=>new((from-start)/(double)span,(to-from)/(double)span,shared);
        var lanes=group.Clips.Select(clip=>
        {
            long first=clip.Manifest.FirstUs,last=clip.Manifest.LastUs;
            if(!chosen.Contains(clip,ReferenceEqualityComparer.Instance))
                return new Lane(clip,false,[At(first,last,false)],0);
            var others=chosen.Where(c=>!ReferenceEquals(c,clip)).ToArray();
            var edges=others.SelectMany(c=>new[]{c.Manifest.FirstUs,c.Manifest.LastUs})
                .Where(e=>e>first&&e<last).Append(first).Append(last).Distinct().Order().ToArray();
            var parts=new List<(long From,long To,bool Shared)>();
            for(int i=0;i+1<edges.Length;i++)
            {
                long from=edges[i],to=edges[i+1];
                bool shared=others.Any(c=>c.Manifest.FirstUs<=from&&c.Manifest.LastUs>=to);
                if(parts.Count>0&&parts[^1].Shared==shared)parts[^1]=(parts[^1].From,to,shared);
                else parts.Add((from,to,shared));
            }
            return new Lane(clip,true,parts.Select(p=>At(p.From,p.To,p.Shared)).ToArray(),
                parts.Where(p=>p.Shared).Sum(p=>p.To-p.From));
        }).ToArray();
        long union=Union(chosen);
        Segment? result=valid&&chosen.Length>=2?At(chosen.Min(c=>c.Manifest.FirstUs),chosen.Max(c=>c.Manifest.LastUs),false):null;
        // Only standard MP4 output has a size that follows from the selected originals.
        long? estimate=null;
        if(result!=null&&chosen.All(c=>c.IsStandard&&c.Media.Stamp.Bytes>0&&Length(c)>0))
            estimate=(long)(chosen.Sum(c=>(double)c.Media.Stamp.Bytes)/chosen.Sum(c=>(double)Length(c))*union);
        return new(lanes,result,chosen.Sum(Length)-union,union,estimate);
    }

    /// <summary>Clips found by the same search that cover the same wall-clock time but belong to a
    /// different recording stream, so they are shown and never offered.</summary>
    internal static Separate[] SeparateRows(ReplayOverlap.Group group,IEnumerable<ReplayOverlap.Candidate> candidates,int maximum=4)
    {
        var first=group.Clips[0];
        var start=first.Row.Details.CapturedAt;
        double span=Math.Max(1,group.LastUs-group.FirstUs)/1_000_000d;
        if(start==default)return [];
        var members=group.Clips.Select(c=>c.Media.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows=new List<Separate>();
        foreach(var clip in candidates.OrderBy(c=>c.Row.Details.CapturedAt))
        {
            bool sameStream=clip.Manifest.Session==first.Manifest.Session&&clip.Manifest.Epoch==first.Manifest.Epoch;
            if(members.Contains(clip.Media.Path)||sameStream&&clip.IsStandard==first.IsStandard||clip.Row.Details.CapturedAt==default)continue;
            double from=(clip.Row.Details.CapturedAt-start).TotalSeconds,to=from+Length(clip)/1_000_000d;
            if(to<=0||from>=span)continue;
            double left=Math.Max(0,from)/span,right=Math.Min(span,to)/span;
            rows.Add(new(clip,new(left,right-left,false),sameStream?"Different clip format":"Separate recording"));
            if(rows.Count==maximum)break;
        }
        return rows.ToArray();
    }

    internal static string Seconds(long microseconds)
    {
        double seconds=Math.Max(0,microseconds)/1_000_000d;
        if(seconds>=60)return Fmt.CompactDuration(seconds);
        if(seconds>0&&seconds<.1)return "under 0.1 s";
        return seconds.ToString("0.#",CultureInfo.CurrentCulture)+" s";
    }

    internal static string Clock(long microseconds)
    {
        long seconds=(long)Math.Round(Math.Max(0,microseconds)/1_000_000d);
        return seconds>=3600?$"{seconds/3600}:{seconds/60%60:00}:{seconds%60:00}":$"{seconds/60}:{seconds%60:00}";
    }

    /// <summary>Badge text for a decoded frame's proportions. 16:9 and unknown sizes stay unlabelled.
    /// Bands absorb the even-pixel rounding of proportionally scaled previews and the usual marketing
    /// names (2560x1080 and 3440x1440 are both sold as 21:9).</summary>
    internal static string? AspectLabel(int width,int height)
    {
        if(width<=0||height<=0)return null;
        double ratio=width/(double)height;
        return ratio switch
        {
            >=1.73 and <=1.82=>null,
            >=3.49 and <=3.63=>"32:9",
            >=2.30 and <=2.45=>"21:9",
            >=1.575 and <=1.625=>"16:10",
            >=1.475 and <=1.525=>"3:2",
            >=1.31 and <=1.36=>"4:3",
            >=1.23 and <=1.27=>"5:4",
            >=.98 and <=1.02=>"1:1",
            >=.55 and <=.575=>"9:16",
            _=>ratio.ToString("0.00",CultureInfo.InvariantCulture)+":1"
        };
    }
}
