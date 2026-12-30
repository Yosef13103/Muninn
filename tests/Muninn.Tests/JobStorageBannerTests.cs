using Muninn.Library;
using Muninn.Media;
using Muninn.NativeUi;
using Muninn.Shell;
using System.IO;
using System.Text.Json;

namespace Muninn.Tests;

[Collection("media")]
public sealed class JobStorageBannerTests(MediaFixture media)
{
    [Fact]
    public async Task Actual_encode_failure_retry_cancel_and_identity_checked_reveal_drive_banners()
    {
        var queue=new MediaJobs(new MediaOwnership(),()=>1);
        var history=new ShellActivityHistory();
        queue.Terminal+=history.RecordJob;
        var delivery=history.Delivery;
        var source=MediaSource.Capture(media.TwoTracks);
        var info=await MediaInfo.ProbeAsync(source.Path);
        string dest=media.Out("banner-retry.mp4");
        int attempts=0;
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedProgress=new TaskCompletionSource<JobStorageNotice>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        long now=0;
        JobStorageNotice? Read(bool visible=true)
        {
            var jobs=queue.Snapshot();
            history.ObserveJobs(jobs);
            return delivery.Update(jobs,history.Snapshot(),new(),true,visible,now);
        }
        try
        {
            var first=queue.Submit(new("Banner media",false,[source],dest,async (job,ct)=>
            {
                if(Interlocked.Increment(ref attempts)==1)
                    throw new ExportException("Destination drive has insufficient space for the staged export.");
                return await MediaProcessing.PublishAsync(dest,".mp4",null,async staging=>
                {
                    var plan=new ExportRequest{Media=info,Tracks=[],OutputPath=staging,Container=Containers.Mp4,
                        End=4,VideoMode=VideoMode.Encode};
                    var args=ExportBuilder.BuildArgs(plan);
                    args.Insert(args.IndexOf("-i"),"-re");
                    await ExportRunner.RunAsync(args,staging,plan.Duration,new ProgressCallback<double>(p=>
                    {
                        job.Progress(1,p);
                        var view=queue.Snapshot().FirstOrDefault(v=>v.Active&&v.Progress is >0 and <1);
                        if(view!=null)observedProgress.TrySetResult(JobStorageNotice.Active(view));
                    }),ct);
                    job.Validating();entered.TrySetResult();
                    await release.Task.WaitAsync(ct);
                    await TargetSizeExport.ValidateAsync(plan,ct);
                },ct);
            }));
            var fail=await first.Completion.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(MediaJobState.Failed,fail.State);
            Assert.Single(history.Snapshot()); // terminal event arrived without a UI poll
            var banner=Assert.IsType<JobStorageNotice>(Read());
            Assert.Equal(BannerKind.ProposedJobFailed,banner.Kind);
            Assert.Contains("insufficient space",banner.Detail);
            Assert.True(banner.Retry);Assert.False(banner.Reveal);
            Assert.False(File.Exists(dest));
            Assert.False(queue.TryRevealOutput(first.Id,_=>Assert.Fail("Failed output exposed")));
            var retry=queue.Retry(first.Id);
            Assert.NotNull(retry);
            delivery.Dismiss();
            var progress=await observedProgress.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(BannerKind.JobProgress,progress.Kind);Assert.InRange(progress.Fraction!.Value,0.00001,.99999);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            banner=Assert.IsType<JobStorageNotice>(Read());
            Assert.Equal(BannerKind.JobProgress,banner.Kind);
            Assert.Contains("validating",banner.Title);
            Assert.Null(banner.Fraction);
            release.TrySetResult();
            var done=await retry!.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(MediaJobState.Completed,done.State);
            Assert.True(File.Exists(dest));Assert.True((await MediaInfo.ProbeAsync(dest)).Duration>0);
            banner=Assert.IsType<JobStorageNotice>(Read());
            Assert.Equal(BannerKind.ProposedJobDone,banner.Kind);
            Assert.True(banner.Reveal);Assert.False(banner.Retry);
            Assert.True(queue.TryRevealOutput(done.Id,path=>Assert.Equal(dest,path)));
            Assert.Null(Read(false));now=60000;
            Assert.Equal(BannerKind.ProposedJobDone,Read()!.Kind);
            delivery.Dismiss();
            Assert.Null(Read());Assert.Equal(2,history.Snapshot().Length);
            var cancelled=queue.Submit(new("Cancel banner",true,[source],media.Out("banner-cancel.mp4"),async (job,ct)=>
            {job.Progress(1,.5);await Task.Delay(Timeout.Infinite,ct);return "";}));
            queue.Cancel(cancelled.Id);
            Assert.Equal(MediaJobState.Cancelled,(await cancelled.Completion.WaitAsync(TimeSpan.FromSeconds(10))).State);
            banner=Assert.IsType<JobStorageNotice>(Read());
            Assert.Equal(BannerKind.JobCancelled,banner.Kind);Assert.False(banner.Reveal);
            Assert.Null(banner.Fraction);
        }
        finally{release.TrySetResult();await queue.StopAsync();}
    }

