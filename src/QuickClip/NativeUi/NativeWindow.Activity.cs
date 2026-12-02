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

namespace QuickClip.NativeUi;

internal enum ShellEventSource { Recording,Job,Storage,Update,Indexing }
internal enum ShellEventOutcome { Notice,Succeeded,Cancelled,Attention,Failed }
internal enum ShellEventFilter { All,Recordings,Jobs,Failures,Storage,Updates,Indexing }
// At is when the shell received or first observed the fact; queue views carry no finish time.
internal sealed record ShellEvent(long Id,ShellEventSource Source,ShellEventOutcome Outcome,string Title,string? Detail,
    DateTimeOffset At,ShellActivityTarget Target)
{
    internal bool NeedsAttention=>Outcome is ShellEventOutcome.Failed or ShellEventOutcome.Attention;
}

// Bounded in-memory record of facts other components already emit. It has no progress, timers,
// persistence or commands, and dismissing a row never touches a job, file or live warning.
internal sealed class ShellActivityHistory(int capacity=ShellActivityHistory.DefaultCapacity,Func<DateTimeOffset>? clock=null)
{
    internal const int DefaultCapacity=50;
    private const int MaxText=400;
    private const double LowFraction=.05,RearmFraction=.06;
    // Outlives a closed native window so reopening does not resurrect dismissed rows.
    internal static ShellActivityHistory Current { get; }=new();
    private readonly object gate=new();
    private readonly List<ShellEvent> entries=[];
    private HashSet<Guid> observedJobs=[];
    private Recorder? attached;
    private long nextId,cancelledSave;
    private string? lowVolume,updateVersion,updateError;
    private int lowBucket;

