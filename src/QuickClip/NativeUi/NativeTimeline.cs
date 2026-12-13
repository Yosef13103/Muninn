using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using QuickClip.Media;

namespace QuickClip.NativeUi;

internal static class NativeRangeMath
{
    internal static MediaRange Drag(MediaRange original, double delta, int part, double low, double high, IReadOnlyList<double> snap, double tolerance)
    {
        double Near(double v)
        {
            double best=v, distance=double.PositiveInfinity;
            foreach(double point in snap){double d=Math.Abs(point-v);if(d<distance){best=point;distance=d;}}
            return distance<=tolerance?best:v;
        }
        if(part==0)return original with { Start=Math.Min(original.End-MediaRanges.MinLength,Math.Max(low,Near(original.Start+delta))) };
        if(part==1)return original with { End=Math.Min(high,Math.Max(original.Start+MediaRanges.MinLength,Near(original.End+delta))) };
        double a=Near(original.Start+delta)-original.Start,b=Near(original.End+delta)-original.End;
        double shift=Math.Clamp(Math.Abs(a-delta)>=Math.Abs(b-delta)?a:b,low-original.Start,high-original.End);
        return new(original.Start+shift,original.End+shift);
    }
}

/// <summary>
/// Range and stem colours. The first range keeps the original QuickClip selection colour (warning amber);
/// further retained ranges are independently coloured. Stems use the original AudioTrack palette by ordinal.
/// </summary>
internal static class EditorPalette
{
    private static readonly Color[] Ranges=[Hex("#F0B44C"),Hex("#2DD4BF"),Hex("#FB7185"),Hex("#A78BFA"),Hex("#A3E635"),Hex("#38BDF8"),Hex("#F472B6"),Hex("#60A5FA"),Hex("#F97316"),Hex("#34D399")];
    private static readonly Color[] Stems=[Hex("#4CC2FF"),Hex("#6CCB5F"),Hex("#FF8C42"),Hex("#C586F7"),Hex("#F7D046"),Hex("#FF6B9A")];
    private static readonly Brush[] RangeInk=Ranges.Select(c=>Freeze(new SolidColorBrush(c))).ToArray();
    private static readonly Brush[] RangeMuted=Ranges.Select(c=>Freeze(new SolidColorBrush(Color.FromArgb(0xA0,c.R,c.G,c.B)))).ToArray();
    private static readonly Brush[] RangeFillOn=Ranges.Select(c=>Freeze(new SolidColorBrush(Color.FromArgb(0x30,c.R,c.G,c.B)))).ToArray();
    private static readonly Brush[] RangeFillOff=Ranges.Select(c=>Freeze(new SolidColorBrush(Color.FromArgb(0x1C,c.R,c.G,c.B)))).ToArray();
    private static readonly Brush[] StemInk=Stems.Select(c=>Freeze(new SolidColorBrush(c))).ToArray();
    internal static Color Hex(string value)=>(Color)ColorConverter.ConvertFromString(value)!;
    internal static T Freeze<T>(T brush)where T:Freezable{brush.Freeze();return brush;}
    /// <summary>Range colour; the first range follows the theme warning token like the original selection.</summary>
    internal static Brush Range(int index,FrameworkElement? scope=null)=>index%Ranges.Length==0&&scope?.TryFindResource("Warn") is SolidColorBrush warn?warn:RangeInk[index%RangeInk.Length];
    internal static Brush RangeEdge(int index,bool selected,FrameworkElement? scope=null)=>selected?Range(index,scope):RangeMuted[index%RangeMuted.Length];
    internal static Brush RangeFill(int index,bool selected)=>(selected?RangeFillOn:RangeFillOff)[index%RangeFillOn.Length];
    internal static Brush Stem(int ordinal)=>StemInk[ordinal%StemInk.Length];
    internal static string RangeName(int index)=>(index+1).ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Shared view model for the ruler and the stem lanes (UI thread): duration, retained ranges, selected range,
/// playhead and the zoomed view. <see cref="Changed"/> redraws static content; <see cref="PositionChanged"/>
/// moves only the playhead visuals.
/// </summary>
internal sealed class TimelineModel
{
    internal const double MinSpan=.25;
    internal double Duration{get;private set;}
    internal double Position{get;private set;}
    internal MediaRange[] Ranges{get;private set;}=[];
    internal int Selected{get;private set;}
    internal double ViewStart{get;private set;}
    internal double ViewEnd{get;private set;}=1;
    internal double ViewSpan=>ViewEnd-ViewStart;
    internal bool Snap{get;set;}=true;
    internal (double Seconds,string Label)[] Bookmarks{get;private set;}=[];
    internal bool Zoomed=>Duration>0&&ViewSpan<Duration-.001;
    internal event Action? Changed;
    internal event Action? PositionChanged;
    // Visual-only working geometry shared by both rulers and all audio lanes.
    // Never publish these ranges as committed parts or trigger playback scope.
    private MediaRange[]? previewRanges;
    internal IReadOnlyList<MediaRange> VisualRanges=>previewRanges??Ranges;
    internal event Action? RangePreviewChanged;
    internal void SetRangePreview(MediaRange[]? ranges)
    {
        if(ReferenceEquals(previewRanges,ranges))return;
        previewRanges=ranges;
        RangePreviewChanged?.Invoke();
    }
    internal void SetDuration(double duration)
    {
        duration=Math.Max(.001,duration);if(Math.Abs(duration-Duration)<.0005)return;
        bool full=!Zoomed;Duration=duration;if(full){ViewStart=0;ViewEnd=duration;}ClampView();Changed?.Invoke();
    }
    internal bool IndependentParts{get;private set;}
    private int[] colors=[];
    internal int ColorAt(int i)=>IndependentParts?colors[i]:i;
    internal void SetParts(EditorParts parts){IndependentParts=true;Ranges=parts.Ranges;colors=parts.Parts.Select(p=>p.Color).ToArray();Selected=parts.SelectedIndex;Changed?.Invoke();}
    internal void SetRanges(MediaRange[] ranges){IndependentParts=false;Ranges=ranges.ToArray();Selected=Math.Clamp(Selected,0,Math.Max(0,Ranges.Length-1));Changed?.Invoke();}
    internal void Select(int index){index=Math.Clamp(index,0,Math.Max(0,Ranges.Length-1));if(index==Selected)return;Selected=index;Changed?.Invoke();}
    internal void SetPosition(double t){t=Math.Clamp(double.IsFinite(t)?t:0,0,Duration);if(t==Position)return;Position=t;PositionChanged?.Invoke();}
    internal void SetBookmarks((double Seconds,string Label)[] marks){Bookmarks=marks;Changed?.Invoke();}
    internal void SetView(double start,double end)
    {
        if(Duration<=0)return;double span=Math.Clamp(end-start,Math.Min(MinSpan,Duration),Duration);
        double oldStart=ViewStart,oldEnd=ViewEnd;ViewStart=start;ViewEnd=start+span;ClampView();
        if(ViewStart!=oldStart||ViewEnd!=oldEnd)Changed?.Invoke();
    }
    internal void ZoomAt(double anchor,double factor)
    {
        if(Duration<=0||!double.IsFinite(factor)||factor<=0)return;
        double span=Math.Clamp(ViewSpan*factor,Math.Min(MinSpan,Duration),Duration),ratio=ViewSpan>0?(anchor-ViewStart)/ViewSpan:.5;
        SetView(anchor-ratio*span,anchor-ratio*span+span);
    }
    internal void Pan(double seconds)=>SetView(ViewStart+seconds,ViewEnd+seconds);
    internal void Fit()=>SetView(0,Duration);
    /// <summary>Pages the view so the playhead stays visible while playing (original Follow).</summary>
    internal void Follow(double t){if(!Zoomed)return;if(t>ViewEnd||t<ViewStart)SetView(t-ViewSpan*.05,t+ViewSpan*.95);}
    private void ClampView()
    {
        double span=ViewEnd-ViewStart;
        if(ViewStart<0){ViewStart=0;ViewEnd=span;}
        if(ViewEnd>Duration){ViewEnd=Duration;ViewStart=Math.Max(0,Duration-span);}
    }
    internal double TimeToX(double t,double width)=>ViewSpan<=0?0:(t-ViewStart)/ViewSpan*width;
    internal double XToTime(double x,double width)=>width<=0?0:Math.Clamp(ViewStart+x/width*ViewSpan,0,Duration);
    internal int RangeAt(double t)
    {
        bool Contains(int i)=>t>=Ranges[i].Start&&t<=Ranges[i].End;
        if(IndependentParts&&Ranges.Length>0&&Contains(Selected))return Selected;
        if(IndependentParts){for(int i=Ranges.Length-1;i>=0;i--)if(Contains(i))return i;}
        else{for(int i=0;i<Ranges.Length;i++)if(Contains(i))return i;}
        return -1;
    }
    /// <summary>Shared wheel: Ctrl zooms around the pointer, Shift pans; ordinary wheel input is left to the container.</summary>
    internal bool Wheel(ModifierKeys modifiers,int delta,double x,double width)
    {
        if(Duration<=0||width<=0||delta==0)return false;double steps=delta/120d;
        if((modifiers&ModifierKeys.Control)!=0)ZoomAt(XToTime(Math.Clamp(x,0,width),width),Math.Pow(.8,steps));
        else if((modifiers&ModifierKeys.Shift)!=0)Pan(-steps*ViewSpan*.15);
        else return false;
        return true;
    }
}

/// <summary>
/// Time ruler (original QuickClip TimelineBar): ticks and labels, retained ranges drawn as coloured fills with
/// edge handles, outside shade, bookmarks and the playhead. Gestures: drag empty or inside a range = scrub
/// (intermediate seeks, final on release or capture loss); drag an edge = trim; Shift+drag selected part = move;
/// Ctrl+drag = pan; Ctrl+wheel = zoom; Shift+wheel = pan; Esc cancels. The playhead is a separate DrawingVisual.
/// </summary>
internal sealed class NativeTimeline : FrameworkElement
{
    internal const double RulerHeight=44,Grab=7;
    // Keep the standard ruler height for current drafts. Legacy drafts may
    // have more lanes and keep the same space per lane and below the strips.
    internal const double IndicatorTop=3;
    // Current drafts use the approved five-DIP pitch. Old drafts with more
    // than five simultaneous lanes retain a compact, fully targetable layout.
    internal static double IndicatorPitch(int count)=>count<=5?5:Math.Min(4,17/Math.Clamp(count,1,10d));
    internal static double HeightForRanges(int count)=>RulerHeight+
        Math.Max(0,count*IndicatorPitch(count)-15);
    internal static Rect IndicatorRect(int row,double x1,double x2,double width,bool selected,int count)
    {
        double pitch=IndicatorPitch(count);
        double left=Math.Clamp(x1+1,0,width),right=Math.Clamp(x2-1,0,width);
        return new(left,IndicatorTop+row*pitch,Math.Max(0,right-left),
            selected?pitch:count<=5?4:pitch-.2);
    }
    private readonly record struct Strip(Rect Body,Rect In,Rect Out);
    // Approved V2.2 greedy packing: original part order, strictly overlapping
    // intervals never share a row; disjoint or touching intervals may reuse it.
    internal static int[] IndicatorRows(IReadOnlyList<MediaRange> ranges)
    {
        var rows=new int[ranges.Count];
        for(int i=0;i<ranges.Count;i++)
        {
            int row=0;
            while(Enumerable.Range(0,i).Any(j=>rows[j]==row&&
                ranges[i].Start<ranges[j].End-1e-9&&ranges[j].Start<ranges[i].End-1e-9))row++;
            rows[i]=row;
        }
        return rows;
    }
    private static int RowCount(int[] rows)=>rows.Length==0?0:rows.Max()+1;
    internal static double HeightForParts(IReadOnlyList<MediaRange> ranges)=>HeightForRanges(RowCount(IndicatorRows(ranges)));
    private int[] stripRows=[];
    private int StripCount=>model.IndependentParts?model.VisualRanges.Count:0;
    private int StripLaneCount=>RowCount(stripRows);
    private double StripBottom=>IndicatorTop+StripLaneCount*IndicatorPitch(StripLaneCount);
    private void UpdateStripRows()=>stripRows=model.IndependentParts?IndicatorRows(model.VisualRanges):[];
    private void UpdatePreviewGeometry()
    {
        UpdateStripRows();
        double height=HeightForRanges(StripLaneCount);
        if(Height!=height)Height=height;
        InvalidateVisual();
    }

