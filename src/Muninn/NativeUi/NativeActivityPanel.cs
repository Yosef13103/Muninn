using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using Muninn.Library;
using Muninn.Media;
using Muninn.Recording;
using Muninn.Shell;

namespace Muninn.NativeUi;

// Filter controls remain mounted for the entire popup lifetime.
internal sealed class NativeActivityPanel : Border
{
    private readonly ShellActivityHistory history;
    private readonly Action<ShellActivityTarget> navigate;
    private readonly Action close, changed;
    private readonly Dictionary<ShellEventFilter, Button> filters = [];
    private readonly StackPanel feed = new();
    private readonly StackPanel activeCards = new();
    private readonly Dictionary<string,(JobStorageNotice Notice,JobStorageBannerCard Card)> active = [];
    private readonly HashSet<string> dismissedActive = [];
    private readonly Func<JobStorageNotice,string,string?>? jobAction;
    private readonly Func<ArchiveRetryState>? archiveState;
    private readonly Func<ArchiveRetryOutcome>? archiveRetry;
    private readonly Action<Guid,string>? openPending;
    private ArchiveRetryState renderedRetry;
    private MediaJobView[] jobs = [];
    private readonly ToggleButton pin;
    internal bool IsPinned => pin.IsChecked == true;
    private readonly ScrollViewer scroll;
    private readonly Button dismiss; private readonly StackPanel updateState=new(); private readonly TextBlock updateText;
    private ShellEvent[]? rendered;
    private int renderedCopies;
    private PublishedClipCopies? Copies => ReferenceEquals(history, ShellActivityHistory.Current) ? App.Host?.Copies : null;
    private ShellEventFilter renderedFilter;
    internal ShellEventFilter Filter { get; private set; }
    internal IReadOnlyDictionary<ShellEventFilter,Button> Filters => filters;
    internal StackPanel Feed => feed;
    internal Button DismissMatching => dismiss;

