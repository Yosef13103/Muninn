using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Controls;
using System.Windows.Shapes;
using System.Windows.Threading;
using Muninn.Media;
using Muninn.Library;
using Muninn.Recording;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    private Shell.RecordingBadge? windowRecordingBadge;
    private NativeCaptureStatus? capturePill;
    private Grid? captureMark;
    private ProgressBar? captureFill;
    private (ReplayMark Mark, string Ink, bool ReducedMotion)? drawnReplayMark;
    private string? captureWarning;
    private TextBlock? captureLabel,captureTime;
    private VIcon? captureTransfer;
    private Button? captureSave;
    private bool savingRecording,recorderViewStarted;
    private NativeRecordingPreviewPopover? recordingPreview;
    private string? recordingPreviewPage;
    private readonly DispatcherTimer captureTimer=new(){Interval=TimeSpan.FromSeconds(1)};
    internal static bool LiveRecorderAllowed=>System.Windows.Application.Current is App {NativeProduction:true}&&App.Host?.RecorderCommandsAllowed==true;
    internal enum ReplaySource { Unknown, Game, Desktop, Discord, Utility }
    internal enum ReplayMark { Hollow, Filling, Ready, Saving, Paused, Warning, Completed }

    internal readonly record struct ReplayFacts(
        ReplaySource Source,
        double? AvailableSeconds = null,
        double? TargetSeconds = null,
        bool SaveInProgress = false,
        bool DisplayDenied = false, bool? SaveSucceeded = null,
        int? RequestedSeconds = null, double? ActualSeconds = null, bool SaveCancelled = false,
        double? RetainedSeconds = null);

    internal readonly record struct ReplayChrome(
        string Label, string Ink, ReplayMark Mark, bool CanSave, double? Fill = null);

    private static bool IsKnownSeconds(double? seconds) =>
        seconds is double value && double.IsFinite(value) && value >= 0;

    internal static ReplayChrome PresentReplay(
        bool allowed, bool enabled, RecorderState state, bool shellSaving,
        ReplayFacts facts = default)
    {
        if (!allowed || !enabled)
            return new("Recording off", "Fg3", ReplayMark.Hollow, false);
        if (shellSaving || facts.SaveInProgress)
            return new(facts.RequestedSeconds is > 0 ? $"Saving last {facts.RequestedSeconds} s" : "Saving clip", "AccentFg", ReplayMark.Saving, false);
        if (state.Mode == RecordingMode.Recovering)
            return new("Recovering", "Warn", ReplayMark.Warning, false);
        if (facts.DisplayDenied)
            return new("Paused display not allowed", "Warn", ReplayMark.Paused, false);
        if (state.Mode == RecordingMode.Unavailable || state.Error != null)
            return new("Can't record", "Err", ReplayMark.Warning, false);
        if (!state.Running)
            return new("Waiting for source", "Warn", ReplayMark.Hollow, false);

        if (facts.SaveCancelled)
            return new("Save cancelled", "Fg2", ReplayMark.Paused, state.SaveEpoch.HasValue);
        if (facts.SaveSucceeded is bool saved)
            return new(saved ? IsKnownSeconds(facts.ActualSeconds) ? $"Saved {facts.ActualSeconds:0.#} s" : "Clip saved" : "Save failed",
                saved ? "Ok" : "Err", saved ? ReplayMark.Completed : ReplayMark.Warning, state.SaveEpoch.HasValue);
        if (state.AwaitingFrames && !state.ReadyEpoch.HasValue)
            return state.SaveEpoch.HasValue
                ? new(UiText.Get("capture.quiet.holding"), "Ok", ReplayMark.Ready, true)
                : new(UiText.Get("capture.quiet"), "Fg2", ReplayMark.Paused, false);
        if (state.ReadyEpoch.HasValue && !(IsKnownSeconds(facts.AvailableSeconds) &&
            facts.TargetSeconds is > 0 && facts.AvailableSeconds < facts.TargetSeconds))
            return new(IsKnownSeconds(facts.AvailableSeconds)
                ? facts.TargetSeconds is > 0 ? $"Ready · {facts.TargetSeconds:0.#} s target" : $"Ready last {facts.AvailableSeconds:0.#} s" : "Ready",
                "Ok", ReplayMark.Ready, true);

        if (IsKnownSeconds(facts.AvailableSeconds) &&
            IsKnownSeconds(facts.TargetSeconds) && facts.TargetSeconds is > 0)
        {
            double actual = facts.AvailableSeconds.GetValueOrDefault();
            double target = facts.TargetSeconds.Value;
            return new($"Filling {actual:0.#} of {target:0.#} s", "AccentFg",
                ReplayMark.Filling, state.ReadyEpoch.HasValue, Math.Clamp(actual / target, 0, 1));
        }

        return new("Starting", "AccentFg", ReplayMark.Filling, false);
    }
    internal static ReplaySource ReplaySourceFor(RecorderState state) => !state.Running ? ReplaySource.Unknown : state.Mode switch
    {
        RecordingMode.GameTriggered => ReplaySource.Game,
        RecordingMode.ManualDesktop => ReplaySource.Desktop,
        RecordingMode.Companion => ReplaySource.Discord,
        RecordingMode.Utility => ReplaySource.Utility,
        _ => ReplaySource.Unknown
    };

    internal static string ReplayLabel(ReplayChrome view, ReplaySource source)
    {
        string? sourceName = source switch
        {
            ReplaySource.Game => "Game",
            ReplaySource.Desktop => "Desktop",
            ReplaySource.Discord => "Discord",
            ReplaySource.Utility => "App",
            _ => null
        };
        return sourceName == null ? view.Label : $"{view.Label} · {sourceName}";
    }

    private void UpdateReplayVisual(ReplayChrome view, ReplaySource source, ReplayFacts facts, string sourceName)
    {
        // The held time leads. While replay is simply running, the words beside it name the source instead of repeating it.
        double? held = source == ReplaySource.Unknown ? null : HeldSeconds(facts);
        captureTime!.Text = held is double seconds ? ReplayClock(seconds) : "";
        captureLabel!.Text = held.HasValue && IsKnownSeconds(facts.AvailableSeconds) && sourceName.Length > 0 && view.Mark is ReplayMark.Ready or ReplayMark.Filling
            ? sourceName : ReplayLabel(view, source);
        if (source == ReplaySource.Discord && view.Mark is (ReplayMark.Ready or ReplayMark.Filling))
            captureLabel.Foreground = DiscordReplayBrush;
        else
            Res(captureLabel, TextBlock.ForegroundProperty, "Fg2");

        captureFill!.Value = view.Fill ?? ReplayFill(facts);
        captureFill.Visibility = Shown(captureLabel.Visibility != Visibility.Collapsed && (view.Fill.HasValue || held.HasValue));

        bool reduced = LayoutMotion.ReducedMotion || !IsLoaded;
        var mark = (view.Mark, view.Ink, reduced);
        if (drawnReplayMark == mark) return;
        drawnReplayMark = mark;

        if (captureMark!.Children.Count != 0 &&
            captureMark.Children[0].RenderTransform is RotateTransform previous)
            previous.BeginAnimation(RotateTransform.AngleProperty, null);
        captureMark.Children.Clear();

        string data = view.Mark switch
        {
            ReplayMark.Filling or ReplayMark.Saving => "M 5,0 A 5,5 0 1 1 0,5",
            ReplayMark.Completed => "M 1,6 L 5,10 L 12,2",
            ReplayMark.Paused => "M 3,2 L 3,10 M 8,2 L 8,10",
            ReplayMark.Warning => "M 6,0 L 12,11 L 0,11 Z M 6,3 L 6,6 M 6,8 L 6,9",
            _ => ""
        };

        Shape symbol;
        if (data.Length == 0)
        {
            var circle = new Ellipse { Width = 8, Height = 8, StrokeThickness = 1.5 };
            if (view.Mark == ReplayMark.Ready)
            {
                var halo = new Ellipse { Width = 14, Height = 14, Opacity = .25 };
                Res(halo, Shape.FillProperty, "Ok");
                captureMark.Children.Add(halo);
                Res(circle, Shape.FillProperty, "Ok");
            }
            symbol = circle;
        }
        else
        {
            symbol = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(data), StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            };
        }

        symbol.HorizontalAlignment = HorizontalAlignment.Center;
        symbol.VerticalAlignment = VerticalAlignment.Center;
        Res(symbol, Shape.StrokeProperty, view.Ink);
        captureMark.Children.Add(symbol);

        if (!reduced && view.Mark is (ReplayMark.Filling or ReplayMark.Saving))
        {
            var rotation = new RotateTransform();
            symbol.RenderTransformOrigin = new Point(.5, .5);
            symbol.RenderTransform = rotation;
            rotation.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(
                0, 360, new Duration(TimeSpan.FromSeconds(view.Mark == ReplayMark.Saving ? .7 : 1.1)))
            {
                RepeatBehavior = RepeatBehavior.Forever
            });
        }
    }

    private static readonly Brush DiscordReplayBrush = B("#5865F2");

    private void UpdateCaptureChrome()
    {
        if(capturePill==null||captureMark==null||captureFill==null||captureLabel==null||captureSave==null)return;
        bool allowed=LiveRecorderAllowed;
        var state=allowed?Recorder.Instance.State:new RecorderState(false,null,"",[],[]);
        bool enabled=AppSettings.Current.RecordingEnabled;
        if(allowed)
        {
            var badge=Shell.RecordingStatusIcon.From(enabled,state,App.Host!.FullRecordingStatusNow.Phase);
            if(windowRecordingBadge!=badge)
            {
                windowRecordingBadge=badge;
                if(Shell.RecordingStatusIcon.StatusIcon(Shell.RecordingBadge.Off) is {} icon)Icon=icon;
                TaskbarItemInfo??=new System.Windows.Shell.TaskbarItemInfo();
                TaskbarItemInfo.Overlay=Shell.RecordingStatusIcon.Overlay(badge);
                TaskbarItemInfo.Description=badge switch
                {
                    Shell.RecordingBadge.Manual=>RecordingText.Get("recording.taskbar.active"),
                    Shell.RecordingBadge.Game=>"Recording a game",
                    Shell.RecordingBadge.Desktop=>"Recording the desktop",
                    Shell.RecordingBadge.Companion=>"Recording a companion app",
                    Shell.RecordingBadge.Standby=>"Instant replay on standby",
                    _=>"Recording off"
                };
            }
        }
        var recorder=allowed?Recorder.Instance:null;
        var sample=recorder?.BufferStatus;
        if(sample?.ReadyEpoch!=state.ReadyEpoch)sample=null;
        var activity=recorder?.SaveActivity;
        bool terminal=ReplaySaveFeedback.ShouldShow(activity,Environment.TickCount64);
        var facts=new ReplayFacts(ReplaySourceFor(state),sample?.Available.TotalSeconds,sample?.TargetSeconds,
            activity?.Stage==ReplaySaveStage.Saving,
            DisplayDenied:state.DisplayDenied,
            SaveSucceeded:terminal?(activity?.Stage switch{ReplaySaveStage.Succeeded=>true,ReplaySaveStage.Failed=>false,_=>(bool?)null}):null,
            RequestedSeconds:activity?.RequestedSeconds,ActualSeconds:terminal?activity?.ActualDuration?.TotalSeconds:null,
            SaveCancelled:terminal&&activity?.Stage==ReplaySaveStage.Cancelled,
            RetainedSeconds:recorder?.QuietReplay?.Retained.TotalSeconds);
        var view=PresentReplay(allowed,enabled,state,savingRecording,facts);
        var source=allowed&&enabled&&facts.Source!=ReplaySource.Unknown?" - "+facts.Source:"";
        var description=allowed?view.Label+source+(string.IsNullOrWhiteSpace(state.Summary)?"":" - "+state.Summary)+(state.Error==null?"":" - "+state.Error):"Recording off - isolated preview";
        captureWarning=allowed&&enabled&&(state.Error!=null||state.Mode==RecordingMode.Unavailable)?state.Error??"Recording unavailable":null;
        replayPopoverSnapshot=PresentReplayPopover(allowed,enabled,state,view,facts,App.Host?.ActiveSaveShortcut?.ToString(),
            state.Running?recorder?.PreviewTargetFps:null);
        // Clips lists pending transfers itself; every other page keeps the warning in the live status.
        bool transferring=!IsGallery&&PendingSource.Snapshot().Length>0;
        captureTransfer!.Visibility=Shown(transferring);
        if(transferring)description+=" - "+UiText.Get("transfer.pending");
        capturePill.UpdateDescription(description);
        bool previewAllowed=allowed&&AppSettings.Current.RecordingEnabled&&state.Running&&
            state.Mode is not (RecordingMode.Recovering or RecordingMode.Unavailable)&&state.Error==null;
        capturePill.SetPreviewAction(allowed?ToggleRecordingPreview:null);
        if(!allowed || recordingPreview!=null && recordingPreviewFrames!=previewAllowed)RetireRecordingPreview();
        recordingPreview?.RefreshPresentation();
        UpdateReplayVisual(view,allowed&&enabled?facts.Source:ReplaySource.Unknown,facts,replayPopoverSnapshot.SourceName);
        captureSave.IsEnabled=view.CanSave;captureSave.ToolTip=allowed?view.CanSave?"Save the available replay buffer":description:"Recording disabled in native qualification";
        UpdateReplayDashboard(allowed&&enabled,view,facts,description,captureSave.ToolTip);
        UpdateRecordLane();
        RestorePinnedPreview();
    }
    private void ToggleRecordingPreview(){repinRecordingPreview=false;ShowRecordingPreview(toggle:true);}

    private bool recordingPreviewFrames;
    private void ShowRecordingPreview(bool toggle)
    {
        if(closed||capturePill==null||!LiveRecorderAllowed||modalDepth>0||transition)return;
        CloseActivityHistory(restoreFocus:false);
        var host=App.Host!;
        var state=Recorder.Instance.State;
        bool frames=AppSettings.Current.RecordingEnabled&&state.Running&&state.Error==null&&
            state.Mode is not (RecordingMode.Recovering or RecordingMode.Unavailable);
        recordingPreviewPage=page;
        if(recordingPreview?.IsDisposed==true||recordingPreviewFrames!=frames)RetireRecordingPreview();
        recordingPreviewFrames=frames;
        recordingPreview??=new NativeRecordingPreviewPopover(this,liveStatusAnchor??capturePill,Recorder.Instance.CreateRecordingPreview(),
            ()=>!closed&&LiveRecorderAllowed&&ReferenceEquals(App.Host,host)&&
                (!frames||(AppSettings.Current.RecordingEnabled&&Recorder.Instance.IsRunning&&Recorder.Instance.State.Error==null))&&
                modalDepth==0&&fullscreen==null&&TitleBar.IsVisible&&
                (recordingPreview?.IsPinned==true||page==recordingPreviewPage&&!transition),
            showFrames:frames,readManual:host.ReadPersistentDesktopStatusAsync,requestManual:host.RequestPersistentDesktopAsync,
            readStatus:()=>replayPopoverSnapshot,command:PerformReplayPopoverActionAsync,openSettings:OpenPopoverSettings,
            readEpoch:()=>Recorder.Instance.Feedback?.Epoch);
        if(toggle)recordingPreview.Toggle();else recordingPreview.Open();
    }
    private void RetireRecordingPreview()
    {
        recordingPreview?.Dispose();
        recordingPreview=null;
    }
    private void StartRecorderView()
    {
        if(!LiveRecorderAllowed||recorderViewStarted)return;
        recorderViewStarted=true;captureTimer.Tick+=CaptureTick;captureTimer.Start();SubscribeRecordLane(true);
        UpdateLiveStatusSurface();
        UpdateCaptureChrome();
        PollAudioWarnings();
    }
    private void CaptureTick(object? sender,EventArgs e){UpdateLiveStatusSurface();UpdateCaptureChrome();PollLiveResources();PollAudioWarnings();}

    private readonly AudioRouteWarnings audioWarnings = new();

    private void PollAudioWarnings()
    {
        if (closed || !LiveRecorderAllowed || !IsVisible || WindowState == WindowState.Minimized) return;
        var settings = AppSettings.Current;
        RefreshAudioWarnings(settings.UseAudioEndpoints || settings.AppAudio.Enabled ? Recorder.Instance.ReadAudioGraph() : null);
    }

    internal void RefreshAudioWarnings(AudioGraphReading? reading)
    {
        if (page == "Settings" && OtherWorkspace.Content is NativeSettingsView view)
            view.RefreshAudioWarnings(reading);
        else
            ShowSettingsAudioWarning(audioWarnings.Project(AudioRoutingPreferences.Read(AppSettings.Current), null, reading).Count > 0);
    }

    private void StopRecorderView()
    {
        captureTimer.Stop();captureTimer.Tick-=CaptureTick;SubscribeRecordLane(false);StopLiveResources();
        if (OtherWorkspace.Content is NativeSettingsView view) view.DetachAudioWarnings();
        repinRecordingPreview=false;RetireRecordingPreview();capturePill?.SetPreviewAction(null);dashboardStatus?.SetPreviewAction(null);
        recorderViewStarted=false;
        if(captureMark!=null)
            foreach(var symbol in captureMark.Children.OfType<Shape>())
                if(symbol.RenderTransform is RotateTransform rotation)rotation.BeginAnimation(RotateTransform.AngleProperty,null);
        drawnReplayMark=null;
    }
    internal static void QueueRecorderPublication(GalleryDiskChanges changes,string path)=>
        changes.Add(path);
    // AppHost owns the durable save event even when no window exists.
    // Queue the existing scoped refresh only after exact metadata repair.
    internal void QueueRecordedLibraryPublication(string path)
    {
        Dispatcher.VerifyAccess();
        if(closed)return;
        QueueRecorderPublication(pendingDiskChanges,path);
        ScheduleGalleryChanges();
    }
    internal void RefreshRecordedLibraryPublication()
    {
        Dispatcher.VerifyAccess();
        if (closed) return;
        session.Library.Invalidate();
        if (libraryReady) OnPublished();
    }

    internal void RequestRecorderLibraryRefresh()
    {
        if(closed)return;
        session.Library.Invalidate();
        RequestSourceReconciliation();
    }
    internal void OpenRecordingSettings()=>Navigate("Settings");
    internal void OpenUpdateSettings()=>OpenPopoverSettings("updates");
    // AppHost already records the durable "Saved ..." / "Saved on SSD" Activity row (and the one toast) for every
    // successful save, so the on-screen button must not add a second row. Only a missing receipt needs words here.
    internal static string? OnScreenSaveNotice(SavedClip? saved)=>
        saved!=null?null:"Clip was not saved. See recording feedback.";
    private async Task<bool> SaveRecordingAsync()
    {
        if(!LiveRecorderAllowed||savingRecording||captureSave?.IsEnabled!=true)return false;
        savingRecording=true;UpdateCaptureChrome();
        try
        {
            var saved=await App.Host!.RequestSaveClipAsync();
            if(!closed&&OnScreenSaveNotice(saved) is {} notice)Notify(notice);
            return saved != null;
        }
        catch(Exception ex){Log.Failure(DiagnosticCategory.General,"Native save clip failed",ex);if(!closed)Notify("Clip could not be saved.");return false;}
        finally{savingRecording=false;if(!closed)UpdateCaptureChrome();}
    }
    // Automatic consolidation must drain real viewers before mutation. An
    // unresolved binding, transition, modal or active mutation fails closed.
    internal async Task<bool> ReleaseAutomaticReplayViewersAsync(IReadOnlyList<MediaSource> clips,CancellationToken token)
    {
        Dispatcher.VerifyAccess();token.ThrowIfCancellationRequested();
        if(closed)return true;
        if(transition||closingPending||libraryMutation||session.MutationActive||modalDepth>0)return false;
        libraryMutation=true;
        try
        {
            await DrainGalleryHoverAsync();token.ThrowIfCancellationRequested();
            if(activeClip is not {} active)return true;
            if(!session.TryBoundSource(active.Id,out var source)||source==null)return false;
            bool affected=clips.Any(c=>SavedRecordingFolders.Paths.Equals(c.Path,source.Path)||c.Stamp==source.Stamp);
            if(!affected&&SharedReplayManifest.IsManifest(source.Path))
                affected=await Task.Run(()=>ReplayOverlapService.IsReplayAlias(source,clips,token),token);
            // An automatic job is not permission to close an active player or editor.
            // Affected viewers retain their leases; the consolidator must defer the group.
            // The backend still independently verifies exclusive ownership at commit.
            return !affected;
        }
        catch(OperationCanceledException){throw;}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native viewer release failed",ex);return false;}
        finally{libraryMutation=false;}
    }
}
