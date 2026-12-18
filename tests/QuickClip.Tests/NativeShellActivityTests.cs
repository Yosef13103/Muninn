using QuickClip.Library;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Recording;
using QuickClip.Updates;

namespace QuickClip.Tests;

public sealed class NativeShellActivityTests
{
    private static ShellVolumeCapacity Disk(long free,string id="volume")=>new("fixture",id,1000,free,free);
    private static MediaJobView Job(MediaJobState state,double? progress=null,string? message=null,Guid? id=null)
        =>new(id??Guid.NewGuid(),"fixture",false,state,progress,TimeSpan.Zero,null,null,message,false);
    private static readonly ReleaseInfo Release=new(new(99,0,0,null),"v99","fixture","",null,null);
    private static readonly RecorderState Recording=new(true,null,"Game",[],[]){Mode=RecordingMode.GameTriggered};

    [Fact]
    public void Priority_preserves_independent_signals_and_progress_is_not_fabricated()
    {
        var service=new NativeShellActivity();
        var failed=Job(MediaJobState.Failed,message:"write failed");
        var active=Job(MediaJobState.Running,.42);
        var view=service.Update([failed,active],Recording,new(1,ReplaySaveStage.Saving,30,null),Disk(30),true,Release,null,true,10);
        Assert.Equal(ShellActivityKind.Failure,view.Primary);
        Assert.Equal(ShellActivityTarget.Jobs,view.Target);
        Assert.Equal(1,view.Active);Assert.Equal(1,view.Failed);Assert.Equal(.42,view.KnownProgress);
        Assert.True(view.Saving);Assert.True(view.LowSpace!.ShowAlert);Assert.Equal("99.0.0",view.UpdateVersion);
        Assert.Null(view.RecoveryNeedsAttention);
        var concurrent=service.Update([active,Job(MediaJobState.Validating)],Recording,null,Disk(30),true,Release,null,true,20);
        Assert.Equal(ShellActivityKind.Running,concurrent.Primary);Assert.Equal(2,concurrent.Active);
        Assert.Equal(1,concurrent.Validating);Assert.Null(concurrent.KnownProgress);
        foreach(var job in new[]{Job(MediaJobState.Queued,.5),Job(MediaJobState.Validating,.5),Job(MediaJobState.Retrying,double.NaN),Job(MediaJobState.Running,1.2)})
            Assert.Null(service.Update([job],null,null,null,false,null,null,true,30).KnownProgress);
        Assert.Equal(ShellActivityKind.LowSpace,service.Update([],null,null,Disk(49),true,Release,null,true,40).Primary);
        Assert.Equal(ShellActivityKind.Update,service.Update([],null,null,Disk(50),true,Release,null,true,50).Primary);
        Assert.Equal(ShellActivityKind.None,service.Update([],null,null,null,false,Release,null,true,60).Primary);
        Assert.Null(service.Read(false,false,null).UpdateVersion);
    }

    [Fact]
    public void Dismissal_rearms_on_worse_bucket_recovery_or_volume_change_unknown_is_neutral()
    {
        var service=new NativeShellActivity();
        ShellActivitySummary At(long? free,string id="volume")=>service.Update([],null,null,free is long n?Disk(n,id):null,false,null,null,true,10);
        Assert.True(At(49).LowSpace!.ShowAlert);
        service.DismissLowSpace();
        Assert.False(At(41).LowSpace!.ShowAlert);
        Assert.Null(At(null).LowSpace);
        Assert.False(At(40).LowSpace!.ShowAlert);
        Assert.True(At(39).LowSpace!.ShowAlert);
        service.DismissLowSpace();
        Assert.False(At(35).LowSpace!.ShowAlert);
        Assert.Null(At(50).LowSpace);
        Assert.True(At(39).LowSpace!.ShowAlert);
        service.DismissLowSpace();
        Assert.True(At(39,"other").LowSpace!.ShowAlert);
    }

