using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Muninn.Media;

namespace Muninn.NativeUi;

/// <summary>Arranges its single child at the aspect-fit rectangle (.frame max-width/max-height 100%).</summary>
public sealed class AspectFitPanel : Panel
{
    private double aspect;
    private Rect last=Rect.Empty;
    internal event Action? ChildRectChanged;
    internal double Aspect{get=>aspect;set{if(Math.Abs(aspect-value)<1e-6)return;aspect=value;InvalidateArrange();}}
    protected override Size MeasureOverride(Size available)
    {
        foreach(UIElement c in InternalChildren)c.Measure(available);
        return new Size(double.IsInfinity(available.Width)?0:available.Width,double.IsInfinity(available.Height)?0:available.Height);
    }
    protected override Size ArrangeOverride(Size final)
    {
        Rect rect=new(final);
        if(aspect>0&&final.Width>0&&final.Height>0)
        {
            double w=final.Width,h=w/aspect;if(h>final.Height){h=final.Height;w=h*aspect;}
            rect=new Rect(Math.Round((final.Width-w)/2),Math.Round((final.Height-h)/2),Math.Round(w),Math.Round(h));
        }
        foreach(UIElement c in InternalChildren)c.Arrange(rect);
        if(rect!=last){last=rect;Dispatcher.BeginInvoke(new Action(()=>ChildRectChanged?.Invoke()),System.Windows.Threading.DispatcherPriority.Loaded);}
        return final;
    }
}

public partial class WatchView : UserControl
{
    internal event Action<string,double?>? Requested;
    private bool presenting,ready,paused=true,muted,videoFullscreen,inspectorOpen=true,loop;
    private string currentMode="Watch";
    private NativeEditView? currentEditor;
    private EditorTier tier=EditorTier.Wide;
    private double duration,lastPosition;
    private int lastPartIndex=-2;
    private readonly Button watchPlay,quickPlay,advPlay,previous,next,mute,advMute,fullscreen,trimButton;
    private readonly Slider volume,advVolume;
    internal NativePointerSlider Seek{get;}
    private bool seeking=>Seek.PointerDragging;
    private readonly Canvas markers=new(){IsHitTestVisible=false,ClipToBounds=true};
    private readonly TextBlock watchClock=new(),watchTotal=new(),quickClock=new(),advClock=new(),advTotal=new();
    private readonly FrameworkElement watchTransport,advancedTransport,quickLead,watchSide;
    private readonly ToggleButton queueToggle = new();
    private bool? showQueue;
    private readonly Border inspectorHost=new(){Margin=new Thickness(10,0,12,0)};
    private readonly ToggleButton loopToggle=new(),quickLoopToggle=new(),inspectorToggle=new(),scopeToggle=new(),quickScopeToggle=new(),selectedScopeToggle=new(),quickSelectedScopeToggle=new();
    internal bool EntireSource{get;private set;}
    private readonly Dictionary<double,RadioButton> speeds=new(),quickSpeeds=new();
    private readonly TextBlock queueDay=new();
    internal sealed class QueueEntry(Muninn.Web.ClipDto clip)
    {
        internal Muninn.Web.ClipDto Clip { get; set; } = clip;
    }

    // Only realized rows own controls, thumbnails and their cancellation handlers.
    internal sealed class QueueList : ListBox
    {
        internal Action<ListBoxItem, Muninn.Web.ClipDto>? Render;
        protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
        {
            base.PrepareContainerForItemOverride(element, item);
            if (element is ListBoxItem row && item is QueueEntry entry) Render?.Invoke(row, entry.Clip);
        }
    }
    internal QueueList Queue{get;}=new();
    internal Grid Details{get;}=new();
    internal event Action? VideoRectChanged;
    /// <summary>
    /// One rendered frame of a running workspace transition (footer, transport or side pane): the host lays out
    /// and re-places the same native video surface to the live slot geometry in that frame.
    /// </summary>
    internal event Action? LayoutFrame;
    private readonly LayoutMotion motion=new();
    private readonly object editKey=new(),transportKey=new(),sideKey=new();
    internal const double TransitionMs=200;
    private readonly SplitGrip timelineGrip=new(true,"TimelineDivider","Resize video and timeline","Drag to resize the video and the timeline · double-click to reset · Up/Down when focused");
    private readonly SplitGrip inspectorGrip=new(false,"InspectorDivider","Resize video and inspector","Drag to resize the inspector · double-click to reset · Left/Right when focused");
    /// <summary>Session-preferred Advanced timeline height and inspector width; null = default proportions.</summary>
    private double? timelineHeight,inspectorWidth,timelineDragStart,inspectorDragStart;
    internal bool MotionActive=>motion.Active;
    internal double? TimelineHeight=>timelineHeight;
    internal WatchView()
    {
        InitializeComponent();
        PartBadge.ClipToBounds=true;
        PartText.TextTrimming=TextTrimming.CharacterEllipsis;
        ResolutionBadge.Click+=(_,_)=>Requested?.Invoke("resetViewport",null);
        CropDone.Click+=(_,_)=>Requested?.Invoke("cropDone",null);
        CropLock.Click+=(_,_)=>Requested?.Invoke("cropLock",null);
        Fit.ChildRectChanged+=()=>VideoRectChanged?.Invoke();
        motion.Frame+=()=>LayoutFrame?.Invoke();
        Grid.SetRow(timelineGrip,1);timelineGrip.Visibility=Visibility.Collapsed;timelineGrip.Margin=new Thickness(0,-6,0,-6);// zero net height: overlays the transport and card gaps
        LayoutRoot.Children.Add(timelineGrip);
        timelineGrip.Moved+=dy=>ResizeTimeline(-dy);
        timelineGrip.DragAnchored+=BeginTimelineDrag;
        timelineGrip.DragOffset+=MoveTimelineDrag;
        timelineGrip.Finished+=FinishTimelineDrag;
        timelineGrip.Reset+=ResetTimeline;
        Grid.SetColumn(inspectorGrip,1);inspectorGrip.HorizontalAlignment=HorizontalAlignment.Left;inspectorGrip.Visibility=Visibility.Collapsed;Panel.SetZIndex(inspectorGrip,1);UpperWorkspace.Children.Add(inspectorGrip);
        inspectorGrip.Moved+=dx=>ResizeInspector(-dx);
        inspectorGrip.DragAnchored+=BeginInspectorDrag;
        inspectorGrip.DragOffset+=MoveInspectorDrag;
        inspectorGrip.Finished+=FinishInspectorDrag;
        inspectorGrip.Reset+=ResetInspector;
        Seek=new NativePointerSlider{Minimum=0,Maximum=1,SmallChange=.1,LargeChange=5,ClipToBounds=false,Tag=markers};
        Seek.SetResourceReference(StyleProperty,"EdScrub");
        AutomationProperties.SetAutomationId(Seek,"PlaybackSeek");AutomationProperties.SetName(Seek,"Playback position");
        // Live scrub from anywhere on the bar: intermediate decoder seeks while dragging, exact final seek on
        // release or capture loss. Keyboard and UIA value changes remain single final seeks.
        Seek.PointerValue+=(v,final)=>{if(ready)Requested?.Invoke(final?"scrubEnd":"scrub",v);};
        Seek.ValueChanged+=(_,_)=>{if(!presenting&&!seeking&&ready)Requested?.Invoke("seek",Seek.Value);};
        markers.SizeChanged+=(_,_)=>LayoutMarkers();
        watchPlay=PlayButton();quickPlay=PlayButton();advPlay=PlayButton();
        previous=IconButton("skipstart","Previous clip ([)","previous");next=IconButton("skipend","Next clip (])","next");
        mute=MuteButton();advMute=MuteButton();
        volume=VolumeSlider(90,"PlaybackVolume","Volume");advVolume=VolumeSlider(80,"PreviewVolume","Preview volume");
        fullscreen=IconButton("expand","Full screen (F)","fullscreen");
        trimButton=TextButton("scissors","Trim","quick","EdSmallButton","E","Quick edit (E)");
        watchTransport=BuildWatchTransport();advancedTransport=BuildAdvancedTransport();
        quickLead=Row(quickPlay,Clock(quickClock,null,10,70),ScopeButton(quickScopeToggle,quickSelectedScopeToggle,"QuickPlaybackScope"),LoopButton(quickLoopToggle,"QuickPlaybackLoop"),BuildSpeedSegment("QuickPlaybackSpeed",quickSpeeds));
        SetSpeed(1);
        SetPlaybackOptions(false,false);
        watchSide=BuildWatchSide();
        // Reserve the seven real facts before metadata is available.
        SetDetails(new[]{"Game","Captured","Duration","Tags","File","Video","Audio"}.Select(k=>(k,"\u2014")));
        SizeChanged+=(_,_)=>{if(motion.Current(editKey)==null)ApplyEditRow();FitTimeline();};
        Present("",0,0,true,100,false,false,"Opening video…","100%",false,false,false);
        Apply();
    }

