using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;
using QuickClip.Updates;

namespace QuickClip.NativeUi;

internal enum ShellActivityKind { None,Failure,Running,LowSpace,Update }
internal enum ShellActivityTarget { None,Jobs,Recording,Storage,Updates,Library }
internal sealed record ShellLowSpace(ShellVolumeCapacity Volume,bool ShowAlert);
internal sealed record ShellActivitySummary(int Active,int Queued,int Validating,int Failed,int Completed,
    int JobNeedsAttention,int? RecoveryNeedsAttention,bool RecoveryNeedsAttentionPartial,double? KnownProgress,bool JustCompleted,
    string? RecorderWarning,bool Saving,ShellLowSpace? LowSpace,string? UpdateVersion,
    ShellActivityKind Primary,ShellActivityTarget Target);

// Stateful presentation facts without WPF, timers, update checks or recording commands.
// Jobs counters remain available even if a higher-priority warning is shown.
internal sealed class NativeShellActivity
{
    private HashSet<Guid>? completed;
    private long completedUntil,saveFailureUntil;
    private ReplaySaveActivity? previousSave;
    private bool observedRecorder;
    private string? dismissedVolume;
    private int? dismissedBucket;
    private ShellLowSpace? lastLow;

    internal ShellActivitySummary Read(bool liveAllowed,bool recordingEnabled,ShellStorageSnapshot? storage,
        IReadOnlyList<EditorReplacement.Retained>? recovery=null,bool recoveryPartial=true)
    {
        var recorder=liveAllowed&&recordingEnabled?Recorder.Instance:null;
        bool updates=liveAllowed&&Updater.IsEnabled;
        return Update(MediaJobs.Current.Snapshot(),recorder?.State,recorder?.SaveActivity,
            storage?.Value?.Volume,updates,updates?Updater.Available:null,recovery,recoveryPartial,Environment.TickCount64);
    }
    internal ShellActivitySummary Update(IReadOnlyList<MediaJobView> jobs,RecorderState? recorder,ReplaySaveActivity? save,
        ShellVolumeCapacity? volume,bool updaterEnabled,ReleaseInfo? release,
        IReadOnlyList<EditorReplacement.Retained>? recovery,bool recoveryPartial,long now)
    {
        var terminals=jobs.Where(j=>j.State==MediaJobState.Completed && string.IsNullOrWhiteSpace(j.Message)).Select(j=>j.Id).ToHashSet();
        if(completed!=null&&terminals.Any(id=>!completed.Contains(id)))completedUntil=now+2500;
        completed=terminals;
        var active=jobs.Where(j=>j.Active).ToArray();
        int queued=active.Count(j=>j.State==MediaJobState.Queued),validating=active.Count(j=>j.State==MediaJobState.Validating);
        int failed=jobs.Count(j=>j.State==MediaJobState.Failed);
        int jobAttention=jobs.Count(j=>j.State==MediaJobState.Completed&&!string.IsNullOrWhiteSpace(j.Message));
        int? attention=recovery?.Count(r=>r.State=="needsAttention"||r.State=="indexPending");
        double? fraction=active.Length==1&&active[0].State is (MediaJobState.Running or MediaJobState.Retrying)
            &&active[0].Progress is double f&&double.IsFinite(f)&&f>=0&&f<=1?f:null;
        if(recorder==null){observedRecorder=false;previousSave=null;saveFailureUntil=0;}
        else
        {
            if(observedRecorder&&save!=previousSave&&save?.Stage==ReplaySaveStage.Failed)saveFailureUntil=now+3000;
            if(save?.Stage is ReplaySaveStage.Saving or ReplaySaveStage.Succeeded or ReplaySaveStage.Cancelled)saveFailureUntil=0;
            observedRecorder=true;previousSave=save;
        }
        string? warning=recorder?.Error??(recorder?.Mode==RecordingMode.Unavailable?"Recording unavailable":null)
            ??(now<saveFailureUntil?"Saving clip failed":null);
        lastLow=LowSpace(volume);
        string? update=updaterEnabled?release?.Version.ToString():null;
        var (primary,target)=failed>0||jobAttention>0||attention>0?(ShellActivityKind.Failure,ShellActivityTarget.Jobs)
            :warning!=null?(ShellActivityKind.Failure,ShellActivityTarget.Recording)
            :active.Length>0?(ShellActivityKind.Running,ShellActivityTarget.Jobs)
            :lastLow?.ShowAlert==true?(ShellActivityKind.LowSpace,ShellActivityTarget.Storage)
            :update!=null?(ShellActivityKind.Update,ShellActivityTarget.Updates)
            :(ShellActivityKind.None,ShellActivityTarget.None);
        return new(active.Length,queued,validating,failed,jobs.Count(j=>j.State==MediaJobState.Completed),jobAttention,attention,recovery==null||recoveryPartial,
            fraction,now<completedUntil,warning,recorder!=null&&save?.Stage==ReplaySaveStage.Saving,lastLow,update,primary,target);
    }
    private ShellLowSpace? LowSpace(ShellVolumeCapacity? volume)
    {
        if(volume==null||volume.TotalBytes<=0||volume.FreeBytes<0||volume.FreeBytes>volume.TotalBytes)return null;
        if(dismissedVolume!=volume.Identity||volume.FreeFraction>=.05){dismissedVolume=null;dismissedBucket=null;}
        if(volume.FreeFraction>=.05)return null;
        // Suppress jitter within the displayed whole-percent bucket; rearm at a worse bucket.
        int bucket=(int)Math.Floor(volume.FreeFraction*100);
        return new(volume,dismissedBucket==null||bucket<dismissedBucket);
    }
    internal void DismissLowSpace()
    {
        if(lastLow==null)return;
        dismissedVolume=lastLow.Volume.Identity;
        dismissedBucket=(int)Math.Floor(lastLow.Volume.FreeFraction*100);
    }
}
