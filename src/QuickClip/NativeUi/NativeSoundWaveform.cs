using System.IO;
using QuickClip.Shell;

namespace QuickClip.NativeUi;

// One selected sound at a time. The caller owns the UI thread and admission.
// The existing bounded decoder supplies canonical PCM, never playback.
internal sealed class NativeSoundWaveform(Func<string,CancellationToken,Task<byte[]?>> decode,Action changed)
{
    internal enum State { Default, NotOpened, Reading, Ready, Failed }
    internal State Status { get; private set; }
    internal byte[]? Wave { get; private set; }
    private string? selection;
    private Identity? identity;
    private CancellationTokenSource? pending;
    private int generation;
    private sealed record Identity(string Path,long Length,DateTime Modified);
    private static Identity? ReadIdentity(string path)
    {
        if(!ClipSoundCustom.Supports(path))return null;
        try
        {
            var f=new FileInfo(path);
            return f.Exists&&f.Length is >0 and <=ClipSoundCustom.MaxFileBytes
                ?new(f.FullName,f.Length,f.LastWriteTimeUtc):null;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return null;}
    }

    internal void Stop()
    {
        generation++;
        var old=pending;pending=null;old?.Cancel();
        selection=null;identity=null;Wave=null;Status=State.Default;
    }

    internal async Task RefreshAsync(string? path,bool allowed,Func<bool> stillCurrent)
    {
        if(string.IsNullOrWhiteSpace(path)||!allowed)
        {
            var state=string.IsNullOrWhiteSpace(path)?State.Default:State.NotOpened;
            if(Status==state&&Wave==null&&pending==null)return;
            Stop();Status=state;changed();return;
        }
        var current=ReadIdentity(path);
        if(string.Equals(path,selection,StringComparison.OrdinalIgnoreCase)&&current==identity&&Status is State.Reading or State.Ready or State.Failed)return;
        Stop();selection=path;identity=current;
        if(current==null){Status=State.Failed;changed();return;}
        var tokenSource=new CancellationTokenSource();pending=tokenSource;int id=generation;
        Status=State.Reading;changed();
        try
        {
            var result=await decode(current.Path,tokenSource.Token);
            if(id!=generation||tokenSource.IsCancellationRequested)return;
            if(!stillCurrent()){Stop();Status=State.NotOpened;changed();return;}
            // Recheck identity after the worker completes, not merely the saved path.
            Wave=ReadIdentity(path)==current&&result is {Length:>=46}&&result.Length<=44+ClipSoundCustom.MaxPcmBytes?result:null;
            Status=Wave==null?State.Failed:State.Ready;
            changed();
        }
        catch(Exception ex)
        {
            if(id==generation&&!tokenSource.IsCancellationRequested)
            {
                if(!stillCurrent()){Stop();Status=State.NotOpened;changed();return;}
                Log.Failure(DiagnosticCategory.Settings,"Sound waveform decode failed",ex);
                Wave=null;Status=State.Failed;changed();
            }
        }
        finally
        {
            if(ReferenceEquals(pending,tokenSource))pending=null;
            tokenSource.Dispose();
        }
    }
}