using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Muninn.Media;

namespace Muninn.NativeUi;

/// <summary>
/// Edits to the pieces on one added-sound row. A piece always stays inside the clip and never overlaps its
/// neighbours, so what the row shows is what plays. Every method returns the same array when nothing changes.
/// </summary>
internal static class SoundPieces
{
    /// <summary>The stretch of clip time piece <paramref name="i"/> can occupy between its neighbours.</summary>
    internal static (double Low,double High) Room(EditorSound[] pieces,int i,double duration)
    {
        var p=pieces[i];double low=0,high=duration;
        for(int k=0;k<pieces.Length;k++)
        {
            if(k==i)continue;
            var other=pieces[k];
            if(other.Offset<p.Offset)low=Math.Max(low,other.Offset+other.TrimLength);else high=Math.Min(high,other.Offset);
        }
        return (Math.Min(low,p.Offset),Math.Max(high,p.Offset+p.TrimLength));
    }
    private static EditorSound[] With(EditorSound[] pieces,int i,EditorSound next)
    {
        if(next==pieces[i])return pieces;
        var copy=pieces.ToArray();copy[i]=next;return copy;
    }
    private static double Bound(double value,double low,double high)=>Math.Min(Math.Max(value,low),Math.Max(low,high));
    internal static EditorSound[] Move(EditorSound[] pieces,int i,double delta,double duration)
    {
        var p=pieces[i];var (low,high)=Room(pieces,i,duration);
        return With(pieces,i,p with{Offset=Bound(p.Offset+delta,low,high-p.TrimLength)});
    }
    /// <summary>Drags the left edge on the timeline; the audio stays where it is.</summary>
    internal static EditorSound[] TrimIn(EditorSound[] pieces,int i,double delta,double duration)
    {
        var p=pieces[i];var (low,_)=Room(pieces,i,duration);
        double d=Bound(delta,-Math.Min(p.TrimStart,p.Offset-low),p.TrimLength-EditorSound.MinTrim);
        return Math.Abs(d)<.000001?pieces:With(pieces,i,p with{Offset=Math.Max(0,p.Offset+d),TrimStart=Math.Max(0,p.TrimStart+d),TrimLength=p.TrimLength-d});
    }
    internal static EditorSound[] TrimOut(EditorSound[] pieces,int i,double delta,double duration)
    {
        var p=pieces[i];var (_,high)=Room(pieces,i,duration);
        double d=Bound(delta,EditorSound.MinTrim-p.TrimLength,Math.Min(p.SourceDuration-p.TrimStart,high-p.Offset)-p.TrimLength);
        return Math.Abs(d)<.000001?pieces:With(pieces,i,p with{TrimLength=p.TrimLength+d});
    }
    /// <summary>Plays a later (positive) or earlier part of the file in the same place on the clip.</summary>
    internal static EditorSound[] Slip(EditorSound[] pieces,int i,double delta)
    {
        var p=pieces[i];
        return With(pieces,i,p with{TrimStart=Bound(p.TrimStart+delta,0,p.SourceDuration-p.TrimLength)});
    }
    /// <summary>
    /// Sets which part of the file the piece plays. It stays where it starts, moving earlier only when the longer
    /// part would otherwise run past its room.
    /// </summary>
    internal static EditorSound[] Window(EditorSound[] pieces,int i,double from,double to,double duration)
    {
        var p=pieces[i];var (low,high)=Room(pieces,i,duration);
        from=Bound(from,0,p.SourceDuration-EditorSound.MinTrim);to=Bound(to,from+EditorSound.MinTrim,p.SourceDuration);
        double length=to-from,room=Math.Max(EditorSound.MinTrim,high-low);
        if(length>room){if(Math.Abs(from-p.TrimStart)<.000001)to=from+room;else from=to-room;length=room;}
        return With(pieces,i,p with{Offset=Bound(p.Offset,low,high-length),TrimStart=from,TrimLength=length});
    }
    internal static EditorSound[] Split(EditorSound[] pieces,int i,double at)
    {
        var p=pieces[i];double head=at-p.Offset;
        if(head<EditorSound.MinTrim||p.TrimLength-head<EditorSound.MinTrim)return pieces;
        var lane=p.Lane??Guid.NewGuid();
        var next=pieces.Select(x=>x with{Lane=lane}).ToList();
        next[i]=p with{Lane=lane,TrimLength=head};
        next.Insert(i+1,p with{Lane=lane,Offset=at,TrimStart=p.TrimStart+head,TrimLength=p.TrimLength-head});
        return next.ToArray();
    }
    internal static EditorSound[] Remove(EditorSound[] pieces,int i)=>pieces.Where((_,k)=>k!=i).ToArray();
}

