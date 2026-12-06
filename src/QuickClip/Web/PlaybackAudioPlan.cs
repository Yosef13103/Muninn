using QuickClip.Media;
using QuickClip.Mpv;
using System.Globalization;

namespace QuickClip.Web;

/// <summary>Audio graph derived from the verified probe, never from browser input.</summary>
internal sealed record PlaybackAudioPlan(int[] Ids, int? MixId)
{
    internal (int Index, int Id)[] Editable { get; init; } = [];
    internal double? TimelineDurationOverride { get; init; }
    internal int Width { get; init; }
    internal int Height { get; init; }
    internal static PlaybackAudioPlan? FromMedia(MediaInfo media)
    {
        int[] ids = media.Audio.Select(a => a.Ordinal + 1).ToArray();
        int? mixId = media.PlaybackMix is { } mix ? mix.Ordinal + 1 : null;
        // FFmpeg's 64-channel merge can represent at most 32 stereo stems.
        if (ids.Length > 256 || ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Length ||
            (mixId == null && ids.Length > 32)) return null;
        return new(ids, mixId) { Editable = media.EditableAudio.Select(a => (a.Index, a.Ordinal + 1)).ToArray(), Width = media.Video?.Width ?? 0, Height = media.Video?.Height ?? 0, TimelineDurationOverride = media.TimelineDurationOverride };
    }

    private (string Complex, string Filter) Graph => MixId != null ? ("", "") : PreviewAudio.Build(Ids, _ => 1);
    // mpv returns a canonicalized filter string, not the input syntax. Retain the
    // successful definition and actual readback; never mistake a rejected command
    // for an applied gain. Avoid rebuilding the audio graph on unrelated edits.
    private IPlaybackEngine? configuredEngine;
    private string? configuredFilter, configuredReadback;

    private bool SetFilter(IPlaybackEngine engine, string filter)
    {
        if (ReferenceEquals(configuredEngine, engine) && configuredFilter == filter &&
            configuredReadback != null && engine.Get("af") == configuredReadback)
            return true;
        configuredEngine = null;
        if (!engine.Set("af", filter)) return false;
        configuredEngine = engine;
        configuredFilter = filter;
        configuredReadback = engine.Get("af");
        return true;
    }

    internal static bool RestorePosition(IPlaybackEngine engine, double seconds) =>
        engine is IPlaybackRoutingSeek verified ? verified.RestoreRoutingPosition(seconds) :
        engine.Command("seek", seconds.ToString("0.######", CultureInfo.InvariantCulture), "absolute+exact");

