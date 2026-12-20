using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace MuninnE2E;

internal static class Check
{
    internal static void That(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
    internal static void Log(string kind,object data)=>Console.WriteLine(JsonSerializer.Serialize(new{utc=DateTimeOffset.UtcNow,kind,data}));
    internal static T Until<T>(Func<T?> f,string description,int seconds=20) where T:class
    {
        var sw=Stopwatch.StartNew();Exception? last=null;
        while(sw.Elapsed<TimeSpan.FromSeconds(seconds))
        {
            try{if(f() is {} value)return value;}
            catch(FlaUI.Core.Exceptions.ElementNotAvailableException e){last=e;}
            catch(COMException e) when ((uint)e.HResult==0x80040201){last=e;} // recycled/stale UIA element; reacquire inside existing deadline
            Thread.Sleep(100);
        }
        throw new TimeoutException(description,last);
    }
    internal static void Wait(Func<bool> f,string reason,int seconds=20)=>Until(()=>f()?new object():null,reason,seconds);
}
internal sealed class NativePage:IDisposable
{
    private readonly Process process;
    private readonly UIA3Automation automation=new();
    private readonly nint hwnd;
    private readonly bool foregroundRequired;
    [DllImport("user32.dll")]private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    internal NativePage(Process p,nint handle,bool requireForeground)
    {
        process=p;hwnd=handle;foregroundRequired=requireForeground;
        automation.ConnectionTimeout=TimeSpan.FromSeconds(3);automation.TransactionTimeout=TimeSpan.FromSeconds(8);
        Check.That(Root.Properties.ProcessId.Value==p.Id,"UIA window PID mismatch");
    }
    internal AutomationElement Root
    {
        get{
            Check.That(!process.HasExited,"Target exited");
            GetWindowThreadProcessId(hwnd,out var pid);
            Check.That(pid==process.Id,"Window identity changed");
            var root=automation.FromHandle(hwnd);Check.That(root.Properties.ProcessId.Value==process.Id,"UIA root PID mismatch");return root;
        }
    }
    internal void AdmitAction()
    {
        _=Root;
        if(foregroundRequired)Check.That(GetForegroundWindow()==hwnd,"Owner window is not foreground; no navigation");
    }
    internal AutomationElement? Find(string id)
    {
        var matches=Root.FindAllDescendants(c=>c.ByAutomationId(id))
            .Where(e=>e.Properties.ProcessId.ValueOrDefault==process.Id&&!e.Properties.IsOffscreen.ValueOrDefault).ToArray();
        if(matches.Length>1)throw new InvalidOperationException("Ambiguous visible AutomationId: "+id);
        return matches.SingleOrDefault();
    }
    internal AutomationElement Get(string id,bool enabled=true,int timeout=20)
    {
        try{return Check.Until(()=>{var e=Find(id);return e!=null&&(!enabled||e.Properties.IsEnabled.ValueOrDefault)?e:null;},id,timeout);}
        catch(TimeoutException){
            try{
                var root=Root;var candidates=root.FindAllDescendants(c=>c.ByAutomationId(id));
                Check.Log("locator_timeout",new{id,root=root.Properties.Name.ValueOrDefault,rootOffscreen=root.Properties.IsOffscreen.ValueOrDefault,rootBounds=root.BoundingRectangle.ToString(),foreground=GetForegroundWindow()==hwnd,
                    candidates=candidates.Select(e=>new{name=e.Properties.Name.ValueOrDefault,offscreen=e.Properties.IsOffscreen.ValueOrDefault,enabled=e.Properties.IsEnabled.ValueOrDefault,bounds=e.BoundingRectangle.ToString()}).ToArray()});
            }catch(Exception diagnostic){Check.Log("locator_diagnostic_failure",new{id,error=diagnostic.Message});}
            throw;
        }
    }
    internal void Click(string id)
    {
        AdmitAction();var e=Get(id);
        Check.That(e.Patterns.Invoke.IsSupported,id+" does not expose InvokePattern");
        e.Patterns.Invoke.Pattern.Invoke();Check.Log("invoke",new{id,pid=process.Id});
    }
    internal void Set(string id,string value)
    {
        Check.That(!RuntimeAdmission.Parallel,"ValuePattern requires exclusive lease"); AdmitAction();var e=Get(id);
        Check.That(e.Patterns.Value.IsSupported,id+" does not expose ValuePattern");
        Check.That(!e.Patterns.Value.Pattern.IsReadOnly.Value,id+" read-only");
        e.Patterns.Value.Pattern.SetValue(value);Check.Log("set",new{id,value,pid=process.Id});
    }
    internal string Value(string id)=>Get(id,false).Patterns.Value.Pattern.Value.Value;
    internal string Name(string id)=>Get(id,false).Properties.Name.ValueOrDefault??"";
    [DllImport("user32.dll",SetLastError=true)]private static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int height,uint flags);
    internal void ResizeOwned(int width,int height)
    {
        Check.That(!foregroundRequired&&!RuntimeAdmission.Parallel,"Resize requires exclusive owned preview");AdmitAction();
        Check.That(SetWindowPos(hwnd,0,0,0,width,height,0x2|0x4|0x10),"Owned resize failed");
        Check.Wait(()=>Math.Abs(Root.BoundingRectangle.Width-width)<=2&&Math.Abs(Root.BoundingRectangle.Height-height)<=2,"Owned viewport resize",10);
        Check.Log("resize",new{width,height});
    }
    internal void Toggle(string id)
    {
        AdmitAction();var e=Get(id);
        Check.That(e.Patterns.Toggle.IsSupported,id+" does not expose TogglePattern");
        e.Patterns.Toggle.Pattern.Toggle();Check.Log("toggle",new{id,pid=process.Id});
    }
    internal void SelectEvenIfScrolled(string id)
    {
        AdmitAction();var matches=Root.FindAllDescendants(c=>c.ByAutomationId(id));
        Check.That(matches.Length==1,"Missing or ambiguous selector "+id);
        var e=matches.Single();Check.That(e.Properties.ProcessId.Value==process.Id,"Selector PID mismatch");Check.That(e.Properties.IsEnabled.ValueOrDefault,"Disabled selector "+id);
        Check.That(e.Patterns.SelectionItem.IsSupported,id+" has no SelectionItemPattern");
        if(e.Properties.IsOffscreen.ValueOrDefault&&e.Patterns.ScrollItem.IsSupported)e.Patterns.ScrollItem.Pattern.ScrollIntoView();
        e.Patterns.SelectionItem.Pattern.Select();Check.Log("select",new{id,pid=process.Id});
    }
    internal void Select(string id)
    {
        AdmitAction();var e=Get(id);
        Check.That(e.Patterns.SelectionItem.IsSupported,id+" has no SelectionItemPattern");
        e.Patterns.SelectionItem.Pattern.Select();Check.Log("select",new{id,pid=process.Id});
    }
    internal bool HasText(string parent,string text)
    {
        var p=Get(parent,false);
        return p.FindAllDescendants(c=>c.ByName(text)).Any(e=>e.Properties.ProcessId.ValueOrDefault==process.Id&&!e.Properties.IsOffscreen.ValueOrDefault);
    }
    internal bool HasVisibleText(string text)=>Root.FindAllDescendants(c=>c.ByName(text)).Any(e=>e.Properties.ProcessId.ValueOrDefault==process.Id&&!e.Properties.IsOffscreen.ValueOrDefault);
    internal object CaptureGeometry()
    {
        for(int attempt=0;;attempt++)
        {
            try{return CaptureGeometryOnce();}
            catch(System.Runtime.InteropServices.COMException ex) when(attempt<4&&(unchecked((uint)ex.HResult)==0x80040201u||unchecked((uint)ex.HResult)==0x80040200u))
            {Check.Log("geometry_retry",new{attempt=attempt+1,hresult=ex.HResult});Thread.Sleep(250);}
        }
    }
    private object CaptureGeometryOnce()
    {
        var root=Root;var bounds=root.BoundingRectangle;
        var items=root.FindAllDescendants().Where(e=>e.Properties.ProcessId.ValueOrDefault==process.Id&&!e.Properties.IsOffscreen.ValueOrDefault)
            .Select(e=>{
                var b=e.BoundingRectangle;
                return new{id=e.Properties.AutomationId.ValueOrDefault??"",name=e.Properties.Name.ValueOrDefault??"",
                    control=e.Properties.ControlType.ValueOrDefault.ToString(),x=b.X-bounds.X,y=b.Y-bounds.Y,width=b.Width,height=b.Height,enabled=e.Properties.IsEnabled.ValueOrDefault,invoke=e.Patterns.Invoke.IsSupported,select=e.Patterns.SelectionItem.IsSupported,toggle=e.Patterns.Toggle.IsSupported,range=e.Patterns.RangeValue.IsSupported,value=e.Patterns.Value.IsSupported,expand=e.Patterns.ExpandCollapse.IsSupported,help=e.Properties.HelpText.ValueOrDefault??"",readOnly=e.Patterns.Value.IsSupported&&e.Patterns.Value.Pattern.IsReadOnly.Value};
            }).Where(e=>e.width>0&&e.height>0).ToArray();
        return new{source="UIA3 screen bounds relative to root, physical pixels; layout-only elements may be absent",width=bounds.Width,height=bounds.Height,items};
    }
    internal void Capture(string path)
    {
        _=Root;
        File.WriteAllText(Path.ChangeExtension(path,".geometry.json"),JsonSerializer.Serialize(CaptureGeometry(),new JsonSerializerOptions{WriteIndented=true}));
        Check.Log("screenshot_skipped",new{path,reason="No leased capture desktop; geometry only"});


    }
    internal double Position(string id)=>Get(id,false).Patterns.RangeValue.Pattern.Value.Value;
    internal double Maximum(string id)=>Get(id,false).Patterns.RangeValue.Pattern.Maximum.Value;
    internal void SetRange(string id,double value)
    {
        AdmitAction();Get(id).Patterns.RangeValue.Pattern.SetValue(value);Check.Log("range",new{id,value,pid=process.Id});
    }
    internal AutomationElement[] Buttons()=>Root.FindAllDescendants(c=>c.ByControlType(ControlType.Button))
        .Where(e=>e.Properties.ProcessId.ValueOrDefault==process.Id&&!e.Properties.IsOffscreen.ValueOrDefault).ToArray();
    internal AutomationElement[] ClipCards()=>Buttons().Where(e=>Regex.IsMatch(e.Properties.AutomationId.ValueOrDefault??"","^Clipm_[a-f0-9]+$")).ToArray();
    internal void OpenClip(string title)
    {
        var card=Check.Until(()=>ClipCards().SingleOrDefault(e=>e.Properties.Name.ValueOrDefault==title),"Visible clip "+title);
        Click(card.Properties.AutomationId.Value);Check.Wait(()=>Find("PlaybackSeek") is {}&&Maximum("PlaybackSeek")>0,"Player duration",40);
    }
    internal void Nav(string id)=>Click(id);
    internal void OpenShortcutGuide()
    {
        Nav("NavSettings");Get("SettingsSearch");
        if(Find("SettingsCategory:hotkeys")==null&&Find("SettingsCategories")!=null)Click("SettingsCategories");
        SelectEvenIfScrolled("SettingsCategory:hotkeys");
        // The recording hotkeys can fill the viewport. Filter the page to expose its inline reference.
        Set("SettingsSearch","Shortcut guide");Get("KeysSearch");
        Check.That(Find("InWindowDialog")==null,"Keyboard shortcuts must remain inline");
    }
    internal void Sample(string stage)
    {
        process.Refresh();Check.Log("sample",new{stage,pid=process.Id,privateMiB=process.PrivateMemorySize64/1048576d,workingSetMiB=process.WorkingSet64/1048576d,handles=process.HandleCount,threads=process.Threads.Count,cpuMs=process.TotalProcessorTime.TotalMilliseconds});
    }
    internal void Modal(string nav,string title)
    {
        Check.That(!RuntimeAdmission.Parallel,"Modal requires exclusive lease");
        // A modal Invoke may synchronously wait for ShowDialog to return.
        // Its dedicated UIA client is disposed only after the modal closes.
        AdmitAction();
        var task=Task.Run(()=>{
            using var local=new UIA3Automation();
            var r=local.FromHandle(hwnd);
            var b=r.FindFirstDescendant(c=>c.ByAutomationId(nav))??throw new InvalidOperationException(nav);Check.That(b.Properties.ProcessId.Value==process.Id,"Modal source PID mismatch");
            b.Patterns.Invoke.Pattern.Invoke();
        });
        var dialog=Check.Until(()=>automation.GetDesktop().FindAllChildren(c=>c.ByControlType(ControlType.Window))
            .SingleOrDefault(e=>e.Properties.ProcessId.ValueOrDefault==process.Id&&e.Properties.Name.ValueOrDefault==title),"Dialog "+title,15);
        Check.That(dialog.Patterns.Window.IsSupported,"Dialog has no WindowPattern");
        Check.Log("modal",new{nav,title,currentUi="dialog",desiredUi="in-window workspace"});
        dialog.Patterns.Window.Pattern.Close();
        Check.That(task.Wait(TimeSpan.FromSeconds(10)),"Modal invoke did not return");
        Check.Wait(()=>Find("NavClips")?.Properties.IsEnabled.ValueOrDefault==true,"Modal dismissed");
    }
    internal void OwnedModal(string nav,string title,Action<AutomationElement> act)
    {
        Check.That(!foregroundRequired&&!RuntimeAdmission.Parallel,"Modal requires exclusive owned preview");AdmitAction();
        var task=Task.Run(()=>{
            using var local=new UIA3Automation();
            var r=local.FromHandle(hwnd);
            Check.That(r.Properties.ProcessId.Value==process.Id,"Modal source PID");
            var b=r.FindAllDescendants(c=>c.ByAutomationId(nav)).Single(e=>e.Properties.ProcessId.ValueOrDefault==process.Id&&!e.Properties.IsOffscreen.ValueOrDefault);
            b.Patterns.Invoke.Pattern.Invoke();
        });
        AutomationElement? Locate()
        {
            if(task.IsFaulted)task.GetAwaiter().GetResult();
            var windows=automation.GetDesktop().FindAllChildren().Where(e=>e.Properties.ProcessId.ValueOrDefault==process.Id).ToArray();
            var matches=windows.Concat(windows.SelectMany(e=>e.FindAllDescendants(c=>c.ByControlType(ControlType.Window))))
                .Where(e=>e.Properties.ProcessId.ValueOrDefault==process.Id&&e.Properties.Name.ValueOrDefault==title).ToArray();
            return matches.FirstOrDefault();
        }
        AutomationElement d;
        try{d=Check.Until(Locate,"Owned dialog "+title,20);}
        catch{Check.Log("dialog_diagnostic",new{title,task=task.Status.ToString(),windows=automation.GetDesktop().FindAllChildren().Where(e=>e.Properties.ProcessId.ValueOrDefault==process.Id).Select(e=>new{name=e.Properties.Name.ValueOrDefault,type=e.Properties.ControlType.ValueOrDefault.ToString()}).ToArray()});throw;}
        Check.That(d.Properties.ProcessId.Value==process.Id,"Dialog PID");act(d);
        Check.That(task.Wait(TimeSpan.FromSeconds(20)),"Modal invoke incomplete");
        Check.Log("modal_action",new{nav,title});
    }
    public void Dispose()=>automation.Dispose();
}
internal sealed record Prepared(string Profile,string Media,string SettingsHash,Dictionary<string,string> SeedHashes);

