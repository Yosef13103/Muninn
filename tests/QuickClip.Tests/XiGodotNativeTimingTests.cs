using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using QuickClip.Media;
using QuickClip.Recording;
using QuickClip.Recording.Obs;
using MuninnE2E;

namespace QuickClip.Tests;

// Independent Godot native timing; upstream scene unchanged. No display capture,
// physical input, audio endpoints, cursor, camera or wider fallback.
[Collection("media")]
public sealed class XiGodotNativeTimingTests
{
    private const string Root=@"F:\Projects\Codes\Muninn";
    
    private const string Evidence=Root+@"\7. Evidence\xi-native-timing-20261206";
    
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
        foreach(var n in new[]{"APPDATA","LOCALAPPDATA","TEMP","TMP"}){var sub=Path.Combine(cwd,n);Directory.CreateDirectory(sub);i.Environment[n]=sub;}
        i.Environment["MUNINN_NATIVE_TIMING_DIR"]=cwd;
        var p=Process.Start(i)!;
        try{scope.Attach(p);return p;}catch{if(!p.HasExited)p.Kill();p.Dispose();throw;}
    }
    [OptInFact("MUNINN_TEST_GODOT_NATIVE_TIMING")]
    public async Task Independent_window_native_timing()
    {
        Assert.True(AppProfile.IsPersonal&&!AppProfile.UsesDefaultDataRoot&&AppSettings.SaveDisabled&&Idle());
        foreach(var n in new[]{"QUICKCLIP_TEST_CAPTURE","QUICKCLIP_TEST_OBS_GAME_BRIDGE","QUICKCLIP_OBS_TRIAL","QUICKCLIP_TEST_RECYCLE_BIN"})
            Assert.Equal("0",Environment.GetEnvironmentVariable(n));
        var api=Environment.GetEnvironmentVariable("MUNINN_X_API")??"";
        var route=Environment.GetEnvironmentVariable("MUNINN_X_ROUTE")??"";
        int fps=int.Parse(Environment.GetEnvironmentVariable("MUNINN_X_FPS")??"0");
        var workload=Environment.GetEnvironmentVariable("MUNINN_X_WORKLOAD")??"generated";
        Assert.Equal("godot",workload);
        
        Assert.Equal("d3d12",api);
        Assert.Contains(api,new[]{"d3d11","d3d12"});Assert.Contains(route,new[]{"off","wgc"});Assert.Equal(60,fps);
        string output=Path.GetFullPath(Environment.GetEnvironmentVariable("MUNINN_X_OUTPUT")??"");
        Assert.StartsWith(Evidence+Path.DirectorySeparatorChar,output,StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(output));Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        for(DirectoryInfo? dir=new(output);dir!=null;dir=dir.Parent)Assert.False((dir.Attributes&FileAttributes.ReparsePoint)!=0);
        using var admission=File.Open(Path.Combine(Root,@"4. Shared\Locks\native-preview-admission.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        using var runtime=File.Open(Path.Combine(Root,@"4. Shared\Locks\native-preview-runtime.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        foreach(var n in new[]{"Muninn","QuickClip","testhost","Muninn.ObsHost","QuickClip.ObsHost","obs64","workload","GLTFSample_DX12","Godot_v4.7.2-stable_win64","Godot_v4.7.2-stable_win64_console","PresentMon-2.3.1-x64","LogonUI"})
            foreach(var p in Process.GetProcessesByName(n))using(p)Assert.Equal(Environment.ProcessId,p.Id);
        using var nativePin=Pin(Path.Combine(AppContext.BaseDirectory,"QuickClipCapture.dll"),"13033C23C54761031367C62D7FBCD4E1F74C73BAB4F8F86AD97FF6C14596F989");
        string project=Path.Combine(Evidence,"project");
        string work=Root+@"\7. Evidence\x12-independent-suite\godot-4.7.2\Godot_v4.7.2-stable_win64.exe";
        string workHash="AB1824F85BFD8E0E4128182C000C4003A3E042245B2967848D089B2A04B22424";
        using var configPin=Pin(Path.Combine(project,"manager.gd"),"9B53E0845FE80F1806659A6FF0633D9B21CB97244C7B375123F3B87B15A667FA");
        using var scenePin=Pin(Path.Combine(project,@"benchmarks\rendering\culling.gd"),"B19D7F10B094F337BE1B91864B835C22D975CE83D616D90CB9B1F5DC723E5A9B");
        using var workPin=Pin(work,workHash);
        
        admission.Dispose();
        const int w=1920,h=1080,measure=30;
        string title="Muninn Godot Native Timing";
        using var writer=new StreamWriter(new FileStream(Path.Combine(output,"samples.jsonl"),FileMode.CreateNew,FileAccess.Write,FileShare.Read)){AutoFlush=true};
        var json=new JsonSerializerOptions{IncludeFields=true};
        void Write(object x)=>writer.WriteLine(JsonSerializer.Serialize(x,json));
        var clock=Stopwatch.StartNew();
        Write(new{kind="configuration",workload,workHash,api,route,fps,width=w,height=h,warmup=8,measure,encoder="hevc_nvenc",videoKbps=20000,audio=false,camera=false,cursor=false,displayCapture=false,fallback=false});
        using var scope=new ExportProcessScope();
        using var fixture=Launch(scope,work,output,["--path",project,"--rendering-driver","d3d12","--audio-driver","Dummy","--resolution","1920x1080","--max-fps","0","--log-file",Path.Combine(output,"godot.log"),"--","--run-benchmarks","--include-benchmarks=rendering/culling/dynamic_rotate_cull","--save-json="+Path.Combine(output,"upstream-result.json")]);
        var fo=fixture.StandardOutput.ReadToEndAsync();var fe=fixture.StandardError.ReadToEndAsync();
        
        bool native=false;
        try
        {
            var limit=Stopwatch.StartNew();
            while(!File.Exists(Path.Combine(output,"ready.txt"))){Assert.True(Idle()&&!Locked()&&!fixture.HasExited&&limit.Elapsed.TotalSeconds<40,"Godot readiness timeout");await Task.Delay(100);}
            await Task.Delay(200);fixture.Refresh();
            Assert.Equal(fixture.Id,int.Parse(File.ReadAllText(Path.Combine(output,"ready.txt"))));
            Assert.False(fixture.HasExited);var hwnd=fixture.MainWindowHandle;Assert.Equal(title,fixture.MainWindowTitle);
            Assert.True(string.Equals(fixture.MainModule?.FileName,work,StringComparison.OrdinalIgnoreCase));
            var target=ObsTargetAdmission.Describe(hwnd.ToInt64(),Win32TargetProbe.Instance);Assert.True(target.HasValue);var t=target!.Value;
            Assert.Equal((uint)fixture.Id,t.Pid);Assert.Equal(fixture.StartTime.ToFileTimeUtc(),t.ProcessCreated);
            var owner=new WindowOwner(hwnd,t.Window.ThreadId,t.Pid,t.ProcessCreated);
            var display=Monitors.CurrentPhysicalDisplay(Monitors.ForWindow(owner));Assert.NotNull(display);Assert.Equal(@"\\.\DISPLAY1",display!.Device);
            bool Current()=>Idle()&&!Locked()&&!fixture.HasExited&&ObsTargetAdmission.Describe(hwnd.ToInt64(),Win32TargetProbe.Instance)==t&&GameDetector.IsObservableOwner(owner)&&Monitors.CurrentPhysicalDisplay(Monitors.ForWindow(owner))==display;
            Assert.True(Current());Write(new{kind="target-admitted",pid=fixture.Id,hwnd=hwnd.ToInt64(),created=t.ProcessCreated,title,elapsed=clock.Elapsed.TotalSeconds});
            
            CaptureEngine.Initialize();Assert.Equal(0,CaptureEngine.GetStats().Running);
            if(route!="off")
            {
                var backend=CaptureEngine.MonitorBackend.GameWindowGraphics;
                var s=CaptureEngine.StartWithStatus(display.Device,"",fps,w,h,"hevc_nvenc",20000,192,20,false,false,false,[],false,[],
                    new(){Backend=backend,Preset=CaptureEngine.NvencSpeed.BalancedP4,Diagnostics=1},display.Identity,owner,null,
                    obsTrial:null,obsDisplays:null);
                Assert.Null(s.Error);native=true;
                Assert.False(s.WindowUnavailable);
                // StartWithStatus admits the source; the first encoded frame arrives asynchronously.
                var readiness=Stopwatch.StartNew();
                while(!CaptureEngine.HasVideoOutput())
                {
                    Assert.True(Current(),"Target or idle admission changed before first frame");
                    Assert.Equal(1,CaptureEngine.GetStats().Running);
                    Assert.Equal(CaptureEngine.VideoLoss.None,CaptureEngine.VideoSourceLoss());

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

                    if(CaptureEngine.TryGetReplayMemoryStats(out var ring))Assert.Equal(0,ring.AudioPackets);
                }
            }
            for(int i=0;i<8;i++){await Task.Delay(1000);Verify();}
            
            
            
            
            using var self=Process.GetCurrentProcess();using var gg=new OwnedGpuTrace(fixture.Id);using var ag=new OwnedGpuTrace(self.Id);
            object Sample(Process p,OwnedGpuTrace g){p.Refresh();return new{pid=p.Id,cpuSeconds=p.TotalProcessorTime.TotalSeconds,memory=LiveResourceSampler.ReadProcessMemory(p),gpu=g.Sample()};}
            File.WriteAllText(Path.Combine(output,"start.txt"),"start");
            limit.Restart();while(!File.Exists(Path.Combine(output,"started.txt"))){Verify();Assert.True(limit.Elapsed.TotalSeconds<5);await Task.Delay(10);}
            var trace=Stopwatch.StartNew();int n=0;
            bool midSaved=false; while(trace.Elapsed.TotalSeconds<measure)
            {
                Verify();Write(new{kind="sample",elapsed=clock.Elapsed.TotalSeconds,traceSeconds=trace.Elapsed.TotalSeconds,game=Sample(fixture,gg),app=Sample(self,ag),stats=CaptureEngine.GetStats(),ring=CaptureEngine.TryGetReplayMemoryStats(out var ring)?ring:(CaptureEngine.ReplayMemoryStats?)null});
                n++;
                if(native&&!midSaved&&trace.Elapsed.TotalSeconds>=15)
                {
                    var mid=Stopwatch.StartNew();Assert.Null(CaptureEngine.Save(Path.Combine(output,"mid-measurement.mp4"),10,"Independent benchmark midpoint"));
                    Write(new{kind="mid-save",traceSeconds=trace.Elapsed.TotalSeconds,milliseconds=mid.Elapsed.TotalMilliseconds,stats=CaptureEngine.GetStats()});midSaved=true;
                }
                await Task.Delay(1000);
            }
            limit.Restart();string timing=Path.Combine(output,"timing.json");
            while(!File.Exists(timing)){Verify();Assert.True(limit.Elapsed.TotalSeconds<5);await Task.Delay(50);}
            using(var doc=JsonDocument.Parse(File.ReadAllText(timing)))
            {
                var r=doc.RootElement;Assert.Equal(fixture.Id,r.GetProperty("pid").GetInt32());
                Assert.Equal("rendering/culling/dynamic_rotate_cull",r.GetProperty("test").GetString());
                Assert.Equal(1920,r.GetProperty("width").GetInt32());Assert.Equal(1080,r.GetProperty("height").GetInt32());
                Assert.Equal(0,r.GetProperty("max_fps").GetInt32());Assert.Equal(0,r.GetProperty("vsync").GetInt32());
                var ticks=r.GetProperty("ticks_usec").EnumerateArray().Select(x=>x.GetInt64()).ToArray();
                Assert.True(ticks.Length>100);Assert.True(ticks.Zip(ticks.Skip(1),(a,b)=>b>a).All(x=>x));
                Assert.InRange(ticks[^1]-ticks[0],30_000_000,30_500_000);
                Assert.InRange(r.GetProperty("frames_drawn").GetInt32(),ticks.Length-4,ticks.Length+2);
                Write(new{kind="native-timing-verified",frames=ticks.Length-1,samples=n,seconds=(ticks[^1]-ticks[0])/1e6});
            }
            if(native)Assert.True(midSaved);
            
            
            Write(new{kind="trace-complete",seconds=trace.Elapsed.TotalSeconds,samples=n});
            if(native)
            {
                Verify();var sw=Stopwatch.StartNew();string clip=Path.Combine(output,"generated.mp4");
                Assert.Null(CaptureEngine.Save(clip,20,"Hardware calibration"));
                Write(new{kind="save",milliseconds=sw.Elapsed.TotalMilliseconds,stats=CaptureEngine.GetStats(),diagnostics=CaptureEngine.VideoDiagnostics()});
                CaptureEngine.Stop();
                native=false;
                var info=await MediaInfo.ProbeAsync(clip,localOnly:true);Assert.NotNull(info.Video);Assert.Equal((w,h),(info.Video!.Width,info.Video.Height));Assert.Empty(info.Audio);Assert.InRange(info.Duration,18,22);
                using var f=File.OpenRead(clip);Write(new{kind="media",info.Duration,sha256=Convert.ToHexString(SHA256.HashData(f)),audio=0});
            }
            File.WriteAllText(Path.Combine(output,"finish.txt"),"finish");Assert.True(fixture.WaitForExit(10000));Assert.Equal(0,fixture.ExitCode);Write(new{kind="complete",elapsed=clock.Elapsed.TotalSeconds});
        }
        catch(Exception ex){Write(new{kind="failure",type=ex.GetType().Name,reason=ex.Message});throw;}
        finally
        {
            try{if(native)CaptureEngine.Stop();}
            finally
            {

                if(!fixture.HasExited){fixture.CloseMainWindow();if(!fixture.WaitForExit(3000)){fixture.Kill();fixture.WaitForExit();}}
                File.WriteAllText(Path.Combine(output,"workload.stdout.log"),await fo);File.WriteAllText(Path.Combine(output,"workload.stderr.log"),await fe);
                Write(new{kind="cleanup",workloadExit=fixture.ExitCode,localIdle=Idle()});
            }
        }
    }
}
