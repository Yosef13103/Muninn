using Muninn.NativeUi;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;

namespace Muninn.Tests;

// Headless geometry/identity checks only. Real OS snap, drag-to-restore, resize and per-monitor DPI need
// owner-supervised physical verification (G0-01/02/03); nothing here claims that.
[Collection("WPF controls")]
public sealed class NativeShellChromeTests
{
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendWindowMessage(nint hwnd, int message, nint wParam, [In, Out] int[] bounds);

    [OptInFact("MUNINN_TEST_FRONTEND_WINDOWS")]
    public Task Maximize_constrains_the_real_shell_handle_and_preserves_maximum_tracking_limits() => Sta(() =>
    {
        var window = new NativeWindow { ShowInTaskbar = false, ShowActivated = false };
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
            int[] bounds = [0, 0, 0, 0, -1, -1, 350, 300, 8192, 8192];
            SendWindowMessage(hwnd, 0x0024, 0, bounds);
            Assert.True(bounds[2] > 0 && bounds[3] > 0, string.Join(",", bounds));
            Assert.True(bounds[4] >= 0 && bounds[5] >= 0, string.Join(",", bounds));
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
            Assert.Equal(Math.Min(bounds[2], (int)Math.Ceiling(window.MinWidth * dpi.DpiScaleX)), bounds[6]);
            Assert.Equal(Math.Min(bounds[3], (int)Math.Ceiling(window.MinHeight * dpi.DpiScaleY)), bounds[7]);
            Assert.Equal(new[] { 8192, 8192 }, bounds[8..]);
        }
        finally
        {
            typeof(NativeWindow).GetMethod("DisposeWindow", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
            window.Close();
        }
    });

    [Theory]
    [InlineData(1440,316,150,true,320)]
    [InlineData(1100,100,150,true,320)]
    [InlineData(900,100,150,true,320)]
    [InlineData(500,100,150,true,250)]
    [InlineData(200,100,150,true,0)]
    public void Search_geometry_is_left_aligned_clamped_and_bounded(double width,double left,double right,bool gallery,double field)
    {
        var g=NativeWindow.ComputeSearchGeometry(width,left,right,gallery);
        Assert.Equal(field,g.Field);
        Assert.Equal(left,g.LaneLeft);
        Assert.True(g.LaneLeft+g.Field<=Math.Max(left+g.Field,width-right)+.001);
        Assert.Equal(g.Field>=240,g.KeyVisible);
        Assert.Equal(g.Field>=90,g.LaneVisible);
        Assert.False(NativeWindow.ComputeSearchGeometry(width,left,right,false).LaneVisible);
        // Pure function: repeated evaluation is stable (no drift across unminimize).
        Assert.Equal(g,NativeWindow.ComputeSearchGeometry(width,left,right,gallery));
    }

    [Fact]
    public void Caption_height_is_zero_when_title_hidden_or_unmeasured()
    {
        Assert.Equal(40,NativeWindow.CaptionHeightFor(true,40));
        Assert.Equal(46,NativeWindow.CaptionHeightFor(true,46));
        Assert.Equal(34,NativeWindow.CaptionHeightFor(true,40,6));
        Assert.Equal(52,NativeWindow.CaptionHeightFor(true,58,6));
        Assert.Equal(0,NativeWindow.CaptionHeightFor(false,40));
        Assert.Equal(0,NativeWindow.CaptionHeightFor(true,0));
        Assert.Equal(0,NativeWindow.CaptionHeightFor(true,double.NaN));
    }

