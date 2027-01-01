using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Muninn.NativeUi;

public partial class WatchView
{
    private bool playerControlsPrepared;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        // These are the view's persistent controls, shared across template and mode changes.
        if(playerControlsPrepared)return;
        playerControlsPrepared=true;

        VideoSlot.SetResourceReference(FocusVisualStyleProperty,"FocusRing");
        AutomationProperties.SetHelpText(VideoSlot,"Space plays or pauses. F11 toggles full screen.");
        AutomationProperties.SetHelpText(Seek,"Use the arrow keys to seek. Home jumps to the start and End to the end.");
        AutomationProperties.SetAcceleratorKey(ResolutionBadge,"Ctrl+0");
        AutomationProperties.SetAcceleratorKey(previous,"[");
        AutomationProperties.SetAcceleratorKey(next,"]");
        AutomationProperties.SetAcceleratorKey(inspectorToggle,"Ctrl+.");
        foreach(var button in new[]{watchPlay,quickPlay,advPlay})AutomationProperties.SetAcceleratorKey(button,"Space");
        foreach(var button in new[]{mute,advMute})AutomationProperties.SetAcceleratorKey(button,"M");
        foreach(var button in new[]{loopToggle,quickLoopToggle})AutomationProperties.SetAcceleratorKey(button,"L");
        foreach(var clock in new[]{watchClock,quickClock,advClock})clock.FontWeight=FontWeights.SemiBold;
        foreach(var total in new[]{watchTotal,advTotal})total.SetResourceReference(TextBlock.ForegroundProperty,"Fg2");
        // Match the seek bar's accent fill. Leave clearance for the thumb at both endpoints.
        foreach(var slider in new[]{volume,advVolume})
        {
            slider.SetResourceReference(StyleProperty,"EdScrub");
            slider.Height=26;
            slider.Margin=new Thickness(8,0,8,0);
        }
        AutomationProperties.SetAcceleratorKey(fullscreen,"F11");
        if(advancedFullscreen!=null)AutomationProperties.SetAcceleratorKey(advancedFullscreen,"F11");
        foreach(var button in advancedRight.Children.OfType<Button>())
        {
            if(AutomationProperties.GetAutomationId(button)=="PlaybacksetIn")AutomationProperties.SetAcceleratorKey(button,"I");
            if(AutomationProperties.GetAutomationId(button)=="PlaybacksetOut")AutomationProperties.SetAcceleratorKey(button,"O");
        }

        // The existing transport moves its right-hand commands down as a group. At maximum
        // inspector width even the left group can exceed the preview. Let it flow as well.
        var playback=new WrapPanel{ItemHeight=38};
        var sound=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        var controls=advancedLeft.Children.Cast<UIElement>().ToArray();
        advancedLeft.Children.Clear();
        foreach(var control in controls)
        {
            if(control==advMute||control==advVolume||control==advancedFullscreen)sound.Children.Add(control);
            else playback.Children.Add(control);
        }
        playback.Children.Add(sound);
        advancedLeft.Orientation=Orientation.Vertical;
        advancedLeft.Children.Add(playback);
        advancedRows.RowDefinitions[0].MinHeight=42;
        advancedRows.RowDefinitions[0].Height=GridLength.Auto;
    }
}
