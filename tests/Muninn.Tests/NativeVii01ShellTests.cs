using Muninn.NativeUi;
using Muninn.Recording;

namespace Muninn.Tests;

public sealed class NativeVii01ShellTests
{
    [Fact]
    public async Task Resource_tooltip_survives_status_updates_and_clears_stale_metrics()
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{
            try
            {
                var status=new NativeCaptureStatus();
                status.UpdateDescription("Waiting for game");
                Assert.Equal("Waiting for game\nResource measurements unavailable",status.ToolTip);
                status.SetResourceDescription("CPU 12%  RAM 200 MiB  GPU 5%");
                status.UpdateDescription("Saving clip");
                Assert.Equal("Saving clip\nCPU 12%  RAM 200 MiB  GPU 5%",status.ToolTip);
                Assert.Equal("Saving clip",System.Windows.Automation.AutomationProperties.GetName(status));
                status.SetResourceDescription("Resource measurements unavailable");
                Assert.Equal("Saving clip\nResource measurements unavailable",status.ToolTip);
                status.UpdateDescription("Recording off");
                Assert.Equal("Recording off\nResource measurements unavailable",status.ToolTip);
                done.SetResult();
            }
            catch(Exception ex){done.SetException(ex);}
        }){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public void Save_failure_history_retains_complete_details_and_distinct_occurrences()
    {
        var history=new ShellActivityHistory();
        var detail=new string('x',800)+" - actual failure";
        var first=history.RecordSaveFailed(new(detail,false));
        var second=history.RecordSaveFailed(new(detail,false));
        Assert.NotNull(first);Assert.NotNull(second);Assert.NotEqual(first,second);
        Assert.Null(history.RecordSaveFailed(new("nothing recording",true)));
        var rows=history.Snapshot(ShellEventFilter.Failures);
        Assert.Equal(2,rows.Length);
        Assert.Equal(second,rows[0].Id);
        Assert.Equal(detail,rows[0].Detail);
        Assert.Equal(first,rows[1].Id);
    }

    [Fact]
    public void Update_availability_is_deduplicated_and_errors_can_recur()
    {
        var history=new ShellActivityHistory();
        var first=history.ObserveUpdate("2.0",null);
        Assert.NotNull(first);
        history.ObserveUpdate(null,"offline");
        history.ObserveUpdate(null,"offline");
        var newer=history.ObserveUpdate("3.0",null);
        Assert.NotEqual(first,newer);
        Assert.Equal(newer,history.ObserveUpdate("3.0",null));
        history.ObserveUpdate(null,"offline");
        // One pinned availability row (the newest release) and one collapsed failure row.
        var rows=history.Snapshot(ShellEventFilter.Updates);
        Assert.Equal(2,rows.Length);
        Assert.True(rows[0].Pinned);Assert.Equal("Update 3.0 available",rows[0].Title);
        Assert.Equal(2,rows[1].Count);
        Assert.Equal("Not checked yet",NativeActivityPanel.FormatUpdateState(true,true,false,null,null,false));
        Assert.Equal("Checking for updates...",NativeActivityPanel.FormatUpdateState(true,true,true,null,null,false));
        Assert.Equal("No update available",NativeActivityPanel.FormatUpdateState(true,true,false,null,null,true));
        Assert.Contains("offline",NativeActivityPanel.FormatUpdateState(true,true,false,null,"offline",true));
        Assert.Contains("protected preview",NativeActivityPanel.FormatUpdateState(false,true,false,"2.0",null,true));
    }

    [Fact]
    public void Resource_status_distinguishes_residency_commit_and_unknown()
    {
        const long m=1048576;
        var sample=new LiveResourceSampler.Sample(12,300*m,5,1,20,800*m,2000*m,400*m,200*m,
            [new(true,"parent",200*m,250*m,150*m),new(false,"helper",100*m,150*m,null)]);
        var value=NativeSettingsView.FormatResourceStatus(sample);
        Assert.Contains("Private working set (resident RAM): 200 MiB",value);
        Assert.Contains("Private bytes (private commit): 300 MiB",value);
        Assert.Contains("Working set sum (shared pages may be counted twice): 400 MiB",value);
        Assert.Contains("Parent parent: private WS 150 MiB",value);
        Assert.Contains("Helper helper: private WS Unavailable",value);
        Assert.Contains("CPU (machine-normalized owned tree): 12%",value);
        Assert.Contains("GPU (busiest owned engine): 5%",value);
        var unavailable=NativeSettingsView.FormatResourceStatus(null);
        Assert.Contains("Private working set (resident RAM): Unavailable",unavailable);
        Assert.Contains("Owned helpers: Unavailable",unavailable);
    }
}
