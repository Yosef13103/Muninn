using Muninn.Discovery;
using Muninn.Recording;
using Muninn.Recording.Obs;

namespace Muninn.Tests;

public sealed class RecordingLifecycleTests
{
    [Fact]
    public void Parked_obs_restore_requires_the_same_live_verified_game_and_no_loss()
    {
        var game = Game(1);
        var owner = game.Owner;
        bool Defer(WindowOwner? active, GameCaptureObservation? observed, TargetVerdict verdict = TargetVerdict.Admitted,
            CaptureEngine.VideoLoss loss = CaptureEngine.VideoLoss.None) =>
            Recorder.CanDeferObsRestore(owner, active, observed, verdict, loss);
        Assert.True(Defer(owner, game));
        Assert.False(Defer(null, game));
        Assert.False(Defer(Game(2).Owner, game));
        Assert.False(Defer(owner, Game(2)));
        Assert.False(Defer(owner, game with { Target = null }));
        Assert.False(Defer(owner, null));
        Assert.False(Defer(owner, game, TargetVerdict.WindowReused));
        Assert.False(Defer(owner, game, loss: CaptureEngine.VideoLoss.WindowChanged));
    }

    [Fact]
    public void Minimized_game_timeout_tracks_replay_by_default_and_allows_custom_duration()
    {
        var settings=new AppSettings{BufferSeconds=90};
        Assert.True(settings.SuspendMinimizedGames);Assert.True(settings.LinkMinimizedTimeoutToReplay);
        Assert.Equal(90,MinimizedGameSuspension.TimeoutSeconds(settings));
        settings.BufferSeconds=30;Assert.Equal(30,MinimizedGameSuspension.TimeoutSeconds(settings));
        settings.LinkMinimizedTimeoutToReplay=false;settings.MinimizedGameTimeoutSeconds=120;
        Assert.Equal(120,MinimizedGameSuspension.TimeoutSeconds(settings));
        Assert.False(MinimizedGameSuspension.ValidCustomSeconds(0));
        Assert.False(MinimizedGameSuspension.ValidCustomSeconds(3601));
    }

    [Fact]
    public void Minimized_game_timeout_excludes_apps_companions_and_unverified_targets()
    {
        var game=Game(1);
        Assert.True(MinimizedGameSuspension.AppliesTo(game));
        foreach(var kind in new[]{CatalogMatchKind.Application,CatalogMatchKind.Companion,CatalogMatchKind.Launcher,CatalogMatchKind.Ignored,CatalogMatchKind.Unknown})
            Assert.False(MinimizedGameSuspension.AppliesTo(game with {Match=new(kind,game.Match.Entry)}));
        Assert.False(MinimizedGameSuspension.AppliesTo(game with {Target=null}));
        Assert.False(MinimizedGameSuspension.AppliesTo(null));
    }

    [Fact]
    public void Minimized_timeout_restarts_on_restore_owner_change_and_disable()
    {
        var timer=new MinimizedGameSuspension();var first=Game(1).Owner;var second=Game(2).Owner;
        Assert.False(timer.Observe(first,true,true,1000,60));
        Assert.False(timer.Observe(first,true,true,60999,60));
        Assert.True(timer.Observe(first,true,true,61000,60));
        Assert.True(timer.Observe(first,true,true,62000,60));
        Assert.False(timer.Observe(first,false,true,63000,60));Assert.Null(timer.Owner);
        Assert.False(timer.Observe(first,true,true,64000,60));
        Assert.False(timer.Observe(second,true,true,124000,60));
        Assert.False(timer.Observe(second,true,false,184000,60));Assert.Null(timer.Owner);
        Assert.False(timer.Observe(second,true,true,185000,1));
        Assert.True(timer.Observe(second,true,true,186000,1));
        Assert.False(timer.Observe(null,false,true,187000,1));Assert.Null(timer.Owner);
    }

    [Fact]
    public void Minimized_suspension_stays_latched_when_timeout_changes_until_restore_or_new_owner()
    {
        var timer = new MinimizedGameSuspension();
        var first = Game(1).Owner;
        var replacement = first with { Started = first.Started + 1 };
        Assert.False(timer.Observe(first, true, true, 1000, 60));
        Assert.False(timer.Observe(first, true, true, 2000, 60));
        Assert.True(timer.Observe(first, true, true, 2000, 1)); // shortening may suspend
        Assert.True(timer.Observe(first, true, true, 3000, 120)); // extending must not restart
        Assert.True(timer.Observe(first, true, true, 2500, 120)); // clock regression cannot revive
        Assert.False(timer.Observe(first, false, true, 4000, 120));
        Assert.False(timer.Observe(first, true, true, 5000, 1));
        Assert.True(timer.Observe(first, true, true, 6000, 1));
        Assert.False(timer.Observe(replacement, true, true, 6001, 1));
        Assert.True(timer.Observe(replacement, true, true, 7001, 1));
        Assert.False(timer.Observe(replacement, true, false, 7002, 1));
        Assert.Null(timer.Owner);
    }

