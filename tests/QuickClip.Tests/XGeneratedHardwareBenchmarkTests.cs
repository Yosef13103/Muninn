using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using QuickClip.Media;
using QuickClip.Recording;
using QuickClip.Recording.Obs;
using MuninnE2E;

namespace QuickClip.Tests;

// Explicit owned synthetic-window hardware calibration. No display capture,
// physical input, audio endpoints, cursor, camera or wider fallback.
[Collection("media")]
public sealed class XGeneratedHardwareBenchmarkTests
{
    private const string Root=@"F:\Projects\Codes\Muninn";
    private const string Lab=Root+@"\6. Research\X-Benchmark-Lab";
    private const string Evidence=Root+@"\7. Evidence\xi-wgc-20261206";
    [DllImport("kernel32.dll")] private static extern uint GetProcessId(Microsoft.Win32.SafeHandles.SafeProcessHandle p);
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Size,Tick; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref Input info);
    private static bool Idle(){var i=new Input{Size=(uint)Marshal.SizeOf<Input>()};return GetLastInputInfo(ref i)&&unchecked((uint)Environment.TickCount-i.Tick)>=120000;}
    private static bool Locked(){var ps=Process.GetProcessesByName("LogonUI");try{return ps.Length!=0;}finally{foreach(var p in ps)p.Dispose();}}
    private static FileStream Pin(string path,string hash)
    {
        var f=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try{Assert.Equal(hash,Convert.ToHexString(SHA256.HashData(f)));return f;}
        catch{f.Dispose();throw;}
    }
    private static Process Launch(ExportProcessScope scope,string exe,string cwd,IEnumerable<string> args)
    {
        var i=new ProcessStartInfo(exe){WorkingDirectory=cwd,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var a in args)i.ArgumentList.Add(a);
        var p=Process.Start(i)!;
        try{scope.Attach(p);return p;}catch{if(!p.HasExited)p.Kill();p.Dispose();throw;}
    }
    [OptInFact("MUNINN_TEST_GENERATED_HARDWARE")]
    public async Task Exact_generated_window_route_calibration()
    {
        Assert.True(AppProfile.IsPersonal&&!AppProfile.UsesDefaultDataRoot&&AppSettings.SaveDisabled&&Idle());
        foreach(var n in new[]{"QUICKCLIP_TEST_CAPTURE","QUICKCLIP_TEST_OBS_GAME_BRIDGE","QUICKCLIP_OBS_TRIAL","QUICKCLIP_TEST_RECYCLE_BIN"})
            Assert.Equal("0",Environment.GetEnvironmentVariable(n));
        var api=Environment.GetEnvironmentVariable("MUNINN_X_API")??"";
        var route=Environment.GetEnvironmentVariable("MUNINN_X_ROUTE")??"";
        int fps=int.Parse(Environment.GetEnvironmentVariable("MUNINN_X_FPS")??"0");
        var workload=Environment.GetEnvironmentVariable("MUNINN_X_WORKLOAD")??"generated";
        Assert.Contains(workload,new[]{"generated","gltf"});
        bool independent=workload=="gltf";
        if(independent)Assert.Equal("d3d12",api);
        Assert.Contains(api,new[]{"d3d11","d3d12"});Assert.Contains(route,new[]{"off","obs-off","obs-on","wgc"});Assert.Contains(fps,new[]{30,60});
        string output=Path.GetFullPath(Environment.GetEnvironmentVariable("MUNINN_X_OUTPUT")??"");
        Assert.StartsWith(Evidence+Path.DirectorySeparatorChar,output,StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(output));Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        for(DirectoryInfo? dir=new(output);dir!=null;dir=dir.Parent)Assert.False((dir.Attributes&FileAttributes.ReparsePoint)!=0);
        using var admission=File.Open(Path.Combine(Root,@"4. Shared\Locks\native-preview-admission.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        using var runtime=File.Open(Path.Combine(Root,@"4. Shared\Locks\native-preview-runtime.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        foreach(var n in new[]{"Muninn","QuickClip","testhost","Muninn.ObsHost","QuickClip.ObsHost","obs64","workload","GLTFSample_DX12","PresentMon-2.3.1-x64","LogonUI"})
            foreach(var p in Process.GetProcessesByName(n))using(p)Assert.Equal(Environment.ProcessId,p.Id);
        using var nativePin=Pin(Path.Combine(AppContext.BaseDirectory,"QuickClipCapture.dll"),"13033C23C54761031367C62D7FBCD4E1F74C73BAB4F8F86AD97FF6C14596F989");
        string work=independent?Root+@"\7. Evidence\x11-independent-reference\gpuopen-gltf\bin\GLTFSample_DX12.exe":Path.Combine(Lab,"workload.exe"),pmExe=Path.Combine(Lab,"PresentMon-2.3.1-x64.exe");
        string workHash=independent?"3765585EAD387E1DF7E912C408910C90EB27745BAA1D668DA9F34ED9378CD7AA":"22A57F8039A4483CBE2EFB66014E569A62CA87DE080D274E31055C8232665FD9";
        using var configPin=independent?Pin(Path.Combine(Path.GetDirectoryName(work)!,"GLTFSample.json"),"4A8975D2BD4B01C8D74E2CA59743A365E9461307589E2BB3AFFEF7B2930888CF"):null;
        using var workPin=Pin(work,workHash);
        using var pmPin=Pin(pmExe,"364E5D98D4D134BD54DD25C22ED2CA2F4883F8BC3ED6502BEE0C151E3436D30C");
        admission.Dispose();
        int w=independent?1920:3440,h=independent?1080:1440,passes=64,measure=independent?30:20;
        string session="MuninnX-"+api+"-"+Guid.NewGuid().ToString("N")[..12]; string title=independent?"SampleDX12 v1.4.1":session;
        using var writer=new StreamWriter(new FileStream(Path.Combine(output,"samples.jsonl"),FileMode.CreateNew,FileAccess.Write,FileShare.Read)){AutoFlush=true};
        var json=new JsonSerializerOptions{IncludeFields=true};
        void Write(object x)=>writer.WriteLine(JsonSerializer.Serialize(x,json));
        var clock=Stopwatch.StartNew();
        Write(new{kind="configuration",workload,workHash,api,route,fps,width=w,height=h,passes=independent?(int?)null:passes,warmup=6,measure,encoder="hevc_nvenc",videoKbps=20000,audio=false,camera=false,cursor=false,displayCapture=false,fallback=false});
        using var scope=new ExportProcessScope();
        using var fixture=Launch(scope,work,independent?Path.GetDirectoryName(work)!:output,independent?[]:[api,w.ToString(),h.ToString(),"110","0",passes.ToString(),title]);
        var fo=fixture.StandardOutput.ReadToEndAsync();var fe=fixture.StandardError.ReadToEndAsync();
        Process? pm=null,host=null;Task<string>? po=null,pe=null;
        ObsTrialSession? trial=null;bool native=false;
        try
        {
            Assert.True(SpinWait.SpinUntil(()=>{fixture.Refresh();return fixture.HasExited||(fixture.MainWindowHandle!=0&&fixture.MainWindowTitle==title);},TimeSpan.FromSeconds(20)));
            Assert.False(fixture.HasExited);var hwnd=fixture.MainWindowHandle;Assert.Equal(title,fixture.MainWindowTitle);
            Assert.True(string.Equals(fixture.MainModule?.FileName,work,StringComparison.OrdinalIgnoreCase));
            var target=ObsTargetAdmission.Describe(hwnd.ToInt64(),Win32TargetProbe.Instance);Assert.True(target.HasValue);var t=target!.Value;
            Assert.Equal((uint)fixture.Id,t.Pid);Assert.Equal(fixture.StartTime.ToFileTimeUtc(),t.ProcessCreated);
            var owner=new WindowOwner(hwnd,t.Window.ThreadId,t.Pid,t.ProcessCreated);
            var display=Monitors.CurrentPhysicalDisplay(Monitors.ForWindow(owner));Assert.NotNull(display);Assert.Equal(@"\\.\DISPLAY1",display!.Device);
            bool Current()=>Idle()&&!Locked()&&!fixture.HasExited&&ObsTargetAdmission.Describe(hwnd.ToInt64(),Win32TargetProbe.Instance)==t&&GameDetector.IsObservableOwner(owner)&&Monitors.CurrentPhysicalDisplay(Monitors.ForWindow(owner))==display;
            Assert.True(Current());Write(new{kind="target-admitted",pid=fixture.Id,hwnd=hwnd.ToInt64(),created=t.ProcessCreated,title,elapsed=clock.Elapsed.TotalSeconds});
            if(independent)for(int i=0;i<8;i++){await Task.Delay(1000);Assert.True(Current());}
            CaptureEngine.Initialize();Assert.Equal(0,CaptureEngine.GetStats().Running);
            if(route!="off")
            {
                if(route.StartsWith("obs-",StringComparison.Ordinal))
                {
                    int adapter=CaptureEngine.qc_obs_display_adapter(display.Device);Assert.True(adapter>=0);
                    trial=ObsTrialSession.StartBundled(owner,t,Current,w,h,fps,adapter,false,route=="obs-on");
                    Assert.True(trial.Current&&trial.TextureHandle!=0&&trial.TextureHandle!=uint.MaxValue);
                    host=Process.GetProcessById(checked((int)GetProcessId(trial.HostProcess)));
                    Assert.Equal((long)trial.HostCreated,host.StartTime.ToFileTimeUtc());
                    Write(new{kind="hook-ready",hostPid=host.Id,hookFrameIntervalNs=trial.HookFrameIntervalNs,elapsed=clock.Elapsed.TotalSeconds});
                }
                var backend=route=="wgc"?CaptureEngine.MonitorBackend.GameWindowGraphics:CaptureEngine.MonitorBackend.ObsGame;
                var s=CaptureEngine.StartWithStatus(display.Device,"",fps,w,h,"hevc_nvenc",20000,192,20,false,false,false,[],false,[],
                    new(){Backend=backend,Preset=CaptureEngine.NvencSpeed.BalancedP4,Diagnostics=1},display.Identity,owner,null,
                    obsTrial:trial,obsDisplays:trial==null?null:[display]);
                Assert.Null(s.Error);native=true;
                Assert.False(s.WindowUnavailable);
                // StartWithStatus admits the source; the first encoded frame arrives asynchronously.
                var readiness=Stopwatch.StartNew();
                while(!CaptureEngine.HasVideoOutput())
                {
                    Assert.True(Current(),"Target or idle admission changed before first frame");
                    Assert.Equal(1,CaptureEngine.GetStats().Running);
                    Assert.Equal(CaptureEngine.VideoLoss.None,CaptureEngine.VideoSourceLoss());
                    if(trial!=null)Assert.True(trial.Current);
                    Assert.True(readiness.Elapsed<TimeSpan.FromSeconds(10),"No encoded video within 10 seconds: "+CaptureEngine.VideoDiagnostics());
                    await Task.Delay(50);
                }
                Assert.True(Current());
                Assert.Equal(1,CaptureEngine.GetStats().Running);
                Assert.Equal(CaptureEngine.VideoLoss.None,CaptureEngine.VideoSourceLoss());
                Write(new{kind="video-ready",milliseconds=readiness.Elapsed.TotalMilliseconds,stats=CaptureEngine.GetStats()});
                if(route=="wgc")Assert.StartsWith("Windows Graphics Capture (window)",CaptureEngine.VideoDiagnostics());
                Write(new{kind="capture-start",backend=backend.ToString(),diagnostics=CaptureEngine.VideoDiagnostics(),elapsed=clock.Elapsed.TotalSeconds});
            }
            void Verify()
            {
                Assert.True(Current(),"Generated target or local idle authorization changed");
                if(native)
                {
                    Assert.Equal(1,CaptureEngine.GetStats().Running);Assert.Equal(CaptureEngine.VideoLoss.None,CaptureEngine.VideoSourceLoss());
                    if(trial!=null)Assert.True(trial.Current);
                    if(CaptureEngine.TryGetReplayMemoryStats(out var ring))Assert.Equal(0,ring.AudioPackets);
                }
            }
            for(int i=0;i<6;i++){await Task.Delay(1000);Verify();}
            var pmArgs=new List<string>{"--process_id",fixture.Id.ToString(),"--session_name",session,"--output_file",Path.Combine(output,"presentmon.csv"),"--timed",measure.ToString(),"--terminate_after_timed","--no_console_stats","--no_track_input","--v1_metrics"};
            if(independent)pmArgs.AddRange(["--no_track_gpu","--no_track_display","--set_circular_buffer_size","32768"]);
            pm=Launch(scope,pmExe,output,pmArgs);
            po=pm.StandardOutput.ReadToEndAsync();pe=pm.StandardError.ReadToEndAsync();
            using var self=Process.GetCurrentProcess();using var gg=new OwnedGpuTrace(fixture.Id);using var ag=new OwnedGpuTrace(self.Id);using var hg=host==null?null:new OwnedGpuTrace(host.Id);
            object Sample(Process p,OwnedGpuTrace g){p.Refresh();return new{pid=p.Id,cpuSeconds=p.TotalProcessorTime.TotalSeconds,memory=LiveResourceSampler.ReadProcessMemory(p),gpu=g.Sample()};}
            var trace=Stopwatch.StartNew();int n=0;
            bool midSaved=false; while(independent?trace.Elapsed.TotalSeconds<measure:!pm.HasExited&&trace.Elapsed.TotalSeconds<28)
            {
                Verify();Write(new{kind="sample",elapsed=clock.Elapsed.TotalSeconds,traceSeconds=trace.Elapsed.TotalSeconds,game=Sample(fixture,gg),app=Sample(self,ag),host=host==null?null:Sample(host,hg!),stats=CaptureEngine.GetStats(),ring=CaptureEngine.TryGetReplayMemoryStats(out var ring)?ring:(CaptureEngine.ReplayMemoryStats?)null});
                n++;
                if(independent&&native&&!midSaved&&trace.Elapsed.TotalSeconds>=15)
                {
                    var mid=Stopwatch.StartNew();Assert.Null(CaptureEngine.Save(Path.Combine(output,"mid-measurement.mp4"),10,"Independent benchmark midpoint"));
                    Write(new{kind="mid-save",traceSeconds=trace.Elapsed.TotalSeconds,milliseconds=mid.Elapsed.TotalMilliseconds,stats=CaptureEngine.GetStats()});midSaved=true;
                }
                await Task.Delay(1000);
            }
            Assert.True(pm.WaitForExit(5000));Assert.Equal(0,pm.ExitCode);Assert.True(n>=15);
            if(independent&&native)Assert.True(midSaved);
            string traceErrors=await pe!;
            Write(new{kind="presentation-trace-status",csvExists=File.Exists(Path.Combine(output,"presentmon.csv")),eventLoss=traceErrors.Contains("ETW events were lost",StringComparison.OrdinalIgnoreCase),stderr=traceErrors});
            Write(new{kind="trace-complete",seconds=trace.Elapsed.TotalSeconds,samples=n,exit=pm.ExitCode});
            if(native)
            {
                Verify();var sw=Stopwatch.StartNew();string clip=Path.Combine(output,"generated.mp4");
                Assert.Null(CaptureEngine.Save(clip,independent?20:10,"Hardware calibration"));
                Write(new{kind="save",milliseconds=sw.Elapsed.TotalMilliseconds,stats=CaptureEngine.GetStats(),diagnostics=CaptureEngine.VideoDiagnostics()});
                if(trial!=null){ObsTrialSession.ReleaseOrdered(trial.Revoke,CaptureEngine.Stop,trial.Dispose);trial=null;}else CaptureEngine.Stop();
                native=false;
                var info=await MediaInfo.ProbeAsync(clip,localOnly:true);Assert.NotNull(info.Video);Assert.Equal((w,h),(info.Video!.Width,info.Video.Height));Assert.Empty(info.Audio);Assert.InRange(info.Duration,independent?18:8,independent?22:12);
                using var f=File.OpenRead(clip);Write(new{kind="media",info.Duration,sha256=Convert.ToHexString(SHA256.HashData(f)),audio=0});
            }
            Write(new{kind="complete",elapsed=clock.Elapsed.TotalSeconds});
        }
        catch(Exception ex){Write(new{kind="failure",type=ex.GetType().Name,reason=ex.Message});throw;}
        finally
        {
            try{trial?.Revoke();if(native)CaptureEngine.Stop();}
            finally
            {
                trial?.Dispose();host?.Dispose();
                if(pm!=null){if(!pm.HasExited){pm.Kill();pm.WaitForExit();}File.WriteAllText(Path.Combine(output,"presentmon.stdout.log"),await po!);File.WriteAllText(Path.Combine(output,"presentmon.stderr.log"),await pe!);pm.Dispose();}
                if(!fixture.HasExited){fixture.CloseMainWindow();if(!fixture.WaitForExit(3000)){fixture.Kill();fixture.WaitForExit();}}
                File.WriteAllText(Path.Combine(output,"workload.stdout.log"),await fo);File.WriteAllText(Path.Combine(output,"workload.stderr.log"),await fe);
                Write(new{kind="cleanup",workloadExit=fixture.ExitCode,localIdle=Idle()});
            }
        }
    }
}