    [Fact]
    public Task Headless_shell_uses_native_caption_with_interactive_exclusions_and_stable_identity()=>Sta(()=>
    {
        NativeWindow? window=null;
        try
        {
            window=new NativeWindow();
            var chrome=WindowChrome.GetWindowChrome(window);
            Assert.NotNull(chrome);
            Assert.Equal(34,chrome!.CaptionHeight);
            Assert.False(chrome.UseAeroCaptionButtons);
            Assert.True(chrome.ResizeBorderThickness.Left>=6);
            Assert.NotEqual(WindowStyle.SingleBorderWindow,window.WindowStyle);
            Assert.Equal(ResizeMode.CanResize,window.ResizeMode);

            var search=(FrameworkElement)window.FindName("SearchChrome");
            var actions=(FrameworkElement)window.FindName("TitleActions");
            Assert.True(WindowChrome.GetIsHitTestVisibleInChrome(search));
            Assert.True(WindowChrome.GetIsHitTestVisibleInChrome(actions));
            Assert.False(WindowChrome.GetIsHitTestVisibleInChrome((FrameworkElement)window.FindName("TitleBar")));
            Assert.False(WindowChrome.GetIsHitTestVisibleInChrome((FrameworkElement)window.FindName("Brand")));

            var root=(FrameworkElement)window.Content;
            var apply=typeof(NativeWindow).GetMethod("ApplyViewport",BindingFlags.Instance|BindingFlags.NonPublic)!;
            window.Width=1440;window.Height=900;
            apply.Invoke(window,new object[]{false});
            root.Measure(new Size(1440,900));root.Arrange(new Rect(0,0,1440,900));root.UpdateLayout();

            var brand=(Panel)window.FindName("Brand");
            var brandChildren=brand.Children.Cast<UIElement>().ToArray();
            var save=Find(root,"SaveClip");var box=(TextBox)window.FindName("Search");
            var lane=(FrameworkElement)window.FindName("SearchLane");
            double laneLeft=lane.TranslatePoint(new Point(),root).X,laneWidth=lane.ActualWidth;
            Assert.NotEmpty(brandChildren);

            // Simulated unminimize/resize re-application must not rebuild or move anything.
            for(int i=0;i<3;i++)
            {
                apply.Invoke(window,new object[]{false});apply.Invoke(window,new object[]{true});
                root.UpdateLayout();
                Assert.True(brandChildren.SequenceEqual(brand.Children.Cast<UIElement>()));
                Assert.Same(save,Find(root,"SaveClip"));Assert.Same(box,window.FindName("Search"));
                Assert.Equal(laneLeft,lane.TranslatePoint(new Point(),root).X);Assert.Equal(laneWidth,lane.ActualWidth);
            }

            // Fullscreen hides the title bar; caption must collapse so video is not a drag handle.
            var title=(FrameworkElement)window.FindName("TitleBar");
            title.Visibility=Visibility.Collapsed;root.UpdateLayout();
            typeof(NativeWindow).GetMethod("UpdateCaptionHeight",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);
            Assert.Equal(0,chrome.CaptionHeight);
            title.Visibility=Visibility.Visible;root.UpdateLayout();
            typeof(NativeWindow).GetMethod("UpdateCaptionHeight",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);
            Assert.InRange(chrome.CaptionHeight,33.9,34.1);
        }
        finally
        {
            if(window!=null)typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);
        }
    });

    [Fact]
    public Task Rapid_title_arrange_without_resize_timer_preserves_slots_and_instances()=>Sta(()=>
    {
        var window=new NativeWindow();
        try
        {
            var title=(FrameworkElement)window.FindName("TitleBar");
            var lane=(FrameworkElement)window.FindName("SearchLane");
            var search=(TextBox)window.FindName("Search");
            var brand=(Panel)window.FindName("Brand");
            var actions=(Panel)window.FindName("TitleActions");
            search.Text="retained query";
            var original=actions.Children.Cast<UIElement>().ToArray();
            var originalBrand=brand.Children.Cast<UIElement>().ToArray();
            var save=Find(actions,"SaveClip");
            var state=Assert.Single(actions.Children.OfType<NativeCaptureStatus>());
            var labels=((StackPanel)state.Child).Children.OfType<TextBlock>().ToArray();
            var resources=Assert.Single(labels,label=>AutomationProperties.GetAutomationId(label)=="LiveResources");
            var status=Assert.Single(labels,label=>AutomationProperties.GetAutomationId(label)=="ReplayStatusLabel");
            var manual=Assert.Single(labels,label=>AutomationProperties.GetAutomationId(label)=="ManualRecordingLabel");
            var measure=new[]{1440d,1235,1265,1429,1431,1110,1099,950,949,900,901,1101,1450,1920};
            foreach(var scale in new[]{1d,1.15,1.3})
            foreach(var logical in measure.Concat(measure.Reverse()))
            {
                // Deliberately no ApplyViewport, Dispatcher pumping, or resize timer.
                // Exercise actual WPF Measure/Arrange in both directions.
                title.Measure(new Size(logical/scale,40));
                title.Arrange(new Rect(0,0,logical/scale,40));
                var available=title.ActualWidth;
                Rect Bounds(FrameworkElement e)=>e.TransformToAncestor(title).TransformBounds(new Rect(0,0,e.ActualWidth,e.ActualHeight));
                var a=Bounds(actions);var b=Bounds(brand);
                var close=Bounds(Find(actions,"Close"));Assert.True(close.Right<=available+1&&close.Left>=0&&close.Width>=45,$"Close clipped: {available}, {close}");
                Assert.True(a.Right<=available+1,$"Actions outside title: {available}, {a}");
                Assert.True(b.Right<=a.Left+1,$"Brand overlaps actions: {available}, {b}, {a}");
                if(lane.Visibility==Visibility.Visible)
                {
                    var s=Bounds(lane);
                    Assert.True(s.Left>=b.Right+16,$"Search overlaps brand: {available}, {s}, {b}");
                    Assert.True(s.Right<=a.Left-10,$"Search overlaps actions: {available}, {s}, {a}");
                    Assert.InRange(s.Width,89,461);
                }
                Assert.Equal(available>1100,status.Visibility==Visibility.Visible);
                Assert.Equal(Visibility.Collapsed,manual.Visibility);
                Assert.Equal(Visibility.Collapsed,resources.Visibility);
                Assert.Equal(labels,((StackPanel)state.Child).Children.OfType<TextBlock>().ToArray());
                Assert.Equal(available>1100,((StackPanel)save.Content).Children.OfType<TextBlock>().Single().Visibility==Visibility.Visible);
                Assert.Same(save,Find(actions,"SaveClip"));Assert.Same(state,Assert.Single(actions.Children.OfType<NativeCaptureStatus>()));
                Assert.Equal(original,actions.Children.Cast<UIElement>().ToArray());
                Assert.Equal(originalBrand,brand.Children.Cast<UIElement>().ToArray());
                Assert.Equal("retained query",search.Text);
            }
        }
        finally{typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);}
    });

    [Fact]
    public Task Concurrent_activity_keeps_search_stable_and_reports_only_measured_progress()=>Sta(()=>
    {
        var running=new Muninn.Media.MediaJobView(Guid.NewGuid(),"Fixture",false,Muninn.Media.MediaJobState.Running,.4,TimeSpan.Zero,null,null,null,false);
        var failed=running with{Id=Guid.NewGuid(),State=Muninn.Media.MediaJobState.Failed,Progress=null,Message="Fixture error"};
        var completed=running with{State=Muninn.Media.MediaJobState.Completed,Progress=1};
        var reducer=new NativeWindow.TitleJobsPresentation();
        var first=reducer.Update([running,failed],false,true,"Recorder warning",100);
        Assert.Equal(.4,first.Fraction);Assert.False(first.UpdateAvailable);Assert.Contains("failed",first.Warning);Assert.Contains("Recorder warning",first.Warning);
        var parallel=reducer.Update([running,running with{Id=Guid.NewGuid()}],false,false,null,101);
        Assert.Null(parallel.Fraction);Assert.True(parallel.Working);
        var done=reducer.Update([completed],true,true,null,102);
        Assert.True(done.JustCompleted);Assert.True(done.UpdateAvailable);
        Assert.False(reducer.Update([completed],true,true,null,3103).JustCompleted);
        Assert.False(new NativeWindow.TitleJobsPresentation().Update([completed],false,false,null,100).JustCompleted);
        var unknown=NativeWindow.PresentJobRow(running with{State=Muninn.Media.MediaJobState.Validating,Progress=null},"running",.9,null);
        Assert.Null(unknown.Fraction);Assert.True(unknown.Working);
        var bar=new ProgressBar{Maximum=1,Width=100,Height=4};
        NativeWindow.StyleJobProgress(bar);
        var measured=NativeWindow.PresentJobRow(running,"running",null,null);
        var doneRow=NativeWindow.PresentJobRow(completed,"done",1,null);
        using(var host=new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Job progress fixture",120,20){WindowStyle=0}){RootVisual=bar})
        {
            void Settle(){bar.UpdateLayout();System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);}
            var sweep=()=>(NativeWindow.ProgressSweep)bar.Template.FindName("UnknownProgress",bar);
            NativeWindow.ApplyJobBar(bar,unknown);Settle();
            Assert.True(bar.IsIndeterminate);Assert.Equal(Visibility.Visible,bar.Visibility);
            Assert.True(sweep().IsVisible);
            var clock=sweep().Sweep;
            Assert.Equal(LayoutMotion.ReducedMotion,clock==null);
            for(int i=0;i<5;i++)
            {
                // Status refreshes re-apply the same unknown state; the sweep must keep running, never restart.
                NativeWindow.ApplyJobBar(bar,unknown);Settle();
                Assert.True(bar.IsIndeterminate);Assert.Same(clock,sweep().Sweep);
            }
            NativeWindow.ApplyJobBar(bar,measured);Settle();
            Assert.False(bar.IsIndeterminate);Assert.Equal(.4,bar.Value);Assert.Equal(Visibility.Visible,bar.Visibility);
            Assert.False(sweep().IsVisible);Assert.Null(sweep().Sweep);
            NativeWindow.ApplyJobBar(bar,unknown);Settle();
            Assert.Equal(LayoutMotion.ReducedMotion,sweep().Sweep==null);
            NativeWindow.ApplyJobBar(bar,doneRow);Settle();
            Assert.False(bar.IsIndeterminate);Assert.Equal(Visibility.Collapsed,bar.Visibility);Assert.Null(sweep().Sweep);
            NativeWindow.ApplyJobBar(bar,unknown);Settle();
            host.RootVisual=null;Settle();
            Assert.Null(sweep().Sweep);
        }
        Assert.Equal("Err",NativeWindow.PresentJobRow(failed,"failed",null,null).Ink);
        var window=new NativeWindow();
        try
        {
            var title=(FrameworkElement)window.FindName("TitleBar");
            var lane=(FrameworkElement)window.FindName("SearchLane");
            var actions=(FrameworkElement)window.FindName("TitleActions");
            foreach(double width in new[]{1440d,900d})
            {
                void Arrange(){title.Measure(new Size(width,40));title.Arrange(new Rect(0,0,width,40));}
                window.ApplyTitleActivity(first);Arrange();
                var bounds=lane.TransformToAncestor(title).TransformBounds(new Rect(0,0,lane.ActualWidth,lane.ActualHeight));
                double actionWidth=actions.ActualWidth;
                foreach(var view in new[]{parallel,done,first})
                {
                    window.ApplyTitleActivity(view,"fixture");Arrange();
                    Assert.Equal(actionWidth,actions.ActualWidth);
                    Assert.Equal(bounds,lane.TransformToAncestor(title).TransformBounds(new Rect(0,0,lane.ActualWidth,lane.ActualHeight)));
                }
            }
        }
        finally{typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);}
    });

    [Fact]
    public Task Search_keycap_uses_shared_centred_style()=>Sta(()=>
    {
        NativeWindow? window=null;
        try
        {
            window=new NativeWindow();
            var key=(Border)window.FindName("SearchKey");var text=(TextBlock)window.FindName("SearchKeyText");
            Assert.Same(window.FindResource("ShellKeycap"),key.Style);
            Assert.Same(window.FindResource("ShellKeycapText"),text.Style);
            Assert.Equal(TextAlignment.Center,text.TextAlignment);
            Assert.Equal(VerticalAlignment.Center,text.VerticalAlignment);
            Assert.Equal(HorizontalAlignment.Center,text.HorizontalAlignment);
            Assert.Equal(VerticalAlignment.Center,key.VerticalAlignment);
            var root=(FrameworkElement)window.Content;
            window.Width=1440;root.Measure(new Size(1440,900));root.Arrange(new Rect(0,0,1440,900));root.UpdateLayout();
            var box=key.TransformToAncestor(root).TransformBounds(new Rect(0,0,key.ActualWidth,key.ActualHeight));
            var glyphs=text.TransformToAncestor(root).TransformBounds(new Rect(0,0,text.ActualWidth,text.ActualHeight));
            // The layout line stays centered, and the shared optical correction
            // moves actual ink upward. AcceptanceKeycapRenderTests measures pixels.
            var offset=Assert.IsType<TranslateTransform>(text.RenderTransform);
            Assert.Equal(-1.25,offset.Y);
            Assert.InRange(Math.Abs((box.Top+box.Height/2)-(glyphs.Top+glyphs.Height/2-offset.Y)),0,.6);
            Assert.InRange(Math.Abs((box.Left+box.Width/2)-(glyphs.Left+glyphs.Width/2)),0,.6);
        }
        finally
        {
            if(window!=null)typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);
        }
    });

    [Fact]
    public Task Rail_identity_and_indicator_stay_aligned_across_breakpoints()=>Sta(()=>
    {
        var window=new NativeWindow();
        try
        {
            var rail=(Panel)window.FindName("RailTop");
            var bottom=(Panel)window.FindName("RailBottom");
            var indicator=(FrameworkElement)window.FindName("RailIndicator");
            var controls=rail.Children.Cast<Button>().Concat(bottom.Children.Cast<Button>()).ToArray();
            Assert.Equal(["NavClips","NavPlayer","NavEditor","NavGames"],rail.Children.Cast<Button>().Select(b=>AutomationProperties.GetAutomationId(b)));
            Assert.Equal(["NavDeleted","NavJobs","NavSettings"],bottom.Children.Cast<Button>().Select(b=>AutomationProperties.GetAutomationId(b)));
            var settings=controls[^1];
            var apply=typeof(NativeWindow).GetMethod("ApplyViewport",BindingFlags.Instance|BindingFlags.NonPublic)!;
            var page=typeof(NativeWindow).GetField("page",BindingFlags.Instance|BindingFlags.NonPublic)!;
            var set=typeof(NativeWindow).GetMethod("SetRail",BindingFlags.Instance|BindingFlags.NonPublic)!;
            page.SetValue(window,"Settings");
            set.Invoke(window,new object[]{false});
            var root=(FrameworkElement)window.Content;
            foreach(var (w,h) in new[]{(1440,900),(1440,700),(949,700),(900,620),(951,720),(1100,900),(949,800),(1440,900)})
            {
                window.Width=w;window.Height=h;
                apply.Invoke(window,new object[]{false});
                root.Measure(new Size(w,h));root.Arrange(new Rect(0,0,w,h));root.UpdateLayout();
                Assert.Equal(controls,rail.Children.Cast<Button>().Concat(bottom.Children.Cast<Button>()).ToArray());
                Assert.Equal("Current workspace",System.Windows.Automation.AutomationProperties.GetItemStatus(settings));
                Assert.InRange(Math.Abs((w<=950?44:50)-settings.ActualHeight),0,.8);
                var b=settings.TransformToAncestor(root).TransformBounds(new Rect(0,0,settings.ActualWidth,settings.ActualHeight));
                var i=indicator.TransformToAncestor(root).TransformBounds(new Rect(0,0,indicator.ActualWidth,indicator.ActualHeight));
                Assert.InRange(Math.Abs((b.Top+b.Bottom-i.Top-i.Bottom)/2),0,1);
            }
        }
        finally{typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);}
    });

    [Fact]
    public Task Library_section_toggles_only_its_own_body_and_retains_controls()=>Sta(()=>
    {
        var window=new NativeWindow();
        try
        {
            var side=(Panel)window.FindName("SideItems");
            var original=side.Children.Cast<UIElement>().ToArray();
            var sections=side.Children.OfType<NativeShellSection>().ToArray();
            Assert.Equal(4,sections.Length);
            var tags=sections.Single(s=>System.Windows.Automation.AutomationProperties.GetAutomationId(s.Header)=="SectionTags");
            var header=tags.Header;
            var child=Assert.Single(tags.Items.Children.Cast<UIElement>());
            Assert.False(tags.Expanded);
            Assert.False(child.IsEnabled);
            foreach(bool open in new[]{true,false,true,false})
            {
                header.IsChecked=open;
                header.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(open,tags.Expanded);
                Assert.Same(window.FindResource("SidebarSectionHeader"),header.Style);
                Assert.Equal(Colors.Transparent,Assert.IsType<SolidColorBrush>(header.Background).Color);
                Assert.Equal(open,child.IsEnabled);
                Assert.Equal(open?"Expanded":"Collapsed",System.Windows.Automation.AutomationProperties.GetItemStatus(header));
                Assert.Equal(original,side.Children.Cast<UIElement>().ToArray());
                Assert.Same(header,tags.Header);
                Assert.Same(child,Assert.Single(tags.Items.Children.Cast<UIElement>()));
            }
            var root=(FrameworkElement)window.Content;
            NativeShellEntrance.Apply(root,false);
            Assert.Equal(1,root.Opacity);
            Assert.Same(Transform.Identity,root.RenderTransform);
        }
        finally{typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);}
    });
    [Fact]
    public Task Restore_affordance_changes_without_replacing_caption_button_or_search_lane()=>Sta(()=>{
        var window=new NativeWindow();
        try
        {
            var title=(FrameworkElement)window.FindName("TitleBar");
            var lane=(FrameworkElement)window.FindName("SearchLane");
            void Arrange(){title.Measure(new Size(1440,40));title.Arrange(new Rect(0,0,1440,40));title.UpdateLayout();}
            Arrange();
            var button=Find(title,"Maximize");
            Assert.NotNull(button);
            var bounds=lane.TransformToAncestor(title).TransformBounds(new Rect(0,0,lane.ActualWidth,lane.ActualHeight));
            foreach(var state in new[]{WindowState.Maximized,WindowState.Minimized,WindowState.Normal,WindowState.Maximized})
            {
                window.UpdateMaximizeButton(state);Arrange();
                bool restore=state!=WindowState.Normal;
                Assert.Same(button,Find(title,"Maximize"));
                Assert.Equal(restore?"Restore down":"Maximize",button.ToolTip);
                Assert.Equal(restore?"Restore down":"Maximize",System.Windows.Automation.AutomationProperties.GetName(button));
                Assert.Equal(restore?"windowrestore":"max",Assert.IsType<VIcon>(button.Content).TagKey());
                Assert.Equal(bounds,lane.TransformToAncestor(title).TransformBounds(new Rect(0,0,lane.ActualWidth,lane.ActualHeight)));
            }
        }
        finally{typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);}
    });

    [Fact]
    public Task Pending_search_does_not_clear_gallery_selection_after_navigation()=>NativeOverlayTests.Sta(async()=>{
        var window=new NativeWindow();
        try
        {
            var flags=BindingFlags.Instance|BindingFlags.NonPublic;
            var selected=(HashSet<string>)typeof(NativeWindow).GetField("selection",flags)!.GetValue(window)!;
            var offset=typeof(NativeWindow).GetField("offset",flags)!;
            var timer=(System.Windows.Threading.DispatcherTimer)typeof(NativeWindow).GetField("searchTimer",flags)!.GetValue(window)!;
            selected.Add("fixture");offset.SetValue(window,40);
            ((TextBox)window.FindName("Search")).Text="pending query";
            Assert.True(timer.IsEnabled);
            typeof(NativeWindow).GetField("page",flags)!.SetValue(window,"Settings");
            var deadline=DateTime.UtcNow.AddSeconds(3);
            while(timer.IsEnabled&&DateTime.UtcNow<deadline)await Task.Delay(20);
            Assert.False(timer.IsEnabled);
            Assert.Contains("fixture",selected);Assert.Equal(40,offset.GetValue(window));
        }
        finally{typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);}
    });

    private static Button Find(DependencyObject node,string id)
    {
        if(node is Button b&&System.Windows.Automation.AutomationProperties.GetAutomationId(b)==id)return b;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            if(Find(VisualTreeHelper.GetChild(node,i),id) is {} found)return found;
        return null!;
    }

    private static async Task Sta(Action body)
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{try{body();done.SetResult();}catch(Exception e){done.SetException(e);}}){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(25));
    }
}