    internal NativeActivityPanel(ShellActivityHistory history, Action<ShellActivityTarget> navigate,
        Action close, Action changed, Func<JobStorageNotice,string,string?>? jobAction=null,
        Func<ArchiveRetryState>? archiveState=null, Func<ArchiveRetryOutcome>? archiveRetry=null,
        Action<Guid,string>? openPending=null)
    {
        this.history=history;this.navigate=navigate;this.close=close;this.changed=changed;this.jobAction=jobAction;
        this.archiveState=archiveState;this.archiveRetry=archiveRetry;
        this.openPending=openPending;
        Width=340;MaxWidth=340;Padding=new Thickness(11);CornerRadius=new CornerRadius(14);
        BorderThickness=new Thickness(1);
        SetResourceReference(BackgroundProperty,"Raised");SetResourceReference(BorderBrushProperty,"Line");
        Auto(this,"ActivityHistory","Recent activity");
        var layout=new DockPanel{LastChildFill=true};
        var top=new StackPanel();
        DockPanel.SetDock(top,Dock.Top);layout.Children.Add(top);
        var header=new DockPanel{LastChildFill=true};
        var done=ActionButton("Close","ActivityClose",()=>close(),26);
        DockPanel.SetDock(done,Dock.Right);header.Children.Add(done);
        pin=new ToggleButton{Content="Pin",Height=26,Margin=new Thickness(0,0,5,0),Padding=new Thickness(8,0,8,0)};
        Auto(pin,"ActivityPin","Keep activity open");
        pin.Checked+=(_,_)=>{pin.Content="Pinned";AutomationProperties.SetItemStatus(pin,"Pinned");};
        pin.Unchecked+=(_,_)=>{pin.Content="Pin";AutomationProperties.SetItemStatus(pin,"Not pinned");};
        DockPanel.SetDock(pin,Dock.Right);header.Children.Add(pin);
        header.Children.Add(Label("Recent activity",15,"Fg1",true));top.Children.Add(header);
        var chips=new WrapPanel{Margin=new Thickness(0,9,0,10)};
        foreach(var filter in Enum.GetValues<ShellEventFilter>())
        {
            var chip=ActionButton("", "ActivityFilter"+filter, ()=>Select(filter),28);
            chip.Margin=new Thickness(0,0,5,5);
            chip.SetResourceReference(Control.TemplateProperty,"ButtonTemplateR12");
            filters.Add(filter,chip);chips.Children.Add(chip);
        }
        top.Children.Add(chips);updateText=Label("Update status unavailable",12,"Fg2");updateText.TextWrapping=TextWrapping.Wrap;updateState.Children.Add(updateText);updateState.Children.Add(ActionButton("Update settings","ActivityUpdateSettings",()=>{close();navigate(ShellActivityTarget.Updates);},28));updateState.Margin=new Thickness(0,0,0,8);top.Children.Add(updateState);top.Children.Add(Rule());
        dismiss=ActionButton("Dismiss all","ActivityDismissAll",()=>
        {
            history.DismissAll(Filter);Refresh();changed();FocusFilter();
        },30);
        dismiss.HorizontalAlignment=HorizontalAlignment.Stretch;dismiss.Margin=new Thickness(0,10,0,0);
        DockPanel.SetDock(dismiss,Dock.Bottom);layout.Children.Add(dismiss);
        var content=new StackPanel();content.Children.Add(activeCards);content.Children.Add(feed);
        scroll=NativeFocusRing.Scroller(content);
        scroll.MaxHeight=420+2*NativeFocusRing.Gutter;
        scroll.CanContentScroll=false;
        Auto(scroll,"ActivityFeed","Recent activity feed");layout.Children.Add(scroll);
        Child=layout;
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;close();}};
        Refresh();
    }

    // Keep the header/footer in the window and let the existing feed scroll in the remaining space.
    internal void ConstrainHeight(double available)
    {
        if(!double.IsFinite(available))return;
        double height=Math.Max(0,available);
        if(MaxHeight!=height)MaxHeight=height;
    }

    internal void Select(ShellEventFilter filter)
    {
        if(Filter==filter)return;
        Filter=filter;Refresh();scroll.ScrollToTop();
    }
    internal void FocusFilter()=>filters[Filter].Focus();
    internal void Reveal(long id)
    {
        var row=feed.Children.OfType<FrameworkElement>().FirstOrDefault(e=>AutomationProperties.GetAutomationId(e)=="ActivityEvent"+id);
        if(row==null){FocusFilter();return;}
        row.Focusable=true;row.Focus();row.BringIntoView();
    }
    internal static string FormatUpdateState(bool allowed,bool enabled,bool checking,string? version,string? error,bool checkedOnce)
        =>!allowed?"Updater unavailable in protected preview":!enabled?"Updates unavailable":checking?"Checking for updates...":error!=null?"Update check failed: "+error:version!=null?"Update "+version+" available":checkedOnce?"No update available":"Not checked yet";
    internal void SetUpdateState(bool allowed,bool enabled,bool checking,string? version,string? error,bool checkedOnce)
    {
        var text=FormatUpdateState(allowed,enabled,checking,version,error,checkedOnce);
        if(updateText.Text!=text)updateText.Text=text;
    }
    internal void SetJobs(MediaJobView[] current)
    {
        jobs=current;Refresh();
    }
    private (bool Enabled, Muninn.Shell.ClipEventOptions Events)? renderedOptions;
    private void RefreshActive()
    {
        var notices=jobs.Where(j=>j.Active).Select(JobStorageNotice.Active).ToList();
        if(history.ActiveStorage is {} storage)notices.Add(storage);
        notices.RemoveAll(n => !AppSettings.Current.ClipNotificationsEnabled || !n.Enabled(AppSettings.Current.ClipEvents));
        dismissedActive.RemoveWhere(key=>!notices.Any(n=>n.Key==key));
        var shown=notices.Where(n=>!dismissedActive.Contains(n.Key)&&
            (Filter==ShellEventFilter.All || (Filter==ShellEventFilter.Jobs&&n.Target==ShellActivityTarget.Jobs) ||
                (Filter==ShellEventFilter.Storage&&n.Target==ShellActivityTarget.Storage) ||
                (Filter==ShellEventFilter.Failures&&n.Important))).ToArray();
        foreach(var key in active.Keys.Where(key=>!shown.Any(n=>n.Key==key)).ToArray())
        {activeCards.Children.Remove(active[key].Card);active.Remove(key);}
        foreach(var notice in shown)
        {
            if(active.TryGetValue(notice.Key,out var entry)&& (entry.Notice with {Fraction=null})==(notice with {Fraction=null}))
            {entry.Card.UpdateProgress(notice);continue;}
            if(active.TryGetValue(notice.Key,out entry))activeCards.Children.Remove(entry.Card);
            var card=new JobStorageBannerCard(notice,key=>
            {
                if(key=="dismiss"){dismissedActive.Add(notice.Key);Refresh();return null;}
                return jobAction?.Invoke(notice,key);
            });
            active[notice.Key]=(notice,card);activeCards.Children.Add(card);
        }
    }
    internal void Refresh()
    {
        RefreshActive();
        updateState.Visibility=Filter==ShellEventFilter.Updates?Visibility.Visible:Visibility.Collapsed;var all=history.Snapshot();
        foreach(var (choice,chip) in filters)
        {
            bool selected=choice==Filter;
            string label=$"{choice} {all.Count(e=>ShellActivityHistory.Matches(e,choice))}";
            if(!Equals(chip.Content,label))chip.Content=label;
            chip.SetResourceReference(Control.BackgroundProperty,selected?"AccentTint":"Panel");
            chip.SetResourceReference(Control.BorderBrushProperty,selected?"AccentLine":"Line");
            chip.SetResourceReference(Control.ForegroundProperty,selected?"AccentFg":"Fg2");
            AutomationProperties.SetName(chip,label);
            AutomationProperties.SetItemStatus(chip,selected?"Selected":"Not selected");
        }
        var shown=all.Where(e=>ShellActivityHistory.Matches(e,Filter)).ToArray();
        dismiss.Content=Filter==ShellEventFilter.All?"Dismiss all":"Dismiss all matching";
        AutomationProperties.SetName(dismiss,(string)dismiss.Content);
        dismiss.IsEnabled=shown.Length>0;
        var retry=archiveState?.Invoke()??ArchiveRetryState.None;
        var options = (AppSettings.Current.ClipNotificationsEnabled, AppSettings.Current.ClipEvents);
        int version = Copies?.Version ?? 0;
        if(renderedCopies == version && renderedOptions == options && rendered!=null&&renderedFilter==Filter&&renderedRetry==retry&&rendered.SequenceEqual(shown))return;
        renderedCopies = version;
        renderedOptions = options;
        rendered=shown;renderedFilter=Filter;renderedRetry=retry;
        feed.Children.Clear();
        if(shown.Length==0)
        {
            var empty=Label("No recent activity in this category",13,"Fg3");
            empty.Margin=new Thickness(0,18,0,18);empty.TextWrapping=TextWrapping.Wrap;
            feed.Children.Add(empty);return;
        }
        foreach(var entry in shown)feed.Children.Add(Row(entry));
    }
    private FrameworkElement Row(ShellEvent entry)
    {
        if (entry.Banner.HasValue && AppSettings.Current.ClipNotificationsEnabled &&
            JobStorageNotice.FromEvent(entry,jobs) is { } notice && notice.Enabled(AppSettings.Current.ClipEvents))
        {
            var card=new JobStorageBannerCard(notice,key=>
            {
                if(key=="dismiss"){history.Dismiss(entry.Id);Refresh();changed();return null;}
                return jobAction?.Invoke(notice,key);
            });
            Auto(card,"ActivityEvent"+entry.Id,entry.Title);
            return card;
        }
        var (glyph,ink)=entry.Pinned?("refresh","AccentFg"):entry.Outcome switch
        {
            ShellEventOutcome.Failed=>("warn","Err"),ShellEventOutcome.Attention=>("warn","Warn"),
            ShellEventOutcome.Succeeded=>("check","Ok"),_=>("info","Fg3")
        };
        var surface=ActivityRowSurface.Apply(new Border(),entry.NeedsAttention?ink:"Line");
        var row=new DockPanel{LastChildFill=true};
        row.Children.Add(ActivityRowSurface.Icon(glyph,ink));
        var text=new StackPanel();
        string heading=entry.Count>1?$"{entry.Title} ×{entry.Count}":entry.Title;
        text.Children.Add(ActivityRowSurface.Text(heading,13,entry.NeedsAttention?ink:"Fg1",true));
        if(!string.IsNullOrWhiteSpace(entry.Detail))
        {
            var detail=ActivityRowSurface.Text(entry.Detail,12,"Fg2");
            detail.Margin=new Thickness(0,3,0,0);text.Children.Add(detail);
        }
        string? retryStatus=null;
        var actions=new WrapPanel{Margin=new Thickness(0,7,0,0)};
        void Action(string label,string id,Action click,bool primary=false)
        {
            var button=ActionButton(label,id,click,25);button.Margin=new Thickness(0,0,5,3);
            if(primary)button.SetResourceReference(StyleProperty,"PrimaryButton");
            actions.Children.Add(button);
        }
        if(entry.ArchivePending && entry.JobId is Guid pendingId && openPending != null)
        {
            Action(UiText.Get("transfer.watch"),"ActivityWatch"+entry.Id,()=>{close();openPending(pendingId,"Watch");});
            Action(UiText.Get("transfer.edit"),"ActivityEdit"+entry.Id,()=>{close();openPending(pendingId,"Quick Edit");});
        }
        if(entry.Target!=ShellActivityTarget.None)
            Action(entry.Pinned?"Open update settings":entry.Target==ShellActivityTarget.Storage?"Storage settings":entry.Target==ShellActivityTarget.Jobs?"Open Jobs":entry.Target==ShellActivityTarget.ReleaseNotes?"See what's new":"Open",
                "ActivityOpen"+entry.Id,()=>{close();navigate(entry.Target);},entry.Pinned);
        if (Copies is { } copies && copies.Find(entry.Id) is { } publication)
            actions.Children.Add(CopyButton(publication, source =>
                _ = copies.CopyAsync(publication, PublishedClipCopies.Profile(AppSettings.Current))));
        if(entry.ArchiveRetry)
        {
            if(renderedRetry==ArchiveRetryState.Retryable)
                Action("Retry now","ActivityRetry"+entry.Id,()=>
                {
                    // Honest and idempotent: the runtime starts at most one attempt and says when nothing is waiting.
                    archiveRetry?.Invoke();Refresh();changed();Reveal(entry.Id);
                });
            else retryStatus=renderedRetry==ArchiveRetryState.Running?"Checking pending Gallery transfers…":"No transfer is waiting to be retried.";
        }
        // Pending update availability is resolved by the updater, never dismissed from history.
        if(!entry.Pinned)
            Action("Dismiss","ActivityDismiss"+entry.Id,()=>{history.Dismiss(entry.Id);Refresh();changed();FocusFilter();});
        if(retryStatus!=null)
        {
            var status=ActivityRowSurface.Text(retryStatus,12,"Fg2");
            status.Margin=new Thickness(0,3,0,0);Auto(status,"ActivityRetryStatus"+entry.Id,retryStatus);text.Children.Add(status);
        }
        text.Children.Add(Label(entry.At.ToLocalTime().ToString("t"),11,"Fg3"));
        text.Children.Add(actions);
        row.Children.Add(text);surface.Child=row;
        Auto(surface,"ActivityEvent"+entry.Id,entry.Title+(entry.Detail==null?"":" - "+entry.Detail));
        if(entry.Pinned&&entry.Target!=ShellActivityTarget.None)
        {
            // The whole availability row leads straight to the update control.
            surface.Cursor=Cursors.Hand;surface.Focusable=true;
            surface.MouseLeftButtonUp+=(_,e)=>{if(e.OriginalSource is not Button&&!IsInsideButton(e.OriginalSource)){close();navigate(entry.Target);}};
            surface.KeyDown+=(_,e)=>{if(e.Key is Key.Enter or Key.Space){e.Handled=true;close();navigate(entry.Target);}};
        }
        return surface;
    }
    private static bool IsInsideButton(object? source)
    {
        for(var node=source as DependencyObject;node!=null;node=node is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D?System.Windows.Media.VisualTreeHelper.GetParent(node):LogicalTreeHelper.GetParent(node))
            if(node is Button)return true;
        return false;
    }
    private static TextBlock Label(string text,double size,string ink,bool semi=false)
    {
        var t=new TextBlock{Text=text,FontSize=size,FontWeight=semi?FontWeights.SemiBold:FontWeights.Normal,
            VerticalAlignment=VerticalAlignment.Center};
        t.SetResourceReference(TextBlock.ForegroundProperty,ink);return t;
    }
    private static Border Rule()
    {
        var line=new Border{Height=1};line.SetResourceReference(BackgroundProperty,"Line");return line;
    }
    internal static Button CopyButton(PublishedClipCopies.Entry publication, Action<MediaSource> copy)
    {
        var source = publication.CopySource;
        var button = ActionButton(CopyText.Get("Copy"), "ActivityCopy" + publication.Id,
            () => { if (source != null) copy(source); }, 25);
        button.IsEnabled = source != null;
        button.Margin = new Thickness(0, 0, 5, 3);
        return button;
    }

    private static Button ActionButton(string label,string id,Action action,double height)
    {
        var b=new Button{Content=label,Height=height,MinHeight=0,MinWidth=0,
            Padding=new Thickness(8,0,8,0),FontSize=12,VerticalContentAlignment=VerticalAlignment.Center,
            HorizontalContentAlignment=HorizontalAlignment.Center};
        b.SetResourceReference(StyleProperty,"StandardButton");
        b.Click+=(_,_)=>action();Auto(b,id,label);return b;
    }
    private static void Auto(DependencyObject e,string id,string label)
    {AutomationProperties.SetAutomationId(e,id);AutomationProperties.SetName(e,label);}
}
