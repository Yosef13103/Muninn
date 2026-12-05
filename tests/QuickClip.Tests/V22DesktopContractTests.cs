using QuickClip.Discovery;
using QuickClip.Recording;
using QuickClip.Recording.Obs;
using QuickClip.Shell;

namespace QuickClip.Tests;

[Collection("Exclusive routing settings file")]
public sealed class V22DesktopContractTests
{
    private static readonly MonitorInfo A = new("DISPLAY1", "Fixture A", 0, 0, 1280, 720) { CaptureIdentity = "fixture-a" };
    private static readonly MonitorInfo B = new("DISPLAY2", "Fixture B", 1280, 0, 1280, 720) { CaptureIdentity = "fixture-b" };
    private static AppSettings Settings() => new()
    {
        RecordingEnabled = true, DesktopCaptureEnabled = true, DiscordCaptureEnabled = true,
        AllowedRecordingDisplays = [A.CaptureIdentity!],
        RecordMonitor = A.DeviceName, RecordMonitorIdentity = A.CaptureIdentity
    };

    private static ManualDesktopAdmission Inspect(AppSettings settings, params MonitorInfo[] monitors) =>
        ManualDesktopAdmission.Inspect(settings, true, true, () => monitors);
    private static RecorderState State(RecordingMode mode, bool running = false, long? epoch = null, string? error = null) =>
        new(running, error, "fixture", [], []) { Mode = mode, ReadyEpoch = epoch };

    [Fact]
    public void Master_and_desktop_eligibility_are_independent_and_off_never_enumerates()
    {
        var s = Settings();
        IReadOnlyList<MonitorInfo> Forbidden() => throw new Exception("Off state must not enumerate");
        int count = 0;
        IReadOnlyList<MonitorInfo> Counted() { count++; return [A]; }
        s.RecordingEnabled = false;
        var off = ManualDesktopAdmission.Inspect(s, true, true, Forbidden);
        Assert.Equal(ManualDesktopAvailability.MasterOff, off.Availability);
        var status = ManualDesktopStatus.Project(s, off, State(RecordingMode.ManualDesktop, true, 5), true);
        Assert.False(status.MasterEnabled);
        Assert.True(status.DesktopEnabled);
        Assert.False(status.Requested);
        Assert.False(status.Running);
        Assert.False(status.ReplayReady);
        Assert.False(status.CanStart);
        Assert.False(status.CanStop);
        Assert.NotNull(status.Reason);
        Assert.Null(AppHost.ManualDesktopIntent.Capture(s));
        Assert.Equal(ManualDesktopAvailability.MasterOff,
            ManualDesktopAdmission.Inspect(s, true, true, Counted).Availability);
        Assert.Equal(0, count);

        s.DesktopCaptureEnabled = false;
        s.RecordingEnabled = true;
        var disabled = ManualDesktopAdmission.Inspect(s, true, true, Counted);
        Assert.Equal(ManualDesktopAvailability.DesktopDisabled, disabled.Availability);
        Assert.False(ManualDesktopStatus.Project(s, disabled, State(RecordingMode.GameTriggered, true, 6), false).CanStart);
        Assert.Null(AppHost.ManualDesktopIntent.Capture(s));
        Assert.False(Recorder.MaySaveFromDisplay(s, RecordingMode.ManualDesktop, A.CaptureIdentity, true));
        Assert.Equal(0, count);

        s.DesktopCaptureEnabled = true;
        var eligible = ManualDesktopAdmission.Inspect(s, true, true, Counted);
        Assert.Equal(ManualDesktopAvailability.Eligible, eligible.Availability);
        Assert.Equal(1, count);
        var game = ManualDesktopStatus.Project(s, eligible, State(RecordingMode.GameTriggered, true, 7), false);
        Assert.True(game.MasterEnabled);
        Assert.True(game.DesktopEnabled);
        Assert.True(game.CanStart);
        Assert.False(game.CanStop);
        Assert.False(game.Running);
        Assert.False(game.ReplayReady);
        Assert.True(s.DiscordCaptureEnabled);
        Assert.Equal(A.CaptureIdentity, s.RecordMonitorIdentity);
        Assert.Equal(new[] { A.CaptureIdentity! }, s.AllowedRecordingDisplays);

        var unavailable = ManualDesktopAdmission.Inspect(s, false, true, Counted);
        Assert.Equal(ManualDesktopAvailability.HostUnavailable, unavailable.Availability);
        Assert.Equal(1, count);
        Assert.False(ManualDesktopStatus.Project(s, unavailable, null, false).CanStart);
    }

