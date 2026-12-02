using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace QuickClip.NativeUi;

// Filter controls remain mounted for the entire popup lifetime.
internal sealed class NativeActivityPanel : Border
{
    private readonly ShellActivityHistory history;
    private readonly Action<ShellActivityTarget> navigate;
    private readonly Action close, changed;
    private readonly Dictionary<ShellEventFilter, Button> filters = [];
    private readonly StackPanel feed = new();
    private readonly ScrollViewer scroll;
    private readonly Button dismiss;
    private ShellEvent[]? rendered;
    private ShellEventFilter renderedFilter;
    internal ShellEventFilter Filter { get; private set; }
    internal IReadOnlyDictionary<ShellEventFilter,Button> Filters => filters;
    internal StackPanel Feed => feed;
    internal Button DismissMatching => dismiss;

    internal NativeActivityPanel(ShellActivityHistory history, Action<ShellActivityTarget> navigate,
        Action close, Action changed)
    {
        this.history=history;this.navigate=navigate;this.close=close;this.changed=changed;
        Width=390;MaxWidth=420;Padding=new Thickness(12);CornerRadius=new CornerRadius(12);
        BorderThickness=new Thickness(1);
        SetResourceReference(BackgroundProperty,"Raised");SetResourceReference(BorderBrushProperty,"Line");
        Auto(this,"ActivityHistory","Recent activity");
        var layout=new DockPanel{LastChildFill=true};
        var top=new StackPanel();
        DockPanel.SetDock(top,Dock.Top);layout.Children.Add(top);
        var header=new DockPanel{LastChildFill=true};
        var done=ActionButton("Close","ActivityClose",()=>close(),26);
        DockPanel.SetDock(done,Dock.Right);header.Children.Add(done);
        header.Children.Add(Label("Recent activity",15,"Fg1",true));top.Children.Add(header);
        var chips=new WrapPanel{Margin=new Thickness(0,9,0,10)};
        foreach(var filter in Enum.GetValues<ShellEventFilter>())
        {
            var chip=ActionButton("", "ActivityFilter"+filter, ()=>Select(filter),28);
            chip.Margin=new Thickness(0,0,5,5);
            chip.SetResourceReference(Control.TemplateProperty,"ButtonTemplateR12");
            filters.Add(filter,chip);chips.Children.Add(chip);
        }
        top.Children.Add(chips);top.Children.Add(Rule());
        dismiss=ActionButton("Dismiss all","ActivityDismissAll",()=>
        {
            history.DismissAll(Filter);Refresh();changed();FocusFilter();
        },30);
        dismiss.HorizontalAlignment=HorizontalAlignment.Stretch;dismiss.Margin=new Thickness(0,10,0,0);
        DockPanel.SetDock(dismiss,Dock.Bottom);layout.Children.Add(dismiss);
        scroll=new ScrollViewer{Content=feed,MaxHeight=340,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false,CanContentScroll=false};
        Auto(scroll,"ActivityFeed","Recent activity feed");layout.Children.Add(scroll);
        Child=layout;
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;close();}};
        Refresh();
    }

    internal void Select(ShellEventFilter filter)
    {
        if(Filter==filter)return;
        Filter=filter;Refresh();scroll.ScrollToTop();
    }
    internal void FocusFilter()=>filters[Filter].Focus();
    internal void Refresh()
    {
        var all=history.Snapshot();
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
        if(rendered!=null&&renderedFilter==Filter&&rendered.SequenceEqual(shown))return;
        rendered=shown;renderedFilter=Filter;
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
        var (glyph,ink)=entry.Outcome switch
        {
            ShellEventOutcome.Failed=>("warn","Err"),ShellEventOutcome.Attention=>("warn","Warn"),
            ShellEventOutcome.Succeeded=>("check","Ok"),_=>("info","Fg3")
        };
        var row=new DockPanel{LastChildFill=true,Margin=new Thickness(0,8,0,0)};
        var icon=new VIcon(glyph,15){VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(1,2,8,0)};
        icon.SetResourceReference(VIcon.InkProperty,ink);DockPanel.SetDock(icon,Dock.Left);row.Children.Add(icon);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Top};
        if(entry.Target!=ShellActivityTarget.None)
            actions.Children.Add(ActionButton("Open","ActivityOpen"+entry.Id,()=>{close();navigate(entry.Target);},25));
        var remove=ActionButton("Dismiss","ActivityDismiss"+entry.Id,()=>
        {
            history.Dismiss(entry.Id);Refresh();changed();FocusFilter();
        },25);
        remove.Margin=new Thickness(4,0,0,0);actions.Children.Add(remove);
        DockPanel.SetDock(actions,Dock.Right);row.Children.Add(actions);
        var text=new StackPanel{Margin=new Thickness(0,0,8,0)};
        var title=Label(entry.Title,13,entry.NeedsAttention?ink:"Fg1",true);title.TextWrapping=TextWrapping.Wrap;
        text.Children.Add(title);
        if(!string.IsNullOrWhiteSpace(entry.Detail))
        {
            var detail=Label(entry.Detail,12,"Fg2");detail.TextWrapping=TextWrapping.Wrap;
            detail.Margin=new Thickness(0,3,0,0);text.Children.Add(detail);
        }
        text.Children.Add(Label(entry.At.ToLocalTime().ToString("t"),11,"Fg3"));
        row.Children.Add(text);
        var block=new StackPanel();block.Children.Add(row);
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
