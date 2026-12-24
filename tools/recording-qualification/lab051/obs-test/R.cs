using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Muninn;
using Muninn.Recording;
using Muninn.Recording.Obs;
using Muninn.Media;

var clock = Stopwatch.StartNew();
void Log(object value) => Console.WriteLine(JsonSerializer.Serialize(new { seconds=clock.Elapsed.TotalSeconds, value }, new JsonSerializerOptions {IncludeFields=true}));
var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));
string targetFile=Path.Combine(root,"RestoreGame.exe");
if (AppProfile.UsesDefaultDataRoot || AppProfile.TempDirectory != Path.Combine(root,"profile","temp") ||
    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(targetFile)))!="D9692621A69B1F3820D46E2BAD686946FB97AAF08DBB6B3ADEE192639AD246CA" ||
    Process.GetProcessesByName("RestoreGame").Length!=0) throw new Exception("Refusing unexpected target or profile");
var work = Directory.CreateDirectory(Path.Combine(root,"run-"+DateTime.Now.ToString("HHmmssfff"))).FullName;
Log(new{work,backend="ObsGame",audio=args.Contains("tone")});
void Mode(string mode){ File.WriteAllText(Path.Combine(work,"next.tmp"),mode);for(int i=0;;i++){try{ File.Move(Path.Combine(work,"next.tmp"),Path.Combine(work,"mode.txt"),true); break;} catch(Exception ex) when(i<60 && (ex is IOException || ex is UnauthorizedAccessException)){Thread.Sleep(5);} } Log(new {mode}); }
Mode("motion");
using var fixture = Process.Start(new ProcessStartInfo(targetFile,"lab"){WorkingDirectory=work, UseShellExecute=false})!;
ObsTrialSession? trial=null;
bool native=false;
try {
 if(!SpinWait.SpinUntil(()=>File.Exists(Path.Combine(work,"target.txt")),5000))throw new Exception("No target");
 Thread.Sleep(400);
 fixture.Refresh();
 nint hwnd=fixture.MainWindowHandle;
 var target=ObsTargetAdmission.Describe(hwnd.ToInt64(),Win32TargetProbe.Instance)??throw new Exception("No target admission");
 if(target.Pid!=fixture.Id || fixture.StartTime.ToFileTimeUtc()!=target.ProcessCreated || fixture.MainWindowTitle!="Pulse / Direct3D 11")throw new Exception("Wrong target");
 var owner = new WindowOwner(hwnd,target.Window.ThreadId,target.Pid,target.ProcessCreated);
 CaptureEngine.Initialize();
 var display=Monitors.CurrentPhysicalDisplay(Monitors.ForWindow(owner))??throw new Exception("No display");
 int adapter=CaptureEngine.qc_obs_display_adapter(display.Device);
 bool Current()=>!fixture.HasExited && ObsTargetAdmission.Describe(hwnd.ToInt64(),Win32TargetProbe.Instance)==target && GameDetector.IsObservableOwner(owner) && Monitors.CurrentPhysicalDisplay(Monitors.ForWindow(owner))==display;
 if(!Current() || adapter<0) throw new Exception("No adapter or current target");
 Log(new {admitted=fixture.Id,adapter});
 trial=ObsTrialSession.StartBundled(owner,target,Current,640,360,60,adapter,false,args.Contains("limit"));
 Log(new {trial.Current,texture=trial.TextureHandle!=0,trial.HookFrameIntervalNs});
 var start=CaptureEngine.StartWithStatus(display.Device,"",60,640,360,"hevc_qsv",1400,128,30,false,false,false,[],false,args.Contains("tone")?null:[],new(){Backend=CaptureEngine.MonitorBackend.ObsGame,Diagnostics=1},display.Identity,owner,null,obsTrial:trial,obsDisplays:[display]);
 if(start.Error!=null)throw new Exception(start.Error);
 native=true;
 void Sample(){
   var ok=CaptureEngine.TryGetReplayMemoryStats(out var ring);
   fixture.Refresh(); Log(new {alive=!fixture.HasExited,exact=Current(),hostOpen=!trial.HostProcess.IsClosed,held=trial.Current,diag=trial.LeaseDiagnostics,pacing=CaptureEngine.VideoDiagnostics(),loss=CaptureEngine.VideoSourceLoss().ToString(),ok,ring,stats=CaptureEngine.GetStats(),health=CaptureEngine.ReadObsContentHealth()});
   if(!args.Contains("tone")&&ring.AudioPackets!=0)throw new Exception("Audio present");
 }
 void Phase(int seconds){for(int i=0;i<seconds;i++){Thread.Sleep(1000);Sample();}}
 void Save(string file){var error=CaptureEngine.Save(Path.Combine(work,file),25,"QSV OBS synthetic");Log(new {file,error});}
 Phase(args.Contains("long") ? 19 : 4);
 Save("before.mkv");
 if(!args.Contains("steady")){Mode("min");Phase(3);Mode("motion");}
 Phase(2); Save("resumed.mkv"); Phase(3);
 if(args.Contains("stress")) for(int i=0;i<6&&trial.Current;i++){Mode("min");Phase(2);Mode("motion");Phase(3);}
 Save("after.mkv"); if(!trial.Current)Environment.ExitCode=2;
} catch(Exception ex){Log(new{error=ex.ToString()});Environment.ExitCode=1;}
finally{
 try{trial?.Revoke();if(native)CaptureEngine.Stop();}
 finally{trial?.Dispose();Log(new{pacing=trial?.ProducerPacingLines});Mode("exit");if(!fixture.WaitForExit(3000))fixture.CloseMainWindow();}
}