    [Fact]
    public void Availability_requires_verified_default_permission_and_supported_method()
    {
        var s = Settings();
        Assert.Equal(ManualDesktopAvailability.TargetUnavailable, Inspect(s, B).Availability);
        Assert.Equal(ManualDesktopAvailability.TargetUnavailable, Inspect(s, A, A with { DeviceName = B.DeviceName }).Availability);
        Assert.Equal(ManualDesktopAvailability.TargetUnavailable, Inspect(s, A, B with { DeviceName = A.DeviceName }).Availability);
        Assert.Equal(ManualDesktopAvailability.Eligible, Inspect(s, B, A).Availability);
        Assert.Same(A, Inspect(s, B, A).Target);
        CaptureSourcePolicy.SetDisplayPermission(s, A.CaptureIdentity!, false);
        Assert.Equal(ManualDesktopAvailability.TargetUnavailable, Inspect(s, A, B).Availability);
        Assert.False(ManualDesktopStatus.Project(s, Inspect(s, A, B), null, false).CanStart);
        CaptureSourcePolicy.SetDisplayPermission(s, A.CaptureIdentity!, true);
        Assert.True(CaptureSourcePolicy.TryClearManualTarget(s, _ => true));
        Assert.Equal(ManualDesktopAvailability.Eligible, Inspect(s, A, B).Availability);
        Assert.Same(A, Inspect(s, A, B).Target);
        s.AllowedRecordingDisplays = [];
        s.AllowRecordingDisplaysByDefault = true;
        Assert.Equal(ManualDesktopAvailability.TargetUnavailable, Inspect(s, A).Availability);
        Assert.Empty(s.AllowedRecordingDisplays);
        Assert.Null(s.RecordMonitorIdentity);
        CaptureSourcePolicy.SetDisplayPermission(s, A.CaptureIdentity!, true);
        Assert.Equal(ManualDesktopAvailability.Eligible, Inspect(s, A).Availability);
        s.CaptureBackend = CaptureEngine.MonitorBackend.MonitorOnlyGraphics;
        Assert.Equal(ManualDesktopAvailability.MethodUnavailable, Inspect(s, A).Availability);
        s.CaptureBackend = CaptureEngine.MonitorBackend.Automatic;
        Assert.Equal(ManualDesktopAvailability.EngineUnavailable,
            ManualDesktopAdmission.Inspect(s, true, false, () => []).Availability);
        Assert.Equal(ManualDesktopAvailability.DisplayEnumerationFailed,
            ManualDesktopAdmission.Inspect(s, true, true, () => throw new InvalidOperationException("generated enumeration failure")).Availability);
    }

