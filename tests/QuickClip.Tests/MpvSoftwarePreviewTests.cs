using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;
using QuickClip.Media;
using QuickClip.Mpv;
using QuickClip.Web;
using Xunit.Abstractions;

namespace QuickClip.Tests;

// Runs the actual production software renderer without any window, audio device,
// capture, or physical input. No forced GC or memory thresholds in correctness tests.
public sealed class MpvSoftwarePreviewTests(ITestOutputHelper output)
{
    private static void AssertReleased(string path)
    {
        using var exclusive=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None);
    }

    private static bool Locked(string path)
    {
        try{AssertReleased(path);return false;}
        catch(IOException){return true;}
    }

    private static PlaybackSource Open(string path,bool edl=false)
    {
        var pin=MediaSource.HoldVerifiedPaths([MediaSource.Capture(path)]);
        return new(edl?Montage.EdlSlice(pin.Paths[0],0,6.5):pin.Paths[0],pin.Reads,null);
    }

    private static string Hash(BitmapSource frame)
    {
        Assert.True(frame.IsFrozen);
        Assert.Equal(MpvSoftwarePreview.Width,frame.PixelWidth);
        Assert.Equal(MpvSoftwarePreview.Height,frame.PixelHeight);
        byte[] pixels=new byte[MpvSoftwarePreview.Stride*MpvSoftwarePreview.Height];
        frame.CopyPixels(pixels,MpvSoftwarePreview.Stride,0);
        // Bgr32's padding byte is unspecified. Compare only the three color bytes.
        byte[] rgb=new byte[pixels.Length/4*3];
        for(int i=0,j=0;i<pixels.Length;i+=4,j+=3)
        {rgb[j]=pixels[i];rgb[j+1]=pixels[i+1];rgb[j+2]=pixels[i+2];}
        Assert.Contains(rgb,x=>x!=0);
        return Convert.ToHexString(SHA256.HashData(rgb));
    }

    private static async Task Generate(string path,bool hevc)
    {
        Assert.True(Deps.HasLibMpv);
        Assert.NotNull(Deps.FFmpeg);
        string size=hevc?"3440x1440":"1680x720";
        // Deterministic distinct static color fields per second: frame hashes can
        // be compared across independent renders even with different poll timing.
        string colors="red,green,blue,yellow,magenta,cyan,white";
        string filters=string.Join(",",colors.Split(',').Select((c,i)=>
            $"drawbox=x=iw/8:y=ih/8:w=iw*3/4:h=ih*3/4:color={c}:t=fill:enable='gte(t,{i})*lt(t,{i+1})'"));
        string[] codec=hevc?["-c:v","libx265","-preset","ultrafast","-x265-params","pools=4:frame-threads=2:log-level=error"]:
            ["-c:v","libx264","-preset","ultrafast","-threads","4"];
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var (code,_,error)=await Proc.RunAsync(Deps.FFmpeg!,
            ["-hide_banner","-nostdin","-n","-v","error","-f","lavfi","-i",$"color=c=gray:size={size}:rate=60",
             "-vf",filters,"-t","6.5","-an",..codec,"-g","60","-pix_fmt","yuv420p",path],limit.Token);
        Assert.True(code==0,error);
    }

    private static async Task Render(string path,bool edl,ITestOutputHelper output)
    {
        var samples=new ConcurrentQueue<double>();
        var hashes=new Dictionary<int,HashSet<string>>();
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(22));
        using var process=Process.GetCurrentProcess();
        var clock=Stopwatch.StartNew();
        long first=-1,peak=0,active=0;
        int frames=0,threadPeak=0;
        process.Refresh();long before=process.PrivateMemorySize64;
        var source=Open(path,edl);
        Assert.True(Locked(path));
        bool wrapped=false;
        double previous=-1;
        var worker=Task.Run(()=>
        {
            try
            {
                MpvSoftwarePreview.Run(source,frame=>
                {
                    if(first<0)first=clock.ElapsedMilliseconds;
                    if(++frames%5==0)
                    {
                        process.Refresh();active=process.PrivateMemorySize64;
                        peak=Math.Max(peak,active);threadPeak=Math.Max(threadPeak,process.Threads.Count);
                    }
                    // Positions are asynchronous; sample only comfortably inside
                    // each one-second color field, not near transitions.
                    if(samples.TryPeek(out _))
                    {
                        double pos=samples.Last();
                        int bucket=(int)pos;
                        if(pos-bucket>.25&&pos-bucket<.7&&bucket>=0&&bucket<7)
                        {
                            if(!hashes.TryGetValue(bucket,out var set))hashes[bucket]=set=[];
                            set.Add(Hash(frame));
                        }
                        if(previous>(edl?5.8:4.4)&&pos<.8)wrapped=true;
                        previous=pos;
                    }
                    if(wrapped&&previous>.4&&previous<.8)stop.Cancel();
                },stop.Token,pos=>samples.Enqueue(pos));
            }
            catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        });
        await worker.WaitAsync(TimeSpan.FromSeconds(30));
        long elapsed=clock.ElapsedMilliseconds;
        AssertReleased(path);
        process.Refresh();long released=process.PrivateMemorySize64;int releasedThreads=process.Threads.Count;
        await Task.Delay(1500);
        process.Refresh();long idle=process.PrivateMemorySize64;
        double[] positions=samples.ToArray();
        output.WriteLine("HOVER "+System.Text.Json.JsonSerializer.Serialize(new{
            edl,firstMs=first,elapsedMs=elapsed,frames,maxPosition=positions.DefaultIfEmpty(-1).Max(),wrapped,
            before,active,peak,threadPeak,released,releasedThreads,idle,
            hashes=hashes.OrderBy(x=>x.Key).ToDictionary(x=>x.Key,x=>x.Value.Order().ToArray())
        }));
        Assert.True(first>=0&&frames>=20,"Actual changing frames required");
        Assert.True(wrapped,"Decoder did not loop");
        Assert.InRange(positions.Max(),edl?5.8:4.5,edl?6.65:5.15);
        Assert.True(hashes.Count>=4,"Decoded at least four color fields");
        Assert.True(hashes.Values.SelectMany(x=>x).Distinct().Count()>=4,"Actual decoded color changes");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Actual_hover_renders_loops_and_releases_verified_source(bool hevc)
    {
        string dir=Path.Combine(Path.GetTempPath(),"hover-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path=Path.Combine(dir,hevc?"hevc.mp4":"h264.mp4");
        try
        {
            await Generate(path,hevc);
            await Render(path,false,output);
            if(!hevc)await Render(path,true,output); // Shared logical range retains full duration.
        }
        finally{Directory.Delete(dir,true);}
    }

    [Fact]
    public async Task Rapid_cancel_during_open_and_after_publication_drains_before_next_decoder()
    {
        string dir=Path.Combine(Path.GetTempPath(),"hover-cancel-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path=Path.Combine(dir,"h264.mp4");
        try
        {
            await Generate(path,false);
            var timings=new List<object>();
            for(int i=0;i<8;i++)
            {
                using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var source=Open(path);
                Assert.True(Locked(path));
                int frames=0;
                var first=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var clock=Stopwatch.StartNew();
                if(i==0)stop.Cancel(); // Cancellation after verified source acquisition.
                var task=Task.Run(()=>
                {
                    try{MpvSoftwarePreview.Run(source,frame=>{Interlocked.Increment(ref frames);first.TrySetResult();},stop.Token);}
                    catch(OperationCanceledException)when(stop.IsCancellationRequested){}
                });
                if(i is >=1 and <=4)await Task.Delay(35);
                if(i>=5)await first.Task.WaitAsync(TimeSpan.FromSeconds(8));
                long cancel=clock.ElapsedMilliseconds;
                stop.Cancel();
                await task.WaitAsync(TimeSpan.FromSeconds(12));
                long drain=clock.ElapsedMilliseconds-cancel;
                AssertReleased(path);
                int count=frames;
                await Task.Delay(100);
                Assert.Equal(count,frames);
                if(i==0)Assert.Equal(0,frames);
                if(i>=5)Assert.True(frames>0);
                timings.Add(new{cycle=i,frames,drainMs=drain});
            }
            output.WriteLine("HOVER_CANCEL "+System.Text.Json.JsonSerializer.Serialize(timings));
        }
        finally{Directory.Delete(dir,true);}
    }
}
