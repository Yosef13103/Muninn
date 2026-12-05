using System.Windows;
using System.Windows.Controls;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private TextBlock? liveResourceLabel;
    private LiveResourceSampler? liveSampler;
    private Task<LiveResourceSampler.Sample>? livePending;
    private long liveSampleAt; private Task? liveRetiring;
    private LiveResourceSampler.Sample? lastLiveResources;
    private void PollLiveResources()
    {
        if(closed||!LiveRecorderAllowed||!IsVisible||WindowState==WindowState.Minimized||capturePill==null){if(liveSampler!=null)StopLiveResources();return;}if(liveRetiring is {IsCompleted:false})return;liveRetiring=null;
        if(livePending is { IsCompleted:true } done)
        {
            livePending=null;
            if(done.IsCompletedSuccessfully)
            {
                var value=done.Result;
                lastLiveResources=value;
                if(OtherWorkspace.Content is NativeSettingsView settings)settings.RefreshResourceStatus(value);
                string P(double? n)=>n is double v?$"{v:0.#}%":"N/A";
                string M(long? n)=>n is long v?$"{v/1048576d:0} MiB":"N/A";
                string summary=$"CPU {P(value.CpuPercent)}  RAM {M(value.PrivateWorkingSetBytes)}  GPU {P(value.GpuPercent)}";
                if(liveResourceLabel!=null)liveResourceLabel.Text=summary;
                string resourceDescription="Muninn + "+value.Helpers+" owned helpers: "+summary+
                    "\nGPU: busiest owned GPU engine; RAM: private working set (resident, excludes shared pages)"+
                    "\nSystem: CPU "+P(value.SystemCpuPercent)+", physical RAM "+M(value.SystemUsedBytes)+" / "+M(value.SystemTotalBytes)+
                    "\nRecorder actual FPS/dropped frames: N/A";
                UpdateLiveResourceTooltip(resourceDescription);
            }
            else
            {
                _=done.Exception;
                lastLiveResources=null;
                if(OtherWorkspace.Content is NativeSettingsView settings)settings.RefreshResourceStatus(null);
                if(liveResourceLabel!=null)liveResourceLabel.Text="CPU N/A  RAM N/A  GPU N/A";
                UpdateLiveResourceTooltip("Resource measurements unavailable");
            }
        }
        long now=Environment.TickCount64;
        if(livePending!=null||now-liveSampleAt<2000)return;
        liveSampleAt=now;
        liveSampler??=new();
        var sampler=liveSampler;
        livePending=Task.Run(sampler.Read);
    }
    private void UpdateLiveResourceTooltip(string description)
    {
        capturePill?.SetResourceDescription(description);
        if(liveResourceLabel!=null)liveResourceLabel.ToolTip=description;
    }
    private void StopLiveResources()
    {
        var sampler=liveSampler;var pending=livePending;
        liveSampler=null;livePending=null;lastLiveResources=null;liveSampleAt=0;
        if(liveResourceLabel!=null)liveResourceLabel.Text="CPU N/A  RAM N/A  GPU N/A";
        UpdateLiveResourceTooltip("Resource measurements unavailable");
        if(OtherWorkspace.Content is NativeSettingsView settings)settings.RefreshResourceStatus(null);
        if(sampler==null)return;
        if(pending==null)sampler.Dispose();
        else liveRetiring=pending.ContinueWith(task=>{_=task.Exception;sampler.Dispose();},TaskScheduler.Default);
    }
}
