using System.Globalization;
using System.IO;
using System.Text.Json;

namespace MuninnE2E;

// Focused, immutable real-capture input. No device access in the editor runner.
internal static class CapturedClipProbe
{
    internal const string Case = "editor.captured-window";
    internal static void Run(AcceptanceContext c)
    {
        string source = CandidatePin.Contained(Environment.GetEnvironmentVariable("MUNINN_QA_CAPTURED_CLIP")
            ?? throw new InvalidOperationException("Explicit captured clip required"), Path.Combine(Core10.Workspace,"7. Evidence"));
        string hash = Environment.GetEnvironmentVariable("MUNINN_QA_CAPTURED_SHA256") ?? "";
        Check.That(hash.Length==64 && Core10.Sha(source)==hash,"Real captured media pin");
        Core10.VerifyProfile(c.Fixture.Profile);
        var p=c.Page;
        const string name="native-e2e-real-capture";
        string copy=Path.Combine(c.Fixture.Media,name+".mp4");
        Check.That(!File.Exists(copy),"Capture fixture collision");
        p.Set("GallerySearch",name);
        File.Copy(source,copy,false);
        Check.Wait(()=>p.ClipCards().Any(x=>x.Properties.Name.ValueOrDefault==name),"Real captured clip indexed",40);
        p.ResizeOwned(1440,900);p.OpenClip(name);p.Click("ModeWatch");
        Check.That(Math.Abs(p.Maximum("PlaybackSeek")-2.233333)<.15,"Actual captured duration loaded");
        p.Click("ModeAdvanced");p.Get("NativeTimeline");
        p.SetRange("NativeTimeline",.7);
        Check.Wait(()=>Math.Abs(p.Position("NativeTimeline")-.7)<.12,"Real capture seek");
        p.Set("RangeStart","0:00.300");p.Set("RangeEnd","0:01.800");
        Check.Wait(()=>p.Value("RangeStart")=="0:00.300"&&p.Value("RangeEnd")=="0:01.800","Trim captured source");
        p.Select("InspectorTabCrop");p.SelectEvenIfScrolled("CropAspect:sq");p.SelectEvenIfScrolled("CropPosition:center");
        Check.That(p.Get("CropAspect:sq",false).Patterns.SelectionItem.Pattern.IsSelected.Value,"Square crop selected");
        var before=Directory.EnumerateFiles(c.Fixture.Media,"*.mp4",SearchOption.AllDirectories).ToHashSet(StringComparer.OrdinalIgnoreCase);
        p.Click("ExportClip");
        var output=Check.Until(()=>Directory.EnumerateFiles(c.Fixture.Media,"*.mp4",SearchOption.AllDirectories)
            .Where(path=>!before.Contains(path)&&Path.GetFileNameWithoutExtension(path).EndsWith(" (edited)",StringComparison.OrdinalIgnoreCase))
            .Where(path=>new FileInfo(path).Length>0).SingleOrDefault(),"Actual trimmed/cropped output",120);
        var probe=Check.Until(()=>Suite.Probe(output),"Captured clip export ffprobe",45);
        using var result=JsonDocument.Parse(probe);
        double duration=double.Parse(result.RootElement.GetProperty("format").GetProperty("duration").GetString()!,CultureInfo.InvariantCulture);
        var video=result.RootElement.GetProperty("streams").EnumerateArray().Single(x=>x.GetProperty("codec_type").GetString()=="video");
        int width=video.GetProperty("width").GetInt32(),height=video.GetProperty("height").GetInt32();
        Check.That(Math.Abs(duration-1.5)<.15&&width==height&&width>0,"Trim/crop output metadata");
        Check.That(Core10.Sha(copy)==hash&&Core10.Sha(source)==hash,"Original capture preserved");
        File.WriteAllText(Path.Combine(c.Output,"captured-export-ffprobe.json"),probe);
        File.WriteAllText(Path.Combine(c.Output,"captured-export-path.txt"),output);
        Check.Log("captured_clip_export",new{sourceSha256=hash,copy,output,outputSha256=Core10.Sha(output),duration,width,height});
        p.Click("ModeWatch");p.Nav("NavClips");p.Get("GallerySearch");p.Set("GallerySearch",name);
        Check.Wait(()=>p.ClipCards().Any(x=>x.Properties.Name.ValueOrDefault==name),"Original recorded clip retained");
    }
}