    private Strip GetStrip(int index,MediaRange range,double width)
    {
        double start=model.TimeToX(range.Start,width),end=model.TimeToX(range.End,width);
        var body=IndicatorRect(stripRows[index],start,end,width,index==model.Selected,StripLaneCount);
        bool showIn=start>=0&&start<=width,showOut=end>=0&&end<=width;
        double size=Math.Min(5,width/2);
        double left=Math.Clamp(start,0,width-size),right=Math.Clamp(end-size,0,width-size);
        if(showIn&&showOut&&body.Width<2*size)
        {
            // Keep both ends legible and targetable when their projected time
            // interval is narrower than the two handles.
            double middle=Math.Clamp(start+(end-start)/2,size,width-size);
            left=middle-size;
            right=middle;
        }
        var handleIn=showIn?new Rect(left,body.Y,size,body.Height):Rect.Empty;
        var handleOut=showOut?new Rect(right,body.Y,size,body.Height):Rect.Empty;
        return new(body,handleIn,handleOut);
    }
    private static readonly double[] TickSteps=[0.01,0.02,0.05,0.1,0.2,0.5,1,2,5,10,15,30,60,120,300,600,900,1800,3600,7200];
    private static readonly Brush OutsideShade=EditorPalette.Freeze(new SolidColorBrush(Color.FromArgb(0x99,0,0,0)));
    private static readonly Typeface LabelFace=new(new FontFamily("Segoe UI"),FontStyles.Normal,FontWeights.Normal,FontStretches.Normal);
    private readonly DrawingVisual playheadVisual=new();
    private readonly TimelineModel model;
    private int highlighted=-1;
    private static readonly DependencyProperty SelectionPulseProperty=DependencyProperty.Register(
        "SelectionPulse",typeof(double),typeof(NativeTimeline),
        new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    private void ModelChanged()
    {
        UpdatePreviewGeometry();
        if(highlighted!=model.Selected)
        {
            highlighted=model.Selected;
            BeginAnimation(SelectionPulseProperty,null);
            if(IsVisible&&!LayoutMotion.ReducedMotion)
                BeginAnimation(SelectionPulseProperty,new DoubleAnimation(1,0,TimeSpan.FromMilliseconds(160))
                    {FillBehavior=FillBehavior.Stop,EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}});
        }
        InvalidateVisual();
    }
    private enum Gesture{None,Scrub,Trim,Move,Pan}
    private Gesture gesture;
    private int gestureRange,gestureEdge;
    private MediaRange[]? original;
    private MediaRange[] working=[];
    private double startX,startViewStart,startPosition,grabOffset;
    private bool finishing;
    internal event Action<double,bool>? Scrub;
    internal event Action<MediaRange[]>? Commit;
    internal event Action<int>? Selected;
    /// <summary>Right-click (or the context-menu key) at a ruler time: part actions menu.</summary>
    internal event Action<double>? MenuRequested;
    protected override int VisualChildrenCount=>1;
    protected override Visual GetVisualChild(int index)=>index==0?playheadVisual:throw new ArgumentOutOfRangeException(nameof(index));
    internal NativeTimeline(TimelineModel model)
    {
        this.model=model;AddVisualChild(playheadVisual);
        UpdateStripRows();Height=HeightForRanges(StripLaneCount);Focusable=true;FocusVisualStyle=null;ClipToBounds=true;SnapsToDevicePixels=true;Cursor=Cursors.Hand;
        AutomationProperties.SetAutomationId(this,"NativeTimeline");
        AutomationProperties.SetName(this,"Timeline: drag to scrub, drag a range edge to trim, Shift+drag to move the selected part, Ctrl+wheel to zoom, right-click for part actions");
        // Both rulers repack the live working intervals, including crossing and
        // leaving overlap, before the gesture commits. Capture remains bound to
        // the original part index and horizontal pointer delta, not its row.
        highlighted=model.Selected;model.Changed+=ModelChanged;model.PositionChanged+=DrawPlayhead;model.RangePreviewChanged+=UpdatePreviewGeometry;
    }
    internal bool Gesturing=>gesture!=Gesture.None;
    protected override AutomationPeer OnCreateAutomationPeer()=>new TimelinePeer(this);
    private sealed class TimelinePeer(NativeTimeline owner):FrameworkElementAutomationPeer(owner),IRangeValueProvider
    {
        protected override string GetClassNameCore()=>"NativeTimeline";
        protected override AutomationControlType GetAutomationControlTypeCore()=>AutomationControlType.Slider;
        protected override bool IsControlElementCore()=>true;
        protected override bool IsContentElementCore()=>true;
        public override object? GetPattern(PatternInterface pattern)=>pattern==PatternInterface.RangeValue?this:base.GetPattern(pattern);
        public bool IsReadOnly=>!owner.IsEnabled||owner.model.Duration<=0;
        public double LargeChange=>5;
        public double SmallChange=>.1;
        public double Maximum=>Math.Max(0,owner.model.Duration);
        public double Minimum=>0;
        public double Value=>Math.Clamp(owner.model.Position,0,Maximum);
        public void SetValue(double value)
        {
            if(IsReadOnly)throw new ElementNotEnabledException();
            if(!double.IsFinite(value)||value<Minimum||value>Maximum)throw new ArgumentOutOfRangeException(nameof(value));
            owner.Scrub?.Invoke(value,true);
        }
    }
    private Brush Ink(string key,Brush fallback)=>TryFindResource(key) as Brush??fallback;
    protected override void OnRender(DrawingContext dc)
    {
        double w=ActualWidth,h=ActualHeight;if(w<2||h<2)return;
        dc.DrawRoundedRectangle(Ink("Raised",Brushes.DimGray),null,new Rect(0,0,w,h),4,4);
        if(model.Duration<=0)return;
        var ranges=model.VisualRanges;
        // Shade everything outside the retained ranges.
        double gapStart=0;
        foreach(var r in ranges.OrderBy(r=>r.Start)){Shade(dc,gapStart,r.Start,w,h);gapStart=Math.Max(gapStart,r.End);}
        Shade(dc,gapStart,model.Duration,w,h);
        foreach(int i in Enumerable.Range(0,ranges.Count).OrderBy(i=>i==model.Selected?1:0))
        {
            bool on=i==model.Selected;double xi=model.TimeToX(ranges[i].Start,w),xo=model.TimeToX(ranges[i].End,w);
            var sel=new Rect(new Point(Math.Clamp(xi,0,w),0),new Point(Math.Clamp(xo,0,w),h));
            if(sel.Width>0)dc.DrawRectangle(EditorPalette.RangeFill(model.ColorAt(i),on),null,sel);
            var edge=EditorPalette.RangeEdge(model.ColorAt(i),on,this);
            if(on&&sel.Width>0)
            {
                // A narrow selected outline plus a brief inner pulse; handles stay on top.
                double alpha=(double)GetValue(SelectionPulseProperty);
                var accent=edge.Clone();accent.Opacity=.65+.35*alpha;
                dc.DrawRectangle(null,new Pen(accent,1.5),new Rect(sel.X+.75,.75,Math.Max(0,sel.Width-1.5),Math.Max(0,h-1.5)));
            }
            // Brackets are drawn after ticks/fills, before the independently
            // targetable packed strips. The selected pair always stays on top.
        }
        double dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var tickBrush=Ink("Fg3",Brushes.Gray).Clone();tickBrush.Opacity=.55;tickBrush.Freeze();var tickPen=new Pen(tickBrush,1);tickPen.Freeze();var label=Ink("Fg2",Brushes.Silver);
        double step=TickSteps.FirstOrDefault(s=>s/model.ViewSpan*w>=80,TickSteps[^1]),minor=step/5;
        for(double t=Math.Floor(model.ViewStart/minor)*minor;t<=model.ViewEnd+minor;t+=minor)
        {
            double x=Math.Round(model.TimeToX(t,w))+.5;if(x<0||x>w)continue;bool major=Math.Abs(t/step-Math.Round(t/step))<1e-6;
            dc.DrawLine(tickPen,new Point(x,h-(major?12:6)),new Point(x,h));
            if(major){var ft=new FormattedText(Label(t,step),CultureInfo.InvariantCulture,FlowDirection.LeftToRight,LabelFace,10.5,label,dpi);dc.DrawText(ft,new Point(x+3,h-12-ft.Height+2));}
        }
        foreach(int i in Enumerable.Range(0,ranges.Count).OrderBy(i=>i==model.Selected?1:0))
        {
            bool selected=i==model.Selected;
            var range=ranges[i];
            double xi=model.TimeToX(range.Start,w),xo=model.TimeToX(range.End,w);
            var ink=EditorPalette.RangeEdge(model.ColorAt(i),selected,this);
            if(xi>=0&&xi<=w)DrawHandle(dc,xi,0,h,true,ink,selected);
            if(xo>=0&&xo<=w)DrawHandle(dc,xo,0,h,false,ink,selected);
        }
        var background=Ink("Raised",Brushes.DimGray);
        var foreground=Ink("Fg1",Brushes.White);
        foreach(int i in Enumerable.Range(0,StripCount).OrderBy(i=>i==model.Selected?1:0))
        {
            var strip=GetStrip(i,ranges[i],w);
            if(strip.Body.Width>0)dc.DrawRectangle(EditorPalette.Range(model.ColorAt(i),this),null,strip.Body);
            bool selected=i==model.Selected;
            var ink=selected?foreground:EditorPalette.Range(model.ColorAt(i),this);
            DrawStripHandle(dc,strip.In,true,selected,ink,background);
            DrawStripHandle(dc,strip.Out,false,selected,ink,background);
        }
        var bookmark=Ink("AccentFg",Brushes.MediumPurple);
        foreach(var (seconds,_) in model.Bookmarks)
        {
            if(!BookmarkVisible(seconds))continue;
            if(w<8)continue;double x=BookmarkX(seconds,w);dc.DrawRoundedRectangle(bookmark,null,new Rect(x-4,h-10,8,9),2,2);
        }
        if(IsKeyboardFocused&&InputManager.Current.MostRecentInputDevice is KeyboardDevice)
            dc.DrawRoundedRectangle(null,new Pen(Ink("AccentFg",Brushes.MediumPurple),2),new Rect(1,1,w-2,h-2),4,4);
        DrawPlayhead();
    }
    private void Shade(DrawingContext dc,double from,double to,double w,double h)
    {
        if(to<=from)return;double a=Math.Clamp(model.TimeToX(from,w),0,w),b=Math.Clamp(model.TimeToX(to,w),0,w);
        if(b>a)dc.DrawRectangle(OutsideShade,null,new Rect(a,0,b-a,h));
    }
    private static void DrawStripHandle(DrawingContext dc,Rect rect,bool isIn,bool selected,Brush ink,Brush background)
    {
        if(rect.IsEmpty)return;
        // Keep the existing generous strip hitbox even for legacy compact
        // rows. Selected ends are miniature inward-facing brackets, not blocks.
        if(selected)
        {
            dc.DrawRectangle(background,null,rect);
            DrawBracket(dc,isIn?rect.Left:rect.Right,rect.Top,rect.Bottom,isIn,ink,
                Math.Min(1,rect.Height/3),rect.Width);
            return;
        }
        dc.DrawRectangle(background,null,rect);
        double inset=Math.Min(.5,Math.Min(rect.Width,rect.Height)/4);
        var outline=new Rect(rect.X+inset,rect.Y+inset,rect.Width-2*inset,rect.Height-2*inset);
        dc.DrawRectangle(null,new Pen(ink,2*inset),outline);
    }
    private static void DrawHandle(DrawingContext dc,double x,double top,double bottom,bool isIn,Brush ink,bool selected)
    {
        // Original QuickClip selected [ ]: 3-DIP spine, 9-DIP inward tabs.
        // Inactive parts retain a deliberate paired outline, not solid handles.
        DrawBracket(dc,x,top,bottom,isIn,ink,selected?3:1,selected?9:5);
    }
    private static void DrawBracket(DrawingContext dc,double x,double top,double bottom,bool isIn,Brush ink,double stroke,double tab)
    {
        dc.DrawRectangle(ink,null,new Rect(isIn?x:x-stroke,top,stroke,bottom-top));
        dc.DrawRectangle(ink,null,new Rect(isIn?x:x-tab,top,tab,stroke));
        dc.DrawRectangle(ink,null,new Rect(isIn?x:x-tab,bottom-stroke,tab,stroke));
    }
    // The same projected endpoints connect the ruler to every source-aligned
    // audio lane. Draw the selected boundary last when parts overlap.
    internal static void DrawLaneBoundaries(DrawingContext dc,TimelineModel model,FrameworkElement scope,double width,double height)
    {
        var ranges=model.VisualRanges;
        foreach(int i in Enumerable.Range(0,ranges.Count).OrderBy(i=>i==model.Selected?1:0))
        {
            var ink=EditorPalette.RangeEdge(model.ColorAt(i),i==model.Selected,scope);
            double xi=model.TimeToX(ranges[i].Start,width),xo=model.TimeToX(ranges[i].End,width);
            if(xi>=0&&xi<=width)dc.DrawRectangle(ink,null,new Rect(xi,0,2,height));
            if(xo>=0&&xo<=width)dc.DrawRectangle(ink,null,new Rect(xo-2,0,2,height));
        }
    }
    internal static string Label(double t,double step)
    {
        var ts=TimeSpan.FromSeconds(Math.Round(Math.Max(0,t),3));
        string head=ts.TotalHours>=1?$"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}":$"{ts.Minutes}:{ts.Seconds:00}";
        if(step<.1)return $"{head}.{ts.Milliseconds:000}";
        if(step<1)return $"{head}.{ts.Milliseconds/100}";
        return head;
    }
    private void DrawPlayhead()
    {
        using var dc=playheadVisual.RenderOpen();
        double w=ActualWidth,h=ActualHeight;if(w<2||h<2||model.Duration<=0||!IsVisible)return;
        double xp=Math.Round(model.TimeToX(model.Position,w))+.5;if(xp<-6||xp>w+6)return;
        var ink=Ink("Fg1",Brushes.White);
        dc.DrawLine(new Pen(ink,1.5),new Point(xp,0),new Point(xp,h));
        var tri=new StreamGeometry();
        using(var g=tri.Open()){g.BeginFigure(new Point(xp-6,0),true,true);g.LineTo(new Point(xp+6,0),false,false);g.LineTo(new Point(xp,8),false,false);}
        tri.Freeze();dc.DrawGeometry(ink,null,tri);
    }
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e){base.OnPropertyChanged(e);if(e.Property==IsVisibleProperty&&IsVisible)DrawPlayhead();}
    // ---------- gestures ----------
    private (int Range,int Edge)? EdgeAt(Point p,double w)
    {
        int row=StripRowAt(p.Y);
        if(row>=0)
        {
            // Multiple disjoint parts can occupy one row. Resolve the actual
            // drawn endpoint before proximity, rather than treating row as ID.
            var candidates=PartsOnRow(row);
            foreach(int i in candidates)
            {
                var strip=GetStrip(i,model.Ranges[i],w);
                if(strip.In.Contains(p))return (i,0);
                if(strip.Out.Contains(p))return (i,1);
            }
            (int Range,int Edge)? nearest=null;double closest=Grab+.001;
            foreach(int i in candidates)
            {
                var range=model.Ranges[i];var strip=GetStrip(i,range,w);
                foreach(var (edge,rect,t) in new[]{(0,strip.In,range.Start),(1,strip.Out,range.End)})
                {
                    if(rect.IsEmpty)continue;
                    double d=Math.Abs(model.TimeToX(t,w)-p.X);
                    if(d<closest){closest=d;nearest=(i,edge);}
                }
            }
            return nearest;
        }
        (int,int)? best=null;double distance=Grab+.001;
        for(int i=0;i<model.Ranges.Length;i++)
        {
            if(model.IndependentParts&&model.Ranges.Length>1&&i!=model.Selected)continue;
            foreach(var (edge,t) in new[]{(0,model.Ranges[i].Start),(1,model.Ranges[i].End)})
            {
                double x=model.TimeToX(t,w);
                if(x<0||x>w)continue;
                double d=Math.Abs(x-p.X);
                if(d<distance||(d<=distance+.001&&i==model.Selected)){distance=d;best=(i,edge);}
            }
        }
        return best;
    }
    private int StripRowAt(double y)=>y>=IndicatorTop&&y<StripBottom
        ?Math.Min(StripLaneCount-1,(int)((y-IndicatorTop)/IndicatorPitch(StripLaneCount))):-1;
    private int[] PartsOnRow(int row)=>Enumerable.Range(0,StripCount).Where(i=>stripRows[i]==row)
        .OrderByDescending(i=>i==model.Selected).ThenByDescending(i=>i).ToArray();
    internal int IndicatorAt(Point p,double w)
    {
        int row=StripRowAt(p.Y);
        if(row<0||w<=0)return -1;
        var candidates=PartsOnRow(row);
        foreach(int i in candidates)
        {
            var strip=GetStrip(i,model.Ranges[i],w);
            if(strip.In.Contains(p)||strip.Out.Contains(p)||strip.Body.Contains(p))return i;
        }
        foreach(int i in candidates)
        {
            var strip=GetStrip(i,model.Ranges[i],w);
            double left=Math.Min(strip.Body.Left,strip.In.Left);
            double right=Math.Max(strip.Body.Right,strip.Out.Right);
            if((strip.Body.Width>0||!strip.In.IsEmpty||!strip.Out.IsEmpty)&&
                p.X>=Math.Max(0,left-2)&&p.X<=Math.Min(w,right+2))return i;
        }
        return -1;
    }
    internal int WholePartAt(Point p,double w,ModifierKeys modifiers)
    {
        if((modifiers&ModifierKeys.Control)!=0||w<=0||model.Ranges.Length==0)return -1;
        double t=model.XToTime(p.X,w);
        if((modifiers&ModifierKeys.Shift)!=0)
        {
            int selected=model.Selected;
            var range=model.Ranges[selected];
            return t>=range.Start&&t<=range.End?selected:-1;
        }
        return (modifiers&ModifierKeys.Alt)!=0&&EdgeAt(p,w)==null?model.RangeAt(t):-1;
    }
    private bool BookmarkVisible(double seconds)=>double.IsFinite(seconds)&&seconds>=0&&seconds<=model.Duration&&seconds>=model.ViewStart&&seconds<=model.ViewEnd;
    private double BookmarkX(double seconds,double w)=>Math.Clamp(model.TimeToX(seconds,w),4,w-4);
    // A separate bottom marker band leaves the overlap indicators and timestamp labels usable.
    internal int BookmarkAt(Point p,double w)
    {
        double height=ActualHeight>0?ActualHeight:Height;
        if(p.Y<height-12||p.Y>height||w<8)return -1;int best=-1;double distance=7;
        for(int i=0;i<model.Bookmarks.Length;i++)
        {
            double s=model.Bookmarks[i].Seconds;if(!BookmarkVisible(s))continue;
            double d=Math.Abs(BookmarkX(s,w)-p.X);if(d<=distance){distance=d;best=i;}
        }
        return best;
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);if(model.Duration<=0||gesture!=Gesture.None)return;Focus();
        if(!BeginPointerGesture(e.GetPosition(this),ActualWidth,Keyboard.Modifiers))return;
        if(gesture!=Gesture.None&&!CaptureMouse())CancelGesture();
        e.Handled=true;
    }
    // The routed pointer path and detached qualification use the same gesture
    // state machine; the latter never captures the physical mouse.
    internal bool BeginPointerGesture(Point p,double w,ModifierKeys mods)
    {
        if(model.Duration<=0||gesture!=Gesture.None||w<=0)return false;
        int move=WholePartAt(p,w,mods);
        if(move<0&&BookmarkAt(p,w) is int mark and >=0){Scrub?.Invoke(model.Bookmarks[mark].Seconds,true);return true;}
        var edge=EdgeAt(p,w);
        if(mods==ModifierKeys.None&&StripCount>1&&edge==null&&IndicatorAt(p,w) is int strip and >=0)
        {Select(strip);return true;}
        startX=p.X;startViewStart=model.ViewStart;startPosition=model.Position;original=model.Ranges.ToArray();working=original.ToArray();
        double t=model.XToTime(p.X,w);
        if((mods&ModifierKeys.Control)!=0)gesture=Gesture.Pan;
        else if(move>=0)
        {gesture=Gesture.Move;gestureRange=move;grabOffset=t-working[move].Start;Select(move);}
        else if(edge is {} trim)
        {
            gesture=Gesture.Trim;gestureRange=trim.Range;gestureEdge=trim.Edge;Select(trim.Range);
            Scrub?.Invoke(trim.Edge==0?working[gestureRange].Start:working[gestureRange].End,false);
        }
        else
        {
            gesture=Gesture.Scrub;if(model.RangeAt(t) is int hit and >=0)Select(hit);
            model.SetPosition(t);Scrub?.Invoke(t,false);
        }
        InvalidateVisual();return true;
    }
    private void Select(int index){if(index!=model.Selected){model.Select(index);Selected?.Invoke(index);}}
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);double w=ActualWidth;var p=e.GetPosition(this);
        if(gesture==Gesture.None||!IsMouseCaptured){UpdateHover(p,w);return;}
        UpdatePointerGesture(p,w);e.Handled=true;
    }
    internal void UpdatePointerGesture(Point p,double w)
    {
        if(gesture==Gesture.None||w<=0)return;
        double t=model.XToTime(p.X,w);
        switch(gesture)
        {
            case Gesture.Scrub:model.SetPosition(t);Scrub?.Invoke(t,false);break;
            case Gesture.Pan:{double span=model.ViewSpan;double start=startViewStart-(p.X-startX)/Math.Max(1,w)*span;model.SetView(start,start+span);break;}
            case Gesture.Trim:case Gesture.Move:
            {
                var src=original![gestureRange];double low=!model.IndependentParts&&gestureRange>0?original[gestureRange-1].End:0,high=!model.IndependentParts&&gestureRange+1<original.Length?original[gestureRange+1].Start:model.Duration;
                double[] snap=model.Snap?original.Where((_,i)=>i!=gestureRange).SelectMany(r=>new[]{r.Start,r.End}).Append(startPosition).Append(0).Append(model.Duration).ToArray():[];
                double tolerance=model.Snap?model.ViewSpan/Math.Max(1,w)*Grab:0;
                double delta=gesture==Gesture.Move?t-grabOffset-src.Start:(p.X-startX)/w*model.ViewSpan;
                working=original.ToArray();working[gestureRange]=Math.Abs(p.X-startX)<.001?src:NativeRangeMath.Drag(src,delta,gesture==Gesture.Move?2:gestureEdge,low,high,snap,tolerance);
                // Repaint working geometry immediately, independently of the
                // coalesced decoder seek/readback and final commit.
                model.SetRangePreview(working);
                var r=working[gestureRange];Scrub?.Invoke(gesture==Gesture.Move||gestureEdge==0?r.Start:r.End,false);
                break;
            }
        }
    }
    private void UpdateHover(Point p,double w)
    {
        var edge=w>0?EdgeAt(p,w):null;
        int mark=BookmarkAt(p,w);string? tip=mark>=0?model.Bookmarks[mark].Label+"\nClick to jump to this saved moment.":null;
        if(mark<0&&edge is {} trim)
            tip=$"Drag to trim the {(trim.Edge==0?"start":"end")} of part {trim.Range+1}.";
        else if(mark<0&&StripCount>1&&IndicatorAt(p,w) is int strip and >=0)
            tip=$"Select part {strip+1}. Shift+drag moves the selected part; right-click for part actions.";
        if(!Equals(ToolTip,tip))ToolTip=tip;
        Cursor=WholePartAt(p,w,Keyboard.Modifiers)>=0?Cursors.SizeAll:mark>=0?Cursors.Hand:edge!=null?Cursors.SizeWE:(Keyboard.Modifiers&ModifierKeys.Control)!=0?Cursors.ScrollWE:Cursors.Hand;
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);if(gesture==Gesture.None)return;
        if(gesture==Gesture.Scrub)model.SetPosition(model.XToTime(e.GetPosition(this).X,ActualWidth));
        Finish();e.Handled=true;
    }
    protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);if(gesture!=Gesture.None&&!finishing)Finish();}
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);if(model.Duration<=0||gesture!=Gesture.None||MenuRequested==null)return;
        var point=e.GetPosition(this);
        double t=model.XToTime(point.X,ActualWidth);
        int strip=IndicatorAt(point,ActualWidth);
        int hit=strip>=0?strip:model.RangeAt(t);
        if(hit>=0)Select(hit);
        MenuRequested(t);e.Handled=true;
    }
    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        // Keyboard context-menu key / Shift+F10: actions at the playhead.
        base.OnContextMenuOpening(e);if(e.CursorLeft>=0||model.Duration<=0||MenuRequested==null)return;
        MenuRequested(model.Position);e.Handled=true;
    }
    /// <summary>Completes the gesture (release or capture loss, like the original): commit edits and send the final exact seek.</summary>
    private void Finish()
    {
        var g=gesture;var before=original;gesture=Gesture.None;finishing=true;
        try{if(IsMouseCaptured)ReleaseMouseCapture();}finally{finishing=false;}
        original=null;
        if(g is Gesture.Trim or Gesture.Move)model.SetRangePreview(null);
        switch(g)
        {
            case Gesture.Scrub:Scrub?.Invoke(model.Position,true);break;
            case Gesture.Trim:case Gesture.Move:
                var r=working[gestureRange];
                if(before!=null&&!before.SequenceEqual(working))Commit?.Invoke(working.ToArray());
                Scrub?.Invoke(g==Gesture.Move||gestureEdge==0?r.Start:r.End,true);break;
        }
        InvalidateVisual();
    }
    /// <summary>Esc: restore ranges, view and position from before the gesture and settle the decoder there.</summary>
    internal void CancelGesture()
    {
        if(gesture==Gesture.None)return;var g=gesture;gesture=Gesture.None;finishing=true;
        try{if(IsMouseCaptured)ReleaseMouseCapture();}finally{finishing=false;}
        original=null;
        if(g is Gesture.Trim or Gesture.Move)model.SetRangePreview(null);
        if(g==Gesture.Pan){double span=model.ViewSpan;model.SetView(startViewStart,startViewStart+span);}
        else{model.SetPosition(startPosition);Scrub?.Invoke(startPosition,true);}
        InvalidateVisual();
    }
    /// <summary>Ends a gesture before a programmatic change (undo, mode switch) as if released.</summary>
    internal void FlushGesture(){if(gesture!=Gesture.None)Finish();}
    protected override void OnMouseWheel(MouseWheelEventArgs e){base.OnMouseWheel(e);if(model.Wheel(Keyboard.Modifiers,e.Delta,e.GetPosition(this).X,ActualWidth))e.Handled=true;}
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);if(e.Key==Key.Escape&&gesture!=Gesture.None){CancelGesture();e.Handled=true;return;}
        var key=e.Key==Key.System?e.SystemKey:e.Key;var mods=Keyboard.Modifiers;
        if(key is not (Key.Left or Key.Right)||model.Ranges.Length==0)return;
        double d=(key==Key.Left?-1:1)*((mods&ModifierKeys.Shift)!=0?1:.1);
        if((mods&ModifierKeys.Alt)!=0)
        {
            int s=model.Selected,part=(mods&ModifierKeys.Shift)!=0?1:0;var ranges=model.Ranges.ToArray();
            ranges[s]=NativeRangeMath.Drag(ranges[s],(key==Key.Left?-1:1)*.1,part,!model.IndependentParts&&s>0?ranges[s-1].End:0,!model.IndependentParts&&s+1<ranges.Length?ranges[s+1].Start:model.Duration,[],0);
            Commit?.Invoke(ranges);Scrub?.Invoke(part==0?ranges[s].Start:ranges[s].End,true);
        }
        else Scrub?.Invoke(Math.Clamp(model.Position+d,0,model.Duration),true);
        e.Handled=true;
    }
    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e){base.OnGotKeyboardFocus(e);InvalidateVisual();}
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e){base.OnLostKeyboardFocus(e);InvalidateVisual();}
}

