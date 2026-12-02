using QuickClip.Media;
using QuickClip.NativeUi;
namespace QuickClip.Tests;
public sealed class NativeRangeMathTests
{
    [Fact] public void AddPart_uses_internal_gap_when_last_range_reaches_end()
    {
        MediaRange[] ranges=[new(0,2),new(4,8)];
        Assert.True(MediaRanges.TryAddInGap(ranges,8,3,out var next,out int index));
        Assert.Equal(1,index);Assert.Equal(ranges[0],next[0]);Assert.Equal(ranges[1],next[2]);
        Assert.Equal(2.001,next[1].Start,8);Assert.Equal(3.999,next[1].End,8);
        Assert.Equal(3,MediaRanges.Normalize(next,8).Length);
    }
    [Fact] public void AddPart_prefers_playhead_gap_and_preserves_originals()
    {
        MediaRange[] ranges=[new(2,3),new(5,6)];
        Assert.True(MediaRanges.TryAddInGap(ranges,8,1,out var first,out int i));Assert.Equal(0,i);
        Assert.Equal(0,first[0].Start);Assert.Equal(1.999,first[0].End,8);
        Assert.True(MediaRanges.TryAddInGap(ranges,8,7,out var last,out i));Assert.Equal(2,i);
        Assert.Equal(6.001,last[2].Start,8);Assert.Equal(8,last[2].End);
        Assert.False(MediaRanges.TryAddInGap([new(0,8)],8,4,out _,out _));
        Assert.False(MediaRanges.TryAddInGap([new(0,3),new(3.04,8)],8,3.02,out _,out _));
    }
    [Fact] public void Start_respects_neighbor_and_minimum()
    {
        Assert.Equal(1, NativeRangeMath.Drag(new(2,4),-100,0,1,8,[],0).Start,8);
        Assert.Equal(3.95, NativeRangeMath.Drag(new(2,4),100,0,1,8,[],0).Start,8);
    }
    [Fact] public void End_respects_neighbor_and_minimum()
    {
        Assert.Equal(2.05, NativeRangeMath.Drag(new(2,4),-100,1,1,8,[],0).End,8);
        Assert.Equal(8, NativeRangeMath.Drag(new(2,4),100,1,1,8,[],0).End,8);
    }
    [Fact] public void Move_preserves_duration_and_order()
    {
        var result=NativeRangeMath.Drag(new(2,4),10,2,1,8,[],0);
        Assert.Equal(new MediaRange(6,8),result);
        Assert.Equal(new MediaRange(1,3),NativeRangeMath.Drag(new(2,4),-10,2,1,8,[],0));
    }
    [Fact] public void Snap_includes_exact_tolerance()
    {
        Assert.Equal(3.5,NativeRangeMath.Drag(new(2,4),1,0,0,8,[3.5],.5).Start,8);
        Assert.Equal(3,NativeRangeMath.Drag(new(2,4),1,0,0,8,[3.5],.49).Start,8);
    }
}
