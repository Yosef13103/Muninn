using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Muninn.NativeUi;

/// <summary>Pure layout rules for the editor workspace (divider bounds, mixer paging, zoom anchoring).</summary>
internal static class EditorLayoutMath
{
    /// <summary>Smallest stage (video) height the timeline divider may leave.</summary>
    internal const double MinStage=180;
    /// <summary>Smallest Advanced timeline card height (ruler, header and one compressed stem).</summary>
    internal const double MinTimeline=150;
    internal const double MinInspector=260,MaxInspector=520,MinPreviewBesideInspector=360;

    /// <summary>Original TimelineState.ClampEditorHeight, with the native stage minimum.</summary>
    internal static double ClampTimeline(double available,double requested,double minimumHeight=MinTimeline)
    {
        if(!double.IsFinite(available)||available<=0)return minimumHeight;
        double minimum=Math.Min(available,minimumHeight);
        double maximum=Math.Max(minimum,available-MinStage);
        return Math.Clamp(double.IsFinite(requested)?requested:minimum,minimum,maximum);
    }
    internal static double ClampInspector(double total,double requested)
    {
        double maximum=Math.Max(MinInspector,Math.Min(MaxInspector,total-MinPreviewBesideInspector));
        return Math.Clamp(double.IsFinite(requested)?requested:MinInspector,MinInspector,maximum);
    }
    /// <summary>
    /// Mixer window: how many whole groups starting at <paramref name="first"/> fit in <paramref name="available"/>.
    /// Always at least one so every track stays reachable.
    /// </summary>
    internal static int Capacity(IReadOnlyList<double> widths,int first,double available)
    {
        if(widths.Count==0)return 0;first=Math.Clamp(first,0,widths.Count-1);
        double used=0;int n=0;
        for(int i=first;i<widths.Count;i++){if(n>0&&used+widths[i]>available+.5)break;used+=widths[i];n++;}
        return Math.Max(1,n);
    }
    /// <summary>First index of the last full window, so paging never ends on a partly empty strip.</summary>
    internal static int LastFirst(IReadOnlyList<double> widths,double available)
    {
        if(widths.Count==0)return 0;double used=0;int first=widths.Count;
        for(int i=widths.Count-1;i>=0;i--){if(first<widths.Count&&used+widths[i]>available+.5)break;used+=widths[i];first=i;}
        return Math.Clamp(first,0,widths.Count-1);
    }
    /// <summary>First index of the window that ends right before <paramref name="first"/> (previous page).</summary>
    internal static int PreviousFirst(IReadOnlyList<double> widths,int first,double available)
    {
        if(first<=0)return 0;double used=0;int at=first;
        for(int i=first-1;i>=0;i--){if(at<first&&used+widths[i]>available+.5)break;used+=widths[i];at=i;}
        return at;
    }
    /// <summary>Timeline zoom anchor: the playhead when it is in view, otherwise the view centre.</summary>
    internal static double ZoomAnchor(double position,double viewStart,double viewEnd)=>
        position>=viewStart&&position<=viewEnd?position:(viewStart+viewEnd)/2;
    /// <summary>"1×", "2.5×", "64×" for the visible timeline magnification.</summary>
    internal static string ZoomLabel(double duration,double span)
    {
        if(duration<=0||span<=0)return "1×";double z=duration/span;
        return (z<9.95?Math.Round(z,1):Math.Round(z)).ToString("0.#",CultureInfo.InvariantCulture)+"×";
    }
}

/// <summary>
/// Keep the trailing group right-aligned. Move it below the commands when space runs out,
/// without reparenting controls that may have keyboard focus or pointer capture.
/// </summary>
internal sealed class QuickEditRow : Panel
{
    private const double Gap=12,RowGap=6;
    private readonly WrapPanel commands;
    private readonly FrameworkElement trailing;
    private bool stacked;

