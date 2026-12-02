using QuickClip.NativeUi;
namespace QuickClip.Tests;
public sealed class TimelineViewportTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(.25)]
    [InlineData(.5)]
    [InlineData(1)]
    public void ZoomPreservesAnchor(double fraction)
    {
        var (z,o)=TimelineViewport.ZoomAt(100,2,20,2,fraction);
        Assert.Equal(4,z);
        Assert.Equal(20+fraction*50,o+fraction*25,10);
    }
    [Fact] public void LimitsAndPanAreBounded()
    {
        Assert.Equal((1d,0d),TimelineViewport.ZoomAt(100,2,30,.01,.5));
        var (z,o)=TimelineViewport.ZoomAt(.1,1,0,100,1);
        Assert.Equal(2,z,10);Assert.Equal(.05,o,10);
        Assert.Equal(50,TimelineViewport.Pan(100,2,20,1000));
        Assert.Equal(0,TimelineViewport.Pan(100,2,20,-1000));
    }
    [Fact] public void InvalidInputNormalizesWithoutNaN()
    {
        Assert.Equal((1d,0d),TimelineViewport.ZoomAt(double.NaN,4,1,2,.5));
        Assert.Equal((2d,20d),TimelineViewport.ZoomAt(100,2,20,double.PositiveInfinity,.5));
        Assert.Equal((2d,20d),TimelineViewport.ZoomAt(100,2,20,2,-1));
        Assert.Equal(20d,TimelineViewport.Pan(100,2,20,double.NaN));
    }
}
