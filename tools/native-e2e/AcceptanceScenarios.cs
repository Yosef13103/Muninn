using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace MuninnE2E;

// Executable scenarios over existing owned-process/fixture/page drivers.
// A scenario pass describes its actual oracle, not the entire workspace.
internal sealed record AcceptanceContext(NativePage Page,Prepared Fixture,string Output);
internal sealed record AcceptanceScenario(string Id,string Workspace,int MinimumCore,Action<AcceptanceContext> Run);
internal static class AcceptanceScenarios
{
    internal static readonly AcceptanceScenario[] All=[
        new(SemanticAgentPlan.Case,"Shell",38,SemanticAgentPlan.Run),
        new("gallery.search","Gallery",10,c=>{Suite.Gallery(c.Page,true);c.Page.Capture(Path.Combine(c.Output,"gallery.png"));}),
        new("shell.clips-search-scope","Shell",38,c=>{
            var p=c.Page;var checkedWorkspaces=new List<string>();
            p.Set("GallerySearch","fixture-a");
            Check.Wait(()=>p.ClipCards().Length==1&&p.ClipCards()[0].Properties.Name.ValueOrDefault=="fixture-a","Clips search works",40);
            void Hidden(string workspace,string marker){
                p.Get(marker,false);
                Check.Wait(()=>p.Find("GallerySearch")==null,"Clips search hidden in "+workspace);
                checkedWorkspaces.Add(workspace);
            }
            p.OpenClip("fixture-a");p.Click("ModeWatch");Hidden("Watch","PlaybackSeek");
            p.Click("ModeQuickEdit");Hidden("Quick Edit","AddRange");
            p.Click("ModeAdvanced");Hidden("Advanced","NativeTimeline");
            p.Click("ModeWatch");p.Nav("NavClips");p.Get("GallerySearch");
            p.Nav("NavGames");Hidden("Games","GameSearch");
            p.Nav("NavSettings");Hidden("Settings","SettingsSearch");
            p.Nav("NavClips");p.Get("GallerySearch");
            void Overlay(string workspace,string marker,string nav,string close){
                p.Nav(nav);p.Get("InWindowDialog");p.Get(marker,false);
                Check.Wait(()=>p.Find("GallerySearch") is not {} search||!search.Properties.IsEnabled.ValueOrDefault,"Clips search inert in "+workspace);
                checkedWorkspaces.Add(workspace);
                p.Click(close);Check.Wait(()=>p.Find("InWindowDialog")==null,"Overlay dismissed");p.Get("GallerySearch");
            }
            Overlay("Jobs","JobsTabs","NavJobs","CloseJobs");
            p.OpenShortcutGuide();Hidden("Keys","KeysSearch");
            p.Set("SettingsSearch","");p.Nav("NavClips");p.Get("GallerySearch");
            p.Click("NavDeleted");Hidden("Recently Deleted","TrashEntries");
            p.Click("TrashBack");p.Get("GallerySearch");
            p.Set("GallerySearch","");Check.Wait(()=>p.ClipCards().Length>1,"Clips search restored");
            Check.Log("requirement_probe",new{id="G0-05",check="clips-only-search",details=new{workspaces=checkedWorkspaces,clipsFilter=true,clipsRestored=true}});
        }),
        new("gallery.preset-geometry","Gallery",38,RequirementProbes.GalleryGeometry),
        new("gallery.favorite-continuity","Gallery",38,RequirementProbes.Favorites),
        new("gallery.watcher","Gallery",24,c=>Suite.GalleryWatcher(c.Page,c.Fixture)),
        new("recovery.trash-restore","Gallery",36,c=>Suite.Trash(c.Page,c.Fixture)),
        new("editor.transport-export","Editor",10,c=>Suite.Editor(c.Page,true,c.Fixture,c.Output)),
        new(CapturedClipProbe.Case,"Editor",38,CapturedClipProbe.Run),
        new("games.catalogue","Games",10,c=>Suite.Games(c.Page,true,c.Output)),
        new("games.store-filter","Games",38,RequirementProbes.StoreFilter),
        new("editor.gain-controls","Editor",38,RequirementProbes.Mixer),
        new(EditorV3Probe.Case,"Editor",38,c=>EditorV3Probe.Run(c,false)),
        new(EditorV3Probe.NavigationCase,"Editor",38,c=>EditorV3Probe.Run(c,true)),
        new("settings.navigation-themes","Settings",10,c=>Suite.Settings(c.Page,c.Output)),
        new("shell.jobs-keys","Jobs/Keys",10,c=>Suite.JobsKeys(c.Page,c.Output)),
        new("settings.session-mutations","Settings",38,SettingsAcceptance.Run),
        new(ConcurrentProbe.A,"Isolation",38,c=>ConcurrentProbe.Run(c,false)),
        new(ConcurrentProbe.B,"Isolation",38,c=>ConcurrentProbe.Run(c,true)),
        new(PerformanceProbe.Case,"Performance",38,PerformanceProbe.Run),
        new(PerformanceProbe.RetentionCase,"Performance",38,PerformanceProbe.Retention),
        new("recording.preview-isolation","Shell",10,c=>{
            var save=c.Page.Get("SaveClip",false);
            Check.That(!save.Properties.IsEnabled.ValueOrDefault,"Preview Save Clip must be disabled");
            Check.That(c.Page.Name("CaptureStatus").Contains("isolated preview",StringComparison.OrdinalIgnoreCase),"Preview recording status");
            c.Page.Nav("NavSettings");c.Page.Get("SettingsSearch");
            if(c.Page.Find("SettingsCategories")!=null&&c.Page.Find("SettingsCategory:recording")==null)c.Page.Click("SettingsCategories");
            c.Page.SelectEvenIfScrolled("SettingsCategory:recording");
            var master=c.Page.Get("Instantreplay",false);
            Check.That(!master.Properties.IsEnabled.ValueOrDefault,"Preview recording master must be disabled");
            c.Page.Nav("NavClips");c.Page.Get("ImportClip");
        })
    ];
    internal static string[] Select(string mode,string? focused)
    {
        var available=All.Where(s=>Core10.Version>=s.MinimumCore).ToArray();
        return mode switch {
            "full"=>available.Where(s=>s.Id!=SemanticAgentPlan.Case&&!PerformanceProbe.IsPerformance(s.Id)&&s.Id!=ConcurrentProbe.A&&s.Id!=ConcurrentProbe.B&&s.Id!=EditorV3Probe.Case&&s.Id!=EditorV3Probe.NavigationCase&&s.Id!=CapturedClipProbe.Case).Select(s=>s.Id).ToArray(),
            "smoke"=>available.Where(s=>s.Id is "gallery.search" or "games.catalogue" or "recording.preview-isolation").Select(s=>s.Id).ToArray(),
            "focused" when focused!=null&&available.Any(s=>s.Id==focused)=>[focused],
            _=>throw new ArgumentException("Unsupported or unavailable semantic scenario: "+mode+"/"+focused)
        };
    }
    internal static void Run(AcceptanceContext context,string mode,string? focused)
    {
        var ids=Select(mode,focused);
        Check.Log("scenario_plan",new{mode,ids});
        foreach(var id in ids)
        {
            var scenario=All.Single(s=>s.Id==id);
            var clock=Stopwatch.StartNew();
            Check.Log("case_start",new{id,workspace=scenario.Workspace});
            try
            {
                // Every scenario starts in Gallery. It owns its own state
                // transitions; first failure is preserved and never retried.
                scenario.Run(context);
                Check.Log("case_result",new{id,status="passed",modality="semantic",elapsedMs=clock.ElapsedMilliseconds});
            }
            catch(Exception ex)
            {
                Check.Log("case_result",new{id,status="failed",modality="semantic",elapsedMs=clock.ElapsedMilliseconds,error=ex.ToString()});
                try{File.WriteAllText(Path.Combine(context.Output,"first-failure.geometry.json"),JsonSerializer.Serialize(context.Page.CaptureGeometry()));}
                catch(Exception capture){Check.Log("failure_capture",new{error=capture.Message});}
                throw;
            }
        }
    }
}
