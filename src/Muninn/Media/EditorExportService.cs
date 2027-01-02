using Muninn.Gallery;

namespace Muninn.Media;

// Job-local export choice, deliberately not part of the saved edit/bridge schema.
internal sealed record ExportSizeChoice(double? LimitMB,bool Adaptive)
{
    internal bool Valid=>LimitMB is double mb?TargetSizeExport.IsValidLimit(mb):!Adaptive;
}
internal sealed record EditTrack(int Index, double Gain);
internal sealed record EditCrop(int X, int Y, int W, int H);
internal sealed record EditSelection(MediaRange[] Ranges, EditCrop? Crop, EditTrack[] Tracks, string Format, string Quality, double? SizeMB)
{
    // Native editor state only; absent from the Web bridge payload. An omitted
    // track remains omitted from playback/export, but unmute restores this gain.
    internal IReadOnlyDictionary<int, double> DisabledTrackGains { get; init; } = new Dictionary<int, double>();
    // Native output preference, not a saved draft or a browser-supplied encoder.
    internal string? NativeEncoder { get; init; }
    // Output-only native preset; not part of the saved draft or Web bridge schema.
    internal int NativeMaxShortSide { get; init; }
    internal EditorParts? NativeParts { get; init; }
    internal (int W,int H)? PreviewCanvas { get; init; }
    internal EditorSound? Sound { get; init; } // v4 singleton
    internal EditorSound[]? Sounds { get; init; } // v5 collection
    internal IReadOnlyList<EditorSound> ExternalSounds=>Sounds??(Sound is {} s?[s]:[]);
    internal bool HasSounds=>ExternalSounds.Count!=0;
    internal EditSelection WithSounds(IEnumerable<EditorSound> sounds)
    {
        var copy=sounds.ToArray();
        return this with{Sound=null,Sounds=copy.Length==0?null:copy};
    }
}
internal sealed record EditTrackInfo(int Index, string Name, int Channels)
{
    // Native-only frozen gain for a first edit without a saved draft.
    internal double InitialGain { get; init; } = 1;
}
internal sealed record EditSourceInfo(double Duration, int Width, int Height, EditTrackInfo[] Tracks)
{
    // Native source cadence; not part of the serialized Web edit contract.
    internal double FrameRate { get; init; }
    internal string SourceExtension { get; init; } = "";
    internal string SourceVideoCodec { get; init; } = "";
}

/// <summary>Presentation-independent export planning, using only authoritative source metadata.</summary>
internal static partial class EditorExportService
{
    internal static EditSourceInfo Describe(MediaInfo media, ClipDetails? recordedDefaults = null)
    {
        if (media.Video is not { Width: > 0, Height: > 0 } video || !double.IsFinite(media.Duration) || media.Duration < MediaRanges.MinLength)
            throw new ExportException("This clip has no editable video.");
        if (media.EditableAudio.Count > 64) throw new ExportException("Too many audio tracks for this editor.");
        return new(media.Duration, video.Width, video.Height,
            media.EditableAudio.Select((t,i) => new EditTrackInfo(t.Index, t.DisplayName, t.Channels)
            {
                InitialGain = recordedDefaults == null ? 1 :
                    (Muninn.Recording.RecordingAudioMix.ForStream(recordedDefaults,t,i) ?? 100)/100d
            }).ToArray()) { FrameRate = video.Fps,SourceExtension=Path.GetExtension(media.Path).ToLowerInvariant(),SourceVideoCodec=video.Codec };
    }

    internal static MediaInfo DescribeShared(Muninn.Recording.SharedReplayManifest manifest, string path,
        string[] paths, IReadOnlyList<MediaInfo> infos)
    {
        // Use the actual materializer's canvas/stream validation rather than
        // independently inventing geometry and timing for a virtual clip.
        var normalized = Muninn.Recording.SharedReplayExporter.Build(manifest, paths, infos, "inspect.mkv", "libx264", "inspect.txt");
        var first = infos[0];
        var v = first.Video!;
        var result = new MediaInfo
        {
            Path = path, Duration = manifest.Duration,
            Size = paths.Zip(infos).DistinctBy(x => x.First, StringComparer.OrdinalIgnoreCase).Sum(x => x.Second.Size),
            FormatName = $"{AppProfile.Name} shared timeline", EmbeddedCreationTime = manifest.CapturedAt,
            Video = new VideoStreamInfo
            {
                Index = v.Index, Width = normalized.Width, Height = normalized.Height, Codec = v.Codec,
                Fps = infos.Max(m => m.Video!.Fps), BitRate = v.BitRate,
                ColorSpace = v.ColorSpace, ColorRange = v.ColorRange, ColorTransfer = v.ColorTransfer
            }
        };
        result.Audio.AddRange(first.Audio);
        return result;
    }

