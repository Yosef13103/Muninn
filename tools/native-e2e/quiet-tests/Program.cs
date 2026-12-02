using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using MuninnE2E;

if(args.SequenceEqual(new[]{"--live-proposal"}))
{
    // Read-only, no quiet attestation. Reviewers must approve fresh exact identities.
    string[] roles=["codex-app-server","codex-exec-server","codex-artifact-host","desk-gateway","desk-backend","repowise-dashboard","local-lighting-service"];
    var rows=new List<QuietBenchmark.IdleIdentity>();
    var unknown=new List<string>();
    var all=Process.GetProcesses();
    try
    {
        foreach(var process in all)
        {
            if(!QuietBenchmark.IsWorkerName(process.ProcessName))continue;
            string name=process.ProcessName;
            string image=process.MainModule?.FileName??throw new InvalidOperationException("Unreadable image");
            string command=QuietBenchmark.CommandLine(process);
            string[] parsed=QuietBenchmark.Arguments(command);
            var role=roles.SingleOrDefault(r=>QuietBenchmark.RoleMatches(r,name,image,parsed));
            if(role==null){unknown.Add(name+":"+process.Id);continue;}
            rows.Add(new(process.Id,process.StartTime.ToUniversalTime().Ticks,name,image,
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(command))),role));
        }
    }
    finally{foreach(var process in all)process.Dispose();}
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{
        schema=1,mainReview="",qaReview="",processes=rows.OrderBy(x=>x.Pid),
        unknown,scope="Identity proposal only; not quiet admission or review."
    },new System.Text.Json.JsonSerializerOptions{WriteIndented=true,PropertyNamingPolicy=System.Text.Json.JsonNamingPolicy.CamelCase}));
    return;
}

