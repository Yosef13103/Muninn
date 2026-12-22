using Muninn.Recording;

namespace Muninn.Tests;

public sealed class StableCaptureAdmissionTests
{
    [Fact]
    public void Build_support_alone_does_not_authorize_window_capture_in_an_unpackaged_test_host()
    {
        Assert.False(CaptureSourcePolicy.MonitorWgcAvailable);
        Assert.False(CaptureSourcePolicy.SupportsExplicitGameWindow(19044));
        Assert.True(CaptureSourcePolicy.SupportsExplicitGameWindow(19045));
        Assert.False(Hrimthur.Active);
        Assert.False(CaptureSourcePolicy.ExplicitGameWindowOptionsAvailable);
    }
}
