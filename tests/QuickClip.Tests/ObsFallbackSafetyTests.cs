using QuickClip.Recording;
using QuickClip.Recording.Obs;
using Xunit;

namespace QuickClip.Tests;

// Display fallback is only reachable from an explicit opt-in, only after the
// game window itself reported unavailable, and only after permission revalidates.
public sealed class ObsFallbackSafetyTests
{
    private static Func<CaptureEngine.MonitorBackend, CaptureEngine.StartResult> Recording(
        List<CaptureEngine.MonitorBackend> calls, CaptureEngine.StartResult window, CaptureEngine.StartResult display = default) =>
        backend =>
        {
            calls.Add(backend);
            return backend == CaptureEngine.MonitorBackend.GameWindowGraphics ? window : display;
        };

    [Theory]
    [InlineData(true, "1", true)]
    [InlineData(false, "1", false)]
    [InlineData(true, "0", false)]
    [InlineData(true, null, false)]
    public void Obs_request_is_distinct_from_profile_or_capture_admission(bool personal, string? value, bool requested)
    {
        Assert.Equal(requested, ObsTrialSession.IsRequested(personal, value));
    }

    [Fact]
    public void Explicit_obs_request_only_starts_obs_and_never_falls_back()
    {
        int validations = 0;
        var result = Recorder.StartRequestedObsGame(() => { validations++; return null; },
            backend =>
            {
                Assert.Equal(CaptureEngine.MonitorBackend.ObsGame, backend);
                return new("OBS game frames unavailable", ObsUnavailable: true);
            });
        Assert.Equal(1, validations);
        Assert.Equal("OBS game frames unavailable", result.Error);
        Assert.Null(result.FallbackReason);

        var stale = Recorder.StartRequestedObsGame(() => "The exact game owner changed.",
            _ => throw new InvalidOperationException("Stale target cannot start any backend."));
        Assert.Equal("The exact game owner changed.", stale.Error);
        Assert.Null(stale.FallbackReason);
    }

    // F8 (XI audit): the dispatcher itself keeps an explicit hook selection on OBS
    // for every refusal shape, while only Automatic's unsaved default may continue
    // past a definite window refusal to an individually allowed display.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Explicit_hook_source_never_broadens_through_the_dispatcher(bool obsUnavailable, bool windowUnavailable)
    {
        var calls = new List<CaptureEngine.MonitorBackend>();
        var result = CaptureSourcePolicy.StartGame(AutomaticGameCaptureSource.ObsGameHook, () => null, backend =>
        {
            calls.Add(backend);
            return new("hook refused", WindowUnavailable: windowUnavailable, ObsUnavailable: obsUnavailable);
        }, new AutomaticGameRoute(true, () => null, () => null));
        Assert.Equal(new[] { CaptureEngine.MonitorBackend.ObsGame }, calls);
        Assert.Equal("hook refused", result.Error);
        Assert.Null(result.FallbackReason);
        Assert.Null(result.AppliedObsFallback);
    }

