using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using Xunit;
// Both QuickClip.Gallery and QuickClip.Library declare ClipBookmark; clip details use the gallery one.
using ClipBookmark = QuickClip.Gallery.ClipBookmark;

namespace QuickClip.Tests;

public class MultiRangeMetadataTests
{
    private static readonly DateTimeOffset Capture = new(2026, 11, 27, 18, 30, 0, TimeSpan.Zero);

    private static readonly MediaRange[] Kept = [new(2, 4), new(10, 13), new(20, 21)];

    [Fact]
    public void Bookmarks_in_gaps_are_dropped_and_kept_marks_shift_by_preceding_kept_durations()
    {
        var session = Guid.NewGuid();
        var original = new ClipDetails(Capture, "Terraria", "Moon Lord")
        {
            Tags = ["boss"],
            IsFavorite = true,
            RecordedDurationSeconds = 30,
            Bookmarks =
            [
                new(1, "Before"), new(2, "First start"), new(3.5, "First inside"), new(4, "First end"),
                new(7, "Gap"), new(10, "Second start"), new(12, "Second inside"),
                new(13, "Second end") { SessionId = session }, new(20.25, "Third inside") { SessionId = session },
                new(21, "Third end"), new(25, "After"),
            ],
        };

        var exported = RangeExportDetails.ForRanges(original, Kept);

        Assert.Equal(
            new[]
            {
                new ClipBookmark(0, "First start"), new ClipBookmark(1.5, "First inside"),
                new ClipBookmark(2, "Second start"), new ClipBookmark(4, "Second inside"),
                new ClipBookmark(5.25, "Third inside") { SessionId = session },
            },
            exported.Bookmarks);
        // Capture UTC, details and organization are inherited; the cached duration never is.
        Assert.Equal(Capture, exported.CapturedAt);
        Assert.Null(exported.RecordedDurationSeconds);
        Assert.Equal(original with { Bookmarks = exported.Bookmarks, RecordedDurationSeconds = null }, exported);
        Assert.Equal(11, original.Bookmarks.Length);
    }

    [Fact]
    public void Output_time_is_half_open_per_range_and_null_in_gaps_or_outside()
    {
        Assert.Equal(0, RangeExportDetails.OutputTime(Kept, 2));
        Assert.Equal(1.999, RangeExportDetails.OutputTime(Kept, 3.999)!.Value, 9);
        Assert.Null(RangeExportDetails.OutputTime(Kept, 4));
        Assert.Null(RangeExportDetails.OutputTime(Kept, 9.999));
        Assert.Equal(2, RangeExportDetails.OutputTime(Kept, 10));
        Assert.Equal(5, RangeExportDetails.OutputTime(Kept, 20));
        Assert.Null(RangeExportDetails.OutputTime(Kept, 21));
        Assert.Null(RangeExportDetails.OutputTime(Kept, 0));
        Assert.Null(RangeExportDetails.OutputTime(Kept, double.NaN));
    }

    [Fact]
    public void Mapped_positions_stay_inside_the_total_kept_duration()
    {
        var marks = Enumerable.Range(0, 32).Select(i => new ClipBookmark(i * 0.75, $"m{i}")).ToArray();
        var exported = RangeExportDetails.ForRanges(new ClipDetails(Capture, "Game") { Bookmarks = marks }, Kept);
        double total = MediaRanges.TotalDuration(Kept);
        Assert.All(exported.Bookmarks, mark => Assert.InRange(mark.Seconds, 0, total));
        Assert.Equal(exported.Bookmarks.OrderBy(mark => mark.Seconds), exported.Bookmarks);
        Assert.Equal(exported.Bookmarks.Length, exported.Bookmarks.Select(mark => mark.Seconds).Distinct().Count());
    }

    [Fact]
    public void Exactly_touching_ranges_map_as_one_continuous_span()
    {
        MediaRange[] touching = [new(2, 4), new(4, 6)];
        Assert.Equal(new[] { new MediaRange(2, 6) }, MediaRanges.Normalize(touching));
        var details = new ClipDetails(Capture, "Game") { Bookmarks = [new(4, "Seam"), new(5, "Inside")] };
        var exported = RangeExportDetails.ForRanges(details, touching);
        Assert.Equal(new[] { 2.0, 3.0 }, exported.Bookmarks.Select(mark => Math.Round(mark.Seconds, 6)));
    }