    [Fact]
    public void Status_distinguishes_requested_filling_ready_recovery_and_disconnected_default()
    {
        var s = Settings();
        var eligible = Inspect(s, A);
        var idle = ManualDesktopStatus.Project(s, eligible, State(RecordingMode.Armed), false);
        Assert.Equal(ManualDesktopPhase.Idle, idle.Phase);
        Assert.True(idle.CanStart);
        Assert.Equal(A.Label, idle.DefaultDisplayLabel);
        var requested = ManualDesktopStatus.Project(s, eligible, State(RecordingMode.Armed), true);
        Assert.Equal(ManualDesktopPhase.Requested, requested.Phase);
        Assert.True(requested.CanStop);
        Assert.False(requested.CanStart);
        Assert.False(requested.Running);
        var filling = ManualDesktopStatus.Project(s, eligible, State(RecordingMode.ManualDesktop, true), true);
        Assert.Equal(ManualDesktopPhase.Filling, filling.Phase);
        Assert.True(filling.Running);
        Assert.False(filling.ReplayReady);
        var ready = ManualDesktopStatus.Project(s, eligible, State(RecordingMode.ManualDesktop, true, 8), true);
        Assert.Equal(ManualDesktopPhase.Ready, ready.Phase);
        Assert.True(ready.ReplayReady);
        var lost = ManualDesktopStatus.Project(s, Inspect(s, B), State(RecordingMode.Unavailable, error: "Disconnected"), true);
        Assert.Equal(ManualDesktopAvailability.TargetUnavailable, lost.Availability);
        Assert.Equal(ManualDesktopPhase.Unavailable, lost.Phase);
        Assert.Equal("Disconnected", lost.Reason);
        Assert.True(lost.CanStop);
        Assert.False(lost.Running);
        Assert.False(lost.ReplayReady);
        var recovering = ManualDesktopStatus.Project(s, eligible, State(RecordingMode.Recovering, error: "Retrying"), true);
        Assert.Equal(ManualDesktopPhase.Recovering, recovering.Phase);
        Assert.Equal("Retrying", recovering.Reason);
        Assert.True(recovering.CanStop);
    }

