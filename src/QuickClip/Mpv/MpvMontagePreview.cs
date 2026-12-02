using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using static QuickClip.Mpv.MpvNative;

namespace QuickClip.Mpv;

// One worker owns native calls and teardown. UI reads a coalesced immutable
// snapshot and requests transport changes, never native handles.
internal sealed class MpvMontagePreview
{
    internal sealed record Cursor(string Path,FileStamp Stamp,double Offset,bool Playing);
    internal sealed record View(int Index,string? Path,FileStamp Stamp,double Offset,double Position,double Total,
        bool Playing,bool Ready,bool Ended,BitmapSource? Frame,string? Error,string? AudioGraph=null,string? AudioId=null);
    private sealed record Request(long Generation,int Index,double Offset,bool Playing,bool Muted,double Volume);
    private readonly object gate=new();
    private Request request=new(0,0,0,false,false,100);
    private View view=new(-1,null,default,0,0,0,false,false,false,null,null);
    private MontageTimeline? timeline;
    private MediaSource[]? members;
    private int pendingSelection=-1;
    private bool stopped,initialPause;
    internal View Snapshot(){lock(gate)return view;}
    internal Cursor? CaptureCursor()
    {
        lock(gate)return view.Path==null?null:new(view.Path,view.Stamp,view.Offset,request.Playing);
    }
    internal void Select(int index)
    {
        lock(gate)
        {
            if(index<0||stopped)return;
            if(timeline==null){pendingSelection=index;return;}
            if(index<timeline.Count)Change(index,0,request.Playing);
        }
    }
    internal void Seek(double time)
    {
        lock(gate)if(timeline!=null&&double.IsFinite(time))
        {
            var (index,offset)=timeline.Locate(time);
            if(index>=0)Change(index,offset,time<timeline.Total&&request.Playing);
        }
    }
    internal void Toggle()
    {
        lock(gate)
        {
            if(timeline==null||stopped)return;
            if(view.Ended)
            {
                int next=view.Index+1<timeline.Count?view.Index+1:0;
                Change(next,0,true);
            }
            else request=request with{Playing=!request.Playing};
        }
    }
    internal void Pause(){lock(gate){initialPause=true;request=request with{Playing=false};}}
    internal void Mute(bool value){lock(gate)request=request with{Muted=value};}
    internal void SetVolume(double value)
    {if(double.IsFinite(value))lock(gate)request=request with{Volume=Math.Clamp(value,0,100)};}
    private void Change(int index,double offset,bool playing)
    {
        request=new(request.Generation+1,index,offset,playing,request.Muted,request.Volume);
        view=view with{Ready=false,Ended=false,Frame=null,Playing=playing,Index=index,
            Path=members?[index].Path,Stamp=members?[index].Stamp??default,Offset=offset,Position=(timeline?.Start(index)??0)+offset};
    }
    private Request Read(){lock(gate)return request;}