    [Fact]
    public void Minimized_capture_retains_only_the_bound_owner_catalog_and_permitted_display()
    {
        var settings = new AppSettings { RecordingEnabled = true };
        var timer = new MinimizedGameSuspension();
        var game = Game(1);
        var backend = new Backend();
        var life = new RecordingLifecycle(backend.Start, backend.Stop);
        Assert.Null(timer.RetainOwner(settings, null, life.ActiveGame));
        life.Reconcile(true, null, game, [Display1], _ => "DISPLAY1", _ => true);
        var retained = timer.RetainOwner(settings, null, life.ActiveGame);
        Assert.Equal(game.Owner, retained);
        Assert.Null(timer.RetainOwner(settings, "A", life.ActiveGame));
        Assert.False(timer.Observe(retained, true, true, 0, 60));
        Assert.True(life.CanKeepPaused(game, [Display1], _ => "DISPLAY1", _ => true));
        Assert.False(life.CanKeepPaused(game, [Display1], _ => "DISPLAY1", _ => false));
        Assert.False(life.CanKeepPaused(game, [Display1 with { CaptureIdentity = "B" }], _ => "DISPLAY1", _ => true));
        Assert.False(life.CanKeepPaused(game, [], _ => null, _ => true));
        Assert.False(life.CanKeepPaused(game with { Match = Game(2).Match }, [Display1], _ => "DISPLAY1", _ => true));
        var replacement = game.Owner with { Started = game.Owner.Started + 1 };
        Assert.False(life.CanKeepPaused(game with { Owner = replacement, Target = game.Target! with { Owner = replacement } },
            [Display1], _ => "DISPLAY1", _ => true));
        Assert.False(timer.Observe(retained, true, true, 5000, 60));
        Assert.True(timer.Observe(retained, true, true, 65000, 60));
        life.Reconcile(true, null, null, [], _ => null, _ => true);
        Assert.Equal(game.Owner, timer.RetainOwner(settings, null, life.ActiveGame));
        Assert.False(life.CanKeepPaused(game, [Display1], _ => "DISPLAY1", _ => true));
        Assert.Single(backend.Starts);
        settings.SuspendMinimizedGames = false;
        Assert.Null(timer.RetainOwner(settings, null, life.ActiveGame));
    }

    [Fact]
    public void Minimized_suspension_stops_graph_once_without_failure_and_restore_starts_fresh()
    {
        var game=Game(1);var backend=new Backend();var life=new RecordingLifecycle(backend.Start,backend.Stop);
        life.Reconcile(true,null,game,[Display1],_=>"DISPLAY1",_=>true);
        backend.Frames=60;
        life.Reconcile(true,null,null,[],_=>null,_=>true);
        life.Reconcile(true,null,null,[],_=>null,_=>true);
        Assert.Equal(1,backend.Stops);Assert.Null(life.Error);Assert.Equal(RecordingMode.Armed,life.Mode);
        life.Reconcile(true,null,game,[Display1],_=>"DISPLAY1",_=>true);
        Assert.Equal(2,backend.Starts.Count);Assert.Equal(0,backend.Frames);Assert.Equal(RecordingMode.GameTriggered,life.Mode);
    }

    [Fact]
    public void Companion_has_separate_consent_and_cannot_use_a_display_grant()
    {
        var settings = new AppSettings();
        Assert.False(settings.DiscordCaptureEnabled);
        Assert.Equal(Muninn.Recording.Companion.DiscordCaptureMode.DuringCalls,
            settings.DiscordCaptureMode);
        settings.RecordingEnabled = true;
        settings.AllowRecordingDisplaysByDefault = true;
        Assert.False(Recorder.MaySaveFromDisplay(settings, RecordingMode.Companion,
            @"\\.\DISPLAY1", true));
        Assert.Equal("Discord: authorized windows only",
            Recorder.CaptureStatusLabel(RecordingMode.Companion, null, null, "Desktop"));
        Assert.Equal(Muninn.Shell.RecordingBadge.Companion,
            Muninn.Shell.RecordingStatusIcon.From(true,
                new RecorderState(true, null, "Discord", [], [])
                { Mode = RecordingMode.Companion }));
        Assert.Equal("Discord", Muninn.Gallery.ClipNaming.SafeComponent("Discord", 64));
    }

    [Fact]
    public void Status_describes_verified_game_and_entire_display_scope_without_claiming_window_isolation()
    {
        string display = @"\\.\DISPLAY2";
        Assert.Equal("Game: Terraria · Entire display Display 2 · Desktop Duplication",
            Recorder.CaptureStatusLabel(RecordingMode.GameTriggered, "Terraria", display, "Desktop"));
        Assert.Equal("Game: Terraria · Game window only · Windows Graphics Capture (Windows border)",
            Recorder.CaptureStatusLabel(RecordingMode.GameTriggered, "Terraria", display, "Desktop", gameWindow: true));
        Assert.Equal("Game: Terraria · Entire display Display 2 · Desktop Duplication fallback. WGC unavailable",
            Recorder.CaptureStatusLabel(RecordingMode.GameTriggered, "Terraria", display, "Desktop", gameFallback: "WGC unavailable"));
        Assert.Equal("Desktop recording · Display 2",
            Recorder.CaptureStatusLabel(RecordingMode.ManualDesktop, null, display, "Desktop"));
        Assert.Equal("Desktop recording · M34WQ",
            Recorder.CaptureStatusLabel(RecordingMode.ManualDesktop, null, "M34WQ", "Desktop"));
        Assert.Equal("Desktop",
            Recorder.CaptureStatusLabel(RecordingMode.GameTriggered, null, display, "Desktop"));
    }

    private static GameCaptureObservation Game(int id)
    {
        var owner = new WindowOwner((IntPtr)id, 10, (uint)id, 42);
        var exe = $@"C:\Games\Fixture\Game{id}.exe";
        var entry = new CatalogEntry($"test:{id}", Path.GetFileName(exe), CatalogSource.Manual, [], [exe], new());
        return new(owner, exe, new(CatalogMatchKind.Game, entry), new(owner, exe, true), true);
    }