    internal void ToggleLoop()=>loopToggle.IsChecked=loopToggle.IsChecked!=true;
    internal void SetPlaybackOptions(bool entire,bool repeat)
    {
        EntireSource=entire;loop=repeat;presenting=true;
        try
        {
            scopeToggle.IsChecked=quickScopeToggle.IsChecked=entire;
            selectedScopeToggle.IsChecked=quickSelectedScopeToggle.IsChecked=!entire;
            loopToggle.IsChecked=quickLoopToggle.IsChecked=repeat;
        }
        finally{presenting=false;}
        lastPartIndex=-2;UpdatePartBadge(lastPosition);
    }
    private FrameworkElement ScopeButton(ToggleButton full,ToggleButton selected,string id)
    {
        var host=new Border{Margin=new Thickness(4,0,0,0)};
        host.SetResourceReference(StyleProperty,"EdSegHost");
        AutomationProperties.SetName(host,"Playback scope");
        foreach(var (button,entire,label,automationId) in new[]{
            (selected,false,"Selected part",id+"Selected"),(full,true,"Full source",id)})
        {
            button.SetResourceReference(StyleProperty,"EdSmallToggle");button.MinWidth=0;
            button.Content=label;button.ToolTip=entire?"Play the entire recording":"Play only the selected part";
            AutomationProperties.SetAutomationId(button,automationId);AutomationProperties.SetName(button,label);
            button.Checked+=(_,_)=>{
                if(presenting)return;
                bool changed=EntireSource!=entire;
                SetPlaybackOptions(entire,loop);
                if(changed)Requested?.Invoke("scope",entire?1:0);
            };
            button.Unchecked+=(_,_)=>{
                if(!presenting&&EntireSource==entire)SetPlaybackOptions(EntireSource,loop);
            };
        }
        host.Child=Row(selected,full);
        return host;
    }
    private FrameworkElement LoopButton(ToggleButton b,string id)
    {
        b.SetResourceReference(StyleProperty,"EdSmallToggle");b.MinWidth=0;b.Margin=new Thickness(4,0,0,0);
        b.Content=Row(Glyph("loop"),new TextBlock{Text="Loop",Margin=new Thickness(4,0,0,0)});
        b.ToolTip="Repeat current playback scope (L)";AutomationProperties.SetAutomationId(b,id);AutomationProperties.SetName(b,"Loop playback scope");
        void Set(bool enabled){if(presenting)return;SetPlaybackOptions(EntireSource,enabled);Requested?.Invoke("loop",enabled?1:0);}
        b.Checked+=(_,_)=>Set(true);b.Unchecked+=(_,_)=>Set(false);return b;
    }

