using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using QuickClip.Media;

namespace QuickClip.Tests;

internal sealed class XiStockObsReference : IDisposable
{
    private const string Root=@"F:\Projects\Codes\Muninn";
    private const string Matrix=Root+@"\7. Evidence\xi-full-matrix-20261206";
    private const string Reference=Root+@"\7. Evidence\x11-independent-reference";
    private const string Obs=Reference+@"\stock-obs";
    private const string Template=Reference+@"\corrected-stock-wgc\portable-config\obs-studio";
    private const string Config=Obs+@"\config\obs-studio";
    private readonly string output;
    private readonly Func<bool> current;
    private readonly ExportProcessScope scope=new(); private Process? process;
    private Task<string>? stdout,stderr;
    private bool ownsConfig;
    internal Process Process=>process??throw new InvalidOperationException();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassNameW(nint hwnd,StringBuilder name,int count);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    private static string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static void Write(string path,string text)=>File.WriteAllText(path,text,new UTF8Encoding(false));
    internal XiStockObsReference(string output,Func<bool> current){this.output=output;this.current=current;}
    private void Check(){Assert.True(current(),"Owned target no longer admitted");Assert.False(Process.HasExited);}
    internal async Task Start(Process fixture,nint hwnd,string title,string route,int w,int h,int fps)
    {
        Assert.True(current());Assert.False(Directory.Exists(Path.Combine(Obs,"config")));
        Assert.True(File.Exists(Path.Combine(Obs,"portable_mode.txt")));
        Assert.Equal("800924D5A9300FF6F0DE227CD870BBAC86790AF5E93899D6740928E2013A359B",Hash(Path.Combine(Obs,@"bin\64bit\obs64.exe")));
        Assert.Equal("C625F0C70FCB29BC025A06FFA0533CEF8B0547EC8E5F9B45BFA1509EB86244AF",Hash(Path.Combine(Matrix,"stock-control.lua")));
        var cls=new StringBuilder(256);Assert.True(GetClassNameW(hwnd,cls,cls.Capacity)>0);
        Assert.DoesNotContain(":",title);Assert.DoesNotContain(":",cls.ToString());
        string profiles=Path.Combine(Config,@"basic\profiles\Reference"),scenes=Path.Combine(Config,@"basic\scenes"),media=Path.Combine(output,"media");
        ownsConfig=true;
        Directory.CreateDirectory(profiles);Directory.CreateDirectory(scenes);Directory.CreateDirectory(media);
        const string global="[General]\nFirstRun=true\nEnableAutoUpdates=false\nProcessPriority=Normal\n[Basic]\nProfile=Reference\nProfileDir=Reference\nSceneCollection=Muninn Control\nSceneCollectionFile=Muninn_Control\n[BasicWindow]\nPreviewEnabled=false\nStudioMode=false\nRecordWhenStreaming=false\nReplayBufferWhileStreaming=false\nWarnBeforeStoppingRecord=false\nWarnBeforeStartingRecord=false\nConfirmOnExit=false\n[Video]\nRenderer=Direct3D 11\n[Audio]\nDisableAudioDucking=true\n";
        Write(Path.Combine(Config,"global.ini"),global);Write(Path.Combine(Config,"user.ini"),global);
        var profile=File.ReadAllText(Path.Combine(Template,@"basic\profiles\Reference\basic.ini"));
        var dest=media.Replace(@"\",@"\\");
        profile=System.Text.RegularExpressions.Regex.Replace(profile,@"(?m)^(BaseCX|OutputCX)=.*$","$1="+w);
        profile=System.Text.RegularExpressions.Regex.Replace(profile,@"(?m)^(BaseCY|OutputCY)=.*$","$1="+h);
        profile=System.Text.RegularExpressions.Regex.Replace(profile,@"(?m)^FPSCommon=.*$","FPSCommon="+fps);
        profile=System.Text.RegularExpressions.Regex.Replace(profile,@"(?m)^(RecFilePath|FFFilePath|FilePath)=.*$",m=>m.Groups[1].Value+"="+dest);
        Write(Path.Combine(profiles,"basic.ini"),profile);
        File.Copy(Path.Combine(Template,@"basic\profiles\Reference\recordEncoder.json"),Path.Combine(profiles,"recordEncoder.json"));
        var scene=JsonNode.Parse(File.ReadAllText(Path.Combine(Template,@"basic\scenes\Muninn_Control.json")))!.AsObject();
        var sources=scene["sources"]!.AsArray();
        Assert.Equal(2,sources.Count);Assert.Equal("window_capture",sources[0]!["id"]!.GetValue<string>());Assert.Equal("scene",sources[1]!["id"]!.GetValue<string>());
        fixture.Refresh();
        Assert.False(fixture.HasExited);
        Assert.Equal(hwnd,fixture.MainWindowHandle);
        Assert.Equal(title,fixture.MainWindowTitle);
        Assert.True(GetWindowThreadProcessId(hwnd,out uint pid)!=0);
        Assert.Equal((uint)fixture.Id,pid);
        string exe=Path.GetFileName(fixture.MainModule!.FileName);
        Assert.Contains(exe,new[]{"Godot_v4.7.2-stable_win64.exe","AvSyncFixture.exe"});
        if(exe=="AvSyncFixture.exe") Assert.StartsWith("MuninnAV-",title,StringComparison.Ordinal);
        Assert.True(current());
        string window=title+":"+cls+":"+exe;
        bool game=route is not ("stock-wgc" or "stock-bitblt");
        sources[0]!["id"]=game?"game_capture":"window_capture";
        sources[0]!["versioned_id"]=game?"game_capture":"window_capture";
        sources[0]!["settings"]=game?new JsonObject{["window"]=window,["capture_mode"]="window",["priority"]=0,["capture_audio"]=false,["capture_cursor"]=false,["capture_overlays"]=false,["limit_framerate"]=route=="stock-on",["sli_compatibility"]=route=="stock-shmem"}:
            new JsonObject{["window"]=window,["priority"]=0,["capture_audio"]=false,["method"]=route=="stock-bitblt"?1:2,["cursor"]=false,["client_area"]=true};
        sources[1]!["settings"]!["items"]![0]!["bounds"]!["x"]=w;
        sources[1]!["settings"]!["items"]![0]!["bounds"]!["y"]=h;
        string script=Path.Combine(output,"stock-control.lua");File.Copy(Path.Combine(Matrix,"stock-control.lua"),script);
        scene["modules"]=new JsonObject{["scripts-tool"]=new JsonArray(new JsonObject{["path"]=script.Replace('\\','/'),["settings"]=new JsonObject()})};
        Write(Path.Combine(scenes,"Muninn_Control.json"),scene.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));
        var launch=new ProcessStartInfo(Path.Combine(Obs,@"bin\64bit\obs64.exe")){WorkingDirectory=Path.Combine(Obs,@"bin\64bit"),UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var a in new[]{"--portable","--disable-updater","--only-bundled-plugins","--collection","Muninn Control","--profile","Reference"})launch.ArgumentList.Add(a);
        foreach(var n in new[]{"APPDATA","LOCALAPPDATA","TEMP","TMP"}){var sub=Path.Combine(output,"stock-"+n);Directory.CreateDirectory(sub);launch.Environment[n]=sub;}
        Assert.True(current());process=System.Diagnostics.Process.Start(launch)!;try{scope.Attach(process);}catch{if(!process.HasExited)process.Kill();throw;}stdout=process.StandardOutput.ReadToEndAsync();stderr=process.StandardError.ReadToEndAsync();
        var sw=Stopwatch.StartNew();
        while(sw.Elapsed.TotalSeconds<25)
        {
            Check();string log=Log();
            bool acquired=game?(route=="stock-shmem"?log.Contains("d3d11 memory capture successful")&&log.Contains("memory capture successful")&&!log.Contains("shared texture capture successful"):(log.Contains("shared texture capture successful")||log.Contains("memory capture successful"))):log.Contains(route=="stock-bitblt"?"method chosen: BitBlt":"method chosen: WGC");
            string sourceReady=Path.Combine(output,"stock-source-ready.txt");
            if(acquired&&File.Exists(Path.Combine(output,"stock-active.txt"))&&File.Exists(sourceReady))
            {
                string size;try{size=File.ReadAllText(sourceReady);}catch(IOException){await Task.Delay(100);continue;}
                if(size==w+"x"+h)return;
            }
            await Task.Delay(100);
        }
        throw new InvalidOperationException("Stock capture acquisition not established; inspect isolated log.");
    }
    private string Log()
    {
        var dir=Path.Combine(Config,"logs");if(!Directory.Exists(dir))return "";
        var path=Directory.GetFiles(dir).SingleOrDefault();if(path==null)return "";
        using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var sr=new StreamReader(f);return sr.ReadToEnd();
    }
    internal void BeginSave(int index){Check();Write(Path.Combine(output,$"stock-save-{index}.txt"),"save");}
    internal bool Saved(int index)=>File.Exists(Path.Combine(output,$"stock-saved-{index}.txt"));
    internal async Task Stop()
    {
        Check();Write(Path.Combine(output,"stock-stop.txt"),"stop");
        var sw=Stopwatch.StartNew();while(!File.Exists(Path.Combine(output,"stock-stopped.txt"))){Check();Assert.True(sw.Elapsed.TotalSeconds<8);await Task.Delay(50);}
    }
    public void Dispose()
    {
        try
        {
            if(process!=null)
            {
                if(!process.HasExited){process.CloseMainWindow();if(!process.WaitForExit(5000)){process.Kill(true);process.WaitForExit();}}
                Write(Path.Combine(output,"stock.stdout.log"),stdout?.GetAwaiter().GetResult()??"");
                Write(Path.Combine(output,"stock.stderr.log"),stderr?.GetAwaiter().GetResult()??"");
                process.Dispose();
            }
        }
        finally
        {
            scope.Dispose(); if(ownsConfig&&Directory.Exists(Path.Combine(Obs,"config")))
                Directory.Move(Path.Combine(Obs,"config"),Path.Combine(output,"portable-config"));
        }
    }
}