    private sealed class Backend
    {
        public CaptureActivation? Active;
        public List<CaptureActivation> Starts { get; } = [];
        public string? StartError;
        public int Stops;
        public int Frames;

        public string? Start(CaptureActivation activation)
        {
            Assert.Null(Active);
            Assert.Equal(0, Frames);
            Starts.Add(activation);
            if (StartError == null) Active = activation;
            return StartError;
        }

        public void Stop()
        {
            Assert.NotNull(Active);
            Active = null;
            Frames = 0;
            Stops++;
        }
    }

    private static readonly MonitorInfo Display1 = new("DISPLAY1", "", 0, 0, 3440, 1440) { CaptureIdentity = "A" };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Audio_layout_restart_discards_old_frames_and_rechecks_display_permission(bool stillAllowed)
    {
        var backend = new Backend();
        var life = new RecordingLifecycle(backend.Start, backend.Stop);
        var game = Game(1);
        life.Reconcile(true, null, game, [Display1], _ => "DISPLAY1", _ => true);
        Assert.NotNull(backend.Active);
        backend.Frames = 60;
        Assert.True(Recorder.TryRetireAudioLayout(new ReplaySaveGate(), false, life.InvalidateGraph));
        Assert.Equal(0, backend.Frames);
        Assert.Equal(1, backend.Stops);
        life.Reconcile(true, null, game, [Display1], _ => "DISPLAY1", _ => stillAllowed);
        Assert.Equal(stillAllowed, backend.Active != null);
        Assert.Equal(stillAllowed ? 2 : 1, backend.Starts.Count);
    }

    [Fact]
    public void Automatic_fallback_changes_retire_the_old_buffer_and_require_current_permission()
    {
        var settings = new AppSettings
        {
            RecordingEnabled = true,
            AutomaticGameCaptureSource = AutomaticGameCaptureSource.Automatic,
            AutomaticObsFallback = AutomaticObsFallback.WholeDisplay,
            AllowedRecordingDisplays = ["A"],
            AllowRecordingDisplaysByDefault = true
        };
        var backend = new Backend();
        var game = Game(1);
        AutomaticObsFallback? applied = null;
        var lifecycle = new RecordingLifecycle(activation =>
        {
            var result = ObsAutomaticAdmission.Start(settings.AutomaticObsFallback, true, () => null,
                () => CaptureSourcePolicy.AutomaticDisplayRefusal(settings, "A"),
                method => method == CaptureEngine.MonitorBackend.ObsGame
                    ? new("OBS game frames unavailable", ObsUnavailable: true)
                    : method == CaptureEngine.MonitorBackend.GameWindowGraphics &&
                        settings.AutomaticObsFallback == AutomaticObsFallback.WholeDisplay
                        ? new("WGC item refused", WindowUnavailable: true)
                        : new(backend.Start(activation)));
            applied = result.AppliedObsFallback;
            return result.Error;
        }, () =>
        {
            backend.Stop();
            applied = null;
        });

        bool MayKeepBuffer() => applied is { } current &&
            CaptureSourcePolicy.MayContinueAutomaticObsFallback(settings, "A", current, true, false);
        void Poll()
        {
            if (applied != null && !MayKeepBuffer()) lifecycle.InvalidateGraph();
            lifecycle.Reconcile(settings.RecordingEnabled, null, game, [Display1], _ => "DISPLAY1",
                identity => CaptureSourcePolicy.AllowsGameDisplay(settings, identity, true));
        }
        string Status() => Recorder.CaptureStatusLabel(lifecycle.Mode, "Fixture", "DISPLAY1", "", obsFallback: applied);

        Poll();
        Assert.True(MayKeepBuffer());
        Assert.Contains("Entire display", Status());
        Assert.Contains("Desktop Duplication fallback. OBS game capture unavailable.", Status());
        backend.Frames = 12;
        Poll();
        Assert.Equal(12, backend.Frames);

        settings.AutomaticObsFallback = AutomaticObsFallback.GameWindow;
        Assert.False(MayKeepBuffer());
        Poll();
        Assert.Equal(0, backend.Frames);
        Assert.Equal(1, backend.Stops);
        Assert.True(MayKeepBuffer());
        Assert.Contains("Game window only", Status());
        Assert.Contains("OBS game capture unavailable.", Status());
        Assert.DoesNotContain("contention", Status(), StringComparison.OrdinalIgnoreCase);

        settings.AutomaticObsFallback = AutomaticObsFallback.None;
        Assert.False(MayKeepBuffer());
        Poll();
        Assert.Null(backend.Active);
        Assert.Equal(2, backend.Stops);
        Assert.Equal(RecordingMode.Recovering, lifecycle.Mode);

        settings.AutomaticObsFallback = AutomaticObsFallback.WholeDisplay;
        lifecycle.Reset(forgetGame: false);
        Poll();
        Assert.True(MayKeepBuffer());
        CaptureSourcePolicy.SetDisplayPermission(settings, "A", false);
        Assert.False(MayKeepBuffer());
        Poll();
        Assert.Null(backend.Active);
        Assert.Equal(3, backend.Stops);
        Assert.Equal(RecordingMode.Unavailable, lifecycle.Mode);
        Assert.True(lifecycle.DisplayDenied);

        CaptureSourcePolicy.SetDisplayPermission(settings, "A", true);
        Poll();
        Assert.True(MayKeepBuffer());
        settings.RecordingEnabled = false;
        Assert.False(MayKeepBuffer());
        Poll();
        Assert.Null(backend.Active);
        Assert.Equal(4, backend.Stops);
        Assert.Equal(RecordingMode.Off, lifecycle.Mode);
    }

