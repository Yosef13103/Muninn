using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace MuninnE2E;

// Diagnostic process-only sampling. Never a matched benchmark by itself.
// An explicit owned Process handle is the identity; no process-name scan,
// GC, working-set trim, driver changes or system-wide capture.
internal sealed class ProcessTrace : IDisposable
{
    private readonly CancellationTokenSource stop=new();
    private readonly Task worker;
    private readonly Stopwatch clock;
    private readonly DateTime start;
    private readonly int pid;
    private readonly bool benchmark;
    private volatile bool valid=true;
    internal bool Valid=>valid;
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetGuiResources(nint process,uint flags);
    internal ProcessTrace(Process child,Stopwatch startupClock,string output,bool benchmark=false)
    {
        clock=startupClock;start=child.StartTime;pid=child.Id;this.benchmark=benchmark;
        if(benchmark)QuietBenchmark.AttachEvidence(output);
        string file=Path.Combine(output,"resources.jsonl");
        worker=Task.Run(()=>Sample(file));
    }
    private async Task Sample(string file)
    {
        try
        {
            using var p=Process.GetProcessById(pid);
            Check.That(p.StartTime==start&&string.Equals(p.MainModule?.FileName,Core10.Exe,StringComparison.OrdinalIgnoreCase),"Sampler target changed");
            using var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
            using var writer=new StreamWriter(stream){AutoFlush=true};
            using var gpu=new OwnedGpuTrace(pid);
            double? previousTime=null,previousCpu=null;
            while(!stop.IsCancellationRequested)
            {
                if(benchmark)QuietBenchmark.Require("resource-sample");p.Refresh();
                if(p.HasExited)break;
                Check.That(p.StartTime==start,"Sampler target changed");
                double time=clock.Elapsed.TotalSeconds,cpu=p.TotalProcessorTime.TotalSeconds;
                double? dt=previousTime is double t?time-t:null;
                double? one=dt is >0&&previousCpu is double c&&cpu>=c?100*(cpu-c)/dt:null;
                writer.WriteLine(JsonSerializer.Serialize(new{
                    elapsedSeconds=time,utc=DateTime.UtcNow,pid,startedUtc=start.ToUniversalTime(),
                    intervalSeconds=dt,cpuSeconds=cpu,cpuOneCorePercent=one,
                    cpuMachinePercent=one/Environment.ProcessorCount,logicalProcessors=Environment.ProcessorCount,
                    privateBytes=p.PrivateMemorySize64,workingSetBytes=p.WorkingSet64,handles=p.HandleCount,threads=p.Threads.Count,gdiObjects=GetGuiResources(p.Handle,0),userObjects=GetGuiResources(p.Handle,1),gpu=gpu.Sample()
                }));
                previousTime=time;previousCpu=cpu;
                await Task.Delay(1000,stop.Token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        catch(Exception ex){valid=false;Check.Log("resource_trace_error",new{error=ex.Message});}
    }
    public void Dispose()
    {
        stop.Cancel();
        if(worker.Wait(3000))stop.Dispose();
        else {valid=false;Check.Log("resource_trace_error",new{error="Sampler shutdown timeout"});}
        if(benchmark){QuietBenchmark.Finish();Check.That(Valid,"Benchmark resource or quiet-host trace failed during shutdown");}
    }
}
