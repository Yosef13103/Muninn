using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Muninn.Recording;

namespace Muninn.NativeUi;

internal enum ReplayPopoverAction { None,Enable,Disable,RetryRecording,RetrySave,Close }
internal sealed record ReplayPopoverSnapshot(string Title,string Description,string Ink,
    NativeWindow.ReplayMark Mark,NativeWindow.ReplaySource Source,string SourceName,int? TargetFps,
    bool Live,double? Progress,bool Writing,ReplayPopoverAction Action,string ActionLabel,bool ActionEnabled,
    string? SettingsCategory,string? SettingsLabel)
{
    internal static ReplayPopoverSnapshot Off {get;}=new("Instant replay is off",
        "Nothing is being kept in memory. Turn it on here or in Settings → Recording.",
        "Fg3",NativeWindow.ReplayMark.Hollow,NativeWindow.ReplaySource.Unknown,"",null,false,null,false,
        ReplayPopoverAction.Enable,"Turn on instant replay",true,null,null);
}

public partial class NativeWindow
{
    private ReplayPopoverSnapshot replayPopoverSnapshot=ReplayPopoverSnapshot.Off;

    internal static ReplayPopoverSnapshot PresentReplayPopover(bool allowed,bool enabled,RecorderState state,
        ReplayChrome chrome,ReplayFacts facts,string? hotkey,int? fps)
    {
        if(!allowed||!enabled)return ReplayPopoverSnapshot.Off with{ActionEnabled=allowed};
        bool live=state.Running&&!facts.DisplayDenied&&state.Error==null&&state.Mode is not (RecordingMode.Unavailable or RecordingMode.Recovering);
        string? target=facts.TargetSeconds is double seconds&&double.IsFinite(seconds)&&seconds>0?Length(seconds):null;
        string duration=facts.AvailableSeconds is double a&&double.IsFinite(a)&&a>=0?Length(a):"the available replay";
        string source=string.IsNullOrWhiteSpace(state.Summary)?"":state.Summary;
        var view=new ReplayPopoverSnapshot("Waiting for an eligible source",
            "Instant replay is enabled. No recording source is active.",chrome.Ink,chrome.Mark,
            live?facts.Source:ReplaySource.Unknown,live?source:"",live?fps:null,live,null,false,
            ReplayPopoverAction.Disable,"Turn off instant replay",true,"recording","Recording settings");
        if(chrome.Mark==ReplayMark.Saving)
            return view with{Title="Saving clip",Description=facts.RequestedSeconds is >0?
                $"Writing the last {Length(facts.RequestedSeconds.Value)} to your clips folder.":"Writing the available replay to your clips folder.",
                Writing=true,Action=ReplayPopoverAction.None,ActionLabel="Saving…",ActionEnabled=false};
        if(state.Mode==RecordingMode.Recovering)
            return view with{Title="Recovering recording",Description=state.Error??"Muninn is recovering the capture source.",
                Action=ReplayPopoverAction.None,ActionLabel="Recovering…",ActionEnabled=false,SettingsCategory="quality",SettingsLabel="Encoder settings"};
        if(!facts.DisplayDenied&&(state.Mode==RecordingMode.Unavailable||state.Error!=null))
            return view with{Title="Recording unavailable",Description=state.Error??"No eligible recording source is available.",
                Action=ReplayPopoverAction.RetryRecording,ActionLabel="Restart recording",SettingsCategory="quality",SettingsLabel="Encoder settings"};
        if(facts.DisplayDenied)
            return view with{Title="Paused — display not allowed",Description="The recording target is not an allowed display. Muninn will not record another display without permission.",
                Action=ReplayPopoverAction.Close,ActionLabel="Keep paused",SettingsCategory="capture",SettingsLabel="Allowed displays…"};
        if(live&&facts.SaveSucceeded==false)
            return view with{Title="Could not save clip",Description="The clip could not be written. Recording is still active.",
                Action=ReplayPopoverAction.RetrySave,ActionLabel="Try again",ActionEnabled=chrome.CanSave,SettingsCategory="storage",SettingsLabel="Storage settings"};
        if(live&&facts.SaveSucceeded==true)
            return view with{Title="Clip saved",Description="Saved to Clips. Recording continues."};
        if(live&&state.AwaitingFrames&&!state.ReadyEpoch.HasValue&&!facts.SaveCancelled)
            return view with{Title=UiText.Get("capture.quiet"),Description=chrome.CanSave && facts.RetainedSeconds is >0
                ? UiText.Format("capture.quiet.save", Length(facts.TargetSeconds is >0
                    ? Math.Min(facts.TargetSeconds.Value, facts.RetainedSeconds.Value) : facts.RetainedSeconds.Value))
                : facts.RetainedSeconds is >0
                ? UiText.Format("capture.quiet.retained", Length(facts.RetainedSeconds.Value))
                : UiText.Get("capture.quiet.empty")};
        if(live&&chrome.Mark==ReplayMark.Filling)
            return view with{Title="Starting — filling the replay",Description=target!=null&&facts.AvailableSeconds.HasValue?
                $"{duration} of {target} available. "+(chrome.CanSave?"Save clip already works and saves what is available.":"Save clip will be available once the buffer is ready."):
                "Preparing the replay buffer.",Progress=chrome.Fill};
        if(live&&chrome.Mark==ReplayMark.Ready)
            return view with{Title="Instant replay is ready",Description=$"Keeping the last {duration} in memory. "+
                (string.IsNullOrWhiteSpace(hotkey)?"Use Save clip.":$"Press {hotkey} in game, or Save clip.")};
        return view;
    }

