using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Muninn.Media;
using Muninn.NativeUi;

namespace Muninn.Tests;

[Collection("WPF controls")]
public sealed class NativeRecoveryFeedbackTests
{
    [Fact]
    public Task Quit_cancels_idle_overlap_review_and_drains_recovery_before_close()=>NativeOverlayTests.Sta(async()=>
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var window=new NativeWindow();
        var type=typeof(NativeWindow);
        type.GetField("libraryReady",flags)!.SetValue(window,true);
        var confirming=new TaskCompletionSource<NativeOverlaySession>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool committed=false,closed=false;
        window.Closed+=(_,_)=>closed=true;
        Task? operation=null;
        try
        {
            operation=(Task)type.GetMethod("RunGalleryRecoveryAsync",flags)!.Invoke(window,["Fixture review",(Func<CancellationToken,Task<bool>>)(async ct=>{
                var accepted=await window.ShowInWindowOverlayAsync("Combine overlapping clips",420,overlay=>{
                    overlay.AllowOutsideDismiss=()=>true;
                    confirming.TrySetResult(overlay);
                    return new TextBlock{Text="Fixture review"};
                });
                committed=accepted==true;
                return committed;
            })])!;
            var overlay=await confirming.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True((bool)type.GetField("libraryMutation",flags)!.GetValue(window)!);
            Assert.True(await window.RequestCloseAsync().WaitAsync(TimeSpan.FromSeconds(5)));
            await operation.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(closed);
            Assert.False(committed);
            Assert.Equal(false,await overlay.Completion);
            Assert.False((bool)type.GetField("libraryMutation",flags)!.GetValue(window)!);
        }
        finally
        {
            if(!closed)type.GetMethod("DisposeWindow",flags)!.Invoke(window,null);
            if(operation!=null)await operation.WaitAsync(TimeSpan.FromSeconds(5));
        }
    });

    [Fact]
    public Task Jobs_observes_confirmed_work_without_opening_during_planning_or_confirmation()=>NativeOverlayTests.Sta(async()=>
    {
        const BindingFlags privateInstance=BindingFlags.Instance|BindingFlags.NonPublic;
        var window=new NativeWindow();
        var type=typeof(NativeWindow);
        var session=(NativeLibrarySession)type.GetField("session",privateInstance)!.GetValue(window)!;
        var root=(Grid)window.FindName("Root");
        int baseChildren=root.Children.Count;
        var navigate=type.GetMethod("Navigate",privateInstance)!;
        var run=type.GetMethod("RunGalleryRecoveryAsync",privateInstance)!;
        var observe=typeof(NativeLibrarySession).GetMethod("RunObservableGalleryJobAsync",privateInstance)!.MakeGenericMethod(typeof(bool));
        using var finishPlanning=new CancellationTokenSource();
        var planGate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirming=new TaskCompletionSource<NativeOverlaySession>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued=new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        MediaJobView? outcome=null;
        type.GetField("libraryReady",privateInstance)!.SetValue(window,true);
        Task? operation=null;
        try
        {
            operation=(Task)run.Invoke(window,["Planning fixture clips",(Func<CancellationToken,Task<bool>>)(async ct =>
            {
                await planGate.Task.WaitAsync(finishPlanning.Token);
                if(await window.ShowInWindowOverlayAsync("Confirm fixture",420,overlay=>{
                    confirming.TrySetResult(overlay);
                    return new TextBlock{Text="Verified replay fixture"};
                })!=true)return false;
                return await (Task<bool>)observe.Invoke(session,[(Func<Task<bool>>)(async()=>{
                    var submission=MediaJobs.Current.SubmitReplayUnion("2 verified replay clips",async(job,token)=>{
                        job.Validating();
                        await Task.Delay(Timeout.Infinite,token);
                        throw new InvalidOperationException("Fixture work must end by cancellation.");
                    });
                    using var cancel=ct.Register(()=>MediaJobs.Current.Cancel(submission.Id));
                    queued.TrySetResult(submission.Id);
                    outcome=await submission.Completion;
                    return false;
                }),ct])!;
            })])!;
            navigate.Invoke(window,["Jobs"]);
            Assert.Equal(baseChildren,root.Children.Count);
            planGate.SetResult();
            var confirmation=await confirming.Task.WaitAsync(TimeSpan.FromSeconds(5));
            navigate.Invoke(window,["Jobs"]);
            Assert.Equal("Confirm fixture",AutomationProperties.GetName((DependencyObject)root.Children[baseChildren]));
            confirmation.Complete();
            Guid job=await queued.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(session.MutationActive&&session.ObservableGalleryJob);
            navigate.Invoke(window,["Settings"]);
            Assert.Equal(baseChildren,root.Children.Count);
            navigate.Invoke(window,["Jobs"]);
            var layer=Assert.IsType<Grid>(root.Children[baseChildren]);
            var card=Assert.IsAssignableFrom<Border>(layer.Children[1]);
            var jobs=Assert.IsType<DockPanel>(card.Child);
            jobs.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.Equal("JobsWorkspace",AutomationProperties.GetAutomationId(jobs));
            Assert.False(Find<Button>(jobs,"RecheckRecovery").IsEnabled);
            Assert.False(Find<Button>(jobs,"ClearCompletedJobs").IsEnabled);
            foreach(double width in new[]{900d,620d})
            {
                root.Measure(new Size(width,620));root.Arrange(new Rect(0,0,width,620));root.UpdateLayout();
                var cancel=Find<Button>(jobs,"CancelJob"+job.ToString("N"));
                var bounds=cancel.TransformToAncestor(card).TransformBounds(new Rect(0,0,cancel.ActualWidth,cancel.ActualHeight));
                Assert.InRange(bounds.Right,24,card.ActualWidth);
                Assert.InRange(cancel.ActualHeight,27,40);
                // Footer buttons never touch: the standard 8px gap, one shared height and baseline, hit targets intact.
                var clear=Find<Button>(jobs,"ClearCompletedJobs");var recheck=Find<Button>(jobs,"RecheckRecovery");
                var clearBox=clear.TransformToAncestor(card).TransformBounds(new Rect(clear.RenderSize));
                var recheckBox=recheck.TransformToAncestor(card).TransformBounds(new Rect(recheck.RenderSize));
                Assert.Equal(clear.ActualHeight,recheck.ActualHeight,1);
                if(Math.Abs(clearBox.Top-recheckBox.Top)<1)Assert.True(recheckBox.Left-clearBox.Right>=7.5,$"{width}: footer buttons are {recheckBox.Left-clearBox.Right}px apart");
                else Assert.True(recheckBox.Top-clearBox.Bottom>=0,$"{width}: wrapped footer buttons overlap");
                if(Environment.GetEnvironmentVariable("MUNINN_ENG_SCREENSHOTS") is {} output)
                {
                    var bitmap=new RenderTargetBitmap((int)width,620,96,96,PixelFormats.Pbgra32);bitmap.Render(root);
                    var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var file=File.Create(Path.Combine(output,$"jobs-detached-{width}.png"));encoder.Save(file);
                }
            }
            Find<Button>(jobs,"CancelJob"+job.ToString("N")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await operation.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(MediaJobState.Cancelled,outcome!.State);
            Assert.False(session.MutationActive||session.ObservableGalleryJob);
            jobs.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            Find<Button>(jobs,"CloseJobs").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await System.Windows.Threading.Dispatcher.Yield();
            Assert.Equal(baseChildren,root.Children.Count);
        }
        finally
        {
            finishPlanning.Cancel();
            type.GetMethod("DisposeWindow",privateInstance)!.Invoke(window,null);
            if(operation!=null)await operation.WaitAsync(TimeSpan.FromSeconds(5));
            if(queued.Task.IsCompletedSuccessfully)MediaJobs.Current.DismissTerminal(queued.Task.Result);
        }
    });

    private static T Find<T>(DependencyObject root,string id) where T:FrameworkElement
    {
        return Visuals(root).OfType<T>().Single(element=>AutomationProperties.GetAutomationId(element)==id);
        static IEnumerable<DependencyObject> Visuals(DependencyObject node)
        {
            yield return node;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                foreach(var child in Visuals(VisualTreeHelper.GetChild(node,i)))yield return child;
        }
    }

    [Fact]
    public Task Completed_or_cancelled_recovery_never_publishes_stale_busy_feedback()=>NativeOverlayTests.Sta(async()=>{
        // Dispatcher continuation is queued after the deadline; completed work
        // cancels feedback before that continuation is allowed to publish.
        using var stop=new CancellationTokenSource();
        var delay=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int published=0;
        var pending=NativeWindow.PublishDelayedRecoveryFeedbackAsync(delay.Task,stop.Token,()=>published++);
        delay.SetResult();
        stop.Cancel();
        await pending;
        Assert.Equal(0,published);

        using var cancelled=new CancellationTokenSource();
        var interrupted=Task.Delay(TimeSpan.FromMinutes(1),cancelled.Token);
        var fast=NativeWindow.PublishDelayedRecoveryFeedbackAsync(interrupted,cancelled.Token,()=>published++);
        cancelled.Cancel();await fast;
        Assert.Equal(0,published);

        using var slow=new CancellationTokenSource();
        var deadline=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var busy=NativeWindow.PublishDelayedRecoveryFeedbackAsync(deadline.Task,slow.Token,()=>published++);
        Assert.Equal(0,published);deadline.SetResult();await busy;
        Assert.Equal(1,published);
    });
}
