using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.NativeUi;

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
    private ArchiveRetryState renderedRetry;
    private MediaJobView[] jobs = [];
    private readonly ToggleButton pin;
    internal bool IsPinned => pin.IsChecked == true;
    private readonly ScrollViewer scroll;
    private readonly Button dismiss; private readonly StackPanel updateState=new(); private readonly TextBlock updateText;
    private ShellEvent[]? rendered;
    private ShellEventFilter renderedFilter;
    internal ShellEventFilter Filter { get; private set; }
    internal IReadOnlyDictionary<ShellEventFilter,Button> Filters => filters;
    internal StackPanel Feed => feed;
    internal Button DismissMatching => dismiss;

    internal NativeActivityPanel(ShellActivityHistory history, Action<ShellActivityTarget> navigate,
        Action close, Action changed, Func<JobStorageNotice,string,string?>? jobAction=null,
        Func<ArchiveRetryState>? archiveState=null, Func<ArchiveRetryOutcome>? archiveRetry=null)
    {
        this.history=history;this.navigate=navigate;this.close=close;this.changed=changed;this.jobAction=jobAction;
        this.archiveState=archiveState;this.archiveRetry=archiveRetry;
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
        scroll=new ScrollViewer{Content=content,MaxHeight=420,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false,CanContentScroll=false};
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
    private (bool Enabled, QuickClip.Shell.ClipEventOptions Events)? renderedOptions;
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
            card.Margin=new Thickness(0,6,0,6);active[notice.Key]=(notice,card);activeCards.Children.Add(card);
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
        if(renderedOptions == options && rendered!=null&&renderedFilter==Filter&&renderedRetry==retry&&rendered.SequenceEqual(shown))return;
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
            card.Margin=new Thickness(0,6,0,6);
            Auto(card,"ActivityEvent"+entry.Id,entry.Title);
            return card;
        }
        var (glyph,ink)=entry.Outcome switch
        {
            ShellEventOutcome.Failed=>("warn","Err"),ShellEventOutcome.Attention=>("warn","Warn"),
            ShellEventOutcome.Succeeded=>("check","Ok"),_=>("info","Fg3")
        };
        var row=new DockPanel{LastChildFill=true,Margin=new Thickness(0,8,0,0)};
        var icon=new VIcon(glyph,15){VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(1,2,8,0)};
        icon.SetResourceReference(VIcon.InkProperty,ink);DockPanel.SetDock(icon,Dock.Left);row.Children.Add(icon);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        if(entry.Target!=ShellActivityTarget.None)
            actions.Children.Add(ActionButton(entry.Target==ShellActivityTarget.Storage?"Storage settings":entry.Target==ShellActivityTarget.Jobs?"Open Jobs":"Open","ActivityOpen"+entry.Id,()=>{close();navigate(entry.Target);},25));
        string? retryStatus=null;
        if(entry.ArchiveRetry)
        {
            if(renderedRetry==ArchiveRetryState.Retryable)
                actions.Children.Add(ActionButton("Retry now","ActivityRetry"+entry.Id,()=>
                {
                    // Honest and idempotent: the runtime starts at most one attempt and says when nothing is waiting.
                    archiveRetry?.Invoke();Refresh();changed();Reveal(entry.Id);
                },25));
            else retryStatus=renderedRetry==ArchiveRetryState.Running?"Checking pending Gallery transfers…":"No transfer is waiting to be retried.";
        }
        var remove=ActionButton("Dismiss","ActivityDismiss"+entry.Id,()=>
        {
            history.Dismiss(entry.Id);Refresh();changed();FocusFilter();
        },25);
        remove.Margin=new Thickness(4,0,0,0);actions.Children.Add(remove);

        var text=new StackPanel{Margin=new Thickness(0,0,8,0)};
        var title=Label(entry.Title,13,entry.NeedsAttention?ink:"Fg1",true);title.TextWrapping=TextWrapping.Wrap;
        text.Children.Add(title);
        if(!string.IsNullOrWhiteSpace(entry.Detail))
        {
            var detail=Label(entry.Detail,12,"Fg2");detail.TextWrapping=TextWrapping.Wrap;
            detail.Margin=new Thickness(0,3,0,0);text.Children.Add(detail);
        }
        if(retryStatus!=null)
        {
            var status=Label(retryStatus,12,"Fg2");status.TextWrapping=TextWrapping.Wrap;
            status.Margin=new Thickness(0,3,0,0);Auto(status,"ActivityRetryStatus"+entry.Id,retryStatus);text.Children.Add(status);
        }
        text.Children.Add(Label(entry.At.ToLocalTime().ToString("t"),11,"Fg3"));
        row.Children.Add(text);
        var block=new StackPanel();block.Children.Add(row);block.Children.Add(actions);
        var line=Rule();line.Margin=new Thickness(0,8,0,0);block.Children.Add(line);
        Auto(block,"ActivityEvent"+entry.Id,entry.Title+(entry.Detail==null?"":" - "+entry.Detail));
        return block;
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
