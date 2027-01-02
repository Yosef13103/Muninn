using Muninn.Library;
using Muninn.Media;
using Muninn.Recording;

namespace Muninn.Tests;

public sealed class AutomaticRemuxAdmissionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Both_save_entry_points_hold_admission_until_the_worker_finishes(bool retained)
    {
        var gate = new ReplaySaveGate();
        long before = -1;
        Assert.True(gate.TryWithRemuxIdleVersion(version =>
        {
            before = version;
            return true;
        }));

        var release = new TaskCompletionSource<int?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var save = retained
            ? gate.RunRetainedAsync<int>(() => release.Task, default, () => { }, _ => { })
            : gate.RunAsync<int>(() => release.Task, default);

        try
        {
            Assert.False(gate.TryWithRemuxIdleVersion(_ =>
                throw new InvalidOperationException("Admission ran during a save.")));
        }
        finally
        {
            release.TrySetResult(42);
        }

        Assert.Equal((int?)42, await save.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(gate.TryWithRemuxIdleVersion(version => version != before));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interruption_and_the_commit_claim_are_mutually_exclusive(bool commitFirst)
    {
        await using var attempt = new AutomaticRemuxAttempt((1, 2));
        var token = attempt.Token;

        if (commitFirst)
        {
            Assert.True(attempt.TryBeginCommit());
            attempt.Interrupt();
            Assert.False(token.IsCancellationRequested);
            Assert.False(attempt.WasInterrupted);
        }
        else
        {
            attempt.Interrupt();
            Assert.True(token.IsCancellationRequested);
            Assert.True(attempt.WasInterrupted);
        }

        Assert.False(attempt.TryBeginCommit());
    }

    [Fact]
    public void Queue_is_bounded_and_requires_two_matching_idle_observations()
    {
        var queue = new AutomaticRemuxQueue<int>();
        Assert.True(queue.TryEnqueue(1,false));
        Assert.True(queue.TryEnqueue(2,false));
        Assert.True(queue.TryEnqueue(3,false));
        Assert.True(queue.TryEnqueue(4,false));
        Assert.True(queue.TryEnqueue(5,false));
        Assert.False(queue.TryTake(null,out _));
        Assert.False(queue.TryTake((1,1),out _));
        Assert.False(queue.TryTake((2,1),out _));
        Assert.False(queue.TryTake(null,out _));
        Assert.False(queue.TryTake((2,1),out _));
        Assert.True(queue.TryTake((2,1),out int first));
        Assert.Equal(1,first);
        for (int i = 6; i <= AutomaticRemuxQueue<int>.Capacity; i++)
            Assert.True(queue.TryEnqueue(i, active: true));
        Assert.False(queue.TryEnqueue(0, active: true));
        Assert.True(queue.TryEnqueue(first, active: false));
        Assert.False(queue.TryEnqueue(0, active: false));
        queue.Clear();
        Assert.Equal(0,queue.Count);
        Assert.False(queue.TryTake((2,1),out _));
    }

    [Fact]
    public void Ten_saved_mkvs_remain_admitted_while_the_automatic_worker_is_paused()
    {
        var queue = new AutomaticRemuxQueue<(ReplaySaveReceipt Receipt, long Queued)>();
        var session = Guid.Parse("cfb57822-917f-43de-99ea-0e07e7304760");
        var start = new DateTimeOffset(2026, 12, 12, 0, 0, 0, TimeSpan.Zero);
        var duration = TimeSpan.FromSeconds(15);
        var saved = Enumerable.Range(1, 10).Select(clip =>
        {
            var end = TimeSpan.FromSeconds(clip * 20);
            var captured = start + end;
            string path = $"OwnedFixture/Replay-{clip:D2}.mkv";
            return new ReplaySaveReceipt(path, "OwnedFixture", session, 15, duration, end,
                end - duration, end, 1, 1, captured, [])
            {
                VideoOutput = new(1280, 720, 60),
                PublishedMedia = new(path, new(captured.Ticks, captured.Ticks, 4_000_000, $"fixture-{clip:D2}")),
                PublishedDetails = new(captured, "OwnedFixture") { RecordingSessionId = session }
            };
        }).ToArray();

        // A null idle observation keeps the worker paused for the entire burst.
        for (int i = 0; i < saved.Length; i++)
        {
            queue.TryEnqueue((saved[i], i + 1), active: false);
            Assert.False(queue.TryTake(null, out _));
        }

        var processed = new List<ReplaySaveReceipt>();
        for (int i = 0; i < saved.Length; i++)
        {
            Assert.False(queue.TryTake((1, 1), out _));
            if (!queue.TryTake((1, 1), out var next))
                break;
            processed.Add(next.Receipt);
        }

        Assert.Equal<ReplaySaveReceipt>(saved, processed.OrderBy(clip => clip.Path, StringComparer.Ordinal));
        Assert.Equal(0, queue.Count);
    }

    private static ReplaySaveReceipt Saved(int number)
    {
        var session = Guid.Parse("402af2df-cf5a-4427-a4d2-edae15d47ea9");
        var path = $"Fixture/{number}.mkv";
        var end = TimeSpan.FromSeconds(15);
        return new(path, "Fixture", session, 15, end, end, TimeSpan.Zero, end, 1, 1, DateTimeOffset.UnixEpoch, [])
        {
            PublishedMedia = new(path, new(1, 2, 3, $"identity-{number}")),
            PublishedDetails = new(DateTimeOffset.UnixEpoch, "Fixture") { RecordingSessionId = session }
        };
    }

    [Fact]
    public async Task A_conversion_claims_its_file_only_after_viewers_let_go_of_it()
    {
        var path = $"Fixture/{Guid.NewGuid():N}.mkv";
        var closed = new TaskCompletionSource();
        bool claimedWhileReleasing = false;
        Task Release(string file, CancellationToken token)
        {
            if (file != path) return Task.CompletedTask;
            claimedWhileReleasing = ClipProcessing.IsClaimed(file);
            return closed.Task;
        }
        ClipProcessing.Releasing += Release;
        try
        {
            var claiming = ClipProcessing.ClaimAsync(path, CancellationToken.None);
            Assert.False(claiming.IsCompleted);
            closed.SetResult();
            using (await claiming)
                Assert.True(claimedWhileReleasing && ClipProcessing.IsClaimed(path.ToUpperInvariant()));
            Assert.False(ClipProcessing.IsClaimed(path));
        }
        finally { ClipProcessing.Releasing -= Release; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_queued_conversion_claims_only_when_it_runs_and_gives_up_on_a_clip_that_stays_open(bool automatic)
    {
        var folder = Directory.CreateTempSubdirectory("muninn-claim-");
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string source = Path.Combine(folder.FullName, "clip.mkv");
        int asked = 0;
        Task Release(string file, CancellationToken token)
        {
            if (file != source) return Task.CompletedTask;
            asked++;
            throw new ClipProcessing.StillOpenException();
        }
        ClipProcessing.Releasing += Release;
        try
        {
            File.WriteAllBytes(source, [1, 2, 3, 4]);
            jobs.Submit(new("Blocker", false, [], Path.Combine(folder.FullName, "other.mp4"),
                async (_, _) => { await release.Task; return ""; }) { PublishesOutput = false });
            bool postponed = false;
            var conversion = MediaRemux.ReplaceOneAsync(
                new(MediaSource.Capture(source), Path.ChangeExtension(source, ".mp4"), null!), "", jobs,
                (_, _, _) => throw new InvalidOperationException("Nothing may be committed."), default,
                automatic: automatic, clipStillOpen: () => postponed = true);
            await Task.Delay(100);
            Assert.False(ClipProcessing.IsClaimed(source));
            Assert.Equal(0, asked);
            release.SetResult();
            var done = await conversion.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(1, asked);
            Assert.False(ClipProcessing.IsClaimed(source));
            Assert.Equal(automatic, postponed);
            Assert.Equal(automatic, done.Deferred);
            Assert.Equal(automatic ? MediaJobState.Cancelled : MediaJobState.Failed, done.State);
            if (!automatic) Assert.Contains("still open", done.Message);
            Assert.Equal(automatic ? 1 : 2, jobs.Snapshot().Length);
        }
        finally
        {
            ClipProcessing.Releasing -= Release;
            release.TrySetResult();
            await jobs.StopAsync();
            folder.Delete(true);
        }
    }

    [Fact]
    public async Task A_clip_that_would_not_close_stays_queued_and_is_left_alone_for_a_while()
    {
        long now = 0;
        var scheduler = new AutomaticRemuxScheduler { Clock = () => now };
        Assert.True(scheduler.TryEnqueue(Saved(1), 1));
        Assert.Null(scheduler.TryStart((1, 1), out _));
        var attempt = Assert.IsType<AutomaticRemuxAttempt>(scheduler.TryStart((1, 1), out _));
        attempt.WaitForViewer();
        Assert.True(attempt.ShouldRetry(new(Guid.Empty, "clip.mkv", null, "Conversion cancelled.")
            { Status = LibraryIndex.RemuxStatus.Cancelled, Deferred = true }));
        await attempt.DisposeAsync();
        scheduler.Finish(true);
        Assert.Equal(1, scheduler.Count);
        Assert.Null(scheduler.TryStart((1, 1), out _));
        Assert.Null(scheduler.TryStart((1, 1), out _));
        now = (long)AutomaticRemuxScheduler.ViewerRetry.TotalMilliseconds;
        Assert.Null(scheduler.TryStart((1, 1), out _));
        await using var again = Assert.IsType<AutomaticRemuxAttempt>(scheduler.TryStart((1, 1), out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Busy_retry_keeps_exact_receipt_and_requires_fresh_idle_even_at_capacity(bool polled)
    {
        var scheduler = new AutomaticRemuxScheduler();
        var saved = Saved(1);
        Assert.False(scheduler.TryEnqueue(saved with { PublishedMedia = null }, 0));
        Assert.False(scheduler.TryEnqueue(saved with { SessionId = Guid.Empty }, 0));
        Assert.False(scheduler.TryEnqueue(saved with { Path = "other.mkv" }, 0));
        Assert.True(scheduler.TryEnqueue(saved, 1));
        Assert.Null(scheduler.TryStart((1, 1), out _));
        var first = Assert.IsType<AutomaticRemuxAttempt>(scheduler.TryStart((1, 1), out _));
        Assert.True(scheduler.TryEnqueue(Saved(1), 2));
        Assert.Equal(1, scheduler.Count);
        const int capacity = AutomaticRemuxQueue<(ReplaySaveReceipt, long)>.Capacity;
        for (int i = 2; i <= capacity; i++)
            Assert.True(scheduler.TryEnqueue(Saved(i), i));
        Assert.False(scheduler.TryEnqueue(Saved(capacity + 1), capacity + 1));
        if (polled) first.Interrupt(recorderBusy: true);
        else Assert.Throws<AutomaticRemuxDeferredException>(() => first.RequireAdmission(false));
        Assert.False(first.TryBeginCommit());
        Assert.Null(scheduler.TryStart((2, 2), out _));
        Assert.Null(scheduler.TryStart((2, 2), out _));
        await first.DisposeAsync();
        scheduler.Finish(first.RecorderBusy);
        Assert.Equal(capacity, scheduler.Count);
        Assert.Null(scheduler.TryStart(null, out _));
        for (int i = 2; i <= capacity + 1; i++)
        {
            Assert.Null(scheduler.TryStart((2, 2), out _));
            var next = Assert.IsType<AutomaticRemuxAttempt>(scheduler.TryStart((2, 2), out var work));
            if (i <= capacity) Assert.Equal((long)i, work.Queued);
            else
            {
                Assert.Same(saved, work.Receipt);
                Assert.Equal(1L, work.Queued);
            }
            Assert.True(next.TryBeginCommit());
            await next.DisposeAsync();
            scheduler.Finish(false);
        }
        Assert.Equal(0, scheduler.Count);
    }

    [Fact]
    public async Task Ended_game_remux_skips_an_active_background_session_without_losing_its_receipt()
    {
        var scheduler = new AutomaticRemuxScheduler();
        var active = Saved(1);
        var game = Saved(2);
        var ended = Guid.NewGuid();
        game = game with { SessionId = ended, PublishedDetails = game.PublishedDetails! with { RecordingSessionId = ended } };
        Assert.True(scheduler.TryEnqueue(active, 1));
        Assert.True(scheduler.TryEnqueue(game, 2));
        Assert.Null(scheduler.TryStart((2, 3), out _, receipt => receipt.SessionId == ended));
        var attempt = Assert.IsType<AutomaticRemuxAttempt>(scheduler.TryStart((2, 3), out var first, receipt => receipt.SessionId == ended));
        Assert.Same(game, first.Receipt);
        await attempt.DisposeAsync();
        scheduler.Finish(false);
        for (int i = 0; i < 6; i++)
            Assert.Null(scheduler.TryStart((2, 3), out _, receipt => receipt.SessionId == ended));
        Assert.Equal(1, scheduler.Count);
        Assert.Null(scheduler.TryStart((3, 3), out _));
        var next = Assert.IsType<AutomaticRemuxAttempt>(scheduler.TryStart((3, 3), out var second));
        Assert.Same(active, second.Receipt);
        await next.DisposeAsync();
        scheduler.Finish(false);
        Assert.Equal(0, scheduler.Count);
    }

    [Fact]
    public async Task Shutdown_recovery_and_terminal_results_never_requeue()
    {
        var scheduler = new AutomaticRemuxScheduler();
        Assert.True(scheduler.TryEnqueue(Saved(1), 1));
        Assert.Null(scheduler.TryStart((1, 1), out _));
        var attempt = Assert.IsType<AutomaticRemuxAttempt>(scheduler.TryStart((1, 1), out _));
        var deferred = new LibraryIndex.RemuxResult(Guid.Empty, "fixture.mkv", null, null)
            { Status = LibraryIndex.RemuxStatus.Cancelled, Deferred = true };
        attempt.Interrupt(recorderBusy: true);
        Assert.True(attempt.ShouldRetry(deferred));
        Assert.False(attempt.ShouldRetry(deferred with { RecoveryPending = true }));
        Assert.False(attempt.ShouldRetry(deferred with { Deferred = false }));
        Assert.False(attempt.ShouldRetry(null));
        foreach (var status in Enum.GetValues<LibraryIndex.RemuxStatus>())
            Assert.Equal(status is LibraryIndex.RemuxStatus.Cancelled or LibraryIndex.RemuxStatus.NotStarted,
                attempt.ShouldRetry(deferred with { Status = status }));
        scheduler.Stop();
        await attempt.DisposeAsync();
        scheduler.Finish(true);
        Assert.Equal(0, scheduler.Count);
        Assert.False(scheduler.TryEnqueue(Saved(2), 2));
        await using var claimed = new AutomaticRemuxAttempt((1, 1));
        Assert.True(claimed.TryBeginCommit());
        claimed.Interrupt(recorderBusy: true);
        Assert.False(claimed.ShouldRetry(deferred));
        await using var closing = new AutomaticRemuxAttempt((1, 1));
        closing.Interrupt();
        Assert.False(closing.ShouldRetry(deferred));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task First_cancellation_distinguishes_recorder_deferral_from_explicit_cancel(bool recorderFirst)
    {
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        int notices = 0;
        jobs.Terminal += _ => notices++;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = jobs.Submit(new("Remux", false, [], Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.mp4"),
            async (_, token) =>
            {
                entered.SetResult();
                await release.Task;
                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException("Expected cancellation.");
            }));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            jobs.Cancel(job.Id, defer: recorderFirst);
            jobs.Cancel(job.Id, defer: !recorderFirst);
        }
        finally { release.TrySetResult(); }
        var done = await job.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(MediaJobState.Cancelled, done.State);
        Assert.Equal(recorderFirst, done.Deferred);
        Assert.Equal(recorderFirst ? 0 : 1, notices);
        Assert.Equal(notices, jobs.Snapshot().Length);
    }

    [Fact]
    public async Task Interrupt_does_not_wait_for_callbacks_and_disposal_does()
    {
        var attempt = new AutomaticRemuxAttempt((1,1));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = attempt.Token.Register(() =>
        {
            entered.TrySetResult();
            release.Task.GetAwaiter().GetResult();
        });
        attempt.Interrupt();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var disposal = attempt.DisposeAsync().AsTask();
            Assert.False(disposal.IsCompleted);
            Assert.False(attempt.TryBeginCommit());
            release.TrySetResult();
            await disposal.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { release.TrySetResult(); }
    }
}