    [Fact]
    public void Clip_limit_warns_once_without_hiding_disk_warnings_and_rearms_only_on_confirmed_recovery()
    {
        var settings = AppSettings.Parse(new AppSettings { ClipStorageLimitGB = 5 }.ToJson());
        Assert.Equal(5, settings.ClipStorageLimitGB);
        var history = new ShellActivityHistory();
        var volume = new ShellVolumeCapacity("fixture", "disk", 10_000_000_000, 20, 20);
        Assert.Equal(10, settings.ClipStorageWarningPercent);
        bool Poll(long bytes, bool partial = false) => history.ObserveClipLimit(
            new(volume, new(bytes, null, 1, partial), DateTimeOffset.UtcNow), settings.ClipStorageLimitGB, settings.ClipStorageWarningPercent);
        Assert.False(Poll(4_499_999_999));
        Assert.True(Poll(4_500_000_000));
        Assert.True(Poll(5_000_000_000));
        Assert.False(history.ObserveClipLimit(null, 5, 10));
        Assert.True(Poll(1, partial: true));
        Assert.True(Poll(5_000_000_001));
        Assert.Single(history.Snapshot());
        history.ObserveStorage(volume);
        Assert.Equal(BannerKind.CriticalSpace, history.ActiveStorage!.Kind);
        Assert.False(Poll(1));
        Assert.True(Poll(5_000_000_001, partial: true));
        Assert.Equal(3, history.Snapshot().Length);
        Assert.False(history.ObserveClipLimit(null, 0, 10));
    }

    [Fact]
    public void Staggered_placements_are_not_double_counted_on_rescan()
    {
        string root = Directory.CreateDirectory(media.Out("quota-staggered")).FullName;
        File.WriteAllBytes(Path.Combine(root, "first.mp4"), new byte[120]);
        int refreshes = 0;
        var limit = new ClipStorageLimit(1, 10);
        Assert.Equal(limit.Bytes, limit.CheckSave(root, [], limit.Bytes - 240, 240, default, () =>
        {
            if (++refreshes != 1) return 0;
            File.WriteAllBytes(Path.Combine(root, "second.mp4"), new byte[120]);
            return 120;
        }));
        Assert.Equal(2, refreshes);
    }

