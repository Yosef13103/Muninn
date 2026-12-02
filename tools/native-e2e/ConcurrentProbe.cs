using System.Diagnostics;
using System.IO;
using System.Text.Json;
using FlaUI.Core.AutomationElements;

namespace MuninnE2E;

internal static class ConcurrentProbe
{
    internal const string A="concurrent.isolation-a";
    internal const string B="concurrent.isolation-b";
    internal static bool Allowed(string mode,string? id)=>mode=="focused"&&id is A or B;
    internal static void Run(AcceptanceContext c,bool variantB)
    {
        var p=c.Page;
        string target=variantB?"fixture-b":"fixture-a", other=variantB?"fixture-a":"fixture-b";
        string Card(string title)=>Check.Until(()=>p.ClipCards().SingleOrDefault(e=>e.Properties.Name.ValueOrDefault==title),"Owned fixture "+title,40).Properties.AutomationId.Value;
        string Favorite(string title)=>"Favorite"+Card(title)["Clip".Length..];
        bool IsFavorite(string title)=>p.Name(Favorite(title)).StartsWith("Remove favorite from ",StringComparison.Ordinal);
        if(RuntimeAdmission.Parallel)Thread.Sleep(variantB?6000:9000); // allow a second independently admitted runner to join; not a benchmark
        p.Nav("NavClips");p.Get("ImportClip");
        Check.That(!IsFavorite(target)&&!IsFavorite(other),"Fresh independent favorites expected");
        p.Click(Favorite(target));
        Check.Wait(()=>IsFavorite(target),"Own favorite changed");
        Check.That(!IsFavorite(other),"Unrelated favorite changed");
        Check.Log("concurrent_mutation",new{target,other,expectedFavorite=true,otherFavorite=false});
        // No ValuePattern, focus transition, modal, resize, playback, or physical input.
        // The timeline RangeValue plus real Set In/Out commands set a different
        // output duration per variant, independently of global keyboard focus.
        p.OpenClip("fixture-a");p.Click("ModeAdvanced");p.Get("NativeTimeline");
        double start=variantB?1:2,end=variantB?4:6;
        p.SetRange("NativeTimeline",start);
        Check.Wait(()=>Math.Abs(p.Position("NativeTimeline")-start)<.12,"Own timeline in");
        p.Click("PlaybacksetIn");
        p.SetRange("NativeTimeline",end);
        Check.Wait(()=>Math.Abs(p.Position("NativeTimeline")-end)<.12,"Own timeline out");
        p.Click("PlaybacksetOut");
        var before=Directory.EnumerateFiles(c.Fixture.Media,"*.mp4",SearchOption.AllDirectories).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Check.Log("concurrent_export_start",new{start,end});
        p.Click("ExportClip");
        var output=Check.Until(()=>Directory.EnumerateFiles(c.Fixture.Media,"*.mp4",SearchOption.AllDirectories)
            .Where(path=>!before.Contains(path)&&Path.GetFileNameWithoutExtension(path).EndsWith(" (edited)",StringComparison.OrdinalIgnoreCase))
            .Where(path=>new FileInfo(path).Length>0).SingleOrDefault(),"Own export output",120);
        var probe=Check.Until(()=>Suite.Probe(output),"Own complete ffprobe output",45);
        using var doc=JsonDocument.Parse(probe);
        double duration=double.Parse(doc.RootElement.GetProperty("format").GetProperty("duration").GetString()!,System.Globalization.CultureInfo.InvariantCulture);
        Check.That(Math.Abs(duration-(end-start))<.15,"Own export duration mismatch");
        var streams=doc.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        Check.That(streams.Any(s=>s.GetProperty("codec_type").GetString()=="video")&&streams.Any(s=>s.GetProperty("codec_type").GetString()=="audio"),"Export streams missing");
        File.WriteAllText(Path.Combine(c.Output,"export-path.txt"),output);
        File.WriteAllText(Path.Combine(c.Output,"export-ffprobe.json"),probe);
        Check.Log("concurrent_export_end",new{path=output,duration,sha256=Core10.Sha(output)});
        p.Click("ModeWatch");p.Nav("NavClips");p.Get("ImportClip");
        Check.Wait(()=>IsFavorite(target),"Own favorite survived export and navigation");
        Check.That(!IsFavorite(other),"Peer favorite appeared in own gallery");
        if(RuntimeAdmission.Parallel&&variantB){Check.Log("isolation_hold",new{seconds=10});Thread.Sleep(10000);Check.That(IsFavorite(target)&&!IsFavorite(other),"Peer shutdown altered favorite state");}
        Check.Log("concurrent_outcome",new{target,other,duration,source="fixture-a.mp4"});
    }
}
