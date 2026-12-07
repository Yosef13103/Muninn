using QuickClip.Recording.Obs;

namespace QuickClip.Tests;

// Source-free: pure hook-epoch decisions for the OBS producer. No OBS, window,
// process or GPU access; observations are supplied as plain values.
public sealed class ObsHookEpochTests
{
    private static readonly ObsHookSurface Fresh = new(Map: 2, Width: 1920, Height: 1080);

    [Fact]
    public void First_frame_requires_a_fresh_hook_of_the_target()
    {
        var epoch = new ObsHookEpoch(baselineMap: 1);
        Assert.False(epoch.RealAllowed);
        Assert.False(epoch.Started);
        // Size disagreement during a re-init race waits; nothing is published.
        Assert.Equal(ObsHookProof.Waiting, epoch.Prove(Fresh, keepAlive: true, 1280, 720, immediate: true));
        Assert.False(epoch.RealAllowed);
        Assert.Equal(ObsHookProof.Proven, epoch.Prove(Fresh, keepAlive: true, 1920, 1080, immediate: true));
        Assert.True(epoch.RealAllowed);
        Assert.True(epoch.Started);
        Assert.Equal(0, epoch.ProvenRehooks);
        Assert.Equal(ObsHookProof.Current, epoch.Prove(null, keepAlive: false, 0, 0));
    }

    [Theory]
    [InlineData(1u, true)]   // stale mapping from an earlier session: target not hooked now
    [InlineData(2u, false)]  // capturing while nothing holds a keepalive for the target
    public void First_frame_refuses_definitive_foreign_evidence(uint map, bool keepAlive)
    {
        var epoch = new ObsHookEpoch(baselineMap: 1);
        Assert.Equal(ObsHookProof.Refused, epoch.Prove(Fresh with { Map = map }, keepAlive, 1920, 1080, immediate: true));
        Assert.False(epoch.RealAllowed);
    }

    [Fact]
    public void Same_process_reinit_fires_hooked_without_needing_a_proof()
    {
        var epoch = Started();
        // Swapchain/device re-init inside the hooked process: "hooked" only, new map ID.
        epoch.Hooked();
        epoch.Hooked();
        Assert.True(epoch.RealAllowed);
        Assert.Equal(0, epoch.Unhooks);
    }

    [Fact]
    public void Unhook_stops_real_frames_until_the_rehook_is_proven()
    {
        var epoch = Started();
        epoch.Unhooked(mapNow: 2);
        Assert.False(epoch.RealAllowed);
        // OBS has not re-hooked yet (title search pending).
        Assert.Equal(ObsHookProof.Waiting, epoch.Prove(Fresh with { Map = 3 }, keepAlive: true, 1920, 1080));
        Assert.False(epoch.RealAllowed);
        epoch.Hooked();
        Assert.Equal(ObsHookProof.Proven, epoch.Prove(Fresh with { Map = 3 }, keepAlive: true, 1920, 1080));
        Assert.True(epoch.RealAllowed);
        Assert.Equal(1, epoch.ProvenRehooks);
        // A later unhook needs its own proof against the map at that unhook.
        epoch.Unhooked(mapNow: 3);
        epoch.Hooked();
        Assert.False(epoch.RealAllowed);
        Assert.Equal(ObsHookProof.Waiting, epoch.Prove(Fresh with { Map = 3 }, keepAlive: true, 1920, 1080));
        Assert.Equal(ObsHookProof.Refused, epoch.Prove(Fresh with { Map = 3 }, keepAlive: true, 1920, 1080));
        Assert.False(epoch.RealAllowed);
    }

    [Fact]
    public void Foreign_rehook_is_refused_only_when_the_evidence_persists()
    {
        var epoch = Started();
        epoch.Unhooked(mapNow: 2);
        epoch.Hooked();
        // OBS captures a same-title foreign window: nothing holds the target's keepalive.
        Assert.Equal(ObsHookProof.Waiting, epoch.Prove(Fresh, keepAlive: false, 1920, 1080));
        // An intervening non-contradictory observation (capture stopped) resets the suspicion.
        Assert.Equal(ObsHookProof.Waiting, epoch.Prove(Fresh, keepAlive: false, 0, 0));
        Assert.Equal(ObsHookProof.Waiting, epoch.Prove(Fresh, keepAlive: false, 1920, 1080));
        Assert.Equal(ObsHookProof.Refused, epoch.Prove(Fresh, keepAlive: false, 1920, 1080));
        Assert.False(epoch.RealAllowed);
        Assert.Equal(0, epoch.ProvenRehooks);
    }