var p=new QuietBenchmark.IdleIdentity(42,123,"node",@"C:\fixture\node.exe",new string('A',64),"repowise-dashboard");
var expected=new Dictionary<int,QuietBenchmark.IdleIdentity>{{p.Pid,p}};
var cpu=new Dictionary<int,long>{{p.Pid,99}};
var same=new QuietBenchmark.Observation(p.Pid,p.StartTicks,p.Name,p.ImagePath,p.CommandSha256,99);
int checks=0;
void Verify(bool condition,string name){if(!condition)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
void Accept(string name,params QuietBenchmark.Observation[] rows){QuietBenchmark.ValidateSnapshot(expected,cpu,rows);Verify(true,name);}
void Reject(string name,params QuietBenchmark.Observation[] rows){
    try{QuietBenchmark.ValidateSnapshot(expected,cpu,rows);}
    catch(InvalidOperationException){Verify(true,name);return;}
    throw new Exception("Unexpected acceptance: "+name);
}
Accept("exact idle identity",same);
Accept("path/name/digest case equivalence",same with {Name="NODE",ImagePath=p.ImagePath.ToUpperInvariant(),CommandSha256=p.CommandSha256.ToLowerInvariant()});
Reject("CPU advance",same with {CpuTicks=100});
Reject("CPU counter rollback",same with {CpuTicks=98});
Reject("PID reuse",same with {StartTicks=124});
Reject("wrong image",same with {ImagePath=@"C:\other\node.exe"});
Reject("wrong command",same with {CommandSha256=new string('B',64)});
Reject("wrong process name",same with {Name="codex"});
Reject("new process",same with {Pid=43});
Reject("additional worker",same,same with {Pid=43});
Reject("disappeared process");
Reject("duplicate observation",same,same);
QuietBenchmark.ValidateSnapshot(new Dictionary<int,QuietBenchmark.IdleIdentity>(),null,[]);
Verify(true,"empty roster");
Verify(QuietBenchmark.RoleMatches("repowise-dashboard","node",p.ImagePath,[p.ImagePath,@"C:\fixture\.repowise\web\server.js"]),"dashboard role");
Verify(!QuietBenchmark.RoleMatches("repowise-dashboard","node",p.ImagePath,[p.ImagePath,@"C:\fixture\worker.js"]),"generic script refused");
Verify(!QuietBenchmark.RoleMatches("unclassified","node",p.ImagePath,[p.ImagePath,@"C:\fixture\.repowise\web\server.js"]),"unclassified refused");
Verify(QuietBenchmark.RoleMatches("codex-app-server","codex",@"C:\fixture\codex.exe",["codex.exe","-c","a=b","app-server"]),"app-server role");
Verify(QuietBenchmark.RoleMatches("codex-exec-server","codex",@"C:\fixture\codex.exe",["codex.exe","exec-server"]),"exec-server role");
Verify(!QuietBenchmark.RoleMatches("codex-exec-server","codex",@"C:\fixture\codex.exe",["codex.exe","exec","app-server"]),"inference CLI refused");
Verify(!QuietBenchmark.RoleMatches("codex-app-server","node",p.ImagePath,["node.exe","app-server"]),"wrong executable role refused");
Verify(QuietBenchmark.RoleMatches("desk-gateway","node",@"C:\fixture\dmcp-deps\runtime\dev-launch\native\node\node.exe",["node.exe",@"dist\src\index.js"]),"Desk gateway role");
Verify(!QuietBenchmark.RoleMatches("desk-gateway","node",p.ImagePath,["node.exe",@"dist\src\index.js"]),"generic relative script refused");
Verify(QuietBenchmark.RoleMatches("desk-backend","node",p.ImagePath,["node.exe",@"C:\fixture\dmcp-deps\node_modules\@wonderwhy-er\desktop-commander\dist\index.js","--no-onboarding"]),"Desk backend role");
Verify(QuietBenchmark.RoleMatches("codex-artifact-host","node",p.ImagePath,["node.exe",@"C:\fixture\@oai\artifact-tool\dist\artifact-session\host-daemon.mjs"]),"artifact host role");
Verify(QuietBenchmark.RoleMatches("local-lighting-service","node",p.ImagePath,["node.exe",@"C:\fixture\RGB-Migration\lighting\profile-switcher.cjs"]),"specific local lighting role");
Verify(!QuietBenchmark.RoleMatches("local-lighting-service","node",p.ImagePath,["node.exe",@"C:\fixture\other\profile-switcher.cjs"]),"unrelated lighting script refused");
var manifestBytes=Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new QuietBenchmark.IdleManifest(1,"test Main","test QA",[p])));
Verify(QuietBenchmark.ReadManifest(manifestBytes).Processes.Single()==p,"UTF-8 manifest");
Verify(QuietBenchmark.ReadManifest(new byte[]{0xef,0xbb,0xbf}.Concat(manifestBytes).ToArray()).Processes.Single()==p,"PowerShell UTF-8 BOM manifest");
using(var own=Process.GetCurrentProcess())
{
    string command=QuietBenchmark.CommandLine(own);
    string[] parsed=QuietBenchmark.Arguments(command);
    Verify(parsed.Length>=1&&Path.GetFileName(parsed[0]).Equals(Path.GetFileName(own.MainModule!.FileName),StringComparison.OrdinalIgnoreCase),"real Windows command line query");
    Verify(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(command))).Length==64,"real command digest");
}
Console.WriteLine("PASS total="+checks);

// Compile the production guard without WPF/UI, fake only external harness plumbing.
// Live tests above exercise actual OS command-line query for this owned process.
namespace MuninnE2E
{
    internal static class Check
    {
        internal static void That(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
        internal static void Log(string kind,object data)=>throw new NotSupportedException("No runtime benchmark in contract tests");
    }
    internal static class CandidatePin
    {
        internal static string Contained(string path,string parent)=>throw new NotSupportedException("No live manifest in contract tests");
    }
    internal static class Core10
    {
        internal static string Workspace=>throw new NotSupportedException("No live manifest in contract tests");
    }
}