    [Fact]
    public void Completion_is_transient_and_recovery_attention_distinct_from_success_and_failed_save()
    {
        var service=new NativeShellActivity();
        var id=Guid.NewGuid();
        ShellActivitySummary At(MediaJobView[] jobs,long now,ReplaySaveActivity? save=null,EditorReplacement.Retained[]? retained=null)
            =>service.Update(jobs,Recording,save,null,false,null,retained,false,now);
        Assert.False(At([Job(MediaJobState.Completed)],1).JustCompleted);
        Assert.False(At([Job(MediaJobState.Running,.5,id:id)],10,new(1,ReplaySaveStage.Saving,30,null)).JustCompleted);
        var done=Job(MediaJobState.Completed,1,id:id);
        var failedSave=At([done],20,new(1,ReplaySaveStage.Failed,30,null));
        Assert.True(failedSave.JustCompleted);Assert.Equal("Saving clip failed",failedSave.RecorderWarning);
        Assert.Equal(ShellActivityTarget.Recording,failedSave.Target);
        Assert.True(At([done],2519,new(1,ReplaySaveStage.Failed,30,null)).JustCompleted);
        Assert.False(At([done],2520,new(1,ReplaySaveStage.Failed,30,null)).JustCompleted);
        Assert.Null(At([done],3020,new(1,ReplaySaveStage.Failed,30,null)).RecorderWarning);
        var attention=At([Job(MediaJobState.Completed,1,"output unavailable")],4000,null,
            [new("a","a","needsAttention",10,false),new("b","b","indexPending",20,false),new("c","c","undoAvailable",30,true)]);
        Assert.False(attention.JustCompleted);
        Assert.Equal(1,attention.JobNeedsAttention);Assert.Equal(2,attention.RecoveryNeedsAttention);
        Assert.False(attention.RecoveryNeedsAttentionPartial);Assert.Equal(0,attention.Failed);
        Assert.Equal(ShellActivityTarget.Jobs,attention.Target);
        var recorderError=service.Update([],Recording with{Error="source lost"},null,null,false,null,null,true,5000);
        Assert.Equal("source lost",recorderError.RecorderWarning);Assert.Equal(ShellActivityTarget.Recording,recorderError.Target);
        Assert.Null(service.Update([],null,null,null,false,null,null,true,5001).RecorderWarning);
    }

    [Fact]
    public async Task Actual_queue_snapshot_drives_concurrent_validation_failure_and_dismissal()
    {
        string root=Directory.CreateTempSubdirectory("v22j-").FullName;
        var queue=new MediaJobs(new MediaOwnership(),()=>2);
        var service=new NativeShellActivity();
        var running=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var validating=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fail=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first=queue.Submit(new("Export",false,[],Path.Combine(root,"out.mp4"),async (context,ct)=>
        {
            context.Progress(1,.5);running.TrySetResult();
            await finish.Task.WaitAsync(ct);
            return "no output";
        }){PublishesOutput=false});
        var second=queue.Submit(new("Share",true,[],Path.Combine(root,"share.mp4"),async (context,ct)=>
        {
            context.Validating();validating.TrySetResult();
            await fail.Task.WaitAsync(ct);
            throw new ExportException("fixture failure");
        }){PublishesOutput=false});
        try
        {
            await Task.WhenAll(running.Task,validating.Task).WaitAsync(TimeSpan.FromSeconds(10));
            ShellActivitySummary Read(long now)=>service.Update(queue.Snapshot(),null,null,null,false,null,null,true,now);
            var both=Read(10);Assert.Equal(2,both.Active);Assert.Equal(1,both.Validating);Assert.Null(both.KnownProgress);
            fail.TrySetResult();var failure=await second.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(MediaJobState.Failed,failure.State);
            var concurrent=Read(20);Assert.Equal(1,concurrent.Active);Assert.Equal(1,concurrent.Failed);
            Assert.Equal(.5,concurrent.KnownProgress);Assert.Equal(ShellActivityKind.Failure,concurrent.Primary);
            Assert.True(queue.DismissTerminal(second.Id));Assert.Equal(ShellActivityKind.Running,Read(30).Primary);
            finish.TrySetResult();Assert.Equal(MediaJobState.Completed,(await first.Completion.WaitAsync(TimeSpan.FromSeconds(10))).State);
            Assert.True(Read(40).JustCompleted);Assert.Equal(1,queue.ClearCompleted());
            Assert.Equal(0,Read(50).Completed);Assert.Empty(queue.Snapshot());
        }
        finally{await queue.StopAsync();Directory.Delete(root,true);}
    }

