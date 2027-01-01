using Muninn.Media;

namespace Muninn.Tests;

[Collection("media")]
public sealed class MediaJobsTests(MediaFixture media)
{
    [Fact]
    public async Task A_failed_dismissal_keeps_the_row_until_the_receipt_can_be_updated()
    {
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        var source = MediaSource.Capture(media.TwoTracks);
        int attempts = 0;
        try
        {
            var job = jobs.Submit(new MediaJobRequest("Remux", false, [source], media.Out("dismissal.mp4"),
                (_, _) => throw new ExportException("Fixture failed"))
            {
                DismissFailure = item =>
                {
                    Assert.Equal(source, item);
                    if (++attempts == 1) throw new IOException("Fixture unavailable");
                }
            });
            Assert.Equal(MediaJobState.Failed, (await job.Completion).State);
            await Assert.ThrowsAsync<IOException>(() => jobs.DismissTerminalAsync(job.Id));
            Assert.Equal(job.Id, Assert.Single(jobs.Snapshot()).Id);
            Assert.True(await jobs.DismissTerminalAsync(job.Id));
            Assert.False(await jobs.DismissTerminalAsync(job.Id));
            Assert.Empty(jobs.Snapshot());
            Assert.Equal(2, attempts);
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Replay_union_job_does_not_reveal_a_replaced_commit_output()
    {
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        string path = media.Out("published-union.mp4");
        string moved = media.Out("moved-union.mp4");
        var job = jobs.SubmitReplayUnion("2 verified replay clips", (_, _) =>
        {
            File.Copy(media.TwoTracks, path);
            var committed = MediaSource.Capture(path);
            File.Move(path, moved);
            File.Copy(media.TwoTracks, path);
            return Task.FromResult(committed);
        });
        var done = await job.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(done.Message);
        Assert.Null(done.Output);
        Assert.False(done.CanReveal || done.CanRetry);
        Assert.False(jobs.TryRevealOutput(done.Id, _ => Assert.Fail("A foreign path occupant was revealed.")));
        Assert.Equal(0, jobs.ClearCompleted());
        Assert.True(jobs.DismissTerminal(done.Id));
        Assert.True(File.Exists(path) && File.Exists(moved));
    }

    [Fact]
    public async Task Batch_output_handoff_requires_every_verified_completed_file()
    {
        var jobs=new MediaJobs(new MediaOwnership(),()=>1);
        try
        {
            var source=MediaSource.Capture(media.TwoTracks);
            var paths=new[]{media.Out("batch-one.mp4"),media.Out("batch-two.mp4")};
            var submitted=paths.Select(path=>jobs.Submit(new MediaJobRequest("Batch",false,[source],path,(_,_)=>{
                File.Copy(source.Path,path);return Task.FromResult(path);
            }))).ToArray();
            var completed=await Task.WhenAll(submitted.Select(j=>j.Completion)).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.All(completed,j=>Assert.True(j.CanReveal));
            var ids=submitted.Select(j=>j.Id).ToArray();
            int calls=0;
            Assert.True(jobs.TryRevealOutputs(ids,actual=>{calls++;Assert.Equal(paths,actual);}));
            Assert.Equal(1,calls);
            File.Move(paths[1],media.Out("batch-two-moved.mp4"));File.Copy(source.Path,paths[1]);
            Assert.False(jobs.TryRevealOutputs(ids,_=>Assert.Fail("Unverified batch was handed off.")));
            Assert.False(jobs.TryRevealOutputs([ids[0],ids[0]],_=>Assert.Fail("Duplicate batch was handed off.")));
        }
        finally{await jobs.StopAsync();}
    }

    [Fact]
    public async Task Two_live_encodes_share_a_source_and_cancel_independently()
    {
        var owner = new MediaOwnership();
        var jobs = new MediaJobs(owner, () => 2);
        var source = MediaSource.Capture(media.TwoTracks);
        var info = await MediaInfo.ProbeAsync(source.Path);
        var ready = Enumerable.Range(0, 3).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        // Real FFmpeg progress establishes that both jobs entered the encoder.
        // Keep their staging callbacks active until the cancellation assertion;
        // a fast runner may otherwise finish encoding before the snapshot.
        var allowValidation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var signals = Enumerable.Range(0, 3).Select(i => jobs.Submit(Request(i))).ToArray();
        try
        {
            await Task.WhenAll(ready[0].Task, ready[1].Task).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(2, jobs.Snapshot().Count(job => job.State == MediaJobState.Running));
            Assert.Equal(MediaJobState.Queued, jobs.Snapshot().Single(job => job.Id == signals[2].Id).State);
            Assert.Null(owner.TryMutate(source.Path));
            foreach (var signal in signals) Assert.False(jobs.DismissTerminal(signal.Id));
            Assert.Equal(0, jobs.ClearCompleted());
            Assert.False(jobs.TryRevealOutput(signals[0].Id, _ => Assert.Fail("Active output revealed")));
            Assert.Throws<ExportException>(() => jobs.Submit(Request(2)));

            jobs.Cancel(signals[0].Id);
            var first = await signals[0].Completion.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(MediaJobState.Cancelled, first.State);
            Assert.Null(first.Progress);
            Assert.Null(first.Output);
            Assert.False(first.CanReveal);
            Assert.False(File.Exists(Request(0).Destination));
            allowValidation.TrySetResult();
            await ready[2].Task.WaitAsync(TimeSpan.FromSeconds(30));
            foreach (var signal in signals.Skip(1))
            {
                var result = await signal.Completion.WaitAsync(TimeSpan.FromSeconds(30));
                Assert.Equal(MediaJobState.Completed, result.State);
                Assert.True(File.Exists(result.Output));
                Assert.Equal(1d, result.Progress);
                Assert.True(result.CanReveal);
                Assert.True(jobs.TryRevealOutput(result.Id, path => Assert.Equal(result.Output, path)));
            }
            Assert.Equal(2, jobs.ClearCompleted());
            Assert.Equal(0, jobs.ClearCompleted());
            Assert.Equal(first.Id, Assert.Single(jobs.Snapshot()).Id);
            foreach (var signal in signals.Skip(1)) Assert.True(File.Exists((await jobs.CompletionFor(signal.Id)!).Output));
            Assert.True(jobs.DismissTerminal(first.Id));
            Assert.False(jobs.DismissTerminal(first.Id));
            Assert.Same(signals[0].Completion, jobs.CompletionFor(first.Id));
            Assert.Null(jobs.Retry(first.Id));
            Assert.Empty(jobs.Snapshot());
            using var mutation = owner.TryMutate(source.Path);
            Assert.NotNull(mutation);
            source.Verify();
        }
        finally { await jobs.StopAsync(); }

        MediaJobRequest Request(int i)
        {
            string destination = media.Out($"parallel-{i}.mp4");
            return new($"Encode {i}", false, [source], destination, (job, ct) =>
                MediaProcessing.PublishAsync(destination, ".mp4", null, async staging =>
                {
                    var plan = new ExportRequest
                    {
                        Media = info, Tracks = [], OutputPath = staging, Container = Containers.Mp4,
                        End = 4, VideoMode = VideoMode.Encode,
                    };
                    var args = ExportBuilder.BuildArgs(plan);
                    args.Insert(args.IndexOf("-i"), "-re");
                    await ExportRunner.RunAsync(args, staging, plan.Duration, new ProgressCallback<double>(progress =>
                    {
                        job.Progress(1, progress);
                        if (progress is > 0 and < 1 && jobs.Snapshot().Single(view => view.Name == $"Encode {i}").Progress is > 0 and < 1) ready[i].TrySetResult();
                    }), ct);
                    if (i < 2) await allowValidation.Task.WaitAsync(ct);
                    job.Validating();
                    await TargetSizeExport.ValidateAsync(plan, ct);
                }, ct));
        }
    }

    [Fact]
    public async Task Unknown_progress_validation_and_late_reports_are_truthful()
    {
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var validate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var validating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var publish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = MediaSource.Capture(media.TwoTracks);
        var destination = media.Out("progress-contract.mp4");
        MediaJobContext? saved = null;
        var submission = jobs.Submit(new("Progress contract", false, [source], destination, async (job, ct) =>
        {
            saved = job;
            job.Progress(1, double.NaN);
            entered.TrySetResult();
            await validate.Task.WaitAsync(ct);
            job.Validating();
            validating.TrySetResult();
            await publish.Task.WaitAsync(ct);
            File.Copy(source.Path, destination);
            return destination;
        }));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var running = Assert.Single(jobs.Snapshot());
            Assert.Equal(MediaJobState.Running, running.State);
            Assert.Null(running.Progress);
            Assert.Null(running.Output);
            Assert.False(jobs.DismissTerminal(submission.Id));
            validate.TrySetResult();
            await validating.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var phase = Assert.Single(jobs.Snapshot());
            Assert.Equal(MediaJobState.Validating, phase.State);
            Assert.Null(phase.Progress);
            Assert.Null(phase.Output);
            Assert.Equal(0,jobs.ClearCompleted());
            publish.TrySetResult();
            var done = await submission.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(MediaJobState.Completed,done.State);
            Assert.Equal(1d,done.Progress);
            Assert.Equal(destination,done.Output);
            Assert.True(done.CanReveal);
            saved!.Progress(1,.25);
            saved.Validating();
            Assert.Equal(done,Assert.Single(jobs.Snapshot()));
            Assert.True(jobs.DismissTerminal(done.Id));
            Assert.Empty(jobs.Snapshot());
            Assert.True(File.Exists(destination));
        }
        finally { await jobs.StopAsync(); }
    }

    [Fact]
    public async Task Shutdown_cancels_queue_and_releases_reservations()
    {
        var owner = new MediaOwnership();
        var jobs = new MediaJobs(owner, () => 1);
        var source = MediaSource.Capture(media.TwoTracks);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = jobs.Submit(new("First", false, [source], media.Out("stop-one.mp4"), async (_, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return "unreachable";
        }));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = jobs.Submit(new("Second", false, [source], media.Out("stop-two.mp4"),
            (_, _) => throw new InvalidOperationException("A queued job must not start during shutdown.")));
        await jobs.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(MediaJobState.Cancelled, (await first.Completion).State);
        Assert.Equal(MediaJobState.Cancelled, (await second.Completion).State);
        using var mutation = owner.TryMutate(source.Path);
        Assert.NotNull(mutation);
    }

    [Fact]
    public async Task Queued_source_replacement_is_rejected_before_work()
    {
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        string path = media.Out("queued-source.mp4");
        File.Copy(media.TwoTracks, path);
        var permit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = jobs.Submit(new("First", false, [], media.Out("hold-slot.mp4"), async (_, ct) =>
        {
            await permit.Task.WaitAsync(ct);
            return "done";
        }) { PublishesOutput = false });
        var second = jobs.Submit(new("Replaced", false, [MediaSource.Capture(path)], media.Out("no-output.mp4"),
            (_, _) => throw new InvalidOperationException("A changed source must never reach the encoder.")));
        try
        {
            File.Copy(media.ThreeTracks, path, overwrite: true);
            permit.SetResult();
            Assert.Null((await first.Completion.WaitAsync(TimeSpan.FromSeconds(10))).Message);
            var rejected = await second.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(MediaJobState.Failed, rejected.State);
            Assert.Contains("changed", rejected.Message);
            Assert.Null(rejected.Progress);
            Assert.Null(rejected.Output);
            Assert.False(rejected.CanReveal);
            Assert.Equal(1, jobs.ClearCompleted());
            Assert.Equal(rejected.Id, Assert.Single(jobs.Snapshot()).Id);
            Assert.True(jobs.DismissTerminal(rejected.Id));
            Assert.Equal(rejected.Message, (await jobs.CompletionFor(rejected.Id)!).Message);
            Assert.Null(jobs.Retry(rejected.Id));
        }
        finally { await jobs.StopAsync(); }
    }
}
