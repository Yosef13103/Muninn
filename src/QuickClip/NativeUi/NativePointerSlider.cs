using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace QuickClip.NativeUi;

/// <summary>One absolute pointer gesture from press through capture loss or release.
/// Uses the arranged track's thumb travel, not the enclosing control's width.
/// Ordinary keyboard and automation RangeValue changes still use Slider.
/// </summary>
internal sealed class NativePointerSlider : Slider
{
    internal bool PointerDragging { get; private set; }
    internal double? DoubleClickValue { get; init; }
    internal event Action<double,bool>? PointerValue;
    private bool resetting;
    private double lastPointerValue;

    internal NativePointerSlider() => IsMoveToPointEnabled=false;

    internal bool TryValueAt(Point point,out double value)
    {
        value=Value;
        if(Template?.FindName("PART_Track",this) is not Track track ||
            track.Thumb is not Thumb thumb) return false;
        var p=TranslatePoint(point,track);
        bool vertical=track.Orientation==Orientation.Vertical;
        double extent=vertical?track.ActualHeight:track.ActualWidth;
        double knob=vertical?thumb.DesiredSize.Height:thumb.DesiredSize.Width;
        // Track.ArrangeOverride uses the desired thumb size (clamped to its extent).
        double travel=extent-knob;
        double coordinate=vertical?p.Y:p.X;
        if(!(travel>0)||!double.IsFinite(coordinate))return false;
        double fraction=Math.Clamp((coordinate-knob/2)/travel,0,1);
        if(vertical!=track.IsDirectionReversed)fraction=1-fraction;
        value=Minimum+fraction*(Maximum-Minimum);
        return true;
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if(!IsEnabled||!TryValueAt(e.GetPosition(this),out double v))
        {base.OnPreviewMouseLeftButtonDown(e);return;}
        if(!CaptureMouse()){e.Handled=true;return;}
        PointerDragging=true;
        resetting=e.ClickCount==2&&DoubleClickValue.HasValue;
        Focus();
        e.Handled=true;
        Publish(resetting?DoubleClickValue!.Value:v,false);
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        if(!PointerDragging||!IsMouseCaptured){base.OnPreviewMouseMove(e);return;}
        if(e.LeftButton!=MouseButtonState.Pressed){Finish(lastPointerValue);return;}
        if(!resetting&&TryValueAt(e.GetPosition(this),out double v))Publish(v,false);
        e.Handled=true;
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if(!PointerDragging){base.OnPreviewMouseLeftButtonUp(e);return;}
        e.Handled=true;
        Finish(!resetting&&TryValueAt(e.GetPosition(this),out double v)?v:lastPointerValue);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if(PointerDragging&&!IsMouseCaptured)Finish(lastPointerValue);
    }

    private void Publish(double value,bool final)
    {
        Value=value;
        lastPointerValue=Value;
        PointerValue?.Invoke(lastPointerValue,final);
    }

    private void Finish(double value)
    {
        // ValueChanged remains guarded as a pointer change through the final assignment.
        if(!PointerDragging)return;
        Value=value;
        lastPointerValue=Value;
        PointerDragging=false;
        resetting=false;
        if(IsMouseCaptured)ReleaseMouseCapture();
        PointerValue?.Invoke(lastPointerValue,true);
    }
}
