using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QuickClip.Media;
using QuickClip.NativeUi;
using Xunit.Abstractions;

namespace QuickClip.Tests;

// Diagnostic companion to the existing FINISH memory fixture. It does not
// change Editor production code, force GC, induce memory pressure, or turn
// an unsettled sample into a correctness/qualification threshold.
[Collection("WPF controls")]
public sealed class EditorRetentionDiagnosticsTests(ITestOutputHelper output)
{
    private sealed record Released(WeakReference Watch,WeakReference Editor,
        WeakReference Lane,WeakReference Peaks,WeakReference? Raster);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T typed)yield return typed;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Descendants<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Released Cycle(EditSourceInfo info,EditSelection selection,bool rasterize)
    {
        using var edit=new NativeEditView(info,selection,null!,"memory-fixture",default);
        var watch=new WatchView();
        void Layout(){watch.Measure(new Size(1200,720));watch.Arrange(new Rect(0,0,1200,720));watch.UpdateLayout();}
        watch.SetMode("Watch",null,false);Layout();
        watch.SetMode("Quick Edit",edit,false);Layout();
        watch.SetMode("Advanced",edit,false);Layout();
        var lane=Descendants<NativeWaveformLane>(edit.AdvancedTimeline)
            .Single(c=>AutomationProperties.GetAutomationId(c)=="StemLane0");
        float[] peaks=Enumerable.Range(0,768).Select(n=>(float)(n%40)/40).ToArray();
        lane.SetPeaks(peaks);
        lane.Measure(new Size(900,48));lane.Arrange(new Rect(0,0,900,48));lane.UpdateLayout();
        RenderTargetBitmap? bitmap=null;
        if(rasterize)
        {
            bitmap=new(1200,720,96,96,PixelFormats.Pbgra32);
            bitmap.Render(lane);
            Assert.True(lane.RetainedPeakAndBufferCount>768);
        }
        else Assert.True(lane.RetainedPeakAndBufferCount>=768);
        var released=new Released(new(watch),new(edit),new(lane),new(peaks),bitmap==null?null:new(bitmap));
        watch.SetMode("Quick Edit",edit,false);Layout();
        watch.ReleaseMediaSession();edit.Dispose();
        Assert.Equal(0,lane.RetainedPeakAndBufferCount);
        Assert.Null(edit.QuickLead.Content);
        Assert.Null(watch.EditSlot.Content);
        Assert.Null(watch.TransportHost.Content);
        Assert.Null(watch.SideHost.Content);
        return released;
    }

    private Task Measure(bool rasterize)=>NativeOverlayTests.Sta(async()=>
    {
        var info=new EditSourceInfo(12,640,360,[new(1,"Mic",1),new(2,"Desktop",2)]);
        var selection=new EditSelection([new(0,12)],null,[new(1,1),new(2,1)],"mp4","high",null);
        var released=new List<Released>();
        var samples=new List<object>();
        void Sample(string stage,int cycles)
        {
            var p=ProcessMemorySample.Capture();
            samples.Add(new{
                stage,cycles,privateBytes=p.PrivateBytes,workingSetBytes=p.WorkingSetBytes,
                managedBytes=GC.GetTotalMemory(false),p.GcHeapBytesAtLastGc,p.GcCommittedBytesAtLastGc,
                p.GcFragmentedBytesAtLastGc,p.ManagedAllocatedBytes,p.Gen2Collections,
                gen0=GC.CollectionCount(0),gen1=GC.CollectionCount(1),
                watchAlive=released.Count(x=>x.Watch.IsAlive),editorAlive=released.Count(x=>x.Editor.IsAlive),
                laneAlive=released.Count(x=>x.Lane.IsAlive),peaksAlive=released.Count(x=>x.Peaks.IsAlive),
                rasterAlive=released.Count(x=>x.Raster?.IsAlive==true)
            });
        }
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Sample("before",0);
        for(int i=0;i<8;i++)
        {
            released.Add(Cycle(info,selection,rasterize));
            // Let WPF consume actual queued layout/render work; do not induce GC.
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Sample("released",i+1);
        }
        await Task.Delay(1500);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Sample("idle-1500ms",8);
        // Weak liveness is observational only; absence of collection is not a leak.
        output.WriteLine("EDITOR_RETENTION "+JsonSerializer.Serialize(new{
            rasterize,cycleCount=8,rasterWidth=rasterize?1200:0,rasterHeight=rasterize?720:0,
            scope="offscreen WPF components; direct synthetic peaks bypass caches; no forced collection",
            samples
        }));
    });

    [Fact]
    public Task Layout_only_editor_cycles()=>Measure(false);

    [Fact]
    public Task Raster_editor_cycles()=>Measure(true);
}