    private static string Length(double seconds)=>seconds is >0 and <.05 ? $"{seconds:0.###} s" : seconds>=60&&seconds%60==0?
        $"{seconds/60:0} min":$"{seconds:0.#} s";

    private async Task<bool> PerformReplayPopoverActionAsync(ReplayPopoverAction action)
    {
        if(!LiveRecorderAllowed)return false;
        var host=App.Host!;
        switch(action)
        {
            case ReplayPopoverAction.Enable:return await host.RequestRecordingEnabledAsync(true);
            case ReplayPopoverAction.Disable:return await host.RequestRecordingEnabledAsync(false);
            case ReplayPopoverAction.RetryRecording:return (await host.RequestRecordingRetryAsync()).Accepted;
            case ReplayPopoverAction.RetrySave:return await SaveRecordingAsync();
            default:return false;
        }
    }

    private async void OpenPopoverSettings(string category)
    {
        if(closed||transition||libraryMutation||modalDepth>0)return;
        if(page!="Settings")await ShowNativeWorkspaceAsync("Settings");
        if(OtherWorkspace.Content is NativeSettingsView settings)
        {
            if(category=="updates")settings.SelectUpdatesFromShell();else settings.SelectFromShell(category);
        }
    }
}

/// <summary>Presentation only. Never opens a source; values come from admitted recorder state and actual frame metadata.</summary>
internal sealed class ReplayPopoverBody
{
    private readonly TextBlock title,description,sourceText,metadata,noPreview;
    private readonly Ellipse mark;
    private readonly ProgressBar progress;
    private readonly Border sourceChip;
    private readonly DockPanel liveHeader;
    private readonly StackPanel emptyRow;
    private readonly WrapPanel actions;
    private readonly Button primary,settings;
    private readonly Style? primaryStyle,standardStyle;
    private readonly NativeRecordingPreviewPanel panel;
    private ReplayPopoverSnapshot? current;
    private RecordingPreviewFrame frame;
    private bool changing;
    private readonly Func<ReplayPopoverAction,Task<bool>>? command;
    private readonly Action<string>? openSettings;
    private readonly Action close;
    internal ReplayPopoverBody(Window owner,StackPanel body,DockPanel header,NativeRecordingPreviewPanel panel,
        Func<ReplayPopoverAction,Task<bool>>? command,Action<string>? openSettings,Action close)
    {
        this.panel=panel;this.command=command;this.openSettings=openSettings;this.close=close;
        primaryStyle=owner.TryFindResource("PrimaryButton") as Style;standardStyle=owner.TryFindResource("StandardButton") as Style;
        // The pinned popover can live in a separate window; source tokens still come from its owner.
        foreach(string key in new[]{"CaptureLiveIndicator","CaptureSourceGame","CaptureSourceDesktop","CaptureSourceDiscord","CaptureSourceOther",
            "CaptureSourceGameTint","CaptureSourceDesktopTint","CaptureSourceDiscordTint","CaptureSourceOtherTint"})
            if(owner.TryFindResource(key) is Brush paint)body.Resources[key]=paint;
        var heading=new DockPanel{LastChildFill=true};
        mark=new Ellipse{Width=10,Height=10,StrokeThickness=1.6,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,10,0)};
        DockPanel.SetDock(mark,Dock.Left);heading.Children.Add(mark);
        title=Text("Recording preview",15,"Fg1",true);title.TextWrapping=TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(title,"RecordingPopoverTitle");heading.Children.Add(title);header.Children.Add(heading);
        description=Text("",12,"Fg2");description.TextWrapping=TextWrapping.Wrap;description.LineHeight=18;description.Margin=new Thickness(0,8,0,12);
        AutomationProperties.SetAutomationId(description,"RecordingPopoverDescription");body.Children.Add(description);
        progress=new ProgressBar{Height=4,Maximum=1,Visibility=Visibility.Collapsed,Margin=new Thickness(0,0,0,10)};
        progress.SetResourceReference(Control.ForegroundProperty,"AccentFg");AutomationProperties.SetAutomationId(progress,"RecordingPopoverProgress");body.Children.Add(progress);
        liveHeader=new DockPanel{LastChildFill=true,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,0,10)};
        var liveDot=new Ellipse{Width=7,Height=7,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)};liveDot.SetResourceReference(Shape.FillProperty,"CaptureLiveIndicator");liveHeader.Children.Add(liveDot);
        
        sourceText=Text("",11,"Fg1",true);sourceChip=new Border{Height=20,CornerRadius=new CornerRadius(10),Padding=new Thickness(8,0,8,0),BorderThickness=new Thickness(1),Child=sourceText,Margin=new Thickness(8,0,0,0)};
        AutomationProperties.SetAutomationId(sourceChip,"RecordingPopoverSource");DockPanel.SetDock(sourceChip,Dock.Right);liveHeader.Children.Add(sourceChip);liveHeader.Children.Add(Text("Live recording preview",12,"Fg1",true));body.Children.Add(liveHeader);
        body.Children.Add(panel);
        metadata=Text("",11,"Fg3");metadata.TextWrapping=TextWrapping.Wrap;metadata.Margin=new Thickness(0,8,0,0);AutomationProperties.SetAutomationId(metadata,"RecordingPopoverMetadata");body.Children.Add(metadata);
        emptyRow=new StackPanel{Orientation=Orientation.Horizontal};var eye=new VIcon("eye",14);eye.SetResourceReference(VIcon.InkProperty,"Fg3");eye.Margin=new Thickness(0,0,8,0);emptyRow.Children.Add(eye);
        noPreview=Text("",11,"Fg3");noPreview.MaxWidth=294;noPreview.TextWrapping=TextWrapping.Wrap;emptyRow.Children.Add(noPreview);body.Children.Add(emptyRow);
        actions=new WrapPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,12,0,0)};
        primary=Button(owner,"PopoverReplayAction");settings=Button(owner,"PopoverRecordingSettings");settings.Margin=new Thickness(6,0,0,0);
        primary.Click+=async(_,_)=>await InvokeAsync();
        settings.Click+=(_,_)=>{if(current?.SettingsCategory is { } category){close();openSettings?.Invoke(category);}};
        actions.Children.Add(primary);actions.Children.Add(settings);body.Children.Add(actions);
    }
    private static TextBlock Text(string s,double size,string ink,bool semi=false)
    {
        var text=new TextBlock{Text=s,FontSize=size,FontWeight=semi?FontWeights.SemiBold:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center};
        text.SetResourceReference(TextBlock.ForegroundProperty,ink);return text;
    }
    private static Button Button(Window owner,string id)
    {
        var b=new Button{Height=32,MinWidth=0,MinHeight=0,Padding=new Thickness(10,0,10,0),FontSize=12};
        if(owner.TryFindResource("StandardButton") is Style s)b.Style=s;
        AutomationProperties.SetAutomationId(b,id);return b;
    }
    internal void Apply(ReplayPopoverSnapshot snapshot)
    {
        if(current==snapshot)return;current=snapshot;
        title.Text=snapshot.Title;description.Text=snapshot.Description;
        mark.SetResourceReference(Shape.StrokeProperty,snapshot.Ink);
        if(snapshot.Mark is NativeWindow.ReplayMark.Hollow or NativeWindow.ReplayMark.Filling or NativeWindow.ReplayMark.Saving)mark.Fill=Brushes.Transparent;
        else mark.SetResourceReference(Shape.FillProperty,snapshot.Ink);
        progress.Visibility=snapshot.Progress.HasValue||snapshot.Writing?Visibility.Visible:Visibility.Collapsed;
        progress.Value=snapshot.Progress.GetValueOrDefault();
        progress.IsIndeterminate=snapshot.Writing&&!snapshot.Progress.HasValue&&!LayoutMotion.ReducedMotion;
        AutomationProperties.SetName(progress,snapshot.Writing?"Writing clip":"Replay filled");
        liveHeader.Visibility=panel.Visibility=metadata.Visibility=snapshot.Live?Visibility.Visible:Visibility.Collapsed;
        emptyRow.Visibility=snapshot.Live?Visibility.Collapsed:Visibility.Visible;
        noPreview.Text=snapshot.Mark==NativeWindow.ReplayMark.Hollow&&snapshot.Action==ReplayPopoverAction.Enable?
            "No preview while recording is off. Nothing is captured.":"No current preview. No recording frame is being displayed.";
        string? source=snapshot.Source switch{NativeWindow.ReplaySource.Game=>"Game",NativeWindow.ReplaySource.Desktop=>"Desktop",NativeWindow.ReplaySource.Discord=>"Discord",NativeWindow.ReplaySource.Utility=>"App",_=>null};
        sourceChip.Visibility=source==null?Visibility.Collapsed:Visibility.Visible;sourceText.Text=source??"";
        var hue=snapshot.Source switch{NativeWindow.ReplaySource.Game=>"CaptureSourceGame",NativeWindow.ReplaySource.Desktop=>"CaptureSourceDesktop",
            NativeWindow.ReplaySource.Discord=>"CaptureSourceDiscord",_=>"CaptureSourceOther"};
        sourceText.SetResourceReference(TextBlock.ForegroundProperty,hue);
        sourceChip.SetResourceReference(Border.BorderBrushProperty,hue);
        sourceChip.SetResourceReference(Border.BackgroundProperty,hue+"Tint");
        sourceChip.ToolTip="Current capture source (read-only)";
        primary.Style=snapshot.Action is ReplayPopoverAction.Enable or ReplayPopoverAction.RetrySave or ReplayPopoverAction.RetryRecording ? primaryStyle:standardStyle;
        primary.Content=snapshot.ActionLabel;primary.IsEnabled=!changing&&snapshot.ActionEnabled&&command!=null;
        AutomationProperties.SetName(primary,snapshot.ActionLabel);
        settings.Content=snapshot.SettingsLabel??"";settings.Visibility=snapshot.SettingsCategory==null?Visibility.Collapsed:Visibility.Visible;
        settings.IsEnabled=openSettings!=null;AutomationProperties.SetName(settings,snapshot.SettingsLabel??"Recording settings");
        UpdateMetadata();
    }
    internal void Frame(RecordingPreviewFrame value){if(frame==value)return;frame=value;UpdateMetadata();}
    private void UpdateMetadata()
    {
        if(current is not {Live:true} snapshot){metadata.Text="";return;}
        var s=snapshot.SourceName;
        if(frame.Status==RecordingPreviewStatus.Live)
            s+=(s.Length==0?"":" · ")+$"{frame.SourceWidth} × {frame.SourceHeight}"+
                (snapshot.TargetFps is int fps?$" · {fps} fps target":"")+$" · preview {frame.Width} × {frame.Height} · ~10 fps · only while open";
        else s+=(s.Length==0?"":" · ")+"No current frame";
        metadata.Text=s;
    }
    private async Task InvokeAsync()
    {
        if(changing||current is not {} snapshot||!snapshot.ActionEnabled||command==null)return;
        if(snapshot.Action==ReplayPopoverAction.Close){close();return;}
        changing=true;primary.IsEnabled=false;
        try{if(!await command(snapshot.Action))description.Text="Could not change instant replay. Check that settings can be saved, or try again when the recorder is idle.";}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Capture,"Recording popover command rejected",ex);description.Text="Recording request failed. Review settings.";}
        finally{changing=false;primary.IsEnabled=current?.ActionEnabled==true;}
    }
}
