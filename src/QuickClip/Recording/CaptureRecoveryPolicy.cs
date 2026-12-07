namespace QuickClip.Recording;

// This is a decision-only contract. It neither captures nor restarts a graph.
// Every caller must refresh capture authority separately before any action.
internal static class CaptureRecoveryPolicy
{
    internal enum Verdict { Observe, ProbeWindowMotion, ConfirmedStaleContent, SustainedDeliveryLoss, AuthorizationLost }
    internal readonly record struct Epoch(long Session, long Source, int Generation);
    internal readonly record struct Target(Epoch Epoch, WindowOwner Owner, string DisplayIdentity)
    {
        internal bool Valid => Epoch.Session > 0 && Epoch.Source > 0 && Epoch.Generation >= 0 &&
            Owner.Handle != IntPtr.Zero && Owner.ThreadId != 0 && Owner.ProcessId != 0 && Owner.Started > 0 &&
            !string.IsNullOrWhiteSpace(DisplayIdentity);
    }
    internal readonly record struct Reading(Target Target, long ReadUs, CaptureEngine.ObsContentHealth Health);
    internal readonly record struct Motion(Target Target, long StartedUs, long FinishedUs, int Samples,
        int Changes, bool Complete);
    internal readonly record struct Delivery(Target Target, long ReadUs, bool Sustained);

    private const long FreshUs = 750_000;
    private static bool Fresh(Reading r, Target target, long now)
    {
        var h = r.Health;
        return target.Valid && r.Target == target && r.ReadUs >= 0 && now >= r.ReadUs &&
            now - r.ReadUs <= FreshUs && h.PublicationAgeUs >= 0 &&
            h.PublicationAgeUs <= FreshUs - (now - r.ReadUs) &&
            h.Session == target.Epoch.Session && h.Source == target.Epoch.Source &&
            h.Generation == target.Epoch.Generation;
    }
    private static bool Static(Reading r, long now) => r.Health.State == CaptureEngine.ObsContentState.SuspectStatic &&
        r.Health.SampleAgeUs >= 0 && r.Health.SampleAgeUs <= FreshUs - (now - r.ReadUs) &&
        r.Health.CopyAgeUs >= 0 && r.Health.CopyAgeUs <= FreshUs - (now - r.ReadUs) &&
        r.Health.StaticUs >= 3_000_000 && r.Health.Samples >= 13;

    // Applies equally to Automatic and explicitly preferred methods. A result
    // only recommends recovery; a separate scope/permission and continuity gate
    // must choose and admit an alternate backend. Never reinterpret a revoked
    // permission or an intentional pause as a technical failure.
    internal static Verdict Assess(Target target, long now, bool authorizationCurrent, bool drawable,
        bool recoveryAttempted, Reading? latest = null, Delivery? delivery = null,
        Reading? beforeProbe = null, Motion? motion = null)
    {
        if (!authorizationCurrent) return Verdict.AuthorizationLost;
        if (!target.Valid || !drawable || recoveryAttempted || now < 0) return Verdict.Observe;
        if (delivery is { } d && d.Target == target && d.Sustained && d.ReadUs >= 0 &&
            now >= d.ReadUs && now - d.ReadUs <= FreshUs) return Verdict.SustainedDeliveryLoss;
        if (latest is not { } after || !Fresh(after, target, now)) return Verdict.Observe;
        if (!Static(after, now)) return Verdict.Observe;
        if (beforeProbe is not { } before || motion is not { } probe)
            return Verdict.ProbeWindowMotion;

        // The pre-probe sample was fresh when the probe began; the post-probe
        // sample must be fresh now. Both are bound to the same authorized owner
        // and source generation, and bracket the independent observation.
        if (probe.Target != target || !probe.Complete ||
            probe.StartedUs < 0 || probe.FinishedUs < probe.StartedUs ||
            probe.FinishedUs - probe.StartedUs is < 2_000_000 or > 5_000_000 ||
            !Fresh(before, target, probe.StartedUs) || !Static(before, probe.StartedUs) ||
            after.ReadUs < probe.FinishedUs || after.ReadUs - probe.FinishedUs > FreshUs ||
            probe.Samples < 8 || probe.Changes < 2 || probe.Changes >= probe.Samples)
            return Verdict.Observe;

        var a = after.Health; var b = before.Health;
        if (a.Copies <= b.Copies || a.Samples <= b.Samples || a.Changes != b.Changes ||
            a.MissingSlots < b.MissingSlots || a.Misses < b.Misses || a.StaticUs < b.StaticUs ||
            a.StaticUs - b.StaticUs < probe.FinishedUs - probe.StartedUs - 2 * FreshUs)
            return Verdict.Observe;
        return Verdict.ConfirmedStaleContent;
    }
}
