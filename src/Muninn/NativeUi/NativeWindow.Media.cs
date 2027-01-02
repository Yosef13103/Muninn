using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Muninn.Library;
using Muninn.Media;
using Muninn.Web;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    private ClipDto? activeClip;
    private WatchView? watch;
    private NativeSurfaceState? surfaceState;
    private NativeSurfaceHost? surface;
    private PlaybackController? player;
    // Decoder construction seam for detached fixture qualification; the normal
    // window always uses the existing embedded mpv renderer.
    internal Func<IntPtr,IPlaybackEngine> PlaybackEngineFactory { get; init; }=hwnd=>new MpvPlaybackEngine(new Mpv.MpvPlayer(hwnd));
    private static readonly TimeSpan MediaLoadTimeout=TimeSpan.FromSeconds(15);
    internal TimeSpan DraftSaveTimeout { get; init; }=SaveDeadline.Duration;
    private PlaybackStateDto? playback;
    private CancellationTokenSource? mediaLife;
    private CancellationTokenSource? mediaRead;
    private long playbackLoadUntil;
    private string mode="Watch";
    private bool transition,closingApproved,closingPending;
    private EditSourceInfo? info;
    private NativeEditView? edit;
    private string? draftRevision,draftWarning;
    private bool draftDirty;
    private readonly DispatcherTimer poll=new(){Interval=TimeSpan.FromMilliseconds(250)};
    private readonly DispatcherTimer saveTimer=new(){Interval=TimeSpan.FromMilliseconds(700)};

    private Task<bool>? saveTask;
    private bool previewEdits;
    private bool restoreInitialDraftPosition;
    // Session-only return state. Never retain a decoder, HWND or editor visual across workspaces.
    private sealed record EditorReturn(ClipDto Clip,string? Mode,double Position,bool Playing,bool Preview,bool Loop,bool EntireSource,NativeLibrarySession.StandaloneMedia? Standalone=null);
    private NativeLibrarySession.StandaloneMedia? standaloneMedia;
    private LibraryPageService MediaLibrary=>standaloneMedia?.Library??session.Library;
    private WebEditorService MediaEditor=>standaloneMedia?.Editor??session.Editor;
    private WebEditDraftService MediaDrafts=>standaloneMedia?.Drafts??session.Drafts;
    private EditorReturn? editorReturn;
    private string? lastEditorMode;
    private bool lastEditorPreview=true;
    private double? initialCursor;
    private bool initialPlaying;
    private string EditorEntryMode=>lastEditorMode??AppSettings.Current.NativeDefaultEditorMode;
    private double CurrentEditorPosition=>initialCursor??settleTarget??(scrubbing?scrubTarget:latestNativePosition??playback?.PositionSeconds??0);
    private bool ReplaceByDefault=>standaloneMedia==null&&edit?.Selection.HasSounds!=true&&AppSettings.Current.NativeDefaultExportAction==AppSettings.ReplaceOriginalExport;
    private void PrepareInitialPlayback(string target,EditorReturn? resume)
    {
        restoreInitialDraftPosition=target!="Watch";
        initialCursor=resume?.Position;
        initialPlaying=resume?.Playing??(target!="Watch"&&AppSettings.Current.GalleryEditorAutoplay);
    }
    private void ResolveInitialDraftCursor(double? savedPosition)
    {
        if(restoreInitialDraftPosition&&initialCursor==null)
            initialCursor=savedPosition??(initialPlaying?0d:null);
        restoreInitialDraftPosition=false;
    }
    private void RestoreInitialCursor()
    {
        if (mode=="Watch" && initialCursor==null && initialPlaying && Ready)
        {
            initialPlaying=false;
            if(!closingPending && !JobsPageOpen && modalDepth==0 && WindowState!=WindowState.Minimized)
                RunCommand(PlaybackAction.Play);
            return;
        }
        if(!Ready||initialCursor is not double at||(playback?.DurationSeconds??info?.Duration) is not double duration)return;
        var playing=initialPlaying;initialCursor=null;initialPlaying=false;
        BeginScrub();resumeAfterSettle=playing;EndScrub(Math.Clamp(at,0,duration));
    }
    private (Rect Bounds,WindowState State,ResizeMode Resize)? fullscreen;
    private UIElement? fullscreenReturnFocus;
    private DeviceRect? lastRect;
    private bool timersWired;
    private void WireMediaTimers()
    {
        if(timersWired)return;timersWired=true;
        poll.Tick+=(_,_)=>UpdatePlayback();
        saveTimer.Tick+=async(_,_)=>{saveTimer.Stop();await SaveDraftAsync();};
    }
    internal Task OpenClipAsync(ClipDto clip,string target)=>
        OpenMediaAsync(clip,target,null,null,activeClip!=null?galleryLaunchCard:null);
    private Task OpenGalleryClipAsync(ClipDto clip,string target)=>
        OpenMediaAsync(clip,target,null,null,new GalleryAction(clip.Id,clip.IndexId,"Clip"));
    private Task OpenClipAsync(ClipDto clip,string target,EditorReturn? resume,NativeLibrarySession.StandaloneMedia? standalone=null)=>
        OpenMediaAsync(clip,target,resume,standalone,null);
    private async Task OpenMediaAsync(ClipDto clip,string target,EditorReturn? resume,NativeLibrarySession.StandaloneMedia? standalone,GalleryAction? launchCard,bool? queuePlay=null)
    {
        if(closed||closingPending||transition||libraryMutation||session.MutationActive||modalDepth>0||!DismissJobsPage())return;
        // Reopening the verified HDD row before transfer cleanup must see
        // the same SSD draft, even if only a queued export holds it open.
        if (standalone == null && resume == null && session.Library.Registry.TryGetBinding(clip.Id, out _, out var binding)
            && binding is MediaSource media && PendingSource.FindPlacement(media) is { } handoff)
        {
            await OpenPendingReplayAsync(handoff.Id, target, async () =>
            {
                // Only a completed draft migration can redirect this click. Reuse the
                // original gallery binding so a replacement cannot inherit the request.
                if (handoff.Migrated && session.Library.Registry.TryGetBinding(clip.Id, out _, out var current)
                    && media.Equals(current))
                    await OpenMediaAsync(clip, target, null, null, launchCard, queuePlay);
                else Notify(UiText.Get("transfer.unavailable"));
            });
            return;
        }
        if(activeClip?.Id==clip.Id){await ChangeModeAsync(target);return;}
        if(standalone==null&&ClipFile(clip) is {} file&&ClipProcessing.IsClaimed(file)){Notify(ProcessingOpenNotice);return;}
        transition=true;openingFile=ClipFile(clip);
        try
        {
            await DrainGalleryHoverAsync();if(closed||closingPending||!await FlushMediaAsync())return;
            // A new clip owns a new visual session. Restore the normal shell
            // before disposing the fullscreen presentation of the old clip.
            if(fullscreen!=null)ToggleVideoFullscreen();
            bool keepWatch=watch!=null&&mode=="Watch"&&target=="Watch"&&ReferenceEquals(OtherWorkspace.Content,watch);
            DetachTrashWorkspace();
            LeaveSettingsWorkspace();
            StopDiscoveryView();await DisposeMediaAsync(keepWatch);if(closed)return;
            WireMediaTimers();queryGeneration++;queryLifetime?.Cancel();
            PauseGalleryChanges();
            standaloneMedia=standalone??resume?.Standalone;
            galleryLaunchCard=launchCard;
            activeClip=clip;mode=target;page=mode=="Watch"?"Player":"Editor";info=null;playback=null;
            editorReturn=null;lastEditorMode=target=="Watch"?null:target;lastEditorPreview=resume?.Preview??true;
            PrepareInitialPlayback(target,resume);
            if(target=="Watch")
            {
                watchManuallyPaused=queuePlay==false;
                initialPlaying=queuePlay==true;
            }
            mediaLife=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            var ct=mediaLife.Token;
            if(watch==null)
            {
                watch=new WatchView();watch.Requested+=OnMediaRequest;
                watch.VideoSlot.SizeChanged+=OnWatchVideoSizeChanged;watch.VideoRectChanged+=QueueMediaLayout;
                watch.LayoutUpdated+=OnMediaLayoutUpdated;
                watch.IsVisibleChanged+=OnMediaVisibilityChanged;
                // Workspace transitions: lay out and re-place the same surface in the frame that moved the slot.
                watch.LayoutFrame+=OnWatchLayoutFrame;
                watch.Queue.SelectionChanged+=OnWatchQueueSelectionChanged;
                watch.Queue.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler(OnWatchQueueScroll));
            }
            watch.SetTier(TierFor());watch.SetDay(DayLabel(clip));loopPart=resume?.Loop??false;
            watch.SetPlaybackOptions(resume?.EntireSource??false,loopPart);
            // Build a direct editor entry before attaching the visual. No intermediate Watch layout.
            if(mode!="Watch")
            {
                if(await EnsureEditorAsync())
                {
                    previewIntent=lastEditorPreview;previewEdits=lastEditorPreview;edit!.SetPreview(previewEdits,false);
                    edit.SetAdvanced(mode=="Advanced");watch.SetMode(mode,edit);
                }
                else
                {
                    mode="Watch";page="Player";lastEditorMode=null;restoreInitialDraftPosition=false;initialCursor=null;initialPlaying=false;
                }
            }
            watch.SetDetails(WatchFacts(clip));
            BuildWatchQueue(clip);
            GalleryList.Visibility=Visibility.Collapsed;SelectionBar.Visibility=Visibility.Collapsed;
            if(!keepWatch)
            {
                OtherWorkspace.Content=watch;OtherWorkspace.Visibility=Visibility.Visible;ShowMediaHeader(true);SetRail(true);ApplyViewport();
            }
            BuildMediaHeader();UpdateLayout();
            if(closingPending)return;
            var inspection=target=="Watch"?new WatchInspection():null;
            await StartPlaybackAsync(clip,ct,inspection);
            if(target=="Watch"&&!closingPending)await InspectMediaAsync(clip,ct,inspection);
            UpdatePlayback();RestoreInitialCursor();if(watch?.VideoSlot.IsVisible==true)watch.VideoSlot.Focus();
        }
        catch(OperationCanceledException){}
        catch(Exception ex){qualificationFailure=ex;Log.Failure(DiagnosticCategory.Editor,"Native playback open failed",ex);Notify("Unable to open verified clip.");}
        finally
        {
            if(!closed&&watch is {} view&&activeClip is {} current)
                SelectQueueClip(view,current);
            transition=false;openingFile=null;
            NotifyReplayViewerReleased();
        }
    }
    private bool CurrentMedia(CancellationToken ct)=>!closed&&!ct.IsCancellationRequested&&mediaLife?.Token==ct;

    // Reads are serialized by the media transition. Quit may interrupt a read, never a draft write.
    private async Task<T> ReadMediaAsync<T>(Func<CancellationToken,Task<T>> read,CancellationToken ct)
    {
        if(closingPending||!CurrentMedia(ct))throw new OperationCanceledException(ct);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        mediaRead=deadline;
        deadline.CancelAfter(MediaLoadTimeout);
        try
        {
            var result=await read(deadline.Token).WaitAsync(deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            if(!CurrentMedia(ct))throw new OperationCanceledException(ct);
            return result;
        }
        catch(OperationCanceledException)when(CurrentMedia(ct)&&deadline.IsCancellationRequested&&!closingPending)
        {throw new TimeoutException("Media load timed out.");}
        finally{if(ReferenceEquals(mediaRead,deadline))mediaRead=null;}
    }
    private async Task<bool> InspectMediaAsync(ClipDto clip,CancellationToken ct,WatchInspection? inspection=null)
    {
        if(info!=null)return true;
        var editor=MediaEditor;
        try{info=await ReadMediaAsync(token=>Task.Run(()=>editor.InspectAsync(clip.Id,token,inspection),token),ct);}
        catch(Exception ex)when(CurrentMedia(ct))
        {
            if(!closingPending)Log.Failure(DiagnosticCategory.Editor,"Native media metadata unavailable",ex);
            return false;
        }
        watch!.SetVideoAspect(info.Width,info.Height);
        if(ReferenceEquals(OtherWorkspace.Content,watch)){UpdateClipFacts();BuildMediaHeader();}
        return true;
    }
    private async Task StartPlaybackAsync(ClipDto clip,CancellationToken ct,WatchInspection? inspection=null)
    {
        // A failed decoder can be replaced without losing the editor, undo history or standalone source.
        if(surface!=null||player!=null)await ReleasePlaybackAsync();
        if(closingPending||!CurrentMedia(ct))throw new OperationCanceledException(ct);
        playback=null;
        try
        {
            surfaceState=new NativeSurfaceState();
            var hwnd=new WindowInteropHelper(this).Handle;
            var openedSurface=new NativeSurfaceHost(hwnd,surfaceState){
                FocusRequested=()=>watch?.VideoSlot.Focus(),
                Zoom=(x,y,d)=>{player?.ZoomAt(x,y,d);UpdatePlayback();},
                PanStart=(x,y)=>player?.BeginPan(x,y)==true,
                PanMove=(x,y)=>{player?.MovePan(x,y);UpdatePlayback();},
                PanEnd=()=>player?.EndPan(),
                CropStart=BeginVideoCropDrag,CropMove=MoveVideoCropDrag,CropEnd=EndVideoCropDrag,CropCursor=VideoCropCursor,
                ResetZoom=()=>{if(activeClip is {} a){player?.ResetViewport(a.Id);UpdatePlayback();}}
            };
            surface=openedSurface;
            var library=MediaLibrary;
            var openedPlayer=new PlaybackController(()=>PlaybackEngineFactory(openedSurface.Handle),
                (id,token)=>Task.Run(()=>library.OpenPlaybackAsync(id,token,inspection),token),surfaceState,new NativeGeometry(this),a=>Dispatcher.BeginInvoke(a));
            player=openedPlayer;
            bool Current()=>CurrentMedia(ct)&&ReferenceEquals(player,openedPlayer)&&playback?.Status!=PlaybackStateDto.Failed;
            openedPlayer.NativeReady+=()=>{if(!Current())return;openedSurface.RefreshInput();UpdatePlayback();if(edit!=null)ApplyEditPreview();RestoreInitialCursor();_=MarkViewedClipAsync(clip);};
            openedPlayer.StateInvalidated+=_=>{if(Current())UpdatePlayback();};
            openedPlayer.NativePositionChanged+=at=>{if(Current())OnNativePosition(at);};
            openedPlayer.NativeVideoGeometryChanged+=()=>{if(Current())RefreshVideoCropGeometry();};
            openedPlayer.NativeSeekRestarted+=()=>{if(Current())OnSeekRestarted();};
            openedPlayer.AutoFitChanged+=()=>{if(Current())UpdatePlayback();};
            playbackLoadUntil=Environment.TickCount64+(long)MediaLoadTimeout.TotalMilliseconds;
            bool prepareDuringProbe = inspection != null && standaloneMedia?.Pending?.IsActive == true;
            await ReadMediaAsync(token=>openedPlayer.OpenAsync(clip.Id,token,prepareDuringProbe),ct);
            if(Current())UpdatePlayback();
        }
        catch(Exception ex)when(CurrentMedia(ct))
        {
            if(!closingPending){qualificationFailure=ex;Log.Failure(DiagnosticCategory.Editor,"Native playback open failed",ex);}
            FailPlayback(clip);
        }
    }
    private void FailPlayback(ClipDto clip)
    {
        poll.Stop();StopPresentation();
        if(playback?.Status!=PlaybackStateDto.Failed)
        {
            player?.CloseAll();
            playback=new(clip.Id,PlaybackStateDto.Failed,true,null,null,100,false,PlaybackStateDto.LoadFailed);
        }
        HideMediaLayout();
        int index=Array.FindIndex(clips,c=>c.Id==clip.Id);
        watch?.Present(Resolution(),info?.Duration??0,0,true,100,false,false,"Playback unavailable. Select a mode to retry.","100%",false,index>0,index>=0&&index<clips.Length-1);
    }
    private void OnWatchVideoSizeChanged(object sender,SizeChangedEventArgs e)=>QueueMediaLayout();
    private void OnWatchLayoutFrame(){if(closed||watch==null)return;UpdateLayout();UpdateMediaLayout();}
    private bool watchManuallyPaused;
    private Task OpenQueueClipAsync(ClipDto clip) => mode=="Watch"
        ? OpenMediaAsync(clip,mode,null,null,galleryLaunchCard,!watchManuallyPaused)
        : OpenClipAsync(clip,mode);

    private async void OnWatchQueueSelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!transition&&watch?.Queue.SelectedItem is WatchView.QueueEntry entry&&entry.Clip.Id!=activeClip?.Id)
            await OpenQueueClipAsync(entry.Clip);
    }

    private static void SelectQueueClip(WatchView view,ClipDto current)
    {
        var queue=view.Queue;
        if(queue.SelectedItem is WatchView.QueueEntry selected && selected.Clip.Id==current.Id)return;
        queue.SelectedItem=queue.Items.OfType<WatchView.QueueEntry>().FirstOrDefault(i=>i.Clip.Id==current.Id);
        if(queue.SelectedItem!=null)queue.ScrollIntoView(queue.SelectedItem);
    }

    private bool extendingQueue;
    private async void OnWatchQueueScroll(object sender,ScrollChangedEventArgs e)
    {
        if(extendingQueue||standaloneMedia!=null||mode!="Watch"||mediaLife==null||watch is not {} view||
           !ReferenceEquals(sender,view.Queue)||!view.Queue.IsVisible||e.ViewportHeight<=0||
           e.VerticalOffset+e.ViewportHeight<e.ExtentHeight-3)return;
        var token=mediaLife.Token;
        extendingQueue=true;
        try
        {
            while(galleryWindow is {} previous && previous.Scanned<previous.Total && CurrentGalleryScope(previous))
            {
                var next=await session.ExtendWatchQueueAsync(previous,token);
                if(!CurrentMedia(token)||!ReferenceEquals(view,watch)||!ReferenceEquals(previous,galleryWindow)||
                   !CurrentGalleryScope(next)||next.Scanned<=previous.Scanned||next.Items.Length<clips.Length||
                   !clips.Select(c=>c.Id).SequenceEqual(next.Items.Take(clips.Length).Select(c=>c.Id)))return;
                int start=clips.Length;
                Array.Copy(clips,next.Items,start);
                galleryWindow=next;clips=next.Items;total=next.Total;
                offset=Math.Max(0,next.Scanned-LibraryPageQuery.MaxLimit);
                for(int i=start;i<clips.Length;i++)view.Queue.Items.Add(new WatchView.QueueEntry(clips[i]));
                if(start<clips.Length){UpdatePlayback();return;}
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception ex)
        {
            Log.Failure(DiagnosticCategory.Library,"Up next page failed",ex);
            if(CurrentMedia(token))Notify(UiText.Get("player.queue.retry"));
        }
        finally{extendingQueue=false;}
    }

    private void BuildWatchQueue(ClipDto current)
    {
        if(watch==null)return;
        var candidates=standaloneMedia!=null?new[]{current}:clips;
        watch.Queue.Render=RenderQueueClip;
        // Keep the existing list and selection container if the visible queue is unchanged.
        if(!watch.Queue.Items.OfType<WatchView.QueueEntry>().Select(i=>i.Clip).SequenceEqual(candidates))
        {
            watch.Queue.Items.Clear();
            foreach(var c in candidates)watch.Queue.Items.Add(new WatchView.QueueEntry(c));
        }
        SelectQueueClip(watch,current);
    }
    private void RenderQueueClip(ListBoxItem item,ClipDto c)
        {
            var row=new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(104)});
            row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            var tile=new Grid{Width=104,Height=58};
            var thumb=new System.Windows.Shapes.Rectangle{Width=104,Height=58,RadiusX=7,RadiusY=7};Res(thumb,System.Windows.Shapes.Shape.FillProperty,"Sunken");AttachThumbnail(thumb,c,104);tile.Children.Add(thumb);
            var dur=new Border{Background=B("#B8000000"),CornerRadius=new CornerRadius(4),Padding=new Thickness(4,0,4,0),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(0,0,4,4)};
            dur.Child=new TextBlock{Text=Time(c.DurationSeconds),FontSize=10,LineHeight=15,Foreground=Brushes.White,FontWeight=FontWeights.SemiBold};tile.Children.Add(dur);row.Children.Add(tile);
            var text=new StackPanel{Margin=new Thickness(10,0,0,0),VerticalAlignment=VerticalAlignment.Center};
            var title=T(c.Title,12,"Fg1");title.TextWrapping=TextWrapping.Wrap;title.TextTrimming=TextTrimming.CharacterEllipsis;title.MaxHeight=32;title.LineHeight=16;text.Children.Add(title);
            text.Children.Add(T(c.Game+" · "+LocalDate(c).ToString("t"),12,"Fg3"));
            Grid.SetColumn(text,1);row.Children.Add(text);
            item.Content=row;Auto(item,"Queue"+c.Id,c.Title);
        }
    private void ApplyAnnotation(ClipDto clip,WebAnnotation saved)
    {
        var updated=clip with{Title=saved.Title??clip.Title,Game=saved.Game,Favorite=saved.Favorite,Tags=saved.Tags};
        clips=clips.Select(c=>c.Id==clip.Id?updated:c).ToArray();
        if(editorReturn is {} resume&&resume.Clip.Id==updated.Id)editorReturn=resume with{Clip=updated};
        // Update the existing Up Next row without replacing its thumbnail,
        // selected container, or scroll position.
        if(watch!=null)
        {
            foreach(var entry in watch.Queue.Items.OfType<WatchView.QueueEntry>().Where(i=>i.Clip.Id==updated.Id))
            {
                entry.Clip=updated;
                if(watch.Queue.ItemContainerGenerator.ContainerFromItem(entry) is not ListBoxItem item)continue;
                AutomationProperties.SetName(item,updated.Title);
                if(item.Content is Grid row&&row.Children.OfType<StackPanel>().FirstOrDefault() is {} text&&
                    text.Children.Count>=2&&text.Children[0] is TextBlock title&&text.Children[1] is TextBlock subtitle)
                {
                    title.Text=updated.Title;subtitle.Text=updated.Game+" \u00b7 "+LocalDate(updated).ToString("t");
                }
            }
        }
        if(activeClip?.Id==clip.Id){activeClip=updated;BuildMediaHeader();UpdateClipFacts();edit?.SetBookmarks(saved.Bookmarks.Select(m=>(m.Seconds,string.IsNullOrWhiteSpace(m.Label)?"Saved moment":m.Label)).ToArray());UpdatePlayback();}
    }
    /// <summary>Last swallowed media/editor exception; reported only by the disposable qualification run.</summary>
    private Exception? qualificationFailure;
    private Button? undoButton;
    private NativeMediaActionStrip? mediaActionStrip;
    private ToggleButton? mediaFavorite;
    private Button? mediaMore,mediaExport,mediaShare;
    private sealed record MediaIdentityControls(Button Back,TextBlock BackLabel,Button Title,TextBlock TitleLabel,TextBlock Subtitle,TextBlock DraftLifetime);
    private MediaIdentityControls? mediaIdentity;
    private EditorTier? mediaActionTier;
    private bool? mediaActionReplace;
    private ModeSelector? modeSelector;
    private bool loopPart;
    private EditorTier TierFor()=>width>1100?EditorTier.Wide:width>950?EditorTier.Medium:EditorTier.Compact;
    private void ShowMediaHeader(bool media){MediaHeader.Visibility=media?Visibility.Visible:Visibility.Collapsed;GalleryHeader.Visibility=!media&&(IsGallery||page=="Recently Deleted")?Visibility.Visible:Visibility.Collapsed;}
    private static string DayLabel(ClipDto clip){var d=LocalDate(clip).Date;return d==DateTime.Today?"Today":d==DateTime.Today.AddDays(-1)?"Yesterday":d==DateTime.MinValue.Date?"":d.ToString("d MMM");}
    private string Resolution()=>info==null?"":$"{info.Width} × {info.Height} · {NativeEditView.AspectName(info.Width,info.Height)}";
    private static string Stems(int count)=>count==1?"1 stem":$"{count} stems";
    /// <summary>.dl facts from the actual library row and probe.</summary>
    private (string,string)[] WatchFacts(ClipDto clip)
    {
        var facts=new List<(string,string)>{("Game",clip.Game),("Captured",LocalDate(clip).ToString("g")),("Duration",Time(info?.Duration??clip.DurationSeconds)),("Tags",clip.Tags.Length>0?string.Join(" ",clip.Tags.Select(t=>"#"+t)):"—")};
        // Same rows before/after the asynchronous probe, so Up Next never jumps.
        facts.Add(("File",ClipSize(clip)));
        facts.Add(("Video",info==null?"—":Resolution()));
        facts.Add(("Audio",info==null?"—":Stems(info.Tracks.Length)));
        return facts.ToArray();
    }
    private (string,string)[] ClipFacts(ClipDto clip)=>[("Game",clip.Game),("Captured",LocalDate(clip).ToString("g")),("Source",info==null?"—":Resolution()+" · "+Stems(info.Tracks.Length)),("Duration",Time(info?.Duration??clip.DurationSeconds)),("File size",ClipSize(clip))];
    private void UpdateClipFacts()
    {
        if(activeClip is not {} clip)return;watch?.SetDetails(WatchFacts(clip));
        edit?.SetClipDetails(clip.Title,ClipFacts(clip),clip.Tags);
    }
    private static VIcon InkGlyph(string key,double size=16)=>NativeEditView.Ink(new VIcon(key,size));
    private static Button HeaderButton(string? icon,string text,string style,string id,string name,double height=32,bool caret=false)
    {
        var b=new Button{Height=height,MinWidth=0,MinHeight=0,VerticalAlignment=VerticalAlignment.Center};b.SetResourceReference(StyleProperty,style);
        var p=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        if(icon!=null)p.Children.Add(InkGlyph(icon));
        if(text.Length>0)p.Children.Add(new TextBlock{Text=text,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(icon!=null?6:0,0,0,0)});
        if(caret){var c=InkGlyph("chevd",12);c.Opacity=.75;c.Margin=new Thickness(6,0,-4,0);p.Children.Add(c);}
        if(text.Length==0&&!caret){b.Width=height;b.Padding=new Thickness(0);}
        b.Content=p;Auto(b,id,name);return b;
    }
    private static MenuItem MenuEntry(string title,string icon,Action action,string? detail=null,string? keys=null,string? id=null)
    {
        var glyph=new VIcon(icon,16);glyph.SetResourceReference(VIcon.InkProperty,"Fg2");
        var item=new MenuItem{Header=detail==null?title:NativeEditView.TallHeader(title,detail),Icon=glyph,InputGestureText=keys??""};
        if(id!=null)Auto(item,id,title);else System.Windows.Automation.AutomationProperties.SetName(item,title);
        item.Click+=(_,_)=>action();return item;
    }
    private static void OpenMenu(FrameworkElement target,string? heading,IEnumerable<object> items,double minWidth=236)
    {
        var cm=new ContextMenu{PlacementTarget=target,Placement=PlacementMode.Bottom,MinWidth=minWidth,VerticalOffset=4};
        if(heading!=null)cm.Items.Add(new MenuItem{Header=heading,IsEnabled=false,FontSize=11,FontWeight=FontWeights.SemiBold});
        foreach(var i in items)cm.Items.Add(i);
        target.ContextMenu=cm;cm.Closed+=(_,_)=>{if(ReferenceEquals(target.ContextMenu,cm))target.ContextMenu=null;};cm.IsOpen=true;
    }
    private MediaIdentityControls CreateMediaIdentity()
    {
        var back=HeaderButton("back","Clips","GhostButton","Backtolibrary","Back to library");back.Click+=(_,_)=>Navigate("Clips");back.ToolTip="Back to clips (Esc)";
        var backLabel=(TextBlock)((StackPanel)back.Content).Children[1];
        var titleText=new TextBlock{TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
        var pencil=InkGlyph("edit",12);pencil.Margin=new Thickness(6,0,0,0);pencil.Opacity=0;
        var titleButton=new Button{Margin=new Thickness(8,0,0,0),ToolTip="Edit details (F2)"};titleButton.SetResourceReference(StyleProperty,"EdTitleButton");
        var titleRow=new DockPanel();DockPanel.SetDock(pencil,Dock.Right);titleRow.Children.Add(pencil);titleRow.Children.Add(titleText);titleButton.Content=titleRow;
        titleButton.MouseEnter+=(_,_)=>pencil.Opacity=1;titleButton.MouseLeave+=(_,_)=>pencil.Opacity=0;titleButton.GotKeyboardFocus+=(_,_)=>pencil.Opacity=1;titleButton.LostKeyboardFocus+=(_,_)=>pencil.Opacity=0;
        titleButton.Click+=async(_,_)=>{if(!transition&&activeClip is {} current)await EditAnnotationsAsync(current);};
        var sub=T("",12,"Fg3");sub.Margin=new Thickness(8,0,0,0);
        var draftLifetime=T("",12,"Fg2");
        draftLifetime.Margin=new Thickness(8,0,0,0);
        MediaIdentity.Children.Add(back);MediaIdentity.Children.Add(draftLifetime);MediaIdentity.Children.Add(titleButton);MediaIdentity.Children.Add(sub);
        return new(back,backLabel,titleButton,titleText,sub,draftLifetime);
    }
    /// <summary>Keep identity/actions mounted; only their clip-specific values change.</summary>
    private void BuildMediaHeader()
    {
        if(activeClip==null)return;var clip=activeClip;var tier=TierFor();
        Heading.Children.Clear();GalleryActions.Children.Clear();
        var identity=mediaIdentity??=CreateMediaIdentity();
        bool compact=tier==EditorTier.Compact;
        identity.BackLabel.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        if(compact){identity.Back.Width=32;identity.Back.Padding=new Thickness(0);}
        else{identity.Back.ClearValue(WidthProperty);identity.Back.ClearValue(PaddingProperty);}
        identity.Title.MaxWidth=Math.Max(120,Math.Min(340,width*.24));
        UpdateMediaTitle(identity,clip);
        identity.Title.IsEnabled=standaloneMedia==null;
        bool pending = standaloneMedia?.Pending != null;
        string help = pending ? UiText.Get("transfer.export") : "Reopening this file starts a new draft. Export to keep a video copy.";
        identity.DraftLifetime.Text = pending ? UiText.Get("transfer.draft") : "Session only";
        identity.DraftLifetime.ToolTip = help;
        Auto(identity.DraftLifetime,"DraftLifetime",pending ? UiText.Get("transfer.draft.name") : "Session-only edits");
        AutomationProperties.SetHelpText(identity.DraftLifetime,help);
        identity.DraftLifetime.Visibility=standaloneMedia!=null&&mode!="Watch"?Visibility.Visible:Visibility.Collapsed;
        identity.Subtitle.Text=clip.Game+(info==null?"":" · "+Resolution());
        identity.Subtitle.Visibility=tier==EditorTier.Wide?Visibility.Visible:Visibility.Collapsed;
        // One selector for the window lifetime: its indicator slides between workspaces instead of being rebuilt.
        if(modeSelector==null){modeSelector=new ModeSelector();modeSelector.Requested+=async m=>await ChangeModeAsync(m);}
        bool attach=!ReferenceEquals(MediaModes.Content,modeSelector);
        modeSelector.SetCompact(tier==EditorTier.Compact);
        if(attach)MediaModes.Content=modeSelector;
        modeSelector.Select(mode,animate:!attach);
        BuildMediaActions(clip,tier,animate:!attach);
    }
    private void UpdateMediaTitle(MediaIdentityControls identity,ClipDto clip)
    {
        identity.TitleLabel.Text=draftWarning==null?clip.Title:draftWarning+" · "+clip.Title;
        Auto(identity.Title,"ClipTitle",identity.TitleLabel.Text);
    }
    private void BuildMediaActions(ClipDto clip,EditorTier tier,bool animate)
    {
        bool editor=mode!="Watch",replace=ReplaceByDefault;
        if(mediaActionStrip==null)
        {
            var share=mediaShare=HeaderButton("share","Share","PrimaryButton","ShareClip","Share",caret:true);
            share.Margin=new Thickness(8,0,0,0);share.Click+=(_,_)=>ShareMenu(share);
            mediaFavorite=new ToggleButton{Width=32,Height=32,Padding=new Thickness(0)};
            mediaFavorite.SetResourceReference(StyleProperty,"GhostButton");
            mediaFavorite.Click+=async(_,_)=>{if(activeClip is {} current){mediaFavorite.IsChecked=current.Favorite;await ChangeFavoriteAsync(current);}};
            mediaMore=HeaderButton("more","","GhostButton","Clipactions","More");
            mediaMore.Margin=new Thickness(8,0,0,0);mediaMore.Click+=(_,_)=>{if(activeClip is {} current)ClipMenu(mediaMore,current);};
            undoButton=HeaderButton("undo","","GhostButton","UndoEdit","Undo (Ctrl+Z)");
            undoButton.ToolTip="Undo (Ctrl+Z)";undoButton.Click+=(_,_)=>edit?.Undo();
            var split=new StackPanel{Orientation=Orientation.Horizontal};
            mediaExport=HeaderButton("save","Export as new","PrimaryButton","ExportClip","Export as new");
            mediaExport.Template=SplitTemplate(new CornerRadius(8,0,0,8));
            mediaExport.Click+=async(_,_)=>{if(ReplaceByDefault)await RequestReplaceWithSoundGuardAsync();else await QueueExportAsync(false);};
            split.Children.Add(mediaExport);
            var chevron=HeaderButton("chevd","","PrimaryButton","ExportMenu","More export options");
            chevron.ToolTip="Export options";
            chevron.Width=30;chevron.Margin=new Thickness(1,0,0,0);chevron.Template=SplitTemplate(new CornerRadius(0,8,8,0));
            var glyph=(VIcon)((StackPanel)chevron.Content).Children[0];glyph.Width=glyph.Height=12;
            chevron.Click+=(_,_)=>SaveMenu(chevron);split.Children.Add(chevron);
            mediaActionStrip=new NativeMediaActionStrip(share,split);
            frameCapture=HeaderButton("save","","GhostButton","CaptureFrame","Capture original frame as PNG");frameCapture.Click+=async(_,_)=>await CaptureFrameAsync();MediaActions.Children.Add(frameCapture);MediaActions.Children.Add(mediaFavorite);MediaActions.Children.Add(mediaMore);MediaActions.Children.Add(undoButton);MediaActions.Children.Add(mediaActionStrip);
            animate=false;
        }
        mediaFavorite!.Visibility=editor||standaloneMedia!=null?Visibility.Collapsed:Visibility.Visible;
        mediaMore!.Visibility=Visibility.Visible;frameCapture!.Visibility=standaloneMedia==null&&clip.IndexId!=null?Visibility.Visible:Visibility.Collapsed;
        undoButton!.Visibility=editor?Visibility.Visible:Visibility.Collapsed;
        mediaFavorite.IsChecked=clip.Favorite;
        mediaFavorite.Content=InkGlyph(clip.Favorite?"starf":"star");
        mediaFavorite.ToolTip=clip.Favorite?"Remove favorite (F)":"Favorite (F)";
        Auto(mediaFavorite,"Favorite",clip.Favorite?"Remove favorite":"Favorite");
        if(mediaActionTier!=tier||mediaActionReplace!=replace)
        {
            string label=replace?"Replace original":"Export as new";
            var content=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            content.Children.Add(InkGlyph(replace?"replace":"save"));
            if(tier!=EditorTier.Compact)content.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6,0,0,0)});
            mediaExport!.Content=content;
            if(tier==EditorTier.Compact){mediaExport.Width=32;mediaExport.Padding=new Thickness(0);}
            else{mediaExport.ClearValue(WidthProperty);mediaExport.ClearValue(PaddingProperty);}
            Auto(mediaExport,"ExportClip",label);
            mediaActionTier=tier;mediaActionReplace=replace;
        }
        mediaShare!.ToolTip = "Share";
        mediaExport!.ToolTip =
            replace ? "Replace original (Ctrl+S): confirmation required; verified original retained for Undo" : "Export as new clip (Ctrl+E): keeps the original untouched";
        mediaActionStrip.SetEditor(editor,animate);UpdateUndoState();
    }
    private static ControlTemplate SplitTemplate(CornerRadius radius)
    {
        var bd=new FrameworkElementFactory(typeof(Border));bd.SetValue(Border.CornerRadiusProperty,radius);
        bd.SetBinding(Border.BackgroundProperty,new System.Windows.Data.Binding("Background"){RelativeSource=System.Windows.Data.RelativeSource.TemplatedParent});
        var cp=new FrameworkElementFactory(typeof(ContentPresenter));cp.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);cp.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        cp.SetBinding(FrameworkElement.MarginProperty,new System.Windows.Data.Binding("Padding"){RelativeSource=System.Windows.Data.RelativeSource.TemplatedParent});
        bd.AppendChild(cp);return new ControlTemplate(typeof(ButtonBase)){VisualTree=bd};
    }
    private void UpdateUndoState(){if(undoButton!=null)undoButton.IsEnabled=edit?.CanUndo==true;}
    private void ClipMenu(FrameworkElement target,ClipDto clip)=>OpenMenu(target,null,BuildClipMenuItems(clip));
    private List<object> BuildClipMenuItems(ClipDto clip)
    {
        var items=new List<object>();
        items.Add(MenuEntry("Open file...","folder",async()=>await OpenFileAsync(),keys:"Ctrl+O",id:"OpenStandaloneFile"));
        if(mode=="Watch")
        {
            items.Add(MenuEntry("Quick edit","scissors",async()=>await ChangeModeAsync("Quick Edit"),keys:"E",id:"MenuQuickEdit"));
            items.Add(MenuEntry("Open in Advanced editor","sliders",async()=>await ChangeModeAsync("Advanced"),id:"MenuAdvanced"));
        }
        if(standaloneMedia!=null)return items;
        items.Add(MenuEntry("Edit details…","edit",async()=>await EditAnnotationsAsync(clip),keys:"F2",id:"MenuEditDetails"));
        items.Add(MenuEntry(clip.Favorite?"Remove from favorites":"Add to favorites","star",async()=>await ChangeFavoriteAsync(clip),id:"MenuFavorite"));
        items.Add(new Separator());
        AddExternalPlayerItems(items,clip);
        return items;
    }
    private static string SharingDetail()
    {
        var profile=SharingProfiles.Default(AppSettings.Current);
        return $"{profile} · mixed audio";
    }
    private void ShareMenu(FrameworkElement target)=>OpenMenu(target,"Share "+activeClip?.Title,BuildShareMenuItems(AppSettings.Current),360);
    private static SharingProfile ClipboardProfile(AppSettings settings) =>
        new(Guid.NewGuid(), "Clipboard", SharingProfiles.Default(settings).LimitMB, ShareDestination.Clipboard);

    internal List<object> BuildShareMenuItems(AppSettings settings, ClipDto? galleryClip=null, Func<bool>? claim=null)
    {
        Task Submit(SharingProfile profile) => galleryClip == null
            ? ShareFromAnyModeAsync(profile) : ShareSavedOriginalAsync(galleryClip,profile);
        Task Share(SharingProfile profile) => claim?.Invoke()==false ? Task.CompletedTask : Submit(profile);
        var profiles=SharingProfiles.GetPriorityOrder(settings);
        var defaultId=SharingProfiles.SelectedDefaultId(settings);
        // A missing custom default uses the legacy local fallback, not the first menu item.
        var fallbackId = settings.ShareProfiles is not { Length: > 0 } ? SharingProfiles.Default(settings).Id : (Guid?)null;
        MenuItem Entry(SharingProfile profile)=>MenuEntry(profile.Name,profile.Id==defaultId?"check":"share",
            async()=>await Share(profile),
            $"{profile.Description} · mixed audio",
            id:profile.Id==defaultId||profile.Id==fallbackId?"SharePrepare":"ShareProfile"+profile.Id.ToString("N"));
        var items=profiles.Take(5).Select(p=>(object)Entry(p)).ToList();
        if(profiles.Length>5)
        {
            var more=new MenuItem{Header="More profiles"};
            Auto(more,"ShareMoreProfiles","More profiles");
            foreach(var profile in profiles.Skip(5))more.Items.Add(Entry(profile));
            items.Add(more);
        }
        items.Add(new Separator());
        if (galleryClip == null)
            items.Add(MenuEntry("Copy share to clipboard","copy",async()=>await Share(ClipboardProfile(settings)),
                "Prepare a video file for pasting",id:"ShareClipboard"));
        var destinations = new MenuItem { Header = "Send to…" };
        Auto(destinations, "ShareSendTo", "Send to");
        double defaultLimit = SharingProfiles.Default(settings).LimitMB;
        foreach (var target in Enum.GetValues<ShareDestination>().Where(x => x != ShareDestination.Local))
        {
            string label = ShareDestinations.Label(target);
            var preset = new SharingProfile(Guid.NewGuid(), label, defaultLimit, target);
            string action = target switch
            {
                ShareDestination.Clipboard => "Copy file for Discord or other apps",
                ShareDestination.Phone => "Transfer over your local network",
                _ => "Open browser and attach manually"
            };
            destinations.Items.Add(MenuEntry(label, target == ShareDestination.Clipboard ? "copy" : "share",
                async () => await Share(preset), $"{ShareDestinations.Limit(preset):0.##} MB · {action}",
                id: "ShareSendTo:" + target));
        }
        items.Add(destinations);
        if(galleryClip==null && !NativePreviewGate.Protected && Application.Current is App {NativeProduction:true} && standaloneMedia==null && activeClip!=null)items.Add(MenuEntry("Send saved clip to phone","share",async()=>await SendToPhoneAsync([activeClip.Id]),"Local network transfer",id:"SendClipToPhone"));
        items.Add(MenuEntry("Custom size...","share",async()=> {
            if (claim?.Invoke()!=false) await ShareCustomSizeAsync(Submit,galleryClip);
        },
            "One-time size limit; saved profiles stay unchanged",id:"ShareCustomSize"));
        if(galleryClip==null && mode!="Watch")items.Add(MenuEntry("Share saved original","share",async()=>await ShareSavedOriginalAsync(),
            "Full saved recording with the selected default or local fallback; ignores draft edits",id:"ShareSavedOriginal"));
        return items;
    }
    private async Task ShareCustomSizeAsync(Func<SharingProfile,Task> share,ClipDto? galleryClip)
    {
        if((galleryClip??activeClip)==null||transition||modalDepth>0)return;
        string? value=await PromptTextOverlayAsync("Custom share size (MB)",SharingProfiles.Default(AppSettings.Current).LimitMB.ToString("R",System.Globalization.CultureInfo.CurrentCulture),"Prepare share",24);
        if(value==null)return;
        if(!SharingProfiles.TryLimit(value,out double mb)){Notify("Enter a positive size up to 4000 MB.");return;}
        await share(new SharingProfile(Guid.NewGuid(),"Custom",mb));
    }
    private async Task ShareSavedOriginalAsync(ClipDto? galleryClip=null, SharingProfile? requested=null)
    {
        if ((galleryClip ?? activeClip) is not {} clip || (galleryClip==null && mediaLife==null)) return;
        var ct=galleryClip==null ? mediaLife!.Token : lifetime.Token;
        bool Current()=>!closed && !closingPending && !transition && modalDepth==0 &&
            (galleryClip==null ? CurrentMedia(ct) && activeClip?.Id==clip.Id :
             IsGallery && !libraryMutation && !session.MutationActive && !loading && clips.Any(c=>c.Id==clip.Id));
        if(!Current())return;
        var profile=await PickDestinationFramingAsync(requested ?? SharingProfiles.Default(AppSettings.Current));
        if(profile==null||!Current())return;
        using var admission = galleryClip == null ? standaloneMedia?.Pending?.Retain() : null;
        if (profile.Destination == ShareDestination.Phone)
        {
            await SendToPhoneAsync([clip.Id], profile: profile);
            return;
        }
        var copyRequest = profile.Destination == ShareDestination.Clipboard ? ClipSharing.BeginClipboardCopy() : null;
        try
        {
            var editor=galleryClip==null ? MediaEditor : session.Editor;
            var submit=lifetime.Token;
            var job=await Task.Run(()=>editor.SubmitSavedShareAsync(clip.Id,profile,submit),submit);
            if(closed)return;
            _=CompleteDestinationAsync([Guid.ParseExact(job.Id,"N")],profile,copyRequest);
            Notify("Original share copy queued. Open Jobs for actual status.");
        }
        catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Editor,"Saved share submission failed",ex);if(!closed)Notify("Share was not queued.");}
    }
    private async Task ExportToFileAsync(ExportSizeChoice? sizeChoice=null)
    {
        if(edit==null||activeClip==null||transition||modalDepth>0)return;
        var container=EditorExportService.OutputContainer(edit.Selection.Format,info?.SourceExtension);
        var extension=container.Extension;
        var dialog=new Microsoft.Win32.SaveFileDialog{Title="Export one combined clip",DefaultExt=extension,
            AddExtension=true,Filter=container.Label+"|*"+extension,OverwritePrompt=false,
            FileName="Edited clip"+extension};
        bool accepted;modalDepth++;InvalidateMediaLayout();
        try{accepted=dialog.ShowDialog(this)==true;}
        finally{modalDepth--;QueueMediaLayout();}
        if(accepted)await QueueExportAsync(false,exportDestination:dialog.FileName,sizeChoice:sizeChoice);
    }
    private async Task ExportWithSizeAsync(bool replace,bool chooseFile=false)
    {
        if(edit==null||activeClip==null||transition||modalDepth>0)return;
        if(replace&&edit.Selection.HasSounds){Notify("Use Export as new clip with added sound.");return;}
        var view=edit;var clip=activeClip.Id;
        var choice=await PickOneOffExportSizeAsync(replace,chooseFile);
        if(choice==null||closed||!ReferenceEquals(edit,view)||activeClip?.Id!=clip||transition)return;
        if(replace)await QueueReplaceWithSizeAsync(choice);
        else if(chooseFile)await ExportToFileAsync(choice);
        else await QueueExportAsync(false,sizeChoice:choice);
    }
    private async Task<ExportSizeChoice?> PickOneOffExportSizeAsync(bool replace,bool chooseFile)
    {
        ExportSizeChoice? accepted=null;
        var result=await ShowInWindowOverlayAsync("One-time export size",480,overlay=>{
            var panel=new StackPanel();
            overlay.FixedHeader=T("One-time export size",18,"Fg1",true);
            var explanation=T(replace?"One combined replacement; the verified original is retained for Undo.":chooseFile?"One combined clip at the filename you choose.":edit?.SeparateOutputs==true?"The limit applies to each separate output.":"One combined clip, in part order.",13,"Fg2");
            explanation.TextWrapping=TextWrapping.Wrap;panel.Children.Add(explanation);
            var choices=new ComboBox{Margin=new Thickness(0,12,0,8)};
            Auto(choices,"OneOffExportSize","File size");
            bool supportsCap=replace||EditorExportService.SupportsSize(EditorExportService.OutputContainer(edit?.Selection.Format??"mp4",info?.SourceExtension));
            foreach(var label in supportsCap?new[]{"Original (no size cap)","10 MB","30 MB","50 MB","100 MB","Custom size"}:new[]{"Original (no size cap)"})choices.Items.Add(label);
            var custom=new TextBox{MaxLength=24,Text=edit?.Selection.SizeMB?.ToString("R",System.Globalization.CultureInfo.CurrentCulture)??"25",Margin=new Thickness(0,0,0,8)};
            Auto(custom,"OneOffExportCustomMB","Custom size in MB");
            var adaptive=new CheckBox{Content="Lower resolution if needed",Margin=new Thickness(0,4,0,8)};
            Auto(adaptive,"OneOffExportAdaptive","Lower resolution if needed");
            var feedback=T("",12,"Fg2");feedback.TextWrapping=TextWrapping.Wrap;
            panel.Children.Add(choices);panel.Children.Add(custom);panel.Children.Add(adaptive);panel.Children.Add(feedback);
            var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
            actions.Children.Add(Btn("Cancel",()=>overlay.RequestDismiss(false),null,"StandardButton",32,"CancelOperation"));
            var submit=Btn(replace?"Continue to confirmation":chooseFile?"Choose file":"Queue export",()=>{
                if(ReadChoice() is {} value){accepted=value;overlay.Complete();}
            },null,"PrimaryButton",32,"AcceptOneOffExportSize");
            submit.Margin=new Thickness(8,0,0,0);actions.Children.Add(submit);overlay.FixedActions=actions;
            ExportSizeChoice? ReadChoice()
            {
                double? cap=choices.SelectedIndex switch{1=>10d,2=>30d,3=>50d,4=>100d,_=>null};
                if(choices.SelectedIndex==5){if(!SharingProfiles.TryLimit(custom.Text,out double mb))return null;cap=mb;}
                return new ExportSizeChoice(cap,cap!=null&&adaptive.IsChecked==true);
            }
            void Refresh()
            {
                custom.Visibility=choices.SelectedIndex==5?Visibility.Visible:Visibility.Collapsed;
                adaptive.Visibility=choices.SelectedIndex>0?Visibility.Visible:Visibility.Collapsed;
                var value=ReadChoice();submit.IsEnabled=value!=null;
                feedback.Text=value==null?"Enter a positive size up to 4000 MB.":value.LimitMB is double mb?
                    $"At most {mb:0.######} MB per output. "+(value.Adaptive?"May lower video resolution to fit.":"Keeps the selected resolution.")+" Very small limits may fail.":"No size cap; uses the current picture quality (High if previously size-capped).";
            }
            choices.SelectionChanged+=(_,_)=>Refresh();custom.TextChanged+=(_,_)=>Refresh();adaptive.Checked+=(_,_)=>Refresh();adaptive.Unchecked+=(_,_)=>Refresh();
            choices.SelectedIndex=supportsCap&&edit?.Selection.SizeMB!=null?5:0;
            overlay.InitialFocus=choices;overlay.AllowOutsideDismiss=()=>false;Refresh();return panel;
        });
        return result==true?accepted:null;
    }
    private void SaveMenu(FrameworkElement target)=>OpenMenu(target,"Export",BuildExportMenuItems());
    internal List<object> BuildExportMenuItems()
    {
        var items=new List<object>();
        if(edit?.Selection.Ranges.Length>1){
            items.Add(MenuEntry("Export separate parts","save",async()=>{edit?.SetSeparateOutputs(true);await QueueExportAsync(false);},"One file per part, with its own crop",id:"ExportSeparateParts"));
            items.Add(MenuEntry("Export one clip (repeat overlaps)","save",async()=>{edit?.SetSeparateOutputs(false);await QueueExportAsync(false);},"Part order, including repeated footage",id:"ExportCombinedParts"));
            items.Add(new Separator());
        }
        items.AddRange(new object[]{
            MenuEntry("Export as new clip",ReplaceByDefault?"save":"check",async()=>await QueueExportAsync(false),(ReplaceByDefault?"":"Default · ")+"Adds an edited copy · original untouched",keys:"Ctrl+E",id:"SaveExportNew"),
            MenuEntry("Replace original…",ReplaceByDefault?"check":"replace",async()=>await RequestReplaceWithSoundGuardAsync(),(ReplaceByDefault?"Default · ":"")+"Replaces the recording · verified original kept for Undo in Jobs",keys:"Ctrl+S",id:"ReplaceClip"),
            new Separator(),
            MenuEntry("Export to file...","save",async()=>await ExportToFileAsync(),"Choose a new filename for one combined clip; original untouched",id:"ExportToFile"),
            MenuEntry("Export with size options...","sliders",async()=>await ExportWithSizeAsync(false),"One-time cap and optional resolution reduction",id:"ExportOneOffSize"),
            MenuEntry("Export to file with size options...","sliders",async()=>await ExportWithSizeAsync(false,true),"One-time cap for a chosen filename",id:"ExportFileOneOffSize"),
            MenuEntry("Replace with size options...","replace",async()=>await ExportWithSizeAsync(true),"One-time cap; confirmation and Undo still required",id:"ReplaceOneOffSize"),
            MenuEntry("Save edits now","check",async()=>await SaveEditsFromHeaderAsync(),
                detail:standaloneMedia is {Pending:null}?"Keep edits for this session":null,id:"SaveEdits"),
            MenuEntry("Reload saved edits","refresh",async()=>await ReloadSavedEditsAsync(),id:"ReloadEdits"),
            MenuEntry("Reset to Original","undo",async()=>await RequestResetEditsAsync(),detail:"Restore all parts, crop and audio gains; keep timeline zoom",id:"ResetEdits"),
            MenuEntry("Export options…","sliders",async()=>await ShowExportOptionsAsync(),"Format, picture quality, size limit, separate parts",id:"ExportOptions"),
        });
        items.OfType<MenuItem>().Single(i=>AutomationProperties.GetAutomationId(i)=="ResetEdits").IsEnabled=edit?.CanResetEdits==true;
        var replaceItem=items.OfType<MenuItem>().Single(i=>AutomationProperties.GetAutomationId(i)=="ReplaceClip");
        if(standaloneMedia!=null||edit?.Selection.HasSounds==true)
            foreach(var item in new[]{replaceItem,items.OfType<MenuItem>().Single(i=>AutomationProperties.GetAutomationId(i)=="ReplaceOneOffSize")})
            {item.IsEnabled=false;item.ToolTip=standaloneMedia!=null?"Standalone sources are never replaced. Export a new file.":"Use Export as new clip with added sound.";ToolTipService.SetShowOnDisabled(item,true);}
        return items;
    }
    private async Task ShareFromAnyModeAsync(SharingProfile? profile=null){if(mode=="Watch"&&!await EnsureEditorFromWatchAsync())return;await QueueExportAsync(true,profile);}
    private async Task ExportFromAnyModeAsync(){if(mode=="Watch"&&!await EnsureEditorFromWatchAsync())return;await QueueExportAsync(false);}
    private async Task<bool> EnsureEditorFromWatchAsync()
    {
        if(closed||closingPending||transition)return false;transition=true;
        try{return await EnsureEditorAsync()&&!closingPending;}
        catch(OperationCanceledException){return false;}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Editor,"Native editor initialization failed",ex);Notify("Editor unavailable; original playback remains available.");return false;}
        finally{transition=false;}
    }
    private async Task ShowExportOptionsAsync()
    {
        await ChangeModeAsync("Advanced");
        if(edit!=null&&mode=="Advanced"){edit.SelectTab("Export");edit.ShowExportOptions();watch?.ShowInspector();}
    }
    private async Task ChangeModeAsync(string target)
    {
        if(closed||closingPending||transition||activeClip==null||watch==null||mediaLife==null)return;
        bool retry=playback==null||playback.Status==PlaybackStateDto.Failed;
        if(target==mode&&!retry)return;
        cropSampling?.Cancel();
        transition=true;
        try
        {
            if(retry)await StartPlaybackAsync(activeClip,mediaLife.Token);
            if(target==mode||closingPending||!await FlushMediaAsync())return;
            if(target!="Watch"&&!await EnsureEditorAsync())return;
            if(fullscreen!=null)ToggleVideoFullscreen();
            FinishVideoCrop();
            bool fromWatch=mode=="Watch";
            if(target=="Watch"){lastEditorPreview=previewIntent;previewEdits=false;edit?.ClearPreview();}
            else{lastEditorMode=target;if(fromWatch){previewIntent=lastEditorPreview;previewEdits=lastEditorPreview;edit!.SetPreview(previewEdits,false);}}
            mode=target;page=mode=="Watch"?"Player":"Editor";edit?.SetAdvanced(mode=="Advanced");watch.SetMode(mode,mode=="Watch"?null:edit,animate:true);
            if(target=="Watch"||fromWatch)ApplyEditPreview();else ApplyPlaybackScope();
            watch.SetMarkers(edit?.Selection.Ranges??[],edit?.Parts);
            // Move the same surface to the new slot without hiding it first (no blank frame on mode switch);
            // an invalid rect still hides it through UpdateMediaLayout.
            BuildMediaHeader();SetRail(true);UpdateLayout();UpdateMediaLayout();QueueMediaLayout();if(watch.VideoSlot.IsVisible)watch.VideoSlot.Focus();
        }
        catch(OperationCanceledException){}
        catch(Exception ex){qualificationFailure=ex;Log.Failure(DiagnosticCategory.Editor,"Native editor initialization failed",ex);Notify("Editor unavailable; original playback remains available.");}
        finally{transition=false;}
    }
    /// <summary>Creates the shared edit view once per clip. A saved draft cursor is restored only when the clip was opened directly into an edit mode.</summary>
    private async Task<bool> EnsureEditorAsync()
    {
        if(edit!=null)return true;
        if(activeClip is not {} clip||mediaLife==null)return false;
        var ct=mediaLife.Token;
        if(!await InspectMediaAsync(clip,ct))
        {
            if(!closingPending)Notify("Editable metadata unavailable. Select an edit mode to retry.");
            return false;
        }
        try
        {
            var drafts=MediaDrafts;
            var saved=await ReadMediaAsync(token=>Task.Run(()=>drafts.ReadAsync(clip.Id,token,native:true),token),ct);
            edit=CreateEditor(InitialEditorSelection(info!,saved),ct);
            draftRevision=saved.Revision;draftDirty=false;
            ResolveInitialDraftCursor(saved.Position);
            edit.SetPosition(initialCursor??CurrentEditorPosition);
            RestoreInitialCursor();
            return true;
        }
        catch(Exception ex)when(CurrentMedia(ct))
        {
            // A failed read must never turn into a new, writable empty draft.
            if(!closingPending)
            {
                Log.Failure(DiagnosticCategory.Editor,"Native editor initialization failed",ex);
                Notify("Could not open saved edits. Select an edit mode to retry. Original playback is unchanged.");
            }
            return false;
        }
    }
    internal static EditSelection InitialEditorSelection(EditSourceInfo source,WebDraftState saved)=>
        saved.Selection is {} s?new EditSelection(s.Ranges,s.Crop,s.Tracks,"mp4","high",null)
            {DisabledTrackGains=s.DisabledTrackGains,NativeParts=s.NativeParts,Sound=s.Sound,Sounds=s.Sounds}:
        new EditSelection([new MediaRange(0,source.Duration)],null,source.Tracks.Select(t=>new EditTrack(t.Index,t.InitialGain)).ToArray(),"mp4","high",null);
    private NativeEditView CreateEditor(EditSelection selection,CancellationToken ct)
    {
        var view=new NativeEditView(info!,selection,session,activeClip!.Id,ct,standaloneMedia?.Editor);
        view.Changed+=()=>{
            if(!CurrentMedia(ct)||!ReferenceEquals(edit,view))return;
            cropSampling?.Cancel();draftDirty=true;saveTimer.Stop();saveTimer.Start();SyncVideoCrop();
            if(previewEdits)ApplyEditPreview();else{ReleaseUnusedSound(view.Selection);ApplyPlaybackScope();}
            if(activeClip is {} current&&mediaActionReplace!=ReplaceByDefault)BuildMediaActions(current,TierFor(),animate:false);
            watch?.SetMarkers(view.Selection.Ranges,view.Parts);
        };
        view.HistoryChanged+=UpdateUndoState;
        view.EditVideoCrop+=StartVideoCrop;
        view.FramingChanged+=()=>FinishVideoCrop(false);
        view.AutoFrameRequested+=async dynamicZoom=>await ApplyAutomaticCropAsync(dynamicZoom);
        view.Scrub+=OnScrub;
        view.RangeSelectionChanged+=ApplyPlaybackScope;
        view.Preview+=enabled=>{previewIntent=enabled;previewEdits=enabled;ApplyEditPreview(explicitRequest:true);};
        view.Report+=Notify;
        view.ResetRequested+=async()=>{if(ReferenceEquals(edit,view))await RequestResetEditsAsync();};
        view.ChooseSoundRequested+=async()=>{if(ReferenceEquals(edit,view))await RequestAddedSoundAsync();};
        view.SoundsDropped+=async(paths,at)=>{if(ReferenceEquals(edit,view))await RequestAddedSoundAsync(paths,at);};
        view.EditDetails+=async()=>{if(activeClip is {} c)await EditAnnotationsAsync(c);};
        view.AddBookmarkRequested+=async at=>{if(ReferenceEquals(edit,view)&&activeClip is {} c)await AddTimelineBookmarkAsync(c,at);};
        view.SetTier(TierFor());
        if(activeClip is {} clip){view.SetClipDetails(clip.Title,ClipFacts(clip),clip.Tags);if(standaloneMedia==null)_=LoadBookmarksAsync(view,clip.Id,ct);}
        return view;
    }
    /// <summary>Saved moments from the clip's actual annotation record, shown on the ruler.</summary>
    private async Task AddTimelineBookmarkAsync(ClipDto clip,double time)
    {
        if(standaloneMedia!=null){Notify("Bookmarks require an indexed library clip.");return;}
        if(closed||transition||libraryMutation||session.MutationActive||activeClip?.Id!=clip.Id||info==null||!double.IsFinite(time))return;
        var at=Math.Clamp(time,0,info.Duration);
        libraryMutation=true;
        try
        {
            var current=await session.Annotations.ReadAsync(clip.Id,lifetime.Token);
            if(closed||activeClip?.Id!=clip.Id)return;
            if(current.Bookmarks.Length>=Muninn.Gallery.ClipDetails.MaxBookmarks){Notify("Bookmark limit reached.");return;}
            if(current.Bookmarks.Any(b=>b.Seconds==at)){Notify("A bookmark already exists here.");return;}
            var saved=await session.SaveAnnotationAsync(clip.Id,current with{Bookmarks=[..current.Bookmarks,new WebBookmark(null,at,"Bookmark")]},lifetime.Token);
            if(!closed){ApplyAnnotation(clip,saved);Notify("Bookmark added. Edit its label in Clip details.");}
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native timeline bookmark rejected",ex);if(!closed)Notify("Bookmark not saved. Reload clip details and try again.");}
        finally{libraryMutation=false;}
    }
    private async Task LoadBookmarksAsync(NativeEditView view,string id,CancellationToken ct)
    {
        try
        {
            var annotation=await session.Annotations.ReadAsync(id,ct);
            if(CurrentMedia(ct)&&ReferenceEquals(edit,view))view.SetBookmarks(annotation.Bookmarks.Select(b=>(b.Seconds,string.IsNullOrWhiteSpace(b.Label)?"Saved moment":b.Label!)).ToArray());
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Editor,"Native bookmarks unavailable",ex);}
    }
    private async Task SaveEditsFromHeaderAsync()
    {
        if(closed||closingPending||transition||edit is not {} view)return;
        transition=true;view.FlushGesture();view.IsEnabled=false;
        bool sessionOnly=standaloneMedia is {Pending:null};
        try
        {
            if(await SaveDraftAsync()&&ReferenceEquals(edit,view))
                Notify(sessionOnly?"Edits kept for this session.":"Edits saved to the library.");
        }
        finally{if(ReferenceEquals(edit,view))view.IsEnabled=true;transition=false;}
    }
    private async Task RequestResetEditsAsync()
    {
        if(closed||transition||activeOverlay!=null||mode=="Watch"||edit is not {} view||activeClip is not {} clip)return;
        view.FlushGesture();
        if(!view.CanResetEdits)return;
        var before=view.Selection;
        if(!await ConfirmOperationOverlayAsync("Reset to Original",
            InterfaceText.Get("editor.reset.confirm"),
            "Reset edits",warning:true,confirmId:"ConfirmResetEdits"))return;
        if(closed||transition||!ReferenceEquals(edit,view)||activeClip?.Id!=clip.Id||!ReferenceEquals(view.Selection,before))return;
        FinishVideoCrop(false);
        view.ResetEdits();
    }
    private async Task ReloadSavedEditsAsync()
    {
        if(closed||closingPending||transition||edit is not {} old||activeClip is not {} clip||info==null||watch==null||mediaLife==null)return;
        var ct=mediaLife.Token;
        old.FlushGesture();
        var before=old.Selection;
        bool scheduled=saveTimer.IsEnabled;saveTimer.Stop();
        if(!await ConfirmOperationOverlayAsync("Reload saved edits","Discard unsaved edits and reload the last saved draft?","Reload edits",warning:true,confirmId:"ConfirmReloadEdits")||
            !CurrentMedia(ct)||closingPending||transition||!ReferenceEquals(edit,old)||!ReferenceEquals(before,old.Selection))
        {
            if(scheduled&&CurrentMedia(ct)&&ReferenceEquals(edit,old)&&draftDirty)saveTimer.Start();
            return;
        }
        transition=true;old.IsEnabled=false;
        try
        {
            if(saveTask is {IsCompleted:false} pending)
            {
                using var deadline=new CancellationTokenSource(DraftSaveTimeout);
                await SaveDeadline.WaitAsync(pending,deadline.Token);
                if(!CurrentMedia(ct)||!ReferenceEquals(edit,old))return;
                if(!pending.IsCompleted){NotifyPendingDraft();return;}
            }
            var drafts=MediaDrafts;
            var saved=await ReadMediaAsync(token=>Task.Run(()=>drafts.ReadAsync(clip.Id,token,native:true),token),ct);
            if(!ReferenceEquals(edit,old)||!ReferenceEquals(before,old.Selection))return;
            var selection=InitialEditorSelection(info,saved);
            var next=CreateEditor(selection,ct);
            bool wasPreview=previewEdits;
            FinishVideoCrop();old.ClearPreview();edit=next;draftRevision=saved.Revision;draftDirty=false;SetDraftWarning(null);
            previewEdits=wasPreview;edit.SetPreview(wasPreview,false);
            edit.SetAdvanced(mode=="Advanced");watch.SetMode(mode,mode=="Watch"?null:edit);old.Dispose();
            ApplyEditPreview();edit.SetPosition(CurrentEditorPosition);
            if(saved.Position is double position&&Ready)RunCommand(PlaybackAction.Seek,position);
            QueueMediaLayout();Notify("Saved draft reloaded.");
        }
        catch(OperationCanceledException){}
        catch(Exception ex){if(CurrentMedia(ct)){Log.Failure(DiagnosticCategory.Editor,"Native draft reload failed",ex);Notify("Saved draft could not be reloaded. Your edits are still here.");}}
        finally{if(ReferenceEquals(edit,old))old.IsEnabled=true;transition=false;}
    }
    private bool Ready=>playback?.Status is PlaybackStateDto.Ready or PlaybackStateDto.Ended;
    private Task<bool> FlushMediaAsync()
    {
        if(watch?.Seek.IsMouseCaptured==true)watch.Seek.ReleaseMouseCapture();
        edit?.FlushGesture();
        return SaveDraftAsync();
    }
    private void SetDraftWarning(string? warning)
    {
        if(draftWarning==warning)return;
        draftWarning=warning;
        if(mediaIdentity!=null&&activeClip!=null)UpdateMediaTitle(mediaIdentity,activeClip);
    }
    private void NotifyPendingDraft()
    {
        SetDraftWarning("Save pending");
        Notify("Draft save still pending. Your edits remain open. Wait for it to finish, then retry.");
    }
    private async Task<bool> SaveDraftAsync()
    {
        if(edit is not {} view||activeClip==null||mediaLife==null)return !draftDirty;
        var ct=mediaLife.Token;
        using var deadline=new CancellationTokenSource(DraftSaveTimeout);
        // All callers join the same write. A timed-out waiter never releases its revision
        // or starts an overlapping save. Drain changes made while that snapshot was in flight.
        while(CurrentMedia(ct)&&ReferenceEquals(view,edit))
        {
            saveTimer.Stop();
            if(saveTask is not {IsCompleted:false} pending)
            {
                if(!draftDirty)return true;
                if(deadline.IsCancellationRequested){saveTimer.Start();NotifyPendingDraft();return false;}
                pending=saveTask=SaveDraftCoreAsync(view,ct);
            }
            if(!await SaveDeadline.WaitAsync(pending,deadline.Token))
            {
                if(!pending.IsCompleted&&CurrentMedia(ct)&&ReferenceEquals(view,edit))NotifyPendingDraft();
                return false;
            }
        }
        return false;
    }
    private async Task<bool> SaveDraftCoreAsync(NativeEditView view,CancellationToken ct)
    {
        var snapshot=view.Selection;draftDirty=false;
        // Cancel a stalled probe or pre-commit read. A transaction already committing
        // still owns the write until the service returns its actual result.
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(DraftSaveTimeout);
        try
        {
            var saved=await MediaDrafts.SaveAsync(activeClip!.Id,snapshot,draftRevision,Math.Clamp(CurrentEditorPosition,0,info!.Duration),timeout.Token);
            if(!CurrentMedia(ct)||!ReferenceEquals(edit,view))return false;
            draftRevision=saved.Revision;
            if(draftDirty)saveTimer.Start();else SetDraftWarning(null);
            return true;
        }
        catch(Exception ex)
        {
            if(!CurrentMedia(ct)||!ReferenceEquals(edit,view))return false;
            draftDirty=true;saveTimer.Stop();Log.Failure(DiagnosticCategory.Editor,"Native draft save failed",ex);
            SetDraftWarning("Edits not saved");
            Notify(ex is BridgeException {Error.Code:"conflict"}
                ?"Saved edits changed. Your edits remain open. Reload saved edits to discard your changes."
                :"Draft save failed. Your edits remain open. Use Save edits now to retry.");
            return false;
        }
    }
    private async Task QueueExportAsync(bool share,SharingProfile? profile=null,string? exportDestination=null,ExportSizeChoice? sizeChoice=null)
    {
        if(edit==null||activeClip==null||transition)return;
        if(share)
        {
            var idBefore=activeClip.Id;var viewBefore=edit;
            profile=await PickDestinationFramingAsync(profile??SharingProfiles.Default(AppSettings.Current));
            if(profile==null||closed||transition||activeClip?.Id!=idBefore||!ReferenceEquals(edit,viewBefore))return;
        }
        if(share&&edit.Selection.Ranges.Length>1&&!await ConfirmOperationOverlayAsync("Share one combined clip?","The share copy joins every part in order and repeats overlapping footage.","Prepare share copy",confirmId:"ConfirmCombinedShare"))return;
        if(closed||edit==null||activeClip==null||transition)return;
        var origin=edit;
        var afterExport=share?AppSettings.ExportNothing:AppSettings.Current.NativeAfterExport;
        var copyRequest = (share ? profile?.Destination == ShareDestination.Clipboard : afterExport == AppSettings.ExportCopy)
            ? ClipSharing.BeginClipboardCopy() : null;
        transition=true;origin.FlushGesture();origin.IsEnabled=false;
        bool holdsEditor=true;
        int queued=0;
        var exportedJobs=new List<Guid>();
        void ReleaseEditor()
        {
            if(!holdsEditor)return;
            holdsEditor=false;
            if(ReferenceEquals(edit,origin))origin.IsEnabled=true;
            transition=false;
        }
        try
        {
            if(!await SaveDraftAsync()||closed||!ReferenceEquals(edit,origin)||activeClip==null)return;
            var selection=origin.Selection;var id=activeClip.Id;var editor=MediaEditor;
            bool mixAudio=AppSettings.Current.NativeExportMixAudio;
            // Only the short draft snapshot needs ownership of this editor. Verification
            // and queue admission use immutable data, and survive opening another clip.
            var parts=!share&&exportDestination==null&&origin.SeparateOutputs
                ? Enumerable.Range(0,selection.Ranges.Length).Select(i=>origin.Parts.Single(selection,i)).ToArray() : null;
            var token=lifetime.Token;
            // Navigation may release the view while separate Parts are still
            // entering the queue. Each admitted job then owns its own reader.
            using var admission = standaloneMedia?.Pending?.Retain();
            ReleaseEditor();
            if(share&&profile?.Destination==ShareDestination.Phone)
            {
                await SendToPhoneAsync([id],profile:profile,selection:selection);
                return;
            }
            if(parts!=null)
            {
                for(int i=0;i<parts.Length;i++)
                {
                    token.ThrowIfCancellationRequested();
                    int part=i+1;
                    var job=await Task.Run(()=>editor.SubmitAsync(id,parts[part-1],token,false,part,
                        sizeChoice:sizeChoice,mixAudio:mixAudio),token);
                    exportedJobs.Add(Guid.ParseExact(job.Id,"N"));queued++;
                }
            }
            else
            {
                var job=await Task.Run(()=>editor.SubmitAsync(id,selection,token,share,shareProfile:profile,
                    exportDestination:exportDestination,sizeChoice:sizeChoice,mixAudio:mixAudio),token);
                exportedJobs.Add(Guid.ParseExact(job.Id,"N"));queued++;
            }
            if(closed)return;
            if(share&&profile!=null)_=CompleteDestinationAsync(exportedJobs.ToArray(),profile,copyRequest);
            if(afterExport!=AppSettings.ExportNothing)_=CompleteExportActionAsync(exportedJobs.ToArray(),afterExport,copyRequest);
            Notify($"{queued} {(share?"share":"export")} job(s) queued. Open Jobs for actual status.");
        }
        catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}
        catch(Exception ex)
        {
            Log.Failure(DiagnosticCategory.Editor,"Native export submission failed",ex);
            if(!closed)Notify(queued==0?(ex is ExportException?ex.Message:"Export was not queued."):$"{queued} part job(s) queued before submission stopped. Check Jobs.");
        }
        finally{ReleaseEditor();}
    }
    private async Task CompleteExportActionAsync(Guid[] ids,string action,Func<bool>? copyRequest)
    {
        // A queued job is not a publication receipt. Wait for every member of
        // this export gesture, then hold exact output identities through handoff.
        if(ids.Length==0||NativePreviewGate.Protected||Application.Current is not App {NativeProduction:true})return;
        try
        {
            var tasks=ids.Select(MediaJobs.Current.CompletionFor).ToArray();
            if(tasks.Any(t=>t==null))return;
            var results=await Task.WhenAll(tasks.Select(t=>t!)).WaitAsync(lifetime.Token);
            if(closed||closingPending||NativePreviewGate.Protected||Application.Current is not App {NativeProduction:true}||
                results.Any(r=>r.State!=MediaJobState.Completed||!r.CanReveal))return;
            if(!MediaJobs.Current.TryRevealOutputs(ids,paths=>{
                if(action==AppSettings.ExportReveal)MediaJobReveal.Open(paths[0]);
                else if(action==AppSettings.ExportCopy && !ClipSharing.TryCopyExport(paths,copyRequest,System.Windows.Clipboard.SetFileDropList))
                    Notify("Export saved. A newer clipboard action took priority.");
            }))Notify("Export saved, but the verified files are no longer available for the selected action.");
        }
        catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Editor,"Post-export action failed",ex);if(!closed)Notify("Export saved; the selected follow-up action could not be completed.");}
    }
    private void UpdatePlayback()
    {
        if(closed||watch==null||player==null||activeClip==null||playback?.Status==PlaybackStateDto.Failed)return;
        try
        {
            playback=player.State(activeClip.Id);var p=playback;int index=Array.FindIndex(clips,c=>c.Id==activeClip.Id);
            if(p.Status==PlaybackStateDto.Failed||p.Status==PlaybackStateDto.Loading&&Environment.TickCount64>=playbackLoadUntil)
            {FailPlayback(activeClip);return;}
            var presented=scrubbing?scrubTarget:settleTarget??ScopePresentationPosition((p.Paused?confirmedScrub??p.PositionSeconds:latestNativePosition??p.PositionSeconds)??0);
            player.SetAutoFit(AppSettings.Current.AutoFitPlayback&&mode=="Watch",AppSettings.Current.AutoFitPreserveOverlays);
            watch.SetFittedAspect(player.AutoFitAspect);
            var v=player.ViewportState;var fit=player.AutoFit;watch.Present(Resolution(),p.DurationSeconds??info?.Duration??0,presented,p.Paused,p.Volume,p.Muted,Ready,Ready?"":"Opening verified video…",fit.Active?$"Auto {fit.Percent}%":$"{v.Percent}%",v.OffCenter,index>0,index>=0&&index<clips.Length-1);
            SynchronizePresentation(p);
            if(Ready)UpdateMediaLayout();else HideMediaLayout();
            if(p.Status==PlaybackStateDto.Loading||Ready&&!p.Paused||seekPendingUntil>Environment.TickCount64)poll.Start();else poll.Stop();
        }
        catch(Exception ex){poll.Stop();Log.Failure(DiagnosticCategory.Editor,"Native playback state failed",ex);HideMediaLayout();}
    }
    private void RunCommand(PlaybackAction action,double? value=null)
    {
        if(action is PlaybackAction.Play or PlaybackAction.Pause)pendingWatchPlay=null;
        if(!Ready||activeClip==null||player==null)return;
        if((scrubbing||settleTarget!=null)&&action is PlaybackAction.Play or PlaybackAction.Pause)
        {resumeAfterSettle=action==PlaybackAction.Play;return;}
        if(action is PlaybackAction.Play or PlaybackAction.Pause)resumeAfterSettle=false;
        if(action is PlaybackAction.Seek or PlaybackAction.StepForward or PlaybackAction.StepBackward)CancelScrubState();
        if(action is PlaybackAction.Play or PlaybackAction.Seek or PlaybackAction.StepForward or PlaybackAction.StepBackward)confirmedScrub=null;
        try
        {
            if(action is PlaybackAction.Seek or PlaybackAction.StepForward or PlaybackAction.StepBackward)
            {
                seekPendingUntil=Environment.TickCount64+1500;
                ResetPresentationSample();
            }
            playback=player.Command(new(activeClip.Id,action,value));UpdatePlayback();
        }
        catch(Exception ex){Log.Failure(DiagnosticCategory.Editor,"Native playback command failed",ex);Notify("Playback command was rejected.");}
    }
    private object? pendingWatchPlay;
    private async void OnMediaRequest(string action,double? value)
    {
        if(closed||activeClip==null||transition&&!(action=="scrubEnd"&&scrubbing))return;
        switch(action)
        {
            case "previous":case "next":int i=Array.FindIndex(clips,c=>c.Id==activeClip.Id)+(action=="next"?1:-1);if(i>=0&&i<clips.Length)await OpenQueueClipAsync(clips[i]);break;
            case "playPause":
                // A second toggle cancels the pending Play. Never block the dispatcher
                // on the renderer, or carry a click across a seek or source change.
                if(pendingWatchPlay!=null){pendingWatchPlay=null;watchManuallyPaused=true;break;}
                if(mode=="Watch"&&Ready)watchManuallyPaused=PlayingIntent;
                if(mode=="Watch"&&Ready&&!PlayingIntent&&!scrubbing&&settleTarget==null&&
                   player is {} current&&current.PrepareWatchPlay(info is { Width: >=3840, Height: >=2160 }) is { IsCompleted:false } read)
                {
                    var request=pendingWatchPlay=new object();
                    var clipId=activeClip.Id;
                    await read;
                    if(pendingWatchPlay!=request)break;
                    pendingWatchPlay=null;
                    if(closed||closingPending||transition||!Ready||player!=current||activeClip?.Id!=clipId||
                       page!="Player"||mode!="Watch"||PlayingIntent||JobsPageOpen||modalDepth!=0||
                       WindowState==WindowState.Minimized||!ReferenceEquals(OtherWorkspace.Content,watch))break;
                }
                RunCommand(PlayingIntent?PlaybackAction.Pause:PlaybackAction.Play);break;
            case "stepForward":RunCommand(PlaybackAction.StepForward);break;
            case "stepBackward":RunCommand(PlaybackAction.StepBackward);break;
            case "seek":if(value is double at)OnScrub(at,true);break;
            case "volume":RunCommand(PlaybackAction.Volume,value);break;
            case "mute":RunCommand(playback?.Muted==true?PlaybackAction.Unmute:PlaybackAction.Mute);break;
            case "cropDone":FinishVideoCrop();break;
            case "cropLock":ToggleVideoCropLock();break;
            case "resetViewport":player?.ResetViewport(activeClip.Id);UpdatePlayback();break;
            case "fullscreen":ToggleVideoFullscreen();break;
            case "quick":await ChangeModeAsync(EditorEntryMode);break;
            case "rangeStart":if(edit!=null)OnScrub(edit.SelectedRange.Start,true);break;
            case "rangeEnd":if(edit!=null)OnScrub(edit.SelectedRange.End,true);break;
            case "goStart":OnScrub(0,true);break;
            case "goEnd":OnScrub(playback?.DurationSeconds??info?.Duration??0,true);break;
            case "scrub":if(value is double target)OnScrub(target,false);break;
            case "scrubEnd":if(value is double end)OnScrub(end,true);break;
            case "setIn":edit?.SetIn();break;
            case "setOut":edit?.SetOut();break;
            case "zoomIn":edit?.ZoomIn();break;
            case "zoomOut":edit?.ZoomOut();break;
            case "fit":edit?.Fit();break;
            case "loop":loopPart=value>0;ApplyPlaybackScope();break;
            case "scope":ApplyPlaybackScope();break;
            case "speed":if(value is double speed){RunCommand(PlaybackAction.Speed,speed);watch?.SetSpeed(player?.Speed??1);}break;
        }
    }
    /// <summary>
    /// Original Muninn editor shortcuts (Space, frame/1 s/5 s seeks, I/O, Shift+I/O, Home/End, L loop, M mute,
    /// +/- zoom, 0 fit, Ctrl+0 video zoom, Ctrl+E export, Ctrl+S replace, Ctrl+Z undo) plus native workspace keys.
    /// </summary>
    private void HandleMediaKey(KeyEventArgs e)
    {
        var key=e.Key==Key.System?e.SystemKey:e.Key;var modifiers=Keyboard.Modifiers;
        bool ctrl=(modifiers&ModifierKeys.Control)!=0,shift=(modifiers&ModifierKeys.Shift)!=0,alt=(modifiers&ModifierKeys.Alt)!=0;
        if(key==Key.Escape)
        {
            if(videoCrop!=null){FinishVideoCrop();e.Handled=true;return;}
            if(edit?.CancelGestures()==true){e.Handled=true;return;}
            if(fullscreen!=null)ToggleVideoFullscreen();else Navigate("Clips");
            e.Handled=true;return;
        }
        if(key==Key.F11){ToggleVideoFullscreen();e.Handled=true;return;}
        if(key is Key.D0 or Key.NumPad0&&ctrl&&!shift){OnMediaRequest("resetViewport",null);e.Handled=true;return;}
        if(modalDepth>0||transition||e.Handled)return;
        var focused=e.OriginalSource as DependencyObject;
        if(Ancestor<TextBoxBase>(focused)!=null||Ancestor<ComboBox>(focused)!=null||Ancestor<MenuItem>(focused)!=null)return;
        // Space belongs to playback even when a media action or queue row has
        // focus. Consume PreviewKeyDown (also repeats) before the button can click.
        if(key==Key.Space&&!ctrl&&!alt){e.Handled=true;if(!e.IsRepeat)OnMediaRequest("playPause",null);return;}
        // The focused ruler owns arrows (seek / Alt trim); sliders, lists and the crop surface keep their own keys.
        if((Ancestor<NativeTimeline>(focused)!=null||Ancestor<NativeExternalSoundLane>(focused)!=null)&&key is Key.Left or Key.Right)return;
        if(Ancestor<Slider>(focused)!=null&&key is Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End)return;
        if(Ancestor<NativeCropEditor>(focused)!=null||Ancestor<ComboBox>(focused)!=null||Ancestor<ListBox>(focused)!=null)return;
        bool onButton=Ancestor<ButtonBase>(focused) is {} button&&!System.Windows.Automation.AutomationProperties.GetAutomationId(button).StartsWith("Mode",StringComparison.Ordinal);
        bool editing=mode!="Watch"&&edit!=null;
        double now=latestNativePosition??playback?.PositionSeconds??0,duration=playback?.DurationSeconds??info?.Duration??0;
        bool handled=true;
        switch(key)
        {
            case Key.Z when ctrl&&shift&&editing:edit!.Redo();break;
            case Key.Z when ctrl&&editing:edit!.Undo();break;
            case Key.Y when ctrl&&editing:edit!.Redo();break;
            case Key.S when ctrl && editing && standaloneMedia?.Pending != null: _=SaveEditsFromHeaderAsync(); break;
            case Key.E when ctrl:_=ExportFromAnyModeAsync();break;
            case Key.S when ctrl&&editing:_=RequestReplaceWithSoundGuardAsync();break;
            case Key.OemPeriod when ctrl&&mode=="Advanced":watch?.ToggleInspector();break;
            case Key.Tab when ctrl&&editing:_=ChangeModeAsync(mode=="Quick Edit"?"Advanced":"Quick Edit");break;
            case Key.Left or Key.Right when ctrl&&Ready:OnScrub(Math.Clamp(now+(key==Key.Right?5:-5),0,duration),true);break;
            case Key.Left or Key.Right when shift&&Ready&&!onButton:OnScrub(Math.Clamp(now+(key==Key.Right?1:-1),0,duration),true);break;
            case Key.Left or Key.Right when !alt&&Ready&&!onButton:RunCommand(key==Key.Right?PlaybackAction.StepForward:PlaybackAction.StepBackward);break;
            case Key.I when shift&&editing:OnScrub(edit!.SelectedRange.Start,true);break;
            case Key.O when shift&&editing:OnScrub(edit!.SelectedRange.End,true);break;
            case Key.I when !ctrl&&editing:edit!.SetIn();break;
            case Key.O when !ctrl&&editing:edit!.SetOut();break;
            case Key.Home when !ctrl:OnScrub(0,true);break;
            case Key.End when !ctrl:OnScrub(duration,true);break;
            case Key.L when !ctrl&&editing:watch?.ToggleLoop();break;
            case Key.M when !ctrl:OnMediaRequest("mute",null);break;
            case Key.OemPlus or Key.Add when editing:edit!.ZoomIn();break;
            case Key.OemMinus or Key.Subtract when editing:edit!.ZoomOut();break;
            case Key.D0 or Key.NumPad0 when editing:edit!.Fit();break;
            case Key.R when !ctrl&&editing:edit!.AddRange();break;
            case Key.OemOpenBrackets:OnMediaRequest("previous",null);break;
            case Key.OemCloseBrackets:OnMediaRequest("next",null);break;
            case Key.F2:if(activeClip is {} c)_=EditAnnotationsAsync(c);break;
            case Key.F when !ctrl:ToggleVideoFullscreen();break;
            case Key.C when shift&&!ctrl&&!alt&&mode=="Watch":ToggleAutoFitPlayback();break;
            case Key.E when mode=="Watch":_=ChangeModeAsync(EditorEntryMode);break;
            case >=Key.D1 and <=Key.D9 when editing&&!ctrl&&!shift:edit!.SelectPart(key-Key.D1,true);break;
            default:handled=false;break;
        }
        if(handled)e.Handled=true;
    }
    private bool mediaLayoutQueued;
    private uint lastPlacementDpi;
    private bool MediaLayoutAllowed => !closed&&modalDepth==0&&!JobsPageOpen&&WindowState!=WindowState.Minimized&&
        IsVisible&&watch is {IsVisible:true}&&watch.VideoSlot.IsVisible&&ReferenceEquals(OtherWorkspace.Content,watch)&&Ready;

    // Shell SizeChanged/DpiChanged/StateChanged call this same entry. A resize is not
    // a visibility transition. LayoutUpdated supplies the arranged geometry before render;
    // explicit privacy/occlusion gates still hide synchronously, including modal entry.
    private void InvalidateMediaLayout()
    {
        if(!MediaLayoutAllowed){HideMediaLayout();return;}
        // A real DPI boundary is different from ordinary same-DPI resize:
        // never retain a placement expressed in an obsolete coordinate space.
        if(lastPlacementDpi!=0&&(!TryMediaDpi(out uint dpi)||dpi!=lastPlacementDpi))
        {
            HideMediaLayout();watch?.InvalidateArrange();
        }
        QueueMediaLayout();
    }
    private void HideMediaLayout()
    {
        pendingWatchPlay=null;
        lastPlacementDpi=0;lastRect=null;player?.InvalidateLayout();
        RefreshVideoCropGeometry();
    }
    private void QueueMediaLayout()
    {
        if(closed||watch==null||mediaLayoutQueued)return;
        mediaLayoutQueued=true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{mediaLayoutQueued=false;UpdateMediaLayout();}));
    }
    private void OnMediaVisibilityChanged(object sender,DependencyPropertyChangedEventArgs e)
    {
        if(!MediaLayoutAllowed)HideMediaLayout();else QueueMediaLayout();
    }
    private void OnMediaLayoutUpdated(object? sender,EventArgs e)=>UpdateMediaLayout();
    private bool MediaArrangeValid=>watch is {} view&&view.IsArrangeValid&&view.Stage.IsArrangeValid&&view.Fit.IsArrangeValid&&view.VideoSlot.IsArrangeValid;
    private void UpdateMediaLayout()
    {
        if(player==null||activeClip==null)return;
        if(!MediaLayoutAllowed){HideMediaLayout();return;}
        if(!TryMediaDpi(out uint dpi)){HideMediaLayout();return;}
        if(lastPlacementDpi!=0&&lastPlacementDpi!=dpi)
        {
            HideMediaLayout();watch?.InvalidateArrange();QueueMediaLayout();return;
        }
        // Between measure and arrange, keep the last placement; the HWND is a
        // clipped child of this client, not a top-level overlay. Do not use stale
        // slot geometry to reposition it. LayoutUpdated rechecks after arrange.
        if(!MediaArrangeValid)return;
        // Auto-fit judges benefit against the whole stage area; the slot itself follows AutoFitAspect.
        if(watch is {} stage){player.SetAutoFitArea(stage.Fit.ActualWidth,stage.Fit.ActualHeight);if(!MediaArrangeValid)return;}
        if(!TryDeviceRect(out var rect,out int w,out int h)){HideMediaLayout();return;}
        if(lastRect==rect&&surface?.PlacementVisible==true)return;
        try
        {
            player.Layout(new(activeClip.Id,rect.X,rect.Y,rect.Width,rect.Height,w,h,false));
            if(surface?.PlacementVisible!=true)surface?.RetryPlacement();
            lastRect=rect;lastPlacementDpi=dpi;
            RefreshVideoCropGeometry();
        }
        catch(BridgeException){HideMediaLayout();}
    }
    internal static bool MediaDpiMatches(uint nativeDpi,double wpfX,double wpfY)=>
        nativeDpi>0&&Math.Abs(wpfX*96-nativeDpi)<.01&&Math.Abs(wpfY*96-nativeDpi)<.01;
    private bool TryMediaDpi(out uint dpi)
    {
        dpi=0;if(watch is not {} view)return false;
        var hwnd=new WindowInteropHelper(this).Handle;
        if(hwnd==IntPtr.Zero)return false;
        dpi=GetDpiForWindow(hwnd);
        var actual=VisualTreeHelper.GetDpi(view.VideoSlot);
        return MediaDpiMatches(dpi,actual.DpiScaleX,actual.DpiScaleY);
    }
    private bool TryDeviceRect(out DeviceRect rect,out int width,out int height)
    {
        rect=default;width=height=0;
        if(!MediaLayoutAllowed||!MediaArrangeValid||!TryMediaDpi(out _)||watch is not {} view)return false;
        var hwnd=new WindowInteropHelper(this).Handle;if(hwnd==IntPtr.Zero||!GetClientRect(hwnd,out var client))return false;
        width=client.Right;height=client.Bottom;
        // Inward rounding and intersection with the actual arranged video row,
        // clipping stage and client prevent transient one-pixel/out-of-client
        // rejection without admitting video over the header or transport.
        bool Box(FrameworkElement element,out DeviceRect box)
        {
            box=default;
            if(!element.IsVisible||element.ActualWidth<=0||element.ActualHeight<=0)return false;
            var a=element.PointToScreen(new Point(0,0));var b=element.PointToScreen(new Point(element.ActualWidth,element.ActualHeight));
            var p=new NativePoint{X=(int)Math.Ceiling(a.X),Y=(int)Math.Ceiling(a.Y)};var q=new NativePoint{X=(int)Math.Floor(b.X),Y=(int)Math.Floor(b.Y)};
            if(!ScreenToClient(hwnd,ref p)||!ScreenToClient(hwnd,ref q)||q.X<=p.X||q.Y<=p.Y)return false;
            box=new(p.X,p.Y,q.X-p.X,q.Y-p.Y);return true;
        }
        try
        {
            return Box(view.VideoSlot,out var slot)&&Box(view.Fit,out var fit)&&Box(view.Stage,out var stage)&&
                NativeSurfaceLayout.TryClipNativeSlot(slot,fit,stage,width,height,out rect);
        }catch(InvalidOperationException){return false;}
    }
    private sealed class NativeGeometry(NativeWindow owner):ISurfaceGeometry
    {
        public bool TryMap(PlaybackLayoutRequest request,out DeviceRect rect)
        {
            return owner.TryDeviceRect(out rect,out int w,out int h)&&request.X==rect.X&&request.Y==rect.Y&&request.Width==rect.Width&&request.Height==rect.Height&&request.ViewportWidth==w&&request.ViewportHeight==h;
        }
    }
    [StructLayout(LayoutKind.Sequential)]private struct NativePoint{public int X,Y;}
    [StructLayout(LayoutKind.Sequential)]private struct NativeRect{public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)]private struct MonitorInfo{public int Size;public NativeRect Monitor,Work;public uint Flags;}
    [DllImport("user32.dll")]private static extern bool GetClientRect(IntPtr hwnd,out NativeRect rect);
    [DllImport("user32.dll")]private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")]private static extern bool ScreenToClient(IntPtr hwnd,ref NativePoint point);
    [DllImport("user32.dll")]private static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
    [DllImport("user32.dll",EntryPoint="GetMonitorInfoW")]private static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
    [DllImport("user32.dll")]private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int cx,int cy,uint flags);
    /// <summary>Shift+C in Watch: flips the persisted auto-fit setting and applies it at once.</summary>
    private void ToggleAutoFitPlayback()
    {
        AppSettings.Current.AutoFitPlayback=!AppSettings.Current.AutoFitPlayback;AppSettings.Current.Save();
        Notify(AppSettings.Current.AutoFitPlayback?"Auto-fit playback on (Ctrl+0 shows the original frame)":"Auto-fit playback off");UpdatePlayback();
    }
    private void ToggleVideoFullscreen()
    {
        FinishVideoCrop();
        if(watch==null)return;InvalidateMediaLayout();
        if(fullscreen is {} previous)
        {
            bool restoreFocus=ReferenceEquals(WindowFocus,watch.VideoSlot);
            fullscreen=null;WindowState=WindowState.Normal;ResizeMode=previous.Resize;Left=previous.Bounds.X;Top=previous.Bounds.Y;Width=previous.Bounds.Width;Height=previous.Bounds.Height;WindowState=previous.State;
            TitleBar.Visibility=Rail.Visibility=MediaHeader.Visibility=Visibility.Visible;Root.RowDefinitions[0].Height=new GridLength(40);Workspace.RowDefinitions[0].Height=new GridLength(52);watch.SetFullscreen(false);watch.SetMode(mode,mode=="Watch"?null:edit);ApplyViewport();
            if(restoreFocus&&fullscreenReturnFocus is {IsVisible:true,IsEnabled:true,Focusable:true} target&&IsAncestorOf(target))
                FocusInWindow(target);
            fullscreenReturnFocus=null;
        }
        else
        {
            var hwnd=new WindowInteropHelper(this).Handle;var mi=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};if(!GetMonitorInfo(MonitorFromWindow(hwnd,2),ref mi))return;
            var focused=WindowFocus is {IsVisible:true} current&&IsAncestorOf(current)?current:null;
            fullscreen=(WindowState==WindowState.Normal?new Rect(Left,Top,Width,Height):RestoreBounds,WindowState,ResizeMode);
            WindowState=WindowState.Normal;ResizeMode=ResizeMode.NoResize;TitleBar.Visibility=Rail.Visibility=MediaHeader.Visibility=GalleryHeader.Visibility=Visibility.Collapsed;Root.RowDefinitions[0].Height=new GridLength(0);Workspace.RowDefinitions[0].Height=new GridLength(0);RailColumn.Width=new GridLength(0);watch.SetFullscreen(true);watch.SetMode("Watch",null);
            if(focused is {IsVisible:false})
            {
                fullscreenReturnFocus=focused;
                FocusInWindow(watch.VideoSlot);
            }
            if(!SetWindowPos(hwnd,IntPtr.Zero,mi.Monitor.Left,mi.Monitor.Top,mi.Monitor.Right-mi.Monitor.Left,mi.Monitor.Bottom-mi.Monitor.Top,0x0014))ToggleVideoFullscreen();
        }
        UpdateLayout();QueueMediaLayout();
    }
    private const string ProcessingOpenNotice="This clip is switching to MP4. Try again in a moment.";
    private string? ClipFile(ClipDto clip) =>
        session.Library.Registry.TryGetBinding(clip.Id,out _,out var binding)&&binding is MediaSource media?media.Path:null;

    /// <summary>Whether the player or an editor has this library file open.</summary>
    internal bool IsViewing(string path) =>
        activeClip is {} clip&&string.Equals(ClipFile(clip),path,StringComparison.OrdinalIgnoreCase);

    // A clip on its way into the player holds its file before it becomes the active clip.
    private string? openingFile;
    private bool Holds(string path)=>IsViewing(path)||string.Equals(openingFile,path,StringComparison.OrdinalIgnoreCase);

    private Task ReleaseForProcessingAsync(string path,CancellationToken token)=>
        Dispatcher.HasShutdownStarted?Task.CompletedTask:
        Dispatcher.InvokeAsync(async()=>
        {
            await ReleaseHoverForProcessingAsync(path);
            await CloseForProcessingAsync(path,token);
        }).Task.Unwrap();

    private async Task CloseForProcessingAsync(string path,CancellationToken token)
    {
        int failed=0,waited=0;
        // Let an open or a dialog finish first. A draft that will not save keeps the editor open,
        // and neither may hold the media queue for long: the conversion gives up and is tried later.
        while(!closed&&!closingPending&&failed<20&&waited<100&&Holds(path))
        {
            token.ThrowIfCancellationRequested();
            if(!transition&&modalDepth==0)
            {
                if(await LeaveForSwapAsync(path))return;
                failed++;
            }
            else waited++;
            await Task.Delay(100,token);
        }
        token.ThrowIfCancellationRequested();
        if(!closed&&Holds(path))throw new ClipProcessing.StillOpenException();
    }

    // The view closed for a swap, to be reopened on the replacement where it was.
    private (string Path,EditorReturn Return,string Target,string Page)? swapping;

    private async Task<bool> LeaveForSwapAsync(string path)
    {
        var back=standaloneMedia==null&&activeClip is {} clip
            ?new EditorReturn(clip,lastEditorMode,CurrentEditorPosition,PlayingIntent,
                mode=="Watch"?lastEditorPreview:previewEdits,loopPart,watch?.EntireSource??false)
            :null;
        var target=mode;
        if(!await LeaveMediaViewAsync(false,keepWatch:back!=null&&target=="Watch"))return false;
        if(back==null)await ReturnToLibraryAsync();
        else swapping=(path,back,target,page);
        return true;
    }

    private void OnProcessingSettled(string path,string? replacement)
    {
        if(!Dispatcher.HasShutdownStarted)Dispatcher.InvokeAsync(()=>ResumeAfterSwapAsync(path,replacement));
    }

    // With no replacement the swap did not happen, and the original reopens.
    private async Task ResumeAfterSwapAsync(string path,string? replacement)
    {
        if(swapping is not {} held||!string.Equals(held.Path,path,StringComparison.OrdinalIgnoreCase))return;
        swapping=null;
        // Anyone who has moved on meanwhile is left where they are.
        bool Waiting()=>!closed&&!closingPending&&activeClip==null&&page==held.Page;
        try
        {
            for(int i=0;i<100&&Waiting()&&(transition||modalDepth>0||libraryMutation||session.MutationActive);i++)
                await Task.Delay(50);
            if(!Waiting())return;
            session.Library.Invalidate();
            var clip=await session.Library.FindIndexedFileAsync(replacement??path,lifetime.Token);
            if(clip!=null&&Waiting())
                await OpenMediaAsync(clip,held.Target,held.Return with{Clip=clip},null,galleryLaunchCard,
                    held.Target=="Watch"?held.Return.Playing:null);
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Editor,"Could not reopen a converted clip",ex);}
        if(Waiting())await ReturnToLibraryAsync();
    }

    private Task<bool> LeaveMediaAsync(bool rememberEditor=false)=>LeaveMediaViewAsync(rememberEditor,keepWatch:false);
    private async Task<bool> LeaveMediaViewAsync(bool rememberEditor,bool keepWatch)
    {
        if(transition)return false;transition=true;
        try
        {
            HideToast();await DrainGalleryHoverAsync();if(!await FlushMediaAsync())return false;
            if(rememberEditor&&standaloneMedia?.Pending==null&&activeClip is {} clip)
                editorReturn=new(clip,lastEditorMode,CurrentEditorPosition,PlayingIntent,
                    mode=="Watch"?lastEditorPreview:previewEdits,loopPart,watch?.EntireSource??false,standaloneMedia);
            if(fullscreen!=null)ToggleVideoFullscreen();await DisposeMediaAsync(keepWatch);return true;
        }
        finally{transition=false;NotifyReplayViewerReleased();}
    }
    // Notify only after disposal actually completed and the UI transition settled.
    private bool replayViewerReleased;
    private void NotifyReplayViewerReleased()
    {
        if(!replayViewerReleased)return;
        replayViewerReleased=false;
        if(!closed&&!closingPending&&LiveRecorderAllowed)
            Muninn.Recording.ReplayAutoConsolidation.Current.NotifyViewerReleased();
    }
    private async Task DisposeMediaAsync(bool keepWatch=false)
    {
        CancelSoundPreparation();var soundTask=soundPreviewTask;soundPreviewTask=null;
        var soundStage=preparedSoundStage;preparedSoundStage=null;preparedSound=null;
        FinishVideoCrop(restorePreview:false);saveTimer.Stop();mediaLife?.Cancel();mediaLife?.Dispose();mediaLife=null;
        bool hadPlayer=player!=null;
        var release=ReleasePlaybackAsync();
        if(!keepWatch&&watch is {} oldWatch)
        {
            oldWatch.LayoutUpdated-=OnMediaLayoutUpdated;oldWatch.IsVisibleChanged-=OnMediaVisibilityChanged;oldWatch.Requested-=OnMediaRequest;
            oldWatch.VideoSlot.SizeChanged-=OnWatchVideoSizeChanged;oldWatch.VideoRectChanged-=QueueMediaLayout;oldWatch.LayoutFrame-=OnWatchLayoutFrame;
            oldWatch.Queue.SelectionChanged-=OnWatchQueueSelectionChanged;
            oldWatch.Queue.RemoveHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler(OnWatchQueueScroll));
            oldWatch.Queue.Render=null;
            oldWatch.ReleaseMediaSession();
            if(ReferenceEquals(OtherWorkspace.Content,oldWatch))OtherWorkspace.Content=null;
        }
        var pending=standaloneMedia?.Pending;
        edit?.Dispose();edit=null;activeClip=null;standaloneMedia=null;
        if(keepWatch)
        {
            if(mediaMore?.ContextMenu is {} more)more.IsOpen=false;
            if(mediaShare?.ContextMenu is {} share)share.IsOpen=false;
            watch?.PrepareForClipSwitch();
        }
        else
        {
            watch=null;mediaActionStrip=null;mediaFavorite=null;mediaMore=null;mediaExport=null;mediaShare=null;mediaIdentity=null;mediaActionTier=null;mediaActionReplace=null;undoButton=null;
            ShowMediaHeader(false);MediaIdentity.Children.Clear();MediaActions.Children.Clear();MediaModes.Content=null;
        }
        loopPart=false;playback=null;info=null;saveTask=null;draftRevision=null;draftDirty=false;draftWarning=null;previewEdits=false;previewIntent=true;ResetPreviewRecovery();restoreInitialDraftPosition=false;initialCursor=null;initialPlaying=false;lastEditorMode=null;lastEditorPreview=true;
        try
        {
            try{await release;}
            finally{try{soundStage?.Dispose();}finally{if(soundTask!=null)await soundTask;}}
        }
        finally { pending?.Dispose(); }
        replayViewerReleased|=hadPlayer;
    }
    private async Task ReleasePlaybackAsync()
    {
        StopPresentation();poll.Stop();
        var oldPlayer=player;player=null;
        var oldSurface=surface;surface=null;
        surfaceState?.Hold(SurfaceHideReason.Closing);surfaceState=null;lastRect=null;lastPlacementDpi=0;
        var engine=oldPlayer?.DetachEngineForDisposal();
        try{if(engine!=null)await Task.Run(engine.Dispose);}
        finally{oldSurface?.Dispose();}
    }
    internal async Task<bool> RequestCloseAsync()
    {
        Dispatcher.VerifyAccess();
        if(closed)return true;if(closingPending)return false;closingPending=true;
        try
        {
            // Closing may reach this method synchronously from WPF's Closing event.
            // Always yield before any approved second Close, even with no active media.
            mediaRead?.Cancel();
            await Dispatcher.Yield(DispatcherPriority.Background);
            if(closed)return true;
            // Dismiss only idle, clean overlays through their normal Cancel path.
            // A confirmation or an unsaved draft must never be committed by Quit.
            if(activeOverlay is {} overlay)
            {
                var recovery=recoveryIdle?.Task;
                if(!overlay.RequestQuitDismiss())return false;
                await overlay.Dismissed;
                if(recovery!=null)await recovery;
                await Dispatcher.Yield(DispatcherPriority.Background);
            }
            if(transition&&saveTask is {IsCompleted:false}){NotifyPendingDraft();return false;}
            if(libraryMutation||session.MutationActive||modalDepth>0||!await LeaveMediaAsync())return false;
            await DrainGalleryHoverAsync();
            try{await DrainTrashWorkspaceAsync().WaitAsync(TimeSpan.FromSeconds(8));}
            catch(TimeoutException){Notify("A file operation is still finishing safely. Try closing again when it settles.");return false;}
            closingApproved=true;
            try{Close();return closed;}
            finally{if(!closed)closingApproved=false;}
        }
        finally{closingPending=false;}
    }
    private async void OnClosing(object? sender,CancelEventArgs e)
    {
        if(closingApproved)return;
        e.Cancel=true;
        if(closingPending)return;
        try{await RequestCloseAsync();}
        catch(Exception ex){Log.Failure(DiagnosticCategory.General,"Native window close failed",ex);if(!closed)Notify("Unable to close the window safely. Try again.");}
    }
}