/// <summary>
/// One stem's waveform aligned with the ruler (original WaveformLane): lane, centre line, filled sqrt waveform
/// scaled by the stem gain, outside shade, range edges and playhead. Clicking or dragging scrubs.
/// </summary>
internal sealed class NativeWaveformLane : FrameworkElement
{
    private static readonly Brush OutsideShade=EditorPalette.Freeze(new SolidColorBrush(Color.FromArgb(0x99,0,0,0)));
    private readonly DrawingVisual playheadVisual=new();
    private readonly TimelineModel model;
    private readonly Brush ink;
    private float[] peaks=[];
    private double gain=1;
    private bool included=true,scrubbing;
    private double startPosition;
    private StreamGeometry? cache;
    private (double W,double H,double Start,double End,double Gain,float[] Peaks)? cacheKey;
    private float[] buffer=[];
    internal event Action<double,bool>? Scrub;
    protected override int VisualChildrenCount=>1;
    protected override Visual GetVisualChild(int index)=>index==0?playheadVisual:throw new ArgumentOutOfRangeException(nameof(index));
    internal NativeWaveformLane(TimelineModel model,int ordinal,string name)
    {
        this.model=model;ink=EditorPalette.Stem(ordinal);AddVisualChild(playheadVisual);
        ClipToBounds=true;Focusable=false;Cursor=Cursors.Hand;SnapsToDevicePixels=true;
        AutomationProperties.SetAutomationId(this,"StemLane"+ordinal);AutomationProperties.SetName(this,name+" waveform");
        model.Changed+=InvalidateVisual;model.PositionChanged+=DrawPlayhead;model.RangePreviewChanged+=InvalidateVisual;
    }
    internal void SetPeaks(float[] value)
    {
        if(ReferenceEquals(peaks,value))return;
        peaks=value;cache=null;cacheKey=null;
        if(value.Length==0)buffer=[];
        InvalidateVisual();
    }
    internal int RetainedPeakAndBufferCount=>peaks.Length+buffer.Length+(cacheKey?.Peaks.Length??0);
    internal void SetState(bool include,double volume){if(included==include&&Math.Abs(gain-volume)<1e-6)return;included=include;gain=volume;InvalidateVisual();}
    internal bool HasPeaks=>peaks.Length>0;
    private Brush Ink(string key,Brush fallback)=>TryFindResource(key) as Brush??fallback;
    private StreamGeometry? Geometry(double w,double h)
    {
        if(peaks.Length==0||model.Duration<=0)return null;
        var key=(w,h,model.ViewStart,model.ViewEnd,gain,peaks);
        if(cacheKey is {} k&&k==key)return cache;
        cacheKey=key;int columns=Math.Max(1,(int)Math.Ceiling(w));if(buffer.Length!=columns)buffer=new float[columns];
        WaveformBins.Fill(peaks,Math.Clamp(model.ViewStart/model.Duration,0,1),Math.Clamp(model.ViewEnd/model.Duration,0,1),buffer);
        double mid=h/2,half=Math.Max(1,h/2-2);var top=new Point[columns];
        for(int x=0;x<columns;x++){double a=Math.Sqrt(Math.Min(1,buffer[x]*gain))*half;top[x]=new Point(x*w/columns,mid-Math.Max(a,.5));}
        var g=new StreamGeometry();
        using(var c=g.Open())
        {
            c.BeginFigure(new Point(0,mid),true,true);
            for(int x=0;x<columns;x++)c.LineTo(top[x],false,false);
            for(int x=columns-1;x>=0;x--)c.LineTo(new Point(top[x].X,2*mid-top[x].Y),false,false);
        }
        g.Freeze();return cache=g;
    }
    protected override void OnRender(DrawingContext dc)
    {
        double w=ActualWidth,h=ActualHeight;if(w<2||h<2)return;
        dc.DrawRoundedRectangle(Ink("Raised",Brushes.DimGray),null,new Rect(0,0,w,h),4,4);
        if(model.Duration<=0)return;
        dc.DrawLine(new Pen(Ink("Line2",Brushes.DimGray),1),new Point(0,h/2),new Point(w,h/2));
        if(Geometry(w,h) is {} g)dc.DrawGeometry(included?ink:Ink("Fg3",Brushes.Gray),null,g);
        var ranges=model.VisualRanges;double gapStart=0;
        foreach(var r in ranges.OrderBy(r=>r.Start)){Shade(dc,gapStart,r.Start,w,h);gapStart=Math.Max(gapStart,r.End);}
        Shade(dc,gapStart,model.Duration,w,h);
        NativeTimeline.DrawLaneBoundaries(dc,model,this,w,h);
        DrawPlayhead();
    }
    private void Shade(DrawingContext dc,double from,double to,double w,double h)
    {
        if(to<=from)return;double a=Math.Clamp(model.TimeToX(from,w),0,w),b=Math.Clamp(model.TimeToX(to,w),0,w);
        if(b>a)dc.DrawRectangle(OutsideShade,null,new Rect(a,0,b-a,h));
    }
    private void DrawPlayhead()
    {
        using var dc=playheadVisual.RenderOpen();
        double w=ActualWidth,h=ActualHeight;if(w<2||h<2||model.Duration<=0||!IsVisible)return;
        double xp=Math.Round(model.TimeToX(model.Position,w))+.5;if(xp<0||xp>w)return;
        dc.DrawLine(new Pen(Ink("Fg1",Brushes.White),1.5),new Point(xp,0),new Point(xp,h));
    }
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e){base.OnPropertyChanged(e);if(e.Property==IsVisibleProperty&&IsVisible)DrawPlayhead();}
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);if(model.Duration<=0||scrubbing||!CaptureMouse())return;
        scrubbing=true;startPosition=model.Position;double t=model.XToTime(e.GetPosition(this).X,ActualWidth);model.SetPosition(t);Scrub?.Invoke(t,false);e.Handled=true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);if(!scrubbing||!IsMouseCaptured)return;
        if(e.LeftButton!=MouseButtonState.Pressed){FlushGesture();return;}
        double t=model.XToTime(e.GetPosition(this).X,ActualWidth);model.SetPosition(t);Scrub?.Invoke(t,false);
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);if(!scrubbing)return;
        model.SetPosition(model.XToTime(e.GetPosition(this).X,ActualWidth));FlushGesture();e.Handled=true;
    }
    protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);FlushGesture();}
    internal void FlushGesture(){if(!scrubbing)return;scrubbing=false;if(IsMouseCaptured)ReleaseMouseCapture();Scrub?.Invoke(model.Position,true);}
    internal void CancelGesture(){if(!scrubbing)return;model.SetPosition(startPosition);FlushGesture();}
    internal bool Scrubbing=>scrubbing;
    protected override void OnMouseWheel(MouseWheelEventArgs e){base.OnMouseWheel(e);if(model.Wheel(Keyboard.Modifiers,e.Delta,e.GetPosition(this).X,ActualWidth))e.Handled=true;}
}