/// <summary>
/// One added sound's row: its pieces on the clip timeline (drag to move, drag an edge to trim, Alt-drag to slip)
/// and, below, the whole file with the part each piece plays. A drag previews and commits once on release;
/// Escape or capture loss cancels.
/// </summary>
internal sealed class NativeExternalSoundLane : FrameworkElement, IDisposable
{
    internal const double StripHeight=26,Grab=7,MinBlock=14;
    internal enum Gesture{None,Move,TrimIn,TrimOut,Slip,SourceIn,SourceOut,SourceSlip}
    private readonly TimelineModel model;
    private readonly Brush ink;
    private EditorSound[] pieces=[],pending=[],startPieces=[];
    private float[] peaks=[];
    private bool soloed,excluded;
    private Gesture gesture;
    private int active;
    private double startX;
    private readonly List<Geometry?> waves=new();
    private Geometry? sourceWave;
    private (double Start,double End,double Width,double Height,EditorSound[]? Pieces,float[]? Peaks) waveKey;
    internal int PeakCount=>peaks.Length;
    internal bool Gesturing=>gesture!=Gesture.None;
    internal IReadOnlyList<EditorSound> Pieces=>Gesturing?pending:pieces;
    internal int Active=>active;
    /// <summary>The row's pieces after a finished edit.</summary>
    internal event Action<EditorSound[]>? Changed;
    internal event Action<int>? Selected;
    internal event Action<double>? Scrubbed;

    internal NativeExternalSoundLane(TimelineModel model,int ordinal)
    {
        this.model=model;ink=EditorPalette.Stem(ordinal);
        Focusable=true;ClipToBounds=true;
        model.Changed+=Redraw;model.PositionChanged+=Redraw;model.RangePreviewChanged+=Redraw;
        AutomationProperties.SetAutomationId(this,"ExternalSoundLane"+ordinal);
        ToolTip="Drag to move · edges trim · S split · Del remove\nLower strip: choose the part that plays";
    }
    internal void SetPeaks(float[] value){if(ReferenceEquals(peaks,value))return;peaks=value;InvalidateVisual();}
    internal void SetSoloState(bool solo,bool dim){if(soloed==solo&&excluded==dim)return;soloed=solo;excluded=dim;InvalidateVisual();}
    internal void SetSounds(EditorSound[] next)
    {
        if(pieces.SequenceEqual(next))return;
        CancelGesture();
        if(pieces.Length==0||next.Length==0||ExternalSoundWaveform.Key(pieces[0])!=ExternalSoundWaveform.Key(next[0])){peaks=[];active=0;}
        pieces=next;active=Math.Clamp(active,0,Math.Max(0,next.Length-1));
        AutomationProperties.SetName(this,next.Length==0?"Added sound":
            $"Added sound {System.IO.Path.GetFileName(next[0].Source.Path)}, "+string.Join(", ",next.Select(p=>$"{Fmt.Time(p.Offset)} to {Fmt.Time(p.Offset+p.TrimLength)}")));
        InvalidateVisual();
    }
    internal void Select(int index){if(index<0||index>=pieces.Length||index==active)return;active=index;InvalidateVisual();}
    private void Redraw(){if(pieces.Length>0)InvalidateVisual();}

    // ---------- geometry ----------
    private double MainHeight=>Math.Max(0,ActualHeight-StripHeight);
    /// <summary>A piece on the timeline, never drawn too narrow to grab.</summary>
    internal Rect Region(EditorSound piece)
    {
        double w=ActualWidth,left=model.TimeToX(piece.Offset,w),right=model.TimeToX(piece.Offset+piece.TrimLength,w);
        if(right<0||left>w)return Rect.Empty;
        left=Math.Max(0,left);right=Math.Min(w,right);
        if(right-left<MinBlock)
        {
            left=Math.Clamp((left+right-MinBlock)/2,0,Math.Max(0,w-MinBlock));right=Math.Min(w,left+MinBlock);
        }
        return new Rect(left,2,right-left,Math.Max(0,MainHeight-4));
    }
    private Rect Strip=>new(0,MainHeight+2,ActualWidth,Math.Max(0,StripHeight-4));
    /// <summary>The part of the file a piece plays, on the lower strip.</summary>
    internal Rect SourceWindow(EditorSound piece)
    {
        double w=ActualWidth,left=piece.TrimStart/piece.SourceDuration*w,width=piece.TrimLength/piece.SourceDuration*w;
        if(width<6){left=Math.Clamp(left+width/2-3,0,Math.Max(0,w-6));width=6;}
        return new Rect(left,Strip.Y,width,Strip.Height);
    }

