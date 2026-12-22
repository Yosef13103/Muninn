using Muninn.Recording;
using Backend = Muninn.Recording.CaptureEngine.MonitorBackend;

namespace Muninn.Tests;

public sealed class CaptureSourcePolicyTests
{
    [Fact]
    public void Production_game_routes_skip_window_capture_and_preserve_window_only_privacy()
    {
        Assert.False(CaptureSourcePolicy.GameWindowOptionsAvailable);
        Assert.False(CaptureSourcePolicy.ExplicitGameWindowOptionsAvailable);
        var fresh = AppSettings.Parse("{}");
        Assert.Equal(AutomaticGameCaptureSource.Automatic, fresh.AutomaticGameCaptureSource);
        Assert.Equal(new[] { Backend.ObsGame, Backend.MonitorOnlyDuplication },
            GameCaptureRouting.Plan(fresh.AutomaticGameCaptureSource, fresh.AutomaticObsFallback, CaptureSourcePolicy.GameWindowOptionsAvailable));
        var previous = AppSettings.Parse("""{"AutomaticGameCaptureSource":1}""");
        Assert.Equal(AutomaticGameCaptureSource.ObsGameHook, previous.AutomaticGameCaptureSource);
        Assert.Equal(new[] { Backend.ObsGame }, GameCaptureRouting.Plan(previous.AutomaticGameCaptureSource, null, false));
        Assert.False(CaptureSourcePolicy.HasExplicitDisplayPermission(previous, "unapproved"));
    }

    [Fact]
    public void Windows10_uses_individual_grants_without_confirmation_or_broad_fallback()
    {
        var settings = new AppSettings { AutomaticGameCaptureSource = AutomaticGameCaptureSource.Automatic,
            AllowRecordingDisplaysByDefault = true, Windows10GameDisplayIdentity = "A" };
        Assert.False(CaptureSourcePolicy.AllowsGameDisplay(settings, "A", false));
        CaptureSourcePolicy.SetDisplayPermission(settings, "A", true);
        Assert.True(CaptureSourcePolicy.AllowsGameDisplay(settings, "a", false));
        Assert.False(CaptureSourcePolicy.AllowsGameDisplay(settings, "B", false));
        CaptureSourcePolicy.SetDisplayPermission(settings, "B", true);
        Assert.True(CaptureSourcePolicy.AllowsGameDisplay(settings, "B", false));
        foreach (var source in new[] { AutomaticGameCaptureSource.GameWindowOnly, AutomaticGameCaptureSource.AllowDisplayFallback,
                     (AutomaticGameCaptureSource)999 })
        {
            settings.AutomaticGameCaptureSource = source;
            Assert.Equal(source != (AutomaticGameCaptureSource)999, CaptureSourcePolicy.AllowsGameDisplay(settings, "A", false, explicitWgcAvailable: true));
            Assert.False(CaptureSourcePolicy.AllowsGameDisplay(settings, "A", false, explicitWgcAvailable: false));
            Assert.False(CaptureSourcePolicy.AllowsGameDisplay(settings, "other", false, explicitWgcAvailable: true));
        }
        settings.AutomaticGameCaptureSource = AutomaticGameCaptureSource.Automatic;
        CaptureSourcePolicy.SetDisplayPermission(settings, "A", false);
        Assert.False(CaptureSourcePolicy.AllowsGameDisplay(settings, "A", false));
        Assert.True(CaptureSourcePolicy.AllowsGameDisplay(settings, "B", false));
    }

    [Theory]
    [InlineData(19044, false)]
    [InlineData(19045, true)]
    [InlineData(22000, true)]
    public void Explicit_wgc_capability_is_independent_of_automatic_route(int build, bool supported)
    {
        Assert.Equal(supported, CaptureSourcePolicy.SupportsExplicitGameWindow(build));
        Assert.Equal(supported, CaptureSourcePolicy.CanSelectGameSource(AutomaticGameCaptureSource.GameWindowOnly, supported));
        Assert.Equal(supported, CaptureSourcePolicy.CanSelectGameSource(AutomaticGameCaptureSource.AllowDisplayFallback, supported));
        Assert.True(CaptureSourcePolicy.CanSelectGameSource(AutomaticGameCaptureSource.Automatic, supported));
    }

