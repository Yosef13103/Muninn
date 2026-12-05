using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Interop;
using MuninnE2E;

internal static class Program
{
    private static int Fixture()
    {
        var thread=new Thread(()=>{
            var app=new Application();var panel=new StackPanel();
            var label=new TextBlock{Text="Ready"};AutomationProperties.SetAutomationId(label,"FixtureStatus");
            var input=new TextBox{Text="Initial"};AutomationProperties.SetAutomationId(input,"FixtureInput");
            var button=new Button{Content="Apply"};AutomationProperties.SetAutomationId(button,"FixtureApply");
            button.Click+=(_,_)=>label.Text="Applied: "+input.Text;
            var slider=new Slider{Minimum=0,Maximum=60,Value=12};AutomationProperties.SetAutomationId(slider,"FixtureRange");
            panel.Children.Add(input);panel.Children.Add(button);panel.Children.Add(slider);panel.Children.Add(label);
            // Non-activating fixture. Never inject physical input into owner's desktop.
            var w=new Window{Title="Muninn E2E fixture",Width=320,Height=240,WindowStartupLocation=WindowStartupLocation.Manual,Left=-20000,Top=-20000,ShowActivated=false,ShowInTaskbar=false,Content=panel};
            w.Loaded+=(_,_)=>{Console.WriteLine("READY "+new WindowInteropHelper(w).Handle.ToInt64());Console.Out.Flush();};
            app.Run(w);
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();return 0;
    }
    private static int SelfTest()
    {
        using var child=Core10.Start(Environment.ProcessPath!,["--fixture"],AppContext.BaseDirectory,s=>{s.RedirectStandardOutput=true;s.CreateNoWindow=true;});
        try{
            var ready=child.StandardOutput.ReadLineAsync();
            Check.That(ready.Wait(TimeSpan.FromSeconds(20)),"Fixture readiness timeout");
            var line=ready.Result??"";
            Check.That(line.StartsWith("READY ")&&long.TryParse(line[6..],out _),"Missing fixture HWND");
            using var page=new NativePage(child,(nint)long.Parse(line[6..]),false);
            page.Set("FixtureInput","UIA3 verified");page.Click("FixtureApply");
            Check.Wait(()=>page.Name("FixtureStatus")=="Applied: UIA3 verified","Fixture action");
            Check.That(page.Position("FixtureRange")==12&&page.Maximum("FixtureRange")==60,"Initial RangeValue");
            page.SetRange("FixtureRange",37);Check.That(page.Position("FixtureRange")==37,"RangeValue changed");
            var geometry=System.Text.Json.JsonSerializer.Serialize(page.CaptureGeometry());
            Check.That(geometry.Contains("FixtureRange")&&geometry.Contains("FixtureApply"),"UIA geometry missing fixture controls");
            Check.Log("pass",new{test="FlaUI.UIA3 cross-process fixture",checks=5,geometry=true});
            return 0;
        }finally{Core10.StopOwned(child);}
    }
    private static bool parallelSemantic;
    private static string suiteMode="full";
    private static string? focusedCase;
    private static int OwnedOffscreen(string outdir)
    {
        Check.That(!parallelSemantic&&!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MUNINN_QA_PIN")),"Offscreen qualification requires exclusive explicit candidate");
        outdir=CandidatePin.Contained(outdir,Path.Combine(Core10.Workspace,"7. Evidence"),false);
        Check.That(!outdir.StartsWith(Core10.Package+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!Directory.Exists(outdir)&&!File.Exists(outdir),"New evidence directory required outside package");
        Core10.VerifyPackage();Directory.CreateDirectory(outdir);
        using var admission=RuntimeAdmission.Acquire(false);
        var fixture=Core10.Prepare(outdir,admission);
        admission.CheckAdmission();admission.CheckProfileAvailable(fixture);
        using var child=Core10.Start(Core10.Exe,["--native-preview","--native-preview-test"],Path.GetDirectoryName(Core10.Exe)!,s=>{
            var temp=Path.Combine(fixture.Profile,"temp");Directory.CreateDirectory(temp);
            s.Environment["TEMP"]=temp;s.Environment["TMP"]=temp;
            s.Environment["MUNINN_DATA_DIR"]=fixture.Profile;s.Environment.Remove("QUICKCLIP_PERSONAL_DATA_DIR");
            s.Environment["DOTNET_ROOT"]=Core10.Sdk;s.Environment["QUICKCLIP_DEV_DIAGNOSTICS"]="0";s.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"]="1";
        });
        try{
            var until=Stopwatch.StartNew();
            while(true){
                try{Core10.VerifyOwnedPipe(child,fixture);break;}
                catch(TimeoutException) when(until.Elapsed.TotalSeconds<30&&!child.HasExited){}
            }
            admission.Register(child,fixture,outdir);
            Check.That(child.WaitForExit(330000),"Offscreen qualification did not exit");
            var result=CandidatePin.Contained(Path.Combine(fixture.Profile,"local","native-qualification","result.json"),fixture.Profile,false);
            if(File.Exists(result))
            {
                File.Copy(CandidatePin.Contained(result,fixture.Profile),Path.Combine(outdir,"result.json"));
                Check.Log("offscreen_result_retained",new{resultSha=Core10.Sha(result),exitCode=child.ExitCode});
            }
            Check.That(child.ExitCode==0,"Offscreen process failed; any result retained");
            Check.That(File.Exists(result),"Offscreen result missing");
            Core10.VerifyPreservation(fixture);
            using var doc=System.Text.Json.JsonDocument.Parse(File.ReadAllText(result));
            Check.That(doc.RootElement.GetProperty("passed").GetBoolean(),"Offscreen qualification failed; result retained");
            Check.Log("offscreen_pass",new{profile=fixture.Profile,media=fixture.Media,pid=child.Id,resultSha=Core10.Sha(result),physicalInput=false});
            return 0;
        }finally{
            if(!child.HasExited){
                bool graceful=false;
                try{graceful=Core10.QuitOwnedPreview(child,fixture);}catch(Exception ex){Check.Log("offscreen_quit_error",new{error=ex.Message});}
                if(!graceful)Core10.StopOwned(child);
            }
        }
    }
    private static int Owned(string outdir)
    {
        Check.That(focusedCase!="editor.offscreen-continuity"&&focusedCase!="gallery.c18-services","Use dedicated offscreen/service route; not ordinary preview");
        outdir=CandidatePin.Contained(outdir,Path.Combine(Core10.Workspace,"7. Evidence"),false);Check.That(!outdir.StartsWith(Core10.Package+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"Evidence inside pinned package");Check.That(!Directory.Exists(outdir)&&!File.Exists(outdir),"New evidence directory required");
        if(focusedCase==SemanticAgentPlan.Case)
        {
            Check.That(!parallelSemantic&&suiteMode=="focused"&&!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MUNINN_QA_PIN")),"Semantic plan needs exclusive explicit candidate");
            SemanticAgentPlan.Preflight(outdir);
        }
        Core10.VerifyPackage();Directory.CreateDirectory(outdir);
        Check.That(!parallelSemantic||!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MUNINN_QA_PIN")),"Parallel requires explicit candidate pin");
        Check.That(parallelSemantic||focusedCase is not (ConcurrentProbe.A or ConcurrentProbe.B),"Isolation probes require shared semantic mode");
        Check.That(!parallelSemantic||ConcurrentProbe.Allowed(suiteMode,focusedCase),"Scenario is not qualified for parallel semantics");
        Check.That(!parallelSemantic||Environment.GetEnvironmentVariable("MUNINN_QA_RESOURCE_TRACE")!="1","Performance tracing requires exclusive lease");
        using var admission=RuntimeAdmission.Acquire(parallelSemantic);
        bool benchmark=suiteMode=="focused"&&PerformanceProbe.IsPerformance(focusedCase);
        if(benchmark){Check.That(Environment.GetEnvironmentVariable("MUNINN_QA_RESOURCE_TRACE")=="1","Performance requires resource tracing");QuietBenchmark.Require("before-fixture");}
        var fixture=Core10.Prepare(outdir,admission);
        if(suiteMode=="focused"&&PerformanceProbe.IsPerformance(focusedCase))PerformanceProbe.Seed(fixture);
        admission.CheckAdmission();
        admission.CheckProfileAvailable(fixture);
        if(benchmark)QuietBenchmark.Require("before-launch");
        var startup=Stopwatch.StartNew();
        using var child=Core10.Start(Core10.Exe,["--native-preview"],Path.GetDirectoryName(Core10.Exe)!,s=>{
            var temp=Path.Combine(fixture.Profile,"temp");Directory.CreateDirectory(temp);s.Environment["TEMP"]=temp;s.Environment["TMP"]=temp;
            s.Environment["MUNINN_DATA_DIR"]=fixture.Profile;s.Environment.Remove("QUICKCLIP_PERSONAL_DATA_DIR");
            s.Environment["DOTNET_ROOT"]=Core10.Sdk;s.Environment["QUICKCLIP_DEV_DIAGNOSTICS"]="0";s.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"]="1";
        });
        ProcessTrace? trace=null;
        bool passed=false;
        try{
            if(Environment.GetEnvironmentVariable("MUNINN_QA_RESOURCE_TRACE")=="1")trace=new ProcessTrace(child,startup,outdir,benchmark);
            using var page=new NativePage(child,Core10.Window(child),false);
            Core10.VerifyOwnedPipe(child,fixture);
            admission.Register(child,fixture,outdir);
            Check.Log("startup_window",new{elapsedMs=startup.Elapsed.TotalMilliseconds,scope="process launch to owned UIA window"});
            AcceptanceScenarios.Run(new(page,fixture,outdir),suiteMode,focusedCase);
            if(benchmark){QuietBenchmark.Require("after-workload");Check.That(trace?.Valid==true,"Benchmark resource or quiet-host trace failed");}
            Core10.VerifyPreservation(fixture);
            Check.Log("suite_pass",new{mode="owned",physicalInput=false,profile=fixture.Profile,media=fixture.Media});
            passed=true;return 0;
        }catch(Exception ex){Check.Log("primary_failure",new{error=ex.ToString()});throw;}
        finally{
            var quitClock=Stopwatch.StartNew();
            bool graceful=false;
            try{graceful=Core10.QuitOwnedPreview(child,fixture);}
            catch(Exception ex){Check.Log("owned_quit_failure",new{error=ex.ToString()});}
            Check.Log("shutdown_latency",new{elapsedMs=quitClock.Elapsed.TotalMilliseconds,graceful});
            try{trace?.Dispose();}finally{
                if(!graceful){
                    Core10.StopOwned(child);Check.Log("owned_cleanup",new{pid=child.Id,graceful=false});
                    if(passed)throw new InvalidOperationException("Owned preview failed graceful quit; cleanup only");
                }
            }
        }
    }
    [MTAThread] private static int Main(string[] args)
    {
        try{
            if(args.Length>=2&&args[0]=="--core"){Core10.SelectVersion(int.Parse(args[1]));args=args[2..];}
            if(args.Length>0&&args[0]=="--parallel-semantic"){parallelSemantic=true;args=args[1..];}
            if(args.Length>=2&&args[0]=="--suite"){suiteMode=args[1];args=args[2..];if(suiteMode=="focused"){if(args.Length==0)throw new ArgumentException("Focused scenario required");focusedCase=args[0];args=args[1..];}}
            Check.That(!parallelSemantic||(args.Length==3&&args[0]=="--owned-core10"),"Parallel mode is owned-run only");
            if(args.SequenceEqual(new[]{"--list-scenarios"})){Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(AcceptanceScenarios.All.Select(s=>new{s.Id,s.Workspace,s.MinimumCore}).Concat(new[]{new{Id=LibraryHandsOnProbe.BadgeCase,Workspace="Gallery",MinimumCore=38},new{Id=LibraryHandsOnProbe.MetadataCase,Workspace="Gallery",MinimumCore=38},new{Id="editor.offscreen-continuity",Workspace="Editor",MinimumCore=38},new{Id="gallery.c18-services",Workspace="Gallery",MinimumCore=38}})));return 0;}
            if(args.Length==2&&args[0]=="--pattern-calibration"){
                // Offline renderer only: no live output or capture authorization.
                string evidence=CandidatePin.Contained(args[1],Path.Combine(Core10.Workspace,"7. Evidence"),false);
                Check.That(!Directory.Exists(evidence)&&!File.Exists(evidence),"New calibration evidence directory required");
                using var lease=RuntimeAdmission.Acquire(false);lease.EndNonAppAdmission();
                return SyntheticCaptureFixture.Calibrate(evidence);
            }
            if(args.SequenceEqual(new[]{"--capture-source-identity-inert-child"})){
                // No window, playback, capture or app. Bounded no-op child for
                // the retained-process-handle identity check.
                Console.WriteLine("INERT_SOURCE_READY");Console.Out.Flush();
                var read=Console.In.ReadLineAsync();return read.Wait(TimeSpan.FromSeconds(10))&&read.Result=="exit"?0:1;
            }
            if(args.SequenceEqual(new[]{"--capture-source-identity-selftest"}))return RuntimeAdmission.CaptureSourceIdentitySelfTest();
            if(args.Length==2&&args[0]=="--owner-visible-pattern")
                return SyntheticCaptureFixture.OwnerVisiblePattern(int.Parse(args[1],System.Globalization.CultureInfo.InvariantCulture));
            if(args.Length>0&&args[0]=="--capture-pattern-fixture")throw new InvalidOperationException("Live fixture refused: authenticated isolation is required through the managed broker harness; a command-line flag is not authorization.");
            if(args.SequenceEqual(new[]{"--owned-window-capture-adapter-selftest"}))return OwnedWindowCaptureAdapterLifetime.SelfTest();
#if OWNED_WINDOW_CAPTURE_ADAPTER
            if(args.SequenceEqual(new[]{"--owned-window-capture-admission-selftest"}))return OwnedWindowCaptureAdapterTests.RunAdmissionAsync().GetAwaiter().GetResult();
#endif
            if(args.SequenceEqual(new[]{"--semantic-plan-selftest"}))return SemanticAgentPlan.SelfTest();
            if(args.SequenceEqual(new[]{"--fixture"}))return Fixture();
            if(args.SequenceEqual(new[]{"--self-test"})){using var lease=RuntimeAdmission.Acquire(false);lease.EndNonAppAdmission();return SelfTest();}
            if(args.SequenceEqual(new[]{"--verify-core10"})){Core10.VerifyPackage();return 0;}
            if(args.Length==2&&args[0]=="--owned-c18-services")return C18ServiceRunner.Run(args[1]);
            if(args.Length==2&&args[0]=="--owned-offscreen-h5"){LibraryHandsOnProbe.RequireReview();return OwnedOffscreen(args[1]);}
            if(args.Length==2&&args[0]=="--owned-offscreen")return OwnedOffscreen(args[1]);
            if(args.Length==3&&args[0]=="--owned-core10"&&args[2]=="--allow-preview-window"){if(suiteMode=="focused"&&LibraryHandsOnProbe.IsCase(focusedCase)){Check.That(!parallelSemantic,"Library journeys require exclusive runtime");return LibraryHandsOnProbe.Run(focusedCase!,args[1]);}return Owned(args[1]);}
            Console.Error.WriteLine("--self-test | --verify-core10 | --owned-core10 <new evidence dir> --allow-preview-window | --list-scenarios (existing-process modes retired)");
            return 2;
        }catch(Exception ex){Check.Log("failure",new{error=ex.ToString()});return 1;}
    }
}
