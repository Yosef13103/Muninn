using QuickClip.Recording;
using QuickClip.Shell;

namespace QuickClip.Tests;

[Collection("Exclusive routing settings file")]
public sealed class RecorderServiceSettingsTests
{
    private static CaptureEngine.ReplayPosition Position(long session, long source, long frame) =>
        new() { Session = session, Source = source, FrameUs = frame, EventUs = frame + 100 };

    [Fact]
    public void Readiness_tracks_native_source_not_only_managed_graph_and_withdraws_on_loss()
    {
        var tracker = new ReplayReadiness();
        Assert.Null(tracker.Observe(true, Position(1, 1, 0), 0));
        long first = tracker.Observe(true, Position(1, 1, 100), 0)!.Value;
        Assert.Equal(first, tracker.Observe(true, Position(1, 1, 200), 0));
        Assert.Null(tracker.Observe(true, null, -1));
        Assert.Equal(first, tracker.Observe(true, Position(1, 1, 300), 0));
        Assert.Null(tracker.Observe(true, Position(1, 2, 300), 300));
        long second = tracker.Observe(true, Position(1, 2, 400), 300)!.Value;
        Assert.True(second > first);
        Assert.Null(tracker.Observe(false, Position(1, 2, 500), 300));
        long third = tracker.Observe(true, Position(1, 2, 600), 300)!.Value;
        Assert.True(third > second);
        tracker.Reset();
        Assert.True(tracker.Observe(true, Position(2, 1, 100), 0) > third);
    }

