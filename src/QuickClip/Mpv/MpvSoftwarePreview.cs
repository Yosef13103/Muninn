using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickClip.Web;
using static QuickClip.Mpv.MpvNative;

namespace QuickClip.Mpv;

/// <summary>Small, muted libmpv video surface composited by WPF, not a child HWND.
/// All rendering and native teardown run on one worker. The verified source
/// lease survives loops and is released only after the decoder is destroyed.</summary>
internal static class MpvSoftwarePreview
{
    internal const int Width=320, Height=180, Stride=Width*4;
    internal const int FrameIntervalMs=67;
    // fullClip is the explicit play-only preview: the whole file once, with its
    // default audio track. Hover stays muted and looping.
    internal static void Run(PlaybackSource source,Action<BitmapSource> publish,CancellationToken token,Action<double>? observePosition=null,bool fullClip=false,MpvRetainedControls? controls=null,Action? validate=null)
    {
        using var reads=source.Reads;
        if(source.Input==null)return;
        token.ThrowIfCancellationRequested();
        var options=new Dictionary<string,string>{
            ["vo"]="libmpv",["hwdec"]="no",["force-window"]="no",["aid"]="no",["mute"]="yes",
            // Hover renders only 320x180 at 15 fps. Bound decoder frame/thread buffers
            // without changing the hardware-decoded Editor playback configuration.
            ["vd-lavc-threads"]="4",
            ["loop-file"]="inf",["keep-open"]="always",["demuxer-max-bytes"]="8MiB",
            ["demuxer-max-back-bytes"]="4MiB",["cache"]="no",["osd-level"]="0"};
        if(fullClip){options["aid"]="auto";options["mute"]="no";options["loop-file"]="no";}
        using var player=new MpvPlayer(IntPtr.Zero,options);
        // Legacy ordinary-file hover previews repeat only the initial five
        // seconds. Shared EDL playback retains full logical-clip looping.
        if(!fullClip&&!source.Input.StartsWith("edl://",StringComparison.OrdinalIgnoreCase))
        {
            player.SetProperty("ab-loop-a",0d);
            player.SetProperty("ab-loop-b",5d);
        }
        int width=controls==null?Width:960,height=controls==null?Height:540,strideBytes=width*4;
        long lastValidation=0;
        IntPtr context=IntPtr.Zero, raw=IntPtr.Zero,size=IntPtr.Zero,stride=IntPtr.Zero,format=IntPtr.Zero,block=IntPtr.Zero;
        try
        {
            context=player.CreateSoftwareRenderContext();
            raw=Marshal.AllocHGlobal(strideBytes*height+63);
            var buffer=new IntPtr((raw.ToInt64()+63)&~63L);
            size=Marshal.AllocHGlobal(8);Marshal.WriteInt32(size,width);Marshal.WriteInt32(size,4,height);
            stride=Marshal.AllocHGlobal(IntPtr.Size);Marshal.WriteIntPtr(stride,new IntPtr(strideBytes));
            format=Marshal.StringToCoTaskMemUTF8("bgr0");
            block=Marshal.AllocHGlobal(4);Marshal.WriteInt32(block,0);
            // render.h: BLOCK_FOR_TARGET_TIME=12, SW_SIZE=17, SW_FORMAT=18,
            // SW_STRIDE=19 (size_t*), SW_POINTER=20 (pixel buffer itself).
            MpvRenderParam[] args=[new(12,block),new(17,size),new(18,format),new(19,stride),new(20,buffer),default];
            if(observePosition!=null)
                player.PlaybackPropertyChanged+=(_,name,value)=>{if(name=="time-pos"&&value is double pos&&double.IsFinite(pos))observePosition(pos);};
            int ready=0,failed=0;
            player.PreviewReadyOrFailed+=(_,error)=>{if(error<0)Interlocked.Exchange(ref failed,1);else Interlocked.Exchange(ref ready,1);};
            if(player.LoadPlayback(source.Input,null,token)==0)throw new InvalidOperationException("Hover media open failed.");
            controls?.Pump(player,false); // apply initial volume/mute before starting audio
            player.SetProperty("pause",false);
            long started=Environment.TickCount64;bool published=false;
            while(!token.IsCancellationRequested)
            {
                if(Volatile.Read(ref failed)!=0)throw new InvalidOperationException("Media decoder failed.");
                if(validate!=null&&Environment.TickCount64-lastValidation>=1000)
                {validate();lastValidation=Environment.TickCount64;}
                controls?.Pump(player,Volatile.Read(ref ready)!=0);
                // Pull at most 15 frames/sec. mpv remains the authoritative decoder.
                // Without advanced-control, no callback or synchronous UI wait is needed.
                if((mpv_render_context_update(context)&1)!=0)
                {
                    int result=mpv_render_context_render(context,args);
                    if(result<0)throw new InvalidOperationException("Hover render failed: "+ErrorString(result));
                    if(Volatile.Read(ref ready)!=0)
                    {
                        var frame=BitmapSource.Create(width,height,96,96,PixelFormats.Bgr32,null,buffer,strideBytes*height,strideBytes);
                        frame.Freeze();token.ThrowIfCancellationRequested();publish(frame);published=true;
                    }
                }
                if(!published&&Environment.TickCount64-started>8000)throw new TimeoutException("Hover decoder did not render.");
                if(token.WaitHandle.WaitOne(controls==null?FrameIntervalMs:33))break;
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