    // Saves settle on worker threads, possibly after recording is disabled or while minimized.
    internal void Attach(Recorder recorder)
    {
        lock(gate){if(attached!=null)return;attached=recorder;}
        recorder.ReplaySaved+=RecordSaved;
        recorder.SaveFailed+=RecordSaveFailed;
    }
    internal void RecordSaved(ReplaySaveReceipt receipt)
    {
        string? detail=receipt.ActualVideoDuration is {} actual
            ?$"{actual.TotalSeconds:0.#} s saved, {receipt.RequestedSeconds} s requested":null;
        lock(gate)Add(ShellEventSource.Recording,ShellEventOutcome.Succeeded,"Saved "+System.IO.Path.GetFileName(receipt.Path),detail,ShellActivityTarget.None);
    }
    internal void RecordSaveFailed(ReplaySaveFailure failure)
    {
        // Pressing the shortcut with nothing recording never started a save.
        if(failure.Inactive)return;
        lock(gate)Add(ShellEventSource.Recording,ShellEventOutcome.Failed,"Clip was not saved",failure.Message,ShellActivityTarget.Recording);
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
        lock(gate)
        {
            var terminal=new HashSet<Guid>();
            foreach(var job in jobs)
            {
                if(job.Active)continue;
                terminal.Add(job.Id);
                if(observedJobs.Contains(job.Id))continue;
                var (outcome,verb)=job.State switch
                {
                    MediaJobState.Failed=>(ShellEventOutcome.Failed,"failed"),
                    MediaJobState.Cancelled=>(ShellEventOutcome.Cancelled,"cancelled"),
                    _ when !string.IsNullOrWhiteSpace(job.Message)=>(ShellEventOutcome.Attention,"needs attention"),
                    _=>(ShellEventOutcome.Succeeded,"completed")
                };
                Add(ShellEventSource.Job,outcome,$"{job.Kind} {verb}: {job.DestinationLabel??job.Name}",job.Message,ShellActivityTarget.Jobs);
            }
            // Dismissed or evicted queue entries never return, so this stays queue-bounded.
            observedJobs=terminal;
        }
    }
    internal void ObserveStorage(ShellVolumeCapacity? volume)
    {
        // An unavailable measurement is neither a warning nor a recovery.
        if(volume==null||volume.TotalBytes<=0||volume.FreeBytes<0||volume.FreeBytes>volume.TotalBytes)return;
        lock(gate)
        {
            if(lowVolume!=null&&(lowVolume!=volume.Identity||volume.FreeFraction>=RearmFraction))lowVolume=null;
            if(volume.FreeFraction>=LowFraction)return;
            int bucket=(int)Math.Floor(volume.FreeFraction*100);
            if(lowVolume!=null&&bucket>=lowBucket)return;
            lowVolume=volume.Identity;lowBucket=bucket;
            Add(ShellEventSource.Storage,ShellEventOutcome.Notice,$"Low space on {volume.Root}",$"{volume.FreeFraction:P1} free",ShellActivityTarget.Storage);
        }
    }
    internal void ObserveUpdate(string? version,string? error)
    {
        lock(gate)
        {
            if(version!=null&&version!=updateVersion)
            {
                updateVersion=version;
                Add(ShellEventSource.Update,ShellEventOutcome.Notice,$"Update {version} available",null,ShellActivityTarget.Updates);
            }
            if(error!=null&&error!=updateError)
                Add(ShellEventSource.Update,ShellEventOutcome.Failed,"Update check failed",error,ShellActivityTarget.Updates);
            updateError=error;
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
    private void Add(ShellEventSource source,ShellEventOutcome outcome,string title,string? detail,ShellActivityTarget target)
    {
        entries.Add(new(++nextId,source,outcome,Clip(title)!,Clip(detail),clock?.Invoke()??DateTimeOffset.Now,target));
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
        StyleJobProgress(titleJobsProgress,12);
        body.Children.Add(titleJobsLabel);body.Children.Add(titleJobsProgress);
        activityMore=T("",11,"Fg3",true);activityMore.Margin=new Thickness(7,0,0,0);body.Children.Add(activityMore);titleJobsButton.Content=body;
        grid.Children.Add(titleJobsButton);
        activityPanel=new NativeActivityPanel(ShellActivityHistory.Current,NavigateActivity,CloseActivityHistory,
            ()=>{if(titleActivityStarted)UpdateTitleActivity();});
        activityPopup=new Popup{PlacementTarget=titleJobsButton,Placement=PlacementMode.Bottom,
            Child=activityPanel,AllowsTransparency=true,StaysOpen=true,PopupAnimation=PopupAnimation.None};
        titleJobsButton.PreviewMouseRightButtonUp+=(_,e)=>{e.Handled=true;OpenActivityHistory();};
        titleJobsButton.PreviewKeyDown+=(_,e)=>
        {
            if(e.Key==Key.Apps||(e.Key==Key.F10&&Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)))
            {e.Handled=true;OpenActivityHistory();}
        };
        PreviewMouseDown+=(_,e)=>
        {
            if(activityPopup?.IsOpen==true&&titleJobsButton?.IsMouseOver!=true&&activityPanel?.IsMouseOver!=true)
                CloseActivityHistory(restoreFocus:false);
        };
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape&&activityPopup?.IsOpen==true){e.Handled=true;CloseActivityHistory();}};
        Deactivated+=(_,_)=>CloseActivityHistory(restoreFocus:false);
        LocationChanged+=(_,_)=>CloseActivityHistory(restoreFocus:false);
        SizeChanged+=(_,_)=>CloseActivityHistory(restoreFocus:false);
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
        titleJobsLabel.MaxWidth=Math.Max(0,next-116);
        titleJobsLabel.Visibility=next==44?Visibility.Collapsed:Visibility.Visible;
        activityMore.Visibility=next==44?Visibility.Collapsed:Visibility.Visible;
        if(next==44&&titleJobsProgress!=null)titleJobsProgress.Visibility=Visibility.Collapsed;
    }
    private void OpenActivityTarget()
    {
        if(activityPopup?.IsOpen==true){CloseActivityHistory();return;}
        if(activityTarget==ShellActivityTarget.None)OpenActivityHistory();
        else NavigateActivity(activityTarget);
    }
    private void OpenActivityHistory()
    {
        if(activityPopup==null||activityPanel==null||closed)return;
        if(activityPopup.IsOpen){CloseActivityHistory();return;}
        activityPanel.Refresh();activityPopup.IsOpen=true;
        activityPanel.FocusFilter();
    }
    private void CloseActivityHistory()=>CloseActivityHistory(restoreFocus:true);
    private void CloseActivityHistory(bool restoreFocus)
    {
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
        if(!active||LayoutMotion.ReducedMotion)railJobRing.BeginAnimation(OpacityProperty,null);
        else if(!railJobRing.HasAnimatedProperties)
            railJobRing.BeginAnimation(OpacityProperty,new DoubleAnimation(1,.72,TimeSpan.FromSeconds(1.2))
                {AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever});
        if(railJobRing.RenderTransform is RotateTransform rotation)
        {
            if(!active||activity.KnownProgress.HasValue||LayoutMotion.ReducedMotion)rotation.BeginAnimation(RotateTransform.AngleProperty,null);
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
        if(LiveRecorderAllowed){history.Attach(Recorder.Instance);history.ObserveSave(Recorder.Instance.SaveActivity);}
        history.ObserveJobs(jobs);
        history.ObserveStorage(storage.Value?.Volume);
        if(updates)history.ObserveUpdate(release?.Version.ToString(),Updater.LastError);
        if(activityPopup?.IsOpen==true)activityPanel?.Refresh();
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
        var indexing=session.IndexActivity.Current;
        if(indexing!=null)items.Add((indexing.Label,"refresh","Fg1",ShellActivityTarget.Library));
        if(activity.LowSpace is {ShowAlert:true} spaceWarning)items.Add(($"Low space {spaceWarning.Volume.Root} {spaceWarning.Volume.FreeFraction:P1} free","drive","Warn",ShellActivityTarget.Storage));
        if(activity.UpdateVersion is {} update)items.Add(($"Update {update} available","refresh","AccentFg",ShellActivityTarget.Updates));
        if(items.Count==0)
        {
            titleJobsProgress.IsIndeterminate=false;titleJobsProgress.Value=0;titleJobsProgress.Visibility=Visibility.Collapsed;
            activityTarget=ShellActivityTarget.None;
            int recent=history.Snapshot().Length;
            titleJobsButton.Visibility=recent==0&&activityPopup?.IsOpen!=true?Visibility.Hidden:Visibility.Visible;
            if(recent==0&&activityPopup?.IsOpen!=true)return;
            titleJobsLabel.Text="Recent activity";Res(titleJobsLabel,TextBlock.ForegroundProperty,"Fg2");
            SetActivityIcon("info","Fg3");activityMore.Text=recent.ToString();
            titleJobsButton.ToolTip=$"{recent} recent events";Auto(titleJobsButton,"TitleJobs",$"Recent activity, {recent} events");
            return;
        }
        titleJobsButton.Visibility=Visibility.Visible;
        var first=items[0];activityTarget=first.Target;
        titleJobsLabel.Text=first.Text;Res(titleJobsLabel,TextBlock.ForegroundProperty,first.Ink);
        SetActivityIcon(first.Icon,first.Ink);
        activityMore.Text=items.Count>1?$"+{items.Count-1}":"";
        bool indexingFirst=first.Target==ShellActivityTarget.Library&&indexing!=null;
        bool running=indexingFirst||first.Target==ShellActivityTarget.Jobs&&failures==0&&activity.Active>0;
        double? progress=indexingFirst?indexing!.Fraction:activity.KnownProgress;
        titleJobsProgress.Visibility=running&&activityWidth!=44?Visibility.Visible:Visibility.Collapsed;
        titleJobsProgress.Value=progress.GetValueOrDefault();
        titleJobsProgress.IsIndeterminate=running&&!progress.HasValue&&!LayoutMotion.ReducedMotion;
        titleJobsButton.ToolTip=string.Join(" - ",items.Select(x=>x.Text));Auto(titleJobsButton,"TitleJobs",first.Text);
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
        bool indeterminate=view.Working&&!view.Fraction.HasValue&&!LayoutMotion.ReducedMotion&&IsLoaded;
        titleJobsProgress.Value=view.Fraction.GetValueOrDefault();
        titleJobsProgress.IsIndeterminate=indeterminate;
        titleJobsProgress.Visibility=activityWidth!=44&&(indeterminate||view.Fraction.HasValue)?Visibility.Visible:Visibility.Collapsed;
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
