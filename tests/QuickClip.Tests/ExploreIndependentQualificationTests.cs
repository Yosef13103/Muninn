using System.Reflection;
using System.ComponentModel;
using System.Windows.Input;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using QuickClip.NativeUi;
using QuickClip.Recording;
using QuickClip.Web;
using Xunit.Abstractions;

namespace QuickClip.Tests;

// Independent owner-Explore qualification, no Show(), HWND, OS input, device
// enumeration, media player, capture or owner settings. The existing STA fixture
// supplies the dispatcher. Integrate with reviewed feature repairs, not alone
// as evidence of a fixed baseline.
[Collection("WPF controls")]
public sealed class ExploreIndependentQualificationTests(ITestOutputHelper output)
{
    private const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    private static void Set(NativeWindow w,string name,object value)=>typeof(NativeWindow).GetField(name,Hidden)!.SetValue(w,value);
    private static object? Call(NativeWindow w,string name,params object[] args)=>typeof(NativeWindow).GetMethod(name,Hidden)!.Invoke(w,args);
    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach(var item in Walk(child))yield return item;
    }
    private static T Find<T>(DependencyObject root,string id) where T:DependencyObject=>
        Walk(root).OfType<T>().Single(x=>AutomationProperties.GetAutomationId(x)==id);
    private static Rect Bounds(FrameworkElement e,Visual root)=>e.TransformToAncestor(root).TransformBounds(new Rect(e.RenderSize));
    private static void Arrange(FrameworkElement root,double width,double height)
    {root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();}
    private static Task Drain()=>Dispatcher.CurrentDispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle).Task;

    [Fact]
    public Task EX_E08_media_selector_center_is_independent_of_metadata_and_workspace()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);Assert.False(NativeWindow.LiveRecorderAllowed);
        var w=new NativeWindow();
        try
        {
            var root=(FrameworkElement)w.Content;
            var header=(FrameworkElement)w.FindName("MediaHeader");
            var modes=(ContentControl)w.FindName("MediaModes");
            var errors=new List<string>();
            FrameworkElement? stable=null;
            foreach(var width in new[]{1920d,1440,900,1440})
            foreach(var mode in new[]{"Watch","Quick Edit","Advanced"})
            {
                w.Width=width;w.Height=800;
                Set(w,"page",mode=="Watch"?"Player":"Editor");Set(w,"mode",mode);
                Call(w,"ApplyViewport",false);Call(w,"ShowMediaHeader",true);
                foreach(var (id,title,game) in new[]{
                    ("short","A","Game"),
                    ("long","An exceptionally long captured clip title with changing metadata","Long asymmetric game name")})
                {
                    Set(w,"activeClip",new ClipDto(id,title,game,"2026-11-30T00:00:00Z",3,123,false,false,[],null));
                    Call(w,"BuildMediaHeader");Arrange(root,width,800);await Drain();Arrange(root,width,800);
                    var selector=Assert.IsAssignableFrom<FrameworkElement>(modes.Content);
                    if(stable is null)stable=selector;else Assert.Same(stable,selector);
                    Assert.True(selector.ActualWidth>0&&selector.ActualHeight>0);
                    var box=Bounds(selector,header);
                    double delta=box.X+box.Width/2-header.ActualWidth/2;
                    var message=$"{width}/{mode}/{id}: header={header.ActualWidth:F2}, selector={box}, centerError={delta:F2}";
                    output.WriteLine(message);
                    Assert.InRange(box.Left,-1,header.ActualWidth);Assert.InRange(box.Right,0,header.ActualWidth+1);
                    var buttons=Walk(selector).OfType<Button>().Where(b=>AutomationProperties.GetAutomationId(b).StartsWith("Mode",StringComparison.Ordinal)).ToArray();
                    Assert.Equal(3,buttons.Length);
                    foreach(var button in buttons)
                    {
                        Assert.True(button.IsEnabled);
                        var b=Bounds(button,header);
                        Assert.True(b.Width>=24&&b.Height>=24&&b.Left>=-1&&b.Right<=header.ActualWidth+1,message);
                    }
                    if(width>=1440&&Math.Abs(delta)>1)errors.Add(message);
                }
            }
            Assert.True(errors.Count==0,"Wide selector is not centered in full header:\n"+string.Join("\n",errors));
        }
        finally{Set(w,"activeClip",null!);Call(w,"DisposeWindow");}
    });

    // WPF KeyEventArgs needs a PresentationSource, not an HWND. This test
    // supplies a disconnected source and never sends OS keyboard events.
    private sealed class DetachedKeySource:PresentationSource
    {
        public override Visual RootVisual{get;set;}=null!;
        public override bool IsDisposed=>false;
        protected override CompositionTarget GetCompositionTargetCore()=>null!;
    }

    [Fact]
    public Task EX_E02_space_preview_route_consumes_ordinary_button_focus_but_preserves_edit_controls()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);Assert.False(NativeWindow.LiveRecorderAllowed);
        var w=new NativeWindow();
        try
        {
            var root=(FrameworkElement)w.Content;
            var header=(FrameworkElement)w.FindName("MediaHeader");
            var identity=(Panel)w.FindName("MediaIdentity");
            var source=new DetachedKeySource{RootVisual=root};
            var errors=new List<string>();
            int routed=0;
            w.AddHandler(Keyboard.PreviewKeyDownEvent,new KeyEventHandler((_,_)=>routed++),true);
            foreach(var mode in new[]{"Watch","Quick Edit","Advanced"})
            {
                Set(w,"page",mode=="Watch"?"Player":"Editor");Set(w,"mode",mode);
                Set(w,"activeClip",new ClipDto("fixture","Fixture","Game","2026-11-30T00:00:00Z",3,123,false,false,[],null));
                Call(w,"ShowMediaHeader",true);Call(w,"BuildMediaHeader");Arrange(root,1440,800);
                var button=Find<Button>(header,"ClipTitle");
                var text=new TextBox{Text="fixture text"};var combo=new ComboBox{ItemsSource=new[]{"fixture"}};
                identity.Children.Add(text);identity.Children.Add(combo);
                bool Space(FrameworkElement target)
                {
                    FocusManager.SetFocusedElement(w,target);
                    Assert.Same(target,FocusManager.GetFocusedElement(w));
                    var e=new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.Space){RoutedEvent=Keyboard.PreviewKeyDownEvent};
                    int n=routed;target.RaiseEvent(e);
                    Assert.Equal(n+1,routed);
                    return e.Handled;
                }
                bool handled=Space(button),textHandled=Space(text),comboHandled=Space(combo);
                output.WriteLine($"{mode}: ordinary button={handled}, text={textHandled}, combo={comboHandled}; disconnected preview route only");
                if(!handled)errors.Add(mode);
                Assert.False(textHandled);Assert.False(comboHandled);
                identity.Children.Remove(text);identity.Children.Remove(combo);
                await Drain();
            }
            Assert.True(errors.Count==0,"Space was not consumed from ordinary focused button in "+string.Join(", ",errors));
        }
        finally{Set(w,"activeClip",null!);Call(w,"DisposeWindow");}
    });

    [Fact]
    public Task EX_U01_games_to_settings_never_exposes_old_heading_in_destination_transition()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);Assert.False(NativeWindow.LiveRecorderAllowed);
        var w=new NativeWindow();
        try
        {
            var root=(FrameworkElement)w.Content;w.Width=1440;w.Height=800;
            var header=(FrameworkElement)w.FindName("GalleryHeader");
            var heading=(Panel)w.FindName("Heading");
            var other=(ContentControl)w.FindName("OtherWorkspace");
            // Seed the previous Games visual state without starting discovery
            // or enumerating real games. Invoke the actual destination method.
            Set(w,"page","Games");heading.Children.Clear();heading.Children.Add(new TextBlock{Text="Games"});
            header.Visibility=Visibility.Collapsed;other.Content=new TextBlock{Text="Fixture prior Games content"};
            other.Visibility=Visibility.Visible;Grid.SetRow(other,0);Grid.SetRowSpan(other,2);
            Arrange(root,1440,800);
            int stale=0;
            var descriptor=DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty,header.GetType());
            EventHandler changed=(_,_)=>{
                if(header.Visibility==Visibility.Visible&&heading.Children.OfType<TextBlock>().Any(t=>t.Text=="Games"))
                {
                    stale++;
                    output.WriteLine($"stale Games header exposure: row={Grid.GetRow(other)}, span={Grid.GetRowSpan(other)}");
                }
            };
            descriptor.AddValueChanged(header,changed);
            try
            {
                await (Task)Call(w,"ShowNativeWorkspaceAsync","Settings")!;
                Arrange(root,1440,800);await Drain();Arrange(root,1440,800);
                Assert.IsType<NativeSettingsView>(other.Content);Assert.Equal(Visibility.Collapsed,header.Visibility);
                Assert.Equal(0,Grid.GetRow(other));Assert.Equal(2,Grid.GetRowSpan(other));
                output.WriteLine($"settled Settings correct; stale visibility transitions={stale}");
                Assert.Equal(0,stale);
            }
            finally{descriptor.RemoveValueChanged(header,changed);}
        }
        finally{Call(w,"DisposeWindow");}
    });

    [Fact]
    public Task EX_R03_delayed_apply_recovers_and_retries_same_draft_without_device_or_live_restart()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);Assert.False(NativeWindow.LiveRecorderAllowed);
        var settings=new AppSettings{UseAudioEndpoints=false,RecordMic=false,MicDeviceIds=[""]};
        var original=AudioRoutingPreferences.Read(settings).Copy();
        var model=new NativeSettingsModel("Dark",false,1,"Watch",60,[30,60],"Separate",["Separate"]);
        var view=new NativeSettingsView(model,_=>{},_=>{},_=>{},_=>{},_=>{},_=>{});
        var gate=new TaskCompletionSource<AudioRoutingApplyResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls=new List<(AudioRoutingPreferences Baseline,AudioRoutingPreferences Candidate)>();
        var panel=view.CreateAudioRoutingPanel(settings,null,(baseline,candidate,confirmedGeneration)=>{
            calls.Add((baseline.Copy(),candidate.Copy()));return gate.Task;
        },preview:true);
        var mode=Find<ComboBox>(panel,"AudioRoutingMode");mode.SelectedIndex=1;
        var apply=Find<Button>(panel,"AudioApplyRouting");
        var discard=Find<Button>(panel,"AudioDiscardRouting");
        Assert.True(apply.IsEnabled&&discard.IsEnabled);
        void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        foreach(var result in new[]{AudioRoutingApplyResult.CompanionBusy,AudioRoutingApplyResult.Rejected})
        {
            int n=calls.Count;Click(apply);Assert.Equal(n+1,calls.Count);
            Assert.False(apply.IsEnabled);Assert.False(discard.IsEnabled);
            Click(apply);Assert.Equal(n+1,calls.Count);
            Assert.True(original.Equivalent(AudioRoutingPreferences.Read(settings)));
            gate.SetResult(result);
            await Drain();
            Assert.True(apply.IsEnabled&&discard.IsEnabled);
            Assert.True(original.Equivalent(AudioRoutingPreferences.Read(settings)));
            Assert.Equal(1,mode.SelectedIndex);
            output.WriteLine($"{result}: one apply, preserved draft, controls recovered");
            gate=new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        Assert.True(calls[0].Baseline.Equivalent(calls[1].Baseline));
        Assert.True(calls[0].Candidate.Equivalent(calls[1].Candidate));
        Click(discard);Assert.Equal(0,mode.SelectedIndex);Assert.False(apply.IsEnabled);
    });

    [Fact]
    public Task EX_U04_actual_destructive_confirmation_keeps_actions_outside_overflow_body()=>NativeOverlayTests.Sta(async()=>{
        Assert.True(AppSettings.SaveDisabled);Assert.False(NativeWindow.LiveRecorderAllowed);
        var w=new NativeWindow();
        try
        {
            var root=(Grid)w.Content;w.Width=900;w.Height=620;
            var task=w.ConfirmOperationOverlayAsync("Delete fixture",
                string.Join("\n",Enumerable.Repeat("Long fixture explanation for an irreversible operation.",80)),
                "Delete",destructive:true);
            var layer=(Grid)root.Children[root.Children.Count-1];
            var session=(NativeOverlaySession)typeof(NativeWindow).GetField("activeOverlay",Hidden)!.GetValue(w)!;
            var cancel=Find<Button>(layer,"CancelOperation");
            var confirm=Find<Button>(layer,"ConfirmOperation");
            Arrange(root,900,620);
            Assert.False(session.RequestDismiss(true));Assert.False(task.IsCompleted);
            session.Busy=true;Assert.False(session.RequestDismiss(false));session.Busy=false;
            bool InBody(FrameworkElement item)
            {
                for(DependencyObject? p=item;p!=null;p=VisualTreeHelper.GetParent(p))
                    if(p is ScrollViewer)return true;
                return false;
            }
            bool cancelInBody=InBody(cancel),confirmInBody=InBody(confirm);
            output.WriteLine($"overflow: cancel={Bounds(cancel,root)} confirm={Bounds(confirm,root)} scroll ancestors={cancelInBody}/{confirmInBody}");
            cancel.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));Assert.False(await task);
            Assert.False(cancelInBody||confirmInBody,"Actual confirmation actions are inside scrolling body");
        }
        finally{Call(w,"DisposeWindow");}
    });
}
