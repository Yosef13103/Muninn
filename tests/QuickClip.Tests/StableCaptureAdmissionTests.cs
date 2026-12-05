using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class StableCaptureAdmissionTests
{
    [Fact]
    public void Stable_runtime_keeps_monitor_wgc_disabled_but_supports_exact_game_windows_on_qualified_builds()
    {
        Assert.False(CaptureSourcePolicy.MonitorWgcAvailable);
        Assert.False(CaptureSourcePolicy.SupportsExplicitGameWindow(19044));
        Assert.True(CaptureSourcePolicy.SupportsExplicitGameWindow(19045));
        Assert.Equal(CaptureSourcePolicy.SupportsExplicitGameWindow(Environment.OSVersion.Version.Build), CaptureSourcePolicy.ExplicitGameWindowOptionsAvailable);
    }
}
