using QuickClip.Recording;
using P = QuickClip.Recording.CaptureRecoveryPolicy;
using State = QuickClip.Recording.CaptureEngine.ObsContentState;

namespace QuickClip.Tests;

public sealed class CaptureRecoveryPolicyTests
{
    private static readonly P.Target Target = new(new(1, 2, 3), new((IntPtr)4, 5, 6, 7), "display-1");
    private static P.Reading Sample(long at = 8_500_000, ulong copies = 480, ulong samples = 31,
        ulong changes = 0, long duration = 7_500_000, State state = State.SuspectStatic) =>
        new(Target, at, new() { State = state, Generation = 3, Session = 1, Source = 2, PublicationAgeUs = 100_000,
            SampleAgeUs = 200_000, CopyAgeUs = 100_000, StaticUs = duration, Copies = copies, Samples = samples, Changes = changes });
    private static P.Reading Before => Sample(5_000_000, 240, 15, duration: 3_800_000);
    private static P.Motion Probe => new(Target, 5_100_000, 8_400_000, 12, 6, true);
    private static P.Verdict Decide(P.Reading? latest = null, P.Reading? before = null, P.Motion? motion = null,
        bool authorized = true, bool drawable = true, bool attempted = false, P.Delivery? delivery = null) =>
        P.Assess(Target, 8_500_000, authorized, drawable, attempted, latest, delivery, before, motion);

    [Fact] public void Static_content_only_requests_confirmation() =>
        Assert.Equal(P.Verdict.ProbeWindowMotion, Decide(Sample()));
    [Fact] public void Concurrent_moving_window_and_static_obs_confirm_failure() =>
        Assert.Equal(P.Verdict.ConfirmedStaleContent, Decide(Sample(), Before, Probe));
    [Theory]
    [InlineData(0, 12, true)]
    [InlineData(1, 12, true)]
    [InlineData(6, 7, true)]
    [InlineData(6, 12, false)]
    public void Static_or_inconclusive_probe_does_not_recommend_recovery(int changes, int samples, bool complete) =>
        Assert.Equal(P.Verdict.Observe, Decide(Sample(), Before, Probe with { Changes = changes, Samples = samples, Complete = complete }));
    [Fact] public void Recovery_evidence_never_overrides_revocation_or_intentional_pause()
    {
        Assert.Equal(P.Verdict.AuthorizationLost, Decide(Sample(), Before, Probe, authorized: false));
        Assert.Equal(P.Verdict.Observe, Decide(Sample(), Before, Probe, drawable: false));
        Assert.Equal(P.Verdict.Observe, Decide(Sample(), Before, Probe, attempted: true));
    }
    [Fact] public void Changed_owner_display_generation_or_source_rejects_confirmation()
    {
        Assert.Equal(P.Verdict.Observe, Decide(Sample(), Before, Probe with { Target = Target with { Owner = Target.Owner with { Started = 8 } } }));
        Assert.Equal(P.Verdict.Observe, Decide(Sample(), Before, Probe with { Target = Target with { DisplayIdentity = "other" } }));
        Assert.Equal(P.Verdict.Observe, Decide(Sample(), Before, Probe with { Target = Target with { Epoch = Target.Epoch with { Generation = 4 } } }));
        var wrong = Sample(); var health = wrong.Health; health.Source = 3;
        Assert.Equal(P.Verdict.Observe, Decide(wrong with { Health = health }, Before, Probe));
    }
    [Fact] public void Old_future_or_unbracketed_observations_are_not_evidence()
    {
        Assert.Equal(P.Verdict.Observe, Decide(Sample(at: 7_600_000), Before, Probe));
        Assert.Equal(P.Verdict.Observe, Decide(Sample(at: 8_500_001), Before, Probe));
        Assert.Equal(P.Verdict.Observe, Decide(Sample(), Before, Probe with { FinishedUs = 8_600_000 }));
        Assert.Equal(P.Verdict.Observe, Decide(Sample(), Before with { ReadUs = 3_000_000 }, Probe));
    }
    [Fact] public void New_pixels_counters_reset_or_short_static_interval_disprove_stale_confirmation()
    {
        Assert.Equal(P.Verdict.Observe, Decide(Sample(changes: 1), Before, Probe));
        Assert.Equal(P.Verdict.Observe, Decide(Sample(copies: 200), Before, Probe));
        Assert.Equal(P.Verdict.Observe, Decide(Sample(duration: 4_000_000), Before, Probe));
        Assert.Equal(P.Verdict.Observe, Decide(Sample(state: State.Sampling), Before, Probe));
        Assert.Equal(P.Verdict.Observe, Decide(Sample(state: State.Unavailable), Before, Probe));
    }
    [Fact] public void Only_fresh_epoch_bound_sustained_delivery_loss_recommends_recovery()
    {
        var loss = new P.Delivery(Target, 8_400_000, true);
        Assert.Equal(P.Verdict.SustainedDeliveryLoss, Decide(delivery: loss));
        Assert.Equal(P.Verdict.Observe, Decide(delivery: loss with { Sustained = false }));
        Assert.Equal(P.Verdict.Observe, Decide(delivery: loss with { ReadUs = 7_000_000 }));
        Assert.Equal(P.Verdict.Observe, Decide(delivery: loss with { Target = Target with { Epoch = Target.Epoch with { Session = 2 } } }));
        Assert.Equal(P.Verdict.AuthorizationLost, Decide(delivery: loss, authorized: false));
    }
}