    [Fact]
    public void A_queued_save_requires_the_same_native_source_before_and_after_the_next_poll()
    {
        var readiness = new ReplayReadiness();
        var original = Position(1, 1, 100);
        long requested = readiness.Observe(true, original, 0)!.Value;
        var replacement = Position(1, 2, 300);

        Assert.True(readiness.Matches(requested, Position(1, 1, 200)));
        Assert.False(readiness.Matches(requested, Position(2, 1, 200)));
        Assert.False(readiness.Matches(requested, replacement));

        long next = readiness.Observe(true, replacement, 200)!.Value;
        Assert.False(readiness.Matches(requested, original));
        Assert.True(readiness.Matches(next, replacement));
        readiness.Reset();
        Assert.False(readiness.Matches(next, replacement));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Queued_save_refuses_replacement_before_staging_even_without_a_new_poll(bool pollReplacement)
    {
        var readiness = new ReplayReadiness();
        var gate = new ReplaySaveGate();
        var current = Position(7, 1, 100);
        long requested = readiness.Observe(true, current, 0)!.Value;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int staged = 0, busy = 0;
        var save = gate.RunAsync<int>(async () =>
        {
            entered.SetResult();
            await release.Task;
            readiness.RequireSavePosition(requested, current, 200);
            return ++staged;
        }, CancellationToken.None);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Null(await gate.RunAsync<int>(() => throw new InvalidOperationException("Duplicate save reached staging"),
                CancellationToken.None, () => busy++));
            current = Position(7, 2, 300); // same managed graph/native session, different source
            if (pollReplacement) readiness.Observe(true, current, 200);
        }
        finally { release.TrySetResult(); }
        var failure = await Assert.ThrowsAsync<IOException>(() => save);
        Assert.Contains("source changed", failure.Message);
        Assert.Equal(0, staged);
        Assert.Equal(1, busy);
        long fresh = readiness.Observe(true, current, 200)!.Value;
        Assert.NotEqual(requested, fresh);
        Assert.Equal(1, await gate.RunAsync<int>(() =>
        {
            readiness.RequireSavePosition(fresh, current, 200);
            return Task.FromResult<int?>(++staged);
        }, CancellationToken.None));
        Assert.Equal(1, staged);
    }
    [Fact]
    public async Task Save_activity_is_admitted_worker_only_and_reports_actual_receipt()
    {
        var gate = new ReplaySaveGate();
        var activity = new ReplaySaveActivityTracker();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var receipt = new ReplaySaveReceipt("fixture.mp4","Game",Guid.NewGuid(),30,
            TimeSpan.FromSeconds(4.5),TimeSpan.FromSeconds(5),TimeSpan.Zero,TimeSpan.FromSeconds(4.5),1,1,null,[]);
        var save = gate.RunAsync(() => activity.RunAsync(30,async () =>
        {
            entered.SetResult();
            await finish.Task;
            return (new SavedClip("fixture.mp4","fixture",4),receipt);
        }),CancellationToken.None);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var active = Assert.IsType<ReplaySaveActivity>(activity.Current);
            Assert.Equal(ReplaySaveStage.Saving,active.Stage);
            Assert.Null(active.ActualDuration);
            Assert.Null(await gate.RunAsync(() => activity.RunAsync(99,() => throw new InvalidOperationException()),
                CancellationToken.None));
            Assert.Equal(active,activity.Current);
        }
        finally { finish.TrySetResult(); }
        Assert.NotNull(await save);
        Assert.Equal(ReplaySaveStage.Succeeded,activity.Current!.Stage);
        Assert.Equal(TimeSpan.FromSeconds(4.5),activity.Current.ActualDuration);
        Assert.Null(await gate.RunAsync(() => activity.RunAsync(30,() => Task.FromResult<(SavedClip,ReplaySaveReceipt)?>(null)),
            CancellationToken.None));
        Assert.Equal(ReplaySaveStage.Failed,activity.Current!.Stage);
        Assert.Null(activity.Current.ActualDuration);
    }

    [Fact]
    public async Task Fresh_window_does_not_show_an_expired_save_success()
    {
        const long saved = 100_000;
        var activity = new ReplaySaveActivityTracker(() => saved);
        var receipt = new ReplaySaveReceipt("fixture.mp4","Game",Guid.NewGuid(),30,
            TimeSpan.FromSeconds(4.5),TimeSpan.FromSeconds(5),TimeSpan.Zero,TimeSpan.FromSeconds(4.5),1,1,null,[]);
        await activity.RunAsync(30,() => Task.FromResult<(SavedClip,ReplaySaveReceipt)?>(
            (new SavedClip("fixture.mp4","fixture",4),receipt)));
        Assert.False(ReplaySaveFeedback.ShouldShow(activity.Current, saved - 1));
        Assert.True(ReplaySaveFeedback.ShouldShow(activity.Current, saved));
        Assert.True(ReplaySaveFeedback.ShouldShow(activity.Current, saved + 2999));
        Assert.False(ReplaySaveFeedback.ShouldShow(activity.Current, saved + 3000));

        // The recorder outlives the window and still holds the success when a new one opens.
        Assert.Equal(ReplaySaveStage.Succeeded,activity.Current!.Stage);
        Assert.False(ReplaySaveFeedback.ShouldShow(activity.Current, saved + 60_000));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Terminal_unsuccessful_feedback_also_expires(bool cancelled)
    {
        var ended = new ReplaySaveActivity(1, cancelled ? ReplaySaveStage.Cancelled : ReplaySaveStage.Failed, 30, null, 11_000);
        Assert.True(ReplaySaveFeedback.ShouldShow(ended, 12_000));
        Assert.False(ReplaySaveFeedback.ShouldShow(ended, 14_000));
        Assert.False(ReplaySaveFeedback.ShouldShow(new(2, ReplaySaveStage.Saving, 30, null), 12_000));
    }

    [Fact]
    public void Ordinary_save_reports_filling_and_errors_before_admission()
    {
        var filling = new RecorderState(true, null, "", [], []) { Mode = RecordingMode.GameTriggered };
        Assert.Equal(new ReplaySaveFailure("The current replay buffer is still filling.", false),
            ReplaySaveFailure.CheckRequest(filling, personal: true, requireReady: true));
        Assert.Null(ReplaySaveFailure.CheckRequest(filling, personal: true, requireReady: false));

        var ready = filling with { ReadyEpoch = 1 };
        Assert.Null(ReplaySaveFailure.CheckRequest(ready, personal: true, requireReady: true));
        Assert.Equal(new ReplaySaveFailure("Source lost", false),
            ReplaySaveFailure.CheckRequest(ready with { Error = "Source lost" }, personal: true, requireReady: true));
    }

    [Fact]
    public void Save_failure_classification_is_fixed_at_request_and_never_suppresses_recovery_errors()
    {
        var idle = new RecorderState(false, null, "", [], []) { Mode = RecordingMode.Armed };
        var expected = ReplaySaveFailure.FromRequest(idle, true);
        Assert.True(expected.Inactive);
        Assert.Contains("No recording", expected.Message);
        var error = ReplaySaveFailure.FromRequest(idle with { Mode = RecordingMode.Recovering, Error = "Source lost" }, true);
        Assert.False(error.Inactive);
        Assert.Equal("Source lost", error.Message);
        Assert.False(ReplaySaveFailure.FromRequest(idle, false).Inactive);
        var unavailable = ReplaySaveFailure.FromRequest(idle with { Mode = RecordingMode.Unavailable }, true);
        Assert.False(unavailable.Inactive);
        Assert.Contains("No decodable replay", unavailable.Message);
        Assert.False(new ReplaySaveFailure("Actual save failed after graph ended", false).Inactive);
    }

    [Fact]
    public void Secondary_backoff_and_stopped_error_are_not_reported_as_ordinary_idle()
    {
        Assert.Equal(RecordingMode.Recovering, Recorder.ProjectIdleMode(RecordingMode.Armed, true, false, true, "retry"));
        Assert.Equal(RecordingMode.Armed, Recorder.ProjectIdleMode(RecordingMode.Armed, true, false, false, null));
        Assert.Equal(RecordingMode.Unavailable, Recorder.ProjectIdleMode(RecordingMode.Off, true, false, false, "failed rollback"));
        Assert.Equal(RecordingMode.Off, Recorder.ProjectIdleMode(RecordingMode.Off, false, false, true, "old"));
        Assert.Equal(RecordingMode.GameTriggered, Recorder.ProjectIdleMode(RecordingMode.GameTriggered, true, true, true, null));
    }

    [Fact]
    public async Task Protected_profile_refuses_live_diagnostics_restart_and_startup_mutation()
    {
        bool disabled = AppSettings.SaveDisabled;
        try
        {
            AppSettings.SaveDisabled = true;
            var recorder = Recorder.Instance;
            var settings = AppSettings.Current;
            var before = settings.RecordingDiagnostics;
            var result = await recorder.ReadDiagnosticsAsync();
            Assert.Null(result.State);
            Assert.Null(result.Stats);
            Assert.False(result.SamplingActive);
            Assert.False((await recorder.SetDiagnosticsAsync(before, !before)).Accepted);
            Assert.False((await recorder.RetryRecordingAsync()).Accepted);
            var microphone = recorder.StartSettingsMicrophoneSample("fixture-not-a-real-device", () => true);
            Assert.True(microphone.Result < 0);
            Assert.Equal(0L, microphone.Token);
            Assert.Equal(before, settings.RecordingDiagnostics);
            Assert.False(Startup.ReadStatus().Available);
            Assert.False(Startup.ChangeRegistration(false, true).Accepted);
        }
        finally { AppSettings.SaveDisabled = disabled; }
    }

    [Fact]
    public void Recovery_notification_waits_for_decodable_replay_and_only_announces_once()
    {
        var policy = new CaptureAlertPolicy();
        Assert.Equal(CaptureAlertKind.Interrupted, policy.Observe(RecordingMode.Unavailable, true, true, false));
        Assert.Equal(CaptureAlertKind.None, policy.Observe(RecordingMode.GameTriggered, true, false, false));
        Assert.Equal(CaptureAlertKind.None, policy.Observe(RecordingMode.GameTriggered, true, false, false));
        Assert.Equal(CaptureAlertKind.Restored, policy.Observe(RecordingMode.GameTriggered, true, false, true));
        Assert.Equal(CaptureAlertKind.None, policy.Observe(RecordingMode.GameTriggered, true, false, true));
    }

    [Fact]
    public void Startup_registration_never_overwrites_conflicting_or_unknown_entry()
    {
        const string command = "\"C:\\App\\Muninn.exe\" --windows-startup";
        Assert.Null(WindowsStartupStatus.FromEntry(null, null).Registered);
        Assert.False(WindowsStartupStatus.FromEntry(command, 42).Available);
        Assert.False(WindowsStartupStatus.FromEntry(command, "other executable").Available);
        Assert.True(WindowsStartupStatus.FromEntry(command, command.ToUpperInvariant()).Registered);
        int writes = 0;
        object? entry = "other executable";
        WindowsStartupStatus Read() => WindowsStartupStatus.FromEntry(command, entry);
        void Write(bool value) { writes++; entry = value ? command : null; }
        Assert.False(WindowsStartupStatus.Change(false, true, Read, Write).Accepted);
        Assert.Equal(0, writes);
        entry = null;
        Assert.True(WindowsStartupStatus.Change(false, true, Read, Write).Accepted);
        Assert.Equal(command, entry);
        Assert.False(WindowsStartupStatus.Change(false, true, Read, Write).Accepted);
        Assert.Equal(1, writes);
        Assert.False(WindowsStartupStatus.Change(true, false, Read, _ => throw new IOException("denied")).Accepted);
        Assert.Equal(command, entry);
        Assert.True(WindowsStartupStatus.Change(true, false, Read, Write).Accepted);
        Assert.Null(entry);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Diagnostics_persists_without_starting_off_or_armed_and_rolls_back_active_failure(bool enabled, bool active)
    {
        var s = new AppSettings { RecordingEnabled = enabled, RecordingDiagnostics = false };
        int saves = 0, restarts = 0;
        bool Save(bool value) { saves++; s.RecordingDiagnostics = value; return true; }
        Assert.False(Recorder.ChangeDiagnostics(s, true, false, Save, active, () => true, () => {}).Accepted);
        Assert.True(Recorder.ChangeDiagnostics(s, false, false, Save, active, () => true, () => {}).Accepted);
        Assert.False(Recorder.ChangeDiagnostics(s, false, true, _ => false, active, () => throw new Exception(), () => {}).Accepted);
        Assert.Equal(0, saves);
        var result = Recorder.ChangeDiagnostics(s, false, true, Save, active,
            () => ++restarts == 2, () => throw new Exception("rollback succeeded"));
        Assert.Equal(!active, result.Accepted);
        Assert.Equal(!active, s.RecordingDiagnostics);
        Assert.Equal(active ? 2 : 1, saves);
        Assert.Equal(active ? 2 : 0, restarts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Diagnostics_rollback_failure_or_failed_recovery_stops_graph(bool rollbackSaved)
    {
        var s = new AppSettings { RecordingEnabled = true };
        int saves = 0, stops = 0;
        var result = Recorder.ChangeDiagnostics(s, false, true, value =>
        {
            if (++saves > 1 && !rollbackSaved) return false;
            s.RecordingDiagnostics = value;
            return true;
        }, true, () => false, () => stops++);
        Assert.False(result.Accepted);
        Assert.Equal(1, stops);
        Assert.Equal(!rollbackSaved, s.RecordingDiagnostics);
    }

    [Fact]
    public void Startup_and_diagnostics_actual_disposable_file_save_failure_and_restart_semantics()
    {
        string path = Path.GetFullPath(AppSettings.FilePath);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), path, StringComparison.OrdinalIgnoreCase);
        var previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
        bool disabled = AppSettings.SaveDisabled;
        var s = new AppSettings { RecordingEnabled = false, ReplayOnboardingCompleted = true };
        var before = RecordingStartupPreferences.Read(s);
        var next = new RecordingStartupPreferences(true, false, false);
        try
        {
            AppSettings.SaveDisabled = false;
            Assert.True(s.TrySave());
            Assert.True(RecordingStartupPreferences.Change(s, before, next, x => s.TrySave(startup: x)).Accepted);
            Assert.True(Recorder.ChangeDiagnostics(s, false, true, x => s.TrySave(recordingDiagnostics: x),
                false, () => throw new Exception(), () => throw new Exception()).Accepted);
            Assert.False(s.RecordingEnabled);
            var bytes = File.ReadAllBytes(path);
            var reloaded = AppSettings.Parse(File.ReadAllText(path));
            Assert.Equal(next, RecordingStartupPreferences.Read(reloaded));
            Assert.True(reloaded.RecordingDiagnostics);
            reloaded.ApplyReplayStartupPreference(false);
            Assert.False(reloaded.RecordingEnabled);
            reloaded.ApplyReplayStartupPreference(true);
            Assert.True(reloaded.RecordingEnabled);
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.False(RecordingStartupPreferences.Change(s, next, before, x => s.TrySave(startup: x)).Accepted);
                Assert.False(Recorder.ChangeDiagnostics(s, true, false, x => s.TrySave(recordingDiagnostics: x),
                    false, () => throw new Exception(), () => throw new Exception()).Accepted);
            }
            Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.Equal(next, RecordingStartupPreferences.Read(s));
            Assert.True(s.RecordingDiagnostics);
            Assert.False(RecordingStartupPreferences.Change(s, before, next, _ => throw new Exception()).Accepted);
            Assert.True(RecordingStartupPreferences.Change(s, next, before, x => s.TrySave(startup: x)).Accepted);
            Assert.Equal(before, RecordingStartupPreferences.Read(AppSettings.Parse(File.ReadAllText(path))));
        }
        finally
        {
            AppSettings.SaveDisabled = disabled;
            if (previous == null) File.Delete(path);
            else File.WriteAllBytes(path, previous);
        }
    }
}
