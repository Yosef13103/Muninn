using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using QuickClip.Media;

namespace QuickClip.NativeUi;

/// <summary>Source-aligned imported audio region. No fictitious waveform or decoder ownership.
/// A drag previews only the region and commits once on release; Escape/capture loss cancels.</summary>
internal sealed class NativeExternalSoundLane : FrameworkElement, IDisposable
{
    private readonly TimelineModel model;
    private readonly Brush ink;
    private EditorSound? sound;
    private float[] peaks=[];
    private DrawingGroup? waveformDrawing;
    private (double Start,double End,double Width,double Height,double Offset,double TrimStart,double TrimLength) waveformKey;
    private bool soloed,excluded;
    internal int PeakCount=>peaks.Length;
    internal void SetPeaks(float[] value){if(ReferenceEquals(peaks,value))return;peaks=value;waveformDrawing=null;InvalidateVisual();}
    internal void SetSoloState(bool solo,bool dim){if(soloed==solo&&excluded==dim)return;soloed=solo;excluded=dim;InvalidateVisual();}
    private double startX,startOffset,secondsPerPixel,pending;
    private bool dragging;
    internal bool Gesturing=>dragging;
    internal event Action<double>? Moved;
    internal event Action? Selected;

    internal NativeExternalSoundLane(TimelineModel model,int ordinal)
    {
        this.model=model;ink=EditorPalette.Stem(ordinal);
        Focusable=true;ClipToBounds=true;Cursor=Cursors.SizeWE;
        model.Changed+=Redraw;model.PositionChanged+=Redraw;model.RangePreviewChanged+=Redraw;
        AutomationProperties.SetAutomationId(this,"ExternalSoundLane"+ordinal);
        ToolTip="Drag this sound along the source timeline. Left/right moves it by 0.1 seconds. Escape cancels.";
    }
    internal void SetSound(EditorSound? next)
    {
        if(sound==next)return;
        CancelGesture();
        if(sound==null||next==null||ExternalSoundWaveform.Key(sound)!=ExternalSoundWaveform.Key(next)){peaks=[];waveformDrawing=null;}
        sound=next;
        AutomationProperties.SetName(this,next==null?"Added sound":$"Added sound {System.IO.Path.GetFileName(next.Source.Path)}, starts at {Fmt.Time(next.Offset)}, length {Fmt.Time(next.TrimLength)}");
        InvalidateVisual();
    }
    private void Redraw(){if(sound!=null)InvalidateVisual();}
    internal static double ClampOffset(EditorSound sound,double duration,double offset)=>
        Math.Clamp(offset,Math.Max(-EditorSound.MaxDuration,-sound.TrimLength+EditorSound.MinTrim),
            Math.Min(EditorSound.MaxDuration,Math.Max(0,duration-EditorSound.MinTrim)));
    internal Rect Region(double offset)
    {
        double left=Math.Clamp(model.TimeToX(offset,ActualWidth),0,ActualWidth);
        double right=Math.Clamp(model.TimeToX(offset+(sound?.TrimLength??0),ActualWidth),0,ActualWidth);
        return new Rect(left,3,Math.Max(0,right-left),Math.Max(0,ActualHeight-6));
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRoundedRectangle(TryFindResource("Raised2") as Brush??Brushes.Transparent,null,new Rect(0,0,ActualWidth,ActualHeight),4,4);
        if(sound==null||ActualWidth<=0||ActualHeight<=6)return;
        var region=Region(dragging?pending:sound.Offset);
        if(region.Width>0)
        {
            dc.PushOpacity(sound.Muted||excluded ? .18 : .35);
            dc.DrawRoundedRectangle(ink,null,region,3,3);dc.Pop();
            dc.PushOpacity(sound.Muted||excluded ? .35 : 1);
            dc.PushClip(new RectangleGeometry(region));
            if(peaks.Length>0)
            {
                double offset=dragging?pending:sound.Offset,mid=region.Top+region.Height/2;
                var key=(model.ViewStart,model.ViewEnd,ActualWidth,ActualHeight,offset,sound.TrimStart,sound.TrimLength);
                if(waveformDrawing==null||waveformKey!=key)
                {
                    waveformKey=key;
                    var drawing=new DrawingGroup();
                    using(var wave=drawing.Open())
                    {
                        var pen=new Pen(ink,1);
                        int left=(int)Math.Floor(region.Left),right=(int)Math.Ceiling(region.Right);
                        for(int x=left;x<right;x++)
                        {
                            double from=Math.Max(sound.TrimStart,sound.TrimStart+model.XToTime(x,ActualWidth)-offset);
                            double to=Math.Min(sound.TrimStart+sound.TrimLength,sound.TrimStart+model.XToTime(x+1,ActualWidth)-offset);
                            if(to<=from)continue;
                            double height=ExternalSoundWaveform.Peak(peaks,from,to)*region.Height*.48;
                            wave.DrawLine(pen,new Point(x+.5,mid-height),new Point(x+.5,mid+height));
                        }
                    }
                    if(drawing.CanFreeze)drawing.Freeze();
                    waveformDrawing=drawing;
                }
                dc.DrawDrawing(waveformDrawing);
            }
            dc.Pop();
            dc.DrawRoundedRectangle(null,new Pen(ink,soloed?2:1),region,3,3);dc.Pop();
        }
        NativeTimeline.DrawLaneBoundaries(dc,model,this,ActualWidth,ActualHeight);
        double at=model.TimeToX(model.Position,ActualWidth);
        if(at>=0&&at<=ActualWidth)
            dc.DrawLine(new Pen(TryFindResource("Fg1") as Brush??Brushes.White,1),new Point(at,0),new Point(at,ActualHeight));
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if(sound==null||ActualWidth<=0||!Region(sound.Offset).Contains(e.GetPosition(this)))return;
        Focus();Selected?.Invoke();
        if(!CaptureMouse())return;
        startX=e.GetPosition(this).X;startOffset=pending=sound.Offset;secondsPerPixel=model.ViewSpan/ActualWidth;
        dragging=true;e.Handled=true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if(!dragging||sound==null)return;
        pending=ClampOffset(sound,model.Duration,startOffset+(e.GetPosition(this).X-startX)*secondsPerPixel);Redraw();e.Handled=true;
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if(!dragging)return;
        FlushGesture();e.Handled=true;
    }
    protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);CancelGesture();}
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if(e.Key==Key.Escape&&dragging){CancelGesture();e.Handled=true;return;}
        if(sound==null||dragging||e.Key is not (Key.Left or Key.Right))return;
        Selected?.Invoke();Moved?.Invoke(ClampOffset(sound,model.Duration,sound.Offset+(e.Key==Key.Left?-.1:.1)));e.Handled=true;
    }
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if(!dragging&&model.Wheel(Keyboard.Modifiers,e.Delta,e.GetPosition(this).X,ActualWidth))e.Handled=true;
    }
    internal void FlushGesture()
    {
        if(!dragging)return;
        double value=pending;dragging=false;if(IsMouseCaptured)ReleaseMouseCapture();Redraw();
        if(sound!=null&&Math.Abs(value-sound.Offset)>.000001)Moved?.Invoke(value);
    }
    internal void CancelGesture(){if(!dragging)return;dragging=false;if(IsMouseCaptured)ReleaseMouseCapture();Redraw();}
    public void Dispose(){CancelGesture();model.Changed-=Redraw;model.PositionChanged-=Redraw;model.RangePreviewChanged-=Redraw;Moved=null;Selected=null;sound=null;peaks=[];waveformDrawing=null;}
}
