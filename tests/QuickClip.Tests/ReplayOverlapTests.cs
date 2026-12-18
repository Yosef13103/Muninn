using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class ReplayOverlapTests
{
    [Fact]
    public void Chained_and_contained_clips_share_one_union_with_no_duplicate_duration()
    {
        var session = Guid.NewGuid();
        var a = Clip(session, 1, 0, 60);
        var b = Clip(session, 1, 30, 90);
        var c = Clip(session, 1, 60, 120);
        var contained = Clip(session, 1, 42, 55);
        var group = Assert.Single(ReplayOverlap.Find([c, b, contained, a]));
        Assert.Equal(new[] { a, b, contained, c }, group.Clips);
        Assert.Equal(120_000_000, ReplayOverlap.Select(group.Clips, 120).LastUs);
        Assert.Throws<InvalidDataException>(() => ReplayOverlap.Select(group.Clips, 119));
        Assert.Equal(120_000_000, ReplayOverlap.Select([a, c], 120).LastUs);
    }

    [Fact]
    public void A_microsecond_gap_or_session_or_epoch_change_never_connects_clips()
    {
        var session = Guid.NewGuid();
        var a = Clip(session, 1, 0, 60);
        var b = Clip(session, 1, 60, 120);
        b = b with { Manifest = b.Manifest with { FirstUs = b.Manifest.FirstUs + 1 } };
        var otherSource = Clip(session, 2, 30, 90);
        var otherSession = Clip(Guid.NewGuid(), 1, 30, 90);
        Assert.Empty(ReplayOverlap.Find([a, b, otherSource, otherSession]));
        Assert.Throws<InvalidDataException>(() => ReplayOverlap.Select([a, b], 600));
        Assert.Throws<InvalidDataException>(() => ReplayOverlap.Select([a, otherSource], 600));
        Assert.Throws<InvalidDataException>(() => ReplayOverlap.Select([a, otherSession], 600));
    }

    [Fact]
    public void Dense_history_can_be_reviewed_in_subsets_with_a_bounded_selection()
    {
        var session = Guid.NewGuid();
        var clips = Enumerable.Range(0, 241).Select(second => Clip(session, 1, second, second + 60)).ToArray();
        var group = Assert.Single(ReplayOverlap.Find(clips.Reverse()));
        Assert.Equal(300_000_000, group.LastUs);
        Assert.Throws<InvalidDataException>(() => ReplayOverlap.Select(clips, 600));
        Assert.Equal(187_000_000, ReplayOverlap.Select(clips.Take(128), 600).LastUs);
        Assert.Equal(300_000_000, ReplayOverlap.Select(clips.Skip(113), 600).LastUs);
    }

    [Fact]
    public void Selection_counts_overlap_in_distinct_sources_but_counts_shared_files_once()
    {
        var session = Guid.NewGuid();
        // 600 seconds at 60 fps and 17 AAC tracks, plus one pre-roll packet per track.
        const int sourcePackets = 600 * 60 + 17 * (600 * 48_000 / 1024 + 1);
        var a = Clip(session, 1, 0, 600);
        var b = Clip(session, 1, 300, 900);
        var first = Source(a);
        a = a with { PacketSources = [first] };
        b = b with { PacketSources = [Source(b)] };
        var error = Assert.Throws<InvalidDataException>(() => ReplayOverlap.Select([a, b], 3600));
        Assert.Equal(ReplayOverlap.SourcePacketLimitMessage, error.Message);
        Assert.Equal(sourcePackets, ReplayOverlap.Select([a, b with { PacketSources = [first] }], 3600).SourcePackets);

        ReplaySegmentCatalog.PacketSource Source(ReplayOverlap.Candidate clip) =>
            new(new(clip.Manifest.Id, session, clip.Manifest.FirstUs, clip.Manifest.LastUs, 1, 1, 96, 64, clip.Media),
                clip.Media, sourcePackets, true);
    }

    [Fact]
    public void Standard_plan_keeps_only_clips_with_unique_coverage_in_any_input_order()
    {
        var session = Guid.NewGuid();
        var a = Standard(session, 1, 0, 60);
        var b = Standard(session, 1, 10, 100);
        var inside = Standard(session, 1, 50, 70);
        var d = Standard(session, 1, 90, 150);
        var inputs = new[] { a, b, inside, d };
        foreach (var order in new[] { inputs, inputs.Reverse().ToArray(), new[] { inside, d, a, b } })
        {
            var group = ReplayOverlap.Select(order, 600);
            Assert.Equal(new[] { a, b, d }, group.Contributing);
            Assert.Equal(new[] { inside }, group.Covered);
            Assert.Equal(150_000_000, group.LastUs);
        }
    }

    [Fact]
    public void Identical_or_nested_standard_clips_resolve_to_one_deterministic_contributor()
    {
        var session = Guid.NewGuid();
        var low = Standard(session, 1, 0, 60, Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var high = Standard(session, 1, 0, 60, Guid.Parse("00000000-0000-0000-0000-000000000002"));
        var warmUp = Standard(session, 1, 0, 30);
        var tail = Standard(session, 1, 30, 60);
        foreach (var order in new[] { new[] { high, warmUp, low, tail }, new[] { tail, low, warmUp, high } })
        {
            var group = ReplayOverlap.Select(order, 600);
            Assert.Equal(new[] { low }, group.Contributing);
            Assert.Equal(new[] { high, warmUp, tail }.ToHashSet(), group.Covered.ToHashSet());
            Assert.Equal(4, group.Clips.Length);
        }
    }

    [Fact]
    public void Chained_standard_clips_without_redundancy_all_contribute()
    {
        var session = Guid.NewGuid();
        var a = Standard(session, 1, 0, 60);
        var b = Standard(session, 1, 30, 90);
        var c = Standard(session, 1, 70, 120);
        var group = ReplayOverlap.Select([c, a, b], 600);
        Assert.Equal(new[] { a, b, c }, group.Contributing);
        Assert.Empty(group.Covered);
        // Touching boundaries are continuous: the middle clip adds nothing unique.
        var touching = Standard(session, 1, 60, 120);
        var joined = ReplayOverlap.Select([touching, a, b], 600);
        Assert.Equal(new[] { a, touching }, joined.Contributing);
        Assert.Equal(new[] { b }, joined.Covered);
    }

    [Fact]
    public void Legacy_manifests_never_drop_a_covered_clip()
    {
        var session = Guid.NewGuid();
        var outer = Clip(session, 1, 0, 120);
        var inner = Clip(session, 1, 30, 60);
        var group = ReplayOverlap.Select([inner, outer], 600);
        Assert.Equal(new[] { outer, inner }, group.Contributing);
        Assert.Empty(group.Covered);
    }

    [Fact]
    public void Redundancy_never_crosses_session_source_or_capture_kind()
    {
        var session = Guid.NewGuid();
        var outer = Standard(session, 1, 0, 120);
        Assert.Throws<InvalidDataException>(() => ReplayOverlap.Select([outer, Standard(Guid.NewGuid(), 1, 30, 60)], 600));
        Assert.Throws<InvalidDataException>(() => ReplayOverlap.Select([outer, Standard(session, 2, 30, 60)], 600));
        Assert.Throws<InvalidDataException>(() => ReplayOverlap.Select([outer, Clip(session, 1, 30, 60)], 600));
        // Same timestamps under another session or source are separate groups, not redundancy.
        Assert.Empty(ReplayOverlap.Find([outer, Standard(Guid.NewGuid(), 1, 0, 120), Standard(session, 2, 0, 120),
            Clip(session, 1, 0, 120)]));
    }

    [Fact]
    public void Packet_budget_counts_only_contributing_standard_sources()
    {
        var session = Guid.NewGuid();
        var outer = Standard(session, 1, 0, 120);
        var inner = Standard(session, 1, 30, 60);
        outer = outer with { PacketSources = [Source(outer, 700_000)] };
        inner = inner with { PacketSources = [Source(inner, 400_000)] };
        var group = ReplayOverlap.Select([outer, inner], 600);
        Assert.Equal(700_000, group.SourcePackets);
        Assert.Equal(1_100_000, group.RawSourcePackets);

        ReplaySegmentCatalog.PacketSource Source(ReplayOverlap.Candidate clip, int packets) =>
            new(new(clip.Manifest.Id, session, clip.Manifest.FirstUs, clip.Manifest.LastUs, 1, 1, 96, 64, clip.Media),
                clip.Media, packets, true);
    }

    [Fact]
    public void Combined_name_uses_last_save_in_selection_preserves_full_stem_and_allows_manual_title()
    {
        var session = Guid.NewGuid();
        ReplayOverlap.Candidate Saved(int second, string timestamp)
        {
            var clip = Standard(session, 1, second, second + 60);
            string path = $"Marvel Rivals__2026-12-17-{timestamp}.mkv";
            return clip with { Row = clip.Row with { Path = path }, Media = clip.Media with { Path = path },
                Manifest = clip.Manifest with { CapturedAt = DateTimeOffset.UnixEpoch.AddSeconds(second) } };
        }
        var a = Saved(0, "21-16-31");
        var b = Saved(5, "21-16-36");
        var c = Saved(52, "21-17-23");
        var group = ReplayOverlap.Select([c, a, b], 600);
        Assert.Equal("Marvel Rivals__2026-12-17-21-17-23__Combined", group.OutputStem);
        Assert.Equal("Marvel Rivals__2026-12-17-21-16-36__Combined", ReplayOverlap.Select([a, b], 600).OutputStem);
        Assert.Equal("Winning play", (group with { CustomName = "Winning play" }).OutputStem);
        Assert.DoesNotContain("..\\", (group with { CustomName = "..\\escape" }).OutputStem);
    }

    private static ReplayOverlap.Candidate Standard(Guid session, long epoch, long start, long end, Guid? indexId = null)
    {
        var details = new ClipDetails(DateTimeOffset.UnixEpoch, "Fixture") { IndexId = indexId ?? Guid.NewGuid() };
        string path = $"fixture-{details.IndexId:N}.mkv";
        return new(new(path, default, details, end - start, null), new(path, default),
            new(SharedReplayManifest.CurrentVersion, Guid.NewGuid(), session, epoch, details.CapturedAt, details.Game,
                start * 1_000_000, end * 1_000_000, []));
    }

    private static ReplayOverlap.Candidate Clip(Guid session, long epoch, long start, long end)
    {
        var details = new ClipDetails(DateTimeOffset.UnixEpoch, "Fixture") { IndexId = Guid.NewGuid() };
        return new(new("fixture.qclip", default, details, end - start, null), new("fixture.qclip", default),
            new(SharedReplayManifest.CurrentVersion, Guid.NewGuid(), session, epoch, details.CapturedAt, details.Game,
                start * 1_000_000, end * 1_000_000, []));
    }
}
