using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Diagnostics;
using QuickClip.NativeUi;
using QuickClip.Recording;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class NativeRecordingPreviewPanelTests
{
    [Fact]
    public Task V22_off_popover_is_340_dip_and_executes_only_explicit_command()=>OnSta(()=>
    {
        var owner=new NativeWindow();
        try
        {
            int opens=0,reads=0;
            ReplayPopoverAction? requested=null;
            using var controller=new RecordingPreviewController(_=>{opens++;return new(RecordingPreviewStatus.Ended);},
                (_,_)=>{reads++;return new(RecordingPreviewStatus.Ended);},_=>{},_=>{});
            using var popover=new NativeRecordingPreviewPopover(owner,new NativeCaptureStatus(),controller,()=>true,
                surfaceOpen:()=>true,showFrames:false,readStatus:()=>ReplayPopoverSnapshot.Off,
                command:action=>{requested=action;return Task.FromResult(true);});
            popover.PrepareAdmission();popover.StartVisiblePolling();
            var root=popover.PresentationRoot;
            foreach(var key in new[]{"Raised","Raised2","Press","Line","Line2","UiFont","Fg1","Fg2","Fg3","AccentFg","Accent","AccentHover","AccentPressed","AccentTint","AccentLine","OnAccent","Warn","Err","Ok"})
                if(owner.TryFindResource(key) is {} value)root.Resources[key]=value;
            root.Measure(new Size(340,1000));root.Arrange(new Rect(0,0,340,root.DesiredSize.Height));root.UpdateLayout();
            Assert.Equal(340,root.ActualWidth);
            Assert.False(popover.FramePolling);Assert.Equal(0,opens);Assert.Equal(0,reads);
            IEnumerable<T> Tree<T>(DependencyObject n) where T:DependencyObject
            {
                if(n is T t)yield return t;
                for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(n);i++)
                    foreach(var c in Tree<T>(System.Windows.Media.VisualTreeHelper.GetChild(n,i)))yield return c;
            }
            var action=Tree<Button>(root).Single(x=>System.Windows.Automation.AutomationProperties.GetAutomationId(x)=="PopoverReplayAction");
            Assert.Equal("Turn on instant replay",action.Content);Assert.Same(owner.FindResource("PrimaryButton"),action.Style);Assert.Null(requested);
            var pin=Tree<System.Windows.Controls.Primitives.ToggleButton>(root).Single(x=>System.Windows.Automation.AutomationProperties.GetAutomationId(x)=="PinRecordingPreview");
            Assert.Same(owner.FindResource("GhostButton"),pin.Style);
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(ReplayPopoverAction.Enable,requested);Assert.Equal(0,opens);Assert.Equal(0,reads);
            if(Environment.GetEnvironmentVariable("MUNINN_ENG_SCREENSHOTS") is {Length:>0} evidence)
            {
                var bitmap=new RenderTargetBitmap(340,(int)Math.Ceiling(root.ActualHeight),96,96,System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(root);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
                using var output=System.IO.File.Create(System.IO.Path.Combine(evidence,"native-v22-popover-off.png"));png.Save(output);
            }
        }
        finally{typeof(NativeWindow).GetMethod("DisposeWindow",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(owner,null);}
    });

    [Fact]
    public Task Popup_anchor_rejects_detached_hidden_or_inactive_owner()=>OnSta(()=>{
        var owner=new Window();
        try
        {
            var anchor=new NativeCaptureStatus();
            Assert.False(NativePopupPlacement.TryGetAnchor(owner,anchor,out _));
            owner.Content=anchor;
            owner.Measure(new Size(300,200));owner.Arrange(new Rect(0,0,300,200));
            Assert.False(NativePopupPlacement.TryGetAnchor(owner,anchor,out _));
            anchor.Visibility=Visibility.Collapsed;
            Assert.False(NativePopupPlacement.TryGetAnchor(owner,anchor,out _));
        }
        finally{owner.Close();}
    });

    [Fact]
    public Task Pinned_popover_survives_deactivation_without_retaining_pixels_or_lease()=>OnSta(()=>
    {
        var owner=new Window();int released=0,opened=0;
        try
        {
            using var controller=new RecordingPreviewController(_=>{opened++;return new(RecordingPreviewStatus.Live,new(Guid.NewGuid(),opened));},
                (_,pixels)=>{pixels[0]=42;return new(RecordingPreviewStatus.Live,1,1,16,9);},_=>{},_=>released++);
            using var popover=new NativeRecordingPreviewPopover(owner,new NativeCaptureStatus(),controller,()=>true,surfaceOpen:()=>true);
            popover.PrepareAdmission();popover.StartVisiblePolling();controller.Pin(true);
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            typeof(NativeRecordingPreviewPopover).GetMethod("OwnerDeactivated",flags)!.Invoke(popover,[owner,EventArgs.Empty]);
            Assert.False(popover.IsDisposed);Assert.True(popover.IsPinned);Assert.False(popover.HasPixels);
            Assert.False(popover.FramePolling);Assert.Equal(1,released);
            typeof(NativeRecordingPreviewPopover).GetMethod("OwnerActivated",flags)!.Invoke(popover,[owner,EventArgs.Empty]);
            Assert.True(popover.HasPixels);Assert.True(popover.IsPinned);Assert.Equal(2,opened);
        }
        finally{owner.Close();}
    });

    [Fact]
    public void V22_popover_never_claims_live_capture_when_display_is_denied()
    {
        var state=new RecorderState(false,"Display permission needed","Fixture",[],[]){Mode=RecordingMode.Unavailable,DisplayDenied=true};
        var facts=new NativeWindow.ReplayFacts(NativeWindow.ReplaySource.Game,45,60,DisplayDenied:true);
        var view=NativeWindow.PresentReplay(true,true,state,false,facts);
        var popup=NativeWindow.PresentReplayPopover(true,true,state,view,facts,"Alt+F10",60);
        Assert.False(popup.Live);Assert.Equal(NativeWindow.ReplaySource.Unknown,popup.Source);
        Assert.Equal("capture",popup.SettingsCategory);
        var off=NativeWindow.PresentReplayPopover(false,true,state,view,facts,null,60);
        Assert.False(off.Live);Assert.False(off.ActionEnabled);
    }

    [Theory]
    [InlineData((int)RecordingPreviewStatus.Busy)]
    [InlineData((int)RecordingPreviewStatus.Ended)]
    [InlineData((int)RecordingPreviewStatus.Unsupported)]
    public Task Rejected_admission_only_schedules_context_and_dismisses_on_actual_tick(int statusCode) => OnSta(() =>
    {
        var owner = new Window();
        try
        {
            bool current = true;
            int checks = 0, reads = 0, releases = 0, dismisses = 0;
            using var controller = new RecordingPreviewController(
                _ => new((RecordingPreviewStatus)statusCode),
                (_, _) => { reads++; return new(RecordingPreviewStatus.Ended); },
                _ => dismisses++, _ => releases++);
            using var popover = new NativeRecordingPreviewPopover(owner, new NativeCaptureStatus(), controller,
                () => { checks++; return current; }, surfaceOpen: () => true);
            popover.PrepareAdmission();
            popover.StartVisiblePolling();
            Assert.False(popover.FramePolling);
            Assert.True(popover.ContextPolling);
            Assert.False(popover.HasPixels);
            int initialChecks = checks;
            PumpUntil(() => checks > initialChecks);
            Assert.Equal(0, reads);
            current = false;
            PumpUntil(() => !popover.ContextPolling);
            Assert.False(popover.FramePolling);
            Assert.False(popover.HasPixels);
            Assert.Equal(0, reads);
            Assert.Equal(0, dismisses);
            Assert.Equal(0, releases);
            Assert.False(owner.IsVisible);
        }
        finally { owner.Close(); }
    });

    [Theory]
    [InlineData((int)RecordingPreviewStatus.Ended)]
    [InlineData((int)RecordingPreviewStatus.Unsupported)]
    public Task Live_busy_and_terminal_ticks_switch_to_context_without_duplicate_release(int statusCode) => OnSta(() =>
    {
        var owner = new Window();
        try
        {
            bool current = true;
            int checks = 0, reads = 0, releases = 0, dismisses = 0;
            var lease = new RecordingPreviewLease(Guid.NewGuid(), 1);
            byte[]? retained = null;
            using var controller = new RecordingPreviewController(
                _ => new(RecordingPreviewStatus.Waiting, lease),
                (actual, buffer) =>
                {
                    Assert.Equal(lease, actual);
                    retained = buffer;
                    buffer[0] = 42;
                    return ++reads switch
                    {
                        1 => new(RecordingPreviewStatus.Live, 1, 1, 1920, 1080),
                        2 => new(RecordingPreviewStatus.Busy),
                        _ => new((RecordingPreviewStatus)statusCode)
                    };
                }, _ => dismisses++, actual => { Assert.Equal(lease, actual); releases++; });
            using var popover = new NativeRecordingPreviewPopover(owner, new NativeCaptureStatus(), controller,
                () => { checks++; return current; }, surfaceOpen: () => true);
            popover.PrepareAdmission();
            popover.StartVisiblePolling();
            Assert.Equal(1, reads);
            Assert.True(popover.FramePolling);
            Assert.False(popover.ContextPolling);
            Assert.True(popover.HasPixels);
            controller.Pin(true);
            PumpUntil(() => reads >= 2);
            Assert.Equal(2, reads);
            Assert.True(controller.Pinned);
            Assert.True(popover.FramePolling);
            Assert.False(popover.ContextPolling);
            Assert.Equal((byte)0, retained![0]);
            PumpUntil(() => !popover.FramePolling);
            Assert.Equal(3, reads);
            Assert.False(popover.HasPixels);
            Assert.All(retained!, value => Assert.Equal((byte)0, value));
            Assert.False(controller.Pinned);
            Assert.True(popover.ContextPolling);
            Assert.Equal(1, releases);
            int initialChecks = checks;
            PumpUntil(() => checks > initialChecks);
            Assert.Equal(3, reads);
            current = false;
            PumpUntil(() => !popover.ContextPolling);
            popover.Close();
            popover.Dispose();
            Assert.Equal(1, releases);
            Assert.Equal(0, dismisses);
            Assert.False(owner.IsVisible);
        }
        finally { owner.Close(); }
    });

    [Fact]
    public Task Pinned_live_preview_ignores_in_app_click_and_context_loss_releases_immediately() => OnSta(() =>
    {
        var owner = new Window();
        try
        {
            bool current = true;
            int reads = 0, dismisses = 0, releases = 0;
            var lease = new RecordingPreviewLease(Guid.NewGuid(), 2);
            using var controller = new RecordingPreviewController(
                _ => new(RecordingPreviewStatus.Waiting, lease),
                (_, _) => { reads++; return new(RecordingPreviewStatus.Waiting); },
                _ => dismisses++, _ => releases++);
            using var popover = new NativeRecordingPreviewPopover(owner, new NativeCaptureStatus(), controller,
                () => current, surfaceOpen: () => true);
            popover.PrepareAdmission();
            popover.StartVisiblePolling();
            controller.Pin(true);
            Assert.True(controller.Pinned);
            Assert.True(popover.FramePolling);
            popover.DismissForInAppInteraction();
            Assert.True(controller.Pinned);
            Assert.True(popover.FramePolling);
            Assert.Equal(0,dismisses);
            current = false;
            PumpUntil(() => !popover.FramePolling);
            Assert.False(popover.ContextPolling);
            Assert.False(popover.HasPixels);
            Assert.False(controller.Pinned);
            Assert.Equal(1, reads);
            Assert.Equal(0, dismisses); // Context loss is not ordinary grace.
            Assert.Equal(1, releases);
            Assert.True(popover.IsDisposed);
            popover.Close();
            popover.Dispose();
            Assert.Equal(0, dismisses);
            Assert.Equal(1, releases);
            Assert.False(owner.IsVisible);
        }
        finally { owner.Close(); }
    });

    [Fact]
    public Task Unpinned_in_app_click_closes_with_grace_and_reopen_admits_again() => OnSta(() =>
    {
        var owner = new Window();
        try
        {
            var lease = new RecordingPreviewLease(Guid.NewGuid(), 3);
            int opens = 0, dismisses = 0, releases = 0;
            using var controller = new RecordingPreviewController(
                _ => { opens++; return new(RecordingPreviewStatus.Waiting, lease); },
                (_, _) => new(RecordingPreviewStatus.Waiting), _ => dismisses++, _ => releases++);
            using var popover = new NativeRecordingPreviewPopover(owner, new NativeCaptureStatus(), controller,
                () => true, surfaceOpen: () => true);

            popover.PrepareAdmission();
            popover.StartVisiblePolling();
            popover.DismissForInAppInteraction();
            Assert.False(popover.FramePolling);
            Assert.False(popover.HasPixels);
            Assert.Equal(1, dismisses);
            Assert.Equal(0, releases);
            popover.PrepareAdmission();
            popover.StartVisiblePolling();
            Assert.Equal(2, opens);
            Assert.True(popover.HasPixels);
            popover.Dispose();
            Assert.Equal(1, releases);
            Assert.Equal(1, dismisses);
            Assert.False(owner.IsVisible);
        }
        finally { owner.Close(); }
    });

    [Fact]
    public Task Idle_popover_never_opens_or_reads_capture_and_releases_context_on_loss() => OnSta(() =>
    {
        var owner = new Window();
        try
        {
            bool current = true;
            int opens = 0, reads = 0, requests = 0, statusReads = 0;
            using var controller = new RecordingPreviewController(
                _ => { opens++; return new(RecordingPreviewStatus.Ended); },
                (_,_) => { reads++; return new(RecordingPreviewStatus.Ended); }, _=>{}, _=>{});
            using var popover = new NativeRecordingPreviewPopover(owner,new NativeCaptureStatus(),controller,
                ()=>current,surfaceOpen:()=>true,showFrames:false,
                readManual:()=>{statusReads++;return Task.FromResult(new ManualDesktopStatus(false,true,
                    ManualDesktopAvailability.MasterOff,null,false,false,false,ManualDesktopPhase.Idle,false,false,"Enable instant replay first."));},
                requestManual:_=>{requests++;return Task.FromResult(false);});
            popover.PrepareAdmission();popover.StartVisiblePolling();
            Assert.False(popover.FramePolling);Assert.True(popover.ContextPolling);Assert.False(popover.HasPixels);
            Assert.Equal(1,statusReads);Assert.Equal(0,opens);Assert.Equal(0,reads);Assert.Equal(0,requests);
            current=false;PumpUntil(()=>popover.IsDisposed);
            Assert.False(popover.ContextPolling);Assert.Equal(0,opens);Assert.Equal(0,reads);Assert.Equal(0,requests);
        }
        finally { owner.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Pinned_preview_does_not_reopen_against_a_different_epoch(bool refreshFirst)=>OnSta(()=>{
        var owner=new Window();
        try
        {
            long? epoch=10;int opens=0,reads=0,releases=0;
            using var controller=new RecordingPreviewController(_=>{opens++;return new(RecordingPreviewStatus.Live,new(Guid.NewGuid(),opens));},
                (_,buffer)=>{reads++;buffer[0]=42;return new(RecordingPreviewStatus.Live,1,1,16,9);},_=>{},_=>releases++);
            using var popover=new NativeRecordingPreviewPopover(owner,new NativeCaptureStatus(),controller,()=>true,surfaceOpen:()=>true,readEpoch:()=>epoch);
            popover.PrepareAdmission();popover.StartVisiblePolling();controller.Pin(true);
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            typeof(NativeRecordingPreviewPopover).GetMethod("OwnerDeactivated",flags)!.Invoke(popover,[owner,EventArgs.Empty]);
            Assert.True(popover.IsPinned);Assert.False(popover.HasPixels);Assert.Equal(1,releases);
            epoch=11;
            if(refreshFirst)popover.RefreshPresentation();
            typeof(NativeRecordingPreviewPopover).GetMethod("OwnerActivated",flags)!.Invoke(popover,[owner,EventArgs.Empty]);
            Assert.True(popover.IsDisposed);Assert.False(popover.HasPixels);Assert.Equal(1,opens);
            Assert.Equal(1,reads);Assert.Equal(1,releases);Assert.False(popover.ContextPolling);
        }
        finally{owner.Close();}
    });

    [Fact]
    public Task Source_change_during_read_erases_pixels_before_display()=>OnSta(()=>{
        var owner=new Window();
        try
        {
            long? epoch=10;int releases=0;byte[]? retained=null;
            using var controller=new RecordingPreviewController(_=>new(RecordingPreviewStatus.Live,new(Guid.NewGuid(),1)),
                (_,buffer)=>{retained=buffer;buffer[0]=42;epoch=11;return new(RecordingPreviewStatus.Live,1,1,16,9);},_=>{},_=>releases++);
            using var popover=new NativeRecordingPreviewPopover(owner,new NativeCaptureStatus(),controller,()=>true,surfaceOpen:()=>true,readEpoch:()=>epoch);
            popover.PrepareAdmission();popover.StartVisiblePolling();
            Assert.True(popover.IsDisposed);Assert.False(popover.HasPixels);
            Assert.NotNull(retained);Assert.All(retained!,v=>Assert.Equal((byte)0,v));Assert.Equal(1,releases);
        }
        finally{owner.Close();}
    });

    [Fact]
    public Task No_ready_epoch_does_not_open_a_capture_lease()=>OnSta(()=>{
        var owner=new Window();
        try
        {
            long? epoch=null;int opens=0;
            using var controller=new RecordingPreviewController(_=>{opens++;return new(RecordingPreviewStatus.Ended);},
                (_,_)=>throw new InvalidOperationException("Unexpected frame read"),_=>{},_=>{});
            using var popover=new NativeRecordingPreviewPopover(owner,new NativeCaptureStatus(),controller,()=>true,surfaceOpen:()=>true,readEpoch:()=>epoch);
            popover.PrepareAdmission();popover.StartVisiblePolling();
            Assert.Equal(0,opens);Assert.False(popover.HasPixels);Assert.True(popover.ContextPolling);
            epoch=11;popover.RefreshPresentation();
            Assert.True(popover.IsDisposed);Assert.Equal(0,opens);
        }
        finally{owner.Close();}
    });

    [Fact]
    public Task Tall_preview_scrolls_with_fixed_close_and_pin_and_preserves_frame_aspect()=>OnSta(()=>{
        var owner=new NativeWindow();
        try
        {
            using var controller=new RecordingPreviewController(_=>new(RecordingPreviewStatus.Live,new(Guid.NewGuid(),1)),
                (_,buffer)=>{buffer[0]=42;return new(RecordingPreviewStatus.Live,1,1,900,1600);},_=>{},_=>{});
            var snapshot=ReplayPopoverSnapshot.Off with{Title="Recording ready",Live=true,Description="Fixture recording description. "+new string('x',80),
                SettingsCategory="recording",SettingsLabel="Recording settings",ActionLabel="Turn off",SourceName="Fixture",Source=NativeWindow.ReplaySource.Game};
            using var popover=new NativeRecordingPreviewPopover(owner,new NativeCaptureStatus(),controller,()=>true,surfaceOpen:()=>true,readStatus:()=>snapshot,readEpoch:()=>10);
            popover.PrepareAdmission();popover.StartVisiblePolling();popover.ConstrainHeight(230);
            var root=popover.PresentationRoot;
            foreach(var key in new[]{"Raised","Raised2","Press","Line","Line2","UiFont","Fg1","Fg2","Fg3","AccentFg","Accent","AccentHover","AccentPressed","AccentTint","AccentLine","OnAccent","Warn","Err","Ok"})
                if(owner.TryFindResource(key) is {} value)root.Resources[key]=value;
            void Arrange(){root.Measure(new Size(340,1000));root.Arrange(new Rect(0,0,340,root.DesiredSize.Height));root.UpdateLayout();}
            Arrange();
            IEnumerable<T> Tree<T>(DependencyObject n) where T:DependencyObject
            {
                if(n is T t)yield return t;
                for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(n);i++)
                    foreach(var child in Tree<T>(System.Windows.Media.VisualTreeHelper.GetChild(n,i)))yield return child;
            }
            T Find<T>(string id) where T:FrameworkElement=>Tree<T>(root).Single(x=>System.Windows.Automation.AutomationProperties.GetAutomationId(x)==id);
            var scroll=Find<ScrollViewer>("RecordingPreviewBodyScroll");
            var close=Find<Button>("CloseRecordingPreview");
            var pin=Find<System.Windows.Controls.Primitives.ToggleButton>("PinRecordingPreview");
            var image=Find<Image>("RecordingPreviewFrame");
            Assert.InRange(root.ActualHeight,100,230);Assert.True(scroll.ScrollableHeight>0);
            Assert.InRange(image.Width/image.Height,900d/1600-.001,900d/1600+.001);
            var closeBefore=close.TranslatePoint(new Point(),root);var pinBefore=pin.TranslatePoint(new Point(),root);
            scroll.ScrollToBottom();PumpUntil(()=>scroll.VerticalOffset>=scroll.ScrollableHeight-.1);Arrange();
            Assert.Equal(closeBefore,close.TranslatePoint(new Point(),root));Assert.Equal(pinBefore,pin.TranslatePoint(new Point(),root));
            var action=Find<Button>("PopoverRecordingSettings");
            var bottom=action.TranslatePoint(new Point(0,action.ActualHeight),root).Y;
            Assert.InRange(bottom,0,root.ActualHeight);
            if(Environment.GetEnvironmentVariable("MUNINN_ENG_SCREENSHOTS") is {Length:>0} evidence)
            {
                var bitmap=new RenderTargetBitmap(340,(int)Math.Ceiling(root.ActualHeight),96,96,System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(root);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
                using var output=System.IO.File.Create(System.IO.Path.Combine(evidence,"native-pinned-preview-short-body.png"));png.Save(output);
            }
        }
        finally{typeof(NativeWindow).GetMethod("DisposeWindow",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(owner,null);}
    });

    private static void PumpUntil(Func<bool> done)
    {
        var frame = new DispatcherFrame();
        var elapsed = Stopwatch.StartNew();
        var probe = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
        probe.Tick += (_, _) =>
        {
            if (done() || elapsed.Elapsed >= TimeSpan.FromSeconds(3)) frame.Continue = false;
        };
        probe.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { probe.Stop(); }
        Assert.True(done(), "Expected actual dispatcher timer transition.");
    }

    private static async Task OnSta(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); done.SetResult(); }
            catch (Exception ex) { done.SetException(ex); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public Task Preview_slot_stays_stable_during_frame_updates_and_missing_samples()=>OnSta(()=>
    {
        var panel = new NativeRecordingPreviewPanel();
        var image = Assert.IsType<Image>(panel.Children[1]);
        double Layout()
        {
            panel.Measure(new Size(316, double.PositiveInfinity));
            panel.Arrange(new Rect(0, 0, 316, panel.DesiredSize.Height));
            panel.UpdateLayout();
            return panel.ActualHeight;
        }
        var pixels = new byte[8];
        var waiting = new RecordingPreviewFrame(RecordingPreviewStatus.Waiting);
        panel.Display(waiting, []);
        double initial = Layout();
        Assert.True(initial >= 180);
        var landscape = new RecordingPreviewFrame(RecordingPreviewStatus.Live, 2, 1, 3440, 1440);
        panel.Display(landscape, pixels);
        Assert.Equal(initial, Layout());
        var clip = image.Clip;
        var bitmap = image.Source;
        for (int i = 0; i < 30; i++)
        {
            pixels[0] = (byte)i;
            panel.Display(landscape, pixels);
            Assert.Same(bitmap, image.Source);
            Assert.Same(clip, image.Clip);
            Assert.Equal(initial, Layout());
        }
        for (int i = 0; i < 30; i++)
        {
            panel.Display(new(RecordingPreviewStatus.Busy), []);
            Assert.Null(image.Source);
            Assert.Equal(initial, Layout());
            panel.Display(waiting, []);
            Assert.Equal(initial, Layout());
            panel.Display(landscape, pixels);
            Assert.Equal(initial, Layout());
            Assert.Same(clip, image.Clip);
        }
        var portrait = new RecordingPreviewFrame(RecordingPreviewStatus.Live, 1, 2, 1080, 1920);
        panel.Display(portrait, pixels);
        double portraitHeight = Layout();
        Assert.True(portraitHeight > initial);
        panel.ShowPaused();
        Assert.Null(image.Source);
        Assert.Equal(portraitHeight, Layout());
        panel.Display(portrait, pixels);
        Assert.Equal(portraitHeight, Layout());
        panel.Display(new(RecordingPreviewStatus.Ended), []);
        Assert.Null(image.Source);
        Assert.Equal(portraitHeight, Layout());
    });

    [Fact]
    public async Task Current_pixels_and_aspect_update_and_nonlive_states_erase_previous_frame()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var panel = new NativeRecordingPreviewPanel();
                var image = Assert.IsType<Image>(panel.Children[1]);
                byte[] pixels = [12, 34, 56, 0, 77, 88, 99, 0];
                panel.Display(new(RecordingPreviewStatus.Live, 2, 1, 3440, 1440), pixels);
                var first = Assert.IsType<WriteableBitmap>(image.Source);
                byte[] copy = new byte[8];
                first.CopyPixels(copy, 8, 0);
                Assert.Equal(pixels, copy);
                Assert.Equal(3440d / 1440, image.Width / image.Height, 9);
                panel.Display(new(RecordingPreviewStatus.Live, 2, 1, 3440, 1440), [1,2,3,0,4,5,6,0]);
                Assert.Same(first, image.Source);
                panel.Display(new(RecordingPreviewStatus.Busy), []);
                Assert.Null(image.Source);
                Assert.Equal(Visibility.Collapsed, image.Visibility);
                first.CopyPixels(copy, 8, 0);
                Assert.All(copy, value => Assert.Equal((byte)0, value));
                panel.Display(new(RecordingPreviewStatus.Live, 1, 2, 1080, 1920), pixels);
                Assert.Equal(1080d / 1920, image.Width / image.Height, 9);
                panel.Display(new(RecordingPreviewStatus.Ended), []);
                Assert.Null(image.Source);
                var status = new NativeCaptureStatus();
                var peer = UIElementAutomationPeer.CreatePeerForElement(status);
                Assert.Null(peer.GetPattern(PatternInterface.Invoke));
                status.SetPreviewAction(() => {});
                Assert.Equal(AutomationControlType.Button, peer.GetAutomationControlType());
                Assert.NotNull(peer.GetPattern(PatternInterface.Invoke));
                status.SetPreviewAction(null);
                Assert.Equal(AutomationControlType.Text, peer.GetAutomationControlType());
                Assert.Null(peer.GetPattern(PatternInterface.Invoke));
                done.SetResult();
            }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }
}
