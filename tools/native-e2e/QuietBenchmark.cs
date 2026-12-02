using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MuninnE2E;

// Cooperative reservation and a sampled census throughout the run. This is not
// proof against a worker which starts and exits entirely between samples.
internal static class QuietBenchmark
{
    internal const int Protocol=2, IntervalMs=250, MaxGapMs=2000, PreflightMs=2000;
    private static readonly HashSet<string> KnownWorkers=new(StringComparer.OrdinalIgnoreCase)
    {
        "codex","claude","antigravity","gemini","dotnet","MSBuild","VBCSCompiler",
        "cl","link","ninja","cmake","node","node_repl","npm","cargo","rustc","testhost","vstest.console"
    };
    internal static bool IsWorkerName(string name)=>KnownWorkers.Contains(name);
    internal sealed record IdleIdentity(int Pid,long StartTicks,string Name,string ImagePath,string CommandSha256,string Role);
    internal sealed record IdleManifest(int Schema,string MainReview,string QaReview,IdleIdentity[] Processes);
    internal sealed record Observation(int Pid,long StartTicks,string Name,string ImagePath,string CommandSha256,long CpuTicks);
    private static readonly object Gate=new();
    private static Session? session;

    // A role marker alone grants nothing: PID, start time, image and command digest
    // must also match the explicitly reviewed instance. Never admit generic scripts.
    internal static bool RoleMatches(string role,string name,string image,string[] args)
    {
        bool node=string.Equals(name,"node",StringComparison.OrdinalIgnoreCase);
        bool codex=string.Equals(name,"codex",StringComparison.OrdinalIgnoreCase);
        if(!string.Equals(Path.GetFileNameWithoutExtension(image),name,StringComparison.OrdinalIgnoreCase)||args.Length<2)return false;
        string script=args[1].Replace('/','\\');
        bool Ends(string value,string suffix)=>value.EndsWith(suffix,StringComparison.OrdinalIgnoreCase);
        return role switch
        {
            "codex-app-server"=>codex&&args.Contains("app-server",StringComparer.Ordinal)&&!args.Contains("exec",StringComparer.Ordinal)&&!args.Contains("exec-server",StringComparer.Ordinal),
            "codex-exec-server"=>codex&&args.Contains("exec-server",StringComparer.Ordinal)&&!args.Contains("exec",StringComparer.Ordinal)&&!args.Contains("app-server",StringComparer.Ordinal),
            "codex-artifact-host"=>node&&Ends(script,@"\@oai\artifact-tool\dist\artifact-session\host-daemon.mjs"),
            "desk-gateway"=>node&&Ends(image,@"\dmcp-deps\runtime\dev-launch\native\node\node.exe")&&string.Equals(script,@"dist\src\index.js",StringComparison.OrdinalIgnoreCase),
            "desk-backend"=>node&&Ends(script,@"\dmcp-deps\node_modules\@wonderwhy-er\desktop-commander\dist\index.js")&&args.Contains("--no-onboarding",StringComparer.Ordinal),
            "repowise-dashboard"=>node&&Ends(script,@"\.repowise\web\server.js"),
            "local-lighting-service"=>node&&args.Length==2&&Ends(script,@"\RGB-Migration\lighting\profile-switcher.cjs"),
            _=>false
        };
    }
    internal static IdleManifest ReadManifest(byte[] data)
    {
        ReadOnlySpan<byte> json=data;
        if(json.StartsWith(new byte[]{0xef,0xbb,0xbf}))json=json[3..];
        return JsonSerializer.Deserialize<IdleManifest>(json,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})
            ??throw new InvalidOperationException("Missing idle infrastructure manifest");
    }
    internal static void ValidateSnapshot(IReadOnlyDictionary<int,IdleIdentity> expected,
        IReadOnlyDictionary<int,long>? initialCpu,IReadOnlyList<Observation> observed)
    {
        Check.That(observed.Count==expected.Count&&observed.Select(x=>x.Pid).Distinct().Count()==observed.Count,
            "Reviewed infrastructure roster changed");
        foreach(var o in observed)
        {
            Check.That(expected.TryGetValue(o.Pid,out var e)&&e.StartTicks==o.StartTicks&&
                string.Equals(e.Name,o.Name,StringComparison.OrdinalIgnoreCase)&&
                string.Equals(e.ImagePath,o.ImagePath,StringComparison.OrdinalIgnoreCase)&&
                string.Equals(e.CommandSha256,o.CommandSha256,StringComparison.OrdinalIgnoreCase),
                "Unreviewed or changed infrastructure identity: "+o.Pid);
            Check.That(o.CpuTicks>=0&&(initialCpu==null||initialCpu.TryGetValue(o.Pid,out long ticks)&&ticks==o.CpuTicks),
                "Reviewed infrastructure used CPU or counters changed: "+o.Pid);
        }
    }
    internal static void Require(string phase)
    {
        if(phase=="before-fixture")
        {
            lock(Gate)
            {
                Check.That(session==null,"Quiet session already started");
                Check.That(Environment.GetEnvironmentVariable("MUNINN_QA_QUIET_HOST")=="coordinated",
                    "Performance requires coordinated quiet host (all builds and agents paused)");
                session=new Session();
                session.Sample();
                session.Start();
            }
            Thread.Sleep(PreflightMs);
        }
        lock(Gate)
        {
            var s=session??throw new InvalidOperationException("Quiet monitor not started");
            s.Sample();
            if(phase=="before-fixture")Check.That(s.ElapsedMs>=PreflightMs,"Quiet preflight incomplete");
            Check.Log("benchmark_quiet_check",new{phase,protocol=Protocol,workers=0,cooperative=true,
                infrastructure=s.Count,manifestSha256=s.ManifestSha,sequence=s.Sequence,elapsedMs=s.LastSampleMs});
        }
    }
    internal static void AttachEvidence(string output)
    {
        lock(Gate)(session??throw new InvalidOperationException("Quiet monitor not started")).AttachEvidence(output);
    }
    internal static void Finish()
    {
        lock(Gate)
        {
            if(session==null)return;
            try{Require("after-shutdown");}
            finally{session.Stop();}
        }
    }
    private sealed class Session
    {
        private readonly Stopwatch clock=Stopwatch.StartNew();
        private readonly Dictionary<int,IdleIdentity> expected;
        private Dictionary<int,long>? initialCpu;
        private long? last;
        private int sequence;
        private string? error;
        private bool stopped;
        internal long ElapsedMs=>clock.ElapsedMilliseconds;
        internal int Count=>expected.Count;
        internal int Sequence=>sequence;
        internal long LastSampleMs=>last??throw new InvalidOperationException("No quiet sample");
        internal string? ManifestSha {get;}
        private readonly byte[]? manifestBytes;
        internal void AttachEvidence(string output)
        {
            if(manifestBytes==null)return;
            using var file=new FileStream(Path.Combine(output,"quiet-infrastructure.json"),FileMode.CreateNew,FileAccess.Write,FileShare.Read);
            file.Write(manifestBytes);
        }
        internal Session()
        {
            string? path=Environment.GetEnvironmentVariable("MUNINN_QA_IDLE_INFRASTRUCTURE");
            if(string.IsNullOrWhiteSpace(path)){expected=new();return;}
            path=CandidatePin.Contained(path,Path.Combine(Core10.Workspace,"7. Evidence"));
            byte[] data=manifestBytes=File.ReadAllBytes(path);
            ManifestSha=Convert.ToHexString(SHA256.HashData(data));
            var m=ReadManifest(data);
            Check.That(m.Schema==1&&!string.IsNullOrWhiteSpace(m.MainReview)&&!string.IsNullOrWhiteSpace(m.QaReview)&&m.Processes!=null&&m.Processes.Length>0,
                "Explicit Main and independent QA reviewed infrastructure manifest required");
            expected=m.Processes!.ToDictionary(x=>x.Pid);
            Check.That(expected.Values.All(x=>x.Pid>0&&x.StartTicks>0&&KnownWorkers.Contains(x.Name)&&
                Path.IsPathFullyQualified(x.ImagePath)&&x.CommandSha256.Length==64&&x.CommandSha256.All(Uri.IsHexDigit)),
                "Malformed infrastructure identity");
        }
        internal void Start()
        {
            new Thread(()=>
            {
                while(true)
                {
                    Thread.Sleep(IntervalMs);
                    lock(Gate)
                    {
                        if(stopped||error!=null)return;
                        try{Sample();}catch(InvalidOperationException){return;}
                    }
                }
            }){IsBackground=true,Name="Quiet benchmark monitor"}.Start();
        }
        internal void Stop()=>stopped=true;
        internal void Sample()
        {
            if(error!=null)throw new InvalidOperationException(error);
            Check.That(!stopped,"Quiet monitor stopped");
            try
            {
                var rows=Census(expected);
                long now=ElapsedMs;
                Check.That(last==null||now-last<=MaxGapMs,"Quiet monitor sampling gap");
                ValidateSnapshot(expected,initialCpu,rows);
                initialCpu??=rows.ToDictionary(x=>x.Pid,x=>x.CpuTicks);
                last=now;
                Check.Log("benchmark_quiet_sample",new{protocol=Protocol,sequence=++sequence,elapsedMs=now,
                    infrastructure=rows.OrderBy(x=>x.Pid).Select(x=>new{pid=x.Pid,startTicks=x.StartTicks,
                        role=expected[x.Pid].Role,cpuTicks=x.CpuTicks}).ToArray()});
            }
            catch(Exception ex)
            {
                error="Quiet-host benchmark refused: "+ex.Message;
                Check.Log("benchmark_contamination",new{protocol=Protocol,elapsedMs=ElapsedMs,error});
                throw new InvalidOperationException(error,ex);
            }
        }
    }
    private static List<Observation> Census(IReadOnlyDictionary<int,IdleIdentity> expected)
    {
        var result=new List<Observation>();
        var all=Process.GetProcesses();
        try
        {
            foreach(var p in all)
            {
                string name=p.ProcessName;
                if(!KnownWorkers.Contains(name))continue;
                Check.That(expected.TryGetValue(p.Id,out var e),"Unknown/new worker: "+name+":"+p.Id);
                string image=p.MainModule?.FileName??throw new InvalidOperationException("Cannot read infrastructure image");
                string command=CommandLine(p);
                Check.That(RoleMatches(e!.Role,name,image,Arguments(command)),"Unrecognized infrastructure role: "+p.Id);
                result.Add(new(p.Id,p.StartTime.ToUniversalTime().Ticks,name,image,
                    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(command))),p.TotalProcessorTime.Ticks));
            }
        }
        finally{foreach(var p in all)p.Dispose();}
        return result;
    }

    // ProcessCommandLineInformation returns a UNICODE_STRING in the supplied buffer.
    // Hash locally; raw command lines/arguments never enter the benchmark trace.
    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString {internal ushort Length,MaximumLength;internal nint Buffer;}
    [DllImport("ntdll.dll")]private static extern int NtQueryInformationProcess(nint process,int cls,nint data,int size,out int returned);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern nint CommandLineToArgvW(string command,out int count);
    [DllImport("kernel32.dll")]private static extern nint LocalFree(nint memory);
    internal static string CommandLine(Process p)
    {
        const int size=128*1024;
        nint data=Marshal.AllocHGlobal(size);
        try
        {
            Check.That(NtQueryInformationProcess(p.Handle,60,data,size,out int returned)==0&&returned>=Marshal.SizeOf<UnicodeString>()&&returned<=size,
                "Cannot verify infrastructure command line: "+p.Id);
            var s=Marshal.PtrToStructure<UnicodeString>(data);
            long offset=s.Buffer.ToInt64()-data.ToInt64();
            Check.That(s.Length>0&&s.Length%2==0&&offset>=Marshal.SizeOf<UnicodeString>()&&offset<=returned-s.Length,
                "Invalid infrastructure command line");
            return Marshal.PtrToStringUni(s.Buffer,s.Length/2)!;
        }
        finally{Marshal.FreeHGlobal(data);}
    }
    internal static string[] Arguments(string command)
    {
        nint argv=CommandLineToArgvW(command,out int count);
        Check.That(argv!=0&&count>0,"Cannot parse infrastructure command line");
        try{return Enumerable.Range(0,count).Select(i=>Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv,i*IntPtr.Size))!).ToArray();}
        finally{LocalFree(argv);}
    }
}
