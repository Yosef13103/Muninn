using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class OwnedUtilityFixtureTests
{
    private static readonly UtilityTarget Target = new(
        new(Guid.NewGuid(), "Synthetic", @"C:\Fixtures\Synthetic.exe", true, UtilityCondition.WhileVisible),
        new(new IntPtr(17), 11, 12, 100), new("DISPLAY1", "physical-fixture"));

    private static AppSettings Settings(string media) => new()
    {
        RecordingEnabled = false,
        UseAudioEndpoints = true, EndpointTracks = [], RecordMic = false,
        CaptureCursor = false, DiscordCaptureEnabled = false,
        AllowedRecordingDisplays = [Target.Display.Identity], AllowRecordingDisplaysByDefault = false,
        UtilityRecordingRules = [UtilityRule.Discord, Target.Rule],
        ClipsFolder = media, BufferSeconds = 10, RecordFps = 30, RecordResolution = 360,
        OverlapMode = ReplayOverlapMode.Separate, AdditionalClipSources = []
    };

    [Theory]
    [InlineData(false, false, 19045, false)]
    [InlineData(false, true, 19045, true)]
    [InlineData(false, true, 18362, false)]
    [InlineData(false, true, 19044, false)]
    [InlineData(true, false, 22631, true)]
    [InlineData(true, true, 22631, true)]
    public void Win10_fixed_window_route_exists_only_inside_owned_scope(bool ordinary, bool scoped, int build, bool allowed)
    {
        Assert.Equal(allowed, OwnedUtilityFixtureScope.WindowRouteAvailable(ordinary, scoped, build));
    }

    [Fact]
    public void Win10_qualification_uses_only_the_proven_available_encoder()
    {
        var options = RecordingVideoOptions.Resolve(new AppSettings { RecordEncoder = "" });
        var available = new HashSet<string> { "hevc_nvenc", "h264_nvenc", "libx264" };
        Assert.Equal("hevc_nvenc", OwnedUtilityFixtureScope.SelectWin10Encoder(options, available));
        Assert.Equal("hevc_nvenc", OwnedUtilityFixtureScope.SelectWin10Encoder(options with { EncoderId = "hevc_nvenc" }, available));
        Assert.Null(OwnedUtilityFixtureScope.SelectWin10Encoder(options with { EncoderId = "h264_nvenc" }, available));
        Assert.Null(OwnedUtilityFixtureScope.SelectWin10Encoder(options, new HashSet<string> { "libx264", "h264_nvenc" }));
    }

    [Fact]
    public void Scoped_incarnation_must_match_the_admitted_owner()
    {
        var owner = Target.Owner;
        var identity = new QuickClip.Recording.Obs.ObsGameTarget(owner.Handle.ToInt64(), owner.ProcessId,
            owner.Started, new(owner.ThreadId, 200, 1));
        Assert.True(OwnedUtilityFixtureScope.MatchesIncarnation(owner, identity));
        Assert.False(OwnedUtilityFixtureScope.MatchesIncarnation(owner, identity with { Hwnd = 18 }));
        Assert.False(OwnedUtilityFixtureScope.MatchesIncarnation(owner, identity with { Pid = 13 }));
        Assert.False(OwnedUtilityFixtureScope.MatchesIncarnation(owner, identity with { ProcessCreated = 101 }));
        Assert.False(OwnedUtilityFixtureScope.MatchesIncarnation(owner, identity with { Window = identity.Window with { ThreadId = 14 } }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scoped_cleanup_always_awaits_replay_drain(bool cleanupFault)
    {
        var steps = new List<string>();
        var drain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = Recorder.DrainOwnedFixtureAfterAsync(() =>
        {
            steps.Add("stop");
            if (cleanupFault) throw new IOException("master-off persistence failed");
        }, () => { steps.Add("drain"); return drain.Task; });
        Assert.Equal(["stop", "drain"], steps);
        Assert.False(pending.IsCompleted);
        drain.SetResult();
        if (cleanupFault)
            Assert.Equal("master-off persistence failed", (await Assert.ThrowsAsync<IOException>(() => pending)).Message);
        else await pending;
    }

    [Fact]
    public void Ordinary_fixture_settings_require_explicit_video_only_and_exact_scope()
    {
        string media = Path.Combine(Path.GetTempPath(), "fixture-media");
        var settings = Settings(media);
        Assert.True(OwnedUtilityFixtureScope.SafeSettings(settings, Target, media));
        var plan = AudioSourcePlan.Create(settings, () => throw new InvalidOperationException("No microphone enumeration"));
        Assert.NotNull(plan.Endpoints);
        Assert.Empty(plan.Endpoints!);
        Assert.Empty(plan.Mics);
        Assert.False(plan.SplitChat);
        Assert.False(plan.SplitMusic);
        Assert.Equal(0, plan.AudioTracks);

        Action<AppSettings>[] invalid =
        [
            s => s.UseAudioEndpoints = false,
            s => s.RecordMic = true,
            s => s.EndpointTracks = [new(EndpointFlow.Playback, "default", "Desktop")],
            s => s.EndpointTracks = [new(EndpointFlow.Microphone, "mic", "Mic", Enabled: false)],
            s => s.Camera = new() { Enabled = true },
            s => s.Voice.Enabled = true,
            s => s.CaptureCursor = true,
            s => s.DiscordCaptureEnabled = true,
            s => s.AllowRecordingDisplaysByDefault = true,
            s => s.AllowedRecordingDisplays = [],
            s => s.AllowedRecordingDisplays = [Target.Display.Identity, "unrelated"],
            s => s.ExcludedGameDisplays = [Target.Display.Identity],
            s => s.UtilityRecordingRules = [UtilityRule.Discord],
            s => s.UtilityRecordingRules = [UtilityRule.Discord, Target.Rule, Target.Rule with { Id = Guid.NewGuid(), Executable = @"C:\Other\Other.exe" }],
            s => s.ClipsFolder = Path.Combine(media, "other"),
            s => s.AdditionalClipSources = [media],
            s => s.OverlapMode = ReplayOverlapMode.CombineAfterRecording,
            s => s.BufferSeconds = 31,
            s => s.RecordFps = 120,
            s => s.RecordResolution = 1080
        ];
        foreach (var change in invalid)
        {
            var mutated = Settings(media);
            change(mutated);
            Assert.False(OwnedUtilityFixtureScope.SafeSettings(mutated, Target, media));
        }
    }

    [Fact]
    public void Exact_target_cannot_be_replaced_by_a_matching_executable_or_monitor()
    {
        Assert.True(OwnedUtilityFixtureScope.ExactTarget(Target, Target));
        Assert.False(OwnedUtilityFixtureScope.ExactTarget(Target, null));
        Assert.False(OwnedUtilityFixtureScope.ExactTarget(Target, Target with { Owner = Target.Owner with { Handle = new IntPtr(18) } }));
        Assert.False(OwnedUtilityFixtureScope.ExactTarget(Target, Target with { Owner = Target.Owner with { Started = 101 } }));
        Assert.False(OwnedUtilityFixtureScope.ExactTarget(Target, Target with { Owner = Target.Owner with { ProcessId = 13 } }));
        Assert.False(OwnedUtilityFixtureScope.ExactTarget(Target, Target with { Owner = Target.Owner with { ThreadId = 14 } }));
        Assert.False(OwnedUtilityFixtureScope.ExactTarget(Target, Target with { Display = new("DISPLAY1", "replacement") }));
        Assert.False(OwnedUtilityFixtureScope.ExactTarget(Target, Target with { Rule = Target.Rule with { Executable = @"C:\Other\Synthetic.exe" } }));

        bool Match(CaptureEngine.MonitorBackend backend, WindowOwner? owner, string? device = "DISPLAY1",
            string? identity = "physical-fixture", bool utility = true, bool companion = false) =>
            OwnedUtilityFixtureScope.MatchesNativeTarget(Target, backend, device, identity, owner, utility, companion);
        var wgc = CaptureEngine.MonitorBackend.GameWindowGraphics;
        Assert.True(Match(wgc, Target.Owner));
        Assert.False(Match(wgc, null));
        Assert.False(Match(wgc, Target.Owner with { Started = 101 }));
        Assert.False(Match(wgc, Target.Owner, device: "DISPLAY2"));
        Assert.False(Match(wgc, Target.Owner, identity: null));
        Assert.False(Match(wgc, Target.Owner, utility: false));
        Assert.False(Match(wgc, Target.Owner, companion: true));
        Assert.False(Match(CaptureEngine.MonitorBackend.GameDisplayFallback, Target.Owner));
        Assert.False(Match(CaptureEngine.MonitorBackend.MonitorOnlyDuplication, Target.Owner));
        Assert.False(Match(CaptureEngine.MonitorBackend.MonitorOnlyGraphics, Target.Owner));
        Assert.False(Match(CaptureEngine.MonitorBackend.ObsGame, Target.Owner));
    }

    [Fact]
    public async Task Fixture_fence_admits_one_attempt_and_never_rearms_after_revocation()
    {
        var fence = new OwnedFixtureFence();
        var attempts = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(fence.TryBegin)));
        Assert.Single(attempts, result => result);
        Assert.True(fence.Attempted);
        fence.Revoke();
        Assert.True(fence.Revoked);
        Assert.False(fence.TryBegin());
        var cancelled = new OwnedFixtureFence();
        cancelled.Revoke();
        Assert.False(cancelled.Attempted);
        Assert.False(cancelled.TryBegin());
    }

    [Fact]
    public void Failed_or_revoked_observation_cannot_rearm_owned_fixture()
    {
        var beforeStart = new OwnedFixtureFence();
        Assert.False(beforeStart.CheckCurrent(() => false));
        Assert.True(beforeStart.Revoked);
        Assert.False(beforeStart.TryBegin());
        Assert.False(beforeStart.CheckCurrent(() => throw new Exception("Revoked verifier must not run")));

        var active = new OwnedFixtureFence();
        Assert.True(active.TryBegin());
        Assert.True(active.CheckCurrent(() => true));
        Assert.False(active.CheckCurrent(() => { active.Revoke(); return true; }));
        Assert.True(active.Attempted);
        Assert.True(active.Revoked);
        Assert.False(active.CheckCurrent(() => true));
    }

    [Fact]
    public void Retained_exclusive_handle_required_and_protected_profile_rejects_before_isolation_callback()
    {
        // These are disposable lock files, never the actual runtime lock.
        string root = Directory.CreateTempSubdirectory("owned-fixture-").FullName;
        try
        {
            string locks = Path.Combine(root, "4. Shared", "Locks");
            Directory.CreateDirectory(locks);
            string path = Path.Combine(locks, "native-preview-runtime.lock");
            File.WriteAllText(path, "");
            using (var shared = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                Assert.False(OwnedUtilityFixtureScope.LeaseCurrent(shared, root));
            using (var readBlocked = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Write))
                Assert.False(OwnedUtilityFixtureScope.LeaseCurrent(readBlocked, root));
            using (var wrong = File.Open(Path.Combine(locks, "other.lock"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                Assert.False(OwnedUtilityFixtureScope.LeaseCurrent(wrong, root));
            var held = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            using (held)
            {
                Assert.True(OwnedUtilityFixtureScope.LeaseCurrent(held, root));
                Assert.False(OwnedUtilityFixtureScope.LeaseCurrent(held, Path.Combine(root, "other")));
                string executable = Path.Combine(root, "fixture.exe");
                File.WriteAllText(executable, "not an executable; never launched");
                var target = Target with { Rule = Target.Rule with { Executable = executable } };
                Assert.Throws<InvalidOperationException>(() => new OwnedUtilityFixtureScope(root, Guid.NewGuid(), target,
                    new string('0', 64), held, () => throw new Exception("Isolation callback must not be reached"), CancellationToken.None));
            }
            Assert.False(OwnedUtilityFixtureScope.LeaseCurrent(held, root));
            Assert.True(OwnedUtilityFixtureScope.Contained(Path.Combine(root, "not-yet", "clip.mkv"), root, allowMissing: true));
            Assert.False(OwnedUtilityFixtureScope.Contained(Path.Combine(root, "..", "elsewhere"), root, allowMissing: true));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