    [Fact]
    public void Several_unhooks_compare_against_the_latest_and_need_a_later_hooked()
    {
        var epoch = Started();
        epoch.Unhooked(mapNow: 2);
        epoch.Hooked();
        epoch.Unhooked(mapNow: 5); // stopped again before the proof ran
        Assert.Equal(ObsHookProof.Waiting, epoch.Prove(Fresh with { Map = 6 }, keepAlive: true, 1920, 1080));
        epoch.Hooked();
        Assert.Equal(ObsHookProof.Proven, epoch.Prove(Fresh with { Map = 6 }, keepAlive: true, 1920, 1080));
        Assert.True(epoch.RealAllowed);
        Assert.Equal(2, epoch.Unhooks);
    }

    [Fact]
    public void Incomplete_evidence_never_publishes()
    {
        var epoch = Started();
        epoch.Unhooked(mapNow: 2);
        epoch.Hooked();
        for (int i = 0; i < 8; i++)
        {
            // Unreadable/memory/other-window surface and size races wait indefinitely;
            // the consumer's bounded stall deadline ends a hook that never returns.
            Assert.Equal(ObsHookProof.Waiting, epoch.Prove(null, keepAlive: true, 1920, 1080));
            Assert.Equal(ObsHookProof.Waiting, epoch.Prove(Fresh with { Map = 9 }, keepAlive: true, 1280, 720));
            Assert.False(epoch.RealAllowed);
        }
    }

    [Theory]
    [InlineData(true, 3u, 1920u, 1080u, true, 1920u, 1080u, "Proven")]
    [InlineData(true, 3u, 1920u, 1080u, true, 0u, 1080u, "Waiting")]
    [InlineData(true, 3u, 1920u, 1080u, false, 1920u, 1080u, "Refused")]
    [InlineData(false, 0u, 0u, 0u, true, 1920u, 1080u, "Waiting")]
    [InlineData(true, 2u, 1920u, 1080u, true, 1920u, 1080u, "Refused")]
    [InlineData(true, 0u, 1920u, 1080u, true, 1920u, 1080u, "Refused")]
    [InlineData(true, 3u, 1920u, 1080u, true, 1920u, 1088u, "Waiting")]
    public void Judge_truth_table(bool hasSurface, uint map, uint hookWidth, uint hookHeight, bool keepAlive,
        uint sourceWidth, uint sourceHeight, string expected)
    {
        ObsHookSurface? surface = hasSurface ? new ObsHookSurface(map, hookWidth, hookHeight) : null;
        Assert.Equal(Enum.Parse<ObsHookProof>(expected),
            ObsHookEpoch.Judge(surface, previousMap: 2, keepAlive, sourceWidth, sourceHeight));
    }

    // Work placement guard (QuickClip donor): the OBS render callback must not
    // walk windows, evaluate process/thread admission or call the selector.
    [Fact]
    public void Render_callback_has_no_selector_or_admission_walk()
    {
        string source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "QuickClip.ObsHost", "ObsSharedFrame.cs"));
        int start = source.IndexOf("    private void Publish()", StringComparison.Ordinal);
        int end = source.IndexOf("    [DllImport(\"user32.dll\")] private static extern bool IsIconic", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start, "Publish body not found");
        string publish = source[start..end];
        foreach (string forbidden in new[] { "IsValid", "SceneCurrent", "IsCurrent", "EnumWindows", "Evaluate", "CheckLifetime", "OpenProcess" })
            Assert.DoesNotContain(forbidden, publish);
        Assert.Contains("Revoked()", publish);
        Assert.Contains("RealAllowed", publish);
        Assert.Contains("TryReadSurface()", publish);
    }

    private static ObsHookEpoch Started()
    {
        var epoch = new ObsHookEpoch(baselineMap: 1);
        Assert.Equal(ObsHookProof.Proven, epoch.Prove(Fresh, keepAlive: true, 1920, 1080, immediate: true));
        return epoch;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "QuickClip.ObsHost", "ObsSharedFrame.cs")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("Repository root not found");
    }
}
