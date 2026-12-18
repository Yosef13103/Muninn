using System.Windows;
using System.Windows.Controls;

namespace QuickClip.NativeUi;

/// <summary>Keep Share mounted while Export enters on its right. Width changes move Share
/// naturally in the right-anchored header; they never reparent the media surface.</summary>
internal sealed class NativeMediaActionStrip : StackPanel
{
    private readonly Border reveal;
    private readonly StackPanel export;
    internal Button Share { get; }
    internal double RevealWidth=>reveal.Visibility==Visibility.Visible?reveal.DesiredSize.Width:0;
    internal NativeMediaActionStrip(Button share,StackPanel export)
    {
        Share=share;this.export=export;
        Orientation=Orientation.Horizontal;VerticalAlignment=VerticalAlignment.Center;
        export.HorizontalAlignment=HorizontalAlignment.Left;
        reveal=new Border{Child=export,Padding=new Thickness(8,0,0,0),Visibility=Visibility.Collapsed};
        Children.Add(Share);Children.Add(reveal);
    }
    internal void SetEditor(bool value,bool animate)
    {
        // Reserve the real hit target before measuring; never depend on a
        // render callback to reach nonzero width after entering the editor.
        if(!value&&export.IsKeyboardFocusWithin)Share.Focus();
        Share.SetResourceReference(StyleProperty,value?"StandardButton":"PrimaryButton");
        // Let WPF remeasure the whole strip when templates, labels or DPI change.
        reveal.Visibility=value?Visibility.Visible:Visibility.Collapsed;
    }
}
