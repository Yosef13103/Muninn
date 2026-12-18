using System.Text.Json.Serialization;

namespace Muninn.Media;

/// <summary>Native-only part identity, creation order, stable colour slot, and source crop.
/// Legacy MediaRanges remains chronological and non-overlapping.</summary>
internal sealed record EditorPart(Guid Id,int Color,MediaRange Range,EditCrop? Crop,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PartFraming? Framing = null)
{
    internal EditorPart WithCrop(EditCrop? crop) => this with {
        Crop = crop, Framing = crop != Crop && Framing?.Dynamic != null ? null : Framing };
}

internal sealed record EditorParts(EditorPart[] Parts,Guid SelectedId)
{
    internal const int AddLimit=10;
    internal const string AddLimitMessage="Part limit reached (10). Remove parts until fewer than 10 remain.";
    [JsonIgnore] internal int SelectedIndex=>Array.FindIndex(Parts,p=>p.Id==SelectedId);
    [JsonIgnore] internal EditorPart Selected=>Parts[SelectedIndex];
    [JsonIgnore] internal MediaRange[] Ranges=>Parts.Select(p=>p.Range).ToArray();

    internal static EditorParts FromLegacy(IReadOnlyList<MediaRange> ranges,EditCrop? crop,double position=0)
    {
        var parts=ranges.Select((r,i)=>new EditorPart(Guid.NewGuid(),i,r,crop)).ToArray();
        int selected=Array.FindIndex(parts,p=>position>=p.Range.Start&&position<p.Range.End);
        return new(parts,parts[Math.Max(0,selected)].Id);
    }

    internal string? Validate(double duration=double.PositiveInfinity,int width=int.MaxValue,int height=int.MaxValue)
    {
        if(Parts is not {Length:>0 and <=MediaRanges.MaxCount}||
            Parts.Any(p=>p==null||p.Id==Guid.Empty||p.Color<0||p.Color>=MediaRanges.MaxCount)||
            Parts.Select(p=>p.Id).Distinct().Count()!=Parts.Length||
            Parts.Select(p=>p.Color).Distinct().Count()!=Parts.Length||
            !Parts.Any(p=>p.Id==SelectedId))
            return "Invalid part identity, colour, or count.";
        if(ValidateRanges(Ranges,duration) is {} error)return error;
        if(Parts.Any(p=>p.Framing is {} f && !f.Valid(p.Crop?.W??width,p.Crop?.H??height)))
            return "Invalid Part framing.";
        return Parts.Any(p=>!ValidCrop(p.Crop,width,height))?"Invalid part crop.":null;
    }

    internal static string? ValidateRanges(IReadOnlyList<MediaRange>? ranges,double duration=double.PositiveInfinity)
    {
        if(ranges is not {Count:>0 and <=MediaRanges.MaxCount})return "Invalid part count.";
        foreach(var r in ranges)if(MediaRanges.Validate([r],duration) is {} error)return error;
        return null;
    }

    internal static bool ValidCrop(EditCrop? c,int width,int height)=>
        c==null||c.X>=0&&c.Y>=0&&c.W>=2&&c.H>=2&&
        (long)c.X+c.W<=width&&(long)c.Y+c.H<=height&&((c.X|c.Y|c.W|c.H)&1)==0;

    internal EditorParts Select(int index)=>this with{SelectedId=Parts[index].Id};
    internal EditorParts WithRanges(IReadOnlyList<MediaRange> ranges)
    {
        if(ranges.Count!=Parts.Length)throw new ArgumentException("Part count changed without identities.");
        return this with{Parts=Parts.Select((p,i)=>p with{Range=ranges[i]}).ToArray()};
    }
    internal EditorParts WithCrop(EditCrop? crop)=>this with{Parts=Parts.Select(p=>p.Id==SelectedId?p.WithCrop(crop):p).ToArray()};
    internal EditorParts Move(Guid id,int destination)
    {
        int source=Array.FindIndex(Parts,p=>p.Id==id);
        if(source<0||destination<0||destination>=Parts.Length)throw new ArgumentOutOfRangeException(nameof(destination));
        if(source==destination)return this;
        var ordered=Parts.ToList();
        var part=ordered[source];ordered.RemoveAt(source);ordered.Insert(destination,part);
        return this with{Parts=ordered.ToArray()};
    }

    internal EditorParts Remove(int index)
    {
        if(Parts.Length<=1)throw new InvalidOperationException("Keep at least one part.");
        var remaining=Parts.Where((_,i)=>i!=index).ToArray();
        return new(remaining,Parts[index].Id==SelectedId?remaining[Math.Clamp(index-1,0,remaining.Length-1)].Id:SelectedId);
    }
    internal EditorParts Add(double duration,double anchor)
    {
        if(Parts.Length>=AddLimit)throw new ExportException(AddLimitMessage);
        if(!double.IsFinite(duration)||duration<MediaRanges.MinLength||!double.IsFinite(anchor))
            throw new ExportException("No valid time for a new part.");
        double length=Math.Min(2,duration),start=Math.Clamp(anchor,0,duration-length);
        int color=Enumerable.Range(0,MediaRanges.MaxCount).First(c=>Parts.All(p=>p.Color!=c));
        var part=new EditorPart(Guid.NewGuid(),color,new(start,start+length),null);
        return new([..Parts,part],part.Id);
    }

    internal (int W,int H) Canvas(int width,int height)
    {
        // Largest retained pixel area; ties keep the earliest part in export order.
        return Parts.Select(p=>(W:p.Crop?.W??width/2*2,H:p.Crop?.H??height/2*2))
            .OrderByDescending(s=>(long)s.W*s.H).First();
    }

    internal EditSelection Project(EditSelection selection)=>selection with{NativeParts=this,Ranges=Ranges,Crop=Selected.Crop};
    internal EditSelection Single(EditSelection selection,int index)=>selection with{
        NativeParts=!selection.HasSounds&&Parts[index].Framing==null?null:new EditorParts([Parts[index]],Parts[index].Id),Ranges=[Parts[index].Range],Crop=Parts[index].Crop};
}
