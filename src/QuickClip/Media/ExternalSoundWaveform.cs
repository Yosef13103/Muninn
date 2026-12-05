using System.Diagnostics;

namespace QuickClip.Media;

/// <summary>Bounded source-time envelope for explicitly imported audio; no shared cache or scratch PCM.</summary>
internal static class ExternalSoundWaveform
{
    internal const int PeaksPerSecond=50,SampleRate=16000,SamplesPerPeak=SampleRate/PeaksPerSecond;
    internal static EditorSound Key(EditorSound sound)=>sound with{Offset=0,TrimStart=0,TrimLength=sound.SourceDuration,Gain=1,Muted=false};
    internal static async Task<float[]> ExtractAsync(EditorSound sound,CancellationToken ct)
    {
        sound=Key(sound);
        if(!sound.Valid()||Deps.FFmpeg==null)throw new ExportException("Added sound waveform unavailable.");
        var pin=MediaSource.HoldVerifiedPaths([sound.Source],ct);
        using var reads=pin.Reads;
        await sound.VerifyAsync(pin.Paths[0],sound.SourceDuration,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var peaks=new float[(int)Math.Ceiling(sound.SourceDuration*PeaksPerSecond)];
        using var p=Process.Start(Proc.StartInfo(Deps.FFmpeg,["-hide_banner","-nostdin","-v","error","-protocol_whitelist","file",
            "-format_whitelist",EditorSound.Formats,"-threads","2","-i",pin.Paths[0],"-map",$"0:{sound.StreamIndex}",
            "-t",Fmt.Num(sound.SourceDuration,"0.######"),"-ac","2","-ar",SampleRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-c:a","pcm_s16le","-f","s16le","pipe:1"]))??throw new ExportException("Could not decode sound waveform.");
        using var owned=LiveOwnedProcesses.Track(p);
        using var cancel=ct.Register(()=>Proc.KillQuietly(p));
        var errors=p.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            var buffer=new byte[32768];int carry=-1,peak=0,inPeak=0,index=0;
            while(true)
            {
                int count=await p.StandardOutput.BaseStream.ReadAsync(buffer,ct).ConfigureAwait(false);
                if(count==0)break;
                for(int i=0;i<count;i++)
                {
                    if(carry<0){carry=buffer[i];continue;}
                    peak=Math.Max(peak,Math.Abs((int)(short)(carry|(buffer[i]<<8))));carry=-1;
                    if(++inPeak==SamplesPerPeak*2)
                    {
                        if(index<peaks.Length)peaks[index++]=peak/32768f;
                        peak=0;inPeak=0;
                    }
                }
            }
            await p.WaitForExitAsync(ct).ConfigureAwait(false);await errors.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if(p.ExitCode!=0||index==0&&inPeak==0)throw new ExportException("Could not decode sound waveform.");
            if(inPeak>0&&index<peaks.Length)peaks[index]=peak/32768f;
            return peaks;
        }
        finally
        {
            if(!p.HasExited)Proc.KillQuietly(p);
            await p.WaitForExitAsync().ConfigureAwait(false);
            await errors.ConfigureAwait(false);
        }
    }
    internal static float Peak(float[] peaks,double from,double to)
    {
        int first=Math.Clamp((int)Math.Floor(from*PeaksPerSecond),0,peaks.Length);
        int end=Math.Clamp((int)Math.Ceiling(to*PeaksPerSecond),first,peaks.Length);
        float value=0;for(int i=first;i<end;i++)value=Math.Max(value,peaks[i]);return value;
    }
}
