using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuickClip.Media;
using QuickClip.NativeUi;

namespace QuickClip.Tests;

/// <summary>A+D presentation: editor dividers, mixer overflow paging and timeline zoom anchoring.</summary>
[Collection("WPF controls")]
public sealed class UIADEditorLayoutTests
{
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T current)yield return current;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Descendants<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static T Find<T>(DependencyObject root,string id) where T:FrameworkElement=>Descendants<T>(root).First(x=>AutomationProperties.GetAutomationId(x)==id);
    private static void Arrange(FrameworkElement root,double w,double h){root.Measure(new Size(w,h));root.Arrange(new Rect(0,0,w,h));root.UpdateLayout();}
    private static async Task OnSta(Action action)
    {
        var completion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var t=new Thread(()=>{try{action();completion.SetResult();}catch(Exception e){completion.SetException(e);}}){IsBackground=true};
        t.SetApartmentState(ApartmentState.STA);t.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Theory]
    [InlineData(600,300,300)]   // within bounds
    [InlineData(600,50,150)]    // timeline minimum
    [InlineData(600,900,420)]   // keeps the 180 DIP stage minimum
    [InlineData(120,300,120)]   // tiny window: never larger than available
    public void Timeline_divider_keeps_stage_and_timeline_minimums(double available,double requested,double expected)=>
        Assert.Equal(expected,EditorLayoutMath.ClampTimeline(available,requested));

    [Fact]
    public void Timeline_divider_rejects_non_finite_requests()
    {
        Assert.Equal(EditorLayoutMath.MinTimeline,EditorLayoutMath.ClampTimeline(600,double.NaN));
        Assert.Equal(EditorLayoutMath.MinTimeline,EditorLayoutMath.ClampTimeline(double.NaN,300));
    }

    [Theory]
    [InlineData(1400,316,316)]
    [InlineData(1400,100,260)]
    [InlineData(1400,900,520)]
    [InlineData(700,500,340)]   // keeps a 360 DIP preview beside the inspector
    [InlineData(500,400,260)]   // never below the inspector minimum
    public void Inspector_divider_bounds(double total,double requested,double expected)=>
        Assert.Equal(expected,EditorLayoutMath.ClampInspector(total,requested));

    [Fact]
    public void Mixer_paging_uses_whole_groups_and_full_last_page()
    {
        double[] widths=[100,100,140,100,100,60];
        Assert.Equal(2,EditorLayoutMath.Capacity(widths,0,250));
        Assert.Equal(1,EditorLayoutMath.Capacity(widths,2,120));      // a wide group still shows alone
        Assert.Equal(6,EditorLayoutMath.Capacity(widths,0,10_000));
        Assert.Equal(4,EditorLayoutMath.LastFirst(widths,250));       // 100+60 fits, +100 does not
        Assert.Equal(2,EditorLayoutMath.PreviousFirst(widths,4,250)); // previous page ends just before index 4
        Assert.Equal(0,EditorLayoutMath.PreviousFirst(widths,1,250));
        Assert.Equal(0,EditorLayoutMath.Capacity([],0,100));
    }

    [Theory]
    [InlineData(5,0,10,5)]
    [InlineData(15,0,10,5)]
    [InlineData(-1,2,4,3)]
    public void Zoom_anchor_is_visible_playhead_or_view_centre(double position,double start,double end,double expected)=>
        Assert.Equal(expected,EditorLayoutMath.ZoomAnchor(position,start,end));

    [Theory]
    [InlineData(60,60,"1×")]
    [InlineData(60,24,"2.5×")]
    [InlineData(60,1,"60×")]
    [InlineData(0,0,"1×")]
    public void Zoom_label_states_timeline_magnification(double duration,double span,string expected)=>
        Assert.Equal(expected,EditorLayoutMath.ZoomLabel(duration,span));

    [Fact]
    public void Zooming_in_around_offscreen_playhead_keeps_view_inside_recording()
    {
        var model=new TimelineModel();model.SetDuration(100);model.SetView(0,20);model.SetPosition(80);
        model.ZoomAt(EditorLayoutMath.ZoomAnchor(model.Position,model.ViewStart,model.ViewEnd),.5);
        Assert.Equal(5,model.ViewStart,6);Assert.Equal(15,model.ViewEnd,6);
        model.SetPosition(12);model.ZoomAt(EditorLayoutMath.ZoomAnchor(model.Position,model.ViewStart,model.ViewEnd),.5);
        Assert.InRange(model.Position,model.ViewStart,model.ViewEnd);
    }

    private static FrameworkElement Group(int i)
    {
        var p=new StackPanel{Orientation=Orientation.Horizontal,Width=100,Height=28};
        var c=new CheckBox{Width=20};AutomationProperties.SetAutomationId(c,"Track"+i);p.Children.Add(c);
        return p;
    }

    [Fact]
    public Task Mixer_strip_pages_through_every_track_without_growing_vertically()=>OnSta(()=>
    {
        var strip=new MixerStrip();for(int i=0;i<7;i++)strip.Add(Group(i));
        var host=new Grid{Width=420};host.Children.Add(strip);
        Arrange(host,420,60);double unbounded=strip.ActualHeight;
        strip.SetAvailable(420);Arrange(host,420,60);
        Assert.True(strip.Overflowing);Assert.Equal(0,strip.First);Assert.InRange(strip.Shown,1,6);
        Assert.True(strip.ActualHeight>unbounded,"paging is below cards rather than squeezing their width");
        Assert.True(strip.ActualWidth<=420.5,"strip stays within the footer width");
        // Every track remains in the visual/automation tree.
        for(int i=0;i<7;i++)Assert.NotNull(Find<CheckBox>(strip,"Track"+i));
        var next=Find<Button>(strip,"MixerNext");var previous=Find<Button>(strip,"MixerPrevious");
        Assert.False(previous.IsEnabled);Assert.True(next.IsEnabled);
        int seen=strip.Shown;var firsts=new List<int>{strip.First};
        void AssertVisiblePage()
        {
            var viewport=strip.Viewport;
            for(int i=strip.First;i<strip.First+strip.Shown;i++)
            {
                var group=strip.GroupAt(i);
                var box=group.TransformToAncestor(viewport).TransformBounds(new Rect(0,0,group.ActualWidth,group.ActualHeight));
                Assert.InRange(box.Left,-.5,viewport.ActualWidth);
                Assert.True(box.Right<=viewport.ActualWidth+.5&&box.Width>0);
                Assert.True(group.IsHitTestVisible);
            }
            var cards=viewport.TransformToAncestor(strip).TransformBounds(new Rect(0,0,viewport.ActualWidth,viewport.ActualHeight));
            var nav=strip.Navigation.TransformToAncestor(strip).TransformBounds(new Rect(0,0,strip.Navigation.ActualWidth,strip.Navigation.ActualHeight));
            Assert.True(nav.Top>=cards.Bottom-.5);
        }
        AssertVisiblePage();
        while(next.IsEnabled){strip.Page(1);Arrange(host,420,60);firsts.Add(strip.First);AssertVisiblePage();}
        Assert.Equal(7,strip.First+strip.Shown);           // last page ends on the last track
        Assert.True(firsts.SequenceEqual(firsts.OrderBy(x=>x)));
        Assert.True(previous.IsEnabled);
        while(previous.IsEnabled){strip.Page(-1);Arrange(host,420,60);}
        Assert.Equal(0,strip.First);
        Assert.Contains("of 7",AutomationProperties.GetName(Find<TextBlock>(strip,"MixerRange")));
        strip.SetAvailable(115);Arrange(host,420,80);
        Assert.Equal("1/7",strip.PageLabel);strip.Page(1);Arrange(host,420,80);Assert.Equal("2/7",strip.PageLabel);AssertVisiblePage();
        // Enough room: no arrows, everything shown.
        strip.SetAvailable(2000);Arrange(host,2000,60);
        Assert.False(strip.Overflowing);Assert.Equal(Visibility.Collapsed,next.Visibility);Assert.Equal(7,strip.Shown);
        _=seen;
    });

    [Fact]
    public Task Focusing_a_hidden_track_scrolls_it_into_the_window()=>OnSta(()=>
    {
        // No top-level window (no focus taken from the desktop): exercise the focus handler's reveal directly.
        var strip=new MixerStrip();for(int i=0;i<6;i++)strip.Add(Group(i));
        var host=new Grid();host.Children.Add(strip);
        strip.SetAvailable(330);Arrange(host,500,60);
        Assert.True(strip.Overflowing);Assert.Equal(0,strip.First);
        strip.Reveal(5);Arrange(host,500,60);
        Assert.InRange(5,strip.First,strip.First+strip.Shown-1);Assert.Equal(6,strip.First+strip.Shown);
        strip.Reveal(0);Arrange(host,500,60);
        Assert.Equal(0,strip.First);
        strip.Reveal(2);Arrange(host,500,60);
        Assert.InRange(2,strip.First,strip.First+strip.Shown-1);
    });

    [Fact]
    public Task Native_child_resizes_in_place_without_hide_show_or_zero_sized_placement()=>OnSta(()=>
    {
        using var parent=new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("OfflineGeometry"){WindowStyle=0,Width=1024,Height=768});
        var state=new QuickClip.Web.NativeSurfaceState();
        using var host=new QuickClip.Web.NativeSurfaceHost(parent.Handle,state);
        var identity=host.Handle;
        Assert.False(host.PlacementVisible);Assert.False(host.ActuallyVisible);
        for(int i=0;i<120;i++)
        {
            var box=new QuickClip.Web.DeviceRect(70+i%8,90,640-i%25*13,360-i%25*6);
            state.ApplyLayout(box,[]);
            Assert.Equal(identity,host.Handle);Assert.True(host.PlacementVisible);
            Assert.True(host.TryReadPlacement(out var actual));Assert.Equal(box,actual);
        }
        Assert.Equal(1,host.ShowTransitions);Assert.Equal(0,host.HideTransitions);
        Assert.False(host.ActuallyVisible); // ancestor deliberately hidden; never activates a window
        Assert.True(host.TryReadPlacement(out var prior));
        state.Hold(QuickClip.Web.SurfaceHideReason.Modal);
        Assert.False(host.PlacementVisible);Assert.Equal(1,host.HideTransitions);
        Assert.True(host.TryReadPlacement(out var hidden));Assert.Equal(prior,hidden);
        state.ApplyLayout(new(80,100,300,200),[]);
        Assert.False(host.PlacementVisible);
        state.Release(QuickClip.Web.SurfaceHideReason.Modal);
        Assert.True(host.PlacementVisible);Assert.Equal(2,host.ShowTransitions);
        Assert.True(host.TryReadPlacement(out var restored));Assert.Equal(new QuickClip.Web.DeviceRect(80,100,300,200),restored);
    });

    [Fact]
    public Task Split_grip_reports_keyboard_steps_and_reset()=>OnSta(()=>
    {
        // Hidden HwndSource (never WS_VISIBLE, never activated) only supplies a key-event input source.
        using var source=new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("UIAD"){WindowStyle=0,Width=1,Height=1});
        var moves=new List<double>();int resets=0,finished=0;
        var grip=new SplitGrip(true,"TimelineDivider","Resize","tip");grip.Moved+=moves.Add;grip.Reset+=()=>resets++;grip.Finished+=()=>finished++;
        foreach(var key in new[]{System.Windows.Input.Key.Up,System.Windows.Input.Key.Down,System.Windows.Input.Key.Left,System.Windows.Input.Key.Home})
            grip.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,source,0,key){RoutedEvent=UIElement.KeyDownEvent});
        Assert.Equal(new[]{-16d,16d},moves);Assert.Equal(1,resets);Assert.Equal(2,finished);
        Assert.Equal("TimelineDivider",AutomationProperties.GetAutomationId(grip));
        var columns=new SplitGrip(false,"InspectorDivider","Resize","tip");var horizontal=new List<double>();columns.Moved+=horizontal.Add;
        foreach(var key in new[]{System.Windows.Input.Key.Up,System.Windows.Input.Key.Left,System.Windows.Input.Key.Right})
            columns.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,source,0,key){RoutedEvent=UIElement.KeyDownEvent});
        Assert.Equal(new[]{-16d,16d},horizontal);
    });

    [Fact]
    public void Ranges_used_by_navigator_remain_valid_after_gap_insertion()
    {
        MediaRange[] ranges=[new(0,2),new(6,8)];
        Assert.True(MediaRanges.TryAddInGap(ranges,10,4,out var next,out int index));
        Assert.Equal(1,index);Assert.True(MediaRanges.IsValid(next,10));Assert.Equal(3,next.Length);
    }
}