    internal static ExportRequest RemapMaterialized(ExportRequest original, MediaInfo physical)
    {
        var expected = original.Media;
        if (physical.Video?.Width != expected.Video?.Width || physical.Video?.Height != expected.Video?.Height ||
            Math.Abs(physical.Duration - expected.Duration) > .3 ||
            physical.Audio.Count != expected.Audio.Count)
            throw new ExportException("The flattened timeline does not match the inspected source.");
        for (int i = 0; i < expected.Audio.Count; i++)
        {
            var before = expected.Audio[i];
            var after = physical.Audio[i];
            if (before.Channels != after.Channels || before.DisplayName != after.DisplayName ||
                before.IsPlaybackMix != after.IsPlaybackMix)
                throw new ExportException("Flattened audio tracks changed; reopen the source.");
        }
        var tracks = original.Tracks.Select(t =>
        {
            var before = expected.Audio.Single(a => a.Index == t.StreamIndex);
            var after = physical.Audio[before.Ordinal];
            return t with { StreamIndex = after.Index, Codec = after.Codec, Channels = after.Channels, BitRate = after.BitRate };
        }).ToArray();
        var plan = original with { Media = physical, Tracks = tracks, VideoMode = VideoMode.Encode };
        _ = ExportBuilder.BuildArgs(plan);
        return plan;
    }

    internal static Container? SourceContainer(string? extension)=>
        extension==".m4v"?Containers.Mp4 with{Extension=".m4v"}:
        Containers.Choices.FirstOrDefault(c=>c.Extension==extension);
    internal static Container OutputContainer(string format,string? sourceExtension=null)=>
        (format=="source"?SourceContainer(sourceExtension):Containers.Choices.FirstOrDefault(c=>c.Key==format))??
        throw new ExportException("Unsupported export format.");
    internal static string DefaultEncoder(Container container,string? sourceCodec=null)=>
        !container.HasVideo?"":VideoEncoders.All.FirstOrDefault(e=>e.Export&&!e.Hardware&&e.Family==sourceCodec&&container.VideoFamilies.Contains(e.Family))?.Id??
        (container.Key=="webm"?"libvpx-vp9":VideoEncoders.All.First(e=>e.Export&&!e.Hardware&&container.VideoFamilies.Contains(e.Family)).Id);
    internal static string OutputEncoder(Container container,string? requested,string? sourceCodec=null)
    {
        if(!container.HasVideo)
        {
            if(!string.IsNullOrEmpty(requested))throw new ExportException("This output has no video encoder.");
            return "";
        }
        var id=requested??DefaultEncoder(container,sourceCodec);
        if(VideoEncoders.Find(id) is not {Export:true} encoder||!container.VideoFamilies.Contains(encoder.Family))
            throw new ExportException("Choose an encoder compatible with the output format.");
        return id;
    }
    internal static bool SupportsSize(Container c)=>c.HasVideo&&!c.IsGif&&c.VideoFamilies.Length>0;
    internal static readonly IReadOnlyList<int> ResolutionPresets=Array.AsReadOnly(new[]{0,2160,1440,1080,720,480,360});
    internal static int EffectiveExportShortSide(int width,int height,EditSelection selection,bool separate=false)
    {
        int Short(EditCrop? crop)=>crop is {} c?Math.Min(c.W,c.H):Math.Min(width,height);
        if(selection.NativeParts is not {Parts.Length:>1} parts)return Short(selection.Crop);
        var (w,h)=parts.Canvas(width,height);
        int shortSide=Math.Min(w,h);
        return separate?Math.Min(shortSide,parts.Parts.Min(part=>Short(part.Crop))):shortSide;
    }

