using System.Windows;
using System.Windows.Interop;
using QuickClip.NativeUi;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class ResizeContinuityOracleTests
{
    private static readonly DeviceRect Box=new(80,90,640,360);
    private static ResizeContinuitySample Good(long ticks=1)=>new(ticks,Box,Box,Box,true,SurfaceHideReason.None,true,true);

    [Fact]
    public void Missing_and_duplicate_render_samples_cannot_pass()
    {
        Assert.False(ResizeContinuityOracle.Evaluate([], [Good(),Good()],2,2).Passed);
        var repeated=ResizeContinuityOracle.Evaluate([Good(),Good(),Good()], [Good(),Good()],2,2);
        Assert.False(repeated.Passed);Assert.Equal(1,repeated.DistinctRenderFrames);
        Assert.False(ResizeContinuityOracle.Evaluate([Good(1),Good(2)], [Good()],2,2).Passed);
        Assert.False(ResizeContinuityOracle.Evaluate([Good(2),Good(1)], [Good(),Good()],2,2).OrderedRenderTimes);
        Assert.True(ResizeContinuityOracle.Evaluate([Good(1),Good(1),Good(2)], [Good(),Good()],2,2).Passed);
    }

    [Fact]
    public void Missing_readback_stale_geometry_and_hidden_or_replaced_surface_fail_closed()
    {
        var sample=Good();
        foreach(var bad in new[]
        {
            sample with{Actual=null},sample with{Expected=null},sample with{Requested=null},
            sample with{Actual=new(81,90,640,360)},sample with{Expected=new(81,90,640,360)},
            sample with{Visible=false},sample with{Reason=SurfaceHideReason.Modal},
            sample with{SameIdentity=false},sample with{SameTransitions=false},
            sample with{Expected=new(0,0,0,0),Actual=new(0,0,0,0),Requested=new(0,0,0,0)},
            sample with{Expected=new(int.MaxValue,0,16,16),Actual=new(int.MaxValue,0,16,16),Requested=new(int.MaxValue,0,16,16)}
        })
        {
            var invalidFrame=ResizeContinuityOracle.Evaluate([sample,bad with{RenderTicks=2}], [sample,sample],2,2);
            Assert.False(invalidFrame.Passed);Assert.Equal(1,invalidFrame.InvalidRenderSamples);
            var invalidStep=ResizeContinuityOracle.Evaluate([sample,Good(2)], [sample,bad],2,2);
            Assert.False(invalidStep.Passed);Assert.Equal(1,invalidStep.InvalidSteps);
            Assert.False(ResizeContinuityOracle.Evaluate([sample,bad,Good(2)], [sample,sample],2,2).Passed);
        }
    }

    [Fact]
    public async Task Hidden_parent_generated_resize_sequence_has_real_placement_and_fails_for_injected_blackout()
    {
        var completion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>
        {
            try
            {
                // Never WS_VISIBLE or activated. Child style/readback exercises real Win32
                // positioning, not composited video or physical desktop visibility.
                using var parent=new HwndSource(new HwndSourceParameters("DetachedResizeOracle"){WindowStyle=0,Width=1024,Height=768});
                var state=new NativeSurfaceState();
                using var host=new NativeSurfaceHost(parent.Handle,state);
                var identity=host.Handle;
                var frames=new List<ResizeContinuitySample>();
                var steps=new List<ResizeContinuitySample>();
                for(int i=0;i<48;i++)
                {
                    int width=i%2==0?900-i*3:640+i*4;
                    int height=i%2==0?540-i*2:390+i*2;
                    Assert.True(NativeSurfaceLayout.TryClipNativeSlot(new(80,90,width,height),new(80,90,width,height),
                        new(70,80,width+20,height+20),1024,768,out var expected));
                    state.ApplyLayout(expected,[]);
                    Assert.False(host.ActuallyVisible);
                    DeviceRect? actual=host.TryReadPlacement(out var observed)?observed:null;
                    var sample=new ResizeContinuitySample(i+1,expected,state.Bounds,actual,host.PlacementVisible,state.Reasons,
                        host.Handle==identity,host.ShowTransitions==1&&host.HideTransitions==0);
                    frames.Add(sample);steps.Add(sample);
                }
                var result=ResizeContinuityOracle.Evaluate(frames,steps,48,48);
                Assert.True(result.Passed);Assert.Equal(48,result.DistinctRenderFrames);
                // Negative control is an injected observation, not an actual flash.
                frames[23]=frames[23] with{Visible=false};
                Assert.False(ResizeContinuityOracle.Evaluate(frames,steps,48,48).Passed);
                Assert.Equal(1,host.ShowTransitions);Assert.Equal(0,host.HideTransitions);
                completion.SetResult();
            }
            catch(Exception ex){completion.SetException(ex);}
        }){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }
}