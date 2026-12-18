using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Automation;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;
using QuickClip.Updates;
using QuickClip.Shell;

namespace QuickClip.NativeUi;

internal enum ShellEventSource { Recording,Job,Storage,Update,Indexing,General }
internal enum ShellEventOutcome { Notice,Succeeded,Cancelled,Attention,Failed }
internal enum ShellEventFilter { All,Recordings,Jobs,Failures,Storage,Updates,Indexing }
// At is when the shell received or first observed the fact; queue views carry no finish time.
internal sealed record ShellEvent(long Id,ShellEventSource Source,ShellEventOutcome Outcome,string Title,string? Detail,
    DateTimeOffset At,ShellActivityTarget Target)
{
    internal Guid? JobId { get; init; }
    internal BannerKind? Banner { get; init; }
    // A Gallery transfer that can still complete; the panel offers "Retry now" only while one is waiting.
    internal bool ArchiveRetry { get; init; }
    internal bool ArchivePending { get; init; }
    internal bool NeedsAttention=>Outcome is ShellEventOutcome.Failed or ShellEventOutcome.Attention;
}

// Bounded in-memory record of facts other components already emit. It has no progress, timers,
// persistence or commands, and dismissing a row never touches a job, file or live warning.
internal sealed class ShellActivityHistory(int capacity=ShellActivityHistory.DefaultCapacity,Func<DateTimeOffset>? clock=null)
{
    internal const int DefaultCapacity=50;
    private const int MaxText=400;
    // Outlives a closed native window so reopening does not resurrect dismissed rows.
    internal static ShellActivityHistory Current { get; }=new();
    private readonly object gate=new();
    private readonly List<ShellEvent> entries=[];
    private readonly HashSet<Guid> observedJobs=[];
    private readonly Queue<Guid> observedOrder=[];
    private readonly StorageNoticeTracker storageNotices=new();
    private long storageEventId;
    internal JobStorageNotice? ActiveStorage {get{lock(gate)return storageNotices.Current is {} n? n with {Key="event:"+storageEventId}:null;}}
    internal JobStorageBannerDelivery Delivery {get;}=new();
    private long nextId,cancelledSave;
    private string? updateError; private readonly Dictionary<string,long> updateVersions=new();

    internal void RecordNotice(string title)
    {
        lock(gate)Add(ShellEventSource.General,ShellEventOutcome.Notice,title,null,ShellActivityTarget.None);
    }
    internal long RecordRecorderEvent(string title,string? detail,bool failure,bool archiveRetry=false,Guid? jobId=null)
    {
        lock(gate)
        {
            // One row describes the current transfer state; an older one would offer a second, stale control.
            if(archiveRetry)entries.RemoveAll(e=>e.ArchiveRetry&&e.JobId==jobId);
            Add(ShellEventSource.Recording,failure?ShellEventOutcome.Failed:ShellEventOutcome.Notice,title,detail,ShellActivityTarget.Recording,jobId,archiveRetry:archiveRetry);
            return nextId;
        }
    }
    internal static string ArchiveNoticeTitle(string message) => message==ReplayStagingRuntime.CleanupNotice
        ? "Gallery transfer complete · cleanup pending" : "Clip archive pending";

