using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;

namespace QuickClip.Recording;

internal static class ReplayOverlap
{
    internal const int DefaultLimitSeconds = 600;
    internal const int MaxClips = 128;
    internal const int MaxSourcePackets = 1_000_000;
    internal const string SourcePacketLimitMessage =
        "The selected clips exceed the 1,000,000 source packet limit, including partial overlap. Select fewer or shorter clips.";

    internal sealed record Candidate(LibraryIndex.GalleryRow Row, MediaSource Media, SharedReplayManifest Manifest)
    {
        internal string Title => Row.Details.Title ?? Path.GetFileNameWithoutExtension(Row.Path);
        internal ReplaySegmentCatalog.PacketSource[] PacketSources { get; init; } = [];
        internal bool IsStandard => !SharedReplayManifest.IsManifest(Media.Path);
    }

    internal sealed record Group(Candidate[] Clips)
    {
        internal string? CustomName { get; init; }
        internal Candidate Latest => Clips.MaxBy(c => (c.Manifest.LastUs, c.Manifest.CapturedAt))!;
        internal string OutputStem
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(CustomName)) return ClipNaming.SafeComponent(CustomName);
                const string suffix = "__Combined";
                var latest = Latest;
                string stem = latest.IsStandard ? Path.GetFileNameWithoutExtension(latest.Media.Path)
                    : ClipNaming.Stem(null, latest.Manifest.Game, latest.Manifest.CapturedAt, latest.Row.Details.Title);
                return ClipNaming.SafeComponent(stem, 200 - suffix.Length) + suffix;
            }
        }
        internal long FirstUs => Clips[0].Manifest.FirstUs;
        internal long LastUs => Clips.Max(clip => clip.Manifest.LastUs);
        /// <summary>Standard originals whose packets form the combined replay. The others
        /// lie inside their continuous coverage; native proves each covered packet is
        /// identical before leaving it out. Every selected clip is still hidden and restored.</summary>
        internal Candidate[] Contributing => Plan(Clips);
        internal Candidate[] Covered
        {
            get
            {
                var contributing = new HashSet<Candidate>(Contributing, ReferenceEqualityComparer.Instance);
                return Clips.Where(clip => !contributing.Contains(clip)).ToArray();
            }
        }
        /// <summary>The packets native loads and processes for the planned originals.</summary>
        internal long SourcePackets => CountSourcePackets(Contributing.SelectMany(clip => clip.PacketSources));
        internal long RawSourcePackets => CountSourcePackets(Clips.SelectMany(clip => clip.PacketSources));
    }

    /// <summary>Minimal chronological cover of one continuous standard selection. Legacy
    /// manifests already share pool sources, so every clip stays in their plan.</summary>
    private static Candidate[] Plan(Candidate[] clips)
    {
        if (clips.Length < 2 || !clips[0].IsStandard) return clips;
        var ordered = Chronological(clips).ToArray();
        long last = ordered.Max(clip => clip.Manifest.LastUs);
        var chosen = new HashSet<Candidate>(ReferenceEqualityComparer.Instance);
        // Greedy interval cover: from the earliest start, always extend with the clip that
        // reaches furthest. Nested warm-up clips sharing a start keep only the longest.
        long reach = ordered[0].Manifest.FirstUs;
        int i = 0;
        do
        {
            Candidate? best = null;
            for (; i < ordered.Length && ordered[i].Manifest.FirstUs <= reach; i++)
                if (best == null || ordered[i].Manifest.LastUs > best.Manifest.LastUs) best = ordered[i];
            if (best == null || best.Manifest.LastUs <= reach) return clips;
            chosen.Add(best);
            reach = best.Manifest.LastUs;
        } while (reach < last);
        return clips.Where(chosen.Contains).ToArray();
    }

    internal static long CountSourcePackets(IEnumerable<ReplaySegmentCatalog.PacketSource> sources) =>
        sources.DistinctBy(source => source.Source.Id).Sum(source => (long)source.PacketCount);

    internal static Group[] Find(IEnumerable<Candidate> candidates)
    {
        var groups = new List<Group>();
        foreach (var session in candidates.GroupBy(clip => (clip.Manifest.Session, clip.Manifest.Epoch, clip.IsStandard)))
        {
            var current = new List<Candidate>();
            long end = -1;
            foreach (var clip in Chronological(session))
            {
                if (clip.Manifest.FirstUs > end)
                {
                    if (current.Count >= 2) groups.Add(new(current.ToArray()));
                    current.Clear();
                }
                current.Add(clip);
                end = Math.Max(end, clip.Manifest.LastUs);
            }
            if (current.Count >= 2) groups.Add(new(current.ToArray()));
        }
        return groups.OrderByDescending(g => g.Clips[0].Row.Details.CapturedAt).ToArray();
    }

    internal static Group Select(IEnumerable<Candidate> selection, int limitSeconds)
    {
        var clips = Chronological(selection).ToArray();
        if (clips.Length is < 2 or > MaxClips)
            throw new InvalidDataException($"Select 2–{MaxClips} clips.");
        var first = clips[0].Manifest;
        var end = first.LastUs;
        foreach (var clip in clips.Skip(1))
        {
            var manifest = clip.Manifest;
            if (clip.IsStandard != clips[0].IsStandard ||
                manifest.Session != first.Session || manifest.Epoch != first.Epoch || manifest.FirstUs > end)
                throw new InvalidDataException("The selected clips do not cover one continuous recording source.");
            end = Math.Max(end, manifest.LastUs);
        }
        if (end - first.FirstUs > Math.Clamp(limitSeconds, 30, 3600) * 1_000_000L)
            throw new InvalidDataException("The selected footage exceeds the combined duration limit.");
        var group = new Group(clips);
        if (group.SourcePackets > MaxSourcePackets) throw new InvalidDataException(SourcePacketLimitMessage);
        return group;
    }

    private static IOrderedEnumerable<Candidate> Chronological(IEnumerable<Candidate> clips) =>
        clips.OrderBy(clip => clip.Manifest.FirstUs).ThenByDescending(clip => clip.Manifest.LastUs)
            .ThenBy(clip => clip.Row.Details.IndexId);
}
