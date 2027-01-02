using Muninn.Library;

namespace Muninn.Media;

/// <summary>One explicitly selected, identity-pinned local audio file. Placement and trim are in source seconds.</summary>
internal sealed record EditorSound(MediaSource Source,int StreamIndex,double SourceDuration,double Offset,double TrimStart,double TrimLength,double Gain)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Muted { get; init; }
    /// <summary>Pieces cut from one added sound share this and so one timeline row and one exported track.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? Lane { get; init; }
    internal const int MaxCount=8,MaxPieces=32;
    internal static bool ValidCollection(IReadOnlyList<EditorSound> sounds,double duration=double.PositiveInfinity)=>
        sounds.Count<=MaxPieces&&sounds.All(s=>s!=null&&s.Valid(duration))&&Lanes(sounds).Length<=MaxCount;
    /// <summary>Indices of the pieces on each timeline row, in the order the rows first appear.</summary>
    internal static int[][] Lanes(IReadOnlyList<EditorSound> sounds)=>
        sounds.Select((s,i)=>(Key:(object?)s?.Lane??i,Index:i)).GroupBy(x=>x.Key,x=>x.Index).Select(g=>g.ToArray()).ToArray();
    /// <summary>
    /// The same sound kept inside a clip of this length, so the timeline shows exactly what plays. Overhang is
    /// trimmed off (what is heard doesn't change). A block with less than half a second left inside could not be
    /// grabbed, so it is moved back in instead.
    /// </summary>
    internal EditorSound Fit(double clipDuration)
    {
        if(!double.IsFinite(clipDuration)||clipDuration<MinTrim||!double.IsFinite(Offset)||!double.IsFinite(TrimLength)||TrimLength<=0)return this;
        double head=Math.Max(0,-Offset),tail=Math.Max(0,Offset+TrimLength-clipDuration);
        if(head<.000001&&tail<.000001)return this;
        double inside=TrimLength-head-tail;
        if(inside>=Math.Min(.5,Math.Min(TrimLength,clipDuration))-.000001)
            return this with{Offset=Math.Max(0,Offset),TrimStart=TrimStart+head,TrimLength=inside};
        double length=Math.Min(TrimLength,clipDuration);
        return this with{Offset=Math.Clamp(Offset,0,clipDuration-length),TrimLength=length};
    }
    internal const string Formats="wav,flac,mp3,ogg,mov,mp4,m4a,3gp,3g2,mj2,aac,matroska,webm";
    internal static bool IsVideoFile(string path)=>Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".mkv" or ".mov" or ".webm";
    internal const double MaxDuration=3600,MinTrim=.02;
    internal static bool AllowedFile(string path)=>IsVideoFile(path)||Path.GetExtension(path).ToLowerInvariant() is ".wav" or ".flac" or ".mp3" or ".ogg" or ".opus" or ".m4a" or ".aac";
    internal bool Valid(double clipDuration=double.PositiveInfinity)
    {
        try
        {
            return Source is {Stamp.Identity:not null,Path:not null}&&Source.Path.Length<=2048&&Path.IsPathFullyQualified(Source.Path)&&
                string.Equals(Path.GetFullPath(Source.Path),Source.Path,StringComparison.OrdinalIgnoreCase)&&AllowedFile(Source.Path)&&
                StreamIndex>=0&&double.IsFinite(SourceDuration)&&SourceDuration>=MinTrim&&SourceDuration<=MaxDuration&&
                double.IsFinite(Offset)&&Math.Abs(Offset)<=MaxDuration&&Offset<clipDuration&&Offset+TrimLength>0&&
                (!double.IsFinite(clipDuration)||clipDuration<=MaxDuration)&&double.IsFinite(TrimStart)&&TrimStart>=0&&
                double.IsFinite(TrimLength)&&TrimLength>=MinTrim&&TrimStart+TrimLength<=SourceDuration+.000001&&
                double.IsFinite(Gain)&&Gain>=0&&Gain<=2;
        }
        catch(ArgumentException){return false;}
    }
    internal bool SamePlacement(EditorSound? other)=>other!=null&&(this with{Gain=1})==(other with{Gain=1});
    internal static async Task<EditorSound> ImportAsync(string path,double offset,double clipDuration,CancellationToken ct)
    {
        if(!AllowedFile(path)||!double.IsFinite(clipDuration)||clipDuration<MinTrim||clipDuration>MaxDuration)
            throw new ExportException("Choose a supported local audio or video file for a clip up to one hour.");
        var source=MediaSource.Capture(path);
        var pinned=MediaSource.HoldVerifiedPaths([source],ct);
        using var reads=pinned.Reads;
        var info=await MediaInfo.ProbeAsync(pinned.Paths[0],ct,localOnly:true,formatWhitelist:Formats);
        if(info.Audio.Count==0||!IsVideoFile(source.Path)&&(info.Video!=null||info.Audio.Count!=1))
            throw new ExportException("Choose an audio file or a supported video containing audio.");
        var sound=new EditorSound(source,info.Audio[0].Index,info.Duration,Math.Clamp(offset,0,Math.Max(0,clipDuration-MinTrim)),0,info.Duration,1);
        sound=sound.Fit(clipDuration);
        if(!sound.Valid(clipDuration))throw new ExportException("The audio duration or source identity is unavailable.");
        return sound;
    }
    internal async Task<AudioStreamInfo> VerifyAsync(string stablePath,double clipDuration,CancellationToken ct)
    {
        if(!Valid(clipDuration))throw new ExportException("Invalid added sound placement, trim or gain.");
        var info=await MediaInfo.ProbeAsync(stablePath,ct,localOnly:true,formatWhitelist:Formats);
        if(info.Audio.Count==0||!IsVideoFile(Source.Path)&&(info.Video!=null||info.Audio.Count!=1)||
            info.Audio[0].Index!=StreamIndex||Math.Abs(info.Duration-SourceDuration)>.02)
            throw new ExportException("The added sound no longer matches the selected source.");
        return info.Audio[0];
    }
    // Bound the compressed preview by worst-case audible float PCM plus block overhead
    // and a conservative silence allowance. A full-hour short effect no longer
    // requires reserving a full-hour uncompressed stereo file.
    internal static long PreviewBudget(IReadOnlyList<EditorSound> sounds,double duration)
    {
        if(!double.IsFinite(duration)||duration<=0||duration>MaxDuration||!ValidCollection(sounds,duration))
            throw new ExportException("Invalid sound preview budget.");
        // One stereo bus is written, not one file per source. Overlapping
        // audible intervals need storage only once; gaps retain the silence allowance.
        double active=0,coveredEnd=0;
        foreach(var interval in sounds.Where(s=>!s.Muted&&s.Gain>0)
            .Select(s=>(Start:Math.Max(0,s.Offset),End:Math.Min(duration,s.Offset+s.TrimLength)))
            .OrderBy(s=>s.Start))
        {
            active+=Math.Max(0,interval.End-Math.Max(interval.Start,coveredEnd));
            coveredEnd=Math.Max(coveredEnd,interval.End);
        }
        return checked((long)Math.Ceiling(active*384000*1.25+duration*4096+1024*1024));
    }

    // No adelay allocation proportional to a long placement offset. Use an explicit
    // finite silence prefix and concatenate the trimmed, source-aligned audio.
    private static void PreviewPlacement(List<string> graph,EditorSound s,int i,double duration)
    {
        const int rate=48000;
        long count=(long)Math.Round(duration*rate),shift=(long)Math.Round(s.Offset*rate);
        long delay=Math.Max(0,shift),first=(long)Math.Round(s.TrimStart*rate)+Math.Max(0,-shift),
            end=(long)Math.Round((s.TrimStart+s.TrimLength)*rate);
        string silence(long n)=>$"anullsrc=r={rate}:cl=stereo,atrim=end_sample={n},aformat=sample_fmts=fltp";
        if(s.Muted||s.Gain==0||delay>=count||first>=end){graph.Add(silence(count)+$"[s{i}]");return;}
        string audio=$"[{i}:{s.StreamIndex}]aformat=sample_fmts=fltp:sample_rates={rate}:channel_layouts=stereo,"+
            $"atrim=start_sample={first}:end_sample={Math.Min(end,first+count-delay)},asetpts=PTS-STARTPTS,volume={Fmt.Num(s.Gain,"0.######")}";
        if(delay>0)
        {
            graph.Add(silence(delay)+$"[pre{i}]");
            graph.Add(audio+$"[snd{i}]");
            audio=$"[pre{i}][snd{i}]concat=n=2:v=0:a=1";
        }
        graph.Add(audio+$",apad=whole_len={count},atrim=end_sample={count},asetpts=N/SR/TB[s{i}]");
    }

    // Float PCM retains sums above unity until the existing playback mixer limiter.
    // Every source remains pinned during probe and decode. No silent partial success.
    internal static async Task RenderMixAsync(IReadOnlyList<EditorSound> sounds,double duration,string output,CancellationToken ct,bool compressed=false,long? budget=null)
    {
        if(sounds.Count==0||!ValidCollection(sounds,duration)||Deps.FFmpeg==null)
            throw new ExportException("Invalid added sound collection.");
        var pinned=MediaSource.HoldVerifiedPaths(sounds.Select(s=>s.Source).ToArray(),ct);
        using var reads=pinned.Reads;
        var args=new List<string>{"-hide_banner","-nostdin","-y","-v","error","-filter_complex_threads","2"};
        var graph=new List<string>();
        for(int i=0;i<sounds.Count;i++)
        {
            var s=sounds[i];
            await s.VerifyAsync(pinned.Paths[i],duration,ct);
            args.AddRange(["-protocol_whitelist","file","-format_whitelist",Formats,"-i",pinned.Paths[i]]);
            if(compressed)PreviewPlacement(graph,s,i,duration);
            else graph.Add(AddedSound.TrimmedPlacement($"[{i}:{s.StreamIndex}]",s.Offset,0,duration,s.TrimStart,s.TrimLength)+
                $",volume={Fmt.Num(s.Muted?0:s.Gain,"0.######")}[s{i}]");
        }
        string labels=string.Concat(Enumerable.Range(0,sounds.Count).Select(i=>$"[s{i}]"));
        graph.Add(labels+$"amix=inputs={sounds.Count}:normalize=0:duration=longest:dropout_transition=0[mix]");
        args.AddRange(["-filter_complex",string.Join(";",graph),"-map","[mix]"]);
        if(compressed)args.AddRange(["-c:a","wavpack","-sample_fmt","fltp","-f","wv","-fs",(budget??PreviewBudget(sounds,duration)).ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        else args.AddRange(["-c:a","pcm_f32le","-f","wav"]);
        args.Add(output);
        var (code,_,err)=await Proc.RunAsync(Deps.FFmpeg,args,ct);
        if(code!=0)throw new ExportException("Added sound mix could not be decoded: "+err.Trim());
        if(compressed)
        {
            var actual=await MediaInfo.ProbeAsync(output,ct,localOnly:true,formatWhitelist:"wv");
            if(actual.Audio.Count!=1||Math.Abs(actual.Duration-duration)>.025||new FileInfo(output).Length>(budget??PreviewBudget(sounds,duration)))
                throw new ExportException("Added sound preview exceeded its storage budget or was incomplete.");
        }
    }

    // Legacy v4 singleton gain remains live in mpv. Stage its unscaled float
    // signal exactly once, so gain edits reuse the file and never double-apply gain.
    // Modern v5 collections bake their individual gains into a single float bus.
    internal static async Task<MediaStaging> PreparePreviewAsync(EditSelection selection,double duration,string directory,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(!selection.HasSounds||!ValidCollection(selection.ExternalSounds,duration))
            throw new ExportException("Invalid added sound preview.");
        IReadOnlyList<EditorSound> sources=selection.Sounds==null?
            [selection.Sound! with{Gain=1}]:selection.ExternalSounds;
        long budget=PreviewBudget(sources,duration);
        MediaProcessing.RequireSafeDirectory(directory);Directory.CreateDirectory(directory);
        MediaProcessing.CheckFreeSpace(directory,budget);
        var stage=MediaStaging.Reserve(directory,".wv");
        try
        {
            using(stage.HoldForExternalWrite())
                await RenderMixAsync(sources,duration,stage.Path,ct,compressed:true,budget:budget);
            stage.ReadCompletedStamp();
            ct.ThrowIfCancellationRequested();
            return stage;
        }
        catch
        {
            stage.Dispose();
            throw;
        }
    }
}
