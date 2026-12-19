using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Muninn.Media;
using Muninn.Discovery;
using System.Windows.Controls;
using Rectangle = System.Windows.Shapes.Rectangle;
using System.Windows.Automation;
using Muninn.Web;
using Muninn.Shell;
namespace Muninn.NativeUi;
public partial class NativeWindow
{
    internal async Task QualifyAsync()
    {
        var records=new List<object>();string? error=null;
        string folder=Path.Combine(AppProfile.LocalDirectory,"native-qualification");Directory.CreateDirectory(folder);
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var token=deadline.Token;
        void Assert(bool ok,string label){if(!ok)throw new InvalidOperationException(label);records.Add(new{check=label,passed=true});}
        void Measure(string stage){using var p=Process.GetCurrentProcess();p.Refresh();records.Add(new{stage,privateBytes=p.PrivateMemorySize64,workingSet=p.WorkingSet64,managedBytes=GC.GetTotalMemory(false),cpuMs=p.TotalProcessorTime.TotalMilliseconds,utc=DateTime.UtcNow});}
        void Render(string name)
        {
            UpdateLayout();var dpi=VisualTreeHelper.GetDpi(this);var bitmap=new RenderTargetBitmap((int)Math.Ceiling(Root.ActualWidth*dpi.DpiScaleX),(int)Math.Ceiling(Root.ActualHeight*dpi.DpiScaleY),96*dpi.DpiScaleX,96*dpi.DpiScaleY,PixelFormats.Pbgra32);
            bitmap.Render(Root);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(folder,name+".png"));enc.Save(stream);
        }
        void Geometry(string stage)
        {
            UpdateLayout();var items=new List<object>();
            void Add(string name,FrameworkElement? e)
            {
                if(e is not {IsVisible:true}||e.ActualWidth<=0)return;
                try{var p=e.TransformToAncestor(Root).Transform(new Point(0,0));items.Add(new{name,x=Math.Round(p.X,1),y=Math.Round(p.Y,1),w=Math.Round(e.ActualWidth,1),h=Math.Round(e.ActualHeight,1)});}catch(InvalidOperationException){}
            }
            Add("MediaHeader",MediaHeader);Add("MediaModes",MediaModes.Content as FrameworkElement);Add("MediaActions",MediaActions);Add("MediaIdentity",MediaIdentity);
            if(watch!=null)
            {
                Add("Stage",watch.Stage);Add("VideoSlot",watch.VideoSlot);Add("Transport",watch.TransportHost.Content as FrameworkElement);Add("Side",watch.SideHost.Content as FrameworkElement);Add("EditSlot",watch.EditSlot.Content as FrameworkElement);
                Add("Seek",FindVisual<Slider>(watch,"PlaybackSeek"));Add("Timeline",FindVisual<NativeTimeline>(watch,"NativeTimeline"));Add("QuickAspect",FindVisual<Button>(watch,"QuickAspect"));
                Add("Queue",FindVisual<ListBox>(watch,"WatchQueue"));Add("Details",FindVisual<Border>(watch,"WatchDetails"));
            }
            foreach(var id in new[]{"ModeWatch","ModeQuickEdit","ModeAdvanced","UndoEdit","ExportClip","ShareClip","Favorite","Clipactions","Backtolibrary","ClipTitle","AddRange","PlaybackplayPause","InspectorToggle","InspectorTabExport","PreviewEdits","Snapping"})
                Add(id,FindVisual<FrameworkElement>(Root,id));
            records.Add(new{geometry=stage,window=new{w=Root.ActualWidth,h=Root.ActualHeight},theme,items});
        }
        async Task Wait(Func<bool> predicate,string label,int seconds=20)
        {
            var until=DateTime.UtcNow.AddSeconds(seconds);while(!predicate()&&DateTime.UtcNow<until){token.ThrowIfCancellationRequested();await Task.Delay(100,token);}Assert(predicate(),label);
        }
        TControl? FindVisual<TControl>(DependencyObject root,string id)where TControl:FrameworkElement
        {
            if(root is TControl c&&AutomationProperties.GetAutomationId(c)==id)return c;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)if(FindVisual<TControl>(VisualTreeHelper.GetChild(root,i),id) is {} found)return found;
            return null;
        }
        bool HasText(DependencyObject root,string value)
        {
            if(root is TextBlock t&&t.Text.Contains(value,StringComparison.OrdinalIgnoreCase))return true;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)if(HasText(VisualTreeHelper.GetChild(root,i),value))return true;
            return false;
        }
        try
        {
            await Wait(()=>!loading,"Library loaded");Assert(total>0&&clips.Length>0,"Indexed actual clips: "+this.error);
            // Verify all fixture thumbnails through the real virtualized visual
            // tree. A scrollable gallery must not eagerly decode offscreen rows.
            Render("gallery-initial");
            var galleryRows=GalleryList.Items.Cast<NativeGalleryRow>().Where(r=>r.Kind=="cards").ToArray();
            var expected=clips.Where(c=>c.ThumbnailUrl!=null).Select(c=>c.Id).ToHashSet();
            records.Add(new{stage="gallery-initial-realization",clips=clips.Length,expected=expected.Count,
                cached=images.Keys.Select(x=>x.Item1).Distinct().Count(),rows=galleryRows.Length,
                viewport=GalleryScroll()?.ViewportHeight,extent=GalleryScroll()?.ExtentHeight,
                visible=Descendants<Button>(GalleryList).Where(x=>AutomationProperties.GetAutomationId(x).StartsWith("Clip")).Select(x=>AutomationProperties.GetAutomationId(x)).ToArray()});
            foreach(var row in galleryRows)
            {
                GalleryList.ScrollIntoView(row);UpdateLayout();
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
                await Wait(()=>row.Clips.Where(c=>c.ThumbnailUrl!=null).All(c=>
                    images.Keys.Any(k=>k.Item1==c.Id) &&
                    FindVisual<Button>(GalleryList,"Clip"+c.Id) is {Content:System.Windows.Shapes.Rectangle {Fill:ImageBrush}}),
                    "Actual realized Gallery thumbnails: "+string.Join(", ",row.Clips.Select(c=>c.Title)),45);
            }
            Assert(expected.All(id=>images.Keys.Any(k=>k.Item1==id)),"Actual gallery thumbnails loaded");
            GalleryScroll()?.ScrollToTop();UpdateLayout();
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
            Measure("gallery-thumbnails-ready");Render("gallery");
            var selectionClip=clips.First(c=>FindVisual<Button>(GalleryList,"Clip"+c.Id) is {IsLoaded:true});
            var selectionRows=GalleryList.ItemsSource;
            var selectionOpen=FindVisual<Button>(GalleryList,"Clip"+selectionClip.Id)!;
            var selectionCheck=FindVisual<Button>(GalleryList,"Select"+selectionClip.Id)!;
            var selectionPoster=selectionOpen.Content;
            var selectionModeButton=FindVisual<Button>(GalleryActions,"SelectMode")!;
            selectionModeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
            selectionCheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
            Assert(selection.Contains(selectionClip.Id)&&selectMode&&AutomationProperties.GetItemStatus(selectionCheck)=="Selected","Actual Gallery selection changes in place");
            Assert(ReferenceEquals(selectionRows,GalleryList.ItemsSource)&&ReferenceEquals(selectionOpen,FindVisual<Button>(GalleryList,"Clip"+selectionClip.Id))&&ReferenceEquals(selectionPoster,selectionOpen.Content),"Gallery selection preserves realized card and poster identity");
            selectionModeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
            Assert(!selectMode&&selection.Count==0&&AutomationProperties.GetItemStatus(selectionCheck)=="Not selected"&&ReferenceEquals(selectionRows,GalleryList.ItemsSource),"Clearing Gallery selection preserves rows and accessible state");
            // At a stable viewport, no resize timer should recycle the entire Gallery.
            int stableApplications=viewportApplications;
            await Task.Delay(500,token);
            Assert(viewportApplications==stableApplications,"Stable viewport does not rebuild Gallery");
            // Exercise the actual hover pipeline without physical pointer input.
            // Validate decoded pixel changes, WPF composition/hit-test ordering,
            // shared EDL playback and deterministic cancellation before Editor.
            async Task<Rectangle> HoverLayer(ClipDto clip)
            {
                var row=GalleryList.Items.Cast<NativeGalleryRow>().First(r=>r.Kind=="cards"&&r.Clips.Any(c=>c.Id==clip.Id));
                GalleryList.ScrollIntoView(row);UpdateLayout();
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
                await Wait(()=>FindVisual<Rectangle>(GalleryList,"HoverVideo"+clip.Id) is {IsLoaded:true},"Hover layer realized: "+clip.Title);
                return FindVisual<Rectangle>(GalleryList,"HoverVideo"+clip.Id)!;
            }
            string FrameHash(Rectangle layer)
            {
                if(layer.Fill is not ImageBrush {ImageSource:BitmapSource frame})return "";
                var pixels=new byte[frame.PixelWidth*frame.PixelHeight*4];frame.CopyPixels(pixels,frame.PixelWidth*4,0);
                if(!pixels.Where((_,i)=>i%4!=3).Any(v=>v>32))return "";
                return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pixels));
            }
            foreach(var hovered in new[]{clips.First(c=>c.Title=="fixture-a"),clips.FirstOrDefault(c=>c.Title.Contains("shared",StringComparison.OrdinalIgnoreCase))}.OfType<ClipDto>())
            {
                var layer=await HoverLayer(hovered);var poster=(Grid)VisualTreeHelper.GetParent(layer);
                Assert(!layer.IsHitTestVisible&&poster.Children.IndexOf(layer)>0&&poster.Children.IndexOf(layer)<poster.Children.Count-1,"Hover composited below actions, input-transparent");
                var hoverClock=Stopwatch.StartNew();StartGalleryHover(layer,hovered.Id,poster,true);
                await Wait(()=>galleryHover?.Frames>=1&&FrameHash(layer)!="","Actual decoded hover frame: "+hovered.Title,12);
                double firstMs=hoverClock.Elapsed.TotalMilliseconds;string firstFrame=FrameHash(layer);
                await Wait(()=>galleryHover?.Frames>=3&&FrameHash(layer)!=""&&FrameHash(layer)!=firstFrame,"Actual changing hover video: "+hovered.Title,12);
                Render("gallery-hover-"+(hovered.Title.Contains("shared",StringComparison.OrdinalIgnoreCase)?"shared":"ordinary"));
                if(hovered.Title=="fixture-a")
                {
                    var request=galleryHover!;
                    bool Wrapped(){var positions=request.QualificationPositions!.ToArray();return positions.Zip(positions.Skip(1),(a,b)=>a>4&&b<.5).Any(x=>x);}
                    await Wait(Wrapped,"Ordinary hover loops within initial five seconds",12);
                    var positions=request.QualificationPositions!.ToArray();
                    Assert(positions.Max()<=5.15&&positions.Any(p=>p>=4.5),"Actual decoder hover position stays within five-second interval");
                    records.Add(new{hoverLoopPositions=positions,maximum=positions.Max()});
                }
                var frames=galleryHover!.Frames;var lastFrame=FrameHash(layer);
                await DrainGalleryHoverAsync();Assert(galleryHover==null&&layer.Fill==null&&layer.Opacity==0&&hoverDrain.IsCompletedSuccessfully,"Hover stopped and decoder drained");
                records.Add(new{hover=hovered.Title,firstMs,frames,firstFrame,lastFrame});
            }
            var rapid=await HoverLayer(clips.First(c=>c.Title=="fixture-a"));var rapidPoster=(Grid)VisualTreeHelper.GetParent(rapid);
            for(int i=0;i<8;i++){StartGalleryHover(rapid,clips.First(c=>c.Title=="fixture-a").Id,rapidPoster,true);await Task.Delay(35,token);SuppressGalleryHover();}
            await DrainGalleryHoverAsync();Assert(galleryHover==null&&rapid.Fill==null&&hoverDrain.IsCompletedSuccessfully,"Rapid hover cancellations drain before decoder acquisition");
            GalleryScroll()?.ScrollToTop();UpdateLayout();
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
            double originalWidth=Width,originalHeight=Height;
            Width=1043;Height=755;await Task.Delay(350,token);UpdateLayout();
            Assert(Search.ActualWidth>=140&&SearchChrome.ActualWidth>=200,"1043×755 usable Gallery search");
            Render("gallery-narrow-chrome");
            SetScale(1.3);await Task.Delay(200,token);UpdateLayout();
            Assert(Search.ActualWidth>=100,"Narrow scaled Gallery search remains usable");
            SetScale(1);Width=originalWidth;Height=originalHeight;await Task.Delay(250,token);UpdateLayout();
            var ordinary=clips.Single(c=>c.Title=="fixture-a");
            var shared=clips.FirstOrDefault(c=>c.Title.Contains("shared",StringComparison.OrdinalIgnoreCase));
            var sw=Stopwatch.StartNew();await OpenClipAsync(ordinary,"Watch");await Wait(()=>Ready,"Ordinary native ready");records.Add(new{ordinaryReadyElapsedMs=sw.ElapsedMilliseconds});Assert(playback?.DurationSeconds>0,"Real playback duration");Measure("ordinary-watch");Render("watch-chrome");
            await Wait(()=>surfaceState?.Visible==true&&lastRect!=null,"Native surface visible before toast");
            Func<TimeSpan,ResizeContinuitySample> ContinuityReader()
            {
                var originalPlayer=player??throw new InvalidOperationException("Continuity requires a loaded decoder.");
                var originalSurface=surface??throw new InvalidOperationException("Continuity requires a child surface.");
                var state=surfaceState??throw new InvalidOperationException("Continuity requires a surface state.");
                var handle=originalSurface.Handle;var decoder=originalPlayer.NativeDecoderIdentity;
                int hides=originalSurface.HideTransitions,shows=originalSurface.ShowTransitions;
                return renderTime=>
                {
                    DeviceRect? expected=TryDeviceRect(out var current,out _,out _)?current:null;
                    DeviceRect? actual=originalSurface.TryReadPlacement(out var read)?read:null;
                    return new(renderTime.Ticks,expected,lastRect,actual,originalSurface.ActuallyVisible,state.Reasons,
                        ReferenceEquals(player,originalPlayer)&&ReferenceEquals(surface,originalSurface)&&ReferenceEquals(surfaceState,state)&&
                        handle!=IntPtr.Zero&&originalSurface.Handle==handle&&decoder.Engine!=null&&decoder.Entry>0&&
                        originalPlayer.NativeDecoderIdentity==decoder,
                        originalSurface.HideTransitions==hides&&originalSurface.ShowTransitions==shows);
                };
            }
            async Task QualifyModeTransition(string target)
            {
                if(mode==target){await Task.Delay(250,token);UpdateLayout();return;}
                var from=mode;
                var read=ContinuityReader();
                var frames=new List<ResizeContinuitySample>();
                var steps=new List<ResizeContinuitySample>{read(TimeSpan.Zero)};
                void Frame(object? sender,EventArgs args)
                {
                    if(args is RenderingEventArgs frame)frames.Add(read(frame.RenderingTime));
                }
                CompositionTarget.Rendering+=Frame;
                try
                {
                    await ChangeModeAsync(target);
                    await Task.Delay(250,token);UpdateLayout();UpdateMediaLayout();
                    steps.Add(read(TimeSpan.Zero));
                }
                finally{CompositionTarget.Rendering-=Frame;}
                var oracle=ResizeContinuityOracle.Evaluate(frames,steps,2,2);
                records.Add(new{stage="mode-transition-surface-continuity",from,target,oracle,frames,steps});
                Assert(mode==target&&oracle.Passed,from+" to "+target+" continuous surface and retained decoder");
            }
            async Task ResizeContinuity(string label)
            {
                await Wait(()=>surface?.ActuallyVisible==true&&lastRect!=null,label+" HWND admitted");
                var originalPlayer=player!;var originalSurface=surface!;var handle=originalSurface.Handle;
                int hides=originalSurface.HideTransitions,shows=originalSurface.ShowTransitions;
                var originalSize=(Width,Height);var state=surfaceState!;var reasons=new List<SurfaceHideReason>();
                var samples=new List<ResizeContinuitySample>();
                var steps=new List<ResizeContinuitySample>();
                var readPaused=ContinuityReader();
                void Changed()=>reasons.Add(state.Reasons);
                void Frame(object? s,EventArgs e)
                {
                    // A rendering callback is evidence only with fresh arranged geometry, actual
                    // readback and identity. Never substitute the last requested rectangle.
                    if(e is RenderingEventArgs frame)
                        samples.Add(readPaused(frame.RenderingTime));
                }
                state.Changed+=Changed;CompositionTarget.Rendering+=Frame;
                try
                {
                    for(int i=0;i<16;i++)
                    {
                        Width=i%2==0?1100+i*9:1440-i*8;Height=i%2==0?760+i*3:900-i*4;
                        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Render);
                        UpdateLayout();UpdateMediaLayout();
                        var sample=readPaused(TimeSpan.Zero);steps.Add(sample);
                        Assert(sample.Valid,label+" rapid resize step "+i+" actual slot/readback/identity");
                    }
                    Width=originalSize.Width;Height=originalSize.Height;await Task.Delay(200,token);UpdateLayout();UpdateMediaLayout();
                    steps.Add(readPaused(TimeSpan.Zero));
                }
                finally{state.Changed-=Changed;CompositionTarget.Rendering-=Frame;}
                Assert(ReferenceEquals(player,originalPlayer)&&ReferenceEquals(surface,originalSurface)&&surface.Handle==handle,label+" decoder and HWND retained");
                var pausedContinuity=ResizeContinuityOracle.Evaluate(samples,steps,17,2);
                records.Add(new{resizeContinuity=label,samples,steps,reasons,hides,shows,oracle=pausedContinuity});
                Assert(originalSurface.HideTransitions==hides&&originalSurface.ShowTransitions==shows&&reasons.All(r=>r==SurfaceHideReason.None)&&pausedContinuity.Passed,label+" no hide/show or mismatched HWND placement; nonvacuous render samples");
                // Same HWND and real decoder while media is moving. Resize the
                // offscreen window only: no OS maximize or physical input.
                var decoder=originalPlayer!.NativeDecoderIdentity;
                double resumeAt=playback!.PositionSeconds??0;
                OnScrub(0,true);
                await Wait(()=>settleTarget==null&&latestNativePosition is double p&&p<.04,label+" moving resize start seek");
                var tag=label.Replace(" ","-").ToLowerInvariant();
                Assert(originalPlayer.SaveQualificationVideoFrame("continuity-"+tag+"-before"),label+" decoded frame before resize");
                // Distinct fixture windows for each mode, so independently captured
                // frame hashes cannot accidentally coincide across modes. Seek only
                // before the measured moving sweep; never pause/seek during it.
                double motionOrigin=label switch{"Watch"=>0,"Quick Edit"=>2,"Advanced"=>4,_=>throw new InvalidOperationException("Unknown motion mode")};
                if(motionOrigin>0)
                {
                    OnScrub(motionOrigin,true);
                    await Wait(()=>settleTarget==null&&latestNativePosition is double p&&Math.Abs(p-motionOrigin)<.04,label+" distinct synthetic motion window settled");
                }
                RunCommand(PlaybackAction.Play);
                await Wait(()=>playback?.Paused==false&&latestNativePosition is double p&&p>motionOrigin+.04,label+" moving resize playback");
                var audioBefore=JsonSerializer.SerializeToElement(originalPlayer.NativeCropDiagnostic());
                string EvidenceHash(string path)
                {
                    using var input=File.OpenRead(path);
                    return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input));
                }
                var sourcePath=decoder.Engine?.Get("path");
                string fixturePath=Path.Combine(AppSettings.Current.ClipsFolder,"fixture-a.mp4");
                using var fixtureRead=MediaSource.Capture(fixturePath).OpenVerified();
                string stableSource=Muninn.Library.LibraryFiles.StablePath(fixtureRead);
                records.Add(new{stage="moving-source-identity",mode=label,actual=sourcePath,expected=stableSource});
                Assert(string.Equals(sourcePath?.Replace('/','\\'),stableSource,StringComparison.OrdinalIgnoreCase),label+" moving decoder opens exact identity-stable synthetic source");
                string sourceHash=EvidenceHash(fixturePath);
                long Instance(IPlaybackEngine engine)=>(long)(uint)System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(engine)+1;
                var engineId=Instance(decoder.Engine!);long windowId=handle.ToInt64();
                string? audio=decoder.Engine!.Get("aid"),audioFilter=decoder.Engine.Get("af"),mute=decoder.Engine.Get("mute"),volume=decoder.Engine.Get("volume");
                Assert(audio!=null&&audioFilter!=null&&mute!=null&&volume!=null&&decoder.Entry>0&&windowId>0,label+" motion identity and audio admitted");
                double start=latestNativePosition!.Value;var clock=Stopwatch.StartNew();
                var motionSamples=new List<object>();var motionFrames=new List<object>();
                var captured=new List<(int Step,string Name,double Time,double EndTime,double Ms,double EndMs,long Entry,long Instance,long Hwnd)>();
                var sampleTimes=new List<double>();var samplePositions=new List<double>();var sampleReasons=new List<int>();
                double ReadClock(IPlaybackEngine engine,string property)
                {
                    if(!double.TryParse(engine.Get(property),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var value)||!double.IsFinite(value))
                        throw new InvalidOperationException(label+" missing actual decoder "+property);
                    return value;
                }
                (double Time,double Ms,long Entry,long Instance,long Hwnd) Sample(int step)
                {
                    var current=player;var currentSurface=surface;
                    var identity=current?.NativeDecoderIdentity??throw new InvalidOperationException("Missing moving decoder");
                    var engine=identity.Engine??throw new InvalidOperationException("Missing moving engine");
                    Assert(ReferenceEquals(current,originalPlayer)&&ReferenceEquals(engine,decoder.Engine)&&identity.Entry==decoder.Entry&&ReferenceEquals(currentSurface,originalSurface)&&currentSurface!.Handle==handle,label+" sampled decoder and HWND identity");
                    Assert(TryDeviceRect(out var expected,out _,out _)&&lastRect==expected,label+" sampled arranged slot");
                    if(!originalSurface.TryReadPlacement(out var actual))throw new InvalidOperationException("Missing sampled HWND rectangle");
                    var output=current!.VideoOutputSize();
                    var paused=engine.Get("pause");var seeking=engine.Get("seeking");
                    var currentAudio=engine.Get("aid");var currentFilter=engine.Get("af");var currentMute=engine.Get("mute");var currentVolume=engine.Get("volume");
                    var reason=(int)state.Reasons;var visible=originalSurface.ActuallyVisible;
                    double position=ReadClock(engine,"time-pos"),audioPts=ReadClock(engine,"audio-pts"),ms=clock.Elapsed.TotalMilliseconds;
                    Assert(actual==expected&&visible&&reason==0&&paused=="no"&&seeking=="no"&&output==(1280,720)&&currentAudio==audio&&currentFilter==audioFilter&&currentMute==mute&&currentVolume==volume,label+" sampled motion state");
                    sampleTimes.Add(ms);samplePositions.Add(position);sampleReasons.Add(reason);
                    motionSamples.Add(new{step,ms,decoderTime=position,decoderPts=position,clockProperty="time-pos",audioPts,decoderEntry=identity.Entry,decoderInstance=Instance(engine),hwnd=currentSurface!.Handle.ToInt64(),
                        visible,paused=paused=="yes",seeking=seeking=="yes",reason,expectedRect=expected,actualRect=actual,outputW=output?.W,outputH=output?.H,
                        audio=currentAudio,audioFilter=currentFilter,mute=currentMute,volume=currentVolume});
                    return (position,ms,identity.Entry,Instance(engine),currentSurface.Handle.ToInt64());
                }
                void CaptureMotionFrame(int step)
                {
                    var before=Sample(step);
                    string name="motion-"+tag+"-"+step;
                    double captureMs=clock.Elapsed.TotalMilliseconds;
                    Assert(originalPlayer.SaveQualificationVideoFrame(name,out var shot),label+" moving decoded frame at step "+step);
                    double captureEndMs=clock.Elapsed.TotalMilliseconds;
                    var after=Sample(step);
                    Assert(shot.After>=shot.Before-.001&&shot.After-shot.Before<=.15&&Math.Abs(before.Time-shot.Before)<=.15&&Math.Abs(after.Time-shot.After)<=.15,label+" moving screenshot clock bracket");
                    captured.Add((step,name,shot.Before,shot.After,captureMs,captureEndMs,before.Entry,before.Instance,before.Hwnd));
                }
                var moving=new List<(double Ms,double? Position,bool Visible,bool Placed)>();
                var movingSurfaceSamples=new List<ResizeContinuitySample>();
                var movingSteps=new List<ResizeContinuitySample>();
                int restarts=0;void Restart()=>restarts++;
                int hideStart=originalSurface.HideTransitions,showStart=originalSurface.ShowTransitions;
                reasons.Clear();
                var readMoving=ContinuityReader();
                void MovingFrame(object? sender,EventArgs args)
                {
                    if(args is not RenderingEventArgs frame)return;
                    var sample=readMoving(frame.RenderingTime);
                    movingSurfaceSamples.Add(sample);
                    moving.Add((clock.Elapsed.TotalMilliseconds,latestNativePosition,sample.Visible,sample.Valid));
                }
                async Task Step(int delay=22)
                {
                    await Task.Delay(delay,token);UpdateLayout();UpdateMediaLayout();
                    var sample=readMoving(TimeSpan.Zero);movingSteps.Add(sample);
                    Assert(sample.Valid,label+" moving settled slot matches HWND");
                }
                var timelineRects=new List<double>();var inspectorRects=new List<double>();
                state.Changed+=Changed;CompositionTarget.Rendering+=MovingFrame;originalPlayer.NativeSeekRestarted+=Restart;
                try
                {
                    for(int i=0;i<16;i++)
                    {
                        Width=i%2==0?1100+i*9:1440-i*8;Height=i%2==0?760+i*3:900-i*4;await Step(55);
                        Sample(i);
                        if(i is 1 or 7 or 14)CaptureMotionFrame(i);
                    }
                    Assert(samplePositions.Count>=16&&samplePositions[^1]-samplePositions[0]>=.5&&samplePositions.Distinct().Count()>=8,label+" sustained decoder motion across 16 steps");
                    Assert(sampleTimes.Zip(sampleTimes.Skip(1),(a,b)=>b>a&&b-a<=250).All(x=>x)&&samplePositions.Zip(samplePositions.Skip(1),(a,b)=>b>=a-.001).All(x=>x),label+" monotonic sampled decoder cadence");
                    var progressTimes=sampleTimes.Where((ms,index)=>index==0||samplePositions[index]>samplePositions[index-1]+.001).ToArray();
                    Assert(progressTimes.Zip(progressTimes.Skip(1),(a,b)=>b-a<=250).All(x=>x)&&sampleTimes[^1]-progressTimes[^1]<=250,label+" sampled decoder progress never stalls");
                    Width=1920;Height=1080;await Step();
                    Width=1440;Height=900;await Step();
                    if(label=="Advanced")
                    {
                        var view=watch!;var editor=edit!;
                        var ruler=FindVisual<NativeTimeline>(OtherWorkspace,"NativeTimeline");
                        Assert(ruler!=null&&view.InspectorVisible,label+" splitter controls realized");
                        var rowHeight=editor.LaneHeight;
                        view.BeginTimelineDrag();
                        try{foreach(double offset in new double[]{-24,32,-40,48,-16,0}){view.MoveTimelineDrag(offset);await Step();timelineRects.Add(view.EditSlot.ActualHeight);Assert(editor.LaneHeight==rowHeight&&ReferenceEquals(ruler,FindVisual<NativeTimeline>(OtherWorkspace,"NativeTimeline")),label+" timeline drag retains lane height and ruler");}}
                        finally{view.FinishTimelineDrag();}
                        view.ResetTimeline();
                        view.BeginInspectorDrag();
                        try{foreach(double offset in new double[]{-24,40,-48,32,-16,0}){view.MoveInspectorDrag(offset);await Step();inspectorRects.Add(view.SideHost.ActualWidth);}}
                        finally{view.FinishInspectorDrag();}
                        view.ResetInspector();
                        Assert(timelineRects.Distinct().Count()>1&&inspectorRects.Distinct().Count()>1,label+" both splitters change arranged geometry");
                    }
                    Width=originalSize.Width;Height=originalSize.Height;await Task.Delay(250,token);await Step();
                }
                finally
                {
                    state.Changed-=Changed;CompositionTarget.Rendering-=MovingFrame;originalPlayer.NativeSeekRestarted-=Restart;
                    foreach(var shot in captured)
                    {
                        try
                        {
                            string file=shot.Name+".png",path=Path.Combine(folder,file);
                            using var stream=File.OpenRead(path);
                            var bitmap=BitmapFrame.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                            if(bitmap.PixelWidth!=1280||bitmap.PixelHeight!=720)throw new InvalidDataException("Actual decoded frame dimensions differ");
                            motionFrames.Add(new{step=shot.Step,file,sha256=EvidenceHash(path),sourceSha256=sourceHash,decoderTime=shot.Time,decoderPts=shot.Time,ms=shot.Ms,
                                captureEndMs=shot.EndMs,captureEndDecoderTime=shot.EndTime,clockProperty="time-pos",width=bitmap.PixelWidth,height=bitmap.PixelHeight,
                                decoderEntry=shot.Entry,decoderInstance=shot.Instance,hwnd=shot.Hwnd});
                        }
                        catch(Exception ex) when(ex is IOException or InvalidOperationException or NotSupportedException or ArgumentException)
                        {
                            // A secondary evidence-read failure must not replace an
                            // earlier moving resize exception in the finally path.
                            records.Add(new{stage="moving-frame-evidence-failure",mode=label,step=shot.Step,error=ex.Message,passed=false});
                        }
                    }
                    records.Add(new{stage="moving-resize-v1",mode=label,source=Path.GetFileName(sourcePath),sourceSha256=sourceHash,motionOrigin,decoderEntry=decoder.Entry,decoderInstance=engineId,hwnd=windowId,
                        hideBefore=hideStart,hideAfter=originalSurface.HideTransitions,showBefore=showStart,showAfter=originalSurface.ShowTransitions,
                        hideReasons=sampleReasons.Concat(reasons.Select(r=>(int)r)),audio,audioFilter,mute,volume,samples=motionSamples,frames=motionFrames});
                    records.Add(new{stage="moving-resize",mode=label,start,elapsedMs=clock.Elapsed.TotalMilliseconds,restarts,
                        hides=originalSurface.HideTransitions-hideStart,shows=originalSurface.ShowTransitions-showStart,reasons,
                        timelineRects,inspectorRects,samples=moving.Select(x=>new{ms=x.Ms,position=x.Position,visible=x.Visible,placed=x.Placed}),
                        before=audioBefore,after=originalPlayer.NativeCropDiagnostic()});
                }
                Assert(motionFrames.Count>=3&&captured.Select(x=>x.Time).Distinct().Count()>=3,label+" three independent moving decoded frame records");
                var positions=moving.Where(x=>x.Position.HasValue).Select(x=>x.Position!.Value).ToArray();
                Assert(ReferenceEquals(player,originalPlayer)&&originalPlayer.NativeDecoderIdentity==decoder&&ReferenceEquals(surface,originalSurface)&&surface.Handle==handle,label+" moving resize retains engine, playlist entry and HWND");
                var movingContinuity=ResizeContinuityOracle.Evaluate(movingSurfaceSamples,movingSteps,19,9);
                records.Add(new{stage="moving-surface-continuity-oracle",mode=label,oracle=movingContinuity,samples=movingSurfaceSamples,steps=movingSteps});
                Assert(originalSurface.HideTransitions==hideStart&&originalSurface.ShowTransitions==showStart&&reasons.All(r=>r==SurfaceHideReason.None)&&movingContinuity.Passed&&moving.All(x=>x.Visible&&x.Placed),label+" moving resize never hides or misplaces HWND");
                Assert(playback?.Paused==false&&positions.Length>8&&positions[^1]-start>.25&&positions.Zip(positions.Skip(1),(a,b)=>b>=a-.04).All(x=>x)&&restarts==0,label+" moving resize advances without seek restart or rewind");
                var audioAfter=JsonSerializer.SerializeToElement(originalPlayer.NativeCropDiagnostic());
                foreach(var key in new[]{"audio","audioFilter","audioComplex","mute","volume","scope","loop","hwdec","vo"})
                    Assert(audioBefore.GetProperty(key).GetRawText()==audioAfter.GetProperty(key).GetRawText(),label+" moving resize retains "+key);
                Assert(originalPlayer.SaveQualificationVideoFrame("continuity-"+tag+"-after"),label+" decoded frame after resize");
                RunCommand(PlaybackAction.Pause);OnScrub(resumeAt,true);
                await Wait(()=>settleTarget==null&&latestNativePosition is double p&&Math.Abs(p-resumeAt)<.04,label+" restore original paused cursor");
            }
            await ResizeContinuity("Watch");
            // Legitimate modal occlusion must hide immediately, then restore
            // exactly the same native engine and window after dismissal.
            var modalPlayer=player!;var modalSurface=surface!;var modalDecoder=modalPlayer.NativeDecoderIdentity;
            int modalHides=modalSurface.HideTransitions,modalShows=modalSurface.ShowTransitions;
            var modal=ConfirmOperationOverlayAsync("Qualification privacy","Disposable fixture modal.","Continue");
            Assert(modalDepth==1&&!modalSurface.ActuallyVisible&&!modalSurface.PlacementVisible,"Modal synchronously hides native surface");
            Assert(activeOverlay!.RequestDismiss(false),"Modal dismissal accepted");await modal;
            await Wait(()=>modalSurface.ActuallyVisible&&lastRect!=null,"Native surface returns after modal");
            Assert(ReferenceEquals(player,modalPlayer)&&modalPlayer.NativeDecoderIdentity==modalDecoder&&ReferenceEquals(surface,modalSurface)&&modalSurface.HideTransitions==modalHides+1&&modalSurface.ShowTransitions==modalShows+1,"Modal hide/show exactly once without decoder recreation");
            RunCommand(PlaybackAction.Play);
            await Wait(()=>playback is {Paused:false}&&latestNativePosition is double p&&p>.02,"Native playback progressing before toast");
            double positionBeforeToast=latestNativePosition!.Value;
            var beforeToastPlayer=player;var beforeToastSurface=surface;var beforeToastRect=lastRect;
            var toastReasons=new List<SurfaceHideReason>();
            var toastState=surfaceState!;
            void ToastStateChanged()=>toastReasons.Add(toastState.Reasons);
            toastState.Changed+=ToastStateChanged;
            try
            {
                Notify("Qualification informational toast");await Task.Delay(150,token);
                Assert(ReferenceEquals(player,beforeToastPlayer)&&ReferenceEquals(surface,beforeToastSurface)&&lastRect==beforeToastRect&&surfaceState?.Visible==true,"Informational toast preserves the same native video surface");
                Assert(Toast.Visibility==Visibility.Collapsed&&activityPopup?.IsOpen!=true,"Informational notification never opens a popup");
                Assert(ShellActivityHistory.Current.Snapshot().Any(e=>e.Title=="Qualification informational toast"),"Informational notification retained in activity history");
                Notify("Qualification replacement toast");await Task.Delay(100,token);
                Assert(ReferenceEquals(player,beforeToastPlayer)&&ReferenceEquals(surface,beforeToastSurface)&&lastRect==beforeToastRect&&surfaceState?.Visible==true,"Replacing toast preserves live native surface");
                HideToast();await Task.Delay(100,token);
                await Wait(()=>playback is {Paused:false}&&latestNativePosition is double p&&p>positionBeforeToast+.10,"Playback advances through toast show, replacement and dismissal");
                RunCommand(PlaybackAction.Pause);
                Assert(toastReasons.All(reason=>reason==SurfaceHideReason.None)&&surfaceState?.Visible==true,"Toast show and dismiss never hide native surface");
                records.Add(new{toastActive=IsActive,toastSurfaceVisible=surfaceState?.Visible,toastTransitions=toastReasons});
            }
            finally{toastState.Changed-=ToastStateChanged;HideToast();}
            RunCommand(PlaybackAction.Seek,Math.Min(1,playback!.DurationSeconds!.Value/2));await Task.Delay(350,token);UpdatePlayback();Assert(playback.PositionSeconds is double seeked&&Math.Abs(seeked-Math.Min(1,playback.DurationSeconds!.Value/2))<.5,"Native position reached requested seek");
            // Disposable ordinary fixture: authoritative zero seek and real frame cadence.
            RunCommand(PlaybackAction.Seek,0);
            await Wait(()=>playback is {Paused:true,PositionSeconds:double at}&&at<.04&&latestNativePosition is double sample&&sample<.04,"Paused native seek settles at first frame");
            var motionSamples=new List<(double Ms,double Position)>();
            var motionClock=Stopwatch.StartNew();
            void ObserveMotion(object? sender,EventArgs args)
            {
                if(double.IsFinite(lastPresentedPosition))motionSamples.Add((motionClock.Elapsed.TotalMilliseconds,lastPresentedPosition));
            }
            CompositionTarget.Rendering+=ObserveMotion;
            try
            {
                RunCommand(PlaybackAction.Play);
                await Task.Delay(1400,token);
                RunCommand(PlaybackAction.Pause);
            }
            finally{CompositionTarget.Rendering-=ObserveMotion;}
            var distinct=motionSamples.Where((x,i)=>i==0||x.Position!=motionSamples[i-1].Position).ToArray();
            records.Add(new{stage="actual-native-motion",samples=motionSamples.Select(x=>new{ms=x.Ms,position=x.Position}),distinctPositions=distinct.Length,
                maxUpdateGapMs=distinct.Length>1?distinct.Zip(distinct.Skip(1),(a,b)=>b.Ms-a.Ms).Max():0});
            Assert(motionSamples.Count>8&&distinct.Length>8,"Actual rendered playhead updates exceed 4 Hz polling");
            Assert(distinct[0].Position<.25&&distinct[^1].Position>.6,"Untrimmed playback starts near zero and progresses");
            RunCommand(PlaybackAction.Seek,0);
            await Wait(()=>playback is {Paused:true,PositionSeconds:double at}&&at<.04&&latestNativePosition is double sample&&sample<.04,"Paused seek returns to zero after playback");
            var fixtureDraft=await session.Drafts.ReadAsync(ordinary.Id,token);
            var fixtureSelection=new EditSelection([new MediaRange(0,info!.Duration)],null,info.Tracks.Select(t=>new EditTrack(t.Index,1)).ToArray(),"mp4","high",null);
            await session.Drafts.SaveAsync(ordinary.Id,fixtureSelection,fixtureDraft.Revision,1.25,token);
            await ChangeModeAsync("Quick Edit");Assert(edit!=null&&info!=null,"Quick edit initialized from real metadata");
            await Task.Delay(250,token);await ResizeContinuity("Quick Edit");
            await Task.Delay(300,token);
            Assert(playback?.PositionSeconds is double actualCursor&&actualCursor<.04,"Watch to Quick Edit retains actual zero position despite saved nonzero cursor");Assert(edit!.Selection.Ranges.Length>0,"Initial real kept range");UpdateLayout();Assert(FindVisual<NativeCropEditor>(OtherWorkspace,"NativeCropEditor")==null,"No filmstrip or miniature crop surface");
            Assert(FindVisual<CheckBox>(OtherWorkspace,"QuickTrack"+info!.Tracks[0].Index) is {IsVisible:true},"Quick Edit direct audio controls visible");
            Assert(FindVisual<Button>(OtherWorkspace,"QuickAspect") is {IsVisible:true},"Quick Edit aspect menu visible");
            Assert(FindVisual<NativeTimeline>(OtherWorkspace,"NativeTimeline") is {IsVisible:true},"Quick Edit trim strip visible");
            var beforeTrack=edit.Selection.Tracks.ToArray();var quickGain=FindVisual<Slider>(OtherWorkspace,"QuickGain"+info.Tracks[0].Index)!;
            quickGain.Value=.65;Assert(edit.Selection.Tracks.Single(t=>t.Index==info.Tracks[0].Index).Gain==.65,"Quick audio updates authoritative edit selection");
            quickGain.Value=beforeTrack.Single(t=>t.Index==info.Tracks[0].Index).Gain;
            Render("quick-edit-chrome");Geometry("quick-default");
            // AC1 Q-01/Q-02/Q-03/A-07: actual mounted controls, modal and
            // persistent draft in the existing disposable synthetic journey.
            {
                var view=edit!;
                var reset=FindVisual<Button>(OtherWorkspace,"ResetRanges")!;
                var plus=FindVisual<Button>(OtherWorkspace,"QuickTimelineZoomIn")!;
                var fit=FindVisual<Button>(OtherWorkspace,"QuickTimelineFit")!;
                var minus=FindVisual<Button>(OtherWorkspace,"QuickTimelineZoomOut")!;
                Assert(reset.IsVisible&&AutomationProperties.GetName(reset)=="Reset to Original"&&!reset.IsEnabled,"AC Q-01 original edit reset is disabled and explicit");
                Assert(plus.IsVisible&&minus.IsVisible&&fit.IsVisible&&AutomationProperties.GetName(fit).Contains("Show full timeline"),"AC Q-02 distinct timeline controls realized");
                Assert(!BuildClipMenuItems(ordinary).OfType<MenuItem>().Any(i=>AutomationProperties.GetAutomationId(i)=="MenuAdvanced")&&
                    !HasText(OtherWorkspace,"Open in Advanced editor")&&!HasText(MediaActions,"Open in Advanced editor"),"AC Q-03 no redundant Advanced action in Quick menu, footer or action strip");
                var decoder=player!.NativeDecoderIdentity;
                var originalView=view;
                view.AddRangeAt(1);
                Assert(view.SetCrop(new EditCrop(160,90,640,360)),"AC Q-01 edited fixture crop");
                quickGain.Value=.5;
                var edited=view.Selection;var chosenScope=watch!.EntireSource;var chosenLoop=watch.Loop;
                plus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var bounds=(view.Timeline.ViewStart,view.Timeline.ViewEnd);
                Assert(view.Timeline.Zoomed&&fit.IsEnabled&&minus.IsEnabled&&ReferenceEquals(view.Selection,edited),"AC Q-02 zoom does not mutate edit selection");
                Render("ac-q02-timeline-zoom");
                Assert(reset.IsEnabled,"AC Q-01 reset is available with edits");
                reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>activeOverlay!=null&&FindVisual<Button>(Root,"ConfirmResetEdits")!=null,"AC Q-01 real reset confirmation opens");
                Render("ac-q01-confirm-reset");
                Assert(ReferenceEquals(view.Selection,edited),"AC Q-01 modal alone does not reset edits");
                FindVisual<Button>(Root,"CancelOperation")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>activeOverlay==null,"AC Q-01 cancel closes actual confirmation");
                Assert(ReferenceEquals(view.Selection,edited)&&view.CanResetEdits,"AC Q-01 cancel preserves edits");
                reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>activeOverlay!=null&&FindVisual<Button>(Root,"ConfirmResetEdits")!=null,"AC Q-01 confirmation reopened");
                FindVisual<Button>(Root,"ConfirmResetEdits")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>activeOverlay==null&&!view.CanResetEdits,"AC Q-01 confirmed reset applied");
                var restored=view.Selection;
                Assert(restored.Ranges.SequenceEqual(new[]{new MediaRange(0,info!.Duration)})&&restored.Crop==null&&
                    restored.Tracks.SequenceEqual(info.Tracks.Select(t=>new EditTrack(t.Index,1)))&&restored.DisabledTrackGains.Count==0&&
                    (view.Timeline.ViewStart,view.Timeline.ViewEnd)==bounds&&!reset.IsEnabled&&view.CanUndo,"AC Q-01 reset restores full source and keeps timeline zoom");
                Assert(watch.EntireSource==chosenScope&&watch.Loop==chosenLoop&&ActiveScope==new MediaRange(0,info.Duration),"AC Q-01 reset retains scope choice and restores full range");
                Assert(await SaveDraftAsync(),"AC Q-01 reset draft save");
                var resetDraft=await session.Drafts.ReadAsync(ordinary.Id,token,native:true);
                Assert(resetDraft.Selection?.NativeParts?.Parts.SequenceEqual(view.Parts.Parts)==true&&resetDraft.Selection.Crop==null&&
                    resetDraft.Selection.Tracks.SequenceEqual(restored.Tracks),"AC Q-01 actual SQLite reset readback");
                view.Undo();
                Assert(view.Parts.Parts.SequenceEqual(edited.NativeParts!.Parts)&&view.Parts.SelectedId==edited.NativeParts.SelectedId&&
                    view.Selection.Tracks.SequenceEqual(edited.Tracks)&&watch.EntireSource==chosenScope&&(view.Timeline.ViewStart,view.Timeline.ViewEnd)==bounds,
                    "AC Q-01 Undo restores part identity, crop, gains and viewport");
                Assert(await SaveDraftAsync(),"AC Q-01 Undo draft save");
                var undoDraft=await session.Drafts.ReadAsync(ordinary.Id,token,native:true);
                Assert(undoDraft.Selection?.NativeParts?.Parts.SequenceEqual(edited.NativeParts.Parts)==true&&undoDraft.Selection.Tracks.SequenceEqual(edited.Tracks),"AC Q-01 actual SQLite Undo readback");
                view.Redo();Assert(await SaveDraftAsync(),"AC Q-01 Redo draft save");
                var redoDraft=await session.Drafts.ReadAsync(ordinary.Id,token,native:true);
                Assert(redoDraft.Selection?.NativeParts?.Parts.SequenceEqual(restored.NativeParts!.Parts)==true&&redoDraft.Selection.Tracks.SequenceEqual(restored.Tracks),"AC Q-01 actual SQLite Redo readback");
                var beforeFit=view.Selection;
                fit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(!view.Timeline.Zoomed&&ReferenceEquals(view.Selection,beforeFit),"AC Q-02 Fit changes viewport only");
                FindVisual<Button>(Root,"ModeAdvanced")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>mode=="Advanced"&&!transition,"AC Q-03 actual top selector enters Advanced");
                UpdateLayout();
                Assert(ReferenceEquals(edit,originalView)&&player.NativeDecoderIdentity==decoder,"AC Q-03 top selector retains actual editor and decoder");
                var advPlus=FindVisual<Button>(OtherWorkspace,"PlaybackzoomIn")!;
                var advFit=FindVisual<Button>(OtherWorkspace,"Playbackfit")!;
                Assert(FindVisual<TextBlock>(OtherWorkspace,"AdvancedTimelineZoomLabel") is {IsVisible:true,Text:"Timeline"}&&
                    AutomationProperties.GetName(advPlus).Contains("timeline")&&AutomationProperties.GetName(advFit).Contains("timeline"),
                    "AC A-07 real Advanced timeline zoom label and accessible commands");
                advPlus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert(view.Timeline.Zoomed,"AC A-07 Advanced zoom in");
                Render("ac-a07-advanced-zoom");
                advFit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert(!view.Timeline.Zoomed,"AC A-07 Advanced fit");
                FindVisual<Button>(Root,"ModeWatch")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>mode=="Watch"&&!transition,"AC Q-03 actual top selector returns Watch");
                var menuAdvanced=BuildClipMenuItems(ordinary).OfType<MenuItem>().Single(i=>AutomationProperties.GetAutomationId(i)=="MenuAdvanced");
                Assert(menuAdvanced.IsEnabled&&AutomationProperties.GetName(menuAdvanced)=="Open in Advanced editor","AC Q-03 Watch retains legitimate Advanced menu item");
                menuAdvanced.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Wait(()=>mode=="Advanced"&&!transition,"AC Q-03 actual Watch menu item enters Advanced");
                FindVisual<Button>(Root,"ModeQuickEdit")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>mode=="Quick Edit"&&!transition,"AC Q-03 restore Quick through top selector");
                Assert(ReferenceEquals(edit,originalView)&&player.NativeDecoderIdentity==decoder,"AC Q-03 complete mode journey retains decoder and editor");
                OnScrub(0,true);
                await Wait(()=>settleTarget==null&&latestNativePosition is double p&&p<.04,"AC Q fixture reset to settled source start");
                records.Add(new{stage="ac-editor-q-v1",ids=new[]{"Q-01","Q-02","Q-03","A-07"},resetDraft.Revision,undoRevision=undoDraft.Revision,redoRevision=redoDraft.Revision,physicalInput=false});
            }

            // Exercise the real rail, workspace disposal, persisted draft and decoder seek.
            // The initial visual must already be in the returned mode when it is attached.
            Assert(previewEdits&&!watch!.Loop&&!watch.EntireSource,"Fresh editor preview on, Loop off, selected-part scope");
            var settings=AppSettings.Current;
            var savedMode=settings.NativeDefaultEditorMode;var savedExport=settings.NativeDefaultExportAction;
            try
            {
                edit.AddRangeAt(1);var part=edit.Parts.Selected.Id;var ranges=edit.Selection.Ranges.ToArray();
                Assert(ranges.Length==2&&ranges[0].Start<=ranges[1].Start&&ranges[0].End>=ranges[1].End,"Qualification overlap fixture");
                OnScrub(1.35,true);await Wait(()=>settleTarget==null&&latestNativePosition is double p&&Math.Abs(p-1.35)<.1,"Paused overlap cursor before workspace return");
                edit.SetPreview(false);watch!.SetPlaybackOptions(true,true);loopPart=true;ApplyPlaybackScope();
                await ShowNativeWorkspaceAsync("Settings");
                Assert(page=="Settings"&&player==null&&edit==null&&editorReturn?.Mode=="Quick Edit","Settings releases decoder and retains lightweight Quick session");
                settings.NativeDefaultEditorMode="Advanced";settings.NativeDefaultExportAction="Replace original";
                var attached=new List<string>();
                var descriptor=System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ContentControl.ContentProperty,OtherWorkspace.GetType());
                EventHandler observe=(_,_)=>{if(OtherWorkspace.Content is WatchView)attached.Add(mode);};
                descriptor.AddValueChanged(OtherWorkspace,observe);
                try
                {
                    Navigate("Editor");
                    await Wait(()=>!transition&&Ready&&settleTarget==null&&initialCursor==null&&latestNativePosition is double p&&Math.Abs(p-1.35)<.1,"Real Quick editor restored at saved decoder cursor");
                    Assert(attached.Count==1&&attached[0]=="Quick Edit"&&page=="Editor"&&activeClip?.Id==ordinary.Id,"Quick direct attachment without Watch despite changed default");
                    Assert(edit!.Parts.Selected.Id==part&&edit.Selection.Ranges.SequenceEqual(ranges),"Restored independent selected identity and ordered overlap");
                    Assert(!previewEdits&&watch!.EntireSource&&watch.Loop&&playback?.Paused==true,"Restored independent preview, scope, Loop and paused state");
                    Assert(AutomationProperties.GetName(FindVisual<Button>(Root,"ExportClip")!)=="Replace original","Persisted replacement preference selects confirmed primary action");
                    watch.SetPlaybackOptions(false,false);loopPart=false;ApplyPlaybackScope();
                    edit.SetPreview(true);edit.ResetEdits();OnScrub(0,true);
                    await Wait(()=>settleTarget==null&&latestNativePosition is double p&&p<.04,"Qualification resets editor fixture");
                    await ChangeModeAsync("Advanced");
                    RunCommand(PlaybackAction.Play);await Wait(()=>playback?.Paused==false&&latestNativePosition is double p&&p>.2,"Advanced playback before leaving");
                    Navigate("Clips");await Wait(()=>!transition&&page=="Clips"&&!loading&&player==null,"Clips releases Advanced decoder");
                    settings.NativeDefaultEditorMode="Quick Edit";settings.NativeDefaultExportAction="New clip";attached.Clear();
                    Navigate("Editor");
                    await Wait(()=>!transition&&Ready&&initialCursor==null&&settleTarget==null&&playback?.Paused==false&&latestNativePosition is double p&&p>.2,"Advanced restored and real playback resumes");
                    Assert(attached.Count==1&&attached[0]=="Advanced"&&activeClip?.Id==ordinary.Id,"Advanced direct attachment despite changed default");
                    Assert(AutomationProperties.GetName(FindVisual<Button>(Root,"ExportClip")!)=="Export as new","Persisted new-clip preference selects non-destructive primary action");
                    RunCommand(PlaybackAction.Pause);OnScrub(0,true);await Wait(()=>settleTarget==null&&latestNativePosition is double p&&p<.04,"Qualification restores paused zero cursor");
                }
                finally{descriptor.RemoveValueChanged(OtherWorkspace,observe);}
            }
            finally{settings.NativeDefaultEditorMode=savedMode;settings.NativeDefaultExportAction=savedExport;}
            await ChangeModeAsync("Advanced");Assert(mode=="Advanced","Advanced shares selection");
            await Task.Delay(250,token);await ResizeContinuity("Advanced");
            await Task.Delay(300,token);UpdateLayout();
            Assert(FindVisual<SplitGrip>(watch!,"TimelineDivider") is {IsVisible:true,ActualWidth:>0,ActualHeight:>0},"Timeline divider is attached and realized");
            Assert(FindVisual<Button>(Root,"ModeAdvanced") is {IsVisible:true,IsEnabled:true},"Persistent mode selector realized");
            var modeControl=FindVisual<Button>(Root,"ModeAdvanced")!;
            Assert(ReferenceEquals(modeControl.Style,FindResource("EdSegCommandFlat"))&&modeControl.OverridesDefaultStyle,"Mode selector resolves compiled native style");
            var divider=FindVisual<SplitGrip>(watch!,"TimelineDivider")!;
            Assert(ReferenceEquals(divider.Style,FindResource("EdSplitRows"))&&divider.OverridesDefaultStyle,"Timeline divider resolves compiled native style");await Wait(()=>edit.WaveCount==info!.Tracks.Length,"Actual waveform for every audio stem",45);Measure("advanced-assets-ready");UpdateLayout();
            var solo=FindVisual<System.Windows.Controls.Primitives.ToggleButton>(OtherWorkspace,"LaneSolo"+info.Tracks[0].Index);
            Assert(solo is {IsVisible:true},"Advanced lane solo is exposed");
            solo!.IsChecked=true;
            Assert(edit.PreviewSelection.Tracks.Length==1&&edit.PreviewSelection.Tracks[0].Index==info.Tracks[0].Index&&edit.Selection.Tracks.SequenceEqual(beforeTrack),"Solo isolates preview without changing export tracks");
            solo.IsChecked=false;
            Assert(edit.PreviewSelection.Tracks.SequenceEqual(edit.Selection.Tracks),"Solo restores all enabled preview tracks");
            edit.ClearPreview();previewEdits=false;ApplyEditPreview();
            // P0 scrubbing on actual decoded media: intermediate restart-coalesced decoder seeks, exact final seek,
            // stale-sample suppression after release. Decoded positions are mpv time-pos samples after seeks.
            {
                double clipLength=playback!.DurationSeconds!.Value;
                async Task ScrubCase(string label,double[] path,int stepMs,double final,double tolerance,bool playing=false)
                {
                    if(playing){RunCommand(PlaybackAction.Play);await Task.Delay(300,token);}
                    scrubTrace.Clear();scrubTrace.Enabled=true;var frames=new List<double>();
                    void Frame(object? s,EventArgs a)=>frames.Add(scrubTrace.Now);
                    CompositionTarget.Rendering+=Frame;
                    double start=scrubTrace.Now,released=0;
                    try
                    {
                        foreach(var t in path){OnScrub(t,false);await Task.Delay(stepMs,token);}
                        released=scrubTrace.Now;OnScrub(final,true);
                        // During a playing scrub the transport resumes as soon as the exact decoded frame
                        // settles. Sampling live time-pos after a dispatcher delay can miss that frame.
                        // Require the actual authoritative completion event, never merely a cleared target.
                        await Wait(()=>settleTarget==null&&scrubTrace.Events.Any(e=>e.Ms>=released&&e.Kind=="final-settled"&&Math.Abs(e.Value-final)<=tolerance),label+": decoded position settles at the final target",12);
                        await Task.Delay(450,token);
                    }
                    catch{records.Add(new{stage="scrub-failure",label,final,tolerance,released,position=latestNativePosition,pending=settleTarget,paused=playback?.Paused,events=scrubTrace.Events.Select(e=>new{ms=e.Ms-start,k=e.Kind,v=e.Value}).ToArray()});throw;}
                    finally{CompositionTarget.Rendering-=Frame;scrubTrace.Enabled=false;}
                    var ev=scrubTrace.Events.ToArray();
                    var issues=ev.Where(e=>e.Kind=="issue").ToArray();var samples=ev.Where(e=>e.Kind=="sample").ToArray();
                    // Decoded-frame response: issue -> decoder restart (mpv's time-pos reports the target while still seeking).
                    var latencies=new List<double>();int followed=0,stalled=0;
                    for(int k=0;k<issues.Length;k++)
                    {
                        double until=k+1<issues.Length?issues[k+1].Ms:released;var issue=issues[k];
                        var done=ev.FirstOrDefault(e=>e.Kind=="restart"&&e.Ms>=issue.Ms&&e.Ms<=until+1);
                        if(done.Kind!=null){followed++;latencies.Add(done.Ms-issue.Ms);}else stalled++;
                    }
                    var finalDone=ev.FirstOrDefault(e=>e.Kind=="restart"&&e.Ms>=released);
                    var during=samples.Where(s=>s.Ms<=released).Select(s=>s.Ms).ToArray();
                    double worstDecodedGap=during.Length>1?during.Zip(during.Skip(1),(a,b)=>b-a).Max():0;
                    var afterFinal=ev.Where(e=>e.Ms>released&&e.Kind=="accept").ToArray();
                    // Paused: every accepted sample is the final target. Playing: playback resumes from the target, so
                    // the first accepted sample is the target and none is earlier than it (no stale pre-scrub frame).
                    bool noStaleJump=playing
                        ?afterFinal.Length>0&&Math.Abs(afterFinal[0].Value-final)<=tolerance&&afterFinal.All(e=>e.Value>=final-tolerance)
                        :afterFinal.All(e=>Math.Abs(e.Value-final)<=tolerance);
                    var frameGaps=frames.Count>1?frames.Zip(frames.Skip(1),(a,b)=>b-a).ToArray():[];
                    latencies.Sort();
                    records.Add(new{scrub=label,targets=path.Length,issued=issues.Length,restarts=ev.Count(e=>e.Kind=="restart"),settledPolls=ev.Count(e=>e.Kind=="settled-poll"),stalledReissues=stalled,finalDecodeMs=finalDone.Kind!=null?finalDone.Ms-released:-1,decodedSamples=samples.Length,
                        followed,medianDecodeMs=latencies.Count>0?latencies[latencies.Count/2]:-1,worstDecodeMs=latencies.Count>0?latencies[^1]:-1,
                        worstDecodedGapMs=worstDecodedGap,staleSuppressed=ev.Count(e=>e.Kind=="stale"),acceptedAfterRelease=afterFinal.Length,noStaleJump,
                        finalTarget=final,finalDecoded=latestNativePosition,uiFrames=frames.Count,worstUiFrameGapMs=frameGaps.Length>0?frameGaps.Max():0,
                        durationMs=released-start,events=ev.Select(e=>new{ms=Math.Round(e.Ms-start,1),k=e.Kind,v=Math.Round(e.Value,4)})});
                    Assert(issues.Length>0&&issues.Length<=path.Length,label+": intermediate seeks issued and coalesced");
                    Assert(followed>0,label+": decoded video followed the scrub before release");
                    Assert(noStaleJump,label+": no stale decoded position after release");
                    Assert(!ev.Any(e=>e.Kind=="settle-timeout"),label+": no final settlement timeout");
                    if(!playing)Assert(latestNativePosition is double held&&Math.Abs(held-final)<=tolerance,label+": paused decoder remains at final target");
                    if(playing)
                    {
                        await Wait(()=>playback is {Paused:false},label+": playback resumes after scrub",5);
                        await Task.Delay(500,token);UpdatePlayback();
                        Assert(latestNativePosition is double moved&&moved>final+.1,label+": playback continues from the scrub target");
                        RunCommand(PlaybackAction.Pause);await Task.Delay(200,token);
                    }
                }
                double[] Sweep(double a,double b,int n)=>Enumerable.Range(1,n).Select(i=>a+(b-a)*i/n).ToArray();
                await ScrubCase("sweep-to-zero",Sweep(2.5,0,40),16,0,.04);
                Assert(playback?.PositionSeconds is double zero&&zero<.04,"Scrub to zero settles at the first frame");
                await ScrubCase("end-boundary",Sweep(clipLength-2,clipLength,30),25,clipLength,.12);
                await ScrubCase("rapid-reversals",Sweep(1,3,12).Concat(Sweep(3,.5,12)).Concat(Sweep(.5,3.5,12)).Concat(Sweep(3.5,1.5,12)).ToArray(),12,1.5,.05);
                Assert(edit.SetRange(0,.5,1.5),"Multi-range fixture first part");
                FindVisual<Button>(OtherWorkspace,"AddRange")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(edit.SetRange(1,2.5,3.5)&&edit.Selection.Ranges.Length==2,"Multi-range fixture second part");
                await ScrubCase("multi-range-gap",Sweep(1,3,30),16,3,.05);
                Assert(edit.SelectedPart==1,"Second range stays selected");
                  Assert(edit.SetRange(1,2.5,clipLength),"Final part reaches recording end");
                  OnScrub(2,true);await Wait(()=>settleTarget==null&&playback?.PositionSeconds is double gap&&Math.Abs(gap-2)<.08,"Playhead settles in internal gap");
                  var beforeGap=edit.Selection.Ranges.ToArray();
                  FindVisual<Button>(OtherWorkspace,"AddRange")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                  Assert(edit.Selection.Ranges.Length==3&&edit.SelectedPart==2&&edit.Selection.Ranges[0]==beforeGap[0]&&edit.Selection.Ranges[1]==beforeGap[1],"Actual Add Part appends without moving existing parts");
                  Assert(edit.Parts.Validate(clipLength)==null&&edit.Selection.Ranges[2].End>beforeGap[1].Start&&edit.Selection.Ranges[2].Start<beforeGap[1].End,"Added part overlaps independently and remains export-valid");
                  var afterGap=edit.Selection.Ranges.ToArray();edit.Undo();Assert(edit.Selection.Ranges.SequenceEqual(beforeGap),"Undo restores previous parts");
                  edit.Redo();Assert(edit.Selection.Ranges.SequenceEqual(afterGap),"Redo restores inserted part");
                edit.ResetEdits();Assert(edit.Selection.Ranges.Length==1,"Ranges reset after scrub verification");
                await ScrubCase("while-playing",Sweep(1,2,20),16,2,.08,playing:true);
                OnScrub(0,true);await Wait(()=>settleTarget==null&&playback is {PositionSeconds:double back}&&back<.04,"Returned to zero after scrub verification");
            }
            Assert(watch!.EditSlot.ActualWidth>watch.VideoSlot.ActualWidth+80,"Advanced timeline spans preview and inspector");
            Assert(NativeEditView.TryAspect("4:3",out double ratio)&&Math.Abs(ratio-4d/3)<.001&&!NativeEditView.TryAspect("0:0",out _)&&!NativeEditView.TryAspect("NaN:1",out _),"Custom aspect parsing rejects invalid input");
            var exportTab=FindVisual<RadioButton>(OtherWorkspace,"InspectorTabExport");Assert(exportTab!=null,"Advanced export inspector tab");exportTab!.IsChecked=true;UpdateLayout();
            FindVisual<Button>(OtherWorkspace,"ExportOptions")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
            Assert(FindVisual<RadioButton>(OtherWorkspace,"ExportFormatMP4") is {IsVisible:true},"Actual output format control in export inspector");
            Render("advanced-export-chrome");
            FindVisual<RadioButton>(OtherWorkspace,"InspectorTabClip")!.IsChecked=true;UpdateLayout();Render("advanced-chrome");await ChangeModeAsync("Quick Edit");await ChangeModeAsync("Advanced");Assert(edit.WaveCount==info!.Tracks.Length,"Waveforms retained across mode switch");
            FindVisual<RadioButton>(OtherWorkspace,"InspectorTabExport")!.IsChecked=true;
            // Canonical configurations: 1440x900, 1272x792, 1100x760, 900x700 Dark; 1440x900 Light and Onyx.
            double qualWidth=Width,qualHeight=Height;string qualTheme=theme;
            foreach(var (w,h,t) in new[]{(1440,900,"Dark"),(1272,792,"Dark"),(1100,760,"Dark"),(900,700,"Dark"),(1440,900,"Light"),(1440,900,"Onyx")})
            {
                if(theme!=t)SetTheme(t);Width=w;Height=h;await Task.Delay(450,token);UpdateLayout();
                foreach(var m in new[]{"Watch","Quick Edit","Advanced"})
                {
                    await QualifyModeTransition(m);
                    string tag=$"{t.ToLowerInvariant()}-{w}-{(m=="Quick Edit"?"quick":m.ToLowerInvariant())}";Render("config-"+tag);Geometry(tag);
                }
            }
            if(theme!=qualTheme)SetTheme(qualTheme);Width=qualWidth;Height=qualHeight;await Task.Delay(350,token);UpdateLayout();await ChangeModeAsync("Advanced");
            if(shared!=null)
            {
                await OpenClipAsync(shared,"Quick Edit");await Wait(()=>Ready,"Shared native ready");Assert(info!=null&&edit!=null,"Shared editor metadata");Measure("shared-edit");
                Assert(edit!.SetRange(0,0,Math.Min(2,info!.Duration)),"Shared part range set");
                var selection=edit.Selection;
                var draft=await session.Drafts.SaveAsync(shared.Id,selection,draftRevision,0,token);draftRevision=draft.Revision;
                var read=await session.Drafts.ReadAsync(shared.Id,token,native:true);Assert(read.Selection?.Ranges.Single().End==selection.Ranges.Single().End,"Actual shared SQLite draft roundtrip");
                var job=await session.Editor.SubmitAsync(shared.Id,selection,token);Assert(!string.IsNullOrWhiteSpace(job.Id),"Actual export queued");
                await Wait(()=>session.Editor.Snapshot().Any(j=>j.Id==job.Id&&j.State is "completed" or "failed" or "cancelled"),"Export terminal",80);
                var result=session.Editor.Snapshot().Single(j=>j.Id==job.Id);records.Add(new{job=result});Assert(result.State=="completed","Actual shared export completed");
            }
            else throw new InvalidOperationException("Shared fixture not indexed");
            Assert(await LeaveMediaAsync(),"Media leave completed");page="Clips";SetRail(false);OtherWorkspace.Content=null;OtherWorkspace.Visibility=Visibility.Collapsed;GalleryList.Visibility=Visibility.Visible;ApplyViewport();await RefreshAsync(true);Assert(total==9,"Export indexed: nine clips");Measure("gallery-after-media");Assert(player==null&&surface==null,"Player and HWND released");
            await Wait(()=>!loading&&libraryReady&&recoveryReady,"Library and recovery ready");
            string Hash(string path)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
            Directory.CreateDirectory(AppProfile.TempDirectory);
            var input=Path.Combine(AppProfile.TempDirectory,"native-import-"+Guid.NewGuid().ToString("N")+".mp4");
            File.Copy(Path.Combine(AppSettings.Current.ClipsFolder,"fixture-a.mp4"),input,false);
            var originalHash=Hash(input);var prior=MediaJobs.Current.Snapshot().Select(j=>j.Id).ToHashSet();
            Assert(await session.CreateImporter(_=>Task.FromResult<string?>(input)).SubmitAsync(token),"Verified import queued");
            await Wait(()=>MediaJobs.Current.Snapshot().Any(j=>!prior.Contains(j.Id)&&j.Import&&!j.Active),"Import terminal",80);
            var imported=MediaJobs.Current.Snapshot().Single(j=>!prior.Contains(j.Id)&&j.Import);
            records.Add(new{imported});Assert(imported.State==MediaJobState.Completed&&imported.Output!=null,"Actual import completed");
            string output=imported.Output!;Assert(Hash(output)==originalHash&&Hash(input)==originalHash,"Import byte identity and source preservation");
            await RefreshAsync(true);await Wait(()=>!loading&&total==10,"Imported clip indexed");
            ClipDto? importedClip=null;
            foreach(var c in clips){var (source,_)=await session.Library.ResolveEditAsync(c.Id,token);if(string.Equals(source.Path,output,StringComparison.OrdinalIgnoreCase)){importedClip=c;break;}}
            Assert(importedClip!=null,"Imported clip resolved by actual path");
            var current=await session.Annotations.ReadAsync(importedClip!.Id,token);
            var saved=await session.SaveAnnotationAsync(importedClip.Id,current with{Title="Qualification import",Game="Qualification",Tags=["verified"],Favorite=true,Bookmarks=[new WebBookmark(null,.1,"Check")]},token);
            var reread=await session.Annotations.ReadAsync(importedClip.Id,token);
            Assert(reread.Revision==saved.Revision&&reread.Title=="Qualification import"&&reread.Favorite&&reread.Tags.Contains("verified")&&reread.Bookmarks.Length==1,"Actual indexed annotation roundtrip");
            bool conflict=false;try{await session.SaveAnnotationAsync(importedClip.Id,current,token);}catch(BridgeException){conflict=true;}Assert(conflict,"Stale annotation revision rejected");
            await RefreshAsync(true);await Wait(()=>!loading,"Gallery refreshed after annotation");
            importedClip=clips.Single(c=>c.Title=="Qualification import");
            await OpenClipAsync(importedClip,"Quick Edit");await Wait(()=>Ready&&edit!=null,"Imported native edit ready");
            var bookmarkTime=Math.Min(.375,info!.Duration/2);
            await AddTimelineBookmarkAsync(importedClip,bookmarkTime);
            var timelineMarks=await session.Annotations.ReadAsync(importedClip.Id,token);
            Assert(timelineMarks.Bookmarks.Any(b=>b.Seconds==bookmarkTime&&b.Label=="Bookmark"),"Timeline bookmark persisted at exact clicked source time");
            Assert(edit!.Timeline.Bookmarks.Any(b=>b.Seconds==bookmarkTime),"Timeline marker updated from saved annotation");
            await AddTimelineBookmarkAsync(importedClip,bookmarkTime);
            var duplicateMarks=await session.Annotations.ReadAsync(importedClip.Id,token);
            Assert(duplicateMarks.Revision==timelineMarks.Revision&&duplicateMarks.Bookmarks.Length==timelineMarks.Bookmarks.Length,"Duplicate timeline bookmark rejected without revision change");
            // Independently compare mpv's actual decoded pixels with a first-frame
            // FFmpeg source crop (and the later export), not just the vf string.
            // The source is the verified imported synthetic fixture.
            byte[] Pixels(string path,EditCrop region)
            {
                using var stream=File.OpenRead(path);
                var bitmap=BitmapFrame.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                Assert(bitmap.PixelWidth==region.W&&bitmap.PixelHeight==region.H,"Exact decoded crop image size "+Path.GetFileName(path));
                var rgb=new FormatConvertedBitmap(bitmap,PixelFormats.Bgr24,null,0);
                var pixels=new byte[checked(region.W*region.H*3)];rgb.CopyPixels(pixels,region.W*3,0);return pixels;
            }
            double Difference(byte[] a,byte[] b)
            {
                Assert(a.Length==b.Length,"Comparable decoded pixel lengths");
                long total=0;for(int i=0;i<a.Length;i++)total+=Math.Abs((int)a[i]-b[i]);
                return (double)total/a.Length;
            }
            async Task<string> ReferenceFrame(string name,string sourcePath,EditCrop? region)
            {
                var dest=Path.Combine(folder,name+".png");
                var args=new List<string>{"-hide_banner","-nostdin","-n","-v","error","-i",sourcePath,"-map","0:v:0","-frames:v","1"};
                if(region is {} r)args.AddRange(["-vf",$"crop={r.W}:{r.H}:{r.X}:{r.Y}"]);
                args.AddRange(["-threads","1",dest]);
                var result=await Proc.RunAsync(Deps.FFmpeg!,args,token);
                Assert(result.ExitCode==0&&File.Exists(dest),"Independent FFmpeg first-frame decode "+name);return dest;
            }
            async Task<byte[]> ProveCrop(string name,EditCrop region)
            {
                Assert(player!.TryReadSettledPosition(importedClip.Id,out double pos)&&Math.Abs(pos)<.04&&playback?.Paused==true,"Paused crop frame at source start "+name);
                Assert(player.SaveQualificationVideoFrame(name),"mpv decoded video frame "+name);
                var actual=Pixels(Path.Combine(folder,name+".png"),region);
                var expected=Pixels(await ReferenceFrame(name+"-reference",input,region),region);
                var wrong=Pixels(await ReferenceFrame(name+"-wrong-origin",input,region with{X=0,Y=0}),region);
                double error=Difference(actual,expected),wrongError=Difference(actual,wrong);
                records.Add(new{stage="crop-pixels",name,region,error,wrongError,decoder=player.NativeCropDiagnostic(),
                    sourceSha256=Hash(input),frameSha256=Hash(Path.Combine(folder,name+".png")),referenceSha256=Hash(Path.Combine(folder,name+"-reference.png")),negativeSha256=Hash(Path.Combine(folder,name+"-wrong-origin.png"))});
                Assert(error<=12&&wrongError>error+5,"Decoded crop agrees with source coordinates and discriminates wrong origin "+name);
                return actual;
            }
            // Opening an editor now honors the saved autoplay preference. The
            // first-frame comparison requires an explicit paused zero cursor.
            RunCommand(PlaybackAction.Pause);OnScrub(0,true);
            await Wait(()=>settleTarget==null&&playback?.Paused==true&&player!.TryReadSettledPosition(importedClip.Id,out double at)&&Math.Abs(at)<.04,
                "Crop qualification establishes paused first frame");
            Assert(edit!.SetRange(0,0,Math.Min(2,info!.Duration)),"Precision range set");
            var crop=new EditCrop(0,0,Math.Max(2,info.Width/4*2),Math.Max(2,info.Height/4*2));
            Assert(edit.SetCrop(crop),"Native editor authoritative crop set");
            StartVideoCrop();await Wait(()=>videoCropOverlayShown&&videoCropGeometry!=null,"Quick live source crop overlay admitted by mpv");
            var cg=videoCropGeometry!.Value;var center=cg.FromSource(crop.W/2d,crop.H/2d,info.Width,info.Height);
            var moved=cg.FromSource(crop.W/2d+info.Width/8d,crop.H/2d+info.Height/8d,info.Width,info.Height);
            Assert(BeginVideoCropDrag(center.X,center.Y),"Quick live crop handle hit");
            MoveVideoCropDrag(moved.X,moved.Y);EndVideoCropDrag(true);
            var movedCrop=edit.Selection.Crop;Assert(movedCrop!=null&&movedCrop.X>0&&movedCrop.Y>0&&movedCrop.W==crop.W&&movedCrop.H==crop.H,"Quick source-coordinate crop move committed");
            FinishVideoCrop();
            try{await Wait(()=>player?.VideoOutputSize()==(crop.W,crop.H),"Quick decoder presents cropped output");}
            catch{records.Add(new{stage="quick-crop-failure",previewEdits,editorPreview=edit.PreviewingEdits,expected=crop,selected=edit.Selection.Crop,decoder=player?.NativeCropDiagnostic()});throw;}
            await ProveCrop("quick-crop",movedCrop!);
            edit.Undo();Assert(edit.Selection.Crop==crop,"Live crop gesture undo");
            edit.Redo();Assert(edit.Selection.Crop==movedCrop,"Live crop gesture redo");
            crop=movedCrop!;
            await ChangeModeAsync("Advanced");Assert(edit.Selection.Crop==crop,"Shared crop across mode transition");
            StartVideoCrop();await Wait(()=>videoCropOverlayShown&&videoCropGeometry!=null,"Advanced live source crop overlay admitted by mpv");
            cg=videoCropGeometry!.Value;var corner=cg.FromSource(crop.X+crop.W,crop.Y+crop.H,info.Width,info.Height);
            var smaller=cg.FromSource(crop.X+crop.W*.75,crop.Y+crop.H*.75,info.Width,info.Height);
            ToggleVideoCropLock();Assert(BeginVideoCropDrag(corner.X,corner.Y),"Advanced live corner hit");
            MoveVideoCropDrag(smaller.X,smaller.Y);EndVideoCropDrag(true);
            var resized=edit.Selection.Crop;Assert(resized!=null&&resized.W<crop.W&&resized.H<crop.H&&Math.Abs((double)resized.W/resized.H-(double)crop.W/crop.H)<.05,"Advanced locked crop resize");
            FinishVideoCrop();crop=resized!;
            await Wait(()=>player?.VideoOutputSize()==(crop.W,crop.H),"Advanced decoder crop matches committed dimensions");
            var previewPixels=await ProveCrop("advanced-crop",crop);
            Assert(await SaveDraftAsync(),"Live crop draft saved");
            var liveDraft=await session.Drafts.ReadAsync(importedClip.Id,token,native:true);
            Assert(liveDraft.Selection?.Crop==crop,"Live crop SQLite readback matches output");
            FindVisual<RadioButton>(OtherWorkspace,"InspectorTabCrop")!.IsChecked=true;UpdateLayout();
            Assert(FindVisual<Button>(OtherWorkspace,"AdvancedVideoCrop") is {IsVisible:true},"Direct video crop action in Advanced inspector");
            Assert(FindVisual<NativeCropEditor>(OtherWorkspace,"NativeCropEditor")==null,"Advanced crop has no miniature preview");
            Render("advanced-crop-selection");
            var replacement=await SubmitReplacementAsync();Assert(replacement!=null,"Native replacement queued after releasing player");
            await Wait(()=>session.Editor.Snapshot().Any(j=>j.Id==replacement!.Id&&j.State is "completed" or "failed" or "cancelled"),"Replacement terminal",80);
            var replaced=session.Editor.Snapshot().Single(j=>j.Id==replacement!.Id);records.Add(new{replaced});Assert(replaced.State=="completed","Actual replacement completed");
            Assert(Hash(output)!=originalHash,"Replacement changed media bytes");
            var rendered=await MediaInfo.ProbeAsync(output,token,localOnly:true);
            Assert(rendered.Video is {} v&&v.Width==crop.W&&v.Height==crop.H,"Actual cropped output dimensions");
            var exportedPixels=Pixels(await ReferenceFrame("exported-crop",output,null),crop);
            var referencePixels=Pixels(Path.Combine(folder,"advanced-crop-reference.png"),crop);
            double exportError=Difference(exportedPixels,referencePixels),previewError=Difference(exportedPixels,previewPixels);
            string exportEvidence=Path.Combine(folder,"exported-crop.mp4");
            File.Copy(output,exportEvidence,false);
            Assert(Hash(exportEvidence)==Hash(output),"Actual cropped export evidence bytes pinned before undo");
            records.Add(new{cropWidth=crop.W,cropHeight=crop.H,exportError,previewError,exportSha256=Hash(exportEvidence),exportFile=Path.GetFileName(exportEvidence),exportFrameSha256=Hash(Path.Combine(folder,"exported-crop.png")),originalSha256=originalHash});
            Assert(exportError<=12&&previewError<=12,"Actual exported first frame agrees with independent source crop and native decoder");
            var receipt=(await session.RetainedAsync(token)).Single(r=>r.CanUndo);
            Assert(receipt.RetainedBytes>0,"Verified original retained");
            var jobsPage=page;var jobsPriorWorkspace=OtherWorkspace.Content;var jobsOverlay=ShowNativeWorkspaceAsync("Jobs");UpdateLayout();
            Assert(page==jobsPage&&ReferenceEquals(OtherWorkspace.Content,jobsPriorWorkspace)&&modalDepth==1&&FindVisual<Border>(Root,"InWindowDialog")!=null,"Jobs is a centered overlay retaining the current workspace");
            Assert(FindVisual<TabControl>(Root,"JobsTabs")!=null,"Actual Jobs tab realized");
            await Wait(()=>HasText(FindVisual<Border>(Root,"InWindowDialog")!,replaced.Name),"Actual completed replacement visible in Jobs");
            FindVisual<TabControl>(Root,"JobsTabs")!.SelectedIndex=1;UpdateLayout();
            await Wait(()=>FindVisual<Button>(Root,"UndoReplacement"+receipt.Id)!=null,"Actual retained receipt and Undo action visible");
            Render("jobs-recovery-chrome");
            Assert(activeOverlay!.RequestDismiss(false),"Jobs dismissal accepted");await jobsOverlay;
            Assert(modalDepth==0&&page==jobsPage&&ReferenceEquals(OtherWorkspace.Content,jobsPriorWorkspace),"Jobs closes without navigating");
            await ReturnToLibraryAsync();
            var undo=await session.UndoReplacementAsync(receipt.Id,token);
            await Wait(()=>session.Editor.Snapshot().Any(j=>j.Id==undo.Id&&j.State is "completed" or "failed" or "cancelled"),"Undo terminal",80);
            var undone=session.Editor.Snapshot().Single(j=>j.Id==undo.Id);records.Add(new{undone,raw=MediaJobs.Current.Snapshot().Single(j=>j.Id.ToString("N")==undo.Id)});Assert(undone.State=="completed","Actual undo completed");
            Assert(Hash(output)==originalHash&&Hash(input)==originalHash,"Undo restored exact original bytes");
            records.Add(new{stage="crop-undo-identity",originalSha256=originalHash,restoredSha256=Hash(output),sourceSha256=Hash(input),retainedExportSha256=Hash(exportEvidence)});
            var retained=(await session.RetainedAsync(token)).Single(r=>r.Id==receipt.Id);Assert(retained.State=="restored"&&!retained.CanUndo&&retained.RetainedBytes>0,"Restored index and retained edited version");
            await RefreshAsync(true);await Wait(()=>!loading&&total==10,"Restored library count");
            var importedAfter=clips.Single(c=>c.Title=="Qualification import");
            var collection=await session.CreateCollectionAsync("Qualification folder",token);
            Assert((await session.CollectionsAsync(token)).Any(c=>c.Id==collection.Id),"Empty collection created by ID");
            Assert(await session.AssignCollectionAsync([importedAfter.Id],collection.Id,token)==1,"Actual collection membership assigned");
            var folderPage=await session.PageAsync(0,"",true,false,"folder",collection.Id.ToString("D"),token);
            Assert(folderPage.Total==1&&folderPage.Items[0].Title=="Qualification import","Collection ID filter resolves assigned clip");
            await session.RenameCollectionAsync(collection,"Qualification renamed",token);
            var renamed=(await session.CollectionsAsync(token)).Single(c=>c.Id==collection.Id);
            Assert(renamed.Name=="Qualification renamed","Collection rename preserves identity");
            Assert(await session.ApplyTagAsync([folderPage.Items[0].Id],"bulk-check",true,token)==1,"Atomic bulk tag applied");
            var tagged=await session.Annotations.ReadAsync(folderPage.Items[0].Id,token);
            Assert(tagged.Tags.Contains("bulk-check")&&tagged.Tags.Contains("verified"),"Bulk tag preserves existing tags");
            await session.DeleteCollectionAsync(renamed,token);
            Assert(!(await session.CollectionsAsync(token)).Any(c=>c.Id==collection.Id)&&Hash(output)==originalHash,"Collection removal preserves recording bytes");
            await RefreshAsync(true);await Wait(()=>!loading&&total==10,"Library remains intact after organization changes");
            Measure("gallery-after-import-replace-undo");Render("gallery-after-operations");
            var keysPage=page;var keysPriorWorkspace=OtherWorkspace.Content;var keysOverlay=ShowNativeWorkspaceAsync("Keys");UpdateLayout();
            var keysDialog=FindVisual<Border>(Root,"InWindowDialog");
            Assert(page==keysPage&&ReferenceEquals(OtherWorkspace.Content,keysPriorWorkspace)&&modalDepth==1&&keysDialog!=null,"Keys is a centered overlay retaining the current workspace");
            var keySearch=FindVisual<TextBox>(keysDialog!,"KeysSearch");Assert(keySearch!=null,"Searchable Keys overlay");
            keySearch!.Text="__no_shortcut_match__";UpdateLayout();Assert(HasText(keysDialog!,"No shortcuts match"),"Keys search empty state");
            keySearch.Text="frame";UpdateLayout();Assert(HasText(keysDialog!,"Step one frame")&&!HasText(keysDialog!,"Rename selected clip"),"Keys search matches actual guide");keySearch.Text="";Render("keys-chrome");
            Assert(activeOverlay!.RequestDismiss(true),"Read-only Keys accepts safe outside dismissal");await keysOverlay;
            Assert(modalDepth==0&&page==keysPage&&ReferenceEquals(OtherWorkspace.Content,keysPriorWorkspace),"Keys closes without navigating");
            await ShowNativeWorkspaceAsync("Settings");Assert(OtherWorkspace.Content is NativeSettingsView,"Real native Settings workspace");
            Render("settings-chrome");
            System.Windows.Controls.RadioButton? Radio(DependencyObject element,string id)
            {
                if(element is System.Windows.Controls.RadioButton b&&System.Windows.Automation.AutomationProperties.GetAutomationId(b)==id)return b;
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(element);i++)if(Radio(VisualTreeHelper.GetChild(element,i),id) is {} found)return found;
                return null;
            }
            UpdateLayout();Assert(Radio(OtherWorkspace,"SettingsCategory:recording")?.IsChecked==true,"Settings defaults to Recording");
            Radio(OtherWorkspace,"SettingsCategory:capture")!.IsChecked=true;UpdateLayout();
            var backend=FindVisual<ComboBox>(OtherWorkspace,"Capturemethod");Assert(backend is {IsEnabled:true},"Real capture method preference available");
            var oldBackend=AppSettings.Current.CaptureBackend;var oldBackendIndex=backend!.SelectedIndex;
            backend.SelectedIndex=oldBackendIndex==1?0:1;Assert(AppSettings.Current.CaptureBackend!=oldBackend,"Capture method changes real session setting");
            backend.SelectedIndex=oldBackendIndex;Assert(AppSettings.Current.CaptureBackend==oldBackend&&!AppSettings.Current.RecordingEnabled,"Capture method restored and recording off");
            Radio(OtherWorkspace,"SettingsCategory:quality")!.IsChecked=true;
            var oldFps=AppSettings.Current.RecordFps;int fps=oldFps==60?30:60;
            UpdateLayout();var fpsButton=Radio(OtherWorkspace,"Framerate:"+fps);
            Assert(fpsButton!=null,"Actual frame rate choice realized");fpsButton!.IsChecked=true;
            Assert(AppSettings.Current.RecordFps==fps,"Frame rate callback changed real preview setting");
            Radio(OtherWorkspace,"Framerate:"+oldFps)!.IsChecked=true;Assert(AppSettings.Current.RecordFps==oldFps,"Frame rate restored");
            Radio(OtherWorkspace,"SettingsCategory:hotkeys")!.IsChecked=true;UpdateLayout();
            var saveKey=RecordingHotkeys.Read(AppSettings.Current,RecordingCommand.SaveClip);
            var clearKey=FindVisual<Button>(OtherWorkspace,"HotkeyClear:SaveClip");
            Assert(clearKey!=null,"Editable recording hotkey row exposed");
            clearKey!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(RecordingHotkeys.Read(AppSettings.Current,RecordingCommand.SaveClip).IsEmpty,"Clear changes typed session hotkey");
            FindVisual<Button>(OtherWorkspace,"HotkeyReset:SaveClip")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(RecordingHotkeys.Read(AppSettings.Current,RecordingCommand.SaveClip)==RecordingHotkeys.Default(RecordingCommand.SaveClip),"Reset uses actual recording default");
            RecordingHotkeys.Write(AppSettings.Current,RecordingCommand.SaveClip,saveKey);
            Render("settings-hotkeys-chrome");
            Radio(OtherWorkspace,"SettingsCategory:storage")!.IsChecked=true;UpdateLayout();
            var storageButton=FindVisual<Button>(OtherWorkspace,"MeasureStorage");
            Assert(storageButton!=null,"Real storage measurement action exposed");
            string StorageText(string id)=>FindVisual<TextBlock>(OtherWorkspace,id)?.Text??"";
            // Storage now starts an actual measurement on entry. Wait for
            // that operation before issuing an explicit refresh; never infer
            // completion from an obsolete summary label or a mounted control.
            await Wait(()=>storageButton!.IsEnabled&&StorageText("StorageUsageResult")=="Measurement up to date.",
                "Automatic storage measurement completes in actual Settings",45);
            storageButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(()=>storageButton.IsEnabled&&StorageText("StorageUsageResult")=="Measurement up to date.",
                "Storage refresh completes in actual Settings",45);
            var usage=await session.StorageUsageAsync(token);
            var indexedPaths=await session.Library.StoragePathsAsync(token);
            var poolPaths=Muninn.Recording.SharedReplayManifest.Pools(AppSettings.Current.ClipsFolder).Where(Directory.Exists)
                .SelectMany(pool=>Directory.EnumerateFiles(pool,"*",SearchOption.AllDirectories)).ToArray();
            // These are synthetic, pinned fixture files. Independently read
            // their lengths and physical identity rather than trusting a sum
            // of the service's category totals (the two sets may overlap).
            (string Identity,long Created,long Bytes) Stamp(string path)
            {
                using var handle=Muninn.Library.LibraryFiles.OpenMedia(path);
                var stamp=Muninn.Library.LibraryFiles.ReadStamp(handle);
                if(stamp.Identity==null)throw new InvalidOperationException("Storage fixture identity unavailable.");
                return(stamp.Identity,stamp.Created,stamp.Bytes);
            }
            var indexedStamps=indexedPaths.Distinct(StringComparer.OrdinalIgnoreCase).Select(Stamp).ToArray();
            var poolStamps=poolPaths.Distinct(StringComparer.OrdinalIgnoreCase).Select(Stamp).ToArray();
            long UniqueLength(IEnumerable<(string Identity,long Created,long Bytes)> stamps)=>
                stamps.DistinctBy(s=>(s.Identity,s.Created)).Sum(s=>s.Bytes);
            Assert(usage.PoolBytes==UniqueLength(poolStamps)&&usage.PoolFiles==poolStamps.Length&&usage.PoolFiles>0&&!usage.Partial,
                "Shared pool exact verified fixture bytes");
            Assert(usage.IndexedBytes==UniqueLength(indexedStamps)&&usage.IndexedFiles==indexedStamps.Length&&usage.IndexedFiles==total,
                "Indexed fixture file count and identity-deduplicated bytes");
            Assert(usage.UniqueBytes==UniqueLength(indexedStamps.Concat(poolStamps)),"Unique indexed and pool fixture totals");
            Assert(usage.RecoveryBytes==(await session.RetainedAsync(token)).Sum(r=>r.RetainedBytes)&&usage.RecoveryBytes>0,"Replacement retention accounted separately");
            foreach(var (id,value) in new[]{("StorageUnique",usage.UniqueBytes),("StorageIndexed",usage.IndexedBytes),
                ("StoragePool",usage.PoolBytes),("StorageRecovery",usage.RecoveryBytes),("StorageTrash",usage.TrashRetainedBytes)})
                Assert(StorageText(id)==Fmt.Size(value),"Actual Settings storage card: "+id);
            Assert(StorageText("StorageIndexed:Detail")== $"{usage.IndexedFiles:N0} files"&&
                StorageText("StoragePool:Detail")== $"{usage.PoolFiles:N0} files","Actual Settings storage file counts");
            Assert(FindVisual<TextBlock>(OtherWorkspace,"StorageUsagePartial") is {Visibility:Visibility.Collapsed},
                "Complete storage fixture has no partial warning");
            records.Add(new{storage=usage});Render("settings-storage-usage");

            Radio(OtherWorkspace,"SettingsCategory:general")!.IsChecked=true;UpdateLayout();
            var openButton=Radio(OtherWorkspace,"Openmode:Advanced");Assert(openButton!=null,"Actual default open mode choice realized");
            openButton!.IsChecked=true;Assert(defaultOpenMode=="Advanced","Default open mode changed");
            Radio(OtherWorkspace,"Openmode:Watch")!.IsChecked=true;
            // Only disposable preview settings; no game execution or capture.
            Assert(NativePreviewGate.Allowed()&&AppSettings.SaveDisabled&&!AppSettings.Current.RecordingEnabled,"Games mutation fixture safety gate");
            Assert(!GameCatalogRuntime.Discovery.IsRunning,"No competing game discovery");
            var gameDir=Path.Combine(AppProfile.TempDirectory,"games-qualification-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(gameDir);
            var gameExe=Path.Combine(gameDir,"FixtureArena.exe");var otherExe=Path.Combine(gameDir,"FixtureOrbit.exe");
            File.Copy(Path.Combine(AppContext.BaseDirectory,"Muninn.exe"),gameExe,false);File.Copy(gameExe,otherExe,false);
            var gameHash=Hash(gameExe);
            var settingsFile=Path.Combine(AppProfile.SettingsDirectory,"settings.json");var settingsHash=Hash(settingsFile);
            var priorGames=AppSettings.Current.Games;
            var gameId=Guid.NewGuid();var otherId=Guid.NewGuid();string gameKey="manual:"+gameId.ToString("N"),otherKey="manual:"+otherId.ToString("N");
            var store=GameProfileStore.ForCurrentProfile();Assert(!File.Exists(store.FilePath),"Disposable profile store initially absent");
            store.Save(new GameProfileDocument{Profiles=System.Collections.Immutable.ImmutableDictionary<string,GameRecordingPolicy>.Empty.Add("fixture-profile",new GameRecordingPolicy{Fps=30})});
            var profileHash=Hash(store.FilePath);
            AppSettings.Current.Games=CatalogClaims.Reconfigure(new GameCatalogSettings{AutoScan=false,DiscoverSteam=false,DiscoverEpic=false,
                Request=new CatalogRequest{ManualEntries=[new(gameId,"Fixture Arena",[gameExe]),new(otherId,"Fixture Orbit",[otherExe])] }});
            string[]? selectedExecutables=null;string? promptName=null,artworkPath=null;bool confirmGameAction=true;
            var inputs=new NativeGameQualificationInputs(_=>selectedExecutables,(_,_,_)=>promptName,
                (_,_,_,_,_)=>confirmGameAction,()=>artworkPath,(_,policy)=>policy with{Fps=60}){ExerciseNativeProfileEditor=true};
            gameActions=new NativeGameActions(this,RefreshGamesAsync,ShowGameClipsAsync,inputs);
            try
            {
                await ShowNativeWorkspaceAsync("Games");Assert(OtherWorkspace.Content is NativeGamesView&&gamesView!=null&&gameActions!=null,"Actual native Games workspace");
                var binding=gameActions!.Bindings;
                CatalogEntry Entry()=>GameCatalogRuntime.Rows(AppSettings.Current.Games!).Single(x=>x.Id==gameKey);
                async Task Command(NativeGameCommandKind kind,string label,string? value=null,string? id=null,bool success=true)
                {
                    var result=await binding.Execute(new(kind,id??gameKey,value));
                    Assert(result.Success==success,label+": "+result.Message);
                }
                Assert(GameCatalogRuntime.Match(gameExe,true).Kind==CatalogMatchKind.Game,"Manual exact executable is eligible");
                await Command(NativeGameCommandKind.ToggleCapture,"Actual catalogue exclusion");
                Assert(Entry().Rules.Inclusion==CatalogInclusion.Exclude&&GameCatalogRuntime.Match(gameExe,true).Kind==CatalogMatchKind.Ignored,"Game exclusion denies exact executable");
                await Command(NativeGameCommandKind.ToggleCapture,"Actual catalogue inclusion");
                Assert(Entry().Rules.Inclusion==CatalogInclusion.Include&&GameCatalogRuntime.Match(gameExe,true).Kind==CatalogMatchKind.Game,"Inclusion restores eligible executable");
                await Command(NativeGameCommandKind.ToggleLauncher,"Actual launcher role",gameExe);
                Assert(GameCatalogRuntime.Match(gameExe,true).Kind==CatalogMatchKind.Launcher,"Launcher role prevents gameplay match");
                await Command(NativeGameCommandKind.ToggleLauncher,"Actual gameplay role restoration",gameExe);
                Assert(GameCatalogRuntime.Match(gameExe,true).Kind==CatalogMatchKind.Game,"Gameplay role restored");
                await Command(NativeGameCommandKind.ToggleBlock,"Actual executable block",gameExe);
                Assert(GameCatalogRuntime.Match(gameExe,true).Kind==CatalogMatchKind.Ignored,"Explicit block takes precedence");
                await Command(NativeGameCommandKind.ToggleCapture,"Excluded while explicitly blocked");
                await Command(NativeGameCommandKind.ToggleCapture,"Reincluded while explicitly blocked");
                Assert(GameCatalogRuntime.Match(gameExe,true).Kind==CatalogMatchKind.Ignored,"Reinclusion does not erase independent block");
                await Command(NativeGameCommandKind.ToggleBlock,"Actual executable unblock",gameExe);
                Assert(GameCatalogRuntime.Match(gameExe,true).Kind==CatalogMatchKind.Game,"Unblock restores exact eligibility");
                await Command(NativeGameCommandKind.ToggleBlock,"Reject executable owned by different game",otherExe,success:false);
                Assert(GameCatalogRuntime.Match(otherExe,true).Kind==CatalogMatchKind.Game,"Unrelated executable unchanged");
                await Command(NativeGameCommandKind.AssignProfile,"Actual profile assignment","fixture-profile");
                Assert(Entry().Rules.ProfileId=="fixture-profile","Profile bound to exact game identity");
                var profileTask=binding.Execute(new(NativeGameCommandKind.EditProfile,gameKey));
                await Wait(()=>activeOverlay!=null&&FindVisual<FrameworkElement>(Root,"GameProfileEditor")!=null,"Actual recording profile overlay");
                UpdateLayout();
                var profileLayer=FindVisual<FrameworkElement>(Root,"InWindowOverlay")!;
                Assert(!Body.IsEnabled&&modalDepth==1,"Profile overlay isolates underlying catalogue");
                var replayField=FindVisual<TextBox>(profileLayer,"ReplaySecondsBox")!;
                replayField.Text="5";
                FindVisual<Button>(profileLayer,"SaveButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(!profileTask.IsCompleted&&FindVisual<TextBlock>(profileLayer,"ErrorText")!.Visibility==Visibility.Visible,"Invalid profile stays open without mutation");
                replayField.Text="";
                FindVisual<ComboBox>(profileLayer,"FpsChoice")!.SelectedItem=60;
                Render("games-profile-overlay");
                FindVisual<Button>(profileLayer,"SaveButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var profileResult=await profileTask;
                Assert(profileResult.Success&&activeOverlay==null&&modalDepth==0&&Body.IsEnabled,"Accepted native profile completes transaction and restores catalogue");
                Assert(gameActions.QualificationProfile("fixture-profile")?.Fps==60,"Profile policy changed through existing validation/store projection");
                var cancelProfile=binding.Execute(new(NativeGameCommandKind.EditProfile,gameKey));
                await Wait(()=>activeOverlay!=null&&FindVisual<FrameworkElement>(Root,"GameProfileEditor")!=null,"Actual recording profile reopened");
                UpdateLayout();var cancelLayer=FindVisual<FrameworkElement>(Root,"InWindowOverlay")!;
                FindVisual<ComboBox>(cancelLayer,"FpsChoice")!.SelectedItem=30;
                Assert(!activeOverlay!.RequestDismiss(true),"Dirty profile rejects outside dismissal");
                FindVisual<Button>(cancelLayer,"CancelButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(!(await cancelProfile).Success&&gameActions.QualificationProfile("fixture-profile")?.Fps==60,"Cancelled native profile preserves accepted policy");
                await Command(NativeGameCommandKind.AssignProfile,"Reject missing profile","nonexistent",success:false);
                await Command(NativeGameCommandKind.AssignProfile,"Reject conflicting shared profile","fixture-profile",otherKey,success:false);
                Assert(GameCatalogRuntime.Rows(AppSettings.Current.Games!).Single(x=>x.Id==otherKey).Rules.ProfileId==null,"Conflicting profile does not mutate other game");
                Assert(Hash(store.FilePath)==profileHash&&Hash(settingsFile)==settingsHash&&Hash(gameExe)==gameHash,"Preview mutations preserve persistent settings, profile and executable bytes");
                artworkPath=gameExe;
                await Command(NativeGameCommandKind.ChooseArtwork,"Actual session artwork override");
                Assert(binding.Details(gameKey)?.HasArtworkOverride==true,"Artwork override bound to game");
                await Command(NativeGameCommandKind.ResetArtwork,"Actual artwork reset");
                Assert(binding.Details(gameKey)?.HasArtworkOverride==false,"Automatic artwork restored");
                Assert(!File.Exists(Path.Combine(AppProfile.SettingsDirectory,"native-game-artwork-v1.json")),"Preview artwork override not persisted");
                var newExe=Path.Combine(gameDir,"FixtureNova.exe");var altExe=Path.Combine(gameDir,"FixtureNovaAlt.exe");
                File.Copy(gameExe,newExe,false);File.Copy(gameExe,altExe,false);
                selectedExecutables=[newExe];promptName="Fixture Nova";
                await Command(NativeGameCommandKind.Add,"Actual manual game addition");
                var added=GameCatalogRuntime.Rows(AppSettings.Current.Games!).Single(e=>e.DisplayName=="Fixture Nova");
                Assert(GameCatalogRuntime.Match(newExe,true).Kind==CatalogMatchKind.Game,"Manual addition becomes eligible");
                selectedExecutables=[altExe];
                await Command(NativeGameCommandKind.Attach,"Actual alternate executable attachment",id:added.Id);
                Assert(GameCatalogRuntime.Match(altExe,true).Entry?.Id==added.Id,"Alternate executable resolves exact owner");
                selectedExecutables=[otherExe];
                await Command(NativeGameCommandKind.Attach,"Duplicate explicit ownership rejected",id:added.Id,success:false);
                promptName="Fixture Nova Renamed";
                await Command(NativeGameCommandKind.Rename,"Actual manual game rename",id:added.Id);
                Assert(GameCatalogRuntime.Rows(AppSettings.Current.Games!).Single(e=>e.Id==added.Id).DisplayName==promptName,"Rename preserves game ID");
                confirmGameAction=false;
                await Command(NativeGameCommandKind.RemoveManual,"Cancelled removal preserves game",id:added.Id,success:false);
                Assert(GameCatalogRuntime.Rows(AppSettings.Current.Games!).Any(e=>e.Id==added.Id),"Cancelled removal unchanged");
                confirmGameAction=true;
                await Command(NativeGameCommandKind.RemoveManual,"Actual manual game removal",id:added.Id);
                Assert(!GameCatalogRuntime.Rows(AppSettings.Current.Games!).Any(e=>e.Id==added.Id)&&Hash(newExe)==gameHash&&Hash(altExe)==gameHash,"Removal preserves executable bytes");
                Assert(Hash(store.FilePath)==profileHash&&Hash(settingsFile)==settingsHash,"All injected-input mutations remain session-only");
                var icon=await binding.Artwork(gameKey,token);
                Assert(icon is BitmapSource {IsFrozen:true},"Actual local executable artwork decoded");
                TControl? Find<TControl>(DependencyObject root,string id)where TControl:FrameworkElement
                {
                    if(root is TControl c&&AutomationProperties.GetAutomationId(c)==id)return c;
                    for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)if(Find<TControl>(VisualTreeHelper.GetChild(root,i),id) is {} found)return found;
                    return null;
                }
                UpdateLayout();var list=Find<ListBox>(OtherWorkspace,"GameList");
                Assert(list?.Items.Count==2,"Actual catalogue rows rendered");
                var providers=Find<ComboBox>(OtherWorkspace,"GameProvider");
                var expectedProviders=binding.Sources().Select(source=>source.Id).Append("Manual").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                Assert(providers?.Items.Count==expectedProviders.Length+1&&expectedProviders.All(provider=>providers.Items.Cast<object>().Any(item=>item.ToString()==$"{provider} ({(provider=="Manual"?2:0)})")),"Actual provider counts include zero-count discovery sources");
                providers!.SelectedItem=providers.Items.Cast<object>().Single(item=>item.ToString()=="Manual (2)");Assert(list!.Items.Count==2,"Actual manual provider filter");
                providers.SelectedItem=providers.Items.Cast<object>().Single(item=>item.ToString()==$"{expectedProviders.First(provider=>provider!="Manual")} (0)");Assert(list.Items.Count==0,"Actual zero-count provider filter");
                providers.SelectedIndex=0;

                list!.SelectedIndex=0;await Task.Delay(500,token);UpdateLayout();Render("games-chrome");
                var search=Find<TextBox>(OtherWorkspace,"GameSearch");Assert(search!=null,"Actual game search realized");
                search!.Text="Orbit";Assert(list.Items.Count==1,"Actual game search filters real catalogue");search.Text="";
                list.SelectedIndex=0;double savedWidth=Width,savedHeight=Height;
                Width=900;Height=760;await Task.Delay(350,token);UpdateLayout();Render("games-narrow-chrome");
                Assert(list.Items.Count==2,"Narrow layout preserves real catalogue");
                Width=savedWidth;Height=savedHeight;await Task.Delay(350,token);
                await Command(NativeGameCommandKind.AssignProfile,"Actual profile unassignment","");
                Assert(Entry().Rules.ProfileId==null,"Profile unassigned");
                // Explicitly associate the disposable imported clip with the verified
                // game identity through the normal scoped-folder mutation.
                var routeFolder=await session.CreateCollectionAsync("Qualification route folder",token,gameKey);
                Assert(await session.AssignGameFolderAsync([importedAfter.Id],routeFolder,true,token)==1,"Associate imported fixture with exact game identity");
                var routePage=await session.PageAsync(0,"",true,false,"game-id",gameKey,token);
                Assert(routePage.Total==1&&routePage.Items.Single().IndexId==importedAfter.IndexId,"Identity query returns exactly the associated fixture");
                await Command(NativeGameCommandKind.ShowClips,"Actual Games-to-library navigation");
                Assert(IsGallery&&filter=="game-id"&&filterValue==gameKey&&Search.Text==""&&total==1&&clips.Single().IndexId==importedAfter.IndexId,"Exact game facet selected rather than text search");
                await session.DeleteCollectionAsync(routeFolder,token);
                Assert(gamesView==null&&!discoverySubscribed,"Game discovery UI detached");
                filter="all";filterValue="";filterLabel="All clips";offset=0;await RefreshAsync(true);
                await Wait(()=>!loading&&total==10,"Full library restored after Games navigation");
            }
            finally{AppSettings.Current.Games=priorGames;gameActions=null;}

            var refs=new List<WeakReference>();
            for(int cycle=0;cycle<3;cycle++)
            {
                var candidate=clips.First(c=>c.Title=="Qualification import");
                await OpenClipAsync(candidate,"Advanced");await Wait(()=>Ready&&edit!=null,"Repeated advanced ready "+cycle);
                await Wait(()=>edit!.WaveCount==info!.Tracks.Length,"Repeated assets ready "+cycle,45);
                refs.Add(new WeakReference(watch!));refs.Add(new WeakReference(edit!));refs.Add(new WeakReference(player!));refs.Add(new WeakReference(surface!));
                Measure("cycle-"+cycle+"-advanced");
                Assert(await LeaveMediaAsync(),"Repeated media release "+cycle);await ReturnToLibraryAsync();
                await Task.Delay(1500,token);Measure("cycle-"+cycle+"-gallery-idle");
            }
            // Diagnostic attribution only, distinct from every normal memory sample.
            records.Add(new{diagnostic="weak-reference-before-forced-gc",alive=refs.Count(x=>x.IsAlive),total=refs.Count});
            GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
            records.Add(new{diagnostic="weak-reference-after-forced-gc",alive=refs.Count(x=>x.IsAlive),total=refs.Count});
            Measure("diagnostic-forced-gc-not-normal-workload");
            var montageClips=new[]{clips.Single(c=>c.Id==shared!.Id),clips.Single(c=>c.Title=="Qualification import")};
            var montageIds=montageClips.Select(c=>c.Id).ToArray();
            selection.Clear();selection.UnionWith(montageIds);BuildSelection();UpdateLayout();
            Assert(FindVisual<Button>(Root,"CombineSelected") is null,"Standalone montage entry hidden pending owner release approval");
            Assert(FindVisual<Button>(Root,"OpenProjects") is {IsEnabled:true},"Projects independently accessible");
            var montageSources=new List<MediaSource>();
            foreach(var id in montageIds)
            {
                var (source,_)=await session.Library.ResolveEditAsync(id,token);
                montageSources.AddRange(MediaProcessing.Sources(source.Path,null));
            }
            var inputHashes=montageSources.Select(x=>x.Path).Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(x=>x,Hash,StringComparer.OrdinalIgnoreCase);
            double expectedDuration=0;
            foreach(var id in montageIds) expectedDuration+=(await session.Editor.InspectAsync(id,token)).Duration;
            bool duplicateRejected=false;
            try{await session.Editor.SubmitMontageAsync([montageIds[0],montageIds[0]],"Duplicate",true,token);}
            catch(ExportException){duplicateRejected=true;}
            Assert(duplicateRejected,"Montage duplicate input rejected");
            var montage=await session.Editor.SubmitMontageAsync(montageIds,"Qualification montage",true,token);
            await Wait(()=>MediaJobs.Current.Snapshot().Any(j=>j.Id.ToString("N")==montage.Id&&!j.Active),"Actual montage terminal",120);
            var montageJob=MediaJobs.Current.Snapshot().Single(j=>j.Id.ToString("N")==montage.Id);records.Add(new{montageJob});
            Assert(montageJob.State==MediaJobState.Completed&&montageJob.Output!=null,"Actual shared and ordinary montage completed");
            var montageInfo=await MediaInfo.ProbeAsync(montageJob.Output!,token,localOnly:true);
            Assert(montageInfo.Video!=null&&Math.Abs(montageInfo.Duration-expectedDuration)<=.5,"Montage output duration and video validated");
            Assert(montageInfo.EditableAudio.Count>1&&montageInfo.PlaybackMix!=null,"Montage playable mix and separate stems");
            Assert(inputHashes.All(x=>Hash(x.Key)==x.Value),"Montage originals and shared sources byte-preserved");
            selection.Clear();await RefreshAsync(true);
            await Wait(()=>clips.Any(c=>c.Title=="Qualification montage"),"Published montage indexed");
            Render("gallery-montage");
            await OpenClipAsync(ordinary,"Advanced");await Wait(()=>Ready&&edit!=null,"Separate outputs source ready");
            Assert(info!.Duration>4,"Separate outputs fixture duration");
            Assert(edit!.SetRange(0,0,1),"First part range set");
            FindVisual<Button>(OtherWorkspace,"AddRange")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(edit.SetRange(1,2,3)&&edit.SeparateOutputs,"Two distinct kept parts in separate output mode");
            var partInputs=(await session.Library.ResolveEditAsync(ordinary.Id,token)).Item1;
            var partHash=Hash(partInputs.Path);var beforeJobs=MediaJobs.Current.Snapshot().Select(j=>j.Id).ToHashSet();
            await QueueExportAsync(false);
            await Wait(()=>MediaJobs.Current.Snapshot().Count(j=>!beforeJobs.Contains(j.Id)&&!j.Active)==2,"Two separate output jobs terminal",100);
            var partJobs=MediaJobs.Current.Snapshot().Where(j=>!beforeJobs.Contains(j.Id)).ToArray();
            Assert(partJobs.Length==2&&partJobs.All(j=>j.State==MediaJobState.Completed&&j.Output!=null)&&partJobs.Select(j=>j.Output).Distinct().Count()==2,"Two distinct completed physical outputs");
            foreach(var job in partJobs){var partInfo=await MediaInfo.ProbeAsync(job.Output!,token,localOnly:true);Assert(partInfo.Video!=null&&Math.Abs(partInfo.Duration-1)<.25,"Separate part actual duration and video");}
            Assert(Hash(partInputs.Path)==partHash,"Separate part original byte-preserved");
            Render("advanced-separate-parts");Assert(await LeaveMediaAsync(),"Separate parts media released");
            // Exercise real decoders at different cadence/timestamp origins, after the fixed seed-count gates.
            Assert(NativePreviewGate.Allowed()&&AppSettings.SaveDisabled&&!AppSettings.Current.RecordingEnabled,"Media diversity fixture safety gate");
            await ReturnToLibraryAsync();
            foreach(var variant in new[]{(Name:"5fps-long-gop",Rate:5,Offset:"0"),(Name:"60fps-offset",Rate:60,Offset:"2.5")})
            {
                string filename="Qualification "+variant.Name+" "+Guid.NewGuid().ToString("N")+".mkv";
                string path=Path.Combine(AppSettings.Current.ClipsFolder,filename);
                string rate=variant.Rate.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var generated=await Proc.RunAsync(Deps.FFmpeg!,["-hide_banner","-nostdin","-n","-v","error","-f","lavfi","-i","testsrc2=size=320x180:rate="+rate,"-f","lavfi","-i","sine=frequency=440:sample_rate=48000","-t","4","-c:v","libx264","-preset","ultrafast","-g","600","-sc_threshold","0","-c:a","aac","-output_ts_offset",variant.Offset,path],token);
                Assert(generated.ExitCode==0&&File.Exists(path),"Actual generated media "+variant.Name+": "+generated.StdErr);
                var probed=await MediaInfo.ProbeAsync(path,token,localOnly:true);
                Assert(probed.Video!=null&&Math.Abs(probed.Video.Fps-variant.Rate)<.1,"Actual fixture cadence "+variant.Name);
                var inputHash=Hash(path);
                await ReloadLibraryAsync();await Wait(()=>!loading&&clips.Any(c=>c.Title==Path.GetFileNameWithoutExtension(path)),"Variant indexed "+variant.Name);
                var variantClip=clips.Single(c=>c.Title==Path.GetFileNameWithoutExtension(path));
                await OpenClipAsync(variantClip,"Watch");await Wait(()=>Ready&&info!=null,"Variant decoder ready "+variant.Name);
                var length=playback!.DurationSeconds!.Value;
                Assert(Math.Abs(length-probed.Duration)<.1&&Math.Abs(probed.Duration-4)<.1,"Variant logical duration agrees with actual four-second media "+variant.Name);
                Assert(Math.Abs(probed.StartTime-double.Parse(variant.Offset,System.Globalization.CultureInfo.InvariantCulture))<.05,"Variant timestamp origin verified "+variant.Name);
                scrubTrace.Clear();scrubTrace.Enabled=true;
                try
                {
                    OnScrub(0,true);
                    await Wait(()=>settleTarget==null&&latestNativePosition is double at&&at<.04,"Variant zero settles "+variant.Name);
                    double first=latestNativePosition!.Value;
                    var samples=new List<(double Ms,double Position)>();var clock=Stopwatch.StartNew();
                    void Observe(object? sender,EventArgs args){if(double.IsFinite(lastPresentedPosition))samples.Add((clock.Elapsed.TotalMilliseconds,lastPresentedPosition));}
                    CompositionTarget.Rendering+=Observe;
                    try{RunCommand(PlaybackAction.Play);await Task.Delay(900,token);RunCommand(PlaybackAction.Pause);}
                    finally{CompositionTarget.Rendering-=Observe;}
                    Assert(samples.Count>3&&samples[0].Position<=Math.Max(.25,1.0/variant.Rate+.05)&&samples[^1].Position>.4,"Variant playback starts without one-second jump "+variant.Name);
                    // The last displayed frame may precede the container duration by one frame interval.
                    double boundaryTolerance=Math.Max(.08,1.0/variant.Rate+.04);
                    foreach(var target in new[]{length*.65,length*.25,length})
                    {
                        OnScrub(target,true);
                        try{await Wait(()=>settleTarget==null&&latestNativePosition is double p&&Math.Abs(p-target)<=boundaryTolerance,"Variant final seek "+variant.Name+" "+target.ToString("F3"));}
                        finally{records.Add(new{stage="variant-seek",variant=variant.Name,target,position=latestNativePosition,pending=settleTarget,sourceFrameRate=info!.FrameRate,sourceDuration=info.Duration,decoderDuration=length,events=scrubTrace.Events.Select(x=>new{ms=x.Ms,k=x.Kind,v=x.Value}).ToArray()});}
                        Assert(!scrubTrace.Events.Any(x=>x.Kind=="settle-timeout"),"No timeout masquerades as settled seek "+variant.Name);
                    }
                    records.Add(new{stage="media-diversity",variant=variant.Name,probed.StartTime,probed.Duration,frameRate=probed.Video!.Fps,decoderDuration=length,first,final=latestNativePosition,samples=samples.Select(x=>new{ms=x.Ms,position=x.Position}),events=scrubTrace.Events.Select(x=>new{ms=x.Ms,k=x.Kind,v=x.Value})});
                }
                finally{scrubTrace.Enabled=false;}
                Assert(await LeaveMediaAsync(),"Variant decoder disposed "+variant.Name);await ReturnToLibraryAsync();
                Assert(Hash(path)==inputHash,"Variant media byte-preserved "+variant.Name);
            }

        }
        catch(Exception ex){error=ex.ToString()+(qualificationFailure!=null?Environment.NewLine+"--- last swallowed media failure ---"+Environment.NewLine+qualificationFailure:"");}
        finally{File.WriteAllText(Path.Combine(folder,"result.json"),JsonSerializer.Serialize(new{passed=error==null,error,records},new JsonSerializerOptions{WriteIndented=true}));}
    }
}