    // A successful command only means queued. Retry exactly once on a verified
    // settled mismatch; never retry an unobserved or rejected seek.
    internal static bool VerifyRestoredPosition(double target, double tolerance, Func<double, double?> seekAndRead)
    {
        if (!double.IsFinite(target) || target < 0 || !double.IsFinite(tolerance) || tolerance <= 0) return false;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            double? actual = seekAndRead(target);
            if (actual is not double position || !double.IsFinite(position) || position < 0) return false;
            if (Math.Abs(position - target) <= tolerance) return true;
        }
        return false;
    }

    private bool SetRouting(IPlaybackEngine engine, string complex, string filter, string? aid, bool preservePosition)
    {
        bool graphChanged = engine.Get("lavfi-complex") != complex;
        bool aidChanged = aid != null && engine.Get("aid") != aid;
        bool topologyChanged = graphChanged || aidChanged;
        // Switching from the hidden Full Mix to editable stems can leave
        // newly selected tracks at the demuxer's read-ahead position. A real
        // 18s hybrid PCM fixture jumped from 0 to 10s without an explicit seek.
        double? position = null;
        if (preservePosition && topologyChanged)
        {
            // Reject before changing tracks if there is no position to restore.
            if (!double.TryParse(engine.Get("time-pos"), NumberStyles.Float, CultureInfo.InvariantCulture, out double at) ||
                !double.IsFinite(at) || at < 0)
                return false;
            position = at;
        }
        bool resume = position.HasValue && engine.Get("pause") == "no";
        if (resume && !engine.Set("pause", "yes")) return false;
        // Clear the previous multichannel filter before changing its input
        // topology. Do not resume potentially incorrect audio on a rejection.
        if (topologyChanged && !SetFilter(engine, "")) return false;
        if (graphChanged && !engine.Set("lavfi-complex", complex)) return false;
        if (aid != null && engine.Get("aid") != aid && !engine.Set("aid", aid)) return false;
        if (!SetFilter(engine, filter)) return false;
        if (position.HasValue && !RestorePosition(engine, position.Value))
            return false;
        return !resume || engine.Set("pause", "no");
    }

    internal bool Configure(IPlaybackEngine engine, bool preservePosition = false)
    {
        var (complex, filter) = Graph;
        // libmpv may accept aid=1 after clearing a live complex graph while
        // reporting aid=no and producing no audio. On live hybrid restores
        // route only the original mix through an explicit single-input graph.
        // Fresh Watch opens still use the ordinary aid selection.
        if (preservePosition && MixId is int originalMix && !string.IsNullOrEmpty(engine.Get("lavfi-complex")))
            complex = $"[aid{originalMix}]anull[ao]";
        string? aid = complex.Length > 0 ? null : MixId is int mix ? mix.ToString(CultureInfo.InvariantCulture) :
            Ids.Length == 0 ? "no" : Ids[0].ToString(CultureInfo.InvariantCulture);
        return SetRouting(engine, complex, filter, aid, preservePosition);
    }

    internal bool ConfigureEdited(IPlaybackEngine engine, IReadOnlyList<EditTrack> tracks,int? soundId=null,double soundGain=1,bool soundIsMix=false)
    {
        if (Editable.Length > 32 || tracks.Select(t => t.Index).Distinct().Count() != tracks.Count ||
            tracks.Any(t => !Editable.Any(a => a.Index == t.Index) || !double.IsFinite(t.Gain) || t.Gain < 0 || t.Gain > 2))
            throw new BridgeException(BridgeError.InvalidParams("Invalid preview audio tracks."));
        if(soundId is int added)
        {
            if(added<=0||Ids.Contains(added)||!double.IsFinite(soundGain)||soundGain<0||soundGain>2)
                throw new BridgeException(BridgeError.InvalidParams("Invalid external audio routing."));
            var stems=Editable.Where(a=>tracks.Any(t=>t.Index==a.Index))
                .Select(a=>(Id:a.Id,Gain:tracks.Single(t=>t.Index==a.Index).Gain)).Append((Id:added,Gain:soundGain)).ToArray();
            string soundComplex;
            if(stems.Length==1)soundComplex=$"[aid{added}]volume={Fmt.Num(soundGain,"0.######")}"+
                (soundIsMix?",alimiter=limit=0.95:attack=5:release=100:level=0:latency=1":"")+"[ao]";
            else
            {
                var filters=stems.Select((t,i)=>$"[aid{t.Id}]aformat=sample_fmts=fltp:sample_rates=48000:channel_layouts=stereo,volume={Fmt.Num(t.Gain,"0.######")}[as{i}]");
                soundComplex=string.Join(";",filters)+";"+string.Concat(Enumerable.Range(0,stems.Length).Select(i=>$"[as{i}]"))+
                    string.Format(CultureInfo.InvariantCulture,ExportBuilder.SafeMixFilter,stems.Length)+"[ao]";
            }
            return SetRouting(engine,soundComplex,"",null,preservePosition:true);
        }
        // Keep the same stem graph during gain changes, including muted stems.
        int[] ids = Editable.Select(a => a.Id).ToArray();
        var (complex, filter) = PreviewAudio.Build(ids, i => tracks.SingleOrDefault(t => t.Index == Editable[i].Index)?.Gain ?? 0, limitMix: tracks.Count > 1);
        string? aid = ids.Length > 1 ? null : ids.Length == 0 ? "no" : ids[0].ToString(CultureInfo.InvariantCulture);
        // Replacing af is the authoritative update, including after seeks and
        // reinitialization. af-command can fail before a graph is instantiated;
        // even a successful command does not update its persisted definition.
        return SetRouting(engine, complex, filter, aid, preservePosition: true);
    }

    internal bool Matches(IPlaybackEngine engine)
    {
        if (!int.TryParse(engine.Get("track-list/count"), NumberStyles.None, CultureInfo.InvariantCulture, out int count)
            || count < 0 || count > 256) return false;
        var actual = new List<int>();
        for (int i = 0; i < count; i++)
        {
            if (engine.Get($"track-list/{i}/type") != "audio") continue;
            if (!int.TryParse(engine.Get($"track-list/{i}/id"), NumberStyles.None, CultureInfo.InvariantCulture, out int id))
                return false;
            actual.Add(id);
        }
        if (!actual.SequenceEqual(Ids)) return false;
        if (MixId is int mix) return engine.Get("aid") == mix.ToString(CultureInfo.InvariantCulture);
        return Ids.Length <= 1 || !string.IsNullOrEmpty(engine.Get("lavfi-complex"));
    }
}
