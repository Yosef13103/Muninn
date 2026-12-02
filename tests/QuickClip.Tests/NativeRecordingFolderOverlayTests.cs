using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QuickClip.NativeUi;
using QuickClip.Recording;
using Button = System.Windows.Controls.Button;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class NativeRecordingFolderOverlayTests
{
    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var item in Walk(child)) yield return item;
    }
    private static T Find<T>(DependencyObject root,string id) where T:DependencyObject =>
        Walk(root).OfType<T>().Single(e=>AutomationProperties.GetAutomationId(e)==id);
    private static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    private static NativeOverlaySession Active(NativeWindow window)=>
        (NativeOverlaySession)typeof(NativeWindow).GetField("activeOverlay",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!;
    private static void Dispose(NativeWindow window)=>
        typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);
    private static async Task Drain()=>await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

    [Fact]
    public Task Folder_control_guards_picker_consent_and_pending_save_and_reads_actual_destination()=>NativeOverlayTests.Sta(async()=>
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(NativeWindow.LiveRecorderAllowed);
        var settings=AppSettings.Current;
        var model=new NativeSettingsModel("Dark",false,1,"Watch",settings.RecordFps,RecordingPresets.FrameRates.ToArray(),"Separate",["Separate"]);
        var view=new NativeSettingsView(model,_=>{},_=>{},_=>{},_=>{},_=>{},_=>{});
        string current="fixture-old",next="fixture-new";
        bool allowed=true;
        string? picked=next;
        int picks=0,confirms=0,saves=0,refreshes=0;
        var consent=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var save=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var panel=view.CreateRecordingFolderControls(()=>allowed,()=>current,
            original=>{Assert.Equal(current,original);picks++;return Task.FromResult<string?>(picked);},
            requested=>{Assert.Equal(next,requested);confirms++;return consent.Task;},
            (expected,requested)=>{Assert.Equal(current,expected);Assert.Equal(next,requested);saves++;return save.Task;},
            ()=>refreshes++);
        var choose=Find<Button>(panel,"ChooseRecordingFolder");
        var location=Find<TextBlock>(panel,"RecordingFolderLocation");
        var result=Find<TextBlock>(panel,"RecordingFolderResult");
        void Reset(){consent=new(TaskCreationOptions.RunContinuationsAsynchronously);save=new(TaskCreationOptions.RunContinuationsAsynchronously);}
        picked=null;Click(choose);Assert.Equal(1,picks);Assert.Equal(0,confirms);Assert.True(choose.IsEnabled);
        picked=next;Click(choose);Click(choose);
        Assert.Equal(2,picks);Assert.Equal(1,confirms);Assert.False(choose.IsEnabled);
        consent.SetResult(false);await Drain();
        Assert.True(choose.IsEnabled);Assert.Equal(0,saves);
        Reset();Click(choose);current="fixture-changed";consent.SetResult(true);await Drain();
        Assert.Equal(0,saves);Assert.Equal(current,location.Text);Assert.Contains("changed",result.Text);
        Reset();Click(choose);allowed=false;consent.SetResult(true);await Drain();Assert.Equal(0,saves);
        allowed=true;Reset();Click(choose);consent.SetResult(true);await Drain();Assert.Equal(1,saves);
        Assert.False(choose.IsEnabled);Click(choose);Assert.Equal(1,saves);
        save.SetResult(false);await Drain();Assert.Equal(current,location.Text);Assert.Contains("not confirmed",result.Text);Assert.Equal(0,refreshes);
        Reset();Click(choose);consent.SetResult(true);await Drain();save.SetException(new IOException("fixture"));await Drain();
        Assert.True(choose.IsEnabled);Assert.Contains("Could not verify",result.Text);Assert.Equal(0,refreshes);
        Reset();Click(choose);consent.SetResult(true);await Drain();current=next;save.SetResult(true);await Drain();
        Assert.Equal(next,location.Text);Assert.Contains("saved",result.Text);Assert.Equal(1,refreshes);Assert.True(choose.IsEnabled);
    });

    [Fact]
    public Task Native_picker_selection_cancel_and_confirmation_persist_disposable_destination()=>NativeOverlayTests.Sta(async()=>
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(NativeWindow.LiveRecorderAllowed);
        var root=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"folder-overlay-"+Guid.NewGuid().ToString("N")[..8])).FullName;
        var old=Directory.CreateDirectory(Path.Combine(root,"old")).FullName;
        var next=Directory.CreateDirectory(Path.Combine(root,"new")).FullName;
        var fixture=Path.Combine(root,"settings.json");
        var settings=new AppSettings { ClipsFolder=old, AdditionalClipSources=[] };
        File.WriteAllText(fixture,settings.ToJson());
        var window=new NativeWindow();
        try
        {
            var model=new NativeSettingsModel("Dark",false,1,"Watch",settings.RecordFps,RecordingPresets.FrameRates.ToArray(),"Separate",["Separate"]);
            var view=new NativeSettingsView(model,_=>{},_=>{},_=>{},_=>{},_=>{},_=>{});
            int persisted=0,refreshes=0;
            string? picked=null;
            var panel=view.CreateRecordingFolderControls(()=>true,()=>settings.ClipsFolder,
                original=>view.ChooseRecordingFolderAsync(window,original,_=>picked),
                requested=>window.ConfirmOperationOverlayAsync("Change recordings location?",requested,
                    "Change and keep old folder",warning:true,confirmId:"ConfirmRecordingFolderChange"),
                (expected,requested)=>Task.Run(()=>Recorder.TryChangeRecordingFolder(settings,requested,s=>
                {File.WriteAllText(fixture,s.ToJson());persisted++;return true;},expected)),
                ()=>refreshes++);
            var choose=Find<Button>(panel,"ChooseRecordingFolder");
            var tree=(DependencyObject)window.Content;
            async Task Until(Func<bool> condition)
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while(!condition()) await Task.Delay(10,timeout.Token);
            }
            Click(choose);
            await Until(()=>choose.IsEnabled);
            Assert.Equal(old,AppSettings.Parse(File.ReadAllText(fixture)).ClipsFolder);
            Assert.Equal(0,persisted);
            picked=next;
            Click(choose);
            await Until(()=>Walk(tree).OfType<Button>().Any(b=>AutomationProperties.GetAutomationId(b)=="ConfirmRecordingFolderChange"));
            Click(Find<Button>(tree,"ConfirmRecordingFolderChange"));
            await Until(()=>choose.IsEnabled);
            var reloaded=AppSettings.Parse(File.ReadAllText(fixture));
            Assert.Equal(next,reloaded.ClipsFolder);
            Assert.Equal(new[]{old},reloaded.AdditionalClipSources);
            Assert.Equal(1,persisted);
            Assert.Equal(1,refreshes);
            Assert.False(Recorder.TryChangeRecordingFolder(settings,old,_=>throw new Exception("Stale command must not persist"),old));
            Assert.Equal(next,settings.ClipsFolder);
            Assert.Throws<ArgumentException>(()=>NativeSettingsView.InspectRecordingFolder(@"\\server\share",true));
            Assert.Throws<ArgumentException>(()=>NativeSettingsView.InspectRecordingFolder(Path.GetPathRoot(root)!,true));
            Assert.True(Directory.Exists(old));
            Assert.Empty(Directory.EnumerateFiles(next));
        }
        finally { Dispose(window); Directory.Delete(root,true); }
    });

    [Fact]
    public Task Warning_overlay_blocks_scrim_and_consumes_window_escape_even_before_initial_focus()=>NativeOverlayTests.Sta(async()=>
    {
        var window=new NativeWindow();
        try
        {
            // No physical input or shown window. Raise the routed event on the
            // owning window itself, modelling the pre-initial-focus interval.
            using var presentation=new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Muninn detached key fixture"){Width=1,Height=1,WindowStyle=unchecked((int)0x80000000)});
            void Escape(bool handled)
            {
                var input=new KeyEventArgs(Keyboard.PrimaryDevice,presentation,Environment.TickCount,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent};
                window.RaiseEvent(input);
                Assert.Equal(handled,input.Handled);
            }
            var pending=window.ConfirmOperationOverlayAsync("Change recordings location?","New clips will use the selected fixture folder. Existing recordings stay in place.","Change and keep old folder",warning:true,confirmId:"ConfirmRecordingFolderChange");
            var active=Active(window);
            Assert.Equal("CancelOperation",AutomationProperties.GetAutomationId(active.InitialFocus!));
            Assert.False(active.RequestDismiss(true));
            active.Busy=true;Escape(true);Assert.False(pending.IsCompleted);
            active.Busy=false;Escape(true);Assert.False(await pending);
            Assert.True(((FrameworkElement)window.FindName("Body")).IsEnabled);
            // Outside a modal the Gallery owns Escape again; do not assume it is unhandled.
            foreach(var name in new[]{"Dark","Light"})
            {
                typeof(NativeWindow).GetMethod("SetTheme",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,[name]);
                var confirm=window.ConfirmOperationOverlayAsync("Change recordings location?","New clips will use this folder:\nFixture recordings\n\nExisting recordings stay in place and the previous folder remains a Gallery source.","Change and keep old folder",warning:true,confirmId:"ConfirmRecordingFolderChange");
                var root=(Grid)window.Content;root.Measure(new Size(900,620));root.Arrange(new Rect(0,0,900,620));root.UpdateLayout();
                var layer=(Grid)root.Children[root.Children.Count-1];var card=(Border)layer.Children[1];
                var bounds=card.TransformToAncestor(root).TransformBounds(new Rect(card.RenderSize));
                Assert.InRange(Math.Abs(bounds.X+bounds.Width/2-root.ActualWidth/2),0,1);
                Assert.InRange(Math.Abs(bounds.Y+bounds.Height/2-root.ActualHeight/2),0,1);
                var dir=Environment.GetEnvironmentVariable("MUNINN_ENG_SCREENSHOTS");
                if(Directory.Exists(dir))
                {
                    var bmp=new RenderTargetBitmap(900,620,96,96,PixelFormats.Pbgra32);bmp.Render(root);
                    var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));
                    using var file=File.Create(Path.Combine(dir!,"w07-folder-warning-"+name+".png"));enc.Save(file);
                }
                Click(Find<Button>(layer,"ConfirmRecordingFolderChange"));Assert.True(await confirm);
            }
            await Drain();
        }
        finally{Dispose(window);}
    });
}