    // ---------- drawing ----------
    private Brush Ink(string key,Brush fallback)=>TryFindResource(key) as Brush??fallback;
    private Geometry? Wave(double left,double right,double mid,double half,double gain,Func<double,double> sourceAt,double from,double to)
    {
        if(peaks.Length==0||right-left<1)return null;
        int first=(int)Math.Floor(left),last=(int)Math.Ceiling(right),columns=last-first;
        var top=new Point[columns+1];
        for(int c=0;c<=columns;c++)
        {
            double a=Math.Clamp(sourceAt(first+c),from,to),b=Math.Clamp(sourceAt(first+c+1),from,to);
            double level=Math.Sqrt(Math.Min(1,ExternalSoundWaveform.Peak(peaks,a,Math.Max(a+.001,b))*gain))*half;
            top[c]=new Point(first+c,mid-Math.Max(level,.5));
        }
        var geometry=new StreamGeometry();
        using(var g=geometry.Open())
        {
            g.BeginFigure(new Point(first,mid),true,true);
            for(int c=0;c<=columns;c++)g.LineTo(top[c],false,false);
            for(int c=columns;c>=0;c--)g.LineTo(new Point(top[c].X,2*mid-top[c].Y),false,false);
        }
        geometry.Freeze();return geometry;
    }
    private void BuildWaves(EditorSound[] shown)
    {
        var key=(model.ViewStart,model.ViewEnd,ActualWidth,ActualHeight,(EditorSound[]?)shown,(float[]?)peaks);
        if(waveKey==key)return;
        waveKey=key;waves.Clear();
        foreach(var p in shown)
        {
            var region=Region(p);
            waves.Add(region.IsEmpty?null:Wave(region.Left,region.Right,region.Top+region.Height/2,Math.Max(1,region.Height/2-1),p.Gain,
                x=>p.TrimStart+model.ViewStart+x/ActualWidth*model.ViewSpan-p.Offset,p.TrimStart,p.TrimStart+p.TrimLength));
        }
        var strip=Strip;double length=shown[0].SourceDuration;
        sourceWave=Wave(0,ActualWidth,strip.Y+strip.Height/2,Math.Max(1,strip.Height/2-1),1,x=>x/ActualWidth*length,0,length);
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w=ActualWidth,h=MainHeight;if(w<2||h<4)return;
        dc.DrawRoundedRectangle(Ink("Raised",Brushes.DimGray),null,new Rect(0,0,w,h),4,4);
        var shown=Gesturing?pending:pieces;
        if(shown.Length==0||model.Duration<=0)return;
        BuildWaves(shown);
        dc.DrawLine(new Pen(Ink("Line2",Brushes.DimGray),1),new Point(0,h/2),new Point(w,h/2));
        for(int i=0;i<shown.Length;i++)
        {
            var region=Region(shown[i]);if(region.IsEmpty)continue;
            bool dim=shown[i].Muted||excluded,current=i==active&&(shown.Length>1||IsKeyboardFocused);
            dc.PushOpacity(dim?.08:.18);dc.DrawRoundedRectangle(ink,null,region,3,3);dc.Pop();
            dc.PushOpacity(dim?.35:1);
            if(waves[i] is {} g){dc.PushClip(new RectangleGeometry(region,3,3));dc.DrawGeometry(ink,null,g);dc.Pop();}
            dc.DrawRoundedRectangle(null,new Pen(current&&IsKeyboardFocused?Ink("Fg1",Brushes.White):ink,current||soloed?2:1),region,3,3);
            // Trim handles.
            double bar=Math.Min(4,region.Width/3),tall=Math.Max(8,region.Height-10),y=region.Top+(region.Height-tall)/2;
            dc.DrawRoundedRectangle(ink,null,new Rect(region.Left,y,bar,tall),1.5,1.5);
            dc.DrawRoundedRectangle(ink,null,new Rect(region.Right-bar,y,bar,tall),1.5,1.5);
            dc.Pop();
        }
        NativeTimeline.ShadeOutsideRanges(dc,model,w,h);
        NativeTimeline.DrawLaneBoundaries(dc,model,this,w,h);
        var playhead=new Pen(Ink("Fg1",Brushes.White),1.5);
        double at=model.TimeToX(model.Position,w);
        if(at>=0&&at<=w)dc.DrawLine(playhead,new Point(at,0),new Point(at,h));
        DrawStrip(dc,shown,playhead);
    }
    private void DrawStrip(DrawingContext dc,EditorSound[] shown,Pen playhead)
    {
        var strip=Strip;double w=ActualWidth;var selected=shown[Math.Clamp(active,0,shown.Length-1)];
        dc.DrawRoundedRectangle(Ink("Raised2",Brushes.DimGray),null,strip,3,3);
        var window=SourceWindow(selected);
        // The whole file, faint; the chosen part at full strength.
        if(sourceWave!=null)
        {
            dc.PushOpacity(.3);dc.DrawGeometry(Ink("Fg3",Brushes.Gray),null,sourceWave);dc.Pop();
            dc.PushClip(new RectangleGeometry(window));dc.DrawGeometry(ink,null,sourceWave);dc.Pop();
        }
        for(int i=0;i<shown.Length;i++)
        {
            var other=SourceWindow(shown[i]);
            if(i!=active){dc.PushOpacity(.45);dc.DrawRectangle(null,new Pen(ink,1),other);dc.Pop();}
        }
        dc.DrawRoundedRectangle(null,new Pen(ink,1),window,2,2);
        dc.DrawRectangle(ink,null,new Rect(window.Left,strip.Y,Math.Min(3,window.Width/2),strip.Height));
        dc.DrawRectangle(ink,null,new Rect(window.Right-Math.Min(3,window.Width/2),strip.Y,Math.Min(3,window.Width/2),strip.Height));
        double position=model.Position-selected.Offset;
        if(position>=0&&position<=selected.TrimLength)
        {
            double x=(selected.TrimStart+position)/selected.SourceDuration*w;
            dc.DrawLine(playhead,new Point(x,strip.Y),new Point(x,strip.Bottom));
        }
        var text=new FormattedText($"{Fmt.Time(selected.TrimStart)}–{Fmt.Time(selected.TrimStart+selected.TrimLength)} of {Fmt.Time(selected.SourceDuration)}",
            CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),10,Ink("Fg1",Brushes.White),VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if(text.Width+16>w)return;
        // The label sits on whichever end is clear of the chosen part.
        double labelX=window.Left+window.Width/2>w/2?6:w-text.Width-6;
        dc.PushOpacity(.85);dc.DrawRoundedRectangle(Ink("Sunken",Brushes.Black),null,new Rect(labelX-3,strip.Y+(strip.Height-text.Height)/2,text.Width+6,text.Height),3,3);dc.Pop();
        dc.DrawText(text,new Point(labelX,strip.Y+(strip.Height-text.Height)/2));
    }