    internal long? RecordArchiveNotice(string? message,IReadOnlyList<Guid?> jobs)
    {
        if(message==null)
        {
            lock(gate)entries.RemoveAll(e=>e.ArchiveRetry&&jobs.Contains(e.JobId));
            return null;
        }
        long? id=null;
        foreach(var job in jobs)
            id=RecordRecorderEvent(ArchiveNoticeTitle(message),message,true,ReplayStagingRuntime.OffersRetry(message),job);
        return id;
    }
    internal long RecordSaved(ReplaySaveReceipt receipt)
    {
        string? detail=receipt.ActualVideoDuration is {} actual
            ?$"{actual.TotalSeconds:0.#} s saved, {receipt.RequestedSeconds} s requested":null;
        string title = receipt.ArchivePending ? "Saved on SSD · Gallery transfer pending" :
            "Saved " + System.IO.Path.GetFileName(receipt.Path);
        lock(gate)
        {
            if(receipt.ArchiveJobId is {} job)
            {
                if(!receipt.ArchivePending)entries.RemoveAll(e=>e.ArchiveRetry&&e.JobId==job);
                int index=entries.FindIndex(e=>e.Source==ShellEventSource.Recording&&e.JobId==job&&e.Outcome==ShellEventOutcome.Succeeded);
                if(index>=0)
                {
                    var existing=entries[index];
                    if(existing.ArchivePending&&!receipt.ArchivePending)
                        entries[index]=existing with {Title=Clip(title)!,Detail=detail,ArchivePending=false};
                    return existing.Id;
                }
            }
            Add(ShellEventSource.Recording,ShellEventOutcome.Succeeded,title,detail,ShellActivityTarget.None,
                receipt.ArchiveJobId,archivePending:receipt.ArchivePending);
            return nextId;
        }
    }
    internal const string ClipsLeftSeparateDetail =
        "Automatic combining could not finish. Your saved clips are intact; combine overlapping clips from Gallery.";
    internal long RecordClipsLeftSeparate()
    {
        lock(gate){Add(ShellEventSource.Recording,ShellEventOutcome.Attention,"Clips left separate",ClipsLeftSeparateDetail,ShellActivityTarget.Library);return nextId;}
    }
    internal long? RecordSaveFailed(ReplaySaveFailure failure)
    {
        // Pressing the shortcut with nothing recording never started a save.
        if(failure.Inactive)return null;
        return RecordRecorderEvent("Clip was not saved",failure.Message,true);
    }
    // Success and failure arrive through recorder events; cancellation only exists in this snapshot.
    internal void ObserveSave(ReplaySaveActivity? save)
    {
        if(save?.Stage!=ReplaySaveStage.Cancelled)return;
        lock(gate)
        {
            if(save.Sequence==cancelledSave)return;
            cancelledSave=save.Sequence;
            Add(ShellEventSource.Recording,ShellEventOutcome.Cancelled,"Clip save cancelled",null,ShellActivityTarget.None);
        }
    }
    internal void ObserveJobs(IReadOnlyList<MediaJobView> jobs)
    {
        foreach(var job in jobs)RecordJob(job);
    }
    internal void RecordJob(MediaJobView job)
    {
        if(job.Active)return;
        lock(gate)
        {
            if(!observedJobs.Add(job.Id))return;
            observedOrder.Enqueue(job.Id);
            while(observedOrder.Count>128)observedJobs.Remove(observedOrder.Dequeue());
            var (outcome,verb,banner)=job.State switch
            {
                MediaJobState.Failed=>(ShellEventOutcome.Failed,"failed",BannerKind.ProposedJobFailed),
                MediaJobState.Cancelled=>(ShellEventOutcome.Cancelled,"cancelled",BannerKind.JobCancelled),
                _ when !string.IsNullOrWhiteSpace(job.Message)=>(ShellEventOutcome.Attention,"needs attention",BannerKind.JobAttention),
                _=>(ShellEventOutcome.Succeeded,"completed",BannerKind.ProposedJobDone)
            };
            Add(ShellEventSource.Job,outcome,$"{job.Kind} {verb}: {job.DestinationLabel??job.Name}",job.Message,ShellActivityTarget.Jobs,job.Id,banner);
        }
    }
    private (string Volume, int Limit, int Percent)? warnedClipLimit;

    internal bool ObserveClipLimit(ShellStorageValue? sample, int limitGB, int warningPercent)
    {
        lock (gate)
        {
            if (limitGB <= 0) { warnedClipLimit = null; return false; }
            if (sample?.Volume is not { } volume || sample.Clips?.PrimaryBytes is not long bytes) return false;
            var key = (volume.Identity, limitGB, warningPercent);
            var policy = new ClipStorageLimit(limitGB, warningPercent);
            if (bytes < policy.WarnAt)
            {
                // A partial measurement is a lower bound. It cannot prove recovery.
                if (!sample.Clips.Partial) warnedClipLimit = null;
                return warnedClipLimit == key;
            }
            if (warnedClipLimit != key)
            {
                warnedClipLimit = key;
                Add(ShellEventSource.Storage, ShellEventOutcome.Notice, "Clip storage warning",
                    $"{warningPercent}% or less of the {limitGB:N0} GB limit remains. New clips must fit within the limit.",
                    ShellActivityTarget.Storage, banner: BannerKind.ProposedLowSpace);
            }
            return true;
        }
    }