    // ---------- builders ----------
    private static StackPanel Row(params UIElement[] children){var p=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};foreach(var c in children)p.Children.Add(c);return p;}
    private static VIcon Glyph(string key,double size=16)=>NativeEditView.Ink(new VIcon(key,size));
    private Button IconButton(string icon,string label,string command,string style="GhostButton")
    {
        var b=new Button{Width=32,Height=32,MinWidth=0,Padding=new Thickness(0),ToolTip=label,VerticalAlignment=VerticalAlignment.Center};b.SetResourceReference(StyleProperty,style);
        b.Content=Glyph(icon);AutomationProperties.SetAutomationId(b,"Playback"+command);AutomationProperties.SetName(b,label);b.Click+=(_,_)=>Requested?.Invoke(command,null);return b;
    }
    private Button PlayButton(){var b=IconButton("play","Play (Space)","playPause","StandardButton");return b;}
    private Button MuteButton()
    {
        var b=new Button{Width=26,Height=26,MinWidth=0,Padding=new Thickness(0),VerticalAlignment=VerticalAlignment.Center};b.SetResourceReference(StyleProperty,"EdSmallGhostButton");
        b.Content=Glyph("volume");AutomationProperties.SetAutomationId(b,"Playbackmute");AutomationProperties.SetName(b,"Mute");b.ToolTip="Mute";b.Click+=(_,_)=>Requested?.Invoke("mute",null);return b;
    }
    private Slider VolumeSlider(double width,string id,string name)
    {
        var s=new NativePointerSlider{Minimum=0,Maximum=100,Width=width,Value=100,SmallChange=1,LargeChange=10,Margin=new Thickness(2,0,2,0)};s.SetResourceReference(StyleProperty,"EdRange");
        AutomationProperties.SetAutomationId(s,id);AutomationProperties.SetName(s,name);
        s.ValueChanged+=(_,_)=>{if(!presenting&&ready)Requested?.Invoke("volume",s.Value);};return s;
    }
    private Button TextButton(string icon,string text,string command,string style,string? kbd,string tip)
    {
        var b=new Button{MinWidth=0,VerticalAlignment=VerticalAlignment.Center,ToolTip=tip};b.SetResourceReference(StyleProperty,style);
        var content=Row(Glyph(icon),new TextBlock{Text=text,Margin=new Thickness(5,0,0,0),VerticalAlignment=VerticalAlignment.Center});
        if(kbd!=null){var k=new Border{Margin=new Thickness(5,0,0,0)};k.SetResourceReference(StyleProperty,"EdKbd");var t=new TextBlock{Text=kbd};t.SetResourceReference(StyleProperty,"EdKbdText");k.Child=t;content.Children.Add(k);}
        b.Content=content;AutomationProperties.SetAutomationId(b,"Playback"+command);AutomationProperties.SetName(b,text);b.Click+=(_,_)=>Requested?.Invoke(command,null);return b;
    }
    private static FrameworkElement Clock(TextBlock now,TextBlock? total,double pad,double minWidth=0)
    {
        now.SetResourceReference(TextBlock.FontFamilyProperty,"MonoFont");now.FontSize=13;now.SetResourceReference(TextBlock.ForegroundProperty,"Fg1");now.VerticalAlignment=VerticalAlignment.Center;
        var p=Row(now);p.Margin=new Thickness(pad,0,pad,0);p.MinWidth=minWidth;
        if(total!=null){total.SetResourceReference(TextBlock.FontFamilyProperty,"MonoFont");total.FontSize=12;total.SetResourceReference(TextBlock.ForegroundProperty,"Fg3");total.VerticalAlignment=VerticalAlignment.Center;total.Margin=new Thickness(4,1,0,0);p.Children.Add(total);}
        return p;
    }
    /// <summary>.pctl: scrub with part markers, then .prow (32 DIP, 6 DIP gaps).</summary>
    private FrameworkElement BuildWatchTransport()
    {
        var root=new StackPanel{Margin=new Thickness(12,10,12,12)};
        root.Children.Add(Seek);
        var row = new NativeReflowRow { MinLead = double.PositiveInfinity, Gap = 6, RowGap = 4, Margin = new Thickness(0,6,0,0) };
        watchPlay.Margin = next.Margin = fullscreen.Margin = new Thickness(6,0,0,0);
        var clock = Clock(watchClock, watchTotal, 8);
        clock.Margin = new Thickness(14,0,8,0);
        var playback = Row(previous, watchPlay, next, clock);
        playback.MinHeight = 32;
        row.Children.Add(playback);
        string queueTitle = UiText.Get("player.queue.title");
        var label = new TextBlock { Text = queueTitle, Margin = new Thickness(5,0,0,0), VerticalAlignment = VerticalAlignment.Center };
        tierLabels.Add(label);
        queueToggle.SetResourceReference(StyleProperty, "EdSmallToggle");
        queueToggle.MinWidth = 0;
        queueToggle.Margin = new Thickness(6,0,0,0);
        queueToggle.Content = Row(Glyph("sidebar"), label);
        queueToggle.ToolTip = queueTitle;
        AutomationProperties.SetAutomationId(queueToggle, "WatchQueueToggle");
        AutomationProperties.SetName(queueToggle, queueTitle);
        void QueueChanged(object sender, RoutedEventArgs args)
        {
            if (presenting) return;
            showQueue = queueToggle.IsChecked == true;
            Apply(false);
        }
        queueToggle.Checked += QueueChanged;
        queueToggle.Unchecked += QueueChanged;
        volume.Margin = new Thickness(6,0,0,0);
        mute.Margin = new Thickness(4,0,0,0);
        var sep = new Border { Width=1, Height=18, Margin=new Thickness(8,0,2,0), VerticalAlignment=VerticalAlignment.Center };
        sep.SetResourceReference(Border.BackgroundProperty, "Line2");
        var actions = Row(trimButton, sep, mute, volume, queueToggle, fullscreen);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        actions.MinHeight = 32;
        row.Children.Add(actions);
        root.Children.Add(row);
        return root;
    }
    private readonly Grid advancedRows=new();
    private readonly StackPanel advancedLeft=new(){Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
    private readonly WrapPanel advancedRight=new(){ItemHeight=38,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right};
    /// <summary>
    /// Original Muninn transport: go to start, frame back, play, frame forward, go to end, time / duration,
    /// preview volume and fullscreen; then Set in, Set out, Loop and timeline zoom out / fit / in. The edit
    /// controls move to a second line when the column is too narrow (original Transport_SizeChanged).
    /// Native additions: playback speed and the inspector toggle.
    /// </summary>
    private FrameworkElement BuildAdvancedTransport()
    {
        var start=IconButton("skipstart","Go to start (Home)","goStart");var back=IconButton("chevl","Previous frame (←)","stepBackward");
        var fwd=IconButton("chevr","Next frame (→)","stepForward");var end=IconButton("skipend","Go to end (End)","goEnd");
        foreach(var e in new FrameworkElement[]{start,back,advPlay,fwd,end}){e.Margin=new Thickness(advancedLeft.Children.Count>0?2:0,0,0,0);advancedLeft.Children.Add(e);}
        advClock.FontSize=15;var clock=Clock(advClock,advTotal,10);advClock.FontSize=15;advTotal.FontSize=13;advancedLeft.Children.Add(clock);
        advMute.Margin=new Thickness(6,0,0,0);advancedLeft.Children.Add(advMute);advVolume.Width=90;advancedLeft.Children.Add(advVolume);
        var full=IconButton("expand","Fullscreen (F11)","fullscreen");full.Margin=new Thickness(8,0,0,0);advancedLeft.Children.Add(full);advancedFullscreen=full;
        var setIn=TextButton("chevr","Set in","setIn","EdSmallGhostButton","I","Start the selected part at the playhead (I)");
        var setOut=TextButton("chevl","Set out","setOut","EdSmallGhostButton","O","End the selected part at the playhead (O)");setOut.Margin=new Thickness(4,0,0,0);
        foreach(var b in new[]{setIn,setOut}){var content=(StackPanel)b.Content;content.Children.RemoveAt(0);((FrameworkElement)content.Children[0]).Margin=new Thickness(0);}
        advancedRight.Children.Add(setIn);advancedRight.Children.Add(setOut);
        advancedRight.Children.Add(ScopeButton(scopeToggle,selectedScopeToggle,"PlaybackScope"));
        advancedRight.Children.Add(LoopButton(loopToggle,"PlaybackLoop"));
        var zoomOut=IconButton("zoomout","Zoom timeline out (−)","zoomOut");var fit=IconButton("aspect","Show full timeline (0)","fit");var zoomIn=IconButton("zoomin","Zoom timeline in (+)","zoomIn");
        var timelineZoomLabel=new TextBlock{Text="Timeline",FontSize=11,Margin=new Thickness(8,0,2,0),VerticalAlignment=VerticalAlignment.Center};
        timelineZoomLabel.SetResourceReference(TextBlock.ForegroundProperty,"Fg3");
        AutomationProperties.SetAutomationId(timelineZoomLabel,"AdvancedTimelineZoomLabel");
        var zoomGroup=new StackPanel{Orientation=Orientation.Horizontal};
        zoomGroup.Children.Add(timelineZoomLabel);
        foreach(var z in new[]{zoomOut,fit,zoomIn})zoomGroup.Children.Add(z);
        advancedRight.Children.Add(zoomGroup);
        advancedRight.Children.Add(BuildSpeedSegment("PlaybackSpeed",speeds));
        inspectorToggle.SetResourceReference(StyleProperty,"EdToggleIcon");inspectorToggle.Height=32;inspectorToggle.Content=Glyph("sidebar");inspectorToggle.ToolTip="Inspector (Ctrl+.)";
        AutomationProperties.SetAutomationId(inspectorToggle,"InspectorToggle");AutomationProperties.SetName(inspectorToggle,"Inspector");
        inspectorToggle.Checked+=(_,_)=>{if(!presenting){inspectorOpen=true;Apply();}};inspectorToggle.Unchecked+=(_,_)=>{if(!presenting){inspectorOpen=false;Apply();}};
        inspectorToggle.Margin=new Thickness(6,0,0,0);advancedRight.Children.Add(inspectorToggle);
        advancedRows.Margin=new Thickness(12,0,12,0);
        advancedRows.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});advancedRows.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        advancedRows.RowDefinitions.Add(new RowDefinition{Height=new GridLength(42)});advancedRows.RowDefinitions.Add(new RowDefinition{Height=new GridLength(0)});
        advancedRows.Children.Add(advancedLeft);Grid.SetColumn(advancedRight,1);advancedRows.Children.Add(advancedRight);
        advancedRows.SizeChanged+=(_,_)=>WrapAdvancedTransport();
        return advancedRows;
    }
    private Button? advancedFullscreen;
    private bool advancedWrapped;
    private void WrapAdvancedTransport()
    {
        double available=advancedRows.ActualWidth;if(available<=0)return;
        advancedLeft.Measure(new Size(double.PositiveInfinity,42));advancedRight.Measure(new Size(double.PositiveInfinity,42));
        bool wrap=advancedLeft.DesiredSize.Width+advancedRight.DesiredSize.Width+12>available;
        if(wrap==advancedWrapped){FitTimeline();return;}
        advancedWrapped=wrap;
        Grid.SetRow(advancedRight,wrap?1:0);Grid.SetColumn(advancedRight,wrap?0:1);
        advancedRows.RowDefinitions[1].Height=wrap?GridLength.Auto:new GridLength(0);
        FitTimeline();
    }
    private readonly List<FrameworkElement> tierLabels=new();
    /// <summary>.side-r: Details (.panel-c + .dl) and Up next (.qlist).</summary>
    private FrameworkElement BuildWatchSide()
    {
        var root=new Grid{Width=288,Margin=new Thickness(0,0,12,12)};
        root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        var details=new Border{Margin=new Thickness(0,0,0,10)};details.SetResourceReference(StyleProperty,"PanelCard");
        var detailStack=new StackPanel();var heading=new TextBlock{Text="Details",Margin=new Thickness(14,12,12,6)};heading.SetResourceReference(StyleProperty,"PanelHeading");
        detailStack.Children.Add(heading);Details.Margin=new Thickness(14,6,14,14);detailStack.Children.Add(Details);details.Child=detailStack;
        AutomationProperties.SetAutomationId(details,"WatchDetails");root.Children.Add(details);
        var queue=new Border();queue.SetResourceReference(StyleProperty,"PanelCard");Grid.SetRow(queue,1);
        var dock=new DockPanel();var head=new DockPanel{Margin=new Thickness(14,12,12,6)};DockPanel.SetDock(head,Dock.Top);
        queueDay.FontSize=12;queueDay.SetResourceReference(TextBlock.ForegroundProperty,"Fg3");queueDay.VerticalAlignment=VerticalAlignment.Center;DockPanel.SetDock(queueDay,Dock.Right);head.Children.Add(queueDay);
        var title=new TextBlock{Text=UiText.Get("player.queue.title")};title.SetResourceReference(StyleProperty,"PanelHeading");head.Children.Add(title);dock.Children.Add(head);
        Queue.Background=Brushes.Transparent;Queue.BorderThickness=new Thickness(0);Queue.Padding=new Thickness(6,2,6,8);
        ScrollViewer.SetHorizontalScrollBarVisibility(Queue,ScrollBarVisibility.Disabled);ScrollViewer.SetCanContentScroll(Queue,true);
        VirtualizingPanel.SetIsVirtualizing(Queue,true);VirtualizingPanel.SetVirtualizationMode(Queue,VirtualizationMode.Recycling);
        AutomationProperties.SetAutomationId(Queue,"WatchQueue");AutomationProperties.SetName(Queue,title.Text);
        Queue.ItemContainerStyle=QueueItemStyle();dock.Children.Add(Queue);queue.Child=dock;root.Children.Add(queue);
        return root;
    }
    private static Style QueueItemStyle()
    {
        var style=new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch));style.Setters.Add(new Setter(PaddingProperty,new Thickness(6)));
        style.Setters.Add(new Setter(FocusVisualStyleProperty,null));
        var bd=new FrameworkElementFactory(typeof(Border),"Bd");bd.SetValue(Border.CornerRadiusProperty,new CornerRadius(9));bd.SetValue(Border.BackgroundProperty,Brushes.Transparent);
        bd.SetValue(Border.BorderThicknessProperty,new Thickness(1.5));bd.SetValue(Border.BorderBrushProperty,Brushes.Transparent);
        bd.SetBinding(Border.PaddingProperty,new System.Windows.Data.Binding("Padding"){RelativeSource=System.Windows.Data.RelativeSource.TemplatedParent});
        bd.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template=new ControlTemplate(typeof(ListBoxItem)){VisualTree=bd};
        var hover=new Trigger{Property=IsMouseOverProperty,Value=true};hover.Setters.Add(new Setter(Border.BackgroundProperty,new DynamicResourceExtension("Raised2"),"Bd"));template.Triggers.Add(hover);
        var on=new Trigger{Property=ListBoxItem.IsSelectedProperty,Value=true};on.Setters.Add(new Setter(Border.BackgroundProperty,new DynamicResourceExtension("AccentTint"),"Bd"));template.Triggers.Add(on);
        var focus=new Trigger{Property=IsKeyboardFocusedProperty,Value=true};focus.Setters.Add(new Setter(Border.BorderBrushProperty,new DynamicResourceExtension("AccentFg"),"Bd"));template.Triggers.Add(focus);
        style.Setters.Add(new Setter(TemplateProperty,template));return style;
    }

    // ---------- presentation ----------
    internal void Present(string geometry,double length,double position,bool isPaused,double vol,bool isMuted,bool isReady,string status,string zoomLabel,bool offCenter,bool canPrev,bool canNext)
    {
        presenting=true;
        try
        {
            ready=isReady;paused=isPaused;muted=isMuted;duration=length;Status.Text=status;Status.Visibility=status.Length>0?Visibility.Visible:Visibility.Collapsed;
            // Video magnification (Ctrl+wheel on the picture, Ctrl+0 resets) is labelled apart from timeline zoom.
            bool zoomed=ready&&(zoomLabel!="100%"||offCenter);
            MediaGeometry.Text="Video "+zoomLabel+(offCenter?" (panned)":"")+" · Reset";
            ResolutionBadge.Visibility=zoomed?Visibility.Visible:Visibility.Collapsed;
            Seek.IsEnabled=ready&&length>0;Seek.Maximum=Math.Max(.01,length);if(!seeking)Seek.Value=Math.Clamp(position,0,Seek.Maximum);
            foreach(var b in new[]{watchPlay,quickPlay,advPlay})
            {
                if(b.IsEnabled!=ready)b.IsEnabled=ready;
                if((b.Content as VIcon)?.TagKey()!=(paused?"play":"pause")){b.Content=Glyph(paused?"play":"pause");string label=paused?"Play (Space)":"Pause (Space)";b.ToolTip=label;AutomationProperties.SetName(b,label);}
            }
            previous.IsEnabled=canPrev;next.IsEnabled=canNext;
            foreach(var r in speeds.Values.Concat(quickSpeeds.Values))r.IsEnabled=ready;
            foreach(var m in new[]{mute,advMute})
            {
                if((m.Content as VIcon)?.TagKey()!=(muted?"mute":"volume")){m.Content=Glyph(muted?"mute":"volume");m.ToolTip=muted?"Unmute":"Mute";AutomationProperties.SetName(m,muted?"Unmute":"Mute");}
                m.IsEnabled=ready;
            }
            volume.IsEnabled=advVolume.IsEnabled=ready;volume.Value=advVolume.Value=Math.Clamp(vol,0,100);
            fullscreen.IsEnabled=ready;if(advancedFullscreen!=null)advancedFullscreen.IsEnabled=ready;
            PresentClock(position);
        }
        finally{presenting=false;}
    }
    internal void PresentPosition(double position,double length)
    {
        presenting=true;
        try{duration=length;if(!seeking&&currentMode=="Watch")Seek.Value=Math.Clamp(position,0,Seek.Maximum);PresentClock(position);}
        finally{presenting=false;}
    }
    private void PresentClock(double position)
    {
        lastPosition=position;string now=Fmt.Time(position);string total="/ "+(duration>0?Fmt.Time(duration):"—");
        switch(currentMode)
        {
            case "Quick Edit":if(quickClock.Text!=now)quickClock.Text=now;break;
            case "Advanced":if(advClock.Text!=now)advClock.Text=now;if(advTotal.Text!=total)advTotal.Text=total;break;
            default:if(watchClock.Text!=now)watchClock.Text=now;if(watchTotal.Text!=total)watchTotal.Text=total;break;
        }
        UpdatePartBadge(position);
    }
    /// <summary>.vbadge: "Part A · 9.6 s" or "Not in any part · left out"; changes only when the containing part changes.</summary>
    private void UpdatePartBadge(double position)
    {
        var ranges=markerRanges;
        if(currentMode=="Watch"||currentEditor==null||ranges.Length<2||ranges.Length!=currentEditor.Parts.Parts.Length){if(PartBadge.Visibility!=Visibility.Collapsed)PartBadge.Visibility=Visibility.Collapsed;lastPartIndex=-2;return;}
        int selected=currentEditor.SelectedPart;
        int index=position>=ranges[selected].Start-1e-6&&position<=ranges[selected].End+1e-6?selected:Array.FindLastIndex(ranges,r=>position>=r.Start-1e-6&&position<=r.End+1e-6);
        if(index==lastPartIndex&&PartBadge.Visibility==Visibility.Visible)return;
        lastPartIndex=index;PartBadge.Visibility=Visibility.Visible;
        if(index>=0)
        {
            int color=currentEditor.Parts.Parts[index].Color;
            if(color==0)PartSwatch.SetResourceReference(Border.BackgroundProperty,"Warn");else PartSwatch.Background=EditorPalette.Range(color);
            PartText.Text=$"Part {index+1} of {ranges.Length} · {Fmt.Time(ranges[index].End-ranges[index].Start)}";
        }
        else{PartSwatch.Background=new SolidColorBrush(Color.FromRgb(0x6B,0x6B,0x7A));PartText.Text=EntireSource?"Outside kept parts":"Between parts · left out";}
    }
    /// <summary>Kept parts on the Watch scrub (.mk), from the actual edit selection.</summary>
    internal void SetMarkers(IReadOnlyList<MediaRange> ranges,EditorParts? parts=null)
    {
        double rulerExtraHeight=currentEditor?.TimelineExtraHeight??0;
        bool rulerHeightChanged=markerRulerExtraHeight!=rulerExtraHeight;
        markerRulerExtraHeight=rulerExtraHeight;
        markerRanges=ranges.ToArray();
        markerColors=parts?.Parts.Select(p=>p.Color).ToArray()??Enumerable.Range(0,ranges.Count).ToArray();
        LayoutMarkers();
        lastPartIndex=-2;
        UpdatePartBadge(lastPosition);
        if(rulerHeightChanged&&currentMode=="Advanced"&&currentEditor!=null&&
            ReferenceEquals(EditSlot.Content,currentEditor.AdvancedTimeline)&&motion.Current(editKey)==null)
        {
            ApplyEditRow();
            FitTimeline();
        }
    }
    private int[] markerColors=[];
    private MediaRange[] markerRanges=[];
    private double markerRulerExtraHeight;
    private void LayoutMarkers()
    {
        double width=markers.ActualWidth;
        int count=duration>0&&width>0 ? markerRanges.Length : 0;
        if(count==1&&markerRanges[0].Start<=0.001&&markerRanges[0].End>=duration-0.001)count=0;
        if(markers.Children.Count>count)markers.Children.RemoveRange(count,markers.Children.Count-count);
        for(int i=0;i<count;i++)
        {
            double a=Math.Clamp(markerRanges[i].Start/duration*width,0,Math.Max(0,width-1));
            double b=Math.Clamp(markerRanges[i].End/duration*width,0,width);
            if(i==markers.Children.Count)
            {
                var marker=NativeEditView.Swatch(markerColors[i],5);
                marker.Opacity=.55;
                markers.Children.Add(marker);
            }
            var mk=(Border)markers.Children[i];
            if(markerColors[i]==0)mk.SetResourceReference(Border.BackgroundProperty,"Warn");else mk.Background=EditorPalette.Range(markerColors[i]);
            mk.Width=Math.Min(width-a,Math.Max(1,b-a));
            Canvas.SetLeft(mk,a);Canvas.SetTop(mk,(markers.ActualHeight-5)/2);
        }
    }
    private double videoAspect;
    internal void SetVideoAspect(int width,int height){videoAspect=width>0&&height>0?(double)width/height:0;Fit.Aspect=videoAspect;}
    /// <summary>Playback auto-fit shapes the slot to the fitted picture; null restores the source aspect.</summary>
    internal void SetFittedAspect(double? aspect){Fit.Aspect=aspect is double a&&a>0&&videoAspect>0?a:videoAspect;}
    private FrameworkElement BuildSpeedSegment(string prefix,Dictionary<double,RadioButton> buttons)
    {
        var host=new Border{Margin=new Thickness(8,0,0,0)};host.SetResourceReference(StyleProperty,"EdSegHost");var seg=new StackPanel{Orientation=Orientation.Horizontal};host.Child=seg;
        foreach(var (value,label) in new[]{(.5,"0.5×"),(1d,"1×"),(2d,"2×")})
        {
            var r=new RadioButton{Content=label,GroupName=prefix+GetHashCode(),Padding=new Thickness(6,0,6,0)};r.SetResourceReference(StyleProperty,"EdSegButton");
            AutomationProperties.SetAutomationId(r,prefix+":"+value.ToString(CultureInfo.InvariantCulture));AutomationProperties.SetName(r,"Speed "+label);
            r.Checked+=(_,_)=>{if(!presenting&&ready)Requested?.Invoke("speed",value);};buttons[value]=r;seg.Children.Add(r);
        }
        AutomationProperties.SetName(host,"Playback speed");return host;
    }
    internal void SetSpeed(double speed)
    {
        bool before=presenting;presenting=true;
        try{foreach(var (v,r) in speeds.Concat(quickSpeeds))r.IsChecked=Math.Abs(v-speed)<.001;}finally{presenting=before;}
    }
    internal void PrepareForClipSwitch()
    {
        if(Seek.IsMouseCaptured)Seek.ReleaseMouseCapture();
        SetMarkers([]);SetSpeed(1);SetPlaybackOptions(false,false);
        SetVideoAspect(0,0);
        // Keep the realized rows/queue in place while clearing old clip facts.
        SetDetails(Details.Children.OfType<TextBlock>().Where((_,i)=>i%2==0).Select(t=>(t.Text,"\u2014")));
        Present("",0,0,true,100,false,false,"Opening video…","100%",false,false,false);
    }
    internal bool Loop=>loop;
    internal void SetDay(string text)=>queueDay.Text=text;

    // ---------- composition ----------
    internal void SetTier(EditorTier value){if(tier==value)return;tier=value;if(value==EditorTier.Compact)inspectorOpen=false;Apply(false);}
    /// <summary>
    /// Switches workspace content around the same live video slot. With <paramref name="animate"/> the transport,
    /// footer/timeline and side pane morph to their new sizes (interruptible, reduced-motion aware) while the
    /// native surface is re-placed every frame; nothing is recreated and the decoder is untouched.
    /// </summary>
    internal void SetMode(string mode,NativeEditView? editor,bool animate=false)
    {
        if(currentEditor!=null&&ReferenceEquals(currentEditor.QuickLead.Content,quickLead))currentEditor.QuickLead.Content=null;
        if(currentEditor!=null)currentEditor.Timeline.RangePreviewChanged-=PresentWorkingParts;
        ResetPartBadgeWidth();
        currentMode=mode;currentEditor=editor;lastPartIndex=-2;
        if(currentEditor!=null)currentEditor.Timeline.RangePreviewChanged+=PresentWorkingParts;
        if(mode=="Quick Edit"&&editor!=null)editor.QuickLead.Content=quickLead;
        if(editor!=null)SetMarkers(editor.Selection.Ranges,editor.Parts);
        Apply(animate);PresentClock(lastPosition);
    }
    private void PresentWorkingParts()
    {
        if(currentEditor==null)return;
        var timeline=currentEditor.Timeline;
        if(ReferenceEquals(timeline.VisualRanges,timeline.Ranges))ResetPartBadgeWidth();
        else if(double.IsNaN(PartBadge.Width)&&PartBadge.ActualWidth>0)
        {
            PartBadge.Width=PartBadge.ActualWidth;
            PartText.MaxWidth=PartText.ActualWidth;
        }
        SetMarkers(timeline.VisualRanges,currentEditor.Parts);
    }
    private void ResetPartBadgeWidth()
    {
        PartBadge.ClearValue(WidthProperty);
        PartText.ClearValue(MaxWidthProperty);
    }
    internal void SetVideoCropMode(bool active,bool locked=false)
    {
        CropDone.Visibility=CropLock.Visibility=active?Visibility.Visible:Visibility.Collapsed;
        CropLock.Content=locked?"Aspect: locked":"Aspect: free";
    }
    internal void ToggleInspector(){if(currentMode!="Advanced")return;inspectorOpen=!inspectorOpen;Apply(true);}
    internal void ShowInspector(){if(inspectorOpen)return;inspectorOpen=true;Apply(true);}
    internal bool InspectorVisible=>currentMode=="Advanced"&&inspectorOpen;
    // Width changes and fullscreen must never create a second editor or restart the player.
    internal void SetFullscreen(bool value)
    {
        videoFullscreen=value;
        string label=value?"Exit full screen (Esc)":"Full screen (F)";
        AutomationProperties.SetName(fullscreen,label);
        fullscreen.ToolTip=label;
        trimButton.Visibility=value?Visibility.Collapsed:Visibility.Visible;
        Apply(false);
    }
    internal void ReleaseMediaSession()
    {
        motion.Complete();
        if(currentEditor!=null&&ReferenceEquals(currentEditor.QuickLead.Content,quickLead))currentEditor.QuickLead.Content=null;
        if(currentEditor!=null)currentEditor.Timeline.RangePreviewChanged-=PresentWorkingParts;
        currentEditor=null;EditSlot.Content=null;SideHost.Content=null;inspectorHost.Child=null;TransportHost.Content=null;
        Requested=null;VideoRectChanged=null;LayoutFrame=null;
        Queue.Items.Clear();Details.Children.Clear();markers.Children.Clear();
    }
    private double DefaultInspectorWidth=>tier==EditorTier.Wide?316:276;
    private double InspectorWidth=>inspectorWidth is double w?EditorLayoutMath.ClampInspector(UpperWorkspace.ActualWidth>0?UpperWorkspace.ActualWidth:1200,w):DefaultInspectorWidth;
    private void Apply()=>Apply(false);
    private void Apply(bool animate)
    {
        animate&=IsLoaded&&ActualHeight>0&&!LayoutMotion.ReducedMotion;
        if(!animate)motion.Complete();
        presenting=true;
        try
        {
            bool edit=currentMode!="Watch"&&currentEditor!=null&&!videoFullscreen;
            bool advanced=edit&&currentMode=="Advanced";
            bool watching = !videoFullscreen && currentMode == "Watch";
            bool side = watching && (showQueue ?? tier == EditorTier.Wide);
            queueToggle.Visibility = watching ? Visibility.Visible : Visibility.Collapsed;
            queueToggle.IsChecked = side;
            bool inspector=advanced&&inspectorOpen;
            inspectorToggle.IsChecked=inspector;
            foreach(var l in tierLabels)l.Visibility=tier==EditorTier.Compact?Visibility.Collapsed:Visibility.Visible;
            double width=LayoutRoot.ActualWidth>0?LayoutRoot.ActualWidth:ActualWidth;
            // Transport row under the stage (.pctl / .adv-tp).
            Morph(TransportHost,transportKey,videoFullscreen||currentMode=="Watch"?watchTransport:advanced?advancedTransport:null,animate,
                h=>TransportHost.Height=h,()=>TransportHost.Height=double.NaN,width);
            // Side pane: Watch details/queue or the Advanced inspector.
            FrameworkElement? sideContent=null;
            if(inspector)
            {
                inspectorHost.Width=InspectorWidth;
                if(!ReferenceEquals(inspectorHost.Child,currentEditor!.Inspector))inspectorHost.Child=currentEditor.Inspector;
                sideContent=inspectorHost;
            }
            else if(side)sideContent=watchSide;
            MorphSide(sideContent,animate);
            inspectorGrip.Visibility=inspector?Visibility.Visible:Visibility.Collapsed;
            Stage.Margin=new Thickness(videoFullscreen?0:12,0,advanced&&inspector?0:videoFullscreen?0:12,0);
            Stage.CornerRadius=new CornerRadius(videoFullscreen?0:12);
            // Footer (.qe-bottom) or timeline (.tl).
            FrameworkElement? surface=edit?advanced?currentEditor!.AdvancedTimeline:currentEditor!.QuickFooter:null;
            if(surface!=null)currentEditor!.SetTier(tier);
            timelineGrip.Visibility=advanced?Visibility.Visible:Visibility.Collapsed;
            MorphEdit(surface,advanced,animate,width);
            FitTimeline();
        }
        finally{presenting=false;}
        UpdatePartBadge(lastPosition);
    }
    /// <summary>Short fade for newly shown WPF content (never the native video surface).</summary>
    private static void FadeIn(UIElement e)
    {
        e.Opacity=1;if(LayoutMotion.ReducedMotion)return;
        e.BeginAnimation(OpacityProperty,new System.Windows.Media.Animation.DoubleAnimation(0,1,TimeSpan.FromMilliseconds(TransitionMs*.8)){FillBehavior=System.Windows.Media.Animation.FillBehavior.Stop});
    }
    private static double Natural(FrameworkElement host,double width)
    {
        host.Measure(new Size(Math.Max(1,width),double.PositiveInfinity));return host.DesiredSize.Height;
    }
    /// <summary>Content swap for a vertically sized host: new content appears at once, the height eases between sizes.</summary>
    private void Morph(ContentControl host,object key,FrameworkElement? content,bool animate,Action<double> apply,Action release,double width)
    {
        if(ReferenceEquals(host.Content,content)&&motion.Current(key)==null)return;
        double from=host.ActualHeight;
        if(!animate||!host.IsVisible){motion.Cancel(key);host.Content=content;release();host.VerticalContentAlignment=VerticalAlignment.Stretch;return;}
        bool incoming=content!=null&&!ReferenceEquals(host.Content,content);
        if(content!=null)host.Content=content;
        release();double to=content==null?0:Natural(host,width);
        host.VerticalContentAlignment=VerticalAlignment.Top;
        if(incoming)FadeIn(content!);
        motion.Animate(key,from,to,apply,()=>{if(content==null)host.Content=null;release();host.VerticalContentAlignment=VerticalAlignment.Stretch;},TransitionMs);
    }
    private void MorphSide(FrameworkElement? content,bool animate)
    {
        double to=content==null?0:content.Width+content.Margin.Left+content.Margin.Right;
        void Release(){SideColumn.Width=GridLength.Auto;if(!ReferenceEquals(SideHost.Content,inspectorHost))inspectorHost.Child=null;}
        if(ReferenceEquals(SideHost.Content,content)&&motion.Current(sideKey)==null){SideColumn.Width=GridLength.Auto;return;}
        double from=SideHost.Content==null?0:SideColumn.ActualWidth;
        if(!animate){motion.Cancel(sideKey);SideHost.Content=content;Release();return;}
        bool incoming=content!=null&&!ReferenceEquals(SideHost.Content,content);
        if(content!=null)SideHost.Content=content;
        if(incoming)FadeIn(content!);
        motion.Animate(sideKey,from,to,v=>SideColumn.Width=new GridLength(Math.Max(0,v)),()=>{if(content==null)SideHost.Content=null;Release();},TransitionMs);
    }
    private void MorphEdit(FrameworkElement? surface,bool advanced,bool animate,double width)
    {
        double from=EditSlot.Visibility==Visibility.Visible?EditSlot.ActualHeight:0;
        bool incoming=surface!=null&&!ReferenceEquals(EditSlot.Content,surface);
        if(surface!=null){if(incoming)EditSlot.Content=surface;EditSlot.Visibility=Visibility.Visible;}
        void Release()
        {
            if(surface==null){EditSlot.Content=null;EditSlot.Visibility=Visibility.Collapsed;}
            EditSlot.VerticalContentAlignment=VerticalAlignment.Stretch;ApplyEditRow();
        }
        bool changing=incoming||surface==null&&EditSlot.Content!=null;
        if(!animate||!IsVisible||ActualWidth<=0||LayoutMotion.ReducedMotion||!changing){if(!changing&&motion.Current(editKey)!=null)return;motion.Cancel(editKey);Release();return;}
        double to=0;
        if(surface!=null)
        {
            if(advanced&&timelineHeight is double h)to=ClampTimelineHeight(h);
            else{EditRow.MaxHeight=double.PositiveInfinity;to=Math.Min(Natural(EditSlot,width),advanced?MaxDefaultTimeline:double.PositiveInfinity);}
        }
        EditSlot.VerticalContentAlignment=VerticalAlignment.Top;
        if(incoming)FadeIn(surface!);
        motion.Animate(editKey,from,to,v=>{EditRow.MaxHeight=double.PositiveInfinity;EditRow.Height=new GridLength(Math.Max(0,v));},Release,TransitionMs);
    }
    // ---------- dividers ----------
    /// <summary>Height the timeline row may use: everything below the transport (the divider itself has zero net height).</summary>
    private double TimelineSpace=>Math.Max(0,LayoutRoot.ActualHeight-TransportHost.ActualHeight);
    private double MinTimelineHeight=>EditorLayoutMath.MinTimeline+(currentEditor?.TimelineExtraHeight??0);
    /// <summary>Default space after reserving the ruler and the stage, where the viewport allows both.</summary>
    private double MaxDefaultTimeline=>ClampTimelineHeight(double.MaxValue);
    private double ClampTimelineHeight(double requested)=>EditorLayoutMath.ClampTimeline(TimelineSpace,requested,MinTimelineHeight);
    private void ApplyEditRow()
    {
        bool advanced=currentMode=="Advanced"&&currentEditor!=null&&!videoFullscreen&&EditSlot.Content!=null;
        if(advanced&&timelineHeight is double h){EditRow.MaxHeight=double.PositiveInfinity;EditRow.Height=new GridLength(ClampTimelineHeight(h));}
        else{EditRow.Height=GridLength.Auto;EditRow.MaxHeight=advanced&&LayoutRoot.ActualHeight>0?MaxDefaultTimeline:double.PositiveInfinity;}
    }
    // Same anchored drag path for the Thumb and owned nonphysical qualification.
    internal void BeginTimelineDrag(){motion.Cancel(editKey);timelineDragStart=EditSlot.ActualHeight;}
    internal void MoveTimelineDrag(double dy){if(timelineDragStart is double start)SetTimelineHeight(start-dy);}
    internal void FinishTimelineDrag(){timelineDragStart=null;FitTimeline();}
    internal void BeginInspectorDrag(){motion.Cancel(sideKey);inspectorDragStart=inspectorHost.ActualWidth;}
    internal void MoveInspectorDrag(double dx){if(inspectorDragStart is double start)SetInspectorWidth(start-dx);}
    internal void FinishInspectorDrag()=>inspectorDragStart=null;
    private void ResizeTimeline(double change)
    {
        if(currentMode!="Advanced"||EditSlot.Content==null)return;motion.Cancel(editKey);
        SetTimelineHeight((timelineHeight??EditSlot.ActualHeight)+change);FitTimeline();
    }
    private void SetTimelineHeight(double requested)
    {
        if(currentMode!="Advanced"||EditSlot.Content==null)return;
        var next=ClampTimelineHeight(requested);
        if(timelineHeight is double h&&Math.Abs(h-next)<.5)return;
        timelineHeight=next;ApplyEditRow();
        AutomationProperties.SetItemStatus(timelineGrip,$"Timeline {Math.Round(timelineHeight.Value)} DIP");
    }
    /// <summary>Double-click / Home: back to the content-sized default proportions.</summary>
    internal void ResetTimeline()
    {
        if(timelineHeight==null)return;double from=EditSlot.ActualHeight;timelineHeight=null;
        AutomationProperties.SetItemStatus(timelineGrip,"Default timeline height");
        ApplyEditRow();FitTimeline();
        if(currentMode!="Advanced"||EditSlot.Content==null||!IsVisible||ActualWidth<=0||LayoutMotion.ReducedMotion)return;
        double to=Math.Min(Natural(EditSlot,LayoutRoot.ActualWidth),MaxDefaultTimeline);
        motion.Animate(editKey,from,to,v=>{EditRow.MaxHeight=double.PositiveInfinity;EditRow.Height=new GridLength(Math.Max(0,v));},ApplyEditRow,TransitionMs);
    }
    private void ResizeInspector(double change)
    {
        if(!InspectorVisible)return;motion.Cancel(sideKey);
        SetInspectorWidth((inspectorWidth??inspectorHost.ActualWidth)+change);
    }
    private void SetInspectorWidth(double requested)
    {
        if(!InspectorVisible)return;
        var next=EditorLayoutMath.ClampInspector(UpperWorkspace.ActualWidth,requested);
        if(inspectorWidth is double w&&Math.Abs(w-next)<.5)return;
        inspectorWidth=next;
        inspectorHost.Width=inspectorWidth.Value;SideColumn.Width=GridLength.Auto;
        AutomationProperties.SetItemStatus(inspectorGrip,$"Inspector {Math.Round(inspectorWidth.Value)} DIP");
    }
    internal void ResetInspector()
    {
        if(inspectorWidth==null)return;inspectorWidth=null;AutomationProperties.SetItemStatus(inspectorGrip,"Default inspector width");
        if(!InspectorVisible)return;
        motion.Animate(sideKey,inspectorHost.ActualWidth,DefaultInspectorWidth,v=>inspectorHost.Width=v,null,TransitionMs);
    }
    /// <summary>
    /// Stem lanes: content-sized by default (.tl flex:none, 54 DIP rows compressed only to keep the stage minimum);
    /// with a divider height they share the timeline row (up to 96 DIP) and scroll once at the 34 DIP minimum.
    /// </summary>
    private void FitTimeline()
    {
        if(currentMode!="Advanced"||currentEditor==null||ActualHeight<=0||timelineDragStart!=null)return;
        int stems=currentEditor.StemCount;if(stems==0)return;
        if(timelineHeight is double requested)
        {
            double h=ClampTimelineHeight(requested);
            currentEditor.SetLaneHeight(Math.Floor((h-currentEditor.TimelineChrome)/stems)-3);return;
        }
        double transport=advancedWrapped?Math.Max(80,advancedRows.ActualHeight):42,card=10+12+10+8+NativeTimeline.RulerHeight+currentEditor.TimelineExtraHeight+36+currentEditor.SoundRowCount*NativeExternalSoundLane.StripHeight,minStage=EditorLayoutMath.MinStage;
        double row=Math.Floor((ActualHeight-minStage-transport-card)/stems)-3;
        currentEditor.SetLaneHeight(Math.Clamp(row,NativeEditView.MinStemRow,NativeEditView.StemRow));
    }
    internal void SetDetails(IEnumerable<(string Key,string Value)> values)
    {
        var facts=values.ToArray();
        if(Details.Children.Count==facts.Length*2&&facts.Select((f,i)=>Details.Children[i*2] is TextBlock key&&key.Text==f.Key&&Details.Children[i*2+1] is TextBlock).All(x=>x))
        {
            for(int row=0;row<facts.Length;row++){var value=(TextBlock)Details.Children[row*2+1];value.Text=facts[row].Value;value.ToolTip=facts[row].Value;}
            return;
        }
        Details.Children.Clear();Details.RowDefinitions.Clear();Details.ColumnDefinitions.Clear();
        Details.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});Details.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        int i=0;
        foreach(var (key,value) in facts)
        {
            Details.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var k=new TextBlock{Text=key,FontSize=12,Margin=new Thickness(0,i>0?6:0,12,0)};k.SetResourceReference(TextBlock.ForegroundProperty,"Fg3");
            var v=new TextBlock{Text=value,TextTrimming=TextTrimming.CharacterEllipsis,TextAlignment=TextAlignment.Right,FontSize=12,Margin=new Thickness(0,i>0?6:0,0,0),ToolTip=value};v.SetResourceReference(TextBlock.ForegroundProperty,"Fg1");
            Grid.SetRow(k,i);Grid.SetRow(v,i);Grid.SetColumn(v,1);Details.Children.Add(k);Details.Children.Add(v);i++;
        }
    }
}
