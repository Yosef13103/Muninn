using QuickClip.Discovery;
using QuickClip.Recording;
using QuickClip.Recording.Obs;
using Backend = QuickClip.Recording.CaptureEngine.MonitorBackend;

namespace QuickClip.Tests;

public sealed class ObsAutomaticAdmissionTests
{
    private sealed class Fixture
    {
        internal readonly AppSettings Settings = new()
        {
            RecordingEnabled = true, AutomaticGameCaptureSource = AutomaticGameCaptureSource.Automatic,
            AllowRecordingDisplaysByDefault = false, AllowedRecordingDisplays = ["fixture-display"]
        };
        internal readonly CaptureActivation Activation;
        internal GameCaptureObservation Game;
        internal ObsAutomaticQualification Qualification;
        internal ObsAutomaticSource? Current;
        internal int Reads;
        internal Fixture()
        {
            var owner = new WindowOwner((IntPtr)123, 17, 31, 123456);
            var display = new CaptureDisplay("fixture-device", "fixture-display");
            const string exe = @"X:\fixtures\game.exe";
            var entry = new CatalogEntry("fixture", "Fixture", CatalogSource.Manual, [], [exe], new());
            Activation = new(display, owner, entry.Id);
            Game = new(owner, exe, new(CatalogMatchKind.Game, entry), new(owner, "Fixture", true), true);
            Current = new(new(owner.Handle.ToInt64(), owner.ProcessId, owner.Started, new(owner.ThreadId, 555, 7)),
                entry.Id, exe, display, new(new string('A', 64), 19045, "fixture-adapter-driver"));
            Qualification = new(Current, true, true, true, true, true);
        }
        internal ObsAutomaticDecision Decide(bool trial = false) => ObsAutomaticAdmission.Decide(Settings,
            Activation, Game, trial, Qualification, () => { Reads++; return Current; });
        internal string? ValidateDisplay() => CaptureSourcePolicy.AutomaticDisplayRefusal(Settings, Activation.Display.Identity);
    }

    [Theory]
    [InlineData(false, (int)Backend.MonitorOnlyDuplication)]
    [InlineData(true, (int)Backend.GameWindowGraphics)]
    public void Actual_build_has_no_ordinary_qualification_and_only_uses_os_fallback(bool win11, int expected)
    {
        var f = new Fixture();
        Assert.False(ObsAutomaticAdmission.OrdinaryTransportAvailable);
        Assert.NotNull(ObsStockModuleGate.PrivateTrialRefusal);
        var calls = new List<Backend>();
        // Directly supply the same no-provider decision used by production,
        // independent of any environment flags on the test host.
        var result = ObsAutomaticAdmission.Start(win11, () => null,
            () => ObsAutomaticAdmission.Decide(f.Settings, f.Activation, f.Game, false, null,
                () => throw new InvalidOperationException("No runtime probe without qualification")),
            _ => throw new InvalidOperationException("No ordinary host launch"),
            f.ValidateDisplay, backend => { calls.Add(backend); return default; });
        Assert.Equal([(Backend)expected], calls);
        Assert.Null(result.Error);
        Assert.Equal(ObsAutomaticAdmission.TransportRefusal, result.HookRefusal);
        Assert.Null(result.FallbackReason);
        Assert.Equal(ObsAutomaticHookOutcome.Failed, ObsAutomaticAdmission.StartQualified(f.Qualification).Outcome);
    }

