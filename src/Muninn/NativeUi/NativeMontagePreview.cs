using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using Muninn.Gallery;
using Muninn.Mpv;

namespace Muninn.NativeUi;

// No HWND in a modal: this is a WPF-composited preview, independent of
// the Watch/Editor surface. All decoder shutdown is awaited by the owner.
internal sealed class NativeMontagePreview:StackPanel
{
    private readonly Image image=new(){Stretch=Stretch.Uniform,Height=240,Focusable=true};
    private readonly Slider seek=new(){Minimum=0,Maximum=.001,SmallChange=.1,LargeChange=5,IsMoveToPointEnabled=true};
    private readonly Slider volume=new(){Minimum=0,Maximum=100,Value=100,Width=100,Margin=new Thickness(8,0,0,0),VerticalAlignment=VerticalAlignment.Center};
    private readonly Button play=new(){Content="Play",MinWidth=80,MinHeight=30};
    private readonly CheckBox mute=new(){Content="Mute",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,0,0)};
    private readonly TextBlock position=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)};
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(66)};
    private MpvMontagePreview? decoder;
    private CancellationTokenSource? stop;
    private Task chain=Task.CompletedTask;
    private long generation;
    private bool presenting,dragging;
    private int lastIndex=-1;
    private readonly string? audioOutput;
    internal event Action<int>? CurrentChanged;

    internal NativeMontagePreview(string? audioOutput=null)
    {
        this.audioOutput=audioOutput;
        Margin=new Thickness(0,8,0,8);
        AutomationProperties.SetAutomationId(this,"ProjectPreview");
        var border=new Border{Child=image,CornerRadius=new CornerRadius(6),ClipToBounds=true};
        border.SetResourceReference(Border.BackgroundProperty,"Sunken");
        Children.Add(border);AutomationProperties.SetAutomationId(image,"ProjectPreviewVideo");
        Children.Add(seek);AutomationProperties.SetAutomationId(seek,"ProjectPreviewSeek");
        var controls=new WrapPanel();Children.Add(controls);controls.Children.Add(play);controls.Children.Add(mute);controls.Children.Add(volume);
        play.SetResourceReference(StyleProperty,"StandardButton");
        mute.SetResourceReference(Control.ForegroundProperty,"Fg1");
        seek.SetResourceReference(StyleProperty,"EdScrub");
        volume.SetResourceReference(StyleProperty,"EdScrub");
        AutomationProperties.SetAutomationId(play,"ProjectPreviewPlay");
        AutomationProperties.SetAutomationId(mute,"ProjectPreviewMute");
        AutomationProperties.SetAutomationId(volume,"ProjectPreviewVolume");
        AutomationProperties.SetName(volume,"Montage preview volume");
        volume.ValueChanged+=(_,_)=>decoder?.SetVolume(volume.Value);
        Children.Add(position);AutomationProperties.SetAutomationId(position,"ProjectPreviewPosition");
        position.SetResourceReference(TextBlock.ForegroundProperty,"Fg2");
        play.Click+=(_,_)=>decoder?.Toggle();
        mute.Checked+=(_,_)=>decoder?.Mute(true);mute.Unchecked+=(_,_)=>decoder?.Mute(false);
        seek.AddHandler(Thumb.DragStartedEvent,new DragStartedEventHandler((_,_)=>dragging=true));
        seek.AddHandler(Thumb.DragCompletedEvent,new DragCompletedEventHandler((_,_)=>{
            dragging=false;if(!presenting)decoder?.Seek(seek.Value);
        }));
        seek.ValueChanged+=(_,_)=>{if(!presenting&&!dragging)decoder?.Seek(seek.Value);};
        image.MouseLeftButtonDown+=(_,_)=>{image.Focus();if(play.IsEnabled)decoder?.Toggle();};
        image.PreviewKeyDown+=(_,e)=>{
            if(!play.IsEnabled)return;
            switch(e.Key)
            {
                case Key.Space:decoder?.Toggle();break;
                case Key.Left:decoder?.Seek(seek.Value-5);break;
                case Key.Right:decoder?.Seek(seek.Value+5);break;
                case Key.Home:decoder?.Seek(0);break;
                case Key.M:mute.IsChecked=mute.IsChecked!=true;break;
                default:return;
            }
            e.Handled=true;
        };
        IsVisibleChanged+=(_,e)=>{if(e.NewValue is false)Pause();};
        timer.Tick+=(_,_)=>Present();
        Reset("Open a project to preview its clips.");
    }

    internal MpvMontagePreview.View? Snapshot=>decoder?.Snapshot();
    internal void Pause()=>decoder?.Pause();
    internal void Select(int index){if(index>=0)decoder?.Select(index);}

    internal void Bind(ProjectWorkspace? workspace,Project? project,MpvMontagePreview.Cursor? resume=null)
    {
        Dispatcher.VerifyAccess();
        var prior=Cancel();
        if(workspace==null||project==null||project.Clips.Count==0)
        {Reset(project==null?"Open a project to preview its clips.":"Add clips to preview the montage.");return;}
        var next=new MpvMontagePreview();decoder=next;
        next.Mute(mute.IsChecked==true);next.SetVolume(volume.Value);
        var cancel=new CancellationTokenSource();stop=cancel;long id=generation;
        Reset("Opening verified preview…");timer.Start();
        chain=RunAfterAsync(prior,id,next,workspace,project,resume,cancel);
    }

    private async Task RunAfterAsync(Task prior,long id,MpvMontagePreview next,ProjectWorkspace workspace,Project project,
        MpvMontagePreview.Cursor? resume,CancellationTokenSource cancel)
    {
        try
        {
            await prior;
            if(id!=generation||cancel.IsCancellationRequested)return;
            await Task.Run(()=>next.RunAsync(workspace,project,resume,cancel.Token,audioOutput));
        }
        catch(OperationCanceledException)when(cancel.IsCancellationRequested){}
        catch(Exception ex)
        {
            Log.Failure(DiagnosticCategory.Editor,"Montage preview worker failed",ex);
            if(id==generation)Reset("Preview unavailable.");
        }
        finally
        {
            if(ReferenceEquals(stop,cancel))stop=null;
            cancel.Dispose();
        }
    }

    private Task Cancel()
    {
        generation++;stop?.Cancel();stop=null;
        decoder=null;lastIndex=-1;timer.Stop();return chain;
    }

    internal async Task<MpvMontagePreview.Cursor?> SuspendAsync()
    {
        Dispatcher.VerifyAccess();
        var cursor=decoder?.CaptureCursor();
        var prior=Cancel();Reset("Preview stopped.");
        await prior;
        return cursor;
    }

    private void Reset(string message)
    {
        presenting=true;
        try{image.Source=null;seek.Value=0;seek.Maximum=.001;play.IsEnabled=seek.IsEnabled=false;play.Content="Play";position.Text=message;}
        finally{presenting=false;dragging=false;}
    }
    private void Present()
    {
        if(decoder==null)return;
        var state=decoder.Snapshot();
        if(state.Error!=null){Reset(state.Error);timer.Stop();return;}
        presenting=true;
        try
        {
            play.IsEnabled=seek.IsEnabled=state.Ready;play.Content=state.Playing?"Pause":"Play";
            seek.Maximum=Math.Max(.001,state.Total);
            if(!dragging)seek.Value=Math.Clamp(state.Position,0,seek.Maximum);
            image.Source=state.Frame;
            position.Text=state.Ready?$"{Fmt.Time(state.Position,false)} / {Fmt.Time(state.Total,false)}  ·  {System.IO.Path.GetFileName(state.Path)}":"Opening verified preview…";
            if(state.Ready&&state.Index!=lastIndex){lastIndex=state.Index;CurrentChanged?.Invoke(lastIndex);}
        }
        finally{presenting=false;}
    }
}