    [Fact]
    public void Storage_limit_counts_visible_media_and_pending_saves_but_never_the_temporary_output()
    {
        string root = Directory.CreateDirectory(media.Out("quota-root")).FullName;
        string game = Directory.CreateDirectory(Path.Combine(root, "Game")).FullName;
        string hidden = Directory.CreateDirectory(Path.Combine(root, "Excluded")).FullName;
        string original = Path.Combine(game, "first.mp4");
        File.WriteAllBytes(original, new byte[120]);
        File.WriteAllBytes(Path.Combine(hidden, "other.mkv"), new byte[90]);
        File.WriteAllBytes(Path.Combine(game, ".muninn-tmp-in-progress.mkv"), new byte[100]);
        File.WriteAllBytes(Path.Combine(game, "details.json"), new byte[100]);
        foreach (int threshold in new[] { 5, 10, 15, 20, 25 })
        {
            var policy = new ClipStorageLimit(1, threshold);
            Assert.Equal(1_000_000_000L, policy.Bytes);
            Assert.Equal((100 - threshold) * 10_000_000L, policy.WarnAt);
        }
        var limit = new ClipStorageLimit(1, 10);
        Assert.Equal(limit.Bytes, limit.CheckSave(root, ["Excluded"], limit.Bytes - 140, 20, default));
        Assert.Throws<IOException>(() => limit.CheckSave(root, ["Excluded"], limit.Bytes - 139, 20, default));
        Assert.Throws<IOException>(() => limit.CheckSave(root, [], limit.Bytes - 140, 20, default));
        int refreshes = 0;
        Assert.Equal(limit.Bytes, limit.CheckSave(root, ["Excluded"], limit.Bytes - 120, 120, default,
            () => { refreshes++; return 0; }));
        Assert.Equal(1, refreshes);
        Assert.Equal(500_000_000, limit.CheckSave(root, ["Excluded"], 500_000_000 - 120,
            450_000_000, default, () => 0));
        Assert.Throws<IOException>(() => limit.CheckSave(root, ["Excluded"], limit.Bytes - 120, 120, default, () => 120));
        Assert.Throws<IOException>(() => limit.CheckSave(root, ["Excluded"], limit.Bytes - 120, 120, default, () =>
        {
            File.WriteAllBytes(Path.Combine(game, "arrived.mkv"), new byte[120]);
            return 0;
        }));
        Assert.Equal(120, new FileInfo(original).Length);
    }

    [Fact]
    public void Storage_episodes_escalate_once_recover_and_respect_quota()
    {
        var h=new ShellActivityHistory();
        var d=h.Delivery;
        void Poll(long available,string id="fixture")=>h.ObserveStorage(new("Fixture",id,1000,900,available));
        JobStorageNotice? Read(long now)=>d.Update([],h.Snapshot(),new(),true,true,now,h.ActiveStorage);
        Poll(49);Assert.Equal(BannerKind.ProposedLowSpace,Read(0)!.Kind);
        d.Dismiss();Poll(40);Assert.Null(Read(1000));Assert.Single(h.Snapshot());
        h.ObserveStorage(null);Assert.Null(Read(2000));Poll(40);Assert.Null(Read(3000));
        Poll(9);Assert.Equal(BannerKind.CriticalSpace,Read(4000)!.Kind);
        d.Dismiss();Poll(0);Assert.Contains("No write space",Read(5000)!.Title);
        Poll(60);Assert.Null(Read(6000));Assert.Equal(3,h.Snapshot().Length);
        Poll(49);Assert.Equal(BannerKind.ProposedLowSpace,Read(7000)!.Kind);
        d.Dismiss();Poll(49,"other");Assert.NotNull(Read(8000));
    }

    [Fact]
    public void New_preferences_round_trip_and_suppression_does_not_replay_old_notices()
    {
        var opts=new ClipEventOptions{JobCompletion=false,JobProgress=false,JobFailure=false,StorageWarnings=false};
        Assert.Equal(opts,JsonSerializer.Deserialize<ClipEventOptions>(JsonSerializer.Serialize(opts)));
        Assert.True(JsonSerializer.Deserialize<ClipEventOptions>("{}")!.StorageWarnings);
        var h=new ShellActivityHistory();
        h.RecordJob(new(Guid.NewGuid(),"fixture",false,MediaJobState.Completed,1,TimeSpan.Zero,null,null,null,false));
        Assert.Null(h.Delivery.Update([],h.Snapshot(),opts,true,true,0));
        Assert.Null(h.Delivery.Update([],h.Snapshot(),new(),true,true,1000));
        Assert.Single(h.Snapshot());
    }
}