    internal QuickEditRow(WrapPanel commands,FrameworkElement trailing)
    {
        this.commands=commands;
        this.trailing=trailing;
        Children.Add(commands);
        Children.Add(trailing);
    }

    protected override Size MeasureOverride(Size available)
    {
        commands.Measure(new Size(available.Width,double.PositiveInfinity));
        var lead=commands.DesiredSize;
        double free=Math.Max(0,available.Width-lead.Width-Gap);
        if(trailing is MixerStrip mixer)
        {
            // Keep at least two tracks together when a full row can accommodate them.
            stacked=free<mixer.MinimumInlineWidth(available.Width);
            mixer.SetAvailable(stacked?available.Width:free);
        }
        trailing.Measure(new Size(available.Width,double.PositiveInfinity));
        var end=trailing.DesiredSize;
        if(trailing is not MixerStrip)stacked=end.Width>free;
        return stacked
            ?new Size(Math.Max(lead.Width,end.Width),lead.Height+RowGap+end.Height)
            :new Size(lead.Width+Gap+end.Width,Math.Max(lead.Height,end.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var end=trailing.DesiredSize;
        double leadHeight=stacked?commands.DesiredSize.Height:final.Height;
        commands.Arrange(new Rect(0,0,stacked?final.Width:Math.Max(0,final.Width-end.Width-Gap),leadHeight));
        trailing.Arrange(new Rect(Math.Max(0,final.Width-end.Width),stacked?leadHeight+RowGap:0,
            end.Width,stacked?end.Height:final.Height));
        return final;
    }
}

/// <summary>
/// Quick edit inline mixer with horizontal overflow (owner request): whole mute/gain groups are shown in a clipped
/// window sized to the free footer width; previous/next arrows page through the rest with a short slide.
/// Every group stays in the visual and automation tree, and keyboard focus on a hidden group scrolls it into view.
/// </summary>
internal sealed class MixerStrip : Border
{
    private const double ArrowWidth=26;
    private readonly List<FrameworkElement> groups=new();
    private readonly StackPanel row=new(){Orientation=Orientation.Horizontal};
    private readonly TranslateTransform slide=new();
    private readonly Border viewport=new(){ClipToBounds=true,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left};
    private readonly Canvas runway=new(){ClipToBounds=true};
    private readonly StackPanel navigation=new(){Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};
    private readonly Button previous,next;
    private readonly TextBlock range=new(){FontSize=11,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(2,0,4,0)};
    private double available=double.PositiveInfinity;
    private double[] widths=[];
    private int first,shown;
    internal int First=>first;
    internal int Shown=>shown;
    internal bool Overflowing=>shown<groups.Count;
    internal MixerStrip()
    {
        CornerRadius=new CornerRadius(10);Padding=new Thickness(4,3,6,3);VerticalAlignment=VerticalAlignment.Center;
        SetResourceReference(BackgroundProperty,"Raised");
        AutomationProperties.SetName(this,"Audio");AutomationProperties.SetAutomationId(this,"QuickMixer");
        // Canvas arranges the full strip at natural width. A StackPanel
        // directly constrained by the viewport receives a WPF layout clip
        // BEFORE its translation, which blanked later pages.
        row.RenderTransform=slide;runway.Children.Add(row);viewport.Child=runway;
        previous=Arrow("chevl","Previous audio tracks","MixerPrevious",-1);next=Arrow("chevr","Next audio tracks","MixerNext",1);
        range.SetResourceReference(TextBlock.ForegroundProperty,"Fg3");AutomationProperties.SetAutomationId(range,"MixerRange");
        var host=new StackPanel();
        navigation.Children.Add(previous);navigation.Children.Add(range);navigation.Children.Add(next);
        host.Children.Add(viewport);host.Children.Add(navigation);Child=host;
        PreviewKeyDown+=(_,e)=>
        {
            // PageUp/PageDown page the strip from a focused mute toggle or arrow; sliders keep their own keys.
            for(var d=e.OriginalSource as DependencyObject;d!=null&&!ReferenceEquals(d,this);d=VisualTreeHelper.GetParent(d))if(d is Slider)return;
            if(e.Key==Key.PageDown&&next.IsEnabled){Page(1);e.Handled=true;}
            else if(e.Key==Key.PageUp&&previous.IsEnabled){Page(-1);e.Handled=true;}
        };
        Update(false);
    }
    private Button Arrow(string icon,string name,string id,int direction)
    {
        var b=new Button{Width=ArrowWidth,Height=26,MinWidth=0,Padding=new Thickness(0),VerticalAlignment=VerticalAlignment.Center,ToolTip=name,Visibility=Visibility.Collapsed};
        b.SetResourceReference(StyleProperty,"EdSmallGhostButton");b.Content=NativeEditView.Ink(new VIcon(icon,14));
        AutomationProperties.SetName(b,name);AutomationProperties.SetAutomationId(b,id);
        AutomationProperties.SetAcceleratorKey(b,direction<0?"PageUp":"PageDown");
        b.Click+=(_,_)=>Page(direction);return b;
    }
    internal void Add(FrameworkElement group)
    {
        int index=groups.Count;groups.Add(group);row.Children.Add(group);
        group.IsKeyboardFocusWithinChanged+=(_,e)=>{if(e.NewValue is true)Reveal(index);};
    }
    internal int Count=>groups.Count;
    internal FrameworkElement Viewport=>viewport;
    internal FrameworkElement Navigation=>navigation;
    internal FrameworkElement GroupAt(int index)=>groups[index];
    internal string PageLabel=>range.Text;
    internal double MinimumInlineWidth(double rowWidth)
    {
        if(groups.Count==0)return 0;
        double single=0,pair=0,previousWidth=0;
        foreach(var group in groups)
        {
            group.Measure(new Size(double.PositiveInfinity,28));
            double width=group.DesiredSize.Width;
            single=Math.Max(single,width);
            pair=Math.Max(pair,previousWidth+width);
            previousWidth=width;
        }
        double padding=Padding.Left+Padding.Right;
        return (pair+padding<=rowWidth?pair:single)+padding;
    }
    /// <summary>Width the footer can give the strip, excluding paging below it.</summary>
    internal void SetAvailable(double width)
    {
        if(width==available||Math.Abs(width-available)<.5)return;
        available=width;
        Remeasure();
    }
    /// <summary>Group sizes changed (tier rules hid or resized gain sliders).</summary>
    internal void Remeasure()
    {
        Update(false);
        if(IsKeyboardFocusWithin)
        {
            int focused=groups.FindIndex(group=>group.IsKeyboardFocusWithin);
            if(focused>=0)Reveal(focused);
        }
    }
    internal void Page(int direction)
    {
        if(groups.Count==0)return;double room=Room();
        int target=direction>0?Math.Min(first+Math.Max(1,shown),EditorLayoutMath.LastFirst(widths,room)):EditorLayoutMath.PreviousFirst(widths,first,room);
        if(target==first)return;first=target;Update(true);
    }
    internal void Reveal(int index)
    {
        if(index>=first&&index<first+shown)return;
        double room=Room();
        if(index<first)first=index;
        else while(first<index&&first+EditorLayoutMath.Capacity(widths,first,room)<=index)first++;
        Update(true);
    }
    private double Room()=>Math.Max(0,available-Padding.Left-Padding.Right);
    private void Update(bool animate)
    {
        widths=new double[groups.Count];
        for(int i=0;i<groups.Count;i++){groups[i].Measure(new Size(double.PositiveInfinity,28));widths[i]=groups[i].DesiredSize.Width;}
        double total=widths.Sum();double room=Room();
        bool overflow=groups.Count>1&&double.IsFinite(available)&&total>room+.5;
        row.Width=total;runway.Height=groups.Count==0?0:groups.Max(g=>g.DesiredSize.Height);
        if(!overflow)first=0;else first=Math.Clamp(first,0,EditorLayoutMath.LastFirst(widths,room));
        shown=overflow?EditorLayoutMath.Capacity(widths,first,room):groups.Count;
        double offset=0;for(int i=0;i<first;i++)offset+=widths[i];
        double windowWidth=0;for(int i=first;i<first+shown&&i<widths.Length;i++)windowWidth+=widths[i];
        viewport.Width=overflow?Math.Min(windowWidth,room):total;
        navigation.Visibility=previous.Visibility=next.Visibility=range.Visibility=overflow?Visibility.Visible:Visibility.Collapsed;
        previous.IsEnabled=first>0;next.IsEnabled=first+shown<groups.Count;
        range.Text=shown==1?$"{first+1}/{groups.Count}":$"{first+1}–{first+shown}/{groups.Count}";
        range.ToolTip=shown==1?$"Showing audio track {first+1} of {groups.Count}":$"Showing audio tracks {first+1}–{first+shown} of {groups.Count}";AutomationProperties.SetName(range,(string)range.ToolTip);
        for(int i=0;i<groups.Count;i++)
        {
            bool inside=!overflow||i>=first&&i<first+shown;
            // Out-of-window groups stay reachable by Tab (focus slides them in) but not by pointer.
            groups[i].IsHitTestVisible=inside;
        }
        slide.BeginAnimation(TranslateTransform.XProperty,null);slide.X=-offset;
    }
}

/// <summary>
/// Timeline pan bar: shows the visible window of a zoomed timeline. Drag the window to pan; click outside it to
/// centre the view there; wheel pans. Draws nothing and ignores input while the whole recording is visible.
/// </summary>
internal sealed class TimelineOverview : FrameworkElement
{
    internal const double BarHeight=6;
    private readonly TimelineModel model;
    private bool dragging;
    private double grab;
    internal TimelineOverview(TimelineModel model)
    {
        this.model=model;Height=BarHeight;SnapsToDevicePixels=true;Focusable=false;
        AutomationProperties.SetAutomationId(this,"TimelinePan");AutomationProperties.SetName(this,"Visible part of the timeline: drag to pan");
        model.Changed+=OnModelChanged;model.PositionChanged+=OnPosition;
    }
    private bool wasZoomed;
    private void OnModelChanged(){if(model.Zoomed||wasZoomed)InvalidateVisual();wasZoomed=model.Zoomed;IsHitTestVisible=model.Zoomed;Cursor=model.Zoomed?Cursors.SizeWE:null;ToolTip=model.Zoomed?"Drag to pan the zoomed timeline":null;}
    private void OnPosition(){if(model.Zoomed)InvalidateVisual();}
    private Brush Ink(string key,Brush fallback)=>TryFindResource(key) as Brush??fallback;
    private (double A,double B) Window(double w)=>(model.ViewStart/model.Duration*w,model.ViewEnd/model.Duration*w);
    protected override void OnRender(DrawingContext dc)
    {
        double w=ActualWidth,h=ActualHeight;if(w<8||h<2||model.Duration<=0||!model.Zoomed)return;
        dc.DrawRoundedRectangle(Ink("Raised",Brushes.DimGray),null,new Rect(0,0,w,h),h/2,h/2);
        var (a,b)=Window(w);b=Math.Max(b,a+8);
        dc.DrawRoundedRectangle(Ink(dragging||IsMouseOver?"AccentFg":"Fg3",Brushes.Gray),null,new Rect(Math.Clamp(a,0,w-8),0,Math.Min(w,b)-Math.Clamp(a,0,w-8),h),h/2,h/2);
        double x=Math.Round(model.Position/model.Duration*w)+.5;dc.DrawRectangle(Ink("Fg1",Brushes.White),null,new Rect(x-.5,0,1,h));
    }
    protected override void OnMouseEnter(MouseEventArgs e){base.OnMouseEnter(e);InvalidateVisual();}
    protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);InvalidateVisual();}
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);if(!model.Zoomed)return;double w=ActualWidth,x=e.GetPosition(this).X;var (a,b)=Window(w);
        if(x<a||x>b){double t=x/w*model.Duration;model.SetView(t-model.ViewSpan/2,t+model.ViewSpan/2);(a,_)=Window(w);}
        dragging=true;grab=x-a;CaptureMouse();InvalidateVisual();e.Handled=true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);if(!dragging||!IsMouseCaptured)return;double w=Math.Max(1,ActualWidth);
        double start=(e.GetPosition(this).X-grab)/w*model.Duration;model.SetView(start,start+model.ViewSpan);e.Handled=true;
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){base.OnMouseLeftButtonUp(e);if(!dragging)return;dragging=false;ReleaseMouseCapture();InvalidateVisual();e.Handled=true;}
    protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);if(dragging){dragging=false;InvalidateVisual();}}
    protected override void OnMouseWheel(MouseWheelEventArgs e){base.OnMouseWheel(e);if(!model.Zoomed)return;model.Pan(-e.Delta/120d*model.ViewSpan*.15);e.Handled=true;}
}