    internal void ObserveStorage(ShellVolumeCapacity? volume)
    {
        lock(gate)
        {
            if(storageNotices.Observe(volume) is not {} notice)return;
            Add(ShellEventSource.Storage,notice.Important?ShellEventOutcome.Attention:ShellEventOutcome.Notice,
                notice.Title,notice.Detail,ShellActivityTarget.Storage,banner:notice.Kind);
            storageEventId=nextId;
        }
    }
    internal long? ObserveUpdate(string? version,string? error)
    {
        lock(gate)
        {
            if(version!=null&&!updateVersions.ContainsKey(version))
            {
                if(updateVersions.Count>=128)updateVersions.Remove(updateVersions.Keys.First());
                Add(ShellEventSource.Update,ShellEventOutcome.Notice,$"Update {version} available",null,ShellActivityTarget.Updates);updateVersions[version]=nextId;
            }
            if(error!=null&&error!=updateError)
                Add(ShellEventSource.Update,ShellEventOutcome.Failed,"Update check failed",error,ShellActivityTarget.Updates);
            updateError=error;return version!=null&&updateVersions.TryGetValue(version,out long id)?id:null;
        }
    }
    internal void RecordIndex(LibraryIndexOutcome outcome)
    {
        var (state,title)=outcome switch
        {
            LibraryIndexOutcome.Completed=>(ShellEventOutcome.Succeeded,"Library index updated"),
            LibraryIndexOutcome.Cancelled=>(ShellEventOutcome.Cancelled,"Library indexing cancelled"),
            _=>(ShellEventOutcome.Failed,"Library indexing incomplete")
        };
        lock(gate)Add(ShellEventSource.Indexing,state,title,null,ShellActivityTarget.Library);
    }
    internal static bool Matches(ShellEvent entry,ShellEventFilter filter)=>filter switch
    {
        ShellEventFilter.Recordings=>entry.Source==ShellEventSource.Recording,
        ShellEventFilter.Jobs=>entry.Source==ShellEventSource.Job,
        ShellEventFilter.Failures=>entry.NeedsAttention,
        ShellEventFilter.Storage=>entry.Source==ShellEventSource.Storage,
        ShellEventFilter.Updates=>entry.Source==ShellEventSource.Update,
        ShellEventFilter.Indexing=>entry.Source==ShellEventSource.Indexing,
        _=>true
    };
    // Newest first.
    internal ShellEvent[] Snapshot(ShellEventFilter filter=ShellEventFilter.All)
    {
        lock(gate)return entries.Where(e=>Matches(e,filter)).Reverse().ToArray();
    }
    internal bool Dismiss(long id)
    {
        lock(gate)return entries.RemoveAll(e=>e.Id==id)>0;
    }
    // History dismissal never dismisses the underlying live job or warning.
    internal int DismissAll(ShellEventFilter filter)
    {
        lock(gate)return entries.RemoveAll(e=>Matches(e,filter));
    }
    private void Add(ShellEventSource source,ShellEventOutcome outcome,string title,string? detail,ShellActivityTarget target,Guid? jobId=null,BannerKind? banner=null,bool archiveRetry=false,bool archivePending=false)
    {
        entries.Add(new(++nextId,source,outcome,Clip(title)!,detail,clock?.Invoke()??DateTimeOffset.Now,target){JobId=jobId,Banner=banner,ArchiveRetry=archiveRetry,ArchivePending=archivePending});
        if(entries.Count<=capacity)return;
        // Routine rows make room before unresolved failures; the newest row always stays.
        int routine=entries.FindIndex(0,entries.Count-1,e=>!e.NeedsAttention);
        entries.RemoveAt(Math.Max(0,routine));
    }
    private static string? Clip(string? text)=>string.IsNullOrWhiteSpace(text)?null:text.Length<=MaxText?text:text[..(MaxText-1)]+"…";
}

public partial class NativeWindow
{
    private readonly DispatcherTimer titleActivityTimer=new(){Interval=TimeSpan.FromSeconds(1)};
    private TitleJobsPresentation titleJobsPresentation=new();
    private Button? titleJobsButton;
    private TextBlock? titleJobsLabel, titleUpdateMarker, titleWarningMarker;
    private ProgressBar? titleJobsProgress;
    private Grid? activitySlot;
    private StackPanel? activityBody;
    private TextBlock? activityMore;
    private VIcon? activityIcon;
    private ShellActivityTarget activityTarget=ShellActivityTarget.Jobs;
    private int activityWidth=0;
    private Popup? activityPopup;
    private bool activityRestorePending,activityRestoreQueued;
    private Point? activityAnchorPoint;
    private Size activityAnchorSize;
    private NativeActivityPanel? activityPanel;
    private Ellipse? railJobRing;
    private Border? railJobBadge;
    private TextBlock? railJobCount;
    private VIcon? railJobGlyph, railJobCheck;
    private bool railJobActive;
    private bool titleActivityStarted, titleCompletionVisible;

    internal readonly record struct TitleJobsChrome(string Label,string Description,bool UpdateAvailable,string? Warning,double? Fraction,bool Working,bool JustCompleted);

