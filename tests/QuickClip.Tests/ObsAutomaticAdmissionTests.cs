using QuickClip.Recording;
using QuickClip.Recording.Obs;
using Backend = QuickClip.Recording.CaptureEngine.MonitorBackend;

namespace QuickClip.Tests;

public sealed class ObsAutomaticAdmissionTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Missing_saved_fallback_allows_only_legacy_exact_window_without_individual_grant(bool win11, bool expected)
    {
        var calls = new List<Backend>();
        var result = ObsAutomaticAdmission.Start(null, win11, () => null, () => "No individual grant",
            backend => { calls.Add(backend); return default; }, () => null);
        if (expected)
        {
            Assert.Equal(Backend.GameWindowGraphics, Assert.Single(calls));
            Assert.Equal(AutomaticObsFallback.GameWindow, result.AppliedObsFallback);
            Assert.Null(result.Error);
        }
        else
        {
            Assert.Empty(calls);
            Assert.NotNull(result.Error);
        }
    }

    [Fact]
    public void Explicit_or_unknown_fallback_never_uses_legacy_broad_grant()
    {
        foreach (var choice in new[] { AutomaticObsFallback.None, AutomaticObsFallback.GameWindow,
                     AutomaticObsFallback.WholeDisplay, AutomaticObsFallback.Unknown })
        {
            var result = ObsAutomaticAdmission.Start(choice, true, () => null, () => "No individual grant",
                _ => throw new InvalidOperationException("Explicit grant missing"), () => null);
            Assert.NotNull(result.Error);
        }
    }

    [Fact]
    public void Successful_obs_start_uses_the_game_hook_without_fallback()
    {
        var calls = new List<Backend>();
        var result = ObsAutomaticAdmission.Start(AutomaticObsFallback.WholeDisplay, true, () => null, () => null,
            backend => { calls.Add(backend); return default; });
        Assert.Equal(Backend.ObsGame, Assert.Single(calls));
        Assert.Null(result.Error);
        Assert.Null(result.AppliedObsFallback);
    }

    [Theory]
    [InlineData((int)AutomaticObsFallback.None, false, -1)]
    [InlineData((int)AutomaticObsFallback.None, true, -1)]
    [InlineData((int)AutomaticObsFallback.GameWindow, false, -1)]
    [InlineData((int)AutomaticObsFallback.GameWindow, true, (int)Backend.GameWindowGraphics)]
    [InlineData((int)AutomaticObsFallback.WholeDisplay, false, (int)Backend.MonitorOnlyDuplication)]
    [InlineData((int)AutomaticObsFallback.WholeDisplay, true, (int)Backend.GameWindowGraphics)]
    public void Obs_refusal_only_tries_the_selected_supported_fallback(int configured, bool windowAvailable, int alternate)
    {
        var fallback = (AutomaticObsFallback)configured;
        var calls = new List<Backend>();
        var result = ObsAutomaticAdmission.Start(fallback, windowAvailable, () => null, () => null, backend =>
        {
            calls.Add(backend);
            return backend == Backend.ObsGame ? new("hook not available", ObsUnavailable: true) : default;
        });
        Backend[] expected = alternate < 0 ? [Backend.ObsGame] : [Backend.ObsGame, (Backend)alternate];
        Assert.Equal(expected, calls);
        Assert.Equal("hook not available", result.HookRefusal);
        Assert.Equal(alternate < 0 ? result.HookRefusal : null, result.Error);
        Assert.Equal(alternate < 0 ? (AutomaticObsFallback?)null : alternate == (int)Backend.GameWindowGraphics ? AutomaticObsFallback.GameWindow : AutomaticObsFallback.WholeDisplay, result.AppliedObsFallback);
        Assert.Null(result.FallbackReason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generic_or_native_window_failure_does_not_authorize_obs_fallback(bool nativeWindowUnavailable)
    {
        var result = ObsAutomaticAdmission.Start(AutomaticObsFallback.WholeDisplay, true, () => null, () => null,
            backend =>
            {
                Assert.Equal(Backend.ObsGame, backend);
                return new("startup failed", WindowUnavailable: nativeWindowUnavailable);
            });
        Assert.Equal("startup failed", result.Error);
        Assert.Null(result.AppliedObsFallback);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Source_and_display_permission_are_checked_before_acquisition_and_again_after_release(bool revokeOwner)
    {
        bool released = false;
        var settings = new AppSettings { AllowRecordingDisplaysByDefault = true, AllowedRecordingDisplays = ["display"] };
        string? Validate() => released && revokeOwner ? "owner changed" : null;
        string? Display() => CaptureSourcePolicy.AutomaticDisplayRefusal(settings, "display");

        var result = ObsAutomaticAdmission.Start(AutomaticObsFallback.WholeDisplay, true, Validate, Display, backend =>
        {
            Assert.Equal(Backend.ObsGame, backend);
            CaptureSourcePolicy.SetDisplayPermission(settings, "display", false);
            released = true;
            return new("hook not available", ObsUnavailable: true);
        });
        Assert.Equal(revokeOwner ? "owner changed" : Display(), result.Error);
        Assert.Equal("hook not available", result.HookRefusal);
        Assert.Null(result.AppliedObsFallback);

        var denied = ObsAutomaticAdmission.Start(AutomaticObsFallback.GameWindow, true, () => null, Display,
            _ => throw new InvalidOperationException("No source may start without individual permission."));
        Assert.Equal(Display(), denied.Error);
    }

    [Fact]
    public void Failed_window_fallback_does_not_start_duplication()
    {
        var calls = new List<Backend>();
        var result = ObsAutomaticAdmission.Start(AutomaticObsFallback.GameWindow, true, () => null, () => null, backend =>
        {
            calls.Add(backend);
            return backend == Backend.ObsGame ? new("hook not available", ObsUnavailable: true) :
                new("WGC unavailable", WindowUnavailable: true);
        });
        Assert.Equal(new[] { Backend.ObsGame, Backend.GameWindowGraphics }, calls);
        Assert.Equal("WGC unavailable", result.Error);
        Assert.Null(result.AppliedObsFallback);
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Default_auto_tries_window_before_individually_allowed_display(bool windowAvailable)
    {
        var calls = new List<Backend>();
        var result = ObsAutomaticAdmission.Start(null, windowAvailable, () => null, () => null, backend =>
        {
            calls.Add(backend);
            return backend switch
            {
                Backend.ObsGame => new("hook refused", ObsUnavailable: true),
                Backend.GameWindowGraphics => new("window refused", WindowUnavailable: true),
                _ => default
            };
        });
        Assert.Equal(windowAvailable ? new[] { Backend.ObsGame, Backend.GameWindowGraphics, Backend.MonitorOnlyDuplication }
            : new[] { Backend.ObsGame, Backend.MonitorOnlyDuplication }, calls);
        Assert.Null(result.Error);
        Assert.Equal(AutomaticObsFallback.WholeDisplay, result.AppliedObsFallback);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Auto_never_widens_after_window_failure_without_definite_refusal_and_fresh_grant(bool definite, bool revoke)
    {
        var calls = new List<Backend>();
        bool allowed = true;
        var result = ObsAutomaticAdmission.Start(null, true, () => null, () => allowed ? null : "display revoked", backend =>
        {
            calls.Add(backend);
            if (backend == Backend.ObsGame) return new("hook refused", ObsUnavailable: true);
            if (revoke) allowed = false;
            return new("window failed", WindowUnavailable: definite && !revoke);
        });
        Assert.Equal(new[] { Backend.ObsGame, Backend.GameWindowGraphics }, calls);
        Assert.Equal("window failed", result.Error);
        Assert.Null(result.AppliedObsFallback);
    }

    [Fact]
    public void Auto_rechecks_display_grant_after_definite_window_refusal()
    {
        var calls = new List<Backend>();
        bool allowed = true;
        var result = ObsAutomaticAdmission.Start(null, true, () => null, () => allowed ? null : "display revoked", backend =>
        {
            calls.Add(backend);
            if (backend == Backend.ObsGame) return new("hook refused", ObsUnavailable: true);
            allowed = false;
            return new("window refused", WindowUnavailable: true);
        });
        Assert.Equal(new[] { Backend.ObsGame, Backend.GameWindowGraphics }, calls);
        Assert.Equal("display revoked", result.Error);
        Assert.Null(result.AppliedObsFallback);
    }
}