internal static class Core10
{
    internal static int Version{get;private set;}=38;
    internal static void SelectVersion(int version){Check.That(version == 38,"Unpinned package version");Version=version;}
    private static readonly Lazy<CandidatePin> Candidate=new(CandidatePin.Load);
    internal static string Workspace=>CandidatePin.FindWorkspace();
    internal static string Package=>Candidate.Value.Package;
    internal static string SourceSha=>Candidate.Value.Head;
    internal static string Launcher=>Path.Combine(Package,"Prepare-Contained.ps1");
    private static string LauncherSha=>Candidate.Value.LauncherSha;
    private static string ManifestSha=>Candidate.Value.ManifestSha;
    internal static string Sdk=>Path.Combine(Workspace,"4. Shared","SDK");
    internal static string ProfileRoot=>Path.Combine(Workspace,"5. Data","Fixtures");
    internal static string Exe=>Path.Combine(Package,"bin","Muninn.exe");
    internal static string Sha(string p){using var f=File.OpenRead(p);return Convert.ToHexString(SHA256.HashData(f));}
    internal static void VerifyPackage()
    {
        Check.That(Sha(Launcher)==LauncherSha,"Launcher hash mismatch");
        Check.That(Sha(Path.Combine(Package,"manifest.json"))==ManifestSha,"Manifest hash mismatch");
        using var d=JsonDocument.Parse(File.ReadAllText(Path.Combine(Package,"manifest.json")));
        // Historical exact pins keep the frozen 74-file payload. An explicit overlay-qualification
        // package records its own strictly built payload; every row is still hash-verified and
        // the actual tree must contain exactly those files.
        string kind=d.RootElement.TryGetProperty("sourceKind",out var k)?k.GetString()??"":"";
        Check.That(kind is "" or "overlay-qualification","Unsupported package source kind");
        int binaries=kind=="overlay-qualification"?d.RootElement.GetProperty("files").GetArrayLength():74;
        Check.That(binaries>0,"Empty package payload");
        foreach(var (dir,prop,count) in new[]{("bin","files",binaries),("fixtures","fixtures",8)})
        {
            string root=Path.Combine(Package,dir);
            var rows=d.RootElement.GetProperty(prop).EnumerateArray().ToArray();
            Check.That(rows.Length==count,"Manifest count mismatch "+dir);
            VerifyTree(root);
            var actual=new DirectoryInfo(root).EnumerateFileSystemInfos("*",SearchOption.AllDirectories).ToArray();
            Check.That((File.GetAttributes(root)&FileAttributes.ReparsePoint)==0&&actual.All(x=>(x.Attributes&FileAttributes.ReparsePoint)==0),"Reparse point in package");
            Check.That(actual.Count(x=>x is FileInfo)==count,"Package file count mismatch");
            var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var row in rows)
            {
                var path=Path.GetFullPath(Path.Combine(root,row.GetProperty("path").GetString()!));
                Check.That(path.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&paths.Add(path),"Manifest path escapes package or duplicates a file");
                Check.That(new FileInfo(path).Length==row.GetProperty("bytes").GetInt64()&&Sha(path)==row.GetProperty("sha256").GetString(),"Package hash mismatch "+path);
            }
        }
        Check.Log("package",new{scenarioSchema=Version,sourceSha=SourceSha,manifestSha=ManifestSha,launcherSha=LauncherSha,sourceKind=kind==""?"historical-exact-pin":kind,binaries,fixtures=8});
    }
    private static void VerifyTree(string root){for(var d=new DirectoryInfo(root);d!=null;d=d.Parent)Check.That((d.Attributes&FileAttributes.ReparsePoint)==0,"Reparse ancestor");var dirs=new Stack<string>();dirs.Push(root);int count=0;while(dirs.TryPop(out var dir))foreach(var p in Directory.EnumerateFileSystemEntries(dir)){var a=File.GetAttributes(p);Check.That(++count<=10000&&(a&FileAttributes.ReparsePoint)==0,"Unsafe fixture tree");if((a&FileAttributes.Directory)!=0)dirs.Push(p);}}
    internal static void VerifyProfile(string profile)
    {
        profile=Path.GetFullPath(profile);
        Check.That(Path.GetDirectoryName(profile)==ProfileRoot&&Regex.IsMatch(Path.GetFileName(profile),"^native-core-preview-[a-f0-9]{32}$"),"Unexpected disposable profile path");
        VerifyTree(profile); VerifyTree(Path.Combine(ProfileRoot,"Media",Path.GetFileName(profile)));
        Check.That(File.ReadAllText(Path.Combine(profile,"native-preview.marker"))=="muninn-native-disposable-v1","Invalid disposable marker");
        using var d=JsonDocument.Parse(File.ReadAllText(Path.Combine(profile,"settings","settings.json")));
        var s=d.RootElement;
        Check.That(!s.GetProperty("RecordingEnabled").GetBoolean()&&!s.GetProperty("CheckForUpdates").GetBoolean()&&s.GetProperty("ClipsFolder").GetString()==Path.Combine(ProfileRoot,"Media",Path.GetFileName(profile))&&(!s.TryGetProperty("AdditionalClipSources",out var extra)||extra.ValueKind==JsonValueKind.Array&&extra.GetArrayLength()==0),"Unsafe settings");
    }
    internal static Process Start(string file,IEnumerable<string> args,string cwd,Action<ProcessStartInfo>? modify=null)
    {
        var info=new ProcessStartInfo(file){WorkingDirectory=cwd,UseShellExecute=false};
        foreach(var a in args)info.ArgumentList.Add(a);modify?.Invoke(info);
        return Process.Start(info)??throw new InvalidOperationException("Start failed");
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint serverPid);
    internal static void VerifyOwnedPipe(Process child,Prepared fixture)
    {
        VerifyProfile(fixture.Profile);
        Check.That(!child.HasExited&&string.Equals(child.MainModule?.FileName,Exe,StringComparison.OrdinalIgnoreCase),"Pipe target is not owned package");
        using var pipe=new System.IO.Pipes.NamedPipeClientStream(".",RuntimeAdmission.Pipe(fixture.Profile),System.IO.Pipes.PipeDirection.Out);
        pipe.Connect(3000);
        Check.That(GetNamedPipeServerProcessId(pipe.SafePipeHandle,out var server)&&server==child.Id,"Startup pipe PID mismatch");
        // --tray alone is a documented no-op in the reviewed HandleArgs implementation.
        // Empty text would activate the window. Send only after server PID verification.
        pipe.Write(System.Text.Encoding.UTF8.GetBytes("--tray"));
        Check.Log("owned_pipe",new{pid=child.Id,pipe=RuntimeAdmission.Pipe(fixture.Profile),serverPid=server});
    }
    internal static bool QuitOwnedPreview(Process child,Prepared fixture)
    {
        if(child.HasExited)return child.ExitCode==0;
        VerifyProfile(fixture.Profile);
        Check.That(string.Equals(child.MainModule?.FileName,Exe,StringComparison.OrdinalIgnoreCase),"Quit target is not the owned package");
        string pipeName=RuntimeAdmission.Pipe(fixture.Profile);
        using(var pipe=new System.IO.Pipes.NamedPipeClientStream(".",pipeName,System.IO.Pipes.PipeDirection.Out)){
            pipe.Connect(3000);
            Check.That(GetNamedPipeServerProcessId(pipe.SafePipeHandle,out var server)&&server==child.Id,"Quit pipe does not belong to owned process");
            pipe.Write(System.Text.Encoding.UTF8.GetBytes("--quit"));
        }
        bool graceful=child.WaitForExit(15000)&&child.ExitCode==0;
        Check.Log("owned_quit",new{pid=child.Id,graceful,via="verified profile-scoped pipe"});
        return graceful;
    }
    internal static void StopOwned(Process child)
    {
        if(child.HasExited)return;
        if(child.CloseMainWindow()&&child.WaitForExit(3000))return;
        if(!child.HasExited){child.Kill(entireProcessTree:true);Check.That(child.WaitForExit(10000),"Owned process cleanup timeout");}
    }
    internal static Prepared Prepare(string outdir,RuntimeAdmission admission)
    {
        admission.CheckAdmission();
        foreach(var root in new[]{ProfileRoot,Path.Combine(ProfileRoot,"Media")})for(var d=new DirectoryInfo(root);d!=null;d=d.Parent)Check.That((d.Attributes&FileAttributes.ReparsePoint)==0,"Unsafe fixture ancestor");
        using var prep=Start("powershell.exe",["-NoProfile","-NonInteractive","-File",Launcher,"-PrepareOnly","-Qualification"],Package,s=>{s.RedirectStandardOutput=true;s.RedirectStandardError=true;s.CreateNoWindow=true;});
        var stdout=prep.StandardOutput.ReadToEndAsync();var stderr=prep.StandardError.ReadToEndAsync();
        if(!prep.WaitForExit(60000)){StopOwned(prep);throw new TimeoutException("PrepareOnly");}
        Check.That(prep.ExitCode==0,"PrepareOnly failed "+stderr.Result);
        File.WriteAllText(Path.Combine(outdir,"prepare.log"),stdout.Result);
        var profile=stdout.Result.Split('\n').Select(s=>s.Trim()).Single(s=>s.StartsWith("Disposable profile: "))["Disposable profile: ".Length..];
        VerifyProfile(profile);
        string media=Path.Combine(ProfileRoot,"Media",Path.GetFileName(profile));
        string settings=Path.Combine(profile,"settings","settings.json");
        var node=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(settings))!.AsObject();
        // Consistent isolated manual catalogue; copied executable is never run.
        string dir=Path.Combine(profile,"e2e-games");Directory.CreateDirectory(dir);
        string a=Path.Combine(dir,"FixtureArena.exe"),b=Path.Combine(dir,"FixtureOrbit.exe");
        File.Copy(Exe,a);File.Copy(Exe,b);
        node["Games"]=System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(new{AutoScan=false,DiscoverSteam=false,DiscoverEpic=false,DiscoverGog=false,Request=new{ManualEntries=new[]{
            new{Id="35a8be44-d1e0-48aa-8f5f-291124008a11",DisplayName="Fixture Arena",Executables=new[]{a}},
            new{Id="35a8be44-d1e0-48aa-8f5f-291124008a12",DisplayName="Fixture Orbit",Executables=new[]{b}}}}}));
        File.WriteAllText(settings,node.ToJsonString(new(){WriteIndented=true}));VerifyProfile(profile);
        using var manifest=JsonDocument.Parse(File.ReadAllText(Path.Combine(Package,"manifest.json")));
        var seeds=manifest.RootElement.GetProperty("fixtures").EnumerateArray().ToDictionary(f=>f.GetProperty("path").GetString()!,f=>f.GetProperty("sha256").GetString()!);
        foreach(var (rel,sha) in seeds)Check.That(Sha(Path.Combine(media,rel))==sha,"Seed hash mismatch");
        var ready=new Prepared(profile,media,Sha(settings),seeds);
        File.WriteAllText(Path.Combine(outdir,"fixture.json"),JsonSerializer.Serialize(ready));
        return ready;
    }
    internal static void VerifyPreservation(Prepared fixture)
    {
        foreach(var (rel,sha) in fixture.SeedHashes)Check.That(Sha(Path.Combine(fixture.Media,rel))==sha,"Seed changed "+rel);
        Check.That(Sha(Path.Combine(fixture.Profile,"settings","settings.json"))==fixture.SettingsHash,"Settings bytes changed");
        Check.Log("preserved",new{seeds=fixture.SeedHashes.Count,settings=true});
    }
    internal static nint Window(Process p)=>Check.Until(()=>{p.Refresh();return !p.HasExited&&p.MainWindowHandle!=0?new Handle(p.MainWindowHandle):null;},"Main window",40).Value;
    private sealed record Handle(nint Value);
}
internal static class Suite
{
    internal static void Gallery(NativePage page,bool mutateSearch)
    {
        page.Get("ImportClip");Check.Wait(()=>page.ClipCards().Length>0,"Gallery cards",40);
        var before=page.ClipCards().Length;page.Sample("gallery");
        if(mutateSearch){
            string original=page.Value("GallerySearch");
            try{page.Set("GallerySearch","__native_e2e_no_match__");Check.Wait(()=>page.ClipCards().Length==0,"No-match search");
                page.Set("GallerySearch","fixture-a");Check.Wait(()=>page.ClipCards().Any(e=>e.Properties.Name.ValueOrDefault=="fixture-a"),"Filtered fixture");}
            finally{page.Set("GallerySearch",original);}
            Check.Wait(()=>page.ClipCards().Length>=before,"Gallery search restored");
        }
        Check.Log("pass",new{test="Gallery",cards=before,mutateSearch});
    }
    internal static void GalleryWatcher(NativePage page,Prepared fixture)
    {
        Core10.VerifyProfile(fixture.Profile);
        string original=page.Value("GallerySearch");
        string prefix="native-e2e-watch-"+Guid.NewGuid().ToString("N");
        string first=Path.Combine(fixture.Media,prefix+"-a.mp4"), second=Path.Combine(fixture.Media,prefix+"-b.mp4");
        string source=Path.Combine(fixture.Media,"fixture-a.mp4");
        Check.That(!File.Exists(first)&&!File.Exists(second),"Watcher probe collision");
        bool ownsFirst=false,ownsSecond=false;
        var sw=Stopwatch.StartNew();
        try{
            page.Set("GallerySearch",prefix);Check.Wait(()=>page.ClipCards().Length==0,"Watcher probe initially absent");
            File.Copy(source,first,false);ownsFirst=true;long created=sw.ElapsedMilliseconds;
            Check.Wait(()=>page.ClipCards().Any(e=>e.Properties.Name.ValueOrDefault==Path.GetFileNameWithoutExtension(first)),"Watcher create visible without Refresh",40);
            long createMs=sw.ElapsedMilliseconds-created;
            Check.Wait(()=>{try{File.Move(first,second,false);return true;}catch(IOException e) when ((e.HResult&0xffff)==32){return false;}},"Watcher probe rename after read lease releases",10);ownsFirst=false;ownsSecond=true;long renamed=sw.ElapsedMilliseconds;
            Check.Wait(()=>{var cards=page.ClipCards();return cards.Length==1&&cards[0].Properties.Name.ValueOrDefault==Path.GetFileNameWithoutExtension(second);},"Watcher rename visible without Refresh",40);
            long renameMs=sw.ElapsedMilliseconds-renamed;
            Check.Wait(()=>{try{File.Delete(second);return true;}catch(IOException e) when ((e.HResult&0xffff)==32){return false;}},"Watcher probe delete after read lease releases",10);ownsSecond=false;long deleted=sw.ElapsedMilliseconds;
            Check.Wait(()=>page.ClipCards().Length==0,"Watcher deletion visible without Refresh",40);
            Check.That(page.Value("GallerySearch")==prefix,"Watcher lost search query");
            Check.Log("pass",new{test="GalleryWatcher",prefix,createMs,renameMs,deleteMs=sw.ElapsedMilliseconds-deleted,searchPreserved=true,manualRefresh=false});
        }finally{
            // On failure preserve the isolated probe rather than masking the primary exception with cleanup.
            if(ownsFirst||ownsSecond)Check.Log("watcher_probe_retained",new{path=ownsFirst?first:second});
            page.Set("GallerySearch",original);
        }
        Check.Wait(()=>page.ClipCards().Any(e=>e.Properties.Name.ValueOrDefault=="fixture-a"),"Gallery restored after watcher probe",40);
    }
    internal static void Trash(NativePage page,Prepared fixture)
    {
        Core10.VerifyProfile(fixture.Profile);
        string name="native-e2e-trash-"+Guid.NewGuid().ToString("N"),path=Path.Combine(fixture.Media,name+".mp4");
        string original=page.Value("GallerySearch");File.Copy(Path.Combine(fixture.Media,"fixture-a.mp4"),path);
        string hash=Core10.Sha(path);
        page.Set("GallerySearch",name);
        var card=Check.Until(()=>page.ClipCards().SingleOrDefault(e=>e.Properties.Name.ValueOrDefault==name),"Trash fixture card",45);
        page.Click("SelectMode");page.Click(card.Properties.AutomationId.Value);page.Get("TrashSelected");
        page.Click("TrashSelected");page.Get("InWindowDialog");
        page.Click("ConfirmLibraryOperation");
        Check.Wait(()=>!File.Exists(path)&&page.ClipCards().Length==0,"Trash removed source from Gallery",40);
        var retained=Directory.EnumerateFiles(fixture.Media,"*.bak",SearchOption.AllDirectories).Where(f=>Core10.Sha(f)==hash).ToArray();
        Check.That(retained.Length==1,"Retained original hash missing or ambiguous");
        page.Click("NavDeleted");
        page.Get("TrashEntries");
        Check.Wait(()=>page.Name("TrashTotals").Contains("1 retained clips"),"Single retained item",30);
        Check.That(page.Find("GallerySearch")==null,"Gallery search leaked into Trash");
        page.Click("TrashSelectAll");
        page.Click("TrashDeletePermanent");
        page.Get("TrashConfirmPermanent");
        page.Click("TrashKeepFiles");
        Check.Wait(()=>page.Find("TrashConfirmPermanent")==null,"Permanent confirmation dismissed");
        Check.That(!File.Exists(path)&&File.Exists(retained[0])&&Core10.Sha(retained[0])==hash,"Cancel changed retained original");
        page.Click("TrashRestoreSelected");
        Check.Wait(()=>File.Exists(path)&&page.Name("TrashTotals").Contains("empty"),"Restored source and empty Trash",45);
        Check.That(Core10.Sha(path)==hash&&!File.Exists(retained[0]),"Restored file identity bytes");
        page.Click("TrashBack");page.Get("GallerySearch");
        page.Set("GallerySearch",name);
        Check.Wait(()=>page.ClipCards().Any(e=>e.Properties.Name.ValueOrDefault==name),"Restored Gallery card",45);
        // Recovery preserves the explicitly entered selection mode. Card
        // controls remain in UIA at opacity zero, so prove ordinary mode by
        // opening the restored clip, not by absence of its selection button.
        page.Click("SelectMode");page.OpenClip(name);
        page.Nav("NavClips");page.Get("GallerySearch");
        page.Set("GallerySearch",original);
        Check.Log("requirement_probe",new{id="C-12",check="trash-workspace-inventory-cancel-restore",details=new{file=name+".mp4",sha256=hash,inlineConfirmation=true,canceled=true,emptyAfterRestore=true}});
        Check.Wait(()=>page.ClipCards().Any(e=>e.Properties.Name.ValueOrDefault=="fixture-a"),"Gallery restored",40);
        Check.Log("pass",new{test="TrashRestore",name,sha256=hash});
    }
    internal static void Editor(NativePage page,bool export,Prepared? fixture,string? outdir)
    {
        page.OpenClip("fixture-a");
        page.Click("ModeWatch");page.Get("PlaybackplayPause");
        Check.That(Math.Abs(page.Maximum("PlaybackSeek")-8)<.1,"Unexpected source duration");
        double old=page.Position("PlaybackSeek");
        if(Core10.Version>=25){
            // The recovered Watch transport intentionally shows clip navigation;
            // frame-step is now on the original Muninn Advanced transport.
            page.Click("ModeAdvanced");page.Get("NativeTimeline",false);
            page.Click("PlaybackstepForward");
            Check.Wait(()=>page.Position("NativeTimeline")>old,"Next frame position");
            page.Click("ModeWatch");
            Check.Wait(()=>page.Position("PlaybackSeek")>old,"Stepped position retained on Watch");
        }else{
            page.Click("PlaybackstepForward");
            Check.Wait(()=>page.Position("PlaybackSeek")>old,"Next frame position");
        }
        double position=page.Position("PlaybackSeek");
        if(outdir!=null)page.Capture(Path.Combine(outdir,"watch.png"));
        page.Click("ModeQuickEdit");page.Get("AddRange");page.Get("NativeTimeline",false);
        if(outdir!=null)page.Capture(Path.Combine(outdir,"quick.png"));
        page.Click("ModeAdvanced");page.Get("UndoEdit",false);page.Get("NativeTimeline",false);
        Check.That(Math.Abs(page.Position(Core10.Version>=16?"NativeTimeline":"PlaybackSeek")-position)<.2,"Position lost on mode change");
        if(Core10.Version>=16&&export){
            page.SetRange("NativeTimeline",1.25);
            Check.Wait(()=>Math.Abs(page.Position("NativeTimeline")-1.25)<.12,"Seek to nonzero anchor");
            page.SetRange("NativeTimeline",0);
            var trace=new System.Collections.Generic.List<object>();var clock=Stopwatch.StartNew();
            for(int k=0;k<8;k++){trace.Add(new{ms=clock.Elapsed.TotalMilliseconds,phase="zero-paused",pos=page.Position("NativeTimeline")});Thread.Sleep(40);}
            page.Click("PlaybackplayPause");clock.Restart();
            for(int k=0;k<15;k++){trace.Add(new{ms=clock.Elapsed.TotalMilliseconds,phase="playing",pos=page.Position("NativeTimeline")});Thread.Sleep(35);}
            page.Click("PlaybackplayPause");page.SetRange("NativeTimeline",position);
            Check.Wait(()=>Math.Abs(page.Position("NativeTimeline")-position)<.12,"Restore original position");
            File.WriteAllText(Path.Combine(outdir!,"zero-time-trace.json"),JsonSerializer.Serialize(trace,new JsonSerializerOptions{WriteIndented=true}));
        }
        page.Sample("advanced");
        if(outdir!=null)page.Capture(Path.Combine(outdir,"advanced.png"));
        if(export){
            var f=fixture??throw new InvalidOperationException("Export requires owned fixture");
            var before=Directory.EnumerateFiles(f.Media,"*.mp4",SearchOption.AllDirectories).ToHashSet(StringComparer.OrdinalIgnoreCase);
            page.Set("RangeStart",Core10.Version>=25?"0:02.000":"2");page.Set("RangeEnd",Core10.Version>=25?"0:06.000":"6");
            if(Core10.Version<25)page.Click("SetRange");
            else{
                // Actual direct editable In/Out fields now commit through ValuePattern.
                Check.Wait(()=>page.Value("RangeStart")=="0:02.000"&&page.Value("RangeEnd")=="0:06.000","Committed direct In/Out fields",5);
            }
            page.Click("ExportClip");
            var output=Check.Until(()=>Directory.EnumerateFiles(f.Media,"*.mp4",SearchOption.AllDirectories)
                .Where(p=>!before.Contains(p)&&Path.GetFileNameWithoutExtension(p).EndsWith(" (edited)",StringComparison.OrdinalIgnoreCase)).Select(p=>new FileInfo(p))
                .Where(i=>i.Length>0).Select(i=>i.FullName).SingleOrDefault(),"Actual output file",120);
            // Wait for a readable, complete 4-second media file, not merely a queued job.
            var probe=Check.Until(()=>Probe(output),"ffprobe verified output",45);
            using var result=JsonDocument.Parse(probe);
            double duration=double.Parse(result.RootElement.GetProperty("format").GetProperty("duration").GetString()!,System.Globalization.CultureInfo.InvariantCulture);
            Check.That(Math.Abs(duration-4)<.15,"Unexpected exported duration "+duration);
            var streams=result.RootElement.GetProperty("streams").EnumerateArray().ToArray();
            Check.That(streams.Any(s=>s.GetProperty("codec_type").GetString()=="video")&&streams.Any(s=>s.GetProperty("codec_type").GetString()=="audio"),"Export streams missing");
            File.WriteAllText(Path.Combine(outdir!,"export-ffprobe.json"),probe);
            File.WriteAllText(Path.Combine(outdir!,"export-path.txt"),output);
            Check.Log("export",new{path=output,duration,sha256=Core10.Sha(output)});
        }
        page.Click("ModeWatch");page.Nav("NavClips");page.Get("ImportClip");Check.Wait(()=>page.ClipCards().Length>0,"Gallery restored");
        Check.Log("pass",new{test="Editor",export,position});
    }
    internal static string? Probe(string path)
    {
        using var p=Core10.Start(Path.Combine(Core10.Package,"bin","ffmpeg","ffprobe.exe"),["-v","error","-show_streams","-show_format","-of","json",path],Core10.Package,s=>{s.RedirectStandardOutput=true;s.RedirectStandardError=true;s.CreateNoWindow=true;});
        var stdout=p.StandardOutput.ReadToEndAsync();var stderr=p.StandardError.ReadToEndAsync();
        if(!p.WaitForExit(10000)){Core10.StopOwned(p);return null;}
        return p.ExitCode==0?stdout.Result:null;
    }
    internal static void Games(NativePage page,bool search,string? outdir=null)
    {
        page.Nav("NavGames");page.Get("GameSearch");page.Get("GameFilterall");page.Get("ScanGames",false);
        page.Get("GameList",false);
        if(search){
            string previous=page.Value("GameSearch");
            try{page.Set("GameSearch","Fixture Arena");Check.Wait(()=>page.HasText("GameList","Fixture Arena")&&!page.HasText("GameList","Fixture Orbit"),"Actual filtered catalogue");}
            finally{page.Set("GameSearch",previous);}
        }
        page.Sample("games");if(outdir!=null)page.Capture(Path.Combine(outdir,"games.png"));
        if(Core10.Version>=19&&search&&outdir!=null)
        {
            page.AdmitAction();
            var row=Check.Until(()=>page.Get("GameList",false).FindAllDescendants(c=>c.ByControlType(ControlType.ListItem))
                .FirstOrDefault(e=>!e.Properties.IsOffscreen.ValueOrDefault&&e.Patterns.SelectionItem.IsSupported
                    && e.FindFirstDescendant(c=>c.ByName("Fixture Arena"))!=null),"Fixture Arena game row");
            row.Patterns.SelectionItem.Pattern.Select();
            page.Get("CloseGameDetails");page.Capture(Path.Combine(outdir,"games-selected.png"));
            page.Click("CloseGameDetails");
        }
        page.Nav("NavClips");page.Get("ImportClip");
        Check.Log("pass",new{test="Games",search});
    }
    internal static void Settings(NativePage page,string? outdir=null)
    {
        page.Nav("NavSettings");page.Get("SettingsSearch");
        if(page.Find("SettingsCategory:quality")==null&&page.Find("SettingsCategories")!=null)page.Click("SettingsCategories");
        page.Select("SettingsCategory:quality");page.Get("Framerate:60",false);
        page.Sample("settings");if(outdir!=null)page.Capture(Path.Combine(outdir,"settings.png"));
        if(Core10.Version>=20&&outdir!=null)
        {
            var dir=Path.Combine(outdir,"settings-matrix");Directory.CreateDirectory(dir);
            void Category(string key,string title){
                if(page.Find("SettingsCategories")!=null&&page.Find("SettingsCategory:"+key)==null)page.Click("SettingsCategories");
                page.SelectEvenIfScrolled("SettingsCategory:"+key);
                Check.Wait(()=>page.HasVisibleText(title),"Settings heading "+title,10);
            }
            var categories=new[]{("recording","Recording"),("quality","Video quality"),("capture","Capture & displays"),("audio","Audio"),("camera","Camera"),("hotkeys","Hotkeys"),("notifications","Notifications"),("storage","Storage & library"),("sharing","Sharing"),("general","General"),("appearance","Appearance"),("diagnostics","Diagnostics")};
            foreach(var (key,title) in categories){Category(key,title);page.Capture(Path.Combine(dir,"1440-dark-"+key+".png"));}
            foreach(var (width,height) in new[]{(1272,792),(1100,760),(900,700)}){
                page.ResizeOwned(width,height);Category("recording","Recording");page.Capture(Path.Combine(dir,width+"-dark-recording.png"));
            }
            page.ResizeOwned(1440,900);
            foreach(var theme in new[]{"Light","Onyx","Dark"}){
                Category("appearance","Appearance");page.SelectEvenIfScrolled("Theme:"+theme);
                Category("recording","Recording");page.Capture(Path.Combine(dir,"1440-"+theme+"-recording.png"));
            }
        }
        page.Nav("NavClips");page.Get("ImportClip");
        Check.Log("pass",new{test="Settings",mutation=false});
    }
    internal static void JobsKeys(NativePage page,string? outdir=null)
    {
        if(Core10.Version>=11)
        {
            page.Nav("NavJobs");page.Get("JobsTabs");
            var outputPath=outdir==null?null:Path.Combine(outdir,"export-path.txt");
            if(outputPath!=null&&File.Exists(outputPath))
            {
                string jobName=Path.GetFileName(File.ReadAllText(outputPath).Trim());
                Check.Wait(()=>page.HasVisibleText(jobName),"Jobs contains actual export",25);
                if(Core10.Version>=21)Check.Wait(()=>page.HasVisibleText("Reveal"),"Completed job exposes reveal",10);
            }
            else Check.Wait(()=>page.HasVisibleText("No media jobs."),"Jobs empty state");
            Check.Log("accessibility",new{id="JobsList",exposed=page.Find("JobsList")!=null});
            if(outdir!=null)page.Capture(Path.Combine(outdir,"jobs.png"));
            if(page.Find("InWindowDialog")!=null){page.Click("CloseJobs");Check.Wait(()=>page.Find("InWindowDialog")==null,"Jobs overlay dismissed");}
            page.OpenShortcutGuide();
            page.Set("KeysSearch","fullscreen");
            Check.Wait(()=>page.HasVisibleText("Toggle fullscreen"),"Keys query fullscreen");
            Check.That(!page.HasVisibleText("Focus search"),"Unrelated shortcut still visible");
            Check.Log("accessibility",new{id="KeysResults",exposed=page.Find("KeysResults")!=null});
            page.Set("KeysSearch","__no_shortcut__");
            Check.Wait(()=>page.HasVisibleText("No shortcuts match."),"Keys no-match");
            page.Set("KeysSearch","");
            if(outdir!=null)page.Capture(Path.Combine(outdir,"keys.png"));
            page.Set("SettingsSearch","");
            page.Nav("NavClips");page.Get("ImportClip");
            Check.Log("pass",new{test="JobsKeys",current="Jobs overlay and inline Hotkeys reference",search=true});
            return;
        }
        page.Modal("NavJobs","Media jobs and recovery");
        page.Modal("NavKeys","Keyboard shortcuts");
        Check.Log("pass",new{test="JobsKeys",current="modal dialogs",parity="in-window conversion outstanding"});
    }
}
