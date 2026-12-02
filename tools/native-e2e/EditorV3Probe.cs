using System.Diagnostics;
using System.IO;
using System.Text.Json;
using FlaUI.Core.Definitions;

namespace MuninnE2E;

// Focused opt-in until the v3 product baseline is integrated. No physical input,
// no replacement, no external share, no synthetic success or direct DB writes.
internal static class EditorV3Probe
{
    internal const string Case="editor.v3-parts";
    internal const string NavigationCase="editor.v3-navigation";
    internal static void Run(AcceptanceContext c,bool navigation)
    {
        var p=c.Page;
        string source=Path.Combine(c.Fixture.Media,"fixture-a.mp4");
        string hash=Core10.Sha(source);
        p.ResizeOwned(1440,900);
        p.Set("GallerySearch","fixture-a");p.OpenClip("fixture-a");p.Click("ModeAdvanced");
        p.Get("NativeTimeline");
        bool On(string id)=>p.Get(id,false).Patterns.Toggle.Pattern.ToggleState.Value==ToggleState.On;
        void Bounds(string a,string b)
        {
            p.Set("RangeStart",a);p.Set("RangeEnd",b);
            Check.Wait(()=>p.Value("RangeStart")==a&&p.Value("RangeEnd")==b,"Committed independent part bounds");
        }
        void AssertBounds(string a,string b)=>Check.That(p.Value("RangeStart")==a&&p.Value("RangeEnd")==b,"Part bounds changed");
        void Crop(string aspect,string position)
        {
            p.Select("InspectorTabCrop");p.SelectEvenIfScrolled("CropAspect:"+aspect);p.SelectEvenIfScrolled("CropPosition:"+position);
            Check.That(p.Get("CropAspect:"+aspect,false).Patterns.SelectionItem.Pattern.IsSelected.Value,"Crop selection");
        }
        void Part(int i)
        {
            p.Select("InspectorTabPart");p.Click("Part"+i);
        }
        Check.That(!On("PlaybackScope")&&!On("PlaybackLoop")&&On("PreviewEdits"),"Fresh selected part, Loop OFF, preview ON");
        Bounds("0:02.000","0:05.000");Crop("sq","left");
        p.Click("AddRange");p.Get("AdvancedPartPrevious");
        // Creation order is deliberately nonchronological: [2,5], [1,4].
        Bounds("0:01.000","0:04.000");Crop("v","right");
        Part(0);AssertBounds("0:02.000","0:05.000");
        p.Select("InspectorTabCrop");Check.That(p.Get("CropAspect:sq",false).Patterns.SelectionItem.Pattern.IsSelected.Value,"First crop survived second part");
        Part(1);AssertBounds("0:01.000","0:04.000");
        p.Select("InspectorTabCrop");Check.That(p.Get("CropAspect:v",false).Patterns.SelectionItem.Pattern.IsSelected.Value,"Second crop survived first part selection");
        p.SetRange("NativeTimeline",3.4);
        Check.Wait(()=>Math.Abs(p.Position("NativeTimeline")-3.4)<.15,"Second part position");
        p.Click("PlaybackplayPause");
        Check.Wait(()=>Math.Abs(p.Position("NativeTimeline")-4)<.14,"Selected part end",15);
        Thread.Sleep(700);Check.That(Math.Abs(p.Position("NativeTimeline")-4)<.14,"Loop OFF stays at selected end");
        p.Click("PlaybackplayPause");
        Check.Wait(()=>p.Position("NativeTimeline")>1.05&&p.Position("NativeTimeline")<2.9,"Restart selected overlapping part",8);
        p.Click("PlaybackplayPause");
        p.Toggle("PlaybackScope");Check.That(On("PlaybackScope")&&!On("PlaybackLoop"),"Independent full-source scope");
        p.SetRange("NativeTimeline",6.0);Check.Wait(()=>Math.Abs(p.Position("NativeTimeline")-6)<.15,"Seek outside all parts");
        if(navigation)
        {
            // UIA publishes the requested value before decoder restart. Sample
            // the paused readback over a full second, not just its first echo.
            for(int i=0;i<5;i++){Thread.Sleep(250);Check.Log("v3_navigation_sample",new{phase="before-leave",position=p.Position("NativeTimeline"),transport=p.Name("PlaybackplayPause"),scope=On("PlaybackScope")});}
            Check.That(Math.Abs(p.Position("NativeTimeline")-6)<.15&&p.Name("PlaybackplayPause").StartsWith("Play"),"Stable paused full-source cursor before leaving");
            p.Nav("NavSettings");p.Get("SettingsSearch");p.Nav("NavEditor");p.Get("NativeTimeline");
            for(int i=0;i<8;i++){Thread.Sleep(250);Check.Log("v3_navigation_sample",new{phase="after-return",position=p.Position("NativeTimeline"),transport=p.Name("PlaybackplayPause"),scope=On("PlaybackScope")});}
            Check.Wait(()=>Math.Abs(p.Position("NativeTimeline")-6)<.15,"Return restores cursor",15);
            Check.That(On("PlaybackScope")&&!On("PlaybackLoop"),"Return restores scope and Loop OFF");
            AssertBounds("0:01.000","0:04.000");
            p.Click("ModeQuickEdit");Check.That(On("QuickPlaybackScope")&&!On("QuickPlaybackLoop"),"Quick scope continuity");
            AssertBounds("0:01.000","0:04.000");
            p.Nav("NavClips");p.Get("GallerySearch");p.Nav("NavEditor");p.Get("QuickPlaybackScope");
            Check.That(On("QuickPlaybackScope")&&!On("QuickPlaybackLoop"),"Quick direct return");
            AssertBounds("0:01.000","0:04.000");
            p.Nav("NavClips");p.Get("GallerySearch");
            Check.Log("v3_navigation_pass",new{scopeRestored=true,loopOff=true,cursor=6,selectedPart=2});
            return;
        }
        p.Click("ModeAdvanced");p.Select("InspectorTabExport");
        var outputs=new List<object>();
        var disclosures=new List<string>();
        HashSet<string> Files()=>Directory.EnumerateFiles(c.Fixture.Media,"*.mp4",SearchOption.AllDirectories).Where(path=>!Path.GetFileName(path).StartsWith(".",StringComparison.Ordinal)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        void Export(string mode,int count,int ordinal)
        {
            var before=Files();var sw=Stopwatch.StartNew();
            p.Select(mode=="separate"?"ExportPartsScope":"ExportPartsCombined");
            Check.That(p.Name("ExportClip")=="Export as new","Non-destructive export required");
            string label=p.Name("ExportPartsCombined");
            Check.That(label.Contains("repeat overlaps",StringComparison.OrdinalIgnoreCase),"Combined export must disclose repeated overlaps");
            string estimate=Check.Until(()=>{
                var root=p.Root;
                return root.FindAllDescendants().Where(e=>e.Properties.ProcessId.ValueOrDefault==root.Properties.ProcessId.Value&&!e.Properties.IsOffscreen.ValueOrDefault)
                    .Select(e=>e.Properties.Name.ValueOrDefault??"")
                    .FirstOrDefault(x=>x.Contains("0:06.000 kept",StringComparison.Ordinal)&&x.Contains(mode=="separate"?"2 files":"1 file",StringComparison.Ordinal)&&x.Contains(mode=="separate"?"individual crop sizes":"720 × 720",StringComparison.Ordinal)&&x.Contains("2 stems mixed to one track",StringComparison.Ordinal));
            },"Actual six-second output disclosure",10);
            disclosures.Add(estimate);
            Check.Log("editor_v3_disclosure",new{mode,ordinal,label,estimate});
            p.Click("ExportClip");
            string[] fresh=Check.Until(()=>{
                var paths=Files().Except(before,StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
                return paths.Length==count&&paths.All(x=>new FileInfo(x).Length>0&&Suite.Probe(x)!=null)?paths:null;
            },"Published completed media files",120);
            foreach(var path in fresh)
                outputs.Add(new{mode,ordinal,path,sha256=Core10.Sha(path)});
            Check.Log("editor_v3_export",new{mode,ordinal,count,elapsedMs=sw.Elapsed.TotalMilliseconds,paths=fresh});
            // Semantic responsiveness after publication, not a quiet-host speed benchmark.
            p.Nav("NavJobs");p.Get("JobsTabs");foreach(string path in fresh)
                Check.Wait(()=>p.HasVisibleText(Path.GetFileName(path)),"Published job in Jobs",20);
            p.Click("CloseJobs");Check.Wait(()=>p.Find("InWindowDialog")==null,"Jobs closed");
            p.Get("NativeTimeline");
        }
        Export("separate",2,1);Export("combined",1,1);Export("combined",1,2);
        p.Nav("NavClips");p.Get("GallerySearch");
        Check.That(Core10.Sha(source)==hash,"Original changed");
        File.WriteAllText(Path.Combine(c.Output,"editor-v3-outputs.json"),JsonSerializer.Serialize(outputs));
        Check.Log("requirement_probe",new{id="A-06",check="ordered-overlap-per-part-crop-and-export",details=new{source="fixture-a.mp4",sourceSha256=hash,scopeRestored=false,loopOff=true,parts=new[]{new{start=2,end=5,crop="square-left"},new{start=1,end=4,crop="vertical-right"}},exports=outputs,disclosures}});
    }
}