    [Fact]
    public void Legacy_default_retirement_and_stale_grant_do_not_manufacture_permission()
    {
        var settings = new AppSettings { AllowRecordingDisplaysByDefault = true, AllowedRecordingDisplays = ["A"] };
        Assert.True(Recorder.TryUpdateDisplayPermission(settings, s =>
        {
            s.AllowRecordingDisplaysByDefault = false;
            s.AllowedRecordingDisplays = ["A", "B"];
        }, _ => true));
        Assert.Equal(new[] { "A" }, settings.AllowedRecordingDisplays);
        int saves = 0;
        Assert.False(Recorder.TryUpdateDisplayPermission(settings, s => CaptureSourcePolicy.SetDisplayPermission(s, "B", true),
            _ => { saves++; return true; }, connected: () => []));
        Assert.Equal(0, saves);
        Assert.Equal(new[] { "A" }, settings.AllowedRecordingDisplays);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Game_window_only_starts_fixed_hwnd_wgc_and_never_falls_back(bool available)
    {
        var result = CaptureSourcePolicy.StartGame(AutomaticGameCaptureSource.GameWindowOnly, () => null, backend =>
        {
            Assert.Equal(Backend.GameWindowGraphics, backend);
            return available ? default : new("WGC unavailable", WindowUnavailable: true);
        });
        Assert.Equal(available ? null : "WGC unavailable", result.Error);
        Assert.Null(result.FallbackReason);
    }

    [Theory]
    [InlineData(true, (int)Backend.GameWindowGraphics)]
    [InlineData(false, (int)Backend.MonitorOnlyDuplication)]
    public void Automatic_hook_refusal_is_kept_and_selects_the_next_source_for_the_os(bool windowOptions, int expected)
    {
        int validations = 0;
        var calls = new List<Backend>();
        var result = CaptureSourcePolicy.StartGame(AutomaticGameCaptureSource.Automatic,
            () => { validations++; return null; }, backend => { calls.Add(backend); return default; },
            new(windowOptions, () => "Hook refused", () => null));
        Assert.Equal(new[] { (Backend)expected }, calls);
        Assert.Equal(new GameCaptureStart(null, HookRefusal: "Hook refused"), result);
        Assert.Equal(2, validations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Automatic_prefers_an_eligible_hook_on_both_systems(bool windowOptions)
    {
        var calls = new List<Backend>();
        var result = CaptureSourcePolicy.StartGame(AutomaticGameCaptureSource.Automatic, () => null,
            backend => { calls.Add(backend); return default; },
            new(windowOptions, () => null, () => throw new InvalidOperationException("Display scope not needed")));
        Assert.Equal(new[] { Backend.ObsGame }, calls);
        Assert.Equal(default, result);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Automatic_hook_start_failure_continues_only_after_a_source_refusal(bool windowOptions, bool unavailable)
    {
        var calls = new List<Backend>();
        var result = CaptureSourcePolicy.StartGame(AutomaticGameCaptureSource.Automatic, () => null, backend =>
        {
            calls.Add(backend);
            return backend == Backend.ObsGame ? new("Hook failed", WindowUnavailable: unavailable) : default;
        }, new(windowOptions, () => null, () => null));
        var next = windowOptions ? Backend.GameWindowGraphics : Backend.MonitorOnlyDuplication;
        Assert.Equal(unavailable ? new[] { Backend.ObsGame, next } : new[] { Backend.ObsGame }, calls);
        Assert.Equal(unavailable ? new GameCaptureStart(null, HookRefusal: "Hook failed") : new("Hook failed"), result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Automatic_revalidates_owner_and_permission_after_a_failed_hook(bool windowOptions)
    {
        var settings = new AppSettings { AllowRecordingDisplaysByDefault = false, AllowedRecordingDisplays = ["fixture"] };
        var calls = new List<Backend>();
        var result = CaptureSourcePolicy.StartGame(AutomaticGameCaptureSource.Automatic,
            () => CaptureSourcePolicy.AllowsGameDisplay(settings, "fixture", windowOptions) ? null : "Permission denied", backend =>
            {
                calls.Add(backend);
                CaptureSourcePolicy.SetDisplayPermission(settings, "fixture", false);
                return new("Hook failed", WindowUnavailable: true);
            }, new(windowOptions, () => null, () => null));
        Assert.Equal(new[] { Backend.ObsGame }, calls);
        Assert.Equal("Permission denied", result.Error);
        Assert.Equal("Hook failed", result.HookRefusal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Windows11_automatic_window_failure_never_widens_to_a_granted_display(bool unavailable)
    {
        var calls = new List<Backend>();
        var result = CaptureSourcePolicy.StartGame(AutomaticGameCaptureSource.Automatic, () => null, backend =>
        {
            calls.Add(backend);
            return new("WGC failed", WindowUnavailable: unavailable);
        }, new(true, () => "Hook refused", () => null));
        Assert.Equal(new[] { Backend.GameWindowGraphics }, calls);
        Assert.Equal("WGC failed", result.Error);
        Assert.Null(result.FallbackReason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Windows10_automatic_display_requires_an_individual_grant_not_broad_permission(bool granted)
    {
        var settings = new AppSettings { AllowRecordingDisplaysByDefault = true, AllowedRecordingDisplays = granted ? ["fixture"] : ["other"] };
        Assert.True(CaptureSourcePolicy.AllowsRecordingDisplay(settings, "fixture"));
        var calls = new List<Backend>();
        // Deliberately permissive validation: the display scope check must stand alone.
        var result = CaptureSourcePolicy.StartGame(AutomaticGameCaptureSource.Automatic, () => null,
            backend => { calls.Add(backend); return default; },
            new(false, () => "Hook refused", () => CaptureSourcePolicy.AutomaticDisplayRefusal(settings, "fixture")));
        Assert.Equal(granted ? new[] { Backend.MonitorOnlyDuplication } : [], calls);
        Assert.Equal(granted, result.Error == null);
        Assert.Equal("Hook refused", result.HookRefusal);
    }

    [Theory]
    [InlineData((int)Backend.ObsGame, true)]
    [InlineData((int)Backend.GameDisplayFallback, true)]
    [InlineData((int)Backend.MonitorOnlyDuplication, true)]
    [InlineData((int)Backend.GameWindowGraphics, false)]
    public void Individual_consent_is_required_for_the_actual_game_source(int backend, bool required)
    {
        Assert.Equal(required, CaptureSourcePolicy.RequiresIndividualGameDisplay((Backend)backend));
    }

    [Fact]
    public void Automatic_without_a_verified_route_fails_closed()
    {
        Assert.NotNull(CaptureSourcePolicy.StartGame(AutomaticGameCaptureSource.Automatic, () => null,
            _ => throw new InvalidOperationException("Must not guess a source order")).Error);
    }

    [Fact]
    public void Automatic_settings_describe_the_missing_choice_on_each_os()
    {
        Assert.Contains("OBS game capture first", CaptureSourcePolicy.AutomaticSourceNote(true));
        Assert.DoesNotContain("WGC", CaptureSourcePolicy.AutomaticSourceNote(true));
        Assert.Contains("individually allowed display", CaptureSourcePolicy.AutomaticSourceNote(false));
        Assert.Contains("unavailable", CaptureSourcePolicy.AutomaticSourceNote(false));
    }

    [Theory]
    [InlineData(null, true, 1)]
    [InlineData(null, false, 2)]
    [InlineData(0, true, 0)]
    [InlineData(1, false, 0)]
    [InlineData(1, true, 1)]
    [InlineData(2, false, 2)]
    [InlineData(2, true, 2)]
    [InlineData(99, true, 0)]
    public void Automatic_fallback_resolves_only_supported_selection(int? choice, bool win11, int expected)
    {
        Assert.Equal((AutomaticObsFallback)expected, CaptureSourcePolicy.ResolveAutomaticObsFallback((AutomaticObsFallback?)choice, win11));
    }

    [Fact]
    public void Legacy_window_policy_never_implies_whole_display_permission()
    {
        var s = new AppSettings { RecordingEnabled = true, AllowRecordingDisplaysByDefault = true };
        Assert.True(CaptureSourcePolicy.AllowsGameDisplay(s, "A", true));
        Assert.True(CaptureSourcePolicy.MayContinueAutomaticObsFallback(s, "A", AutomaticObsFallback.GameWindow, true, false));
        Assert.False(CaptureSourcePolicy.MayContinueAutomaticObsFallback(s, "A", AutomaticObsFallback.WholeDisplay, true, false));
        s.AutomaticObsFallback = AutomaticObsFallback.WholeDisplay;
        Assert.False(CaptureSourcePolicy.AllowsGameDisplay(s, "A", true));
        Assert.False(CaptureSourcePolicy.MayContinueAutomaticObsFallback(s, "A", AutomaticObsFallback.WholeDisplay, true, false));
        s.AllowedRecordingDisplays = ["A"];
        Assert.True(CaptureSourcePolicy.MayContinueAutomaticObsFallback(s, "A", AutomaticObsFallback.WholeDisplay, false, false));
        Assert.False(CaptureSourcePolicy.MayContinueAutomaticObsFallback(s, "A", AutomaticObsFallback.WholeDisplay, false, true));
        s.ExcludedGameDisplays = ["A"];
        Assert.False(CaptureSourcePolicy.MayContinueAutomaticObsFallback(s, "A", AutomaticObsFallback.WholeDisplay, false, false));
    }

    [Theory]
    [InlineData("Window closed")]
    [InlineData("Window minimized")]
    [InlineData("Window occluded")]
    [InlineData("Window identity changed")]
    [InlineData("Encoder failed")]
    [InlineData("Video conversion failed")]
    [InlineData("Graph configuration failed")]
    [InlineData("Sink failed")]
    [InlineData("Access denied")]
    public void Fallback_choice_does_not_widen_scope_on_source_loss_or_encoder_failure(string error)
    {
        var result = CaptureSourcePolicy.StartGame(AutomaticGameCaptureSource.AllowDisplayFallback, () => null, backend =>
        {
            Assert.Equal(Backend.GameWindowGraphics, backend);
            return new(error);
        });
        Assert.Equal(error, result.Error);
        Assert.Null(result.FallbackReason);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Explicit_fallback_requires_a_fresh_grant_and_reports_why(bool grantRetained, bool displayFails)
    {
        var settings = new AppSettings { AllowRecordingDisplaysByDefault = false, AllowedRecordingDisplays = ["fixture"] };
        var starts = new List<Backend>();
        var result = CaptureSourcePolicy.StartGame(AutomaticGameCaptureSource.AllowDisplayFallback,
            () => CaptureSourcePolicy.AllowsRecordingDisplay(settings, "fixture") ? null : "Permission denied", backend =>
            {
                starts.Add(backend);
                if (backend == Backend.GameDisplayFallback) return displayFails ? new("DDA failed") : default;
                if (!grantRetained) CaptureSourcePolicy.SetDisplayPermission(settings, "fixture", false);
                return new("WGC unavailable", WindowUnavailable: true);
            });
        Assert.Equal(grantRetained ? [Backend.GameWindowGraphics, Backend.GameDisplayFallback] : new[] { Backend.GameWindowGraphics }, starts);
        Assert.Equal(!grantRetained ? "Permission denied" : displayFails ? "WGC unavailable Display fallback failed. DDA failed" : null, result.Error);
        Assert.Equal(grantRetained && !displayFails ? "WGC unavailable" : null, result.FallbackReason);
    }

    [Fact]
    public void Manual_desktop_respects_saved_method_and_never_falls_back()
    {
        foreach (var saved in new[] { Backend.Automatic, Backend.DesktopDuplication })
        {
            var restored = AppSettings.Parse(new AppSettings { CaptureBackend = saved }.ToJson());
            var calls = new List<Backend>();
            var result = CaptureSourcePolicy.StartManualDesktop(restored.CaptureBackend, () => null, backend =>
            {
                calls.Add(backend);
                return new("fixture backend unavailable", WindowUnavailable: true);
            }, monitorWgcAvailable: false);
            Assert.Equal(new[] { Backend.MonitorOnlyDuplication }, calls);
            Assert.Equal("fixture backend unavailable", result.Error);
            Assert.Null(result.FallbackReason);
            calls.Clear();
            Assert.Equal("permission denied", CaptureSourcePolicy.StartManualDesktop(saved, () => "permission denied",
                backend => { calls.Add(backend); return default; }).Error);
            Assert.Empty(calls);
        }

        foreach (var saved in new[] { Backend.GraphicsCapture, Backend.MonitorOnlyGraphics, Backend.ObsGame,
            Backend.GameWindowGraphics, Backend.DiscordDwmMirror, (Backend)999 })
            Assert.NotNull(CaptureSourcePolicy.StartManualDesktop(saved, () => null,
                _ => throw new InvalidOperationException("Must not start or fall back"), monitorWgcAvailable: false).Error);
    }

    [Fact]
    public void Saved_scope_defaults_to_auto_and_does_not_grant_display_permission()
    {
        Assert.Equal(AutomaticGameCaptureSource.Automatic, AppSettings.Parse("{}").AutomaticGameCaptureSource);
        var settings = new AppSettings { AutomaticGameCaptureSource = AutomaticGameCaptureSource.AllowDisplayFallback, AllowRecordingDisplaysByDefault = false };
        var restored = AppSettings.Parse(settings.ToJson());
        Assert.Equal(AutomaticGameCaptureSource.Automatic, restored.AutomaticGameCaptureSource);
        Assert.Equal(new[] { Backend.ObsGame, Backend.MonitorOnlyDuplication },
            GameCaptureRouting.Plan(restored.AutomaticGameCaptureSource, restored.AutomaticObsFallback, CaptureSourcePolicy.GameWindowOptionsAvailable));
        Assert.False(CaptureSourcePolicy.HasExplicitDisplayPermission(restored, "fixture"));
        Assert.False(CaptureSourcePolicy.AllowsRecordingDisplay(restored, "fixture"));
    }

    [Fact]
    public void Successful_wgc_stays_window_scoped_even_with_fallback_enabled()
    {
        var result = CaptureSourcePolicy.StartGame(AutomaticGameCaptureSource.AllowDisplayFallback, () => null, backend =>
        {
            Assert.Equal(Backend.GameWindowGraphics, backend);
            return default;
        });
        Assert.Equal(default, result);
    }

    [Fact]
    public void Losing_an_explicit_display_does_not_select_another_display()
    {
        var primary = new MonitorInfo("DISPLAY1", "Main", 0, 0, 3440, 1440);
        var secondary = new MonitorInfo("DISPLAY2", "Secondary", 3440, 0, 1920, 1080);
        Assert.Same(secondary, CaptureSourcePolicy.SelectMonitor([primary, secondary], "display2", requireSelected: true));
        Assert.Null(CaptureSourcePolicy.SelectMonitor([primary], "display2", requireSelected: true));
        Assert.Same(primary, CaptureSourcePolicy.SelectMonitor([primary], "", requireSelected: true));
    }

    [Fact]
    public void Receipt_distinguishes_graph_epochs_independently_of_verified_desktop_source()
    {
        var receipt = new ReplaySaveReceipt("fixture.mp4", "Desktop", Guid.NewGuid(), 15, TimeSpan.FromSeconds(12),
            TimeSpan.FromSeconds(12), TimeSpan.Zero, TimeSpan.FromSeconds(12), 1, 3, null, [])
        {
            DesktopSource = new("DISPLAY2", ReplayCaptureBackend.DesktopDuplication),
        };
        Assert.True(receipt.SpansCaptureEpochs);
        Assert.Equal("DISPLAY2", receipt.DesktopSource.DisplayDevice);
        Assert.True((receipt with { DesktopSource = null }).SpansCaptureEpochs);
        Assert.False((receipt with { FirstSourceId = 3 }).SpansCaptureEpochs);
        Assert.Equal("Game window (Windows Graphics Capture)",
            (receipt with { DesktopSource = null, GameWindowSource = true, FirstSourceId = 3 }).SourceDescription);
        Assert.Equal("Game window (OBS Game Capture)",
            (receipt with { DesktopSource = null, GameWindowSource = true, ObsGameWindowSource = true, FirstSourceId = 3 }).SourceDescription);
    }
    [Fact]
    public void Display_exclusions_restrict_an_existing_grant_without_creating_one()
    {
        var settings = new AppSettings { AllowRecordingDisplaysByDefault = false, ExcludedGameDisplays = ["blocked"] };
        Assert.False(CaptureSourcePolicy.AllowsRecordingDisplay(settings, "other"));
        CaptureSourcePolicy.SetDisplayPermission(settings, "other", true);
        Assert.True(CaptureSourcePolicy.AllowsRecordingDisplay(settings, "other"));
        Assert.False(CaptureSourcePolicy.AllowsRecordingDisplay(settings, "BLOCKED"));
        var restored = AppSettings.Parse(settings.ToJson());
        Assert.False(CaptureSourcePolicy.AllowsRecordingDisplay(restored, "blocked"));
    }

    [Fact]
    public void Library_catalog_defaults_on_for_new_personal_profiles_but_respects_opt_out()
    {
        Assert.Equal(AppProfile.IsPersonal, new AppSettings().EnableLibraryIndex);
        Assert.False(AppSettings.Parse("{\"EnableLibraryIndex\":false}").EnableLibraryIndex);
    }

    [Fact]
    public void Allowing_and_revoking_one_display_leaves_other_displays_unchanged()
    {
        var s = new AppSettings { RecordingEnabled = false, AllowRecordingDisplaysByDefault = false, AllowedRecordingDisplays = ["other"], ExcludedGameDisplays = ["blocked"] };
        Assert.False(CaptureSourcePolicy.AllowsRecordingDisplay(s, "BLOCKED"));
        CaptureSourcePolicy.SetDisplayPermission(s, "BLOCKED", true);
        Assert.True(CaptureSourcePolicy.AllowsRecordingDisplay(s, "blocked"));
        Assert.False(s.RecordingEnabled);
        CaptureSourcePolicy.SetDisplayPermission(s, "Blocked", false);
        Assert.True(CaptureSourcePolicy.AllowsRecordingDisplay(s, "other"));
        Assert.False(CaptureSourcePolicy.AllowsRecordingDisplay(s, "blocked"));
        Assert.False(CaptureSourcePolicy.AllowsRecordingDisplay(s, "new"));
    }
    [Fact]
    public void Default_on_displays_persist_explicit_denials_and_keep_master_independent()
    {
        var settings = new AppSettings { AllowRecordingDisplaysByDefault = true, RecordingEnabled = false };
        Assert.True(CaptureSourcePolicy.AllowsRecordingDisplay(settings, "one"));
        Assert.True(CaptureSourcePolicy.AllowsRecordingDisplay(settings, "two"));
        Assert.False(CaptureSourcePolicy.AllowsRecordingDisplay(settings, ""));
        CaptureSourcePolicy.SetDisplayPermission(settings, "one", false);
        var restored = AppSettings.Parse(settings.ToJson());
        Assert.False(restored.RecordingEnabled);
        Assert.False(CaptureSourcePolicy.AllowsRecordingDisplay(restored, "ONE"));
        Assert.True(CaptureSourcePolicy.AllowsRecordingDisplay(restored, "two"));
        CaptureSourcePolicy.SetDisplayPermission(restored, "one", true);
        Assert.True(CaptureSourcePolicy.AllowsRecordingDisplay(restored, "one"));
    }
}
