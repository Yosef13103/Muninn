using QuickClip.NativeUi;
namespace QuickClip.Tests;
public sealed class WaveformBinsTests
{
    [Fact] public void DownsamplePreservesNarrowPeak()
    {
        var source=new float[64];source[13]=.94f;source[41]=.72f;
        var result=new float[4];WaveformBins.Fill(source,0,1,result);
        Assert.Equal(new[]{.94f,0f,.72f,0f},result);
    }
    [Fact] public void VisibleIntervalExcludesOutsidePeaks()
    {
        float[] source=[1,.2f,.4f,1];var result=new float[2];
        WaveformBins.Fill(source,.25,.75,result);Assert.Equal(new[]{.2f,.4f},result);
    }
    [Fact] public void InvalidSamplesAndRangesAreBounded()
    {
        float[] source=[float.NaN,float.PositiveInfinity,-1,2];
        var result=new float[1];WaveformBins.Fill(source,0,1,result);Assert.Equal(1,result[0]);
        WaveformBins.Fill(source,.9,.1,result);Assert.Equal(0,result[0]);
        WaveformBins.Fill([],0,1,result);Assert.Equal(0,result[0]);
    }
    [Fact] public void ZoomedBinsStayFinite()
    {
        float[] source=[.2f,.4f,.8f];var result=new float[400];
        WaveformBins.Fill(source,.34,.65,result);Assert.All(result,v=>Assert.Equal(.4f,v));
    }
}