    [Fact]
    public void Saved_window_fallback_never_widens_but_unsaved_default_needs_individual_display()
    {
        CaptureEngine.StartResult Refuse(CaptureEngine.MonitorBackend backend) => backend switch
        {
            CaptureEngine.MonitorBackend.ObsGame => new("hook refused", ObsUnavailable: true),
            CaptureEngine.MonitorBackend.GameWindowGraphics => new("window refused", WindowUnavailable: true),
            _ => default,
        };
        var saved = new List<CaptureEngine.MonitorBackend>();
        var windowOnly = ObsAutomaticAdmission.Start(AutomaticObsFallback.GameWindow, true, () => null, () => null,
            backend => { saved.Add(backend); return Refuse(backend); });
        Assert.Equal(new[] { CaptureEngine.MonitorBackend.ObsGame, CaptureEngine.MonitorBackend.GameWindowGraphics }, saved);
        Assert.Equal("window refused", windowOnly.Error);
        Assert.Null(windowOnly.AppliedObsFallback);

        var unsaved = new List<CaptureEngine.MonitorBackend>();
        bool individual = false;
        var denied = ObsAutomaticAdmission.Start(null, true, () => null,
            () => individual ? null : "Automatic display capture requires individual permission for the game's display.",
            backend => { unsaved.Add(backend); return Refuse(backend); },
            () => null);
        Assert.DoesNotContain(CaptureEngine.MonitorBackend.ObsGame, unsaved);
        Assert.DoesNotContain(CaptureEngine.MonitorBackend.MonitorOnlyDuplication, unsaved);
        Assert.NotEqual(AutomaticObsFallback.WholeDisplay, denied.AppliedObsFallback);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ordinary_obs_selection_requires_individual_permission(bool windowOptions)
    {
        var settings = new AppSettings
        {
            AutomaticGameCaptureSource = AutomaticGameCaptureSource.ObsGameHook,
            AllowRecordingDisplaysByDefault = true
        };
        Assert.True(CaptureSourcePolicy.CanSelectGameSource(settings.AutomaticGameCaptureSource, windowOptions));
        Assert.False(CaptureSourcePolicy.AllowsGameDisplay(settings, "fixture", windowOptions));
        CaptureSourcePolicy.SetDisplayPermission(settings, "fixture", true);
        Assert.True(CaptureSourcePolicy.AllowsGameDisplay(settings, "fixture", windowOptions));
        var restored = AppSettings.Parse(settings.ToJson());
        Assert.Equal(AutomaticGameCaptureSource.ObsGameHook, restored.AutomaticGameCaptureSource);
        var calls = new List<CaptureEngine.MonitorBackend>();
        Assert.Null(CaptureSourcePolicy.StartGame(restored.AutomaticGameCaptureSource, () => null,
            Recording(calls, default)).Error);
        Assert.Equal(CaptureEngine.MonitorBackend.ObsGame, Assert.Single(calls));
        CaptureSourcePolicy.SetDisplayPermission(restored, "fixture", false);
        Assert.False(CaptureSourcePolicy.AllowsGameDisplay(restored, "fixture", windowOptions));
        Assert.Equal(windowOptions, CaptureSourcePolicy.CanSelectGameSource(AutomaticGameCaptureSource.GameWindowOnly, windowOptions));
        Assert.False(CaptureSourcePolicy.CanSelectGameSource((AutomaticGameCaptureSource)999, windowOptions));
        Assert.Equal(AutomaticGameCaptureSource.Automatic, AppSettings.Parse("{}").AutomaticGameCaptureSource);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Automatic_cannot_waive_the_stock_module_gate(bool windowOptions)
    {
        var settings = new AppSettings { AllowedRecordingDisplays = ["fixture"] };
        // A trial flag and an individual grant together still do not admit the hook.
        Assert.Equal(ObsStockModuleGate.PrivateTrialRefusal, CaptureSourcePolicy.AutomaticHookRefusal(
            settings, "fixture", ObsStockModuleGate.PrivateTrialRefusal, trialEnabled: true));
        var calls = new List<CaptureEngine.MonitorBackend>();
        var result = CaptureSourcePolicy.StartGame(AutomaticGameCaptureSource.Automatic, () => null,
            Recording(calls, default), new(windowOptions,
                () => CaptureSourcePolicy.AutomaticHookRefusal(settings, "fixture", ObsStockModuleGate.PrivateTrialRefusal, true),
                () => CaptureSourcePolicy.AutomaticDisplayRefusal(settings, "fixture")));
        Assert.DoesNotContain(CaptureEngine.MonitorBackend.ObsGame, calls);
        Assert.Single(calls);
        Assert.Null(result.Error);
        Assert.Equal(ObsStockModuleGate.PrivateTrialRefusal, result.HookRefusal);
        Assert.Null(result.FallbackReason);
    }

    [Fact]
    public void Automatic_hook_requires_trial_admission_and_an_individual_display_grant()
    {
        var settings = new AppSettings { AllowRecordingDisplaysByDefault = true, AllowedRecordingDisplays = [] };
        Assert.NotNull(CaptureSourcePolicy.AutomaticHookRefusal(settings, "fixture", null, trialEnabled: false));
        Assert.NotNull(CaptureSourcePolicy.AutomaticHookRefusal(settings, "fixture", null, trialEnabled: true));
        CaptureSourcePolicy.SetDisplayPermission(settings, "fixture", true);
        Assert.Null(CaptureSourcePolicy.AutomaticHookRefusal(settings, "fixture", null, trialEnabled: true));
        CaptureSourcePolicy.SetDisplayPermission(settings, "fixture", false);
        Assert.NotNull(CaptureSourcePolicy.AutomaticHookRefusal(settings, "fixture", null, trialEnabled: true));
    }

    [Fact]
    public void Rejected_target_never_starts_any_backend()
    {
        var calls = new List<CaptureEngine.MonitorBackend>();
        foreach (var source in Enum.GetValues<AutomaticGameCaptureSource>())
        {
            var result = CaptureSourcePolicy.StartGame(source, () => "The eligible game window is no longer available.",
                Recording(calls, new("unused", WindowUnavailable: true)));
            Assert.Equal("The eligible game window is no longer available.", result.Error);
            Assert.Null(result.FallbackReason);
        }
        Assert.Empty(calls);
    }

    [Fact]
    public void Game_window_only_never_falls_back_to_display()
    {
        var calls = new List<CaptureEngine.MonitorBackend>();
        var result = CaptureSourcePolicy.StartGame(AutomaticGameCaptureSource.GameWindowOnly, () => null,
            Recording(calls, new("Window capture unavailable.", WindowUnavailable: true)));
        Assert.Equal("Window capture unavailable.", result.Error);
        Assert.Equal([CaptureEngine.MonitorBackend.GameWindowGraphics], calls);
    }

    [Fact]
    public void Permitted_fallback_requires_window_unavailable_not_other_failures()
    {
        var calls = new List<CaptureEngine.MonitorBackend>();
        var result = CaptureSourcePolicy.StartGame(AutomaticGameCaptureSource.AllowDisplayFallback, () => null,
            Recording(calls, new("Encoder failed.", WindowUnavailable: false)));
        Assert.Equal("Encoder failed.", result.Error);
        Assert.Equal([CaptureEngine.MonitorBackend.GameWindowGraphics], calls);
    }

    [Fact]
    public void Permitted_fallback_is_revalidated_and_revocation_blocks_display()
    {
        var calls = new List<CaptureEngine.MonitorBackend>();
        int validations = 0;
        var result = CaptureSourcePolicy.StartGame(AutomaticGameCaptureSource.AllowDisplayFallback,
            () => ++validations == 1 ? null : "Choose an allowed display for automatic game capture.",
            Recording(calls, new("Window capture unavailable.", WindowUnavailable: true)));
        Assert.Equal("Choose an allowed display for automatic game capture.", result.Error);
        Assert.Equal(2, validations);
        Assert.Equal([CaptureEngine.MonitorBackend.GameWindowGraphics], calls);
    }

    [Fact]
    public void Permitted_and_revalidated_fallback_reports_its_reason()
    {
        var calls = new List<CaptureEngine.MonitorBackend>();
        int validations = 0;
        var result = CaptureSourcePolicy.StartGame(AutomaticGameCaptureSource.AllowDisplayFallback,
            () => { validations++; return null; },
            Recording(calls, new("Window capture unavailable.", WindowUnavailable: true)));
        Assert.Null(result.Error);
        Assert.Equal("Window capture unavailable.", result.FallbackReason);
        Assert.Equal(2, validations);
        Assert.Equal([CaptureEngine.MonitorBackend.GameWindowGraphics, CaptureEngine.MonitorBackend.GameDisplayFallback], calls);
    }

    [Fact]
    public void Failed_display_fallback_is_an_error_not_a_silent_start()
    {
        var calls = new List<CaptureEngine.MonitorBackend>();
        var result = CaptureSourcePolicy.StartGame(AutomaticGameCaptureSource.AllowDisplayFallback, () => null,
            Recording(calls, new("Window capture unavailable.", WindowUnavailable: true), new("DDA failed.")));
        Assert.NotNull(result.Error);
        Assert.Contains("Display fallback failed.", result.Error);
        Assert.Null(result.FallbackReason);
    }

    [Fact]
    public void Invalid_source_setting_fails_closed_after_validation()
    {
        var calls = new List<CaptureEngine.MonitorBackend>();
        var result = CaptureSourcePolicy.StartGame((AutomaticGameCaptureSource)42, () => null,
            Recording(calls, new(null)));
        Assert.NotNull(result.Error);
        Assert.Empty(calls);
    }

    [Fact]
    public void Unadopted_obs_session_stops_native_before_releasing_host()
    {
        var order = new List<string>();
        ObsTrialSession.ReleaseOrdered(() => order.Add("revoke"), () => order.Add("stop"), () => order.Add("dispose"));
        Assert.Equal(["revoke", "stop", "dispose"], order);
    }

    [Fact]
    public void Obs_host_is_released_even_when_native_stop_fails()
    {
        var order = new List<string>();
        Assert.Throws<InvalidOperationException>(() => ObsTrialSession.ReleaseOrdered(
            () => order.Add("revoke"), () => throw new InvalidOperationException("device lost"), () => order.Add("dispose")));
        Assert.Equal(["revoke", "dispose"], order);
    }

    [Fact]
    public void Revocation_failure_still_stops_native_before_releasing_host()
    {
        var order = new List<string>();
        Assert.Throws<InvalidOperationException>(() => ObsTrialSession.ReleaseOrdered(
            () => { order.Add("revoke"); throw new InvalidOperationException("revocation failed"); },
            () => order.Add("stop"), () => order.Add("dispose")));
        Assert.Equal(["revoke", "stop", "dispose"], order);
    }
}
