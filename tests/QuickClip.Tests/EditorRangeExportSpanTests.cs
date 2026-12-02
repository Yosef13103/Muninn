using QuickClip.Media;
using Xunit;

namespace QuickClip.Tests;

public sealed class EditorRangeExportSpanTests
{
    [Fact]
    public void SingleRangeKeepsLegacyActiveInOutWithoutRanges()
    {
        var (start, end, ranges) = MediaRanges.ForExport([new MediaRange(2, 9)], 2.5, 8.25);

        Assert.Equal(2.5, start);
        Assert.Equal(8.25, end);
        Assert.Null(ranges);
    }

    [Fact]
    public void SeveralRangesUseOuterKeptBoundsNotActiveRange()
    {
        MediaRange[] kept = [new(1, 3), new(5, 6), new(10, 12.5)];

        // Active In/Out point at the middle range; the export must still cover every kept range.
        var (start, end, ranges) = MediaRanges.ForExport(kept, 5, 6);

        Assert.Equal(1, start);
        Assert.Equal(12.5, end);
        Assert.NotNull(ranges);
        Assert.Equal(kept, ranges);
        Assert.Equal(5.5, MediaRanges.TotalDuration(ranges!), 6);
    }

    [Fact]
    public void SeveralRangesAreCopiedSoLaterTimelineEditsCannotChangeTheExport()
    {
        var live = new List<MediaRange> { new(0, 1), new(2, 3) };

        var (_, _, ranges) = MediaRanges.ForExport(live, 0, 1);
        live[1] = new MediaRange(2, 4);
        live.Add(new MediaRange(5, 6));

        Assert.Equal([new MediaRange(0, 1), new MediaRange(2, 3)], ranges);
    }

    [Fact]
    public void GapSourceTimesHaveNoOutputTime()
    {
        MediaRange[] kept = [new(1, 3), new(5, 6)];

        Assert.Null(MediaRanges.ToOutputTime(kept, 4));
        Assert.Equal(2.5, MediaRanges.ToOutputTime(kept, 5.5)!.Value, 6);
    }
}
