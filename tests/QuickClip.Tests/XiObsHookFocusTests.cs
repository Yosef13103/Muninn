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
public sealed class XiObsHookFocusTests
{
    private const string Root=@"F:\Projects\Codes\Muninn";
    
    private const string Evidence=Root+@"\7. Evidence\xi-obs-focus-20261206";
    
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Size,Tick; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref Input info);
    [DllImport("kernel32.dll")] private static extern uint GetProcessId(Microsoft.Win32.SafeHandles.SafeProcessHandle p);
    [StructLayout(LayoutKind.Sequential)] private struct Rect{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd,out Rect rect);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowTextW(nint hwnd,System.Text.StringBuilder title,int count);
    private static string WindowTitle(nint hwnd){var b=new System.Text.StringBuilder(2048);return GetWindowTextW(hwnd,b,b.Capacity)>0?b.ToString():"";}
    private static bool Idle(){var i=new Input{Size=(uint)Marshal.SizeOf<Input>()};return GetLastInputInfo(ref i)&&unchecked((uint)Environment.TickCount-i.Tick)>=120000;}
    private static bool Locked(){var ps=Process.GetProcessesByName("LogonUI");try{return ps.Length!=0;}finally{foreach(var p in ps)p.Dispose();}}
    private static FileStream Pin(string path,string hash)
    {
        var f=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try{Assert.Equal(hash,Convert.ToHexString(SHA256.HashData(f)));return f;}
        catch{f.Dispose();throw;}
    }
    private static Process Launch(ExportProcessScope scope,string exe,string cwd,string output,IEnumerable<string> args)
    {
        var i=new ProcessStartInfo(exe){WorkingDirectory=cwd,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var a in args)i.ArgumentList.Add(a);
        foreach(var n in new[]{"APPDATA","LOCALAPPDATA","TEMP","TMP"}){var sub=Path.Combine(output,n);Directory.CreateDirectory(sub);i.Environment[n]=sub;}
        i.Environment["MUNINN_NATIVE_TIMING_DIR"]=output;
        var p=Process.Start(i)!;
        try{scope.Attach(p);return p;}catch{if(!p.HasExited)p.Kill();p.Dispose();throw;}
    }
    // Observe the exact owned fixture only, during acquisition (not the FPS window).
    // Module path and on-disk hash are observations, not proof of in-memory byte identity.
    private static async Task ObserveHookModules(int pid,long created,string image,string output,CancellationToken stop)
    {
        using var log=new StreamWriter(new FileStream(Path.Combine(output,"hook-modules.jsonl"),FileMode.CreateNew,FileAccess.Write,FileShare.Read)){AutoFlush=true};
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Record(object value)=>log.WriteLine(JsonSerializer.Serialize(value));
        var limit=Stopwatch.StartNew();
        while(!stop.IsCancellationRequested&&limit.Elapsed.TotalSeconds<45)
        {
            try
            {
                using var process=Process.GetProcessById(pid);
                if(process.HasExited||process.StartTime.ToFileTimeUtc()!=created||!string.Equals(process.MainModule?.FileName,image,StringComparison.OrdinalIgnoreCase))
                {
                    Record(new{kind="identity-ended",seconds=limit.Elapsed.TotalSeconds});
                    break;
                }
                foreach(ProcessModule module in process.Modules)
                {
                    if(!string.Equals(module.ModuleName,"graphics-hook32.dll",StringComparison.OrdinalIgnoreCase)&&
                       !string.Equals(module.ModuleName,"graphics-hook64.dll",StringComparison.OrdinalIgnoreCase))continue;
                    string path=module.FileName;
                    if(seen.Contains(path))continue;
                    using var f=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                    Record(new{kind="hook-module",seconds=limit.Elapsed.TotalSeconds,pid,created,path,diskSha256=Convert.ToHexString(SHA256.HashData(f)),imageSize=module.ModuleMemorySize});
                    seen.Add(path);
                }
            }
            catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                string key="probe-error:"+ex.GetType().Name;
                if(seen.Add(key))Record(new{kind="probe-unavailable",seconds=limit.Elapsed.TotalSeconds,error=ex.GetType().Name});
            }
            try{await Task.Delay(200,stop);}catch(OperationCanceledException){break;}
        }
        Record(new{kind="probe-complete",seconds=limit.Elapsed.TotalSeconds,hookObserved=seen.Any(x=>!x.StartsWith("probe-error:",StringComparison.Ordinal))});
    }
    // Poll until the title is unchanged for a settle window. The bare default
    // precedes Terraria's post-load retitle, so it must persist much longer.
    private static async Task<string> SettledTitle(Process fixture,Stopwatch limit)
    {
        string last="";var stable=Stopwatch.StartNew();
        while(true)
        {
            Assert.True(Idle()&&!Locked()&&!fixture.HasExited&&limit.Elapsed.TotalSeconds<90,"Terraria title did not settle");
            fixture.Refresh();string now=fixture.MainWindowTitle;
            if(now!=last){last=now;stable.Restart();}
            if(!string.IsNullOrWhiteSpace(last)&&stable.Elapsed.TotalSeconds>=(last=="Terraria"?20:6))return last;
            await Task.Delay(500);
        }
    }
    [OptInFact("MUNINN_TEST_OBS_HOOK_FOCUS")]
    public async Task Independent_game_hook_focus()
    {
        Assert.True(AppProfile.IsPersonal&&!AppProfile.UsesDefaultDataRoot&&AppSettings.SaveDisabled&&Idle());
        foreach(var n in new[]{"QUICKCLIP_TEST_CAPTURE","QUICKCLIP_TEST_OBS_GAME_BRIDGE","QUICKCLIP_OBS_TRIAL","QUICKCLIP_TEST_RECYCLE_BIN"})
            Assert.Equal("0",Environment.GetEnvironmentVariable(n));
        var api=Environment.GetEnvironmentVariable("MUNINN_X_API")??"";
        var route=Environment.GetEnvironmentVariable("MUNINN_X_ROUTE")??"";
        int fps=int.Parse(Environment.GetEnvironmentVariable("MUNINN_X_FPS")??"0");
        var workload=Environment.GetEnvironmentVariable("MUNINN_X_WORKLOAD")??"generated";
        Assert.Contains(workload,new[]{"godot-gl","terraria"});
        bool terraria=workload=="terraria";
        Assert.Equal(terraria?"d3d9":"opengl3",api);
        Assert.Contains(route,new[]{"off","obs-off","obs-on","stock-off","stock-on","wgc"});Assert.Equal(60,fps);
        const int h=1080,w=1920;
        bool hookOnly=Environment.GetEnvironmentVariable("MUNINN_X_HOOK_ONLY")=="1";
        bool stockRoute=route.StartsWith("stock-",StringComparison.Ordinal);
        string output=Path.GetFullPath(Environment.GetEnvironmentVariable("MUNINN_X_OUTPUT")??"");
        Assert.StartsWith(Evidence+Path.DirectorySeparatorChar,output,StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(output));Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        for(DirectoryInfo? dir=new(output);dir!=null;dir=dir.Parent)Assert.False((dir.Attributes&FileAttributes.ReparsePoint)!=0);
        using var admission=File.Open(Path.Combine(Root,@"4. Shared\Locks\native-preview-admission.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        using var runtime=File.Open(Path.Combine(Root,@"4. Shared\Locks\native-preview-runtime.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        foreach(var n in new[]{"Muninn","QuickClip","testhost","Muninn.ObsHost","QuickClip.ObsHost","obs64","workload","GLTFSample_DX12","Terraria","Godot_v4.7.2-stable_win64","Godot_v4.7.2-stable_win64_console","PresentMon-2.3.1-x64","LogonUI"})
            foreach(var p in Process.GetProcessesByName(n))using(p)Assert.Equal(Environment.ProcessId,p.Id);
        using var nativePin=Pin(Path.Combine(AppContext.BaseDirectory,"QuickClipCapture.dll"),"820838E2C9AEC448E680F8D95B991F9E485E0904805327023829B34379575CD2");
        string project=Path.Combine(Evidence,"project-1080");
        string work=terraria?Path.Combine(Evidence,@"terraria\Terraria.exe"):Root+@"\7. Evidence\x12-independent-suite\godot-4.7.2\Godot_v4.7.2-stable_win64.exe";
        string workHash=terraria?"B328576BADF48C4247D2C841DBCE2C69F768D5E85491D21F72FC36C2D2D3BB01":"AB1824F85BFD8E0E4128182C000C4003A3E042245B2967848D089B2A04B22424";
        using var configPin=Pin(Path.Combine(project,"manager.gd"),"9B53E0845FE80F1806659A6FF0633D9B21CB97244C7B375123F3B87B15A667FA");
        using var scenePin=Pin(Path.Combine(project,@"benchmarks\rendering\bunnymark.gd"),"5899E01A789BFF0DA54824893A93A7FA6FE2B3408AA92E3C478869FA94D3207E");
        using var workPin=Pin(work,workHash);
        using var fixtureConfig=terraria?Pin(Path.Combine(Evidence,"terraria-fixture-config.json"),"428E50A3EF6E655E6E3AC00F3DB1629DCD7BF90622882EA53D665C96FA45715A"):null;
        using var projectPin=Pin(Path.Combine(project,"project.godot"),"E942995C87024BFDC22C5FD9B599D4C8E4B653D2AB05F23787F74C16B197AFB7");
        
        admission.Dispose();
        const int measure=30;
        string title=terraria?"":"Muninn Godot Native Timing";string saveDir=Path.Combine(output,"terraria-save");if(terraria){Directory.CreateDirectory(saveDir);File.Copy(Path.Combine(Evidence,"terraria-fixture-config.json"),Path.Combine(saveDir,"config.json"));}
        using var writer=new StreamWriter(new FileStream(Path.Combine(output,"samples.jsonl"),FileMode.CreateNew,FileAccess.Write,FileShare.Read)){AutoFlush=true};
        var json=new JsonSerializerOptions{IncludeFields=true};
        void Write(object x)=>writer.WriteLine(JsonSerializer.Serialize(x,json));
        var clock=Stopwatch.StartNew();
        Write(new{kind="configuration",workload,workHash,api,route,fps,warmup=8,measure,encoder="hevc_nvenc",videoKbps=20000,audio=false,camera=false,cursor=false,displayCapture=false,fallback=false,scope=terraria?"disposable-first-run-menu":"upstream-bunnymark",hookOnly,saveDir=terraria?saveDir:null});
        using var scope=new ExportProcessScope();
        using var fixture=Launch(scope,work,terraria?Path.GetDirectoryName(work)!:output,output,terraria?["-savedirectory",saveDir]:["--path",project,"--rendering-method","gl_compatibility","--rendering-driver","opengl3","--audio-driver","Dummy","--resolution",w+"x"+h,"--max-fps","0","--log-file",Path.Combine(output,"godot.log"),"--","--run-benchmarks","--include-benchmarks=rendering/bunnymark/bunnymark_sprite2d_5000","--save-json="+Path.Combine(output,"upstream-result.json")]);
        var fo=fixture.StandardOutput.ReadToEndAsync();var fe=fixture.StandardError.ReadToEndAsync();
        
        bool native=false;ObsTrialSession? trial=null;Process? host=null;XiHookStockReference? stock=null;string? refusal=null;
        try
        {
            var limit=Stopwatch.StartNew();
            if(terraria)
            {
                while(true)
                {
                    fixture.Refresh();Assert.True(Idle()&&!Locked()&&!fixture.HasExited&&limit.Elapsed.TotalSeconds<40,"Terraria readiness timeout");
                    if(fixture.MainWindowHandle!=0&&!string.IsNullOrWhiteSpace(fixture.MainWindowTitle))break;
                    await Task.Delay(250);
                }
                // Terraria first shows the XNA default "Terraria", then retitles itself with a
                // random subtitle once content has loaded (observed: "Super Terraria Kart").
                // The exact title is part of both the stock OBS selector and this fixture's
                // identity, so admit only a title that has settled; never a prefix match.
                title=await SettledTitle(fixture,limit);
                Write(new{kind="title-settled",seconds=limit.Elapsed.TotalSeconds,bareDefault=title=="Terraria"});
                Assert.True(Directory.Exists(saveDir));
                // The pinned game config defines source/encoder geometry; HWND dimensions can be DPI-scaled.
            }
            else
            {
                while(!File.Exists(Path.Combine(output,"ready.txt"))){Assert.True(Idle()&&!Locked()&&!fixture.HasExited&&limit.Elapsed.TotalSeconds<40,"Godot readiness timeout");await Task.Delay(100);}
                await Task.Delay(200);fixture.Refresh();Assert.Equal(fixture.Id,int.Parse(File.ReadAllText(Path.Combine(output,"ready.txt"))));
            }
            Assert.False(fixture.HasExited);var hwnd=fixture.MainWindowHandle;Assert.Equal(title,fixture.MainWindowTitle);
            Assert.True(string.Equals(fixture.MainModule?.FileName,work,StringComparison.OrdinalIgnoreCase));
            var target=ObsTargetAdmission.Describe(hwnd.ToInt64(),Win32TargetProbe.Instance);Assert.True(target.HasValue);var t=target!.Value;
            Assert.Equal((uint)fixture.Id,t.Pid);Assert.Equal(fixture.StartTime.ToFileTimeUtc(),t.ProcessCreated);
            var owner=new WindowOwner(hwnd,t.Window.ThreadId,t.Pid,t.ProcessCreated);
            var display=Monitors.CurrentPhysicalDisplay(Monitors.ForWindow(owner));Assert.NotNull(display);Assert.Equal(@"\\.\DISPLAY1",display!.Device);
            Assert.True(GetClientRect(hwnd,out var rect));int clientWidth=rect.Right-rect.Left,clientHeight=rect.Bottom-rect.Top;
            Assert.InRange(clientWidth,640,3440);Assert.InRange(clientHeight,360,1440);
            // First failing conjunct, recorded once (any thread); the aggregate result is unchanged.
            string? Refusal()=>!Idle()?"idle":Locked()?"locked":fixture.HasExited?"exited":
                ObsTargetAdmission.Describe(hwnd.ToInt64(),Win32TargetProbe.Instance)!=t?"target":
                WindowTitle(hwnd)!=title?"title":!GameDetector.IsObservableOwner(owner)?"owner":
                Monitors.CurrentPhysicalDisplay(Monitors.ForWindow(owner))!=display?"display":
                !GetClientRect(hwnd,out var client)||client.Right-client.Left!=clientWidth||client.Bottom-client.Top!=clientHeight?"client-size":null;
            bool Current()
            {
                if(Refusal() is not {} reason)return true;
                Interlocked.CompareExchange(ref refusal,reason,null);
                return false;
            }
            Assert.True(Current());Write(new{kind="target-admitted",pid=fixture.Id,hwnd=hwnd.ToInt64(),created=t.ProcessCreated,title,width=w,height=h,clientWidth,clientHeight,dpi=GetDpiForWindow(hwnd),elapsed=clock.Elapsed.TotalSeconds});
            
            using var probeStop=new CancellationTokenSource();
            var moduleProbe=route is "off" or "wgc"?Task.CompletedTask:Task.Run(()=>ObserveHookModules(fixture.Id,t.ProcessCreated,work,output,probeStop.Token));
            try{
            CaptureEngine.Initialize();Assert.Equal(0,CaptureEngine.GetStats().Running);
            if(stockRoute)
            {
                stock=new XiHookStockReference(output,Current);
                await stock.Start(hwnd,title,route,w,h,fps,Path.GetFileName(work),hookOnly);
                Write(new{kind="stock-ready",pid=stock.Process.Id,route});
            }
            else if(route!="off")
            {
                if(route.StartsWith("obs-",StringComparison.Ordinal))
                {
                    int adapter=CaptureEngine.qc_obs_display_adapter(display.Device);Assert.True(adapter>=0);
                    trial=ObsTrialSession.StartBundled(owner,t,Current,w,h,fps,adapter,false,route=="obs-on");
                    Assert.True(trial.Current&&trial.TextureHandle!=0&&trial.TextureHandle!=uint.MaxValue);
                    host=Process.GetProcessById(checked((int)GetProcessId(trial.HostProcess)));
                    Assert.Equal((long)trial.HostCreated,host.StartTime.ToFileTimeUtc());
                    Write(new{kind="hook-ready",hostPid=host.Id,hookFrameIntervalNs=trial.HookFrameIntervalNs});
                }
                if(hookOnly)Write(new{kind="hook-only-host",encoding=false,sharedTextureConsumer=false});
                if(!hookOnly){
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
                if(route=="wgc") Assert.Contains("Windows Graphics Capture (window)",CaptureEngine.VideoDiagnostics(),StringComparison.OrdinalIgnoreCase); else Assert.Contains("OBS",CaptureEngine.VideoDiagnostics(),StringComparison.OrdinalIgnoreCase);
                Write(new{kind="capture-start",backend=backend.ToString(),diagnostics=CaptureEngine.VideoDiagnostics(),elapsed=clock.Elapsed.TotalSeconds});
                }
            }
            }finally{probeStop.Cancel();await moduleProbe;}
            void Verify()
            {
                Assert.True(Current(),"Exact target or local idle authorization changed: "+(Volatile.Read(ref refusal)??"unknown"));if(stock!=null){Assert.False(stock.Process.HasExited);if(hookOnly){Assert.False(File.Exists(Path.Combine(output,"stock-unexpected-output.txt")));Assert.False(File.Exists(Path.Combine(output,"stock-source-lost.txt")));Assert.InRange((DateTime.UtcNow-File.GetLastWriteTimeUtc(Path.Combine(output,"stock-hook-only.txt"))).TotalSeconds,0,3);}}if(hookOnly)Assert.Equal(0,CaptureEngine.GetStats().Running);if(trial!=null)Assert.True(trial.Current);
                if(native)
                {
                    Assert.Equal(1,CaptureEngine.GetStats().Running);Assert.Equal(CaptureEngine.VideoLoss.None,CaptureEngine.VideoSourceLoss());

                    if(CaptureEngine.TryGetReplayMemoryStats(out var ring))Assert.Equal(0,ring.AudioPackets);
                }
            }
            for(int i=0;i<8;i++){await Task.Delay(1000);Verify();}
            
            
            
            
            using var self=Process.GetCurrentProcess();using var gg=new OwnedGpuTrace(fixture.Id);using var ag=new OwnedGpuTrace(self.Id);using var hg=host==null?null:new OwnedGpuTrace(host.Id);using var sg=stock==null?null:new OwnedGpuTrace(stock.Process.Id);
            object Sample(Process p,OwnedGpuTrace g){p.Refresh();return new{pid=p.Id,cpuSeconds=p.TotalProcessorTime.TotalSeconds,memory=LiveResourceSampler.ReadProcessMemory(p),gpu=g.Sample()};}
            if(!terraria)
            {
                File.WriteAllText(Path.Combine(output,"start.txt"),"start");
                limit.Restart();while(!File.Exists(Path.Combine(output,"started.txt"))){Verify();Assert.True(limit.Elapsed.TotalSeconds<5);await Task.Delay(10);}
            }
            var trace=Stopwatch.StartNew();int n=0;
            bool midSaved=false;Stopwatch? stockSave=null;while(trace.Elapsed.TotalSeconds<measure)
            {
                Verify();Write(new{kind="sample",elapsed=clock.Elapsed.TotalSeconds,traceSeconds=trace.Elapsed.TotalSeconds,game=Sample(fixture,gg),app=Sample(self,ag),host=host==null?null:Sample(host,hg!),stock=stock==null?null:Sample(stock.Process,sg!),stats=CaptureEngine.GetStats(),diagnostics=native?CaptureEngine.VideoDiagnostics():null,ring=CaptureEngine.TryGetReplayMemoryStats(out var ring)?ring:(CaptureEngine.ReplayMemoryStats?)null});
                n++;
                if(stock!=null&&!hookOnly&&!midSaved&&stockSave==null&&trace.Elapsed.TotalSeconds>=15){stockSave=Stopwatch.StartNew();stock.BeginSave(1);Write(new{kind="stock-save-request",traceSeconds=trace.Elapsed.TotalSeconds});}
                if(stockSave!=null&&!midSaved&&stock!.Saved(1)){midSaved=true;Write(new{kind="stock-save-observed",milliseconds=stockSave.Elapsed.TotalMilliseconds});}
                if(native&&!midSaved&&trace.Elapsed.TotalSeconds>=15)
                {
                    var mid=Stopwatch.StartNew();Assert.Null(CaptureEngine.Save(Path.Combine(output,"mid-measurement.mp4"),20,"Independent benchmark midpoint"));
                    Write(new{kind="mid-save",traceSeconds=trace.Elapsed.TotalSeconds,milliseconds=mid.Elapsed.TotalMilliseconds,stats=CaptureEngine.GetStats()});midSaved=true;
                }
                await Task.Delay(1000);
            }
            if(!terraria){
            limit.Restart();string timing=Path.Combine(output,"timing.json");
            while(!File.Exists(timing)){Verify();Assert.True(limit.Elapsed.TotalSeconds<5);await Task.Delay(50);}
            using(var doc=JsonDocument.Parse(File.ReadAllText(timing)))
            {
                var r=doc.RootElement;Assert.Equal(fixture.Id,r.GetProperty("pid").GetInt32());
                Assert.Equal("rendering/bunnymark/bunnymark_sprite2d_5000",r.GetProperty("test").GetString());
                Assert.Equal(w,r.GetProperty("width").GetInt32());Assert.Equal(h,r.GetProperty("height").GetInt32());
                Assert.Equal(0,r.GetProperty("max_fps").GetInt32());Assert.Equal(0,r.GetProperty("vsync").GetInt32());
                var ticks=r.GetProperty("ticks_usec").EnumerateArray().Select(x=>x.GetInt64()).ToArray();
                Assert.True(ticks.Length>100);Assert.True(ticks.Zip(ticks.Skip(1),(a,b)=>b>a).All(x=>x));
                Assert.InRange(ticks[^1]-ticks[0],30_000_000,30_500_000);
                Assert.InRange(r.GetProperty("frames_drawn").GetInt32(),ticks.Length-4,ticks.Length+2);
                Write(new{kind="native-timing-verified",frames=ticks.Length-1,samples=n,seconds=(ticks[^1]-ticks[0])/1e6});
            }
            }
            else Write(new{kind="menu-only",gameFpsAvailable=false,reason="No reliable game frame-timing collector; no physical input or gameplay"});
            if(native||(stockRoute&&!hookOnly))Assert.True(midSaved);
            
            
            Write(new{kind="trace-complete",seconds=trace.Elapsed.TotalSeconds,samples=n});
            if(stock!=null&&!hookOnly){Verify();stock.BeginSave(2);var save=Stopwatch.StartNew();while(!stock.Saved(2)){Verify();Assert.True(save.Elapsed.TotalSeconds<8);await Task.Delay(50);}Write(new{kind="stock-final-save-observed",milliseconds=save.Elapsed.TotalMilliseconds});await stock.Stop();}
            if(native)
            {
                Verify();var sw=Stopwatch.StartNew();string clip=Path.Combine(output,"generated.mp4");
                Assert.Null(CaptureEngine.Save(clip,20,"Hardware calibration"));
                Write(new{kind="save",milliseconds=sw.Elapsed.TotalMilliseconds,stats=CaptureEngine.GetStats(),diagnostics=CaptureEngine.VideoDiagnostics()});
                if(trial!=null){ObsTrialSession.ReleaseOrdered(trial.Revoke,CaptureEngine.Stop,trial.Dispose);Write(new{kind="producer-pacing",lines=trial.ProducerPacingLines});trial=null;}else CaptureEngine.Stop();
                native=false;
                var info=await MediaInfo.ProbeAsync(clip,localOnly:true);Assert.NotNull(info.Video);Assert.Equal((w,h),(info.Video!.Width,info.Video.Height));Assert.Empty(info.Audio);Assert.InRange(info.Duration,18,22);
                using var f=File.OpenRead(clip);Write(new{kind="media",info.Duration,sha256=Convert.ToHexString(SHA256.HashData(f)),audio=0});
            }
            if(stock!=null&&!terraria)
            {
                // Matched teardown order: every Muninn route releases its hook host
                // (ReleaseOrdered) before the fixture exits; the stock control used to
                // keep its game_capture source hooked until after the Godot GL exit,
                // where 0xC0000005 reproduced only on stock routes. Release first.
                var released=stock;stock=null;var sw=Stopwatch.StartNew();
                released.Dispose();
                Assert.False(fixture.HasExited);
                Write(new{kind="stock-released",milliseconds=sw.Elapsed.TotalMilliseconds,beforeFixtureExit=true});
            }
            if(!terraria){File.WriteAllText(Path.Combine(output,"finish.txt"),"finish");Assert.True(fixture.WaitForExit(10000));Assert.Equal(0,fixture.ExitCode);}
            Write(new{kind="complete",elapsed=clock.Elapsed.TotalSeconds});
        }
        catch(Exception ex){Write(new{kind="failure",type=ex.GetType().Name,reason=ex.Message,authorizationRefusal=Volatile.Read(ref refusal)});throw;}
        finally
        {
            try{trial?.Revoke();if(native)CaptureEngine.Stop();}
            finally
            {

                trial?.Dispose();if(trial!=null)Write(new{kind="producer-pacing",lines=trial.ProducerPacingLines});host?.Dispose();stock?.Dispose();
                if(!fixture.HasExited){fixture.CloseMainWindow();if(!fixture.WaitForExit(3000)){fixture.Kill();fixture.WaitForExit();}}
                File.WriteAllText(Path.Combine(output,"workload.stdout.log"),await fo);File.WriteAllText(Path.Combine(output,"workload.stderr.log"),await fe);
                Write(new{kind="cleanup",workloadExit=fixture.ExitCode,localIdle=Idle()});
            }
        }
    }
}