    // ---------- pointer ----------
    private int PieceAt(Point p)
    {
        if(p.Y>=MainHeight)return -1;
        bool Hit(int i){var r=Region(pieces[i]);return !r.IsEmpty&&p.X>=r.Left&&p.X<=r.Right;}
        if(active<pieces.Length&&Hit(active))return active;
        for(int i=pieces.Length-1;i>=0;i--)if(Hit(i))return i;
        return -1;
    }
    /// <summary>What a press at <paramref name="p"/> would drag, and which piece.</summary>
    internal (Gesture Gesture,int Piece) HitGesture(Point p,ModifierKeys modifiers)
    {
        if(pieces.Length==0||ActualWidth<=0)return (Gesture.None,-1);
        if(p.Y>=MainHeight)
        {
            var window=SourceWindow(pieces[active]);double edge=Math.Min(Grab,window.Width/3);
            if(window.Width>=12&&Math.Abs(p.X-window.Left)<=Grab&&p.X<=window.Left+edge)return (Gesture.SourceIn,active);
            if(window.Width>=12&&Math.Abs(p.X-window.Right)<=Grab&&p.X>=window.Right-edge)return (Gesture.SourceOut,active);
            return (Gesture.SourceSlip,active);
        }
        int hit=PieceAt(p);if(hit<0)return (Gesture.None,-1);
        var r=Region(pieces[hit]);double grab=Math.Min(Grab,r.Width/3);
        if((modifiers&ModifierKeys.Alt)!=0)return (Gesture.Slip,hit);
        return (p.X<=r.Left+grab?Gesture.TrimIn:p.X>=r.Right-grab?Gesture.TrimOut:Gesture.Move,hit);
    }
    internal bool BeginGesture(Point p,ModifierKeys modifiers)
    {
        if(Gesturing)return false;
        var (next,piece)=HitGesture(p,modifiers);
        if(next==Gesture.None)return false;
        // On the strip, pressing another piece's part picks that piece.
        if(next==Gesture.SourceSlip&&!SourceWindow(pieces[piece]).Contains(new Point(p.X,Strip.Y+1)))
        {
            int other=Array.FindIndex(pieces,x=>SourceWindow(x).Contains(new Point(p.X,Strip.Y+1)));
            if(other>=0)piece=other;
        }
        active=piece;gesture=next;startX=p.X;startPieces=pending=pieces;
        // Pressing beside the chosen part brings it there.
        if(next==Gesture.SourceSlip&&!SourceWindow(pieces[piece]).Contains(new Point(p.X,Strip.Y+1)))
        {
            var s=pieces[piece];
            pending=startPieces=SoundPieces.Slip(pieces,piece,p.X/ActualWidth*s.SourceDuration-s.TrimLength/2-s.TrimStart);
        }
        Selected?.Invoke(active);InvalidateVisual();return true;
    }
    internal void UpdateGesture(Point p)
    {
        if(!Gesturing||ActualWidth<=0)return;
        var piece=startPieces[active];double dx=p.X-startX,duration=model.Duration;
        double onClip=dx/ActualWidth*model.ViewSpan,inFile=dx/ActualWidth*piece.SourceDuration;
        pending=gesture switch
        {
            Gesture.Move=>SoundPieces.Move(startPieces,active,Snapped(onClip,piece.Offset,piece.Offset+piece.TrimLength),duration),
            Gesture.TrimIn=>SoundPieces.TrimIn(startPieces,active,Snapped(onClip,piece.Offset),duration),
            Gesture.TrimOut=>SoundPieces.TrimOut(startPieces,active,Snapped(onClip,piece.Offset+piece.TrimLength),duration),
            Gesture.Slip=>SoundPieces.Slip(startPieces,active,-onClip),
            Gesture.SourceIn=>SoundPieces.Window(startPieces,active,Math.Min(piece.TrimStart+inFile,piece.TrimStart+piece.TrimLength-EditorSound.MinTrim),piece.TrimStart+piece.TrimLength,duration),
            Gesture.SourceOut=>SoundPieces.Window(startPieces,active,piece.TrimStart,piece.TrimStart+piece.TrimLength+inFile,duration),
            _=>SoundPieces.Slip(startPieces,active,inFile)
        };
        InvalidateVisual();
    }
    // Snaps whichever dragged edge lands near the playhead, a clip end or a neighbouring piece.
    private double Snapped(double delta,params double[] edges)
    {
        if(!model.Snap||ActualWidth<=0)return delta;
        double best=7/ActualWidth*model.ViewSpan,result=delta;
        var targets=new List<double>{0,model.Duration,model.Position};
        for(int i=0;i<startPieces.Length;i++)if(i!=active){targets.Add(startPieces[i].Offset);targets.Add(startPieces[i].Offset+startPieces[i].TrimLength);}
        foreach(double edge in edges)
            foreach(double target in targets)
                if(Math.Abs(edge+delta-target)<best){best=Math.Abs(edge+delta-target);result=target-edge;}
        return result;
    }
    internal void FlushGesture()
    {
        if(!Gesturing)return;
        var next=pending;gesture=Gesture.None;if(IsMouseCaptured)ReleaseMouseCapture();InvalidateVisual();
        Apply(next);
    }
    internal void CancelGesture(){if(!Gesturing)return;gesture=Gesture.None;if(IsMouseCaptured)ReleaseMouseCapture();InvalidateVisual();}
    private void Apply(EditorSound[] next){if(!next.SequenceEqual(pieces))Changed?.Invoke(next);}
    internal void SplitAt(double at)
    {
        if(Gesturing||pieces.Length==0)return;
        int i=Array.FindIndex(pieces,p=>at>p.Offset&&at<p.Offset+p.TrimLength);
        if(i<0)return;
        var next=SoundPieces.Split(pieces,i,at);
        if(ReferenceEquals(next,pieces))return;
        active=i+1;Apply(next);
        active=Math.Clamp(active,0,Math.Max(0,pieces.Length-1)); // the view may refuse one piece too many
        Selected?.Invoke(active);
    }
    internal void DeleteActive(){if(!Gesturing&&pieces.Length>0)Apply(SoundPieces.Remove(pieces,active));}
    internal void RestoreActive()
    {
        if(!Gesturing&&pieces.Length>0)Apply(SoundPieces.Window(pieces,active,0,pieces[active].SourceDuration,model.Duration));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if(pieces.Length==0||ActualWidth<=0)return;
        Focus();var p=e.GetPosition(this);
        if(!BeginGesture(p,Keyboard.Modifiers)){Scrubbed?.Invoke(model.XToTime(p.X,ActualWidth));e.Handled=true;return;}
        if(!CaptureMouse())CancelGesture();
        e.Handled=true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);var p=e.GetPosition(this);
        if(Gesturing){UpdateGesture(p);e.Handled=true;return;}
        Cursor=HitGesture(p,Keyboard.Modifiers).Gesture switch
        {
            Gesture.TrimIn or Gesture.TrimOut or Gesture.SourceIn or Gesture.SourceOut=>Cursors.SizeWE,
            Gesture.Move=>Cursors.SizeAll,
            Gesture.Slip or Gesture.SourceSlip=>Cursors.ScrollWE,
            _=>null
        };
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if(!Gesturing)return;
        FlushGesture();e.Handled=true;
    }
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if(Gesturing||pieces.Length==0)return;
        var p=e.GetPosition(this);int hit=PieceAt(p);
        if(hit>=0){active=hit;Focus();Selected?.Invoke(hit);InvalidateVisual();}
        var menu=Menu(model.XToTime(p.X,ActualWidth));
        menu.PlacementTarget=this;ContextMenu=menu;menu.Closed+=(_,_)=>{if(ReferenceEquals(ContextMenu,menu))ContextMenu=null;};menu.IsOpen=true;
        e.Handled=true;
    }
    internal ContextMenu Menu(double at)
    {
        var menu=new ContextMenu();
        void Item(string text,string key,Action action)
        {
            var item=new MenuItem{Header=text,InputGestureText=key};item.Click+=(_,_)=>action();
            AutomationProperties.SetAutomationId(item,"Sound"+text.Replace(" ",""));menu.Items.Add(item);
        }
        Item("Split here","S",()=>SplitAt(at));
        Item("Delete","Del",DeleteActive);
        Item("Use whole file","",RestoreActive);
        return menu;
    }
    protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);CancelGesture();}
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var key=e.Key==Key.System?e.SystemKey:e.Key;
        if(key==Key.Escape&&Gesturing){CancelGesture();e.Handled=true;return;}
        e.Handled=HandleKey(key,Keyboard.Modifiers);
    }
    /// <summary>Left/Right move; Alt trims the start, Alt+Shift the end; Ctrl slips; Shift alone steps a second.</summary>
    internal bool HandleKey(Key key,ModifierKeys modifiers)
    {
        if(pieces.Length==0||Gesturing)return false;
        bool ctrl=(modifiers&ModifierKeys.Control)!=0,shift=(modifiers&ModifierKeys.Shift)!=0,alt=(modifiers&ModifierKeys.Alt)!=0;
        switch(key)
        {
            case Key.Left or Key.Right:
                double sign=key==Key.Left?-1:1,step=sign*(shift&&!alt?1:.1);
                Selected?.Invoke(active);
                Apply(alt?shift?SoundPieces.TrimOut(pieces,active,step,model.Duration):SoundPieces.TrimIn(pieces,active,step,model.Duration):
                    ctrl?SoundPieces.Slip(pieces,active,step):SoundPieces.Move(pieces,active,step,model.Duration));
                return true;
            case Key.Up or Key.Down when pieces.Length>1&&!ctrl&&!alt:
                // Pieces are listed in the order they play.
                Select(Math.Clamp(active+(key==Key.Up?-1:1),0,pieces.Length-1));Selected?.Invoke(active);return true;
            case Key.S when !ctrl&&!alt:SplitAt(model.Position);return true;
            case Key.Delete when !ctrl&&!alt:DeleteActive();return true;
            default:return false;
        }
    }
    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e){base.OnGotKeyboardFocus(e);InvalidateVisual();}
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e){base.OnLostKeyboardFocus(e);InvalidateVisual();}
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if(!Gesturing&&model.Wheel(Keyboard.Modifiers,e.Delta,e.GetPosition(this).X,ActualWidth))e.Handled=true;
    }
    public void Dispose()
    {
        CancelGesture();model.Changed-=Redraw;model.PositionChanged-=Redraw;model.RangePreviewChanged-=Redraw;
        Changed=null;Selected=null;Scrubbed=null;pieces=[];pending=[];startPieces=[];peaks=[];waves.Clear();sourceWave=null;waveKey=default;
    }
}
