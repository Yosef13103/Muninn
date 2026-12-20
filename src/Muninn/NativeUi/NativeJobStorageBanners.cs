using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using Muninn.Library;
using Muninn.Media;
using Muninn.Shell;
using Muninn.Recording;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;
using Popup = System.Windows.Controls.Primitives.Popup;

namespace Muninn.NativeUi;

internal sealed record JobStorageNotice(string Key, BannerKind Kind, string Title, string Detail,
    ShellActivityTarget Target, Guid? JobId = null, double? Fraction = null, bool Working = false,
    bool Retry = false, bool Reveal = false)
{
    internal bool Important => Kind is BannerKind.ProposedJobFailed or BannerKind.JobAttention or BannerKind.CriticalSpace;
    internal static JobStorageNotice Active(MediaJobView job)
    {
        string phase = job.State.ToString();
        double? fraction = job.State is MediaJobState.Running or MediaJobState.Retrying &&
            job.Progress is double p && double.IsFinite(p) && p >= 0 && p <= 1 ? p : null;
        return new("job:"+job.Id, BannerKind.JobProgress, job.Kind+" "+phase.ToLowerInvariant(),
            job.DestinationLabel ?? job.Name, ShellActivityTarget.Jobs, job.Id, fraction, true);
    }
    internal static JobStorageNotice FromEvent(ShellEvent e, IReadOnlyList<MediaJobView> jobs)
    {
        var job = jobs.FirstOrDefault(j=>j.Id==e.JobId);
        return new("event:"+e.Id, e.Banner ?? BannerKind.JobAttention, e.Title,
            e.Detail ?? (e.Outcome==ShellEventOutcome.Succeeded ? "Job finished." :
            e.Outcome==ShellEventOutcome.Cancelled ? "Job cancelled; no successful output reported." : "Open Jobs for details."),
            e.Target,e.JobId,Retry:job?.CanRetry==true && job.State==MediaJobState.Failed,
            Reveal:job?.CanReveal==true && e.Outcome==ShellEventOutcome.Succeeded);
    }
    internal bool Enabled(ClipEventOptions options) => Kind switch
    {
        BannerKind.JobProgress => options.JobProgress,
        BannerKind.ProposedJobDone or BannerKind.JobCancelled => options.JobCompletion,
        BannerKind.ProposedJobFailed or BannerKind.JobAttention => options.JobFailure,
        _ => options.StorageWarnings
    };
}

// A low-space episode is rearmed only after actual recovery or a different volume.
// Quota-limited available bytes, not merely physical free bytes, govern the warning.
internal sealed class StorageNoticeTracker
{
    private string? volume;
    private int severity;
    internal JobStorageNotice? Current {get;private set;}
    internal JobStorageNotice? Observe(ShellVolumeCapacity? sample)
    {
        if(sample==null || sample.TotalBytes<=0 || sample.AvailableBytes<0 ||
            sample.AvailableBytes>sample.TotalBytes){Current=null;return null;}
        double fraction=(double)sample.AvailableBytes/sample.TotalBytes;
        if(volume!=sample.Identity){volume=sample.Identity;severity=0;}
        if(fraction>=.06){severity=0;Current=null;return null;}
        int next=sample.AvailableBytes==0?3:fraction<.01?2:fraction<.05?1:0;
        if(next==0){Current=null;return null;}
        string title=next==3?"No write space available":next==2?"Critical storage space":"Low storage space";
        string detail=next==3?$"{sample.Root}: no available space for new writes. Saving clips or exports may fail.":
            $"{sample.Root}: {fraction:P1} available to Muninn. Free space to avoid failed saves or exports.";
        Current=new("storage",next>=2?BannerKind.CriticalSpace:BannerKind.ProposedLowSpace,title,detail,ShellActivityTarget.Storage);
        if(next<=severity)return null;
        severity=next;return Current;
    }
}

