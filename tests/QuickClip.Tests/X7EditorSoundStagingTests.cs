using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using QuickClip.Gallery;
using QuickClip.Media;

namespace QuickClip.Tests;

[Collection("media")]
public sealed class X7EditorSoundStagingTests(MediaFixture media)
{
    const int Rate=48000, Channels=2;
    static string Hash(string p)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)));
    static int Frames(double seconds)=>(int)Math.Round(seconds*Rate);
    static async Task<float[]> ReadPcm(string path,string raw)
    {
        await MediaFixture.Run(["-i",path,"-map","0:a:0","-c:a","pcm_f32le","-f","f32le",raw]);
        var bytes=await File.ReadAllBytesAsync(raw);
        Assert.Equal(0,bytes.Length%8);
        var samples=new float[bytes.Length/4];
        Buffer.BlockCopy(bytes,0,samples,0,bytes.Length);
        File.Delete(raw);
        return samples;
    }
    static async Task<float[]> Generate(string path,int seconds,int seed,float scale)
    {
        var rng=new Random(seed);
        var samples=new float[Frames(seconds)*Channels];
        for(int i=0;i<samples.Length;i++) samples[i]=(rng.NextSingle()*2-1)*scale;
        var raw=Path.ChangeExtension(path,".f32");
        var bytes=new byte[samples.Length*4];
        Buffer.BlockCopy(samples,0,bytes,0,bytes.Length);
        await File.WriteAllBytesAsync(raw,bytes);
        await MediaFixture.Run(["-f","f32le","-ar","48000","-ac","2","-i",raw,"-c:a","pcm_f32le",path]);
        File.Delete(raw);
        return samples;
    }
    private sealed record SignalError(double Max,double Rms,double Peak,int WorstSample);
    static SignalError Compare(float[] expected,float[] actual)
    {
        Assert.Equal(expected.Length,actual.Length);
        double max=0,sum=0,peak=0;int worst=0;
        for(int i=0;i<expected.Length;i++)
        {
            Assert.True(float.IsFinite(actual[i]));
            double error=Math.Abs((double)actual[i]-expected[i]);
            if(error>max){max=error;worst=i;}
            sum+=error*error;peak=Math.Max(peak,Math.Abs(actual[i]));
        }
        return new(max,Math.Sqrt(sum/expected.Length),peak,worst);
    }
    static float[] Oracle(int seconds,IReadOnlyList<EditorSound> sounds,IReadOnlyDictionary<string,float[]> inputs)
    {
        var result=new float[Frames(seconds)*Channels];
        foreach(var s in sounds)
        {
            if(s.Muted||s.Gain==0)continue;
            int shift=Frames(s.Offset),start=Frames(s.TrimStart),end=Frames(s.TrimStart+s.TrimLength);
            var input=inputs[s.Source.Path];
            for(int frame=Math.Max(0,shift);frame<Math.Min(Frames(seconds),shift+end-start);frame++)
            {
                int src=(start+frame-shift)*Channels,dst=frame*Channels;
                for(int ch=0;ch<Channels;ch++)result[dst+ch]+=input[src+ch]*(float)s.Gain;
            }
        }
        return result;
    }
    static void Report(string name,object result)=>File.WriteAllText(Path.Combine(Path.GetTempPath(),name+".json"),
        JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true,IncludeFields=true}));

    [Fact]
    public async Task Dense_eight_sound_stage_matches_independent_float_oracle_and_lossless_export()
    {
        const int duration=90;
        string folder=media.Out("x7-dense");Directory.CreateDirectory(folder);
        string a=Path.Combine(folder,"a.wav"),b=Path.Combine(folder,"b.wav");
        var samplesA=await Generate(a,30,1701,.18f);
        var samplesB=await Generate(b,30,1702,.18f);
        string hashA=Hash(a),hashB=Hash(b);
        var sa=await EditorSound.ImportAsync(a,0,duration,default);
        var sb=await EditorSound.ImportAsync(b,0,duration,default);
        EditorSound[] sounds=[
            sa with{Offset=-2.25,TrimStart=1.125,TrimLength=25.25,Gain=.37},
            sb with{Offset=7.125,TrimStart=2.25,TrimLength=24.75,Gain=1.25},
            sa with{Offset=21.375,TrimStart=.5,TrimLength=18.125,Gain=.75},
            sb with{Offset=24.5,TrimStart=1,TrimLength=15,Gain=.6},
            sa with{Offset=44.125,TrimStart=3,TrimLength=22,Gain=1.5},
            sb with{Offset=65.75,TrimStart=1,TrimLength=24.25,Gain=.25},
            sa with{Offset=0,Gain=2,Muted=true},
            sb with{Offset=40,Gain=0}
        ];
        Assert.True(EditorSound.ValidCollection(sounds,duration));
        var expected=Oracle(duration,sounds,new Dictionary<string,float[]>(StringComparer.OrdinalIgnoreCase){{sa.Source.Path,samplesA},{sb.Source.Path,samplesB}});
        var parts=EditorParts.FromLegacy([new(0,duration)],null);
        var selection=parts.Project(new EditSelection(parts.Ranges,null,[],"wav","high",null)).WithSounds(sounds);
        long budget=EditorSound.PreviewBudget(sounds,duration);
        var clock=Stopwatch.StartNew();
        string stagePath; long stageBytes; double stageDuration; SignalError stageError,exportError,parity;
        using(var stage=await EditorSound.PreparePreviewAsync(selection,duration,folder,default))
        {
            double renderMs=clock.Elapsed.TotalMilliseconds;
            stagePath=stage.Path;stageBytes=new FileInfo(stagePath).Length;
            var probed=await MediaInfo.ProbeAsync(stagePath,localOnly:true);
            stageDuration=probed.Duration;
            Assert.Equal(2,Assert.Single(probed.Audio).Channels);
            Assert.InRange(stageDuration,duration-.001,duration+.001);
            Assert.InRange(stageBytes,1,budget);
            var decoded=await ReadPcm(stagePath,Path.Combine(folder,"stage.f32"));
            stageError=Compare(expected,decoded);
            Report("x7-dense-stage",new{duration,budget,stageBytes,stageDuration,renderMs,stageError,hashA,hashB});
            Assert.True(stageError.Max<.000003,$"Float stage error {stageError}");
            // Real editor export planner and FFmpeg runner, not a second staging renderer.
            string video=Path.Combine(folder,"video.mkv");
            await MediaFixture.Run(["-f","lavfi","-i","color=c=black:s=160x90:r=10","-t","90","-c:v","libx264","-preset","ultrafast",video]);
            string videoHash=Hash(video);
            var info=await MediaInfo.ProbeAsync(video,localOnly:true);
            var verified=sounds.Select(s=>(s.Source.Path,new AudioStreamInfo{Index=s.StreamIndex,Codec="pcm_f32le",Channels=2,SampleRate=Rate})).ToArray();
            // Use a real verified probe for every input (including muted input).
            for(int i=0;i<sounds.Length;i++)
                verified[i]=(sounds[i].Source.Path,await sounds[i].VerifyAsync(sounds[i].Source.Path,duration,default));
            string output=Path.Combine(folder,"actual-export.wav");
            var plan=EditorExportService.Plan(info,new ClipDetails(DateTimeOffset.UtcNow,"X7 generated"),selection,output,verified);
            Assert.Equal(7,plan.Tracks.Count); // muted omitted, zero-gain remains
            await ExportRunner.RunAsync(ExportBuilder.BuildArgs(plan),output,plan.Duration,new Progress<double>(),default);
            var exported=await MediaInfo.ProbeAsync(output,localOnly:true);
            var exportedPcm=await ReadPcm(output,Path.Combine(folder,"export.f32"));
            exportError=Compare(expected,exportedPcm);
            parity=Compare(decoded,exportedPcm);
            Report("x7-dense-export",new{duration,budget,stageBytes,stageDuration,exportDuration=exported.Duration,exportBytes=new FileInfo(output).Length,stageError,exportError,parity,videoHash,hashA,hashB});
            Assert.InRange(exported.Duration,duration-.001,duration+.001);
            Assert.Equal(2,Assert.Single(exported.Audio).Channels);
            Assert.True(stageError.Peak<.95,"This parity fixture must remain below limiter knee.");
            Assert.True(exportError.Max<.00008,$"Export error {exportError}");
            Assert.True(parity.Max<.00008,$"Stage/export parity {parity}");
            Assert.Equal(videoHash,Hash(video));
        }
        Assert.False(File.Exists(stagePath));
        Assert.Equal(hashA,Hash(a));Assert.Equal(hashB,Hash(b));
    }

    [Fact]
    public async Task Dense_float_over_unity_stage_cancel_and_stale_source_cleanup()
    {
        const int duration=120;
        string folder=media.Out("x7-hot");Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"hot.wav");
        var samples=await Generate(path,60,8193,.9f);
        var imported=await EditorSound.ImportAsync(path,0,duration,default);
        string hash=Hash(path);
        EditorSound[] sounds=[imported with{Gain=2},imported with{Gain=2},
            imported with{Offset=60,Gain=.5},imported with{Offset=60,Gain=0},
            imported with{Offset=30,Gain=2,Muted=true}];
        var parts=EditorParts.FromLegacy([new(0,duration)],null);
        var selection=parts.Project(new EditSelection(parts.Ranges,null,[],"wav","high",null)).WithSounds(sounds);
        long budget=EditorSound.PreviewBudget(sounds,duration);
        var clock=Stopwatch.StartNew();
        long bytes;double elapsed; SignalError error;
        using(var stage=await EditorSound.PreparePreviewAsync(selection,duration,folder,default))
        {
            elapsed=clock.Elapsed.TotalMilliseconds;bytes=new FileInfo(stage.Path).Length;
            var expected=Oracle(duration,sounds,new Dictionary<string,float[]>{{imported.Source.Path,samples}});
            var actual=await ReadPcm(stage.Path,Path.Combine(folder,"hot.f32"));
            error=Compare(expected,actual);
            Report("x7-hot-stage",new{duration,budget,bytes,elapsed,error,hash});
            Assert.InRange(bytes,1,budget);
            Assert.InRange(error.Peak,3.59,3.61);
            Assert.True(error.Max<.000003,$"Hot stage error {error}");
        }
        Assert.Empty(Directory.EnumerateFiles(folder,".quickclip-tmp-*.wv"));
        long bytesAtCancel=0;string? cancelledStage=null,receipt=null;
        using(var cancel=new CancellationTokenSource())
        {
            var render=EditorSound.PreparePreviewAsync(selection,duration,folder,cancel.Token);
            var deadline=DateTime.UtcNow.AddSeconds(30);
            while(!render.IsCompleted&&DateTime.UtcNow<deadline)
            {
                var active=Directory.EnumerateFiles(folder,".quickclip-tmp-*.wv").SingleOrDefault();
                if(active!=null&&(bytesAtCancel=new FileInfo(active).Length)>0){cancelledStage=active;break;}
                await Task.Delay(5);
            }
            Assert.False(render.IsCompleted,"Need cancellation during active render.");
            Assert.NotNull(cancelledStage);Assert.True(bytesAtCancel>0);
            receipt=Path.Combine(AppProfile.LocalDirectory,"media-staging",Path.GetFileNameWithoutExtension(cancelledStage)+".json");
            Assert.True(File.Exists(receipt));
            cancel.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>render);
        }
        Assert.False(File.Exists(cancelledStage));Assert.False(File.Exists(receipt));
        Assert.Empty(Directory.EnumerateFiles(folder,".quickclip-tmp-*.wv"));
        string cappedPath;
        using(var capped=MediaStaging.Reserve(folder,".wv"))
        {
            cappedPath=capped.Path;
            using(capped.HoldForExternalWrite())
                await Assert.ThrowsAsync<ExportException>(()=>EditorSound.RenderMixAsync(sounds,duration,cappedPath,default,compressed:true,budget:1024*1024));
        }
        Assert.False(File.Exists(cappedPath));
        Assert.Equal(hash,Hash(path));
        File.AppendAllText(path,"fixture identity change");
        var stale=await Assert.ThrowsAsync<ExportException>(()=>EditorSound.PreparePreviewAsync(selection,duration,folder,default));
        Assert.Contains("source file changed",stale.Message,StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.EnumerateFiles(folder,".quickclip-tmp-*.wv"));
        Report("x7-cleanup",new{activeCancel=true,bytesAtCancel,receiptRemoved=true,denseBudgetCapBytes=1024*1024,
            cappedOutputRemoved=true,staleSourceRejected=true,staleMessage=stale.Message,remainingStages=0,originalHash=hash});
    }
    private sealed record BandMeasurement(double At,int Hz,double Preview,double Export,double Delta);
    private sealed class NoSurface : QuickClip.Web.ISurfaceGeometry
    {
        public bool TryMap(QuickClip.Web.PlaybackLayoutRequest layout,out QuickClip.Web.DeviceRect rect)
        {rect=default;return false;}
    }

    [Theory]
    [InlineData("quiet-1",false)]
    [InlineData("quiet-2",false)]
    [InlineData("contention-1",true)]
    [InlineData("contention-2",true)]
    public Task Dense_mixed_preview_and_export_preserve_signal_through_existing_limiter(string mode,bool contend)
        => MeasurePreviewAsync(mode,contend,replay:false);

    [Fact]
    public Task Pcm_output_appends_replayed_samples_after_a_verified_seek()
        => MeasurePreviewAsync("late-seek",false,replay:true);

    private async Task MeasurePreviewAsync(string mode,bool contend,bool replay)
    {
        const int duration=6;
        string folder=media.Out("x7-player-parity-"+mode);Directory.CreateDirectory(folder);
        string video=Path.Combine(folder,"video.mkv"),a=Path.Combine(folder,"first.wav"),b=Path.Combine(folder,"second.wav");
        await MediaFixture.Run(["-f","lavfi","-i","color=c=black:s=160x90:r=25","-f","lavfi","-i",
            "aevalsrc=0.04*sin(2*PI*300*t)|0.04*sin(2*PI*300*t):s=48000","-t","6","-c:v","libx264",
            "-preset","ultrafast","-c:a","pcm_s16le",video]);
        await MediaFixture.Run(["-f","lavfi","-i","aevalsrc=0.72*sin(2*PI*1000*t)|0.72*sin(2*PI*1000*t):s=48000:d=6","-c:a","pcm_f32le",a]);
        await MediaFixture.Run(["-f","lavfi","-i","aevalsrc=0.08*sin(2*PI*2000*t)|0.08*sin(2*PI*2000*t):s=48000:d=6","-c:a","pcm_f32le",b]);
        string hashA=Hash(a),hashB=Hash(b),hashVideo=Hash(video);
        var sa=await EditorSound.ImportAsync(a,0,duration,default);
        var sb=await EditorSound.ImportAsync(b,0,duration,default);
        EditorSound[] sounds=[sa with{Offset=0,TrimLength=4,Gain=1},sa with{Offset=1,TrimLength=3,Gain=1},
            sb with{Offset=0,Gain=.75},sb with{Offset=0,Gain=2,Muted=true}];
        var info=await MediaInfo.ProbeAsync(video,localOnly:true);
        var parts=EditorParts.FromLegacy([new(0,duration)],null);
        var selection=parts.Project(new EditSelection(parts.Ranges,null,[new EditTrack(info.EditableAudio[0].Index,.5)],"wav","high",null)).WithSounds(sounds);
        var verified=new List<(string Path,AudioStreamInfo Info)>();
        foreach(var s in sounds) verified.Add((s.Source.Path,await s.VerifyAsync(s.Source.Path,duration,default)));
        string output=Path.Combine(folder,"export.wav");
        var plan=EditorExportService.Plan(info,new ClipDetails(DateTimeOffset.UtcNow,"X7 generated"),selection,output,verified);
        await ExportRunner.RunAsync(ExportBuilder.BuildArgs(plan),output,plan.Duration,new Progress<double>(),default);
        string preview=Path.Combine(folder,"preview.wav");
        var timing=new System.Collections.Concurrent.ConcurrentQueue<object>();
        var clock=Stopwatch.StartNew();
        long seekEvents=0,restartEvents=0,restartedSeek=-1;
        double? replayPrefixPts=null,replayPosition=null;
        string? mpvVersion=null;
        using var loadCancellation=new CancellationTokenSource();
        var loadWorkers=contend?Enumerable.Range(0,4).Select(_=>Task.Factory.StartNew(()=>{
            while(!loadCancellation.IsCancellationRequested)Thread.SpinWait(10000);
        },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default)).ToArray():Array.Empty<Task>();
        try{
        using(var stage=await EditorSound.PreparePreviewAsync(selection.WithSounds(sounds.Where(s=>!s.Muted)),duration,folder,default))
        {
            var player=new QuickClip.Mpv.MpvPlayer(IntPtr.Zero,new Dictionary<string,string>{
                ["vo"]="null",["hwdec"]="no",["force-window"]="no",["ao"]="pcm",
                ["ao-pcm-file"]=preview,["ao-pcm-waveheader"]="yes",["keep-open"]="yes"
            });
            player.EventReceived+=(id,error)=>{
                if(id==QuickClip.Mpv.MpvEventId.Seek)Interlocked.Increment(ref seekEvents);
                if(id==QuickClip.Mpv.MpvEventId.PlaybackRestart)
                {
                    Interlocked.Exchange(ref restartedSeek,Interlocked.Read(ref seekEvents));
                    Interlocked.Increment(ref restartEvents);
                }
                if(id is QuickClip.Mpv.MpvEventId.Seek or QuickClip.Mpv.MpvEventId.PlaybackRestart or QuickClip.Mpv.MpvEventId.StartFile or QuickClip.Mpv.MpvEventId.FileLoaded or QuickClip.Mpv.MpvEventId.EndFile)
                    timing.Enqueue(new{ms=clock.Elapsed.TotalMilliseconds,eventName=id.ToString(),error});
            };
            var engine=new QuickClip.Web.MpvPlaybackEngine(player);
            mpvVersion=engine.Get("mpv-version");
            var callbacks=new System.Collections.Concurrent.ConcurrentQueue<Action>();
            using(var controller=new QuickClip.Web.PlaybackController(()=>engine,(_,_)=>Task.FromResult(
                new QuickClip.Web.PlaybackSource(video,null,null,QuickClip.Web.PlaybackAudioPlan.FromMedia(info))),
                new QuickClip.Web.NativeSurfaceState(),new NoSurface(),callbacks.Enqueue))
            {
                void Snapshot(string phase)
                {
                    long bytes=-1;
                    try{if(File.Exists(preview))bytes=new FileInfo(preview).Length;}catch(IOException){}
                    timing.Enqueue(new{ms=clock.Elapsed.TotalMilliseconds,phase,bytes,seekEvents=Interlocked.Read(ref seekEvents),
                        restartEvents=Interlocked.Read(ref restartEvents),restartedSeek=Interlocked.Read(ref restartedSeek),position=engine.Get("time-pos"),seeking=engine.Get("seeking"),
                        paused=engine.Get("pause"),audioPts=engine.Get("audio-pts"),eof=engine.Get("eof-reached"),
                        ao=engine.Get("current-ao"),format=engine.Get("audio-out-params/format")});
                }
                async Task Until(Func<bool> predicate)
                {
                    var deadline=DateTime.UtcNow.AddSeconds(20);
                    while(DateTime.UtcNow<deadline){while(callbacks.TryDequeue(out var cb))cb();if(predicate())return;await Task.Delay(15);}
                    Assert.Fail("PCM preview failed to settle: "+engine.Get("time-pos"));
                }
                await controller.OpenAsync("fixture",default);
                await Until(()=>controller.State("fixture").Status==QuickClip.Web.PlaybackStateDto.Ready);
                double ReadClock(string property)
                {
                    Assert.True(double.TryParse(engine.Get(property),System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,out var value),$"Missing {property}");
                    Assert.True(double.IsFinite(value));
                    return value;
                }
                void AssertPausedZero(long previousSeek,long previousRestart)
                {
                    // RestoreRoutingPosition waits for a new native Seek and its
                    // corresponding PlaybackRestart, then verifies position on
                    // the same paused entry. Independently observe those events.
                    Assert.True(Interlocked.Read(ref seekEvents)>previousSeek);
                    Assert.True(Interlocked.Read(ref restartEvents)>previousRestart);
                    Assert.Equal(Interlocked.Read(ref seekEvents),Interlocked.Read(ref restartedSeek));
                    Assert.Equal("yes",engine.Get("pause"));
                    Assert.Equal("no",engine.Get("seeking"));
                    Assert.Equal("no",engine.Get("eof-reached"));
                    Assert.Equal(0,ReadClock("time-pos"));
                    Assert.Equal(0,ReadClock("audio-pts"));
                }
                Snapshot("ready");
                Assert.Equal("yes",engine.Get("pause"));
                Assert.Equal(0,ReadClock("time-pos"));
                long beforeSeek=Interlocked.Read(ref seekEvents),beforeRestart=Interlocked.Read(ref restartEvents);
                controller.ApplyEdit("fixture",selection.WithSounds(sounds.Where(s=>!s.Muted)),constrainRanges:false,preparedSoundPath:stage.Path);
                Snapshot("after-edit");
                AssertPausedZero(beforeSeek,beforeRestart);
                // ApplyEdit has already completed its paused, verified restore
                // to zero. Do not enqueue another asynchronous seek immediately
                // before Play: PCM AO appends buffers and cannot undo writes.
                Assert.True(!File.Exists(preview)||new FileInfo(preview).Length<=68,"PCM written before Play");
                long settledSeek=Interlocked.Read(ref seekEvents);
                controller.Command(new("fixture",QuickClip.Web.PlaybackAction.Play,null));
                Snapshot("play-returned");
                if(replay)
                {
                    // Deliberately seek AFTER the PCM driver has written its
                    // initial output buffer, while the video clock can still
                    // be near zero. This is a separate positive control, not
                    // an uninterrupted preview/export parity measurement.
                    await Until(()=>double.TryParse(engine.Get("audio-pts"),System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,out var at)&&at>=1);
                    controller.Command(new("fixture",QuickClip.Web.PlaybackAction.Pause,null));
                    replayPrefixPts=ReadClock("audio-pts");
                    replayPosition=ReadClock("time-pos");
                    Snapshot("control-paused-prefix");
                    beforeSeek=Interlocked.Read(ref seekEvents);beforeRestart=Interlocked.Read(ref restartEvents);
                    Assert.True(engine.RestoreRoutingPosition(0));
                    Snapshot("control-verified-seek-zero");
                    AssertPausedZero(beforeSeek,beforeRestart);
                    settledSeek=Interlocked.Read(ref seekEvents);
                    controller.Command(new("fixture",QuickClip.Web.PlaybackAction.Play,null));
                    Snapshot("control-replay-returned");
                }
                long last=0;
                await Until(()=>{
                    if(clock.ElapsedMilliseconds-last>=100){last=clock.ElapsedMilliseconds;Snapshot("playing");}
                    return engine.Get("eof-reached")=="yes";
                });
                Snapshot("eof");
                Assert.Equal(settledSeek,Interlocked.Read(ref seekEvents));
                Assert.Equal(6,ReadClock("time-pos"));
            }
        }
        }finally{
            loadCancellation.Cancel();await Task.WhenAll(loadWorkers);
            Report("x9-timing-"+mode,new{mode,mpvVersion,contend,replay,replayPrefixPts,replayPosition,timing=timing.ToArray()});
            // Preserve generated PCM even when an assertion fails. Collection
            // fixture teardown removes the original scratch media.
            if(File.Exists(preview))File.Copy(preview,Path.Combine(Path.GetTempPath(),"x9-preview-"+mode+".wav"),true);
            File.Copy(output,Path.Combine(Path.GetTempPath(),"x9-export-"+mode+".wav"),true);
        }
        var previewInfo=await MediaInfo.ProbeAsync(preview,localOnly:true);
        var exportInfo=await MediaInfo.ProbeAsync(output,localOnly:true);
        var pp=await ReadPcm(preview,Path.Combine(folder,"preview.f32"));
        var ep=await ReadPcm(output,Path.Combine(folder,"export.f32"));
        var bands=new List<BandMeasurement>();
        foreach(double at in new[]{.25,2.25,4.5})
            foreach(int hz in new[]{300,1000,2000})
            {
                double pv=await MediaFixture.BandLevel(preview,0,hz,at,.4);
                double ex=await MediaFixture.BandLevel(output,0,hz,at,.4);
                bands.Add(new(at,hz,pv,ex,pv-ex));
            }
        double previewPeak=pp.Max(x=>Math.Abs(x)),exportPeak=ep.Max(x=>Math.Abs(x));
        int extraSamples=pp.Length-ep.Length;
        bool exactUninterrupted=pp.AsSpan().SequenceEqual(ep);
        bool exactReplayPrefix=replay&&extraSamples>0&&extraSamples<=ep.Length&&
            pp.AsSpan(0,extraSamples).SequenceEqual(ep.AsSpan(0,extraSamples));
        bool exactReplaySuffix=replay&&extraSamples>0&&pp.AsSpan(extraSamples).SequenceEqual(ep);
        Report("x9-parity-"+mode,new{previewDuration=previewInfo.Duration,exportDuration=exportInfo.Duration,previewPeak,exportPeak,
            previewFrames=pp.Length/Channels,exportFrames=ep.Length/Channels,extraFrames=extraSamples/Channels,
            exactUninterrupted,exactReplayPrefix,exactReplaySuffix,replayPrefixPts,replayPosition,bands,hashVideo,hashA,hashB});
        Assert.InRange(exportInfo.Duration,5.99,6.01);
        Assert.Equal(duration*Rate*Channels,ep.Length);
        Assert.InRange(previewPeak,.94,.97);Assert.InRange(exportPeak,.94,.97);
        if(replay)
        {
            Assert.True(extraSamples>0&&extraSamples%Channels==0);
            Assert.InRange(extraSamples/(double)(Channels*Rate),1,duration-.1);
            Assert.NotNull(replayPrefixPts);
            Assert.InRange(Math.Abs(extraSamples/(double)(Channels*Rate)-replayPrefixPts!.Value),0,1.0/Rate);
            Assert.True(exactReplayPrefix,"PCM AO must retain the already written signal prefix.");
            Assert.True(exactReplaySuffix,"The prefix must be followed by a complete replay from zero.");
        }
        else
        {
            // Full uninterrupted output, never cropped or shifted. Keep the
            // original duration and band gates and verify every decoded sample.
            Assert.InRange(previewInfo.Duration,5.9,6.1);
            Assert.Equal(ep.Length,pp.Length);
            foreach(var band in bands)
            {
                if(band.Export>-60)Assert.InRange(band.Delta,-1,1);
                else Assert.True(band.Preview<-55);
            }
            Assert.True(exactUninterrupted,"Uninterrupted PCM differs from the lossless export.");
        }
        Assert.Equal(hashVideo,Hash(video));Assert.Equal(hashA,Hash(a));Assert.Equal(hashB,Hash(b));
    }

}
