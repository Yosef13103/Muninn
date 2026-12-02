using QuickClip.Recording;
using QuickClip.Recording.Obs;

namespace QuickClip.Tests;

public sealed class StableCaptureAdmissionTests
{
    [Fact]
    public void Stable_runtime_does_not_expose_new_monitor_or_win10_window_routes()
    {
        Assert.False(CaptureSourcePolicy.MonitorWgcAvailable);
        Assert.Equal(CaptureSourcePolicy.GameWindowOptionsAvailable, CaptureSourcePolicy.ExplicitGameWindowOptionsAvailable);
        Assert.False(ObsAutomaticAdmission.OrdinaryTransportAvailable);
    }
}