    internal static ExportRequest Plan(MediaInfo media, ClipDetails details, EditSelection selection, string destination, IReadOnlyList<(string Path,AudioStreamInfo Info)>? verifiedSounds=null,ExportSizeChoice? sizeChoice=null,bool mixAudio=true)
    {
        var source = Describe(media);
        var parts=selection.NativeParts;
        if(parts!=null&&(parts.Validate(source.Duration,source.Width,source.Height)!=null||
            !parts.Ranges.SequenceEqual(selection.Ranges)||parts.Selected.Crop!=selection.Crop))
            throw new ExportException("Invalid independent parts.");
        var ranges=parts==null?MediaRanges.Normalize(selection.Ranges,source.Duration):
            parts.Ranges.Select(r=>new MediaRange(Math.Max(0,r.Start),Math.Min(source.Duration,r.End))).ToArray();
        if (selection.Tracks.Length > source.Tracks.Length || selection.Tracks.Select(t => t.Index).Distinct().Count() != selection.Tracks.Length)
            throw new ExportException("Invalid or duplicate audio tracks.");
        var tracks = new List<TrackExport>();
        foreach (var selected in selection.Tracks)
        {
            var track = media.EditableAudio.SingleOrDefault(t => t.Index == selected.Index);
            if (track == null || !double.IsFinite(selected.Gain) || selected.Gain < 0 || selected.Gain > 2)
                throw new ExportException("Invalid audio track or gain.");
            tracks.Add(new(track.Index, track.Codec, track.Channels, track.BitRate, track.DisplayName, selected.Gain));
        }
        if(selection.HasSounds)
        {
            var sounds=selection.ExternalSounds;
            if(selection.NativeParts==null||!EditorSound.ValidCollection(sounds,source.Duration)||verifiedSounds?.Count!=sounds.Count)
                throw new ExportException("Added sound requires verified audio sources and native parts.");
            TrackExport Piece(int i)
            {
                var sound=sounds[i];var verified=verifiedSounds![i];
                if(verified.Info.Index!=sound.StreamIndex)throw new ExportException("Added sound stream changed.");
                return new TrackExport(sound.StreamIndex,verified.Info.Codec,verified.Info.Channels,verified.Info.BitRate,
                    Path.GetFileNameWithoutExtension(sound.Source.Path),sound.Gain)
                    {SoundPath=verified.Path,Offset=sound.Offset,TrimStart=sound.TrimStart,TrimLength=sound.TrimLength};
            }
            foreach(var lane in EditorSound.Lanes(sounds))
                foreach(var group in lane.GroupBy(i=>sounds[i].Gain))
                {
                    var pieces=group.Select(Piece).ToArray(); // verify muted pieces too
                    var audible=pieces.Where((_,k)=>!sounds[group.ElementAt(k)].Muted).ToArray();
                    if(audible.Length>0)tracks.Add(audible[0] with{Joined=audible.Length>1?audible[1..]:null});
                }
        }
        (int X, int Y, int W, int H)? crop = null;
        if (selection.Crop is { } c)
        {
            if (c.X < 0 || c.Y < 0 || c.W < 2 || c.H < 2 || (long)c.X + c.W > source.Width ||
                (long)c.Y + c.H > source.Height || ((c.X | c.Y | c.W | c.H) & 1) != 0)
                throw new ExportException("Crop must use even coordinates and dimensions within the source.");
            crop = (c.X, c.Y, c.W, c.H);
        }
        var container=OutputContainer(selection.Format,source.SourceExtension);
        int maxShort=selection.NativeMaxShortSide;
        if(!ResolutionPresets.Contains(maxShort)||(maxShort>0&&(!container.HasVideo&&!container.IsGif||
            maxShort>EffectiveExportShortSide(source.Width,source.Height,selection))))
            throw new ExportException("Choose a resolution no larger than the edited clip.");
        string encoder=OutputEncoder(container,selection.NativeEncoder,selection.Format=="source"?source.SourceVideoCodec:null);
        if(container.IsAudioOnly&&tracks.Count==0)throw new ExportException("Enable an audio track for audio-only export.");
        if (selection.Quality is not ("high" or "good" or "small" or "best" or "size"))
            throw new ExportException("Unsupported export quality.");
        if ((selection.Quality == "size") != selection.SizeMB.HasValue ||
            selection.SizeMB is double mb && (!double.IsFinite(mb) || mb < 0.5 || mb > TargetSizeExport.MaximumMB))
            throw new ExportException("Choose a valid target size (0.5 to 4000 MB).");
        if(sizeChoice is {Valid:false})throw new ExportException("Choose a positive one-time size up to 4000 MB.");
        var cap=sizeChoice==null?selection.SizeMB:sizeChoice.LimitMB;
        EditorParts? framed = null;
        if (!container.IsAudioOnly && parts != null && parts.Parts.Any(p => p.Framing != null))
        {
            var canvas = parts.Canvas(source.Width,source.Height);
            if (parts.Parts.Any(p => FrameFilters.Zoom(p,source.Width,source.Height,canvas,0).Length > 0))
                framed = parts;
        }
        var request = new ExportRequest
        {
            Media = media, OutputPath = destination, Container = container,
            Start = ranges.Min(r=>r.Start), End = ranges.Max(r=>r.End), Ranges = ranges.Length > 1 ? ranges : null,
            FramedParts = framed,
            OrderedPartCrops = parts!=null&&ranges.Length>1?parts.Parts.Select(p=>p.Crop).ToArray():null,
            Crop = parts!=null&&ranges.Length>1?null:crop, Tracks = tracks.ToArray(), MergeAudio = tracks.Count > 1 && (mixAudio || container.SingleAudioTrack), VideoMode = VideoMode.Encode,
            EncoderId = encoder, Quality = selection.Quality == "size" ? "high" : selection.Quality,
            MaxShortSide = maxShort, ForceAudioEncode = true, CaptureTime = details.CapturedAt, ClipTitle = details.Title
        };
        if (cap is double limit) request = TargetSizeExport.Plan(request, limit, adaptive:sizeChoice?.Adaptive==true);
        _ = ExportBuilder.BuildArgs(request);
        return request;
    }
}