    [Fact]
    public void A_near_touching_positive_gap_is_never_merged_into_the_output()
    {
        MediaRange[] nearTouch = [new(2, 4), new(4.0002, 6)];
        // The gap stays excluded: the output is the kept total, not the outer span.
        Assert.Equal(nearTouch, MediaRanges.Normalize(nearTouch));
        var details = new ClipDetails(Capture, "Game")
        {
            Bookmarks = [new(4.0001, "In gap"), new(4.0002, "Second start"), new(5, "Inside")],
        };
        var exported = RangeExportDetails.ForRanges(details, nearTouch);
        Assert.Equal(new[] { "Second start", "Inside" }, exported.Bookmarks.Select(mark => mark.Label));
        Assert.Equal(new[] { 2.0, 2.9998 }, exported.Bookmarks.Select(mark => Math.Round(mark.Seconds, 6)));
        Assert.Null(MediaRanges.ToOutputTime(nearTouch, 4.0001));
    }

    [Fact]
    public void Output_time_rules_match_between_shared_ranges_and_metadata()
    {
        foreach (double t in new[] { 1, 2, 3.5, 4, 7, 10, 12.999, 13, 20, 21, double.NaN, double.PositiveInfinity })
            Assert.Equal(MediaRanges.ToOutputTime(Kept, t), RangeExportDetails.OutputTime(Kept, t));
    }

    public static TheoryData<MediaRange[]> InvalidRangeSets => new()
    {
        new MediaRange[] { new(5, 8), new(2, 4) },
        new MediaRange[] { new(2, 5), new(4, 8) },
        new MediaRange[] { new(2, 2.01) },
        new MediaRange[] { new(-1, 3) },
        new MediaRange[] { new(double.NaN, 3) },
        new MediaRange[] { new(2, double.PositiveInfinity) },
        System.Array.Empty<MediaRange>(),
    };

    [Theory]
    [MemberData(nameof(InvalidRangeSets))]
    public void Invalid_ranges_fail_closed_instead_of_falling_back_to_the_outer_span(MediaRange[] ranges)
    {
        var details = new ClipDetails(Capture, "Game") { Bookmarks = [new(3, "Inside")] };
        Assert.Throws<ExportException>(() => RangeExportDetails.ForRanges(details, ranges));
        Assert.Throws<ExportException>(() => MediaRanges.Normalize(ranges));
    }

    private static ExportRequest Request(double start, double end, IReadOnlyList<MediaRange>? ranges) => new()
    {
        Media = new MediaInfo { Path = "clip.mp4", Duration = 30 },
        OutputPath = "out.mp4",
        Container = Containers.Mp4,
        Start = start,
        End = end,
        Ranges = ranges,
        Tracks = [],
    };

    [Fact]
    public void Request_without_several_ranges_keeps_the_legacy_single_trim_mapping()
    {
        var details = new ClipDetails(Capture, "Game")
        {
            RecordedDurationSeconds = 30,
            Bookmarks = [new(1, "Before"), new(2.5, "In"), new(3, "Inside"), new(8.25, "Out")],
        };
        var legacy = details.ForExport(2.5, 8.25);
        Assert.Equal(new[] { new ClipBookmark(0, "In"), new ClipBookmark(0.5, "Inside") }, legacy.Bookmarks);
        // A single kept range is never re-mapped through the range rules; Start/End stay authoritative.
        foreach (var request in new[] { Request(2.5, 8.25, null), Request(2.5, 8.25, [new(2, 9)]) })
        {
            var actual = RangeExportDetails.ForExport(details, request);
            // ForExport creates a fresh array; compare its contents, then all remaining record fields.
            Assert.Equal(legacy.Bookmarks, actual.Bookmarks);
            Assert.Equal(legacy with { Bookmarks = actual.Bookmarks }, actual);
        }
        Assert.Equal(Capture, legacy.CapturedAt);
    }

    [Fact]
    public void Request_with_several_ranges_maps_through_the_kept_ranges_and_keeps_capture_time()
    {
        var details = new ClipDetails(Capture, "Game") { Bookmarks = [new(3, "First"), new(7, "Gap"), new(11, "Second")] };
        var exported = RangeExportDetails.ForExport(details, Request(2, 21, Kept));
        Assert.Equal(new[] { new ClipBookmark(1, "First"), new ClipBookmark(3, "Second") }, exported.Bookmarks);
        Assert.Equal(Capture, exported.CapturedAt);
        Assert.Throws<ExportException>(() => RangeExportDetails.ForExport(details, Request(2, 21, [new(10, 13), new(2, 4)])));
    }
}
