using System.Windows;
using System.Windows.Controls;

namespace QuickClip.NativeUi;

/// <summary>Keep Share mounted while Export enters on its right. Width changes move Share
/// naturally in the right-anchored header; they never reparent the media surface.</summary>
internal sealed class NativeMediaActionStrip : StackPanel
{
    private readonly LayoutMotion motion=new();
    private readonly Border reveal;
    private readonly StackPanel export;
    internal Button Share { get; }
    internal double RevealWidth=>reveal.Width;
    internal NativeMediaActionStrip(Button share,StackPanel export)
    {
        Share=share;this.export=export;
        Orientation=Orientation.Horizontal;VerticalAlignment=VerticalAlignment.Center;
        export.HorizontalAlignment=HorizontalAlignment.Left;
        reveal=new Border{Child=export,ClipToBounds=true,Width=0,Visibility=Visibility.Collapsed};
        Children.Add(Share);Children.Add(reveal);
        Unloaded+=(_,_)=>Complete();
    }
    internal void SetEditor(bool value,bool animate)
    {
        // Reserve the real hit target before measuring; never depend on a
        // render callback to reach nonzero width after entering the editor.
        motion.Cancel(reveal);
        reveal.Visibility=value?Visibility.Visible:Visibility.Collapsed;
        export.Width=double.NaN;
        export.InvalidateMeasure();
        export.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        double natural=export.DesiredSize.Width;
        export.Width=natural;
        double next=value?natural+8:0;
        // Reconcile repeated mode entry as well as transitions.
        Share.SetResourceReference(StyleProperty,value?"StandardButton":"PrimaryButton");
        if(!value&&export.IsKeyboardFocusWithin)Share.Focus();
        reveal.Visibility=Visibility.Visible;
        reveal.IsEnabled=value;reveal.IsHitTestVisible=value;
        export.Margin=new Thickness(0);
        // Left spacing is inside the clip, so it participates in the reveal.
        reveal.Padding=new Thickness(8,0,0,0);
        void Finish(){reveal.Width=next;reveal.Visibility=value?Visibility.Visible:Visibility.Collapsed;}
        // Width is committed with mode state; animation must not hide an action.
        Finish();
        InvalidateMeasure();
    }
    internal void Complete()=>motion.Complete();
}