// Session-scoped delivery. History is independent: dismissing a banner never cancels
// work or removes a file. Only time actually visible counts toward readable dwell.
internal sealed class JobStorageBannerDelivery
{
    private readonly HashSet<string> seen=[];
    private JobStorageNotice? current;
    private long elapsed, last;
    private bool wasVisible;
    internal void Pause()=>wasVisible=false;
    internal void Dismiss()
    {
        if(current!=null)seen.Add(current.Key);
        current=null;elapsed=0;wasVisible=false;
    }
    internal JobStorageNotice? Update(IReadOnlyList<MediaJobView> jobs, IReadOnlyList<ShellEvent> history,
        ClipEventOptions options,bool enabled,bool visible,long now,JobStorageNotice? storage=null)
    {
        var notices=history.Where(e=>e.Source==ShellEventSource.Job&&e.Banner.HasValue).Reverse().Select(e=>JobStorageNotice.FromEvent(e,jobs))
            .Concat(jobs.Where(j=>j.Active).Select(JobStorageNotice.Active)).ToList();
        if(storage!=null)notices.Add(storage);
        seen.RemoveWhere(key=>!notices.Any(n=>n.Key==key)&&!history.Any(e=>"event:"+e.Id==key));
        foreach(var n in notices)if(!enabled||!n.Enabled(options))seen.Add(n.Key);
        var eligible=notices.Where(n=>!seen.Contains(n.Key)).ToArray();
        if(current!=null)
        {
            current=eligible.FirstOrDefault(n=>n.Key==current.Key);
            if(current==null)elapsed=0;
        }
        if(!visible){Pause();return null;}
        if(wasVisible)elapsed+=Math.Clamp(now-last,0,1500);
        last=now;wasVisible=true;
        var next=eligible.Where(n=>!n.Working).OrderByDescending(n=>n.Important).FirstOrDefault();
        if(current is {Working:true} && next!=null){current=null;elapsed=0;}
        if(current is {Working:false} && elapsed >= (current.Important?12000:8000) &&
            (!current.Important || eligible.Any(n=>n.Key!=current.Key&&!n.Working)))
        {
            seen.Add(current.Key);current=null;elapsed=0;
            next=eligible.Where(n=>!n.Working&&!seen.Contains(n.Key)).OrderByDescending(n=>n.Important).FirstOrDefault();
        }
        current??=next??eligible.FirstOrDefault(n=>!seen.Contains(n.Key));
        return current;
    }
}

// One flat, full-width notification surface for every activity row: live job progress, completed jobs,
// storage warnings and plain events all share it. No drop shadow and no fixed narrow width, so a finished
// export never sits as a floating card above a differently styled replacement notice.
internal static class ActivityRowSurface
{
    internal static Border Apply(Border surface,string ink)
    {
        surface.CornerRadius=new CornerRadius(8);surface.BorderThickness=new Thickness(1);
        surface.Padding=new Thickness(10,8,10,8);surface.Margin=new Thickness(0,0,0,6);
        surface.HorizontalAlignment=HorizontalAlignment.Stretch;
        surface.SetResourceReference(Border.BackgroundProperty,"Panel");
        surface.SetResourceReference(Border.BorderBrushProperty,ink is "Err" or "Warn"?ink:"Line");
        return surface;
    }
    internal static (string Glyph,string Ink) Look(BannerKind kind)=>kind switch
    {
        BannerKind.ProposedJobDone=>("check","Ok"),
        BannerKind.ProposedJobFailed or BannerKind.CriticalSpace=>("warn","Err"),
        BannerKind.ProposedLowSpace or BannerKind.JobAttention=>("warn","Warn"),
        BannerKind.JobCancelled=>("info","Fg2"),
        BannerKind.JobProgress=>("export","AccentFg"),
        _=>("info","AccentFg")
    };
    internal static VIcon Icon(string glyph,string ink)
    {
        var icon=new VIcon(glyph,15){VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(1,2,9,0)};
        icon.SetResourceReference(VIcon.InkProperty,ink);DockPanel.SetDock(icon,Dock.Left);return icon;
    }
    internal static TextBlock Text(string text,double size,string ink,bool semi=false)
    {
        var block=new TextBlock{Text=text,FontSize=size,TextWrapping=TextWrapping.Wrap,FontWeight=semi?FontWeights.SemiBold:FontWeights.Normal};
        block.SetResourceReference(TextBlock.ForegroundProperty,ink);return block;
    }
}