    internal sealed class TitleJobsPresentation
    {
        private HashSet<Guid>? observed;
        private long completedUntil;
        internal TitleJobsChrome Update(IReadOnlyList<MediaJobView> jobs,bool updaterEnabled,bool updateAvailable,string? warning,long now)
        {
            if(observed!=null&&jobs.Any(job=>job.State==MediaJobState.Completed&&
                string.IsNullOrWhiteSpace(job.Message)&&!observed.Contains(job.Id)))completedUntil=now+2500;
            observed=jobs.Where(job=>!job.Active).Select(job=>job.Id).ToHashSet();
            var activeJobs=jobs.Where(job=>job.Active).ToArray();
            int active=activeJobs.Length,failed=jobs.Count(job=>job.State==MediaJobState.Failed);
            bool completed=now<completedUntil;
            string label=active>0?$"Jobs {active}":failed>0?"Jobs !":completed?"Jobs \u2713":"Jobs";
            string description=$"Media jobs - {active} active - {failed} failed"+(completed?" - Job completed":"");
            string? failure=failed>0?$"{failed} failed media jobs":null;
            string? detail=string.IsNullOrWhiteSpace(warning)?failure:failure==null?warning:$"{warning} - {failure}";
            bool working=activeJobs.Any(job=>job.State is MediaJobState.Running or MediaJobState.Retrying or MediaJobState.Validating);
            double? fraction=active==1&&activeJobs[0].State is (MediaJobState.Running or MediaJobState.Retrying)&&activeJobs[0].Progress is double value&&double.IsFinite(value)&&value>=0&&value<=1?value:null;
            return new(label,description,updaterEnabled&&updateAvailable,detail,fraction,working,completed);
        }
    }

