namespace Muninn.Recording;

/// <summary>
/// One display a person explicitly chose for game-window capture. It is identified by the capture identity
/// and the Windows device name together, so a reconnect, a swapped cable or a duplicated identity never
/// silently grants a different physical display.
/// </summary>
internal sealed record FirstClipDisplay(string Identity, string Device, MonitorInfo Monitor)
{
    internal static FirstClipDisplay[] List(IEnumerable<MonitorInfo> monitors) =>
        monitors.Where(m => !string.IsNullOrWhiteSpace(m.CaptureIdentity) && !string.IsNullOrWhiteSpace(m.DeviceName))
            .GroupBy(m => m.CaptureIdentity!, StringComparer.OrdinalIgnoreCase)
            // An identity reported twice is ambiguous; offer neither instead of guessing.
            .Where(group => group.Count() == 1)
            .Select(group => group.Single())
            .Select(m => new FirstClipDisplay(m.CaptureIdentity!, m.DeviceName, m))
            .ToArray();

    internal bool Matches(FirstClipDisplay other) =>
        StringComparer.OrdinalIgnoreCase.Equals(other.Identity, Identity) &&
        StringComparer.OrdinalIgnoreCase.Equals(other.Device, Device);

    /// <summary>True only while this exact display is still connected under the same identity and device.</summary>
    internal bool IsConnected(IEnumerable<MonitorInfo> monitors) => List(monitors).Any(Matches);
}

/// <summary>Where a first-clip guide is in its flow. Values are persisted; never renumber them.</summary>
internal enum FirstClipGuideStep
{
    Welcome = 0,
    Records = 1,
    Capture = 2,
    Sound = 3,
    Shortcut = 4,
    Check = 5,
    Automatic = 6,
}

/// <summary>Explore Muninn stops. Values are persisted; never renumber them.</summary>
internal enum ExploreStop { Overview = 0, AutoFrame = 1, OverlapJoin = 2, EditExport = 3 }

/// <summary>
/// First-clip guide decisions. Nothing here opens a source, probes hardware, registers a shortcut or grants a
/// display: the only transaction that arms recording is <see cref="BeginnerSetupPreferences"/>, and it needs one
/// display that the person chose.
/// </summary>
internal static class FirstClipGuideState
{
    internal const int ReviewSteps = 5;
    internal const int ExploreStops = 3;

    /// <summary>Quality a new profile starts with. Only an untouched factory quality is replaced by the check's recommendation.</summary>
    internal static readonly RecordingQualityPreferences Factory = new(0, 60, RecordingQuality.High, "");

    /// <summary>
    /// The guide may arm recording only on a fresh Personal profile whose capture choices are still the safe
    /// defaults. Returning, upgraded or customised profiles keep their settings and are routed to Settings.
    /// </summary>
    internal static bool CanArm(AppSettings s) =>
        s.CanRunBeginnerSetup && s.BeginnerSetupPending && !s.RequiresLegacyMigrationReview &&
        !s.AllowRecordingDisplaysByDefault && s.AllowedRecordingDisplays.Length == 0 &&
        // DesktopCaptureEnabled is legacy manual eligibility (true by default), not a desktop grant; a persistent
        // desktop display is the person's actual choice. The arming transaction turns manual desktop off.
        string.IsNullOrEmpty(s.PersistentDesktopDisplay) &&
        s.AutomaticGameCaptureSource is AutomaticGameCaptureSource.Automatic or AutomaticGameCaptureSource.GameWindowOnly &&
        s.AutomaticObsFallback == null && !s.DiscordCaptureEnabled && !s.Camera.Enabled;

    internal static FirstClipGuideStep Step(int saved) =>
        Enum.IsDefined((FirstClipGuideStep)saved) ? (FirstClipGuideStep)saved : FirstClipGuideStep.Welcome;

    internal static ExploreStop Stop(int saved) =>
        Enum.IsDefined((ExploreStop)saved) ? (ExploreStop)saved : ExploreStop.Overview;

    internal static int MarkSeen(int seen, ExploreStop stop) =>
        stop == ExploreStop.Overview ? seen & AllStops : (seen | (1 << ((int)stop - 1))) & AllStops;

    internal static bool Seen(int seen, ExploreStop stop) => stop != ExploreStop.Overview && (seen & (1 << ((int)stop - 1))) != 0;

    /// <summary>
    /// True when a connected display is ultrawide (2:1 or wider). Explore then shows Auto Frame on an ultrawide
    /// sample; otherwise on a 16:9 screen with a 4:3 game, where black bars also appear. Reads geometry only.
    /// </summary>
    internal static bool HasUltrawide(IEnumerable<MonitorInfo> displays) =>
        displays.Any(d => d.Height > 0 && d.Width >= 2.0 * d.Height);

    internal static int SeenCount(int seen) =>System.Numerics.BitOperations.PopCount((uint)(seen & AllStops));

    /// <summary>The first stop not yet seen, so Resume never repeats a finished stop.</summary>
    internal static ExploreStop NextUnseen(int seen)
    {
        for (int i = 1; i <= ExploreStops; i++)
            if (!Seen(seen, (ExploreStop)i)) return (ExploreStop)i;
        return ExploreStop.Overview;
    }

    private const int AllStops = (1 << ExploreStops) - 1;

    /// <summary>
    /// The quality the arming transaction writes: the check's recommendation replaces only the untouched factory
    /// quality; a quality the person chose is kept.
    /// </summary>
    internal static RecordingQualityPreferences QualityToArm(RecordingQualityPreferences current, RecordingQualityPreferences recommendation) =>
        current == Factory ? recommendation : current;
}
