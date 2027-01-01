using Muninn.NativeUi;
using Muninn.Recording;
using Muninn.Shell;

namespace Muninn.Tests;

// The Record lane's host logic against a fixture backend: what is asked of the native writer, what is believed about its
// answers, and what survives a crash. No capture, hotkey registration, media or permission is used.
public sealed class FullRecordingServiceTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "muninn-fullsvc-" + Guid.NewGuid().ToString("N"));
    private readonly FixtureBackend backend = new();
    private FullRecordingAdmission admission = FullRecordingAdmission.Yes;
    private long? hostEpoch = 11;
    private long freeBytes = 50L << 30;

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch (IOException) { }
    }

    private FullRecordingService Service(Func<string, long>? fileSize = null)
    {
        var storage = new FullRecordingStorage(() => Path.Combine(root, "Recordings"), Path.Combine(root, "journal"), () => freeBytes, fileSize);
        backend.Folder = Path.Combine(root, "Recordings");
        return new(backend, storage, () => admission, () => hostEpoch, () =>
        {
            duringFileWork?.Invoke();                // Start reads the clock while it allocates and journals: after its first checks, before the writer
            return new DateTimeOffset(2026, 12, 20, 14, 3, 11, TimeSpan.Zero);
        });
    }

    private Action? duringFileWork;

    [Fact]
    public void Losing_primary_ownership_during_allocation_never_starts_another_source()
    {
        var service = Service();
        var intent = service.RequestStart()!.Value;
        bool current = true;
        duringFileWork = () => current = false;
        var refused = service.Start(intent, () => current);
        Assert.Equal(FullRecordingEnd.Refused, refused.End);
        Assert.Equal(0, backend.StartCalls);
        Assert.True(JournalEmpty());
        Assert.NotNull(service.RequestStart());
    }

    private bool JournalEmpty() =>
        !Directory.Exists(Path.Combine(root, "journal")) || !Directory.EnumerateFiles(Path.Combine(root, "journal")).Any();

    [Fact]
    public void Start_never_arms_capture_and_refusals_name_their_reason()
    {
        var service = Service();
        admission = new(false, "recording.blocked.notready");
        var refused = service.Start();
        Assert.Equal(FullRecordingPhase.Idle, refused.Phase);
        Assert.Equal("recording.blocked.notready", refused.BlockedReasonKey);
        Assert.Equal(0, backend.StartCalls);

        admission = FullRecordingAdmission.Yes;
        backend.Epoch = null;                      // the capture graph is not running: the lane never starts one
        Assert.Equal("recording.blocked.notready", service.Start().BlockedReasonKey);
        backend.Epoch = new() { Session = 3, Source = 1 };
        freeBytes = 10 << 20;
        Assert.Equal("recording.blocked.disk", service.Start().BlockedReasonKey);
        Assert.Equal(0, backend.StartCalls);
        Assert.False(Directory.Exists(Path.Combine(root, "journal")) && Directory.EnumerateFiles(Path.Combine(root, "journal")).Any());
    }

    [Fact]
    public void A_native_refusal_is_a_visible_failure_and_leaves_no_journal()
    {
        var service = Service();
        backend.Refuse = "The recording source changed or is not ready; a recording was not started.";
        var status = service.Start();
        Assert.Equal(FullRecordingPhase.Failed, status.Phase);
        Assert.Equal(backend.Refuse, status.Detail);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(root, "journal")));
        Assert.Contains("Recording failed", FullRecordingPresenter.Present(status, FullRecordingAdmission.Yes).Label);
    }

    [Fact]
    public void Recording_is_reported_only_from_measured_writer_progress()
    {
        var service = Service();
        var started = service.Start();
        Assert.Equal(FullRecordingPhase.Starting, started.Phase);
        Assert.Equal(new CaptureEngine.ReplayPosition { Session = 3, Source = 1 }, backend.StartedEpoch);
        Assert.Contains("Starting", FullRecordingPresenter.Present(started, FullRecordingAdmission.Yes).Label);
        Assert.Single(Directory.EnumerateFiles(Path.Combine(root, "journal")));          // durable before the first frame

        backend.Native = backend.Native!.Value with { Phase = 2, VideoPackets = 0 };
        Assert.Equal(FullRecordingPhase.Starting, service.Poll().Phase);                 // armed, waiting for a key frame: not "REC"

        backend.Native = backend.Native.Value with { Phase = 2, VideoPackets = 900, DurationUs = 15_000_000, BytesWritten = 42L << 20, MillisecondsSinceWrite = 80 };
        var recording = service.Poll();
        Assert.Equal(FullRecordingPhase.Recording, recording.Phase);
        Assert.Equal(TimeSpan.FromSeconds(15), recording.Elapsed);   // container time, not wall clock
        Assert.False(recording.Stalled);
        var view = FullRecordingPresenter.Present(recording, FullRecordingAdmission.Yes);
        Assert.StartsWith("REC 00:15", view.Label);
        Assert.True(view.CanStop && !view.CanStart);

        backend.Native = backend.Native.Value with { MillisecondsSinceWrite = 4200 };
        var stalled = service.Poll();
        Assert.True(stalled.Stalled);
        Assert.Equal(FullRecordingMark.Stalled, FullRecordingPresenter.Present(stalled, FullRecordingAdmission.Yes).Mark);
        Assert.Contains("no new frames", FullRecordingPresenter.Present(stalled, FullRecordingAdmission.Yes).Label);
    }

    [Fact]
    public void Saved_means_the_verified_file_exists_not_that_stop_was_requested()
    {
        var service = Service();
        service.Start();
        backend.Native = backend.Native!.Value with { Phase = 2, VideoPackets = 10, DurationUs = 2_000_000 };
        backend.StopWritesFile = false;            // the writer claims success but nothing is on disk
        var lying = service.Stop();
        Assert.Equal(FullRecordingPhase.Failed, lying.Phase);
        Assert.Equal(FullRecordingEnd.VerifyFailed, lying.End);

        service.Acknowledge();
        service.Start();
        backend.Native = backend.Native!.Value with { Phase = 2, VideoPackets = 10, DurationUs = 5_000_000 };
        backend.StopWritesFile = true;
        var saved = service.Stop();
        Assert.Equal(FullRecordingPhase.Saved, saved.Phase);
        Assert.True(File.Exists(saved.Path));
        Assert.EndsWith(".mkv", saved.Path);
        Assert.Equal(new FileInfo(saved.Path!).Length, saved.Bytes);
        Assert.Contains("Saved", FullRecordingPresenter.Present(saved, FullRecordingAdmission.Yes).Label);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(root, "journal")));          // nothing left to recover
        Assert.True(backend.Cleared);
        Assert.False(service.Status.Active);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Unreadable_final_metadata_preserves_journal_and_releases_writer(bool poll)
    {
        var service = Service(_ => throw (poll ? new UnauthorizedAccessException() : new IOException()));
        service.Start();
        if (poll)
        {
            backend.WriteFinal();
            backend.Native = backend.Native!.Value with { Phase = 4 };
        }
        var failed = poll ? service.Poll() : service.Stop();
        Assert.Equal(FullRecordingPhase.Failed, failed.Phase);
        Assert.Equal(FullRecordingEnd.VerifyFailed, failed.End);
        Assert.Null(failed.Path);
        Assert.True(backend.Cleared);
        Assert.True(File.Exists(backend.StartedPath));
        Assert.Single(Directory.EnumerateFiles(Path.Combine(root, "journal")));
        service.Acknowledge();
        Assert.True(service.Start().Active);
        service.Stop();
    }

    [Fact]
    public void A_forced_end_is_announced_with_its_reason_and_the_file_is_kept()
    {
        var service = Service();
        service.Start();
        backend.Native = backend.Native!.Value with { Phase = 2, VideoPackets = 50, DurationUs = 1_000_000 };
        service.Poll();
        backend.WriteFinal();
        backend.Native = backend.Native.Value with { Phase = 4, Reason = (int)FullRecordingEnd.SourceChanged, DurationUs = 8_000_000 };
        var ended = service.Poll();
        Assert.Equal(FullRecordingPhase.Saved, ended.Phase);
        Assert.Equal(FullRecordingEnd.SourceChanged, ended.End);
        var view = FullRecordingPresenter.Present(ended, FullRecordingAdmission.Yes);
        Assert.Contains("the capture source changed", view.Label);
        Assert.Equal(FullRecordingInk.Warn, view.Ink);
    }

    [Fact]
    public void Startup_recovery_cannot_claim_an_already_active_writer()
    {
        var service = Service();
        service.Start();
        backend.WritePart();
        var part = backend.StartedPath + ".part";
        var before = File.ReadAllBytes(part);
        Assert.Null(service.RecoverInterrupted());
        Assert.True(service.Status.Active);
        Assert.Equal(before, File.ReadAllBytes(part));
        Assert.Single(Directory.EnumerateFiles(Path.Combine(root, "journal")));
        Assert.Equal(FullRecordingPhase.Saved, service.Stop().Phase);
    }

    [Fact]
    public void Failed_writer_without_visible_partial_keeps_the_journal_until_recovery()
    {
        var service = Service();
        service.Start();
        backend.Native = backend.Native!.Value with { Phase = 5, Reason = (int)FullRecordingEnd.WriteFailed };
        Assert.Equal(FullRecordingPhase.Failed, service.Poll().Phase);
        Assert.Single(Directory.EnumerateFiles(Path.Combine(root, "journal")));
        Assert.Null(service.RecoverInterrupted());
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(root, "journal")));
    }

    [Fact]
    public void A_write_failure_keeps_the_partial_file_visibly_partial_and_never_says_saved()
    {
        var service = Service();
        service.Start();
        backend.WritePart();
        backend.Native = backend.Native!.Value with { Phase = 5, Reason = (int)FullRecordingEnd.WriteFailed, Error = -28, VideoPackets = 30, BytesWritten = 1000 };
        var failed = service.Poll();
        Assert.Equal(FullRecordingPhase.Failed, failed.Phase);
        Assert.NotNull(failed.Path);
        Assert.Contains("(partial)", failed.Path);
        Assert.True(File.Exists(failed.Path));
        Assert.False(File.Exists(backend.StartedPath + ".part"));
        Assert.DoesNotContain("Saved", FullRecordingPresenter.Present(failed, FullRecordingAdmission.Yes).Label);
    }

    [Fact]
    public void Polling_an_idle_lane_does_no_work_and_a_stop_in_flight_owns_the_native_result()
    {
        var service = Service();
        service.Poll();
        Assert.Equal(0, backend.StatusCalls);

        service.Start();
        backend.Native = backend.Native!.Value with { Phase = 2, VideoPackets = 5 };
        int calls = backend.StatusCalls;
        backend.HoldStop = true;
        var stop = Task.Run(service.Stop);
        Assert.True(backend.StopEntered.Wait(TimeSpan.FromSeconds(5)));
        service.Poll();                                    // must not read or clear the result Stop is waiting for
        Assert.Equal(calls, backend.StatusCalls);
        backend.ReleaseStop.Set();
        Assert.Equal(FullRecordingPhase.Saved, stop.Result.Phase);
    }

    [Fact]
    public void An_interrupted_recording_is_recovered_never_deleted_and_never_starts_capture()
    {
        var service = Service();
        service.Start();
        backend.WritePart(bytes: 4096);
        var path = backend.StartedPath!;
        // Crash: a new process finds the journal and the part file.
        var next = Service();
        backend.Native = null;
        var recovered = next.RecoverInterrupted();
        Assert.Equal(FullRecordingPhase.Interrupted, recovered!.Phase);
        Assert.Contains("(recovered partial)", recovered.Path);
        Assert.True(File.Exists(recovered.Path));
        Assert.Equal(4096, new FileInfo(recovered.Path!).Length);
        Assert.False(File.Exists(path + ".part"));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(root, "journal")));
        Assert.Equal(1, backend.StartCalls);                      // recovery never asked the engine for anything
        Assert.Contains("interrupted", FullRecordingPresenter.Present(recovered, FullRecordingAdmission.Yes).Label);
        Assert.Null(next.RecoverInterrupted());                   // handled once
    }

    [Fact]
    public void An_empty_part_file_is_cleaned_up_but_an_existing_final_file_is_never_touched()
    {
        var service = Service();
        service.Start();
        backend.WritePart(bytes: 0);
        Assert.Null(Service().RecoverInterrupted());
        Assert.False(File.Exists(backend.StartedPath + ".part"));

        service = Service();
        service.Start();
        backend.WriteFinal(bytes: 777);                        // finished, but the journal outlived it
        Assert.Null(Service().RecoverInterrupted());
        Assert.Equal(777, new FileInfo(backend.StartedPath!).Length);
    }

    [Fact]
    public void Unique_names_never_overwrite_an_earlier_recording()
    {
        var service = Service();
        var first = backend.StartedPathOf(service);
        var second = backend.StartedPathOf(Service());
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Admission_follows_existing_capture_facts_only()
    {
        RecorderState Running(RecordingMode mode, long? epoch) =>
            new RecorderState(true, null, "", [], []) { Mode = mode, ReadyEpoch = epoch };
        Assert.True(FullRecordingAdmission.Evaluate(true, true, true, Running(RecordingMode.GameTriggered, 4)).Allowed);
        Assert.True(FullRecordingAdmission.Evaluate(true, true, true, Running(RecordingMode.ManualDesktop, 4)).Allowed);
        Assert.Equal("recording.blocked.notready", FullRecordingAdmission.Evaluate(true, true, true, Running(RecordingMode.GameTriggered, null)).ReasonKey);
        Assert.Equal("recording.blocked.notready", FullRecordingAdmission.Evaluate(true, true, true,
            new RecorderState(false, null, "", [], []) { Mode = RecordingMode.Armed }).ReasonKey);
        Assert.Equal("recording.blocked.companion", FullRecordingAdmission.Evaluate(true, true, true, Running(RecordingMode.Companion, 4)).ReasonKey);
        Assert.Equal("recording.blocked.off", FullRecordingAdmission.Evaluate(true, true, false, Running(RecordingMode.GameTriggered, 4)).ReasonKey);
        Assert.Equal("recording.blocked.engine", FullRecordingAdmission.Evaluate(true, false, true, Running(RecordingMode.GameTriggered, 4)).ReasonKey);
        Assert.Equal("recording.blocked.host", FullRecordingAdmission.Evaluate(false, true, true, Running(RecordingMode.GameTriggered, 4)).ReasonKey);
    }

    [Fact]
    public void The_recording_hotkey_is_unbound_by_default_and_cannot_duplicate_another_command()
    {
        var settings = new AppSettings();
        Assert.True(RecordingHotkeys.Read(settings, RecordingCommand.ToggleRecording).IsEmpty);
        Assert.True(RecordingHotkeys.Default(RecordingCommand.ToggleRecording).IsEmpty);
        RecordingHotkeys.Write(settings, RecordingCommand.ToggleRecording, RecordingHotkeys.Read(settings, RecordingCommand.SaveClip));
        var results = RecordingHotkeys.Register(settings, personal: true, (_, _) => true);
        Assert.Equal(HotkeyRegistration.Registered, results[RecordingCommand.SaveClip]);
        Assert.Equal(HotkeyRegistration.Duplicate, results[RecordingCommand.ToggleRecording]);

        RecordingHotkeys.Write(settings, RecordingCommand.ToggleRecording, new Hotkey(Hotkey.Alt, 0x78));   // Alt+F9
        results = RecordingHotkeys.Register(settings, personal: true, (command, _) => command != RecordingCommand.ToggleRecording);
        Assert.Equal(HotkeyRegistration.Unavailable, results[RecordingCommand.ToggleRecording]);           // owned by another app
        Assert.True(RecordingHotkeys.CanDispatch(RecordingCommand.ToggleRecording, settings, true, false));
        Assert.Equal(6, (int)RecordingCommand.ToggleRecording);                                           // existing command ids are unchanged
        Assert.Equal(5, (int)RecordingCommand.ToggleCameraVisibility);
    }

    [Fact]
    public void Presentation_states_are_distinct_facts_with_stable_localized_keys()
    {
        var idle = FullRecordingPresenter.Present(FullRecordingStatus.Idle, FullRecordingAdmission.Yes);
        Assert.Equal("Not recording", idle.Label);
        Assert.True(idle.CanStart && !idle.CanStop);
        var blocked = FullRecordingPresenter.Present(FullRecordingStatus.Idle, new(false, "recording.blocked.notready"));
        Assert.False(blocked.CanStart);
        Assert.Contains("Start capture first", blocked.Label);
        Assert.DoesNotContain("recording.blocked", blocked.Label);     // every key resolved
        foreach (var end in Enum.GetValues<FullRecordingEnd>())
            Assert.DoesNotContain("recording.end.", FullRecordingPresenter.EndText(end));
        Assert.Equal("01:02:03", FullRecordingPresenter.Clock(new TimeSpan(1, 2, 3)));
        Assert.Equal("02:03", FullRecordingPresenter.Clock(new TimeSpan(0, 2, 3)));
        Assert.Equal("1.5 GB", FullRecordingPresenter.Size((long)(1.5 * (1L << 30))));
    }

    [Fact]
    public void Every_start_outcome_is_published_so_the_host_can_announce_it()
    {
        var service = Service();
        var seen = new List<FullRecordingStatus>();
        service.Changed += seen.Add;
        admission = new(false, "recording.blocked.notready");
        var first = service.Start();
        var second = service.Start();                               // the same refusal again is a new request, not a repeat of the first
        Assert.Equal(2, seen.Count);
        Assert.Equal(FullRecordingEnd.Refused, seen[0].End);
        Assert.NotEqual(first.Attempt, second.Attempt);

        admission = FullRecordingAdmission.Yes;
        backend.Refuse = "no";
        var failed = service.Start();
        Assert.Equal(3, seen.Count);
        Assert.Equal(FullRecordingPhase.Failed, seen[2].Phase);
        Assert.Equal(failed.Attempt, seen[2].Attempt);
        backend.Refuse = null;
        Assert.Equal(FullRecordingPhase.Starting, service.Start().Phase);
        Assert.Equal(4, seen.Count);
    }

    [Fact]
    public void A_native_start_that_throws_is_a_visible_failure_and_leaves_no_journal()
    {
        var service = Service();
        backend.ThrowOnStart = true;
        var status = service.Start();
        Assert.Equal(FullRecordingPhase.Failed, status.Phase);
        Assert.Equal(FullRecordingEnd.OpenFailed, status.End);
        Assert.False(status.Active);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(root, "journal")));
        backend.ThrowOnStart = false;
        Assert.Equal(FullRecordingPhase.Starting, service.Start().Phase);   // the lane is not wedged
    }

    [Fact]
    public void A_stop_that_throws_or_returns_nothing_final_fails_visibly_and_keeps_the_partial()
    {
        var service = Service();
        service.Start();
        backend.WritePart(bytes: 4096);
        backend.Native = backend.Native!.Value with { Phase = 2, VideoPackets = 10 };
        backend.ThrowOnStop = true;
        var thrown = service.Stop();
        Assert.Equal(FullRecordingPhase.Failed, thrown.Phase);
        Assert.False(service.Status.Active);                          // never stuck in Stopping
        Assert.Contains("(partial)", thrown.Path);
        Assert.True(File.Exists(thrown.Path));

        backend.ThrowOnStop = false;
        service.Acknowledge();
        service.Start();
        backend.Native = backend.Native!.Value with { Phase = 2, VideoPackets = 10 };
        backend.StopStatus = backend.Native;                          // not a final phase: a finished file is not proven
        backend.StopWritesFile = false;
        var unproven = service.Stop();
        Assert.Equal(FullRecordingPhase.Failed, unproven.Phase);
        Assert.False(service.Status.Active);
    }

    [Fact]
    public void Readers_and_polls_never_wait_for_a_start_in_flight()
    {
        var service = Service();
        backend.HoldStart = true;
        var start = Task.Run(service.Start);
        Assert.True(backend.StartEntered.Wait(TimeSpan.FromSeconds(5)));
        var read = Task.Run(() => (service.Status, service.Poll(), service.Admission));
        Assert.True(read.Wait(TimeSpan.FromSeconds(2)), "Status and Poll must not wait behind the native start");
        Assert.Equal(FullRecordingPhase.Idle, read.Result.Item1.Phase);
        backend.ReleaseStart.Set();
        Assert.Equal(FullRecordingPhase.Starting, start.Result.Phase);
    }

    [Fact]
    public void A_poll_that_hits_a_failing_native_status_ends_the_recording_visibly()
    {
        var service = Service();
        service.Start();
        backend.Native = backend.Native!.Value with { Phase = 2, VideoPackets = 3 };
        service.Poll();
        backend.ThrowOnStatus = true;
        var lost = service.Poll();
        Assert.Equal(FullRecordingPhase.Failed, lost.Phase);
        Assert.False(service.Status.Active);
    }

    [Fact]
    public void A_start_claimed_for_one_ready_epoch_is_refused_when_another_became_ready()
    {
        var service = Service();
        var intent = service.RequestStart();
        Assert.NotNull(intent);
        Assert.Equal(11, intent!.Value.ReadyEpoch);
        hostEpoch = 12;                                              // a different source became ready between the click and the writer
        var refused = service.Start(intent.Value);
        Assert.Equal(FullRecordingPhase.Idle, refused.Phase);
        Assert.Equal(FullRecordingEnd.Refused, refused.End);
        Assert.Equal("recording.blocked.notready", refused.BlockedReasonKey);
        Assert.Equal(0, backend.StartCalls);                         // never retargeted
        Assert.True(JournalEmpty());

        Assert.Equal(FullRecordingPhase.Starting, service.Start().Phase);   // a fresh click names the new epoch
        Assert.Equal(1, backend.StartCalls);
    }

    [Fact]
    public void A_click_before_anything_was_ready_never_starts_a_source_that_became_ready_later()
    {
        hostEpoch = null;
        var service = Service();
        var intent = service.RequestStart()!.Value;
        hostEpoch = 11;
        Assert.Equal("recording.blocked.notready", service.Start(intent).BlockedReasonKey);
        Assert.Equal(0, backend.StartCalls);
    }

    [Theory]
    [InlineData("epoch")]
    [InlineData("source")]
    [InlineData("permission")]
    public void Source_or_permission_changes_during_the_file_work_are_refused_at_the_writers_door(string change)
    {
        var service = Service();
        duringFileWork = () =>
        {
            switch (change)
            {
                case "epoch": hostEpoch = 12; break;
                case "source": backend.Epoch = new() { Session = 3, Source = 2 }; break;
                default: admission = new(false, "recording.blocked.off"); break;
            }
        };
        var refused = service.Start();
        Assert.Equal(FullRecordingPhase.Idle, refused.Phase);
        Assert.Equal(FullRecordingEnd.Refused, refused.End);
        Assert.Equal(change == "permission" ? "recording.blocked.off" : "recording.blocked.notready", refused.BlockedReasonKey);
        Assert.Equal(0, backend.StartCalls);
        Assert.False(service.Status.Active);
        Assert.True(JournalEmpty());                                 // the journal written before the check is withdrawn
    }

    [Fact]
    public void Only_one_start_can_be_pending_and_a_finished_one_frees_the_slot()
    {
        var service = Service();
        var first = service.RequestStart();
        Assert.NotNull(first);
        Assert.Null(service.RequestStart());                         // a second click while the first is pending is rejected
        Assert.Equal(FullRecordingPhase.Idle, service.Start().Phase);   // and does not start anything either
        Assert.Equal(0, backend.StartCalls);

        Assert.Equal(FullRecordingPhase.Starting, service.Start(first!.Value).Phase);
        Assert.Equal(1, backend.StartCalls);
        Assert.Equal(FullRecordingPhase.Starting, service.Start(first.Value).Phase);   // the same claim cannot start a second writer
        Assert.Null(service.RequestStart());                         // active
        Assert.Equal(1, backend.StartCalls);

        service.Stop();
        service.Acknowledge();
        Assert.NotNull(service.RequestStart());
    }

    [Fact]
    public void A_refused_or_failed_start_releases_the_pending_slot()
    {
        var service = Service();
        admission = new(false, "recording.blocked.off");
        Assert.Equal(FullRecordingEnd.Refused, service.Start().End);
        admission = FullRecordingAdmission.Yes;
        backend.ThrowOnStart = true;
        Assert.Equal(FullRecordingPhase.Failed, service.Start().Phase);
        backend.ThrowOnStart = false;
        Assert.Equal(FullRecordingPhase.Starting, service.Start().Phase);
    }

    [Fact]
    public void Shutdown_cancels_a_pending_start_and_nothing_can_start_afterwards()
    {
        var service = Service();
        var intent = service.RequestStart()!.Value;                  // queued, not yet running
        Assert.Equal(FullRecordingPhase.Idle, service.Close().Phase);
        Assert.Equal(FullRecordingPhase.Idle, service.Start(intent).Phase);
        Assert.Equal(0, backend.StartCalls);
        Assert.Null(service.RequestStart());
        Assert.Equal(FullRecordingPhase.Idle, service.Start().Phase);
        Assert.Equal(0, backend.StartCalls);
        Assert.True(JournalEmpty());
    }

    [Fact]
    public void Shutdown_during_the_start_file_work_withdraws_the_start_before_the_writer()
    {
        var service = Service();
        Task<FullRecordingStatus>? close = null;
        duringFileWork = () =>
        {
            if (close != null) return;
            close = Task.Run(service.Close);
            Assert.True(SpinWait.SpinUntil(() => service.Closed, TimeSpan.FromSeconds(5)));   // Close now waits behind this start
        };
        var result = service.Start();
        Assert.Equal(FullRecordingPhase.Idle, result.Phase);
        Assert.Equal(0, backend.StartCalls);
        Assert.True(close!.Wait(TimeSpan.FromSeconds(5)));
        Assert.False(close.Result.Active);
        Assert.Equal(0, backend.StartCalls);
        Assert.True(JournalEmpty());
    }

    [Fact]
    public void Shutdown_waits_for_a_start_inside_the_writer_then_finalizes_what_it_started()
    {
        var service = Service();
        backend.HoldStart = true;
        var start = Task.Run(service.Start);
        Assert.True(backend.StartEntered.Wait(TimeSpan.FromSeconds(5)));
        var close = Task.Run(service.Close);
        Assert.True(SpinWait.SpinUntil(() => service.Closed, TimeSpan.FromSeconds(5)));
        Assert.False(close.IsCompleted);                             // draining: the start is still inside the native call
        backend.ReleaseStart.Set();
        Assert.True(close.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(FullRecordingPhase.Starting, start.Result.Phase);
        Assert.True(backend.StopEntered.IsSet);                      // the writer this host owns was finalized, not leaked
        Assert.Equal(FullRecordingPhase.Saved, close.Result.Phase);
        Assert.True(File.Exists(close.Result.Path));
        Assert.False(service.Status.Active);
        Assert.Null(service.RequestStart());
    }

    [Fact]
    public void Stop_is_bound_to_the_attempt_the_user_saw()
    {
        var service = Service();
        var first = service.Start();
        backend.Native = backend.Native!.Value with { Phase = 2, VideoPackets = 5, DurationUs = 1_000_000 };
        Assert.Equal(first, service.Stop(first.Attempt + 1));        // not this recording: nothing is stopped
        Assert.False(backend.StopEntered.IsSet);
        Assert.Equal(FullRecordingPhase.Starting, service.Status.Phase);
        Assert.Equal(FullRecordingPhase.Saved, service.Stop(first.Attempt).Phase);
        service.Acknowledge();

        var second = service.Start();
        Assert.NotEqual(first.Attempt, second.Attempt);
        backend.StopEntered.Reset();
        Assert.Equal(FullRecordingPhase.Starting, service.Stop(first.Attempt).Phase);   // a late stop for attempt one leaves attempt two alone
        Assert.False(backend.StopEntered.IsSet);
        Assert.True(service.Status.Active);
    }

    [Fact]
    public void A_second_stop_during_a_stop_in_flight_answers_without_waiting()
    {
        var service = Service();
        var started = service.Start();
        backend.HoldStop = true;
        var stop = Task.Run(() => service.Stop(started.Attempt));
        Assert.True(backend.StopEntered.Wait(TimeSpan.FromSeconds(5)));
        var again = Task.Run(() => service.Stop(started.Attempt));
        Assert.True(again.Wait(TimeSpan.FromSeconds(2)), "a duplicate stop must not queue behind the native stop");
        Assert.Equal(FullRecordingPhase.Stopping, again.Result.Phase);
        backend.ReleaseStop.Set();
        Assert.Equal(FullRecordingPhase.Saved, stop.Result.Phase);
    }

    [Fact]
    public void A_stop_that_returns_another_writers_terminal_status_fails_closed()
    {
        var service = Service();
        service.Start();
        backend.WritePart(bytes: 4096);
        backend.Native = backend.Native!.Value with { Phase = 2, VideoPackets = 10 };
        backend.StopWritesFile = false;
        backend.StopStatus = backend.Native.Value with { Id = 99, Phase = 4, Reason = 1, BytesWritten = 4096 };   // a terminal result, but not ours
        var stopped = service.Stop();
        Assert.Equal(FullRecordingPhase.Failed, stopped.Phase);
        Assert.NotEqual(FullRecordingPhase.Saved, stopped.Phase);
        Assert.False(service.Status.Active);
        Assert.Contains("(partial)", stopped.Path);
        Assert.True(File.Exists(stopped.Path));
    }

    [Fact]
    public void Listeners_see_changes_one_at_a_time_in_the_order_they_happened()
    {
        var service = Service();
        service.Start();
        backend.Native = backend.Native!.Value with { Phase = 2, VideoPackets = 10 };
        var seen = new List<FullRecordingPhase>();
        int inside = 0, deepest = 0;
        using var ackDone = new ManualResetEventSlim();
        Task? acknowledge = null;
        service.Changed += status =>
        {
            int now = Interlocked.Increment(ref inside);
            deepest = Math.Max(deepest, now);
            lock (seen) seen.Add(status.Phase);
            if (status.Phase == FullRecordingPhase.Saved)
            {
                // While this listener is still handling "Saved", another thread acknowledges it. Delivery stays ordered and
                // serialized: the acknowledgement's "Idle" cannot reach a listener before this call returns.
                acknowledge = Task.Run(() => { service.Acknowledge(); ackDone.Set(); });
                Assert.False(ackDone.Wait(TimeSpan.FromMilliseconds(300)));
            }
            Interlocked.Decrement(ref inside);
        };
        Assert.Equal(FullRecordingPhase.Saved, service.Stop().Phase);
        Assert.True(acknowledge!.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, deepest);
        Assert.Equal(new[] { FullRecordingPhase.Stopping, FullRecordingPhase.Saved, FullRecordingPhase.Idle }, seen.ToArray());
        Assert.Equal(FullRecordingPhase.Idle, service.Status.Phase);
    }

    private sealed class FixtureBackend : IFullRecordingBackend
    {
        public bool Available { get; set; } = true;
        public CaptureEngine.ReplayPosition? Epoch = new() { Session = 3, Source = 1 };
        public string? Refuse;
        public CaptureEngine.FullRecordingNativeStatus? Native;
        public int StartCalls, StatusCalls;
        public string? StartedPath, Folder;
        public CaptureEngine.ReplayPosition? StartedEpoch;
        public bool Cleared, StopWritesFile = true;
        public readonly ManualResetEventSlim StopEntered = new(), ReleaseStop = new();
        public bool HoldStop, ThrowOnStart, ThrowOnStop, ThrowOnStatus;
        public readonly ManualResetEventSlim StartEntered = new(), ReleaseStart = new();
        public bool HoldStart;
        public CaptureEngine.FullRecordingNativeStatus? StopStatus;

        public CaptureEngine.ReplayPosition? CurrentEpoch() => Epoch;

        public string? Start(string finalPath, CaptureEngine.ReplayPosition epoch, long queueLimitBytes, string title, out long id)
        {
            id = 7;
            StartCalls++;
            StartEntered.Set();
            if (HoldStart) ReleaseStart.Wait(TimeSpan.FromSeconds(10));
            if (ThrowOnStart) throw new EntryPointNotFoundException("qc_recording_start_v1");
            if (Refuse != null) return Refuse;
            StartedPath = finalPath;
            StartedEpoch = epoch;
            Native = new() { Id = 7, Phase = 1, Session = epoch.Session, Source = epoch.Source, QueueLimitBytes = queueLimitBytes };
            return null;
        }

        public CaptureEngine.FullRecordingNativeStatus? Status()
        {
            StatusCalls++;
            if (ThrowOnStatus) throw new DllNotFoundException("MuninnCapture.dll");
            return Native;
        }

        public (CaptureEngine.FullRecordingNativeStatus? Status, string? Error) Stop()
        {
            StopEntered.Set();
            if (HoldStop) ReleaseStop.Wait(TimeSpan.FromSeconds(5));
            if (ThrowOnStop) throw new DllNotFoundException("MuninnCapture.dll");
            if (StopWritesFile) WriteFinal();
            if (StopStatus is { } fixedStatus) return (fixedStatus, null);
            Native = Native!.Value with { Phase = 4, Reason = 1 };
            return (Native, null);
        }

        public void Clear() => Cleared = true;

        // Matroska files start with the EBML magic; a crash leaves that header and clusters but no trailer.
        public void WritePart(int bytes = 2048)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StartedPath!)!);
            var data = new byte[bytes];
            if (bytes >= 4) { data[0] = 0x1A; data[1] = 0x45; data[2] = 0xDF; data[3] = 0xA3; }
            File.WriteAllBytes(StartedPath + ".part", data);
        }

        public void WriteFinal(int bytes = 4096)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StartedPath!)!);
            File.WriteAllBytes(StartedPath!, new byte[bytes]);
            if (File.Exists(StartedPath + ".part")) File.Delete(StartedPath + ".part");
        }

        public string StartedPathOf(FullRecordingService service)
        {
            service.Start();
            var path = StartedPath!;
            File.WriteAllBytes(path + ".part", [1]);
            return path;
        }
    }
}