internal sealed class JobStorageBannerCard : Border
{
    private readonly TextBlock? percent;
    private readonly System.Windows.Controls.ProgressBar? progress;
    private readonly TextBlock status;
    internal JobStorageBannerCard(JobStorageNotice notice,Func<string,string?>? action=null)
    {
        var (glyph,ink)=ActivityRowSurface.Look(notice.Kind);
        ActivityRowSurface.Apply(this,notice.Important?ink:"Line");
        var row=new DockPanel{LastChildFill=true};
        row.Children.Add(ActivityRowSurface.Icon(glyph,ink));
        var words=new StackPanel();row.Children.Add(words);
        Child=row;
        words.Children.Add(ActivityRowSurface.Text(notice.Title,13,"Fg1",true));
        var detail=ActivityRowSurface.Text(notice.Detail,12,"Fg2");detail.Margin=new Thickness(0,3,0,0);words.Children.Add(detail);
        AutomationProperties.SetAutomationId(this,"JobStorageBanner:"+notice.Kind);
        AutomationProperties.SetName(this,notice.Title);
        AutomationProperties.SetLiveSetting(this,notice.Important?AutomationLiveSetting.Assertive:AutomationLiveSetting.Polite);
        if(notice.Working)
        {
            percent=new TextBlock{FontSize=11,Margin=new Thickness(0,5,0,3)};
            percent.SetResourceReference(TextBlock.ForegroundProperty,"Fg2");
            progress=new System.Windows.Controls.ProgressBar{Height=4,Maximum=1};
            AutomationProperties.SetAutomationId(progress,"JobStorageProgress:"+notice.Key);
            AutomationProperties.SetName(progress,notice.Title+" progress");
            NativeWindow.StyleJobProgress(progress);
            words.Children.Add(percent);words.Children.Add(progress);
            UpdateProgress(notice);
        }
        var buttons=new WrapPanel{Margin=new Thickness(0,7,0,0)};
        status=new TextBlock{FontSize=11,TextWrapping=TextWrapping.Wrap,Visibility=Visibility.Collapsed};
        status.SetResourceReference(TextBlock.ForegroundProperty,"Fg2");
        void Add(string label,string key)
        {
            var button=new Button{Content=label,Padding=new Thickness(7,3,7,3),Margin=new Thickness(0,0,5,3),IsEnabled=action!=null};
            button.SetResourceReference(FrameworkElement.StyleProperty,"StandardButton");
            if(action==null)AutomationProperties.SetHelpText(button,"Example only; no action is performed.");
            AutomationProperties.SetAutomationId(button,"JobStorage:"+notice.Kind+":"+key);
            button.Click+=(_,_)=>
            {
                status.Text=action?.Invoke(key)??"";
                status.Visibility=string.IsNullOrWhiteSpace(status.Text)?Visibility.Collapsed:Visibility.Visible;
            };
            buttons.Children.Add(button);
        }
        Add(notice.Target switch {ShellActivityTarget.Storage=>"Storage settings",ShellActivityTarget.Recording=>"Recording settings",_=>"Open Jobs"},"open");
        if(notice.Retry)Add("Retry","retry");
        if(notice.Reveal)Add("Reveal output","reveal");
        Add("Dismiss","dismiss");
        words.Children.Add(buttons);words.Children.Add(status);
    }
    internal void UpdateProgress(JobStorageNotice notice)
    {
        if(progress==null||percent==null)return;
        progress.Value=notice.Fraction??0;
        progress.IsIndeterminate=!notice.Fraction.HasValue;
        percent.Text=notice.Fraction is double p?$"{p:P0}":"Progress not yet known";
    }
}

public partial class NativeWindow
{
    private Guid? bannerJobToOpen;
    private void CloseJobStorageBanner() { }
    private void UpdateJobStorageBanner(MediaJobView[] jobs)
    {
        // No automatic window or popup delivery. The user owns panel visibility.
        if(activityPopup?.IsOpen==true)activityPanel?.SetJobs(jobs);
    }
    private string? JobStorageAction(JobStorageNotice notice,string key)
    {
        if(key=="dismiss"){ShellActivityHistory.Current.Delivery.Dismiss();CloseJobStorageBanner();return null;}
        if(closed||modalDepth!=0)return "Finish the current dialog first.";
        if(key=="open")
        {
            if(!CanNavigateWorkspace(notice.Target==ShellActivityTarget.Jobs?"Jobs":"Settings"))
                return "Finish the current operation first.";
            ShellActivityHistory.Current.Delivery.Dismiss();CloseJobStorageBanner();
            if(notice.Target==ShellActivityTarget.Jobs)bannerJobToOpen=notice.JobId;
            NavigateActivity(notice.Target);return null;
        }
        if(notice.JobId is not Guid id)return "Job is no longer available.";
        try
        {
            var job=MediaJobs.Current.Snapshot().FirstOrDefault(j=>j.Id==id);
            if(key=="retry")
            {
                if(libraryMutation||session.MutationActive)return "Wait for the library operation to finish.";
                if(job?.CanRetry!=true||job.State!=MediaJobState.Failed)return "This job cannot be retried.";
                if(MediaJobs.Current.Retry(id)==null)return "This job cannot be retried.";
                ShellActivityHistory.Current.Delivery.Dismiss();CloseJobStorageBanner();return null;
            }
            if(key=="reveal")
            {
                if(NativePreviewGate.Protected)return "Opening Explorer is disabled in protected preview.";
                return job?.CanReveal==true && job.State==MediaJobState.Completed && MediaJobs.Current.RevealOutput(id)
                    ? null : "The verified output is no longer available.";
            }
        }
        catch(Exception ex){return ex.Message;}
        return null;
    }
}