/// <summary>Divider grip (original Muninn TimelineDivider / InspectorDivider) with keyboard steps and double-click reset.</summary>
internal sealed class SplitGrip : Thumb
{
    internal event Action<double>? Moved;
    internal event Action? DragAnchored;
    internal event Action<double>? DragOffset;
    internal event Action? Reset;
    internal event Action? Finished;
    private readonly bool rows;
    private Point dragScreen;
    private double dragScale;
    internal SplitGrip(bool rows,string id,string name,string tip)
    {
        this.rows=rows;SetResourceReference(StyleProperty,rows?"EdSplitRows":"EdSplitColumns");
        AutomationProperties.SetAutomationId(this,id);AutomationProperties.SetName(this,name);ToolTip=tip;
        DragStarted+=(_,_)=>{
            dragScreen=PointToScreen(Mouse.GetPosition(this));
            var dpi=VisualTreeHelper.GetDpi(this);dragScale=rows?dpi.DpiScaleY:dpi.DpiScaleX;
            DragAnchored?.Invoke();
        };
        DragDelta+=(_,_)=>{
            var now=PointToScreen(Mouse.GetPosition(this));
            DragOffset?.Invoke((rows?now.Y-dragScreen.Y:now.X-dragScreen.X)/Math.Max(.1,dragScale));
        };
        DragCompleted+=(_,_)=>Finished?.Invoke();
    }
    protected override void OnMouseDoubleClick(MouseButtonEventArgs e){base.OnMouseDoubleClick(e);Reset?.Invoke();e.Handled=true;}
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        double step=(Keyboard.Modifiers&ModifierKeys.Shift)!=0?64:16;
        switch(e.Key)
        {
            case Key.Up when rows:Moved?.Invoke(-step);Finished?.Invoke();break;
            case Key.Down when rows:Moved?.Invoke(step);Finished?.Invoke();break;
            case Key.Left when !rows:Moved?.Invoke(-step);Finished?.Invoke();break;
            case Key.Right when !rows:Moved?.Invoke(step);Finished?.Invoke();break;
            case Key.Home or Key.Enter:Reset?.Invoke();break;
            default:return;
        }
        e.Handled=true;
    }
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer()=>new GripPeer(this);
    private sealed class GripPeer(SplitGrip owner):System.Windows.Automation.Peers.FrameworkElementAutomationPeer(owner)
    {
        protected override System.Windows.Automation.Peers.AutomationControlType GetAutomationControlTypeCore()=>System.Windows.Automation.Peers.AutomationControlType.Thumb;
        protected override string GetClassNameCore()=>"SplitGrip";
        protected override bool IsControlElementCore()=>true;
    }
}
