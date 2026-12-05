using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MuninnE2E;

// Cooperative same-user workspace protocol. Never adopts a PID supplied by a caller.
// Shared runtime lease for reviewed semantic peers; exclusive for all other runs.
// Short admission gate spans process census, preparation, launch and registration.
internal sealed class RuntimeAdmission : IDisposable
{
    internal static bool Parallel { get; private set; }
    private readonly bool parallelLease;
    private readonly string locks;
    private FileStream? gate, runLease, registration;
    private string? recordPath;
    private int ownedPid;
    private static readonly StringComparer Eq=StringComparer.OrdinalIgnoreCase;
    internal sealed record Peer(int Protocol,int Pid,long StartTicks,int RunnerPid,long RunnerStartTicks,
        string RunnerPath,string RunnerSha,string RunnerDllSha,string Package,string Head,string ManifestSha,string LauncherSha,
        string Profile,string Media,string Database,string Pipe,string Evidence);

    private RuntimeAdmission(bool parallel)
    {
        Parallel=parallel;
        parallelLease=parallel;
        locks=CandidatePin.Contained(Path.Combine(Core10.Workspace,"4. Shared","Locks"),Core10.Workspace);
    }
    internal static RuntimeAdmission Acquire(bool parallel, CancellationToken cancellation = default)
    {
        var result=new RuntimeAdmission(parallel);
        try{
            result.gate=result.OpenGate(cancellation);
            cancellation.ThrowIfCancellationRequested();
            string path=result.LockPath("native-preview-runtime.lock");
            if(!File.Exists(path))using(File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
            try{result.runLease=File.Open(path,FileMode.Open,parallel?FileAccess.Read:FileAccess.ReadWrite,
                parallel?FileShare.Read:FileShare.None);}
            catch(IOException ex){throw new InvalidOperationException("Native runtime lease busy; no app launch",ex);}
            result.CheckAdmission();
            Check.Log("runtime_lease",new{mode=parallel?"shared-semantic":"exclusive",protocol=1});
            return result;
        }catch{result.Dispose();throw;}
    }
    private string LockPath(string name)=>CandidatePin.Contained(Path.Combine(locks,name),locks,false);
    private FileStream OpenGate(CancellationToken cancellation)
    {
        var path=LockPath("native-preview-admission.lock");
        var clock=Stopwatch.StartNew();
        while(true){
            cancellation.ThrowIfCancellationRequested();
            try{return File.Open(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException) when(clock.Elapsed<TimeSpan.FromSeconds(45)){Thread.Sleep(100);}
        }
    }
    internal static string Pipe(string profile)
    {
        string key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(profile).ToUpperInvariant())))[..24];
        return "Muninn.Instance."+key+"."+Environment.UserName;
    }
    internal void CheckProfileAvailable(Prepared fixture)
    {
        Check.That(gate!=null,"Admission gate missing");
        Core10.VerifyProfile(fixture.Profile);
        string mutex=@"Local\"+Pipe(fixture.Profile)[..^ (Environment.UserName.Length+1)];
        if(Mutex.TryOpenExisting(mutex,out var existing)){existing.Dispose();throw new InvalidOperationException("Profile mutex already exists");}
    }
    internal void CheckAdmission()
    {
        Check.That(gate!=null,"Admission gate missing");
        var peers=ReadPeers();
        foreach(var peer in peers){
            Check.That(Parallel,"Another preview/app exists; exclusive launch refused");
            Check.That(!Eq.Equals(peer.Package,Core10.Package)&&!Eq.Equals(peer.Head,Core10.SourceSha),
                "Parallel runs require distinct package and source pins");
        }
        Check.Log("admission",new{parallel=Parallel,peers=peers.Select(p=>new{p.Pid,p.Head,p.Profile,p.Evidence}).ToArray()});
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation {internal nint Reserved, Peb, Reserved2a, Reserved2b, UniquePid, ParentPid;}
    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(nint process,int cls,out ProcessBasicInformation info,int size,out int returned);
    private static int ParentPid(Process p)
    {
        Check.That(NtQueryInformationProcess(p.Handle,0,out var info,Marshal.SizeOf<ProcessBasicInformation>(),out _)==0,
            "Cannot verify process parent");
        return checked((int)info.ParentPid);
    }
    // Evidence only. These retained-handle checks do not attest desktop/audio
    // isolation or grant capture. Never construct the source from a supplied PID.
    // The friend-assembly utility service needs this same retained handle.
    // Returning it is not permission to capture; keep it held through native cleanup.
    internal FileStream RequireExclusiveCaptureHandle()
    {
        Check.That(!parallelLease&&runLease!=null&&!runLease.SafeFileHandle.IsClosed&&
            !runLease.SafeFileHandle.IsInvalid&&runLease.CanRead&&runLease.CanWrite,
            "Active exclusive runtime handle required");
        return runLease!;
    }
    internal sealed record CaptureSourceProcess(int Pid,long StartTicks,long CreationFileTime,string Image,string Sha256,
        int ParentPid,long ParentStartTicks,int OsSession);
    internal CaptureSourceProcess ObserveOwnedCaptureSource(Process child,Process parent,string pinnedImage,
        string pinnedSha,int expectedSession)
    {
        _=RequireExclusiveCaptureHandle();
        Check.That(!child.HasExited&&!parent.HasExited&&child.Id!=parent.Id&&ParentPid(child)==parent.Id,
            "Owned source process/parent mismatch");
        string image=CandidatePin.Contained(Executable(child),Path.Combine(Core10.Workspace,"3. Branches"));
        Check.That(SamePath(image,pinnedImage)&&Core10.Sha(image)==pinnedSha&&
            child.SessionId==expectedSession&&parent.SessionId==expectedSession,
            "Owned source image/hash/session mismatch");
        var observed=new CaptureSourceProcess(child.Id,child.StartTime.ToUniversalTime().Ticks,child.StartTime.ToUniversalTime().ToFileTimeUtc(),image,pinnedSha,
            parent.Id,parent.StartTime.ToUniversalTime().Ticks,child.SessionId);
        Check.That(!child.HasExited&&!parent.HasExited&&observed.ParentStartTicks<=observed.StartTicks&&
            ParentPid(child)==parent.Id,"Owned source identity changed during observation");
        return observed;
    }
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    internal sealed record CaptureSourceWindow(nint Hwnd,uint ThreadId,uint ProcessId,long CreationFileTime);
    internal CaptureSourceWindow VerifyOwnedCaptureWindow(Process child,Process parent,CaptureSourceProcess expected,nint hwnd)
    {
        uint pid=0;uint thread=hwnd==0?0:GetWindowThreadProcessId(hwnd,out pid);
        Check.That(thread!=0&&pid==child.Id,
            "Capture HWND is not owned by admitted source");
        Check.That(ObserveOwnedCaptureSource(child,parent,expected.Image,expected.Sha256,expected.OsSession)==expected,
            "Owned source identity drift");
        // Actual desktop, job membership, capture scope and explicit endpoint
        // isolation must still be verified by the authenticated broker/recorder.
        return new CaptureSourceWindow(hwnd,thread,pid,expected.CreationFileTime);
    }
    internal static int CaptureSourceIdentitySelfTest()
    {
        using var lease=Acquire(false);
        lease.EndNonAppAdmission();
        Check.That(ReferenceEquals(lease.RequireExclusiveCaptureHandle(),lease.RequireExclusiveCaptureHandle()),"Runtime handle changed");
        using var parent=Process.GetCurrentProcess();
        string path=CandidatePin.Contained(Executable(parent),Path.Combine(Core10.Workspace,"3. Branches"));
        string sha=Core10.Sha(path);
        var start=new ProcessStartInfo(path,"--capture-source-identity-inert-child")
        {UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true};
        using var child=Process.Start(start)??throw new InvalidOperationException("Inert child launch failed");
        try{
            var line=child.StandardOutput.ReadLineAsync();
            Check.That(line.Wait(TimeSpan.FromSeconds(5))&&line.Result=="INERT_SOURCE_READY",
                "Inert source readiness timeout");
            var before=lease.ObserveOwnedCaptureSource(child,parent,path,sha,parent.SessionId);
            int rejected=0;
            foreach(var attempt in new Action[]{
                ()=>lease.ObserveOwnedCaptureSource(child,parent,path,new string('0',64),parent.SessionId),
                ()=>lease.ObserveOwnedCaptureSource(child,parent,path,sha,parent.SessionId+1),
                ()=>lease.ObserveOwnedCaptureSource(child,child,path,sha,parent.SessionId),
                ()=>lease.VerifyOwnedCaptureWindow(child,parent,before,0)})
            {
                try{attempt();}catch(InvalidOperationException){rejected++;continue;}
                throw new InvalidOperationException("Invalid source identity accepted");
            }
            Check.That(lease.ObserveOwnedCaptureSource(child,parent,path,sha,parent.SessionId)==before,
                "Inert process identity drift");
            child.StandardInput.WriteLine("exit");child.StandardInput.Flush();
            Check.That(child.WaitForExit(5000)&&child.ExitCode==0,"Inert source cleanup failed");
            Check.Log("capture_source_identity_inert",new{before,rejected,exited=true,
                scope="Actual owned no-window/no-audio child process; not capture or isolation"});
            return 0;
        }finally{if(!child.HasExited){child.Kill();child.WaitForExit(5000);}}
    }
    private string RecordPath(Process p)=>LockPath($"native-semantic-peer-{p.Id}-{p.StartTime.ToUniversalTime().Ticks}.json");
    private static string Executable(Process p)=>p.MainModule?.FileName??throw new InvalidOperationException("Cannot verify process executable");
    private static bool SamePath(string a,string b)=>Eq.Equals(Path.GetFullPath(a),Path.GetFullPath(b));
    private List<Peer> ReadPeers()
    {
        var result=new List<Peer>();
        var apps=Process.GetProcessesByName("Muninn").Concat(Process.GetProcessesByName("QuickClip")).ToArray();
        try{
            foreach(var p in apps){
                if(p.HasExited||p.Id==ownedPid)continue;
                // Default and unknown owner apps are never queried for UIA or IPC.
                Check.That(Parallel,"Another preview/app exists; no owned launch");
                string path=RecordPath(p);
                Check.That(File.Exists(path),"Unregistered Muninn/QuickClip process; no owned launch");
                bool held=false;
                try{using var probe=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);}
                catch(IOException ex) when((ex.HResult&0xffff)==32){held=true;}
                Check.That(held,"Stale or unlocked peer record");
                Peer peer;
                using(var f=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                    peer=JsonSerializer.Deserialize<Peer>(f)??throw new InvalidOperationException("Invalid peer record");
                VerifyPeer(peer,p);
                result.Add(peer);
            }
            Check.That(result.Select(p=>p.Package).Distinct(Eq).Count()==result.Count&&
                result.Select(p=>p.Head).Distinct(Eq).Count()==result.Count&&
                result.Select(p=>p.Profile).Distinct(Eq).Count()==result.Count&&
                result.Select(p=>p.Media).Distinct(Eq).Count()==result.Count&&
                result.Select(p=>p.Database).Distinct(Eq).Count()==result.Count&&
                result.Select(p=>p.Pipe).Distinct(Eq).Count()==result.Count&&
                result.Select(p=>p.Evidence).Distinct(Eq).Count()==result.Count,"Peer identity collision");
            return result;
        }finally{foreach(var p in apps)p.Dispose();}
    }
    private static void VerifyPeer(Peer r,Process p)
    {
        Check.That(r.Protocol==1&&r.Pid==p.Id&&r.StartTicks==p.StartTime.ToUniversalTime().Ticks&&
            r.RunnerPid==ParentPid(p),"Peer PID/start/parent mismatch");
        using var runner=Process.GetProcessById(r.RunnerPid);
        Check.That(!runner.HasExited&&runner.StartTime.ToUniversalTime().Ticks==r.RunnerStartTicks&&
            SamePath(Executable(runner),r.RunnerPath),"Peer runner identity mismatch");
        string runnerPath=CandidatePin.Contained(r.RunnerPath,Path.Combine(Core10.Workspace,"3. Branches"));
        Check.That(runnerPath.EndsWith(@"\tools\native-e2e\bin\Release\net10.0-windows\MuninnNativeE2E.exe",StringComparison.OrdinalIgnoreCase)&&
            Core10.Sha(runnerPath)==r.RunnerSha&&Core10.Sha(CandidatePin.Contained(Path.ChangeExtension(runnerPath,".dll"),Path.GetDirectoryName(runnerPath)!))==r.RunnerDllSha,"Unrecognized peer runner");
        string package=CandidatePin.Contained(r.Package,Path.Combine(Core10.Workspace,"7. Evidence"));
        string exe=CandidatePin.Contained(Path.Combine(package,"bin","Muninn.exe"),package);
        Check.That(SamePath(Executable(p),exe),"Peer package path mismatch");
        string manifest=CandidatePin.Contained(Path.Combine(package,"manifest.json"),package);
        string launcher=CandidatePin.Contained(Path.Combine(package,"Prepare-Contained.ps1"),package);
        Check.That(Core10.Sha(manifest)==r.ManifestSha&&Core10.Sha(launcher)==r.LauncherSha,"Peer pin drift");
        using var doc=JsonDocument.Parse(File.ReadAllText(manifest));
        var m=doc.RootElement;
        Check.That(m.GetProperty("head").GetString()==r.Head,"Peer source drift");
        foreach(var name in new[]{"Muninn.exe","Muninn.dll","QuickClipCapture.dll"})Check.That(m.GetProperty("files").EnumerateArray()
            .Single(x=>x.GetProperty("path").GetString()==name).GetProperty("sha256").GetString()==Core10.Sha(CandidatePin.Contained(Path.Combine(package,"bin",name),package)),
            "Peer source/executable drift");
        Core10.VerifyProfile(r.Profile);
        Check.That(SamePath(r.Media,Path.Combine(Core10.ProfileRoot,"Media",Path.GetFileName(r.Profile)))&&
            SamePath(r.Database,Path.Combine(r.Profile,"local","library","clips.sqlite3"))&&r.Pipe==Pipe(r.Profile),
            "Peer data/IPC scope mismatch");
        _=CandidatePin.Contained(r.Evidence,Path.Combine(Core10.Workspace,"7. Evidence"));
        var prepared=JsonSerializer.Deserialize<Prepared>(File.ReadAllText(CandidatePin.Contained(Path.Combine(r.Evidence,"fixture.json"),r.Evidence)));
        Check.That(prepared!=null&&SamePath(prepared.Profile,r.Profile)&&SamePath(prepared.Media,r.Media)&&Core10.Sha(Path.Combine(r.Profile,"settings","settings.json"))==prepared.SettingsHash,"Peer fixture evidence mismatch");
    }
    internal void Register(Process child,Prepared fixture,string outdir)
    {
        Check.That(gate!=null&&!child.HasExited,"Cannot register exited process");
        Check.That(SamePath(Executable(child),Core10.Exe)&&ParentPid(child)==Environment.ProcessId,"Owned launch identity mismatch");
        ownedPid=child.Id;
        using var self=Process.GetCurrentProcess();
        var pin=CandidatePin.Load();
        var peer=new Peer(1,child.Id,child.StartTime.ToUniversalTime().Ticks,self.Id,self.StartTime.ToUniversalTime().Ticks,
            Executable(self),Core10.Sha(Executable(self)),Core10.Sha(Path.ChangeExtension(Executable(self),".dll")),pin.Package,pin.Head,pin.ManifestSha,pin.LauncherSha,
            fixture.Profile,fixture.Media,Path.Combine(fixture.Profile,"local","library","clips.sqlite3"),Pipe(fixture.Profile),outdir);
        if(Parallel){
            var peers=ReadPeers();
            Check.That(peers.All(p=>!Eq.Equals(p.Profile,peer.Profile)&&!Eq.Equals(p.Media,peer.Media)&&
                !Eq.Equals(p.Database,peer.Database)&&!Eq.Equals(p.Pipe,peer.Pipe)&&!Eq.Equals(p.Evidence,peer.Evidence)&&
                !Eq.Equals(p.Package,peer.Package)&&p.Head!=peer.Head),"New peer identity collision");
            VerifyPeer(peer,child);
            recordPath=RecordPath(child);
            using(var f=File.Open(recordPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                JsonSerializer.Serialize(f,peer);
            registration=File.Open(recordPath,FileMode.Open,FileAccess.Read,FileShare.Read);
        }
        else Check.That(ReadPeers().Count==0,"Unexpected app during exclusive launch");
        Check.Log("owned_identity",peer);
        gate!.Dispose();gate=null;
    }
    internal void EndNonAppAdmission(){Check.That(!Parallel&&gate!=null,"Exclusive gate required");gate!.Dispose();gate=null;}
    public void Dispose()
    {
        registration?.Dispose();registration=null;
        // Records deliberately retained as non-authoritative evidence. Only an
        // exact live PID/start + active handle + verified parent can be admitted.
        runLease?.Dispose();runLease=null;
        gate?.Dispose();gate=null;
    }
}