    [Fact]
    public void Ordinary_qualification_is_not_trial_access_and_requires_individual_permission()
    {
        var f = new Fixture();
        Assert.Equal(ObsAutomaticDecisionKind.Qualified, f.Decide().Kind);
        Assert.Equal(1, f.Reads);
        Assert.Equal(ObsAutomaticDecisionKind.Denied, f.Decide(trial: true).Kind);
        f.Settings.AutomaticGameCaptureSource = AutomaticGameCaptureSource.ObsGameHook;
        Assert.Equal(ObsAutomaticDecisionKind.Denied, f.Decide().Kind);
        f.Settings.AutomaticGameCaptureSource = AutomaticGameCaptureSource.Automatic;
        f.Settings.AllowedRecordingDisplays = [];
        f.Settings.AllowRecordingDisplaysByDefault = true;
        Assert.Equal(ObsAutomaticDecisionKind.Unavailable, f.Decide().Kind);
        CaptureSourcePolicy.SetDisplayPermission(f.Settings, "fixture-display", false);
        Assert.Equal(ObsAutomaticDecisionKind.Denied, f.Decide().Kind);
        Assert.Equal(1, f.Reads);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Every_independent_qualification_prerequisite_is_required(int missing)
    {
        var f = new Fixture();
        var q = f.Qualification;
        f.Qualification = missing switch
        {
            0 => q with { VerifiedPayload = false },
            1 => q with { ContainedInitialization = false },
            2 => q with { ExactSourceIsolation = false },
            3 => q with { VerifiedNativeCapture = false },
            4 => q with { OrdinaryTransportReady = false },
            _ => q with { Source = q.Source with { Runtime = q.Source.Runtime with { PayloadSha256 = "not-a-digest" } } }
        };
        Assert.Equal(ObsAutomaticDecisionKind.Unavailable, f.Decide().Kind);
        Assert.Equal(0, f.Reads);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    public void Changed_live_source_or_runtime_is_terminal_not_fallback(int change)
    {
        var f = new Fixture();
        var source = f.Current!;
        f.Current = change switch
        {
            0 => source with { Target = source.Target with { Hwnd = 999 } },
            1 => source with { Target = source.Target with { ProcessCreated = 99 } },
            2 => source with { Target = source.Target with { Window = source.Target.Window with { ThreadCreated = 99 } } },
            3 => source with { Target = source.Target with { Window = source.Target.Window with { ClassAtom = 9 } } },
            4 => source with { GameId = "other" },
            5 => source with { Executable = @"X:\fixtures\other.exe" },
            6 => source with { Display = source.Display with { Identity = "other-display" } },
            7 => source with { Display = source.Display with { Device = "other-device" } },
            8 => source with { Runtime = source.Runtime with { GraphicsIdentity = "other-driver" } },
            _ => null
        };
        var result = ObsAutomaticAdmission.Start(true, () => null, () => f.Decide(),
            _ => throw new InvalidOperationException("Stale source cannot launch"),
            f.ValidateDisplay, _ => throw new InvalidOperationException("Stale source cannot fall back"));
        Assert.NotNull(result.Error);
        Assert.Null(result.HookRefusal);
    }

    [Fact]
    public void Qualification_for_different_catalog_owner_or_display_cannot_be_reused()
    {
        var f = new Fixture();
        var q = f.Qualification;
        f.Qualification = q with { Source = q.Source with { GameId = "other" } };
        Assert.Equal(ObsAutomaticDecisionKind.Denied, f.Decide().Kind);
        f.Qualification = q with { Source = q.Source with { Target = q.Source.Target with { Pid = 999 } } };
        Assert.Equal(ObsAutomaticDecisionKind.Denied, f.Decide().Kind);
        f.Qualification = q with { Source = q.Source with { Display = q.Source.Display with { Identity = "other" } } };
        Assert.Equal(ObsAutomaticDecisionKind.Denied, f.Decide().Kind);
        Assert.Equal(0, f.Reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_definite_released_refusal_allows_fallback_after_qualified_attempt(bool win11)
    {
        var f = new Fixture();
        var calls = new List<string>();
        foreach (var (outcome, error, expectFallback) in new[]
        {
            (ObsAutomaticHookOutcome.Started, (string?)null, false),
            (ObsAutomaticHookOutcome.Failed, "encoder or unknown failure", false),
            (ObsAutomaticHookOutcome.RefusedAndReleased, "definite refusal", true),
            (ObsAutomaticHookOutcome.RefusedAndReleased, null, false),
            (ObsAutomaticHookOutcome.Started, "inconsistent", false)
        })
        {
            calls.Clear();
            var result = ObsAutomaticAdmission.Start(win11, () => null, () => f.Decide(), q =>
            {
                Assert.Same(f.Qualification, q);
                calls.Add("hook");
                return new(outcome, error);
            }, f.ValidateDisplay, backend =>
            {
                Assert.Equal(win11 ? Backend.GameWindowGraphics : Backend.MonitorOnlyDuplication, backend);
                calls.Add("fallback"); return default;
            });
            Assert.Equal(expectFallback ? new[] { "hook", "fallback" } : ["hook"], calls);
            if (expectFallback) { Assert.Null(result.Error); Assert.Equal(error, result.HookRefusal); }
            else if (outcome == ObsAutomaticHookOutcome.Started && error == null) Assert.Null(result.Error);
            else Assert.NotNull(result.Error);
        }
    }

    [Fact]
    public void Revocation_between_decision_and_launch_or_after_refusal_never_starts_another_source()
    {
        var f = new Fixture();
        int checks = 0;
        var before = ObsAutomaticAdmission.Start(true, () => ++checks == 1 ? null : "owner changed",
            () => f.Decide(), _ => throw new InvalidOperationException("Revoked before launch"),
            f.ValidateDisplay, _ => throw new InvalidOperationException("Revoked before fallback"));
        Assert.Equal("owner changed", before.Error);
        checks = 0;
        var after = ObsAutomaticAdmission.Start(false, () => ++checks <= 2 ? null : "owner changed",
            () => f.Decide(), _ => new(ObsAutomaticHookOutcome.RefusedAndReleased, "refused"), f.ValidateDisplay,
            _ => throw new InvalidOperationException("Revoked after refusal"));
        Assert.Equal("owner changed", after.Error);
        var noGrant = ObsAutomaticAdmission.Start(false, () => null, () => f.Decide(), _ =>
        {
            CaptureSourcePolicy.SetDisplayPermission(f.Settings, "fixture-display", false);
            return new(ObsAutomaticHookOutcome.RefusedAndReleased, "refused");
        }, f.ValidateDisplay, _ => throw new InvalidOperationException("No display permission"));
        Assert.NotNull(noGrant.Error);
    }

    [Fact]
    public void Windows11_legacy_permission_can_only_use_exact_window_and_windows10_requires_individual_grant()
    {
        var f = new Fixture();
        f.Settings.AllowedRecordingDisplays = [];
        f.Settings.AllowRecordingDisplaysByDefault = true;
        foreach (bool win11 in new[] { true, false })
        {
            var calls = new List<Backend>();
            var result = ObsAutomaticAdmission.Start(win11, () => null, () => f.Decide(),
                _ => throw new InvalidOperationException("No hook permission"), f.ValidateDisplay,
                backend => { calls.Add(backend); return default; });
            if (win11) { Assert.Equal([Backend.GameWindowGraphics], calls); Assert.Null(result.Error); }
            else { Assert.Empty(calls); Assert.NotNull(result.Error); }
        }
    }
}
