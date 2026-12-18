using QuickClip.NativeUi;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class NativeOverlayTests
{
    [Fact]
    public async Task Dismissal_never_commits_or_interrupts_busy_work()
    {
        var session=new NativeOverlaySession();
        Assert.False(session.RequestDismiss(true));
        session.AllowOutsideDismiss=()=>true;session.Busy=true;
        Assert.False(session.RequestDismiss(true));Assert.False(session.RequestDismiss(false));
        Assert.False(session.Completion.IsCompleted);
        session.Busy=false;Assert.True(session.RequestDismiss(true));
        Assert.False(await session.Completion);
        session.Complete();Assert.False(await session.Completion);
    }

    [Theory]
    [InlineData(false,true)]
    [InlineData(true,false)]
    public Task Quit_does_not_discard_dirty_or_busy_overlay(bool busy,bool dirty)=>Sta(async()=>
    {
        var window=new NativeWindow();
        try
        {
            NativeOverlaySession? active=null;
            var pending=window.ShowInWindowOverlayAsync("Fixture",420,overlay=>{
                active=overlay;overlay.Busy=busy;overlay.AllowOutsideDismiss=()=>!dirty;
                return new TextBlock{Text="Fixture"};
            });
            Assert.False(await window.RequestCloseAsync());
            Assert.NotNull(active);
            Assert.False(active!.Completion.IsCompleted);
            active.Busy=false;
            Assert.True(active.RequestDismiss(false));
            Assert.Equal(false,await pending);
        }
        finally{typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);}
    });

    [Theory]
    [InlineData(true,false)]
    [InlineData(false,true)]
    public Task Quit_cancels_idle_confirmation_without_accepting_or_enabling_backdrop_dismissal(bool destructive,bool warning)=>Sta(async()=>
    {
        var window=new NativeWindow();
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        bool closed=false;
        window.Closed+=(_,_)=>closed=true;
        try
        {
            var pending=window.ConfirmOperationOverlayAsync("Fixture confirmation","No file will be modified.","Confirm",destructive,warning);
            var overlay=Assert.IsType<NativeOverlaySession>(typeof(NativeWindow).GetField("activeOverlay",flags)!.GetValue(window));
            Assert.False(overlay.RequestDismiss(true));
            Assert.False(pending.IsCompleted);
            Assert.True(await window.RequestCloseAsync());
            Assert.False(await pending);
            Assert.True(closed);
        }
        finally
        {
            if(!closed)typeof(NativeWindow).GetMethod("DisposeWindow",flags)!.Invoke(window,null);
        }
    });

    [Fact]
    public Task Opening_modal_cancels_pending_pinned_activity_restore()=>Sta(async()=>
    {
        var window=new NativeWindow();
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var pendingRestore=typeof(NativeWindow).GetField("activityRestorePending",flags)!;
        NativeOverlaySession? active=null;
        try
        {
            // Model the actual suspended state after deactivation; never show a desktop popup.
            pendingRestore.SetValue(window,true);
            var pending=window.ShowInWindowOverlayAsync("Fixture modal",420,overlay=>{
                active=overlay;return new TextBlock{Text="Modal owns input"};
            });
            Assert.False((bool)pendingRestore.GetValue(window)!);
            Assert.NotNull(active);
            Assert.True(active!.RequestDismiss(false));
            Assert.False(await pending);
            Assert.False((bool)pendingRestore.GetValue(window)!);
        }
        finally{typeof(NativeWindow).GetMethod("DisposeWindow",flags)!.Invoke(window,null);}
    });

    [Fact]
    public Task Centered_overlay_is_contained_and_restores_existing_controls()=>Sta(async()=>
    {
        var window=new NativeWindow();
        try
        {
            window.Width=900;window.Height=620;
            typeof(NativeWindow).GetMethod("ApplyViewport",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,[false]);
            var root=(Grid)window.Content;var children=root.Children.Cast<UIElement>().ToArray();
            var title=(FrameworkElement)window.FindName("TitleBar");
            var body=(FrameworkElement)window.FindName("Body");
            var theme=typeof(NativeWindow).GetMethod("SetTheme",BindingFlags.Instance|BindingFlags.NonPublic)!;
            NativeOverlaySession? active=null;
            var input=new TextBox{Text="Fixture title"};
            var pending=window.ShowInWindowOverlayAsync("Fixture dialog",420,session=>{
                active=session;session.InitialFocus=input;session.AllowOutsideDismiss=()=>input.Text=="Fixture title";
                var panel=new StackPanel();panel.Children.Add(new TextBlock{Text="Rename clip",FontSize=18});panel.Children.Add(input);
                var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};
                var cancel=new Button{Content="Cancel",Margin=new Thickness(0,0,6,0)};cancel.SetResourceReference(FrameworkElement.StyleProperty,"GhostButton");cancel.Click+=(_,_)=>session.RequestDismiss(false);
                var save=new Button{Content="Save"};save.SetResourceReference(FrameworkElement.StyleProperty,"PrimaryButton");save.Click+=(_,_)=>session.Complete();actions.Children.Add(cancel);actions.Children.Add(save);panel.Children.Add(actions);
                return panel;
            });
            Assert.NotNull(active);Assert.False(title.IsEnabled);Assert.False(body.IsEnabled);
            Assert.Equal(false,await window.ShowInWindowOverlayAsync("Nested",200,_=>new TextBlock()));
            var layer=Assert.IsType<Grid>(root.Children[root.Children.Count-1]);
            Assert.Equal("InWindowOverlay",AutomationProperties.GetAutomationId(layer));
            var card=Assert.IsAssignableFrom<Border>(layer.Children[1]);
            Assert.Equal("Fixture dialog",AutomationProperties.GetName(card));
            Assert.Equal(KeyboardNavigationMode.Cycle,KeyboardNavigation.GetTabNavigation(card));
            Assert.True(System.Windows.Shell.WindowChrome.GetIsHitTestVisibleInChrome(layer));
            foreach(var name in new[]{"Dark","Light","Onyx"})
            {
                theme.Invoke(window,[name]);
                root.Measure(new Size(900,620));root.Arrange(new Rect(0,0,900,620));root.UpdateLayout();
                var bounds=card.TransformToAncestor(root).TransformBounds(new Rect(0,0,card.ActualWidth,card.ActualHeight));
                Assert.InRange(bounds.Width,419,421);
                Assert.InRange(Math.Abs(bounds.X+bounds.Width/2-root.ActualWidth/2),0,1);
                Assert.InRange(Math.Abs(bounds.Y+bounds.Height/2-root.ActualHeight/2),0,1);
                Assert.InRange(bounds.Top,24,root.ActualHeight-24);
                var expected=name switch{"Light"=>Color.FromArgb(0x52,0x14,0x14,0x1e),"Onyx"=>Color.FromArgb(0xb3,0,0,0),_=>Color.FromArgb(0x99,5,5,8)};
                Assert.Equal(expected,Assert.IsType<SolidColorBrush>(((Border)layer.Children[0]).Background).Color);
                var dir=Environment.GetEnvironmentVariable("MUNINN_ENG_SCREENSHOTS");
                if(name=="Dark"&&Directory.Exists(dir))
                {
                    var bmp=new RenderTargetBitmap(900,620,96,96,PixelFormats.Pbgra32);bmp.Render(root);
                    var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));
                    using var file=File.Create(Path.Combine(dir!,"wave3-overlay-dark.png"));enc.Save(file);
                }
            }
            input.Text="Changed title";Assert.False(active!.RequestDismiss(true));
            active.Busy=true;Assert.False(active.RequestDismiss(false));active.Busy=false;
            Assert.True(active.RequestDismiss(false));Assert.False(await pending);
            Assert.True(title.IsEnabled);Assert.True(body.IsEnabled);
            Assert.Equal(children,root.Children.Cast<UIElement>().ToArray());
        }
        finally{typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);}
    });

    internal static async Task Sta(Func<Task> action, int timeoutSeconds = 25)
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{
            var dispatcher=Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async()=>{
                try{await action();done.TrySetResult();}catch(Exception e){done.TrySetException(e);}
                finally{dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);}
            }));
            Dispatcher.Run();
        }){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(timeoutSeconds));
    }
}