    [Fact]
    public void Persisted_master_and_desktop_preferences_reopen_without_a_manual_session()
    {
        string path = Path.GetFullPath(AppSettings.FilePath);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), path, StringComparison.OrdinalIgnoreCase);
        Assert.False(AppProfile.UsesDefaultDataRoot);
        var previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
        bool saveDisabled = AppSettings.SaveDisabled;
        var s = Settings();
        var old = AppHost.ManualDesktopIntent.Capture(s)!;
        try
        {
            AppSettings.SaveDisabled = false;
            Assert.True(s.TrySave(recordingEnabled: false));
            var off = AppSettings.Parse(File.ReadAllText(path));
            Assert.False(off.RecordingEnabled);
            Assert.True(off.DesktopCaptureEnabled);
            Assert.False(old.IsCurrent(s));
            Assert.Null(AppHost.ManualDesktopIntent.Capture(off));
            Assert.True(off.TrySave(desktopCaptureEnabled: false));
            var bothOff = AppSettings.Parse(File.ReadAllText(path));
            Assert.False(bothOff.RecordingEnabled);
            Assert.False(bothOff.DesktopCaptureEnabled);
            Assert.True(bothOff.TrySave(recordingEnabled: true));
            var disabled = AppSettings.Parse(File.ReadAllText(path));
            Assert.True(disabled.RecordingEnabled);
            Assert.False(disabled.DesktopCaptureEnabled);
            Assert.Null(AppHost.ManualDesktopIntent.Capture(disabled));
            Assert.True(disabled.TrySave(desktopCaptureEnabled: true));
            var reopened = AppSettings.Parse(File.ReadAllText(path));
            Assert.True(reopened.RecordingEnabled);
            Assert.True(reopened.DesktopCaptureEnabled);
            Assert.True(reopened.DiscordCaptureEnabled);
            Assert.Equal(A.CaptureIdentity, reopened.RecordMonitorIdentity);
            Assert.Equal(A.DeviceName, reopened.RecordMonitor);
            Assert.Equal(new[] { A.CaptureIdentity! }, reopened.AllowedRecordingDisplays);
            int starts = 0;
            var lifecycle = new RecordingLifecycle(_ => { starts++; return null; }, () => { });
            lifecycle.Reconcile(reopened.RecordingEnabled, null, null, [A], _ => null, _ => true);
            Assert.Equal(RecordingMode.Armed, lifecycle.Mode);
            Assert.Equal(0, starts);
            Assert.True(ManualDesktopStatus.Project(reopened, Inspect(reopened, A), State(lifecycle.Mode), false).CanStart);
        }
        finally
        {
            AppSettings.SaveDisabled = saveDisabled;
            if (previous == null) File.Delete(path); else File.WriteAllBytes(path, previous);
        }
    }

    [Fact]
    public void Committed_policy_changes_invalidate_queued_intent_even_if_target_or_permission_is_restored()
    {
        var s = Settings();
        var intent = AppHost.ManualDesktopIntent.Capture(s)!;
        bool Admit(AppHost.ManualDesktopIntent? i, bool switching = false) =>
            Recorder.CanAdmitManualDisplay(s, A.CaptureIdentity!, A.DeviceName, s.RecordingDisableRevision, i, [A, B], switching);
        Assert.True(Admit(intent));
        Assert.False(Admit(null));
        Assert.True(Admit(null, switching: true));
        Assert.False(Recorder.TrySetConnectedDisplayPermission(s, A.CaptureIdentity!, false, [A], _ => false));
        Assert.True(Admit(intent));
        Assert.True(Recorder.TrySetConnectedDisplayPermission(s, A.CaptureIdentity!, false, [A], _ => true));
        Assert.True(Recorder.TrySetConnectedDisplayPermission(s, A.CaptureIdentity!, true, [A], _ => true));
        Assert.False(Admit(intent));
        intent = AppHost.ManualDesktopIntent.Capture(s)!;
        Assert.True(Admit(intent));
        Assert.True(CaptureSourcePolicy.TryClearManualTarget(s, _ => true));
        Assert.True(CaptureSourcePolicy.TrySelectManualTarget(s, A, _ => true));
        Assert.False(Admit(intent));
        intent = AppHost.ManualDesktopIntent.Capture(s)!;
        Assert.True(Admit(intent));
        Assert.True(CaptureSourcePolicy.TrySelectManualTarget(s, A, _ => true));
        Assert.True(Admit(intent)); // No-op does not invalidate.
        s.DesktopCaptureEnabled = false;
        s.DesktopCaptureEnabled = true;
        Assert.False(Admit(intent));
        Assert.True(Admit(AppHost.ManualDesktopIntent.Capture(s)));
        s.CaptureBackend = CaptureEngine.MonitorBackend.MonitorOnlyGraphics;
        Assert.False(Admit(AppHost.ManualDesktopIntent.Capture(s)));
    }

    [Fact]
    public void Stop_then_denied_start_leaves_no_manual_graph_and_explicit_restart_is_fresh()
    {
        var s = Settings();
        var owner = new WindowOwner((IntPtr)41, 10, 41, 42);
        var exe = @"C:\Games\Generated\Fixture.exe";
        var entry = new CatalogEntry("fixture", "Fixture", CatalogSource.Manual, [], [exe], new());
        var game = new GameCaptureObservation(owner, exe, new(CatalogMatchKind.Game, entry), new(owner, exe, true), true);
        var starts = new List<CaptureActivation>();
        int stops = 0;
        var lifecycle = new RecordingLifecycle(a => { starts.Add(a); return null; }, () => stops++);
        var readiness = new ReplayReadiness();
        string? manual = null;
        void Poll() => lifecycle.Reconcile(s.RecordingEnabled, manual, game, [A, B], _ => B.DeviceName,
            id => CaptureSourcePolicy.AllowsGameDisplay(s, id, windowOptionsAvailable: false));
        bool Start(long sequence, long latest, AppHost.ManualDesktopIntent intent)
        {
            if (!Recorder.ManualRequestCurrent(sequence, latest, false, manual != null) ||
                !Recorder.CanAdmitManualDisplay(s, A.CaptureIdentity!, A.DeviceName, intent.Revision, intent, [A, B]))
                return false;
            manual = A.CaptureIdentity;
            Poll();
            return true;
        }

        Poll();
        Assert.Equal(RecordingMode.Unavailable, lifecycle.Mode); // Denied game, no desktop fallback.
        Assert.Empty(starts);
        Assert.True(Start(1, 1, AppHost.ManualDesktopIntent.Capture(s)!));
        Assert.Equal(RecordingMode.ManualDesktop, lifecycle.Mode);
        Assert.Null(starts[0].GameOwner);
        Assert.Equal(A.CaptureIdentity, starts[0].Display.Identity);
        var position = new CaptureEngine.ReplayPosition { Session = 1, Source = 1, FrameUs = 1_000_000 };
        Assert.NotNull(readiness.Observe(true, position, 0));
        var queued = AppHost.ManualDesktopIntent.Capture(s)!;
        Assert.True(Recorder.ManualStopCurrent(2, 3, 1)); // A later start cannot erase the stop.
        manual = null;
        Poll();
        Assert.Equal(1, stops);
        Assert.Equal(RecordingMode.Unavailable, lifecycle.Mode);
        Assert.Null(readiness.Observe(false, position, 0));
        Assert.True(Recorder.TrySetConnectedDisplayPermission(s, A.CaptureIdentity!, false, [A], _ => true));
        Assert.False(Start(3, 3, queued));
        Assert.Single(starts);
        Assert.True(Recorder.TrySetConnectedDisplayPermission(s, A.CaptureIdentity!, true, [A], _ => true));
        Assert.False(Start(3, 3, queued)); // Restoring permission does not revive old intent.
        Assert.True(Start(4, 4, AppHost.ManualDesktopIntent.Capture(s)!));
        Assert.Equal(2, starts.Count);
        Assert.False(Recorder.ManualStopCurrent(2, 4, 4));
        Assert.False(Recorder.ManualRequestCurrent(4, 5, false, true));
        Assert.True(Recorder.TryChangeDesktopPolicy(s, false, value => { s.DesktopCaptureEnabled = value; return true; },
            () => { manual = null; Poll(); }));
        Assert.Equal(2, stops);
        Assert.True(s.RecordingEnabled);
        Assert.Equal(RecordingMode.Unavailable, lifecycle.Mode);
        Assert.True(Recorder.TryChangeDesktopPolicy(s, true, value => { s.DesktopCaptureEnabled = value; return true; }, () => throw new Exception()));
        Poll();
        Assert.Equal(2, starts.Count);
        Assert.Equal(RecordingMode.Unavailable, lifecycle.Mode);
    }

    [Fact]
    public void Game_activation_requires_same_owner_catalog_physical_identity_and_device_on_each_attempt()
    {
        var owner = new WindowOwner((IntPtr)41, 10, 41, 42);
        var exe = @"C:\Games\Generated\Fixture.exe";
        var entry = new CatalogEntry("fixture", "Fixture", CatalogSource.Manual, [], [exe], new());
        var game = new GameCaptureObservation(owner, exe, new(CatalogMatchKind.Game, entry), new(owner, exe, true), true);
        var activation = new CaptureActivation(new(A.DeviceName, A.CaptureIdentity!), owner, entry.Id);
        bool Match(GameCaptureObservation observed, IReadOnlyList<MonitorInfo> displays, string? device) =>
            CaptureSourcePolicy.MatchesGameActivation(activation, observed, displays, _ => device);
        Assert.True(Match(game, [A, B], A.DeviceName));
        Assert.False(Match(game, [A, B], B.DeviceName));
        Assert.False(Match(game, [A, B], null));
        Assert.False(Match(game, [A with { CaptureIdentity = "replacement" }, B], A.DeviceName));
        Assert.False(Match(game, [A, B with { CaptureIdentity = A.CaptureIdentity }], A.DeviceName));
        Assert.False(Match(game, [A with { DeviceName = "DISPLAY3" }, B], "DISPLAY3"));
        Assert.False(Match(game with { Owner = owner with { Started = 43 } }, [A, B], A.DeviceName));
        Assert.False(Match(game with { Match = new(CatalogMatchKind.Game, entry with { Id = "other" }) }, [A, B], A.DeviceName));
    }

    [Fact]
    public void Automatic_game_order_does_not_change_manual_desktop()
    {
        foreach (var source in Enum.GetValues<AutomaticGameCaptureSource>())
        {
            var s = Settings();
            s.AutomaticGameCaptureSource = source;
            Assert.Equal(ManualDesktopAvailability.Eligible, Inspect(s, A).Availability);
            var calls = new List<CaptureEngine.MonitorBackend>();
            Assert.Equal(default, CaptureSourcePolicy.StartManualDesktop(s.CaptureBackend, () => null,
                backend => { calls.Add(backend); return default; }, monitorWgcAvailable: false));
            Assert.Equal(new[] { CaptureEngine.MonitorBackend.MonitorOnlyDuplication }, calls);
        }
    }

    [Fact]
    public void Legacy_obs_request_uses_same_individual_display_gate_and_unique_save_identity_as_ordinary_choice()
    {
        var s = Settings();
        s.AutomaticGameCaptureSource = AutomaticGameCaptureSource.Automatic;
        s.AllowRecordingDisplaysByDefault = true;
        s.AllowedRecordingDisplays = [];
        Assert.Equal(AutomaticGameCaptureSource.ObsGameHook,
            CaptureSourcePolicy.EffectiveGameSource(s.AutomaticGameCaptureSource, true));
        // A missing migrated choice permits legacy exact-window WGC, not OBS.
        Assert.Null(s.AutomaticObsFallback);
        Assert.True(CaptureSourcePolicy.AllowsGameDisplay(s, A.CaptureIdentity!, true));
        Assert.False(CaptureSourcePolicy.AllowsGameDisplay(s, A.CaptureIdentity!, true, legacyObsRequested: true));
        s.AutomaticObsFallback = AutomaticObsFallback.None;
        Assert.False(CaptureSourcePolicy.AllowsGameDisplay(s, A.CaptureIdentity!, true));
        Assert.False(CaptureSourcePolicy.AllowsGameDisplay(s, A.CaptureIdentity!, true, legacyObsRequested: true));
        Assert.False(CaptureSourcePolicy.AllowsGameDisplay(s, A.CaptureIdentity!, false, legacyObsRequested: true));
        Assert.False(Recorder.MaySaveFromDisplay(s, RecordingMode.GameTriggered, A.CaptureIdentity, false, legacyObsRequested: true));
        CaptureSourcePolicy.SetDisplayPermission(s, A.CaptureIdentity!, true);
        Assert.True(CaptureSourcePolicy.AllowsGameDisplay(s, A.CaptureIdentity!, true, legacyObsRequested: true));
        Assert.True(CaptureSourcePolicy.AllowsGameDisplay(s, A.CaptureIdentity!, false, legacyObsRequested: true));
        Assert.True(Recorder.MaySaveFromDisplay(s, RecordingMode.GameTriggered, A.CaptureIdentity, false, legacyObsRequested: true));
        Assert.Same(A, Recorder.ResolveObsSaveDisplay([A, B], A.DeviceName));
        Assert.Null(Recorder.ResolveObsSaveDisplay([A, B with { CaptureIdentity = A.CaptureIdentity }], A.DeviceName));
        Assert.Null(Recorder.ResolveObsSaveDisplay([A, B with { DeviceName = A.DeviceName }], A.DeviceName));
        Assert.Null(Recorder.ResolveObsSaveDisplay([A, B], "DISCONNECTED"));
        var refusal = CaptureSourcePolicy.StartGame(
            CaptureSourcePolicy.EffectiveGameSource(s.AutomaticGameCaptureSource, true), () => null,
            backend =>
            {
                Assert.Equal(CaptureEngine.MonitorBackend.ObsGame, backend);
                return new("OBS game frames unavailable", ObsUnavailable: true);
            });
        Assert.Equal("OBS game frames unavailable", refusal.Error);
        Assert.Null(refusal.FallbackReason);
    }
}
