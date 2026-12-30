using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Muninn.Mpv;
using Muninn.Gallery;

namespace Muninn.NativeUi;

// Dedicated read-only Watch surface. No normal clip commands, registry or drag source.
internal sealed class NativeRetainedPlayer : DockPanel
{
    private readonly Image screen = new(){Stretch=Stretch.Uniform,Focusable=true};
    private readonly TextBlock title = new(){FontSize=20,FontWeight=FontWeights.SemiBold};
    private readonly TextBlock position = new(){Margin=new Thickness(8),VerticalAlignment=VerticalAlignment.Center};
    private readonly Slider seek = new(){Minimum=0,Maximum=.001,IsMoveToPointEnabled=true,SmallChange=.1,LargeChange=5};
    private readonly Slider volume = new(){Minimum=0,Maximum=100,Value=100,Width=100,VerticalAlignment=VerticalAlignment.Center};
    private readonly CheckBox mute = new(){Content="Mute",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8)};
    private readonly ComboBox speed = new(){MinWidth=70,Margin=new Thickness(8)};
    private readonly Button toggle;
    private readonly DispatcherTimer timer = new(){Interval=TimeSpan.FromMilliseconds(100)};
    private MpvRetainedControls? transport;
    private bool presenting,dragging;
    internal NativeRetainedPlayer(Action close)
    {
        Margin=new Thickness(20);Visibility=Visibility.Collapsed;
        AutomationProperties.SetAutomationId(this,"TrashReadOnlyPlayer");
        var header=new StackPanel{Margin=new Thickness(0,0,0,12)};
        SetDock(header,Dock.Top);Children.Add(header);
        var back=Button("Back to Recently Deleted","TrashClosePreview",close);
        back.SetResourceReference(StyleProperty,"OutlineButton");
        var backContent=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        var backGlyph=new VIcon("back"){Width=14,Height=14,Margin=new Thickness(0,0,8,0)};
        backGlyph.SetResourceReference(VIcon.InkProperty,"Fg1");
        backContent.Children.Add(backGlyph);
        backContent.Children.Add(new TextBlock{Text="Back to Recently Deleted",VerticalAlignment=VerticalAlignment.Center});
        back.Content=backContent;AutomationProperties.SetName(back,"Back to Recently Deleted");
        header.Children.Add(back);
        title.SetResourceReference(TextBlock.ForegroundProperty,"Fg1");
        AutomationProperties.SetAutomationId(title,"TrashPreviewTitle");header.Children.Add(title);
        var context=new TextBlock{Text="Recently Deleted · Read-only playback. Restore before editing or sharing.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,0)};
        context.SetResourceReference(TextBlock.ForegroundProperty,"Warn");header.Children.Add(context);
        var footer=new StackPanel{Margin=new Thickness(0,12,0,0)};SetDock(footer,Dock.Bottom);Children.Add(footer);
        AutomationProperties.SetAutomationId(seek,"TrashPlaybackSeek");AutomationProperties.SetName(seek,"Playback position");footer.Children.Add(seek);
        var tools=new WrapPanel();footer.Children.Add(tools);
        toggle=Button("Play","TrashPlaybackToggle",()=>transport?.Toggle());tools.Children.Add(toggle);
        tools.Children.Add(Button("Back 5s","TrashPlaybackBack",()=>Skip(-5)));
        tools.Children.Add(Button("Forward 5s","TrashPlaybackForward",()=>Skip(5)));
        tools.Children.Add(position);tools.Children.Add(mute);tools.Children.Add(volume);tools.Children.Add(speed);
        position.SetResourceReference(TextBlock.ForegroundProperty,"Fg2");
        mute.SetResourceReference(Control.ForegroundProperty,"Fg1");
        seek.SetResourceReference(StyleProperty,"EdScrub");
        volume.SetResourceReference(StyleProperty,"EdScrub");
        AutomationProperties.SetAutomationId(mute,"TrashPlaybackMute");AutomationProperties.SetAutomationId(volume,"TrashPlaybackVolume");
        AutomationProperties.SetName(volume,"Playback volume");AutomationProperties.SetAutomationId(speed,"TrashPlaybackSpeed");AutomationProperties.SetName(speed,"Playback speed");
        speed.ItemsSource=new[]{.5,1d,1.5,2d};speed.SelectedIndex=1;
        speed.SelectionChanged+=(_,_)=>{if(speed.SelectedItem is double rate)transport?.Speed(rate);};
        volume.ValueChanged+=(_,_)=>transport?.Volume(volume.Value);
        mute.Checked+=(_,_)=>transport?.Mute(true);mute.Unchecked+=(_,_)=>transport?.Mute(false);
        seek.AddHandler(Thumb.DragStartedEvent,new DragStartedEventHandler((_,_)=>dragging=true));
        seek.AddHandler(Thumb.DragCompletedEvent,new DragCompletedEventHandler((_,_)=>{dragging=false;transport?.Seek(seek.Value);}));
        seek.ValueChanged+=(_,_)=>{if(!presenting&&!dragging)transport?.Seek(seek.Value);};
        var surface=new Border{Child=screen,CornerRadius=new CornerRadius(10),ClipToBounds=true};
        surface.SetResourceReference(Border.BackgroundProperty,"Sunken");Children.Add(surface);
        AutomationProperties.SetAutomationId(screen,"TrashPreviewVideo");
        screen.MouseLeftButtonDown+=(_,_)=>{screen.Focus();transport?.Toggle();};
        PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Escape){close();e.Handled=true;return;}
            if(!screen.IsKeyboardFocusWithin)return;
            switch(e.Key)
            {
                case Key.Space:transport?.Toggle();break;
                case Key.Left:Skip(-5);break;
                case Key.Right:Skip(5);break;
                case Key.M:mute.IsChecked=mute.IsChecked!=true;break;
                default:return;
            }
            e.Handled=true;
        };
        timer.Tick+=(_,_)=>Present();
        Unloaded+=(_,_)=>timer.Stop();
    }
    private static Button Button(string label,string id,Action action)
    {
        var result=new Button{Content=label,MinHeight=32,Padding=new Thickness(10,4,10,4),Margin=new Thickness(0,4,8,4),HorizontalAlignment=HorizontalAlignment.Left};
        result.SetResourceReference(StyleProperty,"GhostButton");AutomationProperties.SetAutomationId(result,id);
        result.Click+=(_,_)=>action();return result;
    }
    private void Skip(double offset){if(transport is {} controls)controls.Seek(controls.Snapshot().Position+offset);}
    internal void Begin(string name,MpvRetainedControls controls)
    {
        transport=controls;title.Text=name;screen.Source=null;dragging=false;
        controls.Volume(volume.Value);controls.Mute(mute.IsChecked==true);
        if(speed.SelectedItem is double rate)controls.Speed(rate);
        Visibility=Visibility.Visible;Present();timer.Start();screen.Focus();
    }
    internal void Frame(BitmapSource frame)=>screen.Source=frame;
    internal void End()
    {
        timer.Stop();transport=null;dragging=false;screen.Source=null;Visibility=Visibility.Collapsed;
    }
    private void Present()
    {
        var state=transport?.Snapshot();presenting=true;
        try
        {
            bool ready=state?.Ready==true;toggle.IsEnabled=seek.IsEnabled=ready;
            toggle.Content=state?.Playing==true?"Pause":"Play";
            if(!ready){position.Text="Opening verified retained clip…";return;}
            seek.Maximum=Math.Max(.001,state!.Duration);
            if(!dragging)seek.Value=Math.Clamp(state.Position,0,seek.Maximum);
            position.Text=$"{Fmt.CompactDuration(state.Position)} / {Fmt.CompactDuration(state.Duration)}";
        }
        finally{presenting=false;}
    }
}