    [Fact]
    public async Task History_records_each_actual_terminal_job_once_filters_and_stays_dismissed()
    {
        string root=Directory.CreateTempSubdirectory("sh04-").FullName;
        var queue=new MediaJobs(new MediaOwnership(),()=>2);
        var at=new DateTimeOffset(2026,12,1,10,0,0,TimeSpan.Zero);
        var history=new ShellActivityHistory(clock:()=>at);
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        MediaJobRequest Request(string name,Func<MediaJobContext,CancellationToken,Task<string>> run,bool publishes=false)
            =>new(name,false,[],Path.Combine(root,name+".mp4"),run){PublishesOutput=publishes};
        async Task<MediaJobView> Settle(MediaJobRequest request)
            =>await queue.Submit(request).Completion.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            var running=queue.Submit(Request("held",async (context,ct)=>
            {
                context.Progress(1,.5);started.TrySetResult();
                await hold.Task.WaitAsync(ct);
                return "no output";
            }));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            history.ObserveJobs(queue.Snapshot());
            Assert.Empty(history.Snapshot());

            // All three settle between observations; the active job still contributes nothing.
            var done=await Settle(Request("done",(_,_)=>Task.FromResult("no output")));
            var failed=await Settle(Request("failed",(_,_)=>throw new ExportException("fixture failure")));
            var missing=await Settle(Request("missing",(_,_)=>Task.FromResult("no output"),publishes:true));
            Assert.Equal(MediaJobState.Completed,done.State);Assert.Equal(MediaJobState.Failed,failed.State);
            Assert.Equal(MediaJobState.Completed,missing.State);Assert.False(string.IsNullOrWhiteSpace(missing.Message));
            history.ObserveJobs(queue.Snapshot());history.ObserveJobs(queue.Snapshot());
            Assert.Equal(new[]{ShellEventOutcome.Attention,ShellEventOutcome.Failed,ShellEventOutcome.Succeeded},
                history.Snapshot().Select(e=>e.Outcome));
            Assert.All(history.Snapshot(),e=>{Assert.Equal(at,e.At);Assert.Equal(ShellActivityTarget.Jobs,e.Target);});

            queue.Cancel(running.Id);
            Assert.Equal(MediaJobState.Cancelled,(await running.Completion.WaitAsync(TimeSpan.FromSeconds(10))).State);
            history.ObserveJobs(queue.Snapshot());
            Assert.Equal(ShellEventOutcome.Cancelled,history.Snapshot()[0].Outcome);
            Assert.Equal(4,history.Snapshot(ShellEventFilter.Jobs).Length);
            Assert.Equal(2,history.Snapshot(ShellEventFilter.Failures).Length);
            Assert.Empty(history.Snapshot(ShellEventFilter.Recordings));

            // Dismiss all matching includes errors; the real Jobs queue is untouched.
            var failure=history.Snapshot().Single(e=>e.Outcome==ShellEventOutcome.Failed);
            Assert.Equal("fixture failure",failure.Detail);
            Assert.Equal(2,history.DismissAll(ShellEventFilter.Failures));
            Assert.False(history.Dismiss(failure.Id));
            history.ObserveJobs(queue.Snapshot());
            Assert.Equal(2,history.Snapshot().Length);
            Assert.Equal(4,queue.Snapshot().Length);
            Assert.Equal(2,history.DismissAll(ShellEventFilter.All));
            history.ObserveJobs(queue.Snapshot());
            Assert.Empty(history.Snapshot());
            Assert.Equal(4,queue.Snapshot().Length);

            Assert.True(queue.DismissTerminal(missing.Id));
            history.ObserveJobs(queue.Snapshot());
            Assert.Empty(history.Snapshot());
        }
        finally{hold.TrySetResult();await queue.StopAsync();Directory.Delete(root,true);}
    }

    [Fact]
    public async Task History_records_settled_saves_bounds_rows_and_retains_failures_longest()
    {
        static ReplaySaveReceipt Saved(string name)=>new(Path.Combine("fixture",name),"Game",Guid.Empty,30,TimeSpan.FromSeconds(12),
            TimeSpan.FromSeconds(12),TimeSpan.Zero,TimeSpan.FromSeconds(12),1,1,null,[]);
        var history=new ShellActivityHistory(3);
        history.RecordSaveFailed(new("nothing recording",true));
        Assert.Empty(history.Snapshot());
        history.RecordSaveFailed(new("disk full",false));
        foreach(var name in new[]{"a_1.mkv","b.mkv","c.mkv"})history.RecordSaved(Saved(name));
        var rows=history.Snapshot(ShellEventFilter.Recordings);
        Assert.Equal(new[]{"Saved c.mkv","Saved b.mkv","Clip was not saved"},rows.Select(e=>e.Title));
        Assert.Contains("12 s saved",rows[0].Detail);
        Assert.Equal("disk full",Assert.Single(history.Snapshot(ShellEventFilter.Failures)).Detail);

        // Only cancellation comes from the tracker: other outcomes would duplicate recorder events.
        var tracker=new ReplaySaveActivityTracker();
        var quiet=new ShellActivityHistory();
        quiet.ObserveSave(tracker.Current);
        await tracker.RunAsync(30,()=>Task.FromResult<(SavedClip Clip,ReplaySaveReceipt Receipt)?>(null));
        Assert.Equal(ReplaySaveStage.Failed,tracker.Current!.Stage);
        quiet.ObserveSave(tracker.Current);Assert.Empty(quiet.Snapshot());
        await Assert.ThrowsAsync<OperationCanceledException>(()=>tracker.RunAsync(30,()=>throw new OperationCanceledException()));
        quiet.ObserveSave(tracker.Current);quiet.ObserveSave(tracker.Current);
        Assert.Equal(ShellEventOutcome.Cancelled,Assert.Single(quiet.Snapshot()).Outcome);

        // A full set of failures stays bounded and still admits the newest event.
        for(int i=0;i<5;i++)history.RecordSaveFailed(new("failure "+i,false));
        Assert.Equal(new[]{"failure 4","failure 3","failure 2"},history.Snapshot().Select(e=>e.Detail));
        history.RecordSaved(Saved("latest.mkv"));
        Assert.Equal(3,history.Snapshot().Length);Assert.Equal("Saved latest.mkv",history.Snapshot()[0].Title);
    }

    [Fact]
    public void A_failed_automatic_join_stays_visible_and_opens_the_Gallery()
    {
        var history=new ShellActivityHistory();
        history.RecordClipsLeftSeparate();
        var row=Assert.Single(history.Snapshot(ShellEventFilter.Failures));
        Assert.Equal("Clips left separate",row.Title);
        Assert.Equal(ShellActivityHistory.ClipsLeftSeparateDetail,row.Detail);
        Assert.Equal(ShellActivityTarget.Library,row.Target);
        Assert.True(row.NeedsAttention);
        Assert.Equal(row.Id,Assert.Single(history.Snapshot(ShellEventFilter.Recordings)).Id);
    }

    [Fact]
    public async Task Actual_index_activity_reports_progress_and_terminal_history_without_resurrection()
    {
        var history=new ShellActivityHistory();
        var activity=new LibraryIndexActivity(history.RecordIndex);
        var held=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task=activity.RunAsync(async report=>{
            report("Indexing 3 clips",null);
            await held.Task;
        });
        Assert.Equal("Indexing 3 clips",activity.Current!.Label);
        Assert.Null(activity.Current.Fraction);
        Assert.Empty(history.Snapshot());
        held.SetResult();await task;
        Assert.Null(activity.Current);
        Assert.Equal(ShellEventOutcome.Succeeded,Assert.Single(history.Snapshot(ShellEventFilter.Indexing)).Outcome);
        await Assert.ThrowsAsync<IOException>(()=>activity.RunAsync(_=>throw new IOException("fixture failure")));
        await Assert.ThrowsAsync<OperationCanceledException>(()=>activity.RunAsync(_=>throw new OperationCanceledException()));
        Assert.Null(activity.Current);
        Assert.Equal(new[]{ShellEventOutcome.Cancelled,ShellEventOutcome.Failed,ShellEventOutcome.Succeeded},
            history.Snapshot(ShellEventFilter.Indexing).Select(e=>e.Outcome));
        Assert.Equal(1,history.DismissAll(ShellEventFilter.Failures));
        Assert.Equal(2,history.DismissAll(ShellEventFilter.Indexing));
        Assert.Empty(history.Snapshot());
    }

    [Fact]
    public void History_records_storage_and_update_transitions_without_repeating_or_inventing_them()
    {
        var history=new ShellActivityHistory();
        int Low(long? free,string id="volume")
        {
            history.ObserveStorage(free is long n?Disk(n,id):null);
            return history.Snapshot(ShellEventFilter.Storage).Length;
        }
        Assert.Equal(0,Low(null));Assert.Equal(0,Low(50));
        Assert.Equal(1,Low(49));Assert.Equal(1,Low(42));Assert.Equal(1,Low(null));
        Assert.Equal(1,Low(52));Assert.Equal(1,Low(49)); // boundary jitter
        Assert.Equal(1,Low(39));Assert.Equal(2,Low(9));
        Assert.Equal(2,Low(60));Assert.Equal(3,Low(49));
        Assert.Equal(4,Low(49,"other"));

        history.ObserveUpdate(null,null);
        Assert.Empty(history.Snapshot(ShellEventFilter.Updates));
        history.ObserveUpdate("99.0.0",null);history.ObserveUpdate(null,"offline");
        history.ObserveUpdate(null,"offline");history.ObserveUpdate("99.0.0",null);
        Assert.Equal(new[]{ShellEventOutcome.Failed,ShellEventOutcome.Notice},
            history.Snapshot(ShellEventFilter.Updates).Select(e=>e.Outcome));
        history.ObserveUpdate(null,"offline");
        Assert.Equal(3,history.Snapshot(ShellEventFilter.Updates).Length);
        Assert.Equal(3,history.Snapshot(ShellEventFilter.Failures).Length);
        Assert.Equal(4,history.DismissAll(ShellEventFilter.Storage));
        Assert.Empty(history.Snapshot(ShellEventFilter.Storage));
    }
}
