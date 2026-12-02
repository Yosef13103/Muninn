using QuickClip.Web;

namespace QuickClip.NativeUi;

// Qualification only. Fresh arranged geometry, cached request and actual child
// placement are separate observations. No missing readback can count as success.
internal readonly record struct ResizeContinuitySample(long RenderTicks,DeviceRect? Expected,DeviceRect? Requested,DeviceRect? Actual,
    bool Visible,SurfaceHideReason Reason,bool SameIdentity,bool SameTransitions)
{
    public bool Valid=>Visible&&Reason==SurfaceHideReason.None&&SameIdentity&&SameTransitions&&
        Expected is {} expected&&expected.X>=0&&expected.Y>=0&&
        expected.Width>=NativeSurfaceLayout.MinSideDevicePixels&&expected.Height>=NativeSurfaceLayout.MinSideDevicePixels&&
        (long)expected.X+expected.Width<=int.MaxValue&&(long)expected.Y+expected.Height<=int.MaxValue&&
        Requested==expected&&Actual==expected;
}

internal readonly record struct ResizeContinuityResult(bool Passed,int DistinctRenderFrames,int StepCount,int InvalidRenderSamples,int InvalidSteps,bool OrderedRenderTimes);

internal static class ResizeContinuityOracle
{
    // Explicit step coverage cannot substitute for rendered-frame coverage.
    // Duplicate callbacks at the same rendering timestamp do not increase coverage,
    // but every callback must still be valid.
    internal static ResizeContinuityResult Evaluate(IReadOnlyList<ResizeContinuitySample> frames,IReadOnlyList<ResizeContinuitySample> steps,
        int minimumSteps,int minimumRenderFrames)
    {
        int distinct=0,invalidFrames=0,invalidSteps=0;
        bool ordered=true;long? last=null;
        foreach(var frame in frames)
        {
            if(frame.RenderTicks<0||last is long prior&&frame.RenderTicks<prior)ordered=false;
            if(frame.RenderTicks!=last)distinct++;
            last=frame.RenderTicks;
            if(!frame.Valid)invalidFrames++;
        }
        foreach(var step in steps)if(!step.Valid)invalidSteps++;
        bool passed=minimumSteps>0&&minimumRenderFrames>0&&steps.Count>=minimumSteps&&distinct>=minimumRenderFrames&&
            ordered&&invalidFrames==0&&invalidSteps==0;
        return new(passed,distinct,steps.Count,invalidFrames,invalidSteps,ordered);
    }
}