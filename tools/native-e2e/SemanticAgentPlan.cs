using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
namespace MuninnE2E;

// Bounded agent-facing semantic tool. Runs inside existing exclusive, pinned,
// disposable preview admission. No arbitrary actions, external window IDs,
// input injection, recorder commands, file picker, screenshots or media writes.
internal static class SemanticAgentPlan
{
    internal const string Case="agent.semantic-plan";
    private static readonly Dictionary<string,string> Navigation=new(StringComparer.Ordinal)
    {["NavClips"]="GallerySearch",["NavDeleted"]="TrashEntries",["NavGames"]="GameSearch",["NavSettings"]="SettingsSearch",
     ["NavJobs"]="JobsTabs",["CloseJobs"]="GallerySearch",["NavKeys"]="KeysSearch",["CloseKeys"]="GallerySearch"};
    private static readonly HashSet<string> Searches=new(StringComparer.Ordinal)
    {"GallerySearch","GameSearch","SettingsSearch","KeysSearch"};
    private static readonly HashSet<string> Categories=new(StringComparer.Ordinal)
    {"recording","quality","capture","audio","camera","hotkeys","notifications","storage","sharing","general","appearance","diagnostics"};
    internal sealed record Step(string Op,string? Id,string? Value,string? Label);
    internal static Step[] Parse(string json)
    {
        Check.That(json.Length<=16384,"Plan too large");
        using var document=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=8});
        var root=document.RootElement;
        Check.That(root.ValueKind==JsonValueKind.Object&&root.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(new[]{"schema","steps"}),"Invalid plan schema");
        Check.That(root.GetProperty("schema").GetInt32()==1,"Unknown plan version");
        var steps=root.GetProperty("steps");
        Check.That(steps.ValueKind==JsonValueKind.Array&&steps.GetArrayLength() is >0 and <=32,"Plan must have 1–32 steps");
        var output=new List<Step>();var labels=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var s in steps.EnumerateArray())
        {
            Check.That(s.ValueKind==JsonValueKind.Object,"Invalid step");
            var keys=s.EnumerateObject().Select(p=>p.Name).ToArray();
            Check.That(keys.Distinct().Count()==keys.Length&&keys.All(k=>k is "op" or "id" or "value" or "label"),"Unknown or duplicate step field");
            string? Str(string key)=>s.TryGetProperty(key,out var v)?v.GetString():null;
            string op=Str("op")??"";string? id=Str("id"),value=Str("value"),label=Str("label");
            bool ValidId(string? x)=>x!=null&&Regex.IsMatch(x,@"\A[A-Za-z0-9_:.\-]{1,160}\z");
            bool valid=op switch{
                "navigate"=>id!=null&&Navigation.ContainsKey(id)&&value==null&&label==null,
                "category"=>id!=null&&Categories.Contains(id)&&value==null&&label==null,
                "search"=>id!=null&&Searches.Contains(id)&&value!=null&&value.Length<=128&&!value.Any(char.IsControl)&&label==null,
                "assert-visible" or "assert-disabled" or "assert-absent"=>ValidId(id)&&value==null&&label==null,
                "assert-value"=>ValidId(id)&&value!=null&&value.Length<=128&&!value.Any(char.IsControl)&&label==null,
                "assert-text"=>id==null&&value!=null&&value.Length<=160&&!value.Any(char.IsControl)&&label==null,
                "geometry"=>id==null&&value==null&&label!=null&&Regex.IsMatch(label,@"\A[a-zA-Z0-9][a-zA-Z0-9_-]{0,48}\z")&&labels.Add(label),
                _=>false
            };
            Check.That(valid,"Disallowed or malformed semantic step: "+op);
            output.Add(new(op,id,value,label));
        }
        return output.ToArray();
    }
    private static (Step[] Steps,string Hash) Load(string output)
    {
        string path=CandidatePin.Contained(Environment.GetEnvironmentVariable("MUNINN_QA_SEMANTIC_PLAN")??throw new InvalidOperationException("Explicit semantic plan required"),Path.Combine(Core10.Workspace,"7. Evidence"));
        Check.That(Path.GetFileName(path)=="semantic-plan.json"&&Path.GetDirectoryName(path)==Path.GetDirectoryName(output),"Plan must be copied into this run's evidence");
        Check.That(new FileInfo(path).Length<=16384,"Plan too large");
        var bytes=File.ReadAllBytes(path);
        Check.That(bytes.Length<=16384,"Plan grew");
        string text=System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        return (Parse(text),Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
    }
    private static (Step[] Steps,string Hash)? admitted;
    internal static void Preflight(string output)=>admitted=Load(output);
    internal static void Run(AcceptanceContext context)
    {
        Check.That(!RuntimeAdmission.Parallel&&!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MUNINN_QA_PIN")),"Explicit pinned exclusive preview required");
        var checkedPlan=admitted??throw new InvalidOperationException("Missing preflight");
        Check.That(Load(context.Output).Hash==checkedPlan.Hash,"Plan changed after admission");
        var plan=checkedPlan.Steps;
        Check.Log("semantic_plan",new{sha256=checkedPlan.Hash,steps=plan.Length,physicalInput=false,screenshot=false});
        var p=context.Page;
        string? returnMarker=null;
        for(int i=0;i<plan.Length;i++)
        {
            var step=plan[i];p.AdmitAction();
            switch(step.Op)
            {
                case "navigate":
                    if(step.Id is "NavJobs" or "NavKeys")
                    {
                        returnMarker=new[]{"GallerySearch","GameSearch","SettingsSearch","TrashEntries"}.Single(marker=>p.Find(marker)!=null);
                        p.Nav(step.Id);p.Get(Navigation[step.Id],false);
                    }
                    else if(step.Id is "CloseJobs" or "CloseKeys")
                    {
                        Check.That(returnMarker!=null,"No admitted overlay return workspace");
                        p.Nav(step.Id);
                        Check.Wait(()=>p.Find("InWindowDialog")==null,"Overlay dismissed");
                        p.Get(returnMarker!,false);returnMarker=null;
                    }
                    else {p.Nav(step.Id!);p.Get(Navigation[step.Id!],false);}
                    break;
                case "category":
                    string id="SettingsCategory:"+step.Id;
                    p.Get("SettingsSearch",false);
                    if(p.Find(id)==null&&p.Find("SettingsCategories")!=null)p.Click("SettingsCategories");
                    p.SelectEvenIfScrolled(id);break;
                case "search":p.Set(step.Id!,step.Value!);Check.Wait(()=>p.Value(step.Id!)==step.Value,"Search value");break;
                case "assert-visible":p.Get(step.Id!,false);break;
                case "assert-disabled":Check.Wait(()=>p.Find(step.Id!) is {} disabled&&!disabled.Properties.IsEnabled.ValueOrDefault,"Disabled "+step.Id);break;
                case "assert-absent":Check.Wait(()=>p.Find(step.Id!)==null,"Absent "+step.Id);break;
                case "assert-value":Check.Wait(()=>p.Value(step.Id!)==step.Value,"Value "+step.Id);break;
                case "assert-text":Check.Wait(()=>p.HasVisibleText(step.Value!),"Visible text "+step.Value);break;
                case "geometry":
                    string file=Path.Combine(context.Output,step.Label+".geometry.json");
                    using(var stream=File.Open(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        JsonSerializer.Serialize(stream,p.CaptureGeometry(),new JsonSerializerOptions{WriteIndented=true});
                    break;
            }
            Check.Log("semantic_step",new{index=i,step.Op,step.Id,step.Label,status="passed"});
        }
        Check.Log("semantic_plan_pass",new{steps=plan.Length});
    }
    internal static int SelfTest()
    {
        Check.That(Parse("""{"schema":1,"steps":[{"op":"navigate","id":"NavGames"},{"op":"geometry","label":"games"}]}""").Length==2,"Valid plan refused");
        var bad=new[]{
            """{"schema":1,"steps":[{"op":"navigate","id":"SaveClip"}]}""",
            """{"schema":1,"steps":[{"op":"search","id":"ClipsFolder","value":"x"}]}""",
            """{"schema":1,"steps":[{"op":"geometry","label":"../outside"}]}""",
            """{"schema":1,"steps":[{"op":"screenshot"}]}""",
            """{"schema":1,"steps":[{"op":"navigate","id":"NavGames","id":"NavClips"}]}""",
            """{"schema":1,"steps":[{"op":"geometry","label":"a"},{"op":"geometry","label":"A"}]}""",
            """{"schema":1,"steps":[{"op":"geometry","label":"sample\n"}]}""",
            """{"schema":1,"steps":[{"op":"assert-absent","id":"SettingsSearch\n"}]}"""
        };
        foreach(var input in bad)
        {
            bool refused=false;try{Parse(input);}catch(InvalidOperationException){refused=true;}
            Check.That(refused,"Disallowed plan accepted");
        }
        Check.Log("pass",new{test="semantic plan admission",checks=bad.Length+1});return 0;
    }
}