    internal async Task RunAsync(ProjectWorkspace workspace,Project project,Cursor? resume,CancellationToken ct,
        string? audioOutput=null,string? pcmDirectory=null)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var (clips,music)=workspace.PreviewMembers(project);
            var all=music==null?clips:[..clips,music];
            using var reservation=MediaOwnership.Current.TryAcquire(all,[])??throw new ExportException("A project member is busy.");
            var held=MediaSource.HoldVerifiedPaths(all,ct);
            using var reads=held.Reads;
            var infos=new List<MediaInfo>();
            for(int i=0;i<clips.Length;i++)
            {
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(15));
                var info=await MediaInfo.ProbeAsync(held.Paths[i],limit.Token,localOnly:true,
                    formatWhitelist:"mov,mp4,m4a,3gp,3g2,mj2,matroska,webm").ConfigureAwait(false);
                if(info.Video==null||!double.IsFinite(info.Duration)||info.Duration<=0||info.Audio.Count>16)
                    throw new ExportException("A project member has no supported video or audio layout.");
                infos.Add(info);
            }
            MediaInfo? soundtrack=null;
            if(music!=null)
            {
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(15));
                soundtrack=await MediaInfo.ProbeAsync(held.Paths[^1],limit.Token,localOnly:true,
                    formatWhitelist:EditorSound.Formats+",asf").ConfigureAwait(false);
                if(soundtrack.Audio.Count<1||soundtrack.Audio.Count>16||!double.IsFinite(soundtrack.Duration)||soundtrack.Duration<=0)
                    throw new ExportException("Choose a soundtrack with readable audio.");
            }
            var track=new MontageTimeline(infos.Select(x=>x.Duration).ToArray());
            if(!double.IsFinite(track.Total))throw new ExportException("Project duration unavailable.");
            lock(gate)
            {
                timeline=track;members=clips;
                int index=resume==null?-1:Array.FindIndex(clips,x=>
                    string.Equals(x.Path,resume.Path,StringComparison.OrdinalIgnoreCase)&&x.Stamp==resume.Stamp);
                if(pendingSelection>=0&&pendingSelection<clips.Length)Change(pendingSelection,0,false);
                else Change(Math.Max(index,0),index>=0?Math.Clamp(resume!.Offset,0,track.Duration(index)):0,index>=0&&resume!.Playing&&!initialPause);
                view=view with{Total=track.Total};
            }
            while(!ct.IsCancellationRequested)
            {
                var load=Read();
                RunMember(clips,held.Paths,infos,soundtrack,track,load,ct,audioOutput,pcmDirectory);
            }
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(Exception ex)
        {
            Log.Failure(DiagnosticCategory.Editor,"Montage preview unavailable",ex);
            lock(gate)view=view with{Error="Preview unavailable. Reopen the project or check its media.",Ready=false,Playing=false,Frame=null};
        }
        finally{lock(gate){stopped=true;view=view with{Playing=false};}}
    }

    // Original stems are mixed once. Hybrid files already contain a generated
    // default mix: use that track, not the mix plus its constituent stems.
    internal static (string Graph,string Aid) AudioPlan(MediaInfo info,bool music)
    {
        var ids=info.PlaybackMix!=null?new List<int>{1}:Enumerable.Range(1,info.Audio.Count).ToList();
        if(music)ids.Add(info.Audio.Count+1);
        return ids.Count switch
        {
            0=>("","no"),
            1=>("",ids[0].ToString(System.Globalization.CultureInfo.InvariantCulture)),
            _=>(string.Concat(ids.Select(id=>$"[aid{id}]"))+$"amix=inputs={ids.Count}:normalize=0:dropout_transition=0[ao]","auto")
        };
    }

    private void RunMember(MediaSource[] clips,string[] paths,List<MediaInfo> infos,MediaInfo? soundtrack,
        MontageTimeline track,Request load,CancellationToken ct,string? audioOutput,string? pcmDirectory)
    {
        ct.ThrowIfCancellationRequested();
        int index=load.Index;
        var options=new Dictionary<string,string>{
            ["vo"]="libmpv",["hwdec"]="no",["force-window"]="no",["vd-lavc-threads"]="4",
            ["keep-open"]="always",["loop-file"]="no",["cache"]="no",["osd-level"]="0",
            ["audio-file-auto"]="no",["sub-auto"]="no",["autoload-files"]="no",
            ["demuxer-max-bytes"]="16MiB",["demuxer-max-back-bytes"]="4MiB"};
        if(audioOutput!=null)options["ao"]=audioOutput;
        // Regression tests use mpv's PCM sink, never a physical speaker or loopback.
        if(pcmDirectory!=null)
        {
            options["ao"]="pcm";
            options["ao-pcm-file"]=Path.Combine(pcmDirectory,$"member-{index}-{load.Generation}.wav");
            options["ao-pcm-waveheader"]="yes";
        }
        using var player=new MpvPlayer(IntPtr.Zero,options);
        var slice=soundtrack==null?null:track.MusicSlice(index,soundtrack.Duration);
        var (graph,aid)=AudioPlan(infos[index],slice!=null);
        if(slice is {} music)player.SetList("audio-files",[Montage.EdlSlice(paths[^1],music.Start,music.Length)]);
        if(!player.SetProperty("lavfi-complex",graph)||!player.SetProperty("aid",aid))
            throw new ExportException("Preview audio layout is unsupported.");
        double span=track.Duration(index);
        double offset=Math.Clamp(load.Offset,0,Math.Max(0,span-.05));
        bool requestedEnd=load.Offset>=span;
        player.SetProperty("start",offset>0?Fmt.Num(offset,"0.######"):"none");
        player.SetProperty("pause",true);player.SetProperty("mute",load.Muted);player.SetProperty("volume",load.Volume);
        IntPtr context=IntPtr.Zero,raw=IntPtr.Zero,size=IntPtr.Zero,stride=IntPtr.Zero,format=IntPtr.Zero,block=IntPtr.Zero;
        try
        {
            context=player.CreateSoftwareRenderContext();
            const int width=480,height=270,rowBytes=width*4;
            raw=Marshal.AllocHGlobal(rowBytes*height+63);
            var buffer=new IntPtr((raw.ToInt64()+63)&~63L);
            size=Marshal.AllocHGlobal(8);Marshal.WriteInt32(size,width);Marshal.WriteInt32(size,4,height);
            stride=Marshal.AllocHGlobal(IntPtr.Size);Marshal.WriteIntPtr(stride,new IntPtr(rowBytes));
            format=Marshal.StringToCoTaskMemUTF8("bgr0");
            block=Marshal.AllocHGlobal(4);Marshal.WriteInt32(block,0);
            MpvRenderParam[] args=[new(12,block),new(17,size),new(18,format),new(19,stride),new(20,buffer),default];
            int ready=0,failed=0;
            player.PreviewReadyOrFailed+=(_,error)=>{if(error<0)Interlocked.Exchange(ref failed,1);else Interlocked.Exchange(ref ready,1);};
            if(player.LoadPlayback(paths[index],null,ct)==0)throw new ExportException("Preview media could not open.");
            long started=Environment.TickCount64;BitmapSource? frame=null;
            bool playing=false,muted=load.Muted,ended=false;double volume=load.Volume;
            while(!ct.IsCancellationRequested)
            {
                var now=Read();if(now.Generation!=load.Generation)return;
                if(Volatile.Read(ref failed)!=0)throw new ExportException("Preview decoder failed.");
                bool loaded=Volatile.Read(ref ready)!=0;
                bool update=(mpv_render_context_update(context)&1)!=0;
                if(loaded&&(update||frame==null))
                {
                    int result=mpv_render_context_render(context,args);
                    if(result<0)throw new ExportException("Preview rendering failed.");
                    frame=BitmapSource.Create(width,height,96,96,PixelFormats.Bgr32,null,buffer,rowBytes*height,rowBytes);
                    frame.Freeze();
                }
                if(frame==null&&Environment.TickCount64-started>10000)throw new TimeoutException("Preview did not render.");
                if(frame!=null)
                {
                    double pos=player.GetDouble("time-pos")??offset;
                    if(!double.IsFinite(pos))pos=offset;
                    pos=Math.Clamp(pos,0,span);
                    bool eof=requestedEnd||player.GetString("eof-reached")=="yes";
                    lock(gate)
                    {
                        if(request.Generation!=load.Generation)return;
                        if(eof&&!ended)
                        {
                            if(request.Playing&&index+1<track.Count)
                            {Change(index+1,0,true);return;}
                            request=request with{Playing=false};ended=true;
                        }
                        view=new(index,clips[index].Path,clips[index].Stamp,ended?span:pos,
                            track.Start(index)+(ended?span:pos),track.Total,request.Playing,true,ended,frame,null,graph,aid);
                        now=request;
                    }
                    if(now.Muted!=muted){player.SetProperty("mute",now.Muted);muted=now.Muted;}
                    if(now.Volume!=volume){player.SetProperty("volume",now.Volume);volume=now.Volume;}
                    if(now.Playing!=playing){player.SetProperty("pause",!now.Playing);playing=now.Playing;}
                }
                if(ct.WaitHandle.WaitOne(33))break;
            }
        }
        finally
        {
            if(context!=IntPtr.Zero)mpv_render_context_free(context);
            if(raw!=IntPtr.Zero)Marshal.FreeHGlobal(raw);
            if(size!=IntPtr.Zero)Marshal.FreeHGlobal(size);
            if(stride!=IntPtr.Zero)Marshal.FreeHGlobal(stride);
            if(format!=IntPtr.Zero)Marshal.FreeCoTaskMem(format);
            if(block!=IntPtr.Zero)Marshal.FreeHGlobal(block);
        }
    }
}