    private sealed class RecoveryClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public void Advance(int seconds) => _timestamp += TimeSpan.FromSeconds(seconds).Ticks;
    }

    [Fact]
    public void Transient_failure_retries_same_display_with_bounded_backoff_and_checks_consent()
    {
        var backend = new Backend { StartError = "Device temporarily unavailable" };
        var clock = new RecoveryClock();
        var lifecycle = new RecordingLifecycle(backend.Start, backend.Stop, clock);
        bool allowed = true;
        void Poll() => lifecycle.Reconcile(true, null, Game(1), [Display1], _ => "DISPLAY1", _ => allowed);
        Poll();
        Assert.Equal(RecordingMode.Recovering, lifecycle.Mode);
        clock.Advance(1);
        Poll();
        Assert.Single(backend.Starts);
        clock.Advance(1);
        Poll();
        Assert.Equal(2, backend.Starts.Count);
        clock.Advance(3);
        Poll();
        Assert.Equal(2, backend.Starts.Count);
        clock.Advance(1);
        backend.StartError = null;
        Poll();
        Assert.Equal(RecordingMode.GameTriggered, lifecycle.Mode);
        backend.Frames = 100;
        lifecycle.FailActive("Device lost");
        Assert.Equal(0, backend.Frames);
        Assert.Null(backend.Active);
        clock.Advance(30);
        allowed = false;
        Poll();
        Assert.Equal(RecordingMode.Unavailable, lifecycle.Mode);
        Assert.Equal(3, backend.Starts.Count);
        allowed = true;
        Poll();
        Assert.Equal(RecordingMode.GameTriggered, lifecycle.Mode);
        Assert.Equal("A", backend.Active?.Display.Identity);
    }
    private static readonly MonitorInfo Display2 = new("DISPLAY2", "", -1920, 0, 1920, 1080) { CaptureIdentity = "B" };

    [Fact]
    public void Recovery_caps_retries_resets_after_health_and_stops_while_paused()
    {
        var backend = new Backend { StartError = "Temporary device failure" };
        var clock = new RecoveryClock();
        var lifecycle = new RecordingLifecycle(backend.Start, backend.Stop, clock);
        void Poll(bool enabled = true) =>
            lifecycle.Reconcile(enabled, null, Game(1), [Display1], _ => "DISPLAY1", _ => true);
        Poll();
        foreach (int delay in new[] { 2, 4, 8, 16, 30, 30 })
        {
            int starts = backend.Starts.Count;
            clock.Advance(delay - 1);
            Poll();
            Assert.Equal(starts, backend.Starts.Count);
            clock.Advance(1);
            Poll();
            Assert.Equal(starts + 1, backend.Starts.Count);
        }

        backend.StartError = null;
        clock.Advance(30);
        Poll();
        lifecycle.MarkHealthy();
        lifecycle.FailActive("Display mode changed");
        clock.Advance(2);
        Poll();
        Assert.Equal(RecordingMode.GameTriggered, lifecycle.Mode);
        Assert.Equal("A", backend.Active?.Display.Identity);
        lifecycle.FailActive("Suspended");
        int beforePause = backend.Starts.Count;
        clock.Advance(30);
        Poll(false);
        Assert.Equal(RecordingMode.Off, lifecycle.Mode);
        Assert.Equal(beforePause, backend.Starts.Count);
        Poll();
        Assert.Equal(RecordingMode.GameTriggered, lifecycle.Mode);
        Assert.Equal(beforePause + 1, backend.Starts.Count);
    }

    [Fact]
    public void Permission_denial_never_opens_the_backend_on_later_polls()
    {
        var backend = new Backend();
        var clock = new RecoveryClock();
        var lifecycle = new RecordingLifecycle(backend.Start, backend.Stop, clock);
        for (int i = 0; i < 4; i++)
        {
            lifecycle.Reconcile(true, null, Game(1), [Display1], _ => "DISPLAY1", _ => false);
            Assert.Equal(RecordingMode.Unavailable, lifecycle.Mode);
            Assert.Contains("permission", lifecycle.Error);
            clock.Advance(60);
        }
        Assert.Empty(backend.Starts);
    }

    [Theory]
    [InlineData("DISPLAY1", false)]
    [InlineData("DISPLAY2", false)]
    [InlineData("DISPLAY1", true)]
    [InlineData("DISPLAY2", true)]
    public void Catalog_game_starts_on_its_window_display_in_windowed_or_borderless_mode(string device, bool fullscreen)
    {
        var backend = new Backend();
        var lifecycle = new RecordingLifecycle(backend.Start, backend.Stop);
        var fixture = Game(1);
        var game = GameDetector.Observe(fixture.Owner, fixture.Executable, fixture.Match, fullscreen, new HashSet<string>());
        lifecycle.Reconcile(true, null, game, [Display1, Display2], owner =>
        {
            Assert.Equal(game.Owner, owner);
            return device;
        }, _ => true);
        Assert.Equal(RecordingMode.GameTriggered, lifecycle.Mode);
        Assert.Equal(device, backend.Active?.Display.Device);
    }

    [Fact]
    public void Game_moves_to_second_display_with_a_fresh_buffer_and_retains_identity_during_Discord_focus()
    {
        var backend = new Backend();
        var lifecycle = new RecordingLifecycle(backend.Start, backend.Stop);
        var game = Game(1);
        var discord = GameDetector.Observe(Game(2).Owner, @"C:\Apps\Discord.exe",
            new(CatalogMatchKind.Companion), false, new HashSet<string>());
        string device = "DISPLAY1";
        var retained = GameDetector.ResolveEligibleGame(game, discord, _ => true, () => [], (_, _) => game.Match);
        void Poll(GameCaptureObservation? observation) =>
            lifecycle.Reconcile(true, null, observation, [Display1, Display2], _ => device, _ => true);
        Poll(game);
        backend.Frames = 600;
        Poll(retained);
        Assert.Equal(600, backend.Frames);
        Assert.Single(backend.Starts);
        device = "DISPLAY2";
        Poll(retained);
        Assert.Equal(1, backend.Stops);
        Assert.Equal(0, backend.Frames);
        Assert.Equal(game.Owner, backend.Active?.GameOwner);
        Assert.Equal("B", backend.Active?.Display.Identity);
        Poll(null);
        Assert.Equal(RecordingMode.Armed, lifecycle.Mode);
        Assert.Null(backend.Active);
    }

    [Fact]
    public void Two_running_games_follow_authorized_foreground_in_both_directions()
    {
        var backend = new Backend();
        var clock = new RecoveryClock();
        var lifecycle = new RecordingLifecycle(backend.Start, backend.Stop, clock);
        var handoff = new ForegroundGameHandoff(clock);
        var first = Game(1);
        var second = Game(2);
        var discord = GameDetector.Observe(Game(3).Owner, @"C:\Apps\Discord.exe",
            new(CatalogMatchKind.Companion), false, new HashSet<string>());
        MonitorInfo[] displays = [Display1, Display2];
        bool allowSecondDisplay = false, secondOwnerCurrent = true;
        string DisplayOf(WindowOwner owner) => owner == first.Owner ? "DISPLAY1" : "DISPLAY2";
        bool AllowsDisplay(string identity) => identity == "A" || allowSecondDisplay;
        string? AuthorizedDisplay(GameCaptureObservation game) =>
            CaptureSourcePolicy.ResolveGameDisplay(game, displays, DisplayOf)?.CaptureIdentity is { } identity &&
                AllowsDisplay(identity) ? identity : null;
        CatalogMatch Match(string path, bool foreground) => path == first.Executable ? first.Match : second.Match;
        GameCaptureObservation? observed = null;
        void Poll(GameCaptureObservation foreground, bool advance = true)
        {
            observed = GameDetector.ResolveEligibleGame(observed, foreground, owner => owner != second.Owner || secondOwnerCurrent,
                () => [], Match, (retained, next) => handoff.PreferForeground(retained, next, AuthorizedDisplay));
            lifecycle.Reconcile(true, null, observed, displays, DisplayOf, AllowsDisplay);
            if (advance) clock.Advance(2);
        }

        Poll(first);
        backend.Frames = 600;
        Poll(second);
        Poll(second);
        Assert.Equal(first.Owner, backend.Active?.GameOwner);
        allowSecondDisplay = true;
        Poll(second, advance: false);
        Poll(second, advance: false);
        Assert.Equal(first.Owner, backend.Active?.GameOwner);
        Poll(discord);
        Poll(second);
        secondOwnerCurrent = false;
        Poll(second);
        secondOwnerCurrent = true;
        Assert.Equal(first.Owner, backend.Active?.GameOwner);
        Assert.Equal(600, backend.Frames);
        Poll(second);
        Assert.Equal(first.Owner, backend.Active?.GameOwner);
        Poll(second);
        Assert.Equal(second.Owner, backend.Active?.GameOwner);
        Assert.Equal("B", backend.Active?.Display.Identity);
        Assert.Equal(0, backend.Frames);
        Poll(first);
        Poll(first);
        Assert.Equal(first.Owner, backend.Active?.GameOwner);
        Assert.Equal("A", backend.Active?.Display.Identity);
        Assert.Equal(3, backend.Starts.Count);
        Assert.Equal(2, backend.Stops);
    }

    [Fact]
    public void Same_display_handoff_and_process_relaunch_start_new_replay_buffers()
    {
        var backend = new Backend();
        var clock = new RecoveryClock();
        var lifecycle = new RecordingLifecycle(backend.Start, backend.Stop, clock);
        var handoff = new ForegroundGameHandoff(clock);
        var first = Game(1);
        var second = Game(2);
        var reopenedOwner = second.Owner with { Started = second.Owner.Started + 1 };
        var current = new HashSet<WindowOwner> { first.Owner, second.Owner };
        GameCaptureObservation? retained = null;
        CatalogMatch Match(string path, bool _) => path == first.Executable ? first.Match : second.Match;
        void Poll(GameCaptureObservation? foreground, params PassiveGameWindow[] visible)
        {
            retained = GameDetector.ResolveEligibleGame(retained, foreground, current.Contains,
                () => visible, Match, (old, next) => handoff.PreferForeground(old, next, _ => "A"));
            lifecycle.Reconcile(true, null, retained, [Display1], _ => Display1.DeviceName, _ => true);
        }

        Poll(first);
        backend.Frames = 90;
        Poll(second);
        Assert.Equal(first.Owner, backend.Active?.GameOwner);
        clock.Advance(1);
        Poll(second);
        Assert.Equal(second.Owner, backend.Active?.GameOwner);
        Assert.Equal(0, backend.Frames);
        backend.Frames = 120;

        // Discord/desktop focus cannot replace an open game or reset its replay.
        Poll(null);
        Assert.Equal(second.Owner, backend.Active?.GameOwner);
        Assert.Equal(120, backend.Frames);

        current.Clear();
        Poll(null, new PassiveGameWindow(second.Owner, second.Executable, 100));
        Assert.Null(backend.Active);
        Assert.Equal(RecordingMode.Armed, lifecycle.Mode);

        current.Add(reopenedOwner);
        Poll(null, new PassiveGameWindow(reopenedOwner, second.Executable, 100));
        Assert.Equal(reopenedOwner, backend.Active?.GameOwner);
        Assert.Equal(0, backend.Frames);
        Assert.Equal(3, backend.Starts.Count);
        Assert.Equal(2, backend.Stops);
    }

    [Fact]
    public void Idle_off_unverified_and_unauthorized_sources_cannot_start_capture()
    {
        var backend = new Backend();
        var lifecycle = new RecordingLifecycle(backend.Start, backend.Stop);
        var game = Game(1);
        lifecycle.Reconcile(false, "A", game, [], _ => throw new InvalidOperationException(), _ => true);
        Assert.Equal(RecordingMode.Off, lifecycle.Mode);
        lifecycle.Reconcile(true, null, null, [], _ => throw new InvalidOperationException(), _ => true);
        Assert.Equal(RecordingMode.Armed, lifecycle.Mode);
        lifecycle.Reconcile(true, null, game, [Display1, Display2], _ => "DISPLAY2", identity => identity == "A");
        Assert.Equal(RecordingMode.Unavailable, lifecycle.Mode);
        lifecycle.Reconcile(true, null, game, [Display1], _ => null, _ => true);
        Assert.Equal(RecordingMode.Unavailable, lifecycle.Mode);
        lifecycle.Reconcile(true, null, game with { Target = null }, [Display1], _ => "DISPLAY1", _ => true);
        Assert.Equal(RecordingMode.Armed, lifecycle.Mode);
        Assert.Empty(backend.Starts);
    }

    [Fact]
    public void Disconnect_with_automatic_Windows_relocation_never_redirects_the_active_game()
    {
        var backend = new Backend();
        var lifecycle = new RecordingLifecycle(backend.Start, backend.Stop);
        var game = Game(1);
        lifecycle.Reconcile(true, null, game, [Display1, Display2], _ => "DISPLAY2", _ => true);
        lifecycle.Reconcile(true, null, null, [Display1], _ => null, _ => true);
        Assert.Null(backend.Active);
        lifecycle.Reset(forgetGame: false);
        var relocated = game with
        {
            Owner = game.Owner with { Handle = (IntPtr)99 },
            Target = game.Target! with { Owner = game.Owner with { Handle = (IntPtr)99 } },
        };
        lifecycle.Reconcile(true, null, relocated, [Display1], _ => "DISPLAY1", _ => true);
        Assert.Equal(RecordingMode.Unavailable, lifecycle.Mode);
        Assert.Null(backend.Active);
        lifecycle.Reconcile(true, null, relocated, [Display1, Display2 with { CaptureIdentity = "Replacement" }], _ => "DISPLAY1", _ => true);
        Assert.Single(backend.Starts);
        lifecycle.Reconcile(true, null, game, [Display1, Display2], _ => "DISPLAY2", _ => true);
        Assert.Equal("B", backend.Active?.Display.Identity);
    }

    [Fact]
    public void Temporary_manual_capture_restarts_on_the_current_game_display_when_stopped()
    {
        var backend = new Backend();
        var lifecycle = new RecordingLifecycle(backend.Start, backend.Stop);
        var game = Game(1);
        void Poll(bool enabled, string? manual, string device) =>
            lifecycle.Reconcile(enabled, manual, game, [Display1, Display2], _ => device, _ => true);
        Poll(true, null, "DISPLAY1");
        backend.Frames = 600;
        Poll(true, "A", "DISPLAY1");
        Assert.Equal(RecordingMode.ManualDesktop, lifecycle.Mode);
        Assert.Null(backend.Active?.GameOwner);
        Assert.Equal(0, backend.Frames);
        Poll(true, "A", "DISPLAY2");
        Assert.Equal("A", backend.Active?.Display.Identity);
        Poll(true, null, "DISPLAY2");
        Assert.Equal(RecordingMode.GameTriggered, lifecycle.Mode);
        Assert.Equal("B", backend.Active?.Display.Identity);
        Poll(false, "A", "DISPLAY2");
        Assert.Equal(RecordingMode.Off, lifecycle.Mode);
        Assert.Null(backend.Active);
        Assert.Equal(3, backend.Starts.Count);
        Assert.Equal(3, backend.Stops);
    }

    [Fact]
    public void Obs_hook_keeps_exact_game_replay_across_allowed_displays_only()
    {
        var backend = new Backend();
        var lifecycle = new RecordingLifecycle(backend.Start, backend.Stop);
        var game = Game(1);
        void Poll(string device, GameCaptureObservation? observation, bool allowed = true, string? manual = null) =>
            lifecycle.Reconcile(true, manual, observation, [Display1, Display2], _ => device,
                identity => identity == "A" || allowed, retainGameAcrossDisplays: true);
        Poll("DISPLAY1", game);
        backend.Frames = 120;
        Poll("DISPLAY2", game);
        Poll("DISPLAY1", game);
        Assert.Equal(120, backend.Frames);
        Assert.Single(backend.Starts);
        Assert.Equal(0, backend.Stops);
        Poll("DISPLAY2", game, allowed: false);
        Assert.Equal(RecordingMode.Unavailable, lifecycle.Mode);
        Assert.Null(backend.Active);
        Assert.Equal(1, backend.Stops);
        Poll("DISPLAY2", game);
        backend.Frames = 90;
        Poll("DISPLAY1", Game(2));
        Assert.Equal(0, backend.Frames);
        Assert.Equal(Game(2).Owner, backend.Active?.GameOwner);
        Poll("DISPLAY1", Game(2), manual: "A");
        Assert.Equal(RecordingMode.ManualDesktop, lifecycle.Mode);
        Poll("DISPLAY1", Game(2));
        Poll("DISPLAY1", null);
        Assert.Equal(RecordingMode.Armed, lifecycle.Mode);
        Assert.Null(backend.Active);
    }

    [Fact]
    public void Obs_host_failure_stops_capture_without_desktop_or_other_game_substitution()
    {
        var backend = new Backend();
        var lifecycle = new RecordingLifecycle(backend.Start, backend.Stop, canRetry: () => false);
        var game = Game(1);
        void Poll(GameCaptureObservation? observation) =>
            lifecycle.Reconcile(true, null, observation, [Display1, Display2], _ => "DISPLAY1",
                _ => true, retainGameAcrossDisplays: true);
        Poll(game);
        Assert.Single(backend.Starts);
        // Host crash, device loss or released target reported as an active source loss.
        lifecycle.FailActive("OBS game capture was interrupted.");
        Assert.Null(backend.Active);
        Assert.Equal(RecordingMode.Unavailable, lifecycle.Mode);
        Poll(game);
        Assert.Null(backend.Active);
        Assert.Equal("OBS game capture was interrupted.", lifecycle.Error);
        Assert.Single(backend.Starts);
        Assert.All(backend.Starts, start => Assert.Equal(game.Owner, start.GameOwner));
        // A stale target that is no longer eligible arms instead of capturing a desktop.
        Poll(null);
        Assert.Equal(RecordingMode.Armed, lifecycle.Mode);
        Assert.Null(backend.Active);
        Assert.Single(backend.Starts);
    }

    [Fact]
    public void Obs_loss_message_distinguishes_close_replacement_permission_and_capture_failure()
    {
        Assert.True(Recorder.ObsDepartureNeedsNoRetry(Muninn.Recording.Obs.TargetVerdict.NoWindow, false));
        Assert.True(Recorder.ObsDepartureNeedsNoRetry(Muninn.Recording.Obs.TargetVerdict.ProcessGone, false));
        Assert.False(Recorder.ObsDepartureNeedsNoRetry(Muninn.Recording.Obs.TargetVerdict.NoWindow, true));
        Assert.False(Recorder.ObsDepartureNeedsNoRetry(Muninn.Recording.Obs.TargetVerdict.ProcessGone, true));
        Assert.False(Recorder.ObsDepartureNeedsNoRetry(Muninn.Recording.Obs.TargetVerdict.Admitted, false));
        Assert.False(Recorder.ObsDepartureNeedsNoRetry(Muninn.Recording.Obs.TargetVerdict.WindowReused, false));
        Assert.Equal("The game window closed.", Recorder.ObsLossDescription(Muninn.Recording.Obs.TargetVerdict.NoWindow, false));
        Assert.Equal("The game window closed.", Recorder.ObsLossDescription(Muninn.Recording.Obs.TargetVerdict.ProcessGone, false));
        Assert.Contains("replaced", Recorder.ObsLossDescription(Muninn.Recording.Obs.TargetVerdict.WindowReused, true));
        Assert.Contains("display", Recorder.ObsLossDescription(Muninn.Recording.Obs.TargetVerdict.Admitted, false));
        Assert.Equal("OBS game capture was interrupted.", Recorder.ObsLossDescription(Muninn.Recording.Obs.TargetVerdict.Admitted, true));
    }

    [Fact]
    public void Missing_manual_display_never_falls_through_to_game()
    {
        var backend = new Backend();
        var lifecycle = new RecordingLifecycle(backend.Start, backend.Stop);
        lifecycle.Reconcile(true, "B", Game(1), [Display1, Display2], _ => "DISPLAY1", _ => true);
        lifecycle.Reconcile(true, "B", Game(1), [Display1], _ => "DISPLAY1", _ => true);
        Assert.Equal(RecordingMode.Unavailable, lifecycle.Mode);
        Assert.Null(backend.Active);
        Assert.Single(backend.Starts);
    }

    [Fact]
    public void Fixed_window_keeps_replay_when_geometry_changes_on_same_display_and_denies_other_display()
    {
        var backend = new Backend();
        var settings = new AppSettings
        {
            AutomaticGameCaptureSource = AutomaticGameCaptureSource.GameWindowOnly,
            AllowRecordingDisplaysByDefault = false,
            AllowedRecordingDisplays = ["A"],
        };
        var game = Game(1);
        var lifecycle = new RecordingLifecycle(activation => CaptureSourcePolicy.StartGame(
            settings.AutomaticGameCaptureSource, () => null, method =>
            {
                Assert.Equal(CaptureEngine.MonitorBackend.GameWindowGraphics, method);
                return new(backend.Start(activation));
            }).Error, backend.Stop);

        void Poll(GameCaptureObservation observation, MonitorInfo current, string? device) =>
            lifecycle.Reconcile(true, null, observation, [current, Display2], _ => device,
                identity => CaptureSourcePolicy.AllowsGameDisplay(settings, identity,
                    windowOptionsAvailable: false, explicitWgcAvailable: true));

        Poll(game, Display1, Display1.DeviceName);
        backend.Frames = 600;
        Poll(game with { IsForeground = false }, Display1, Display1.DeviceName);
        Poll(game, Display1 with { Width = 2560, Height = 1080 }, Display1.DeviceName);
        Assert.Equal(RecordingMode.GameTriggered, lifecycle.Mode);
        Assert.Equal(600, backend.Frames);
        Assert.Single(backend.Starts);
        Assert.Equal(0, backend.Stops);

        Poll(game, Display1, Display2.DeviceName);
        Assert.True(lifecycle.DisplayDenied);
        Assert.Null(backend.Active);
        Assert.Equal(0, backend.Frames);
        Assert.Single(backend.Starts);

        Poll(game, Display1, Display1.DeviceName);
        Assert.Equal(2, backend.Starts.Count);
        Assert.Equal(0, backend.Frames);
        Assert.Equal(game.Owner, backend.Active?.GameOwner);
    }

    [Fact]
    public void Hidden_target_retires_replay_and_requires_a_new_authorized_graph_without_failure_backoff()
    {
        foreach (var loss in new[] { CaptureEngine.VideoLoss.WindowHidden, CaptureEngine.VideoLoss.WindowMinimized })
        {
            var backend = new Backend();
            var lifecycle = new RecordingLifecycle(backend.Start, backend.Stop);
            void Poll(bool visible, bool permitted) => lifecycle.Reconcile(true, null, visible ? Game(1) : null,
                [Display1], _ => Display1.DeviceName, _ => permitted);
            Poll(true, true);
            backend.Frames = 600;
            Assert.False(lifecycle.RetireHiddenWindow(CaptureEngine.VideoLoss.FrameTimeout));
            Assert.False(lifecycle.RetireHiddenWindow(CaptureEngine.VideoLoss.DisplayChanged));
            Assert.Equal(600, backend.Frames);
            Assert.True(lifecycle.RetireHiddenWindow(loss));
            Poll(true, true); // already restored before the next observation
            Assert.Equal(2, backend.Starts.Count);
            Assert.Equal(0, backend.Frames);
            Assert.True(lifecycle.RetireHiddenWindow(loss));
            Poll(false, true);
            Assert.Equal(RecordingMode.Armed, lifecycle.Mode);
            Assert.Null(lifecycle.Error);
            Poll(true, false);
            Assert.True(lifecycle.DisplayDenied);
            Assert.Equal(2, backend.Starts.Count);
            Poll(true, true);
            Assert.Equal(3, backend.Starts.Count);
            Assert.Equal(Game(1).Owner, backend.Active?.GameOwner);
        }
    }

    [Fact]
    public void Native_invalidation_restarts_even_if_game_returns_to_same_display_between_ticks()
    {
        var backend = new Backend();
        var lifecycle = new RecordingLifecycle(backend.Start, backend.Stop);
        void Poll() => lifecycle.Reconcile(true, null, Game(1), [Display1], _ => "DISPLAY1", _ => true);
        Poll();
        backend.Frames = 600;
        lifecycle.InvalidateGraph();
        Poll();
        Assert.Equal(2, backend.Starts.Count);
        Assert.Equal(1, backend.Stops);
        Assert.Equal(0, backend.Frames);
        lifecycle.FailActive("Source stopped");
        Poll();
        Assert.Equal("Source stopped", lifecycle.Error);
        Assert.Equal(2, backend.Starts.Count);
        lifecycle.Reset();
        backend.StartError = "Start failed";
        Poll();
        Poll();
        Assert.Equal("Start failed", lifecycle.Error);
        Assert.Equal(3, backend.Starts.Count);
    }

    [Fact]
    public void Revalidation_does_not_promote_a_folder_candidate_and_refreshes_a_verified_name()
    {
        var game = Game(1);
        var folder = game.Match.Entry! with { Source = CatalogSource.Folder };
        Assert.Null(CaptureSourcePolicy.RefreshEligibleGame(game, _ => true,
            (_, _) => new(CatalogMatchKind.Candidate, folder)));

        var renamed = folder with { Rules = new(DisplayName: "Renamed") };
        var current = CaptureSourcePolicy.RefreshEligibleGame(game with { IsForeground = false }, _ => true,
            (_, foreground) =>
            {
                Assert.False(foreground);
                return new(CatalogMatchKind.Game, renamed);
            });
        Assert.Equal(game.Owner, current?.VerifiedTarget?.Owner);
        Assert.Equal("Renamed", current?.VerifiedTarget?.Game);
    }

    [Theory]
    [InlineData((int)CatalogMatchKind.Ignored)]
    [InlineData((int)CatalogMatchKind.Inactive)]
    [InlineData((int)CatalogMatchKind.Companion)]
    [InlineData((int)CatalogMatchKind.Launcher)]
    [InlineData((int)CatalogMatchKind.Unknown)]
    public void Disabled_unowned_and_companion_windows_cannot_activate(int matchKind)
    {
        var game = Game(1);
        Assert.True(CaptureSourcePolicy.IsEligibleGame(game with { IsForeground = false }, _ => true, (_, _) => game.Match));
        Assert.False(CaptureSourcePolicy.IsEligibleGame(game, _ => false, (_, _) => game.Match));
        Assert.False(CaptureSourcePolicy.IsEligibleGame(game, _ => true, (_, _) => game.Match with { Kind = (CatalogMatchKind)matchKind }));
    }
}