    private Grid BuildTitleActivityStrip()
    {
        var grid=activitySlot=new Grid{Width=236,Height=30,VerticalAlignment=VerticalAlignment.Center};
        titleJobsButton=Btn("",OpenActivityTarget,null,"StandardButton",28,"TitleJobs");
        titleJobsButton.HorizontalAlignment=HorizontalAlignment.Right;
        titleJobsButton.MaxWidth=236;titleJobsButton.Padding=new Thickness(10,0,10,0);
        var body=activityBody=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        activityIcon=Glyph("export",14,"Fg2");body.Children.Add(activityIcon);
        titleJobsLabel=T("Jobs",12,"Fg1");titleJobsLabel.TextTrimming=TextTrimming.CharacterEllipsis;titleJobsLabel.Margin=new Thickness(7,0,0,0);
        titleJobsProgress=new ProgressBar{Height=4,Maximum=1,Width=44,Margin=new Thickness(7,0,0,0),Visibility=Visibility.Collapsed,IsHitTestVisible=false,Focusable=false};
        StyleJobProgress(titleJobsProgress);
        body.Children.Add(titleJobsLabel);body.Children.Add(titleJobsProgress);
        activityMore=T("",11,"Fg3",true);activityMore.Margin=new Thickness(7,0,0,0);body.Children.Add(activityMore);titleJobsButton.Content=body;
        grid.Children.Add(titleJobsButton);
        activityPanel=new NativeActivityPanel(ShellActivityHistory.Current,NavigateActivity,CloseActivityHistory,
            ()=>{if(titleActivityStarted)UpdateTitleActivity();},JobStorageAction,
            ()=>Recorder.Instance.ArchiveRetryState,()=>Recorder.Instance.RetryReplayArchive());
        activityPopup=new Popup{PlacementTarget=titleJobsButton,Placement=PlacementMode.Bottom,
            Child=new Border{Padding=new Thickness(0,12,0,0),Child=activityPanel},AllowsTransparency=true,StaysOpen=true,PopupAnimation=PopupAnimation.None};
        titleJobsButton.PreviewMouseRightButtonUp+=(_,e)=>{e.Handled=true;OpenActivityHistory();};
        titleJobsButton.PreviewKeyDown+=(_,e)=>
        {
            if(e.Key==Key.Apps||(e.Key==Key.F10&&Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)))
            {e.Handled=true;OpenActivityHistory();}
        };
        PreviewMouseDown+=(_,e)=>
        {
            if(activityPopup?.IsOpen==true&&activityPanel?.IsPinned!=true&&titleJobsButton?.IsMouseOver!=true&&activityPanel?.IsMouseOver!=true)
                CloseActivityHistory(restoreFocus:false);
        };
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape&&activityPopup?.IsOpen==true){e.Handled=true;CloseActivityHistory();}};
        Deactivated+=(_,_)=>SuspendActivityHistory();
        Activated+=(_,_)=>QueueActivityRestore();
        LocationChanged+=(_,_)=>RepositionActivityHistory();
        SizeChanged+=(_,_)=>RepositionActivityHistory();
        DpiChanged+=(_,_)=>{activityAnchorPoint=null;RepositionActivityHistory();};
        titleJobsButton.LayoutUpdated+=(_,_)=>RepositionActivityHistory();
        titleUpdateMarker=T("\u2191",16,"AccentFg",true);titleUpdateMarker.TextAlignment=TextAlignment.Center;
        titleWarningMarker=T("!",16,"Warn",true);titleWarningMarker.TextAlignment=TextAlignment.Center;
        foreach(var (marker,column,id) in new[]{(titleUpdateMarker,1,"TitleUpdateAvailable"),(titleWarningMarker,2,"TitleWarning")})
        {
            marker.Visibility=Visibility.Collapsed;Auto(marker,id,id);
            grid.Children.Add(marker);
        }
        grid.Loaded+=(_,_)=>SyncTitleActivity();
        grid.Unloaded+=(_,_)=>StopTitleActivity();
        grid.IsVisibleChanged+=(_,_)=>SyncTitleActivity();
        StateChanged+=(_,_)=>SyncTitleActivity();
        return grid;
    }

    private void LayoutActivitySlot(double width)
    {
        if(activitySlot==null||titleJobsButton==null||titleJobsLabel==null||activityMore==null)return;
        int next=width<=950?44:width<=1440?190:236;
        if(activityWidth==next&&activitySlot.Width==next)return;
        activityWidth=next;activitySlot.Width=next;titleJobsButton.MaxWidth=next;
        titleJobsLabel.MaxWidth=Math.Max(0,next-76);
        titleJobsLabel.Visibility=next==44?Visibility.Collapsed:Visibility.Visible;
        activityMore.Visibility=next==44?Visibility.Collapsed:Visibility.Visible;
        if(next==44&&titleJobsProgress!=null)titleJobsProgress.Visibility=Visibility.Collapsed;
    }
    private bool ActivityAnchorReady(out Point point)
    {
        point=default;
        return !closed&&modalDepth==0&&titleJobsButton!=null&&
            NativePopupPlacement.TryGetAnchor(this,titleJobsButton,out point);
    }
    private void UpdateActivityAvailableHeight()
    {
        if(activityPanel==null||titleJobsButton==null||!titleJobsButton.IsLoaded||
            PresentationSource.FromVisual(titleJobsButton)==null||Root.ActualHeight<=0)return;
        double anchorBottom=titleJobsButton.TranslatePoint(new Point(0,titleJobsButton.ActualHeight),this).Y;
        double windowBottom=Root.TranslatePoint(new Point(0,Root.ActualHeight),this).Y;
        double gap=activityPopup?.Child is Border bridge?bridge.Padding.Top:0;
        activityPanel.ConstrainHeight(windowBottom-anchorBottom-gap-8);
    }
    private void SuspendActivityHistory()
    {
        if(activityPopup?.IsOpen!=true)return;
        activityRestorePending=activityPanel?.IsPinned==true;
        activityAnchorPoint=null;
        activityPopup.IsOpen=false;
    }
    private void QueueActivityRestore()
    {
        if(!activityRestorePending||activityRestoreQueued||!IsActive)return;
        activityRestoreQueued=true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
            activityRestoreQueued=false;
            if(!activityRestorePending||activityPopup==null||activityPanel?.IsPinned!=true||
                !ActivityAnchorReady(out var point))return;
            activityRestorePending=false;activityAnchorPoint=point;activityAnchorSize=titleJobsButton!.RenderSize;
            UpdateActivityAvailableHeight();activityPanel.Refresh();activityPopup.IsOpen=true;
        }));
    }
    private void RepositionActivityHistory()
    {
        if(activityRestorePending){QueueActivityRestore();return;}
        if(activityPopup?.IsOpen!=true)return;
        if(!ActivityAnchorReady(out var point)){SuspendActivityHistory();return;}
        UpdateActivityAvailableHeight(); // Height-only resize must also resize the feed.
        var size=titleJobsButton!.RenderSize;
        if(activityAnchorPoint==point&&activityAnchorSize==size)return;
        activityAnchorPoint=point;activityAnchorSize=size;
        if(activityPanel?.IsPinned!=true){CloseActivityHistory(restoreFocus:false);return;}
        double offset=activityPopup.HorizontalOffset;activityPopup.HorizontalOffset=offset+1;activityPopup.HorizontalOffset=offset;
    }
    private void OpenActivityTarget()
    {
        if(activityPopup?.IsOpen==true||activityRestorePending){CloseActivityHistory();return;}
        OpenActivityHistory();
    }
    private void OpenActivityHistory()
    {
        if(activityPopup==null||activityPanel==null||!ActivityAnchorReady(out var point))return;
        if(activityPopup.IsOpen){CloseActivityHistory();return;}
        activityRestorePending=false;activityAnchorPoint=point;activityAnchorSize=titleJobsButton!.RenderSize;
        recordingPreview?.Close();CloseJobStorageBanner();UpdateActivityAvailableHeight();activityPanel.Refresh();activityPopup.IsOpen=true;
        activityPanel.FocusFilter();
    }
    internal void RevealActivity(long id)
    {
        if(closed||activityPopup==null||activityPanel==null)return;
        recordingPreview?.Close();CloseJobStorageBanner();
        if(titleJobsButton!=null)titleJobsButton.Visibility=Visibility.Visible;
        if(!ActivityAnchorReady(out var point))return;
        activityRestorePending=false;activityAnchorPoint=point;activityAnchorSize=titleJobsButton!.RenderSize;
        UpdateActivityAvailableHeight();activityPanel.Select(ShellEventFilter.All);activityPanel.Refresh();activityPopup.IsOpen=true;
        activityPanel.Reveal(id);
    }
    private void CloseActivityHistory()=>CloseActivityHistory(restoreFocus:true);
    private void CloseActivityHistory(bool restoreFocus)
    {
        activityRestorePending=false;activityAnchorPoint=null;
        if(activityPopup?.IsOpen!=true)return;
        activityPopup.IsOpen=false;
        if(restoreFocus&&titleJobsButton?.IsVisible==true)titleJobsButton.Focus();
    }
    private void NavigateActivity(ShellActivityTarget target)
    {
        switch(target){case ShellActivityTarget.Recording:OpenPopoverSettings("recording");break;case ShellActivityTarget.Storage:OpenPopoverSettings("storage");break;case ShellActivityTarget.Updates:OpenPopoverSettings("general");break;case ShellActivityTarget.Library:Navigate("Clips");break;default:Navigate("Jobs");break;}
    }
    private FrameworkElement BuildJobsRailGlyph(VIcon glyph)
    {
        railJobGlyph=glyph;
        var grid=new Grid{Width=30,Height=30,HorizontalAlignment=HorizontalAlignment.Center};
        railJobRing=new Ellipse{Width=30,Height=30,StrokeThickness=2,StrokeDashCap=PenLineCap.Round,Visibility=Visibility.Collapsed,IsHitTestVisible=false};
        Res(railJobRing,Shape.StrokeProperty,"AccentFg");grid.Children.Add(railJobRing);grid.Children.Add(glyph);
        railJobCheck=Glyph("check",16,"Ok");railJobCheck.Visibility=Visibility.Collapsed;grid.Children.Add(railJobCheck);
        railJobCount=T("",10,"Fg1",true);railJobCount.HorizontalAlignment=HorizontalAlignment.Center;
        railJobBadge=new Border{CornerRadius=new CornerRadius(8),MinWidth=15,Height=15,Padding=new Thickness(3,0,3,0),Child=railJobCount,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,0,-5,0),Visibility=Visibility.Collapsed,IsHitTestVisible=false};
        grid.Children.Add(railJobBadge);return grid;
    }
    private void UpdateJobsRail(ShellActivitySummary activity)
    {
        if(railJobRing==null||railJobBadge==null||railJobCount==null||railJobGlyph==null||railJobCheck==null)return;
        int failures=activity.Failed+activity.JobNeedsAttention+(activity.RecoveryNeedsAttention??0);
        bool active=activity.Active>0;railJobRing.Visibility=active?Visibility.Visible:Visibility.Collapsed;
        const double circumference=44;
        double amount=Math.Max(.15,circumference*(activity.KnownProgress??.25));
        railJobRing.StrokeDashArray=new DoubleCollection{amount,circumference+1-amount};
        if(active!=railJobActive){railJobActive=active;railJobRing.RenderTransformOrigin=new Point(.5,.5);railJobRing.RenderTransform=new RotateTransform(-90);}
        // Queued-only jobs are waiting, not working: the ring stays still until one runs.
        bool working=activity.Active>activity.Queued;
        if(!working||LayoutMotion.ReducedMotion)railJobRing.BeginAnimation(OpacityProperty,null);
        else if(!railJobRing.HasAnimatedProperties)
            railJobRing.BeginAnimation(OpacityProperty,new DoubleAnimation(1,.72,TimeSpan.FromSeconds(1.2))
                {AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever});
        if(railJobRing.RenderTransform is RotateTransform rotation)
        {
            if(!working||activity.KnownProgress.HasValue||LayoutMotion.ReducedMotion)rotation.BeginAnimation(RotateTransform.AngleProperty,null);
            else if(!rotation.HasAnimatedProperties)rotation.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(0,360,TimeSpan.FromSeconds(1)){RepeatBehavior=RepeatBehavior.Forever});
        }
        bool showCheck=activity.JustCompleted&&!active&&failures==0;
        railJobCheck.Visibility=showCheck?Visibility.Visible:Visibility.Collapsed;
        railJobGlyph.Visibility=showCheck?Visibility.Hidden:Visibility.Visible;
        int count=failures>0?failures:activity.Active;
        railJobBadge.Visibility=count>0?Visibility.Visible:Visibility.Collapsed;railJobCount.Text=count.ToString();Res(railJobBadge,Border.BackgroundProperty,failures>0?"Err":"Accent");
        if(rails.TryGetValue("Jobs",out var button)){button.ToolTip=$"Jobs - {activity.Active} active - {failures} need attention";AutomationProperties.SetItemStatus(button,button.ToolTip.ToString()!);}
    }

    private void SyncTitleActivity()
    {
        if(closed||!IsLoaded||!TitleActions.IsVisible||WindowState==WindowState.Minimized){StopTitleActivity();return;}
        if(titleActivityStarted)return;
        titleJobsPresentation=new();titleActivityStarted=true;
        titleActivityTimer.Tick+=TitleActivityTick;titleActivityTimer.Start();UpdateTitleActivity();
    }
    private void StopTitleActivity()
    {
        CloseJobStorageBanner();
        CloseActivityHistory(restoreFocus:false);
        titleActivityTimer.Stop();
        if(titleActivityStarted)titleActivityTimer.Tick-=TitleActivityTick;
        titleActivityStarted=false;titleCompletionVisible=false;
        titleJobsLabel?.BeginAnimation(UIElement.OpacityProperty,null);
        if(titleJobsProgress!=null)titleJobsProgress.IsIndeterminate=false;
        railJobRing?.BeginAnimation(OpacityProperty,null);
        if(railJobRing?.RenderTransform is RotateTransform rotation)rotation.BeginAnimation(RotateTransform.AngleProperty,null);
    }
    private void TitleActivityTick(object? sender,EventArgs e)=>UpdateTitleActivity();
    private void UpdateTitleActivity()
    {
        // Read-only availability; never start an updater check from title chrome.
        bool updates=LiveRecorderAllowed&&Updater.IsEnabled;
        var release=updates?Updater.Available:null;
        var storage=PollShellStorage();
        var activity=shellActivity.Read(LiveRecorderAllowed,AppSettings.Current.RecordingEnabled,storage);
        string? warning=captureWarning;
        if(activity.LowSpace is {ShowAlert:true} low)
        {
            var space=$"Low storage on {low.Volume.Root}: {low.Volume.FreeFraction:P1} free";
            warning=warning==null?space:warning+" - "+space;
        }
        // History follows emitted facts, independent of whether recording is currently enabled.
        var jobs=MediaJobs.Current.Snapshot();
        var history=ShellActivityHistory.Current;
        if(LiveRecorderAllowed)history.ObserveSave(Recorder.Instance.SaveActivity);
        history.ObserveJobs(jobs);
        history.ObserveStorage(storage.Value?.Volume);
        var settings = AppSettings.Current;
        bool overLimit = history.ObserveClipLimit(storage.Value, settings.ClipStorageLimitGB, settings.ClipStorageWarningPercent) &&
            settings.ClipNotificationsEnabled && settings.ClipEvents.StorageWarnings;
        if (overLimit) warning ??= "Clip storage running low";
        if(updates&&!Updater.IsChecking)history.ObserveUpdate(release?.Version.ToString(),Updater.LastError); activityPanel?.SetUpdateState(LiveRecorderAllowed,updates,updates&&Updater.IsChecking,release?.Version.Display,updates?Updater.LastError:null,updates&&Updater.LastChecked!=null);
        if(activityPopup?.IsOpen==true)activityPanel?.SetJobs(jobs);
        var view=titleJobsPresentation.Update(jobs,updates,release!=null,warning,Environment.TickCount64);
        ApplyTitleActivity(view,release?.Version.ToString());
        UpdateJobsRail(activity);
        activityTarget=activity.Target;
        if(titleJobsButton==null||titleJobsLabel==null||titleJobsProgress==null||activityBody==null||activityMore==null)return;
        int failures=activity.Failed+activity.JobNeedsAttention+(activity.RecoveryNeedsAttention??0);
        var items=new List<(string Text,string Icon,string Ink,ShellActivityTarget Target)>();
        if(failures>0)items.Add(($"{failures} jobs need attention","warn","Err",ShellActivityTarget.Jobs));
        if(activity.RecorderWarning is {} recorderWarning)items.Add((recorderWarning,"warn","Warn",ShellActivityTarget.Recording));
        if(activity.Active>0)
        {
            string phase=activity.KnownProgress is double fraction?$"{fraction:P0}":
                activity.Queued==activity.Active?"queued":activity.Validating==activity.Active?"validating":"working";
            items.Add(($"{activity.Active} {(activity.Active==1?"job":"jobs")} · {phase}","export","Fg1",ShellActivityTarget.Jobs));
        }
        if(activity.Saving)items.Add(("Saving clip","export","Fg1",ShellActivityTarget.Recording));
        var indexing=session.IndexActivity.Current;
        if(indexing!=null)items.Add((indexing.Label,"refresh","Fg1",ShellActivityTarget.Library));
        if(activity.LowSpace is {ShowAlert:true} spaceWarning)items.Add(($"Low space {spaceWarning.Volume.Root} {spaceWarning.Volume.FreeFraction:P1} free","drive","Warn",ShellActivityTarget.Storage));
        if (overLimit) items.Add(("Clip storage running low", "drive", "Warn", ShellActivityTarget.Storage));
        if(updates&&Updater.IsChecking)items.Add(("Checking for updates","refresh","Fg2",ShellActivityTarget.Updates));else if(activity.UpdateVersion is {} update)items.Add(($"Update {update} available","refresh","AccentFg",ShellActivityTarget.Updates));
        if(items.Count==0)
        {
            SetTitleProgress(false,null);
            activityTarget=ShellActivityTarget.None;
            int recent=history.Snapshot().Length;
            titleJobsButton.Visibility=Visibility.Visible;

            titleJobsLabel.Text="Recent activity";Res(titleJobsLabel,TextBlock.ForegroundProperty,"Fg2");
            SetActivityIcon("info","Fg3");activityMore.Text=recent.ToString();
            titleJobsButton.ToolTip=$"{recent} recent events";Auto(titleJobsButton,"TitleJobs",$"Recent activity, {recent} events");
            UpdateJobStorageBanner(jobs);return;
        }
        titleJobsButton.Visibility=Visibility.Visible;
        var first=items[0];activityTarget=first.Target;
        titleJobsLabel.Text=first.Text;Res(titleJobsLabel,TextBlock.ForegroundProperty,first.Ink);
        SetActivityIcon(first.Icon,first.Ink);
        activityMore.Text=items.Count>1?$"+{items.Count-1}":"";
        bool indexingFirst=first.Target==ShellActivityTarget.Library&&indexing!=null;
        // Queued-only jobs are waiting, not working: no progress indicator until one actually runs.
        bool running=indexingFirst||first.Target==ShellActivityTarget.Jobs&&failures==0&&activity.Active>activity.Queued;
        SetTitleProgress(running,indexingFirst?indexing!.Fraction:activity.KnownProgress);
        titleJobsButton.ToolTip=string.Join(" - ",items.Select(x=>x.Text));Auto(titleJobsButton,"TitleJobs",first.Text);
        UpdateJobStorageBanner(jobs);
    }
    // Single owner of the title progress state: each refresh applies one final state, so an
    // unchanged unknown-progress sweep is never hidden and re-shown (which would restart it).
    private void SetTitleProgress(bool running,double? fraction)
    {
        if(titleJobsProgress==null)return;
        bool shown=running&&activityWidth!=44;
        titleJobsProgress.IsIndeterminate=shown&&!fraction.HasValue;
        titleJobsProgress.Value=shown?fraction.GetValueOrDefault():0;
        titleJobsProgress.Visibility=shown?Visibility.Visible:Visibility.Collapsed;
    }
    private void SetActivityIcon(string icon,string ink)
    {
        if(activityBody==null)return;
        if(activityIcon!=null&&activityIcon.TagKey()==icon){Res(activityIcon,VIcon.InkProperty,ink);return;}
        if(activityIcon!=null)activityBody.Children.Remove(activityIcon);
        activityIcon=Glyph(icon,14,ink);activityBody.Children.Insert(0,activityIcon);
    }
    internal void ApplyTitleActivity(TitleJobsChrome view,string? version=null)
    {
        if(titleJobsButton==null||titleJobsLabel==null||titleJobsProgress==null||titleUpdateMarker==null||titleWarningMarker==null)return;
        titleJobsLabel.Text=view.Label;Auto(titleJobsButton,"TitleJobs",view.Description);titleJobsButton.ToolTip=view.Description;
        titleUpdateMarker.Visibility=Visibility.Collapsed;
        var updateText=version==null?"Update available":"Update "+version+" available";
        Auto(titleUpdateMarker,"TitleUpdateAvailable",updateText);titleUpdateMarker.ToolTip=updateText;
        titleWarningMarker.Visibility=Visibility.Collapsed;
        Auto(titleWarningMarker,"TitleWarning",view.Warning??"No warnings");titleWarningMarker.ToolTip=view.Warning;
        if(view.JustCompleted&&!titleCompletionVisible&&IsLoaded&&!LayoutMotion.ReducedMotion)
            titleJobsLabel.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(.55,1,TimeSpan.FromMilliseconds(250)){FillBehavior=FillBehavior.Stop});
        titleCompletionVisible=view.JustCompleted;
    }
}
