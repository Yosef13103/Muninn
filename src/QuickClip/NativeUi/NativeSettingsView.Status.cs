using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuickClip.Recording;

namespace QuickClip.NativeUi;

internal sealed partial class NativeSettingsView
{
    private TextBlock[]? resourceValues;
    private TextBlock? recordingStatus;
    private bool recordingStatusPending;
    private TextBlock? resourceProcesses;
    private FrameworkElement? resourceCards;
    private void BuildResourceStatus(Panel page)
    {
        var section=Section(page,"status","Status","Live resource usage of Muninn and its owned helpers.");
        var recording=Group(section,"Current recording");
        recordingStatus=Note("Recording status unavailable.");
        AutomationProperties.SetAutomationId(recordingStatus,"StatusRecording");
        AddRow(recording,recordingStatus,"Recording state","Actual capture source, quality and frame rate.");
        var group=Group(section,"Resource usage");
        var panel=new NativeSettingsColumnsPanel{MinColumnWidth=180,MaxColumns=4,ColumnGap=8,RowGap=8};
        resourceCards=panel;
        AutomationProperties.SetAutomationId(panel,"StatusResources");
        var definitions=new (string Label,string Detail)[]
        {
            ("CPU","Owned processes - all logical cores"),
            ("GPU","Busiest engine - owned processes"),
            ("Private RAM","Resident private working set"),
            ("Private commit","Private bytes - not resident RAM"),
            ("Total working set","Shared pages may be counted twice"),
            ("System CPU","All processes"),
            ("System RAM","Physical memory used / total"),
            ("Owned helpers","Tracked child processes")
        };
        resourceValues=new TextBlock[definitions.Length];
        for(int i=0;i<definitions.Length;i++)
        {
            var words=new StackPanel();
            words.Children.Add(Text(definitions[i].Label,"Fg2",11,FontWeights.SemiBold));
            var value=Text("Unavailable","Fg1",18,FontWeights.SemiBold);
            value.Margin=new Thickness(0,5,0,5);
            AutomationProperties.SetAutomationId(value,"StatusMetric"+i);
            AutomationProperties.SetName(value,definitions[i].Label);
            resourceValues[i]=value;words.Children.Add(value);
            words.Children.Add(Note(definitions[i].Detail));
            var card=new Border{Child=words,Padding=new Thickness(12),CornerRadius=new CornerRadius(8),BorderThickness=new Thickness(1)};
            card.SetResourceReference(Border.BackgroundProperty,"Raised");
            card.SetResourceReference(Border.BorderBrushProperty,"Line2");
            panel.Children.Add(card);
        }
        AddRow(group,panel,"Resource measurements","Live sampler; unavailable readings are not zero.",visual:true);
        var processes=Group(section,"Owned process memory");
        resourceProcesses=Note("");
        AutomationProperties.SetAutomationId(resourceProcesses,"StatusProcesses");
        AddRow(processes,resourceProcesses,"Per-process memory","Private working set, private commit, total working set");
        
        RefreshResourceStatus(null);
    }

    internal static string FormatResourceStatus(LiveResourceSampler.Sample? sample)
    {
        static string P(double? value)=>value is double v?$"{v:0.#}%":"Unavailable";
        static string M(long? value)=>value is long v?$"{v/1048576d:0.#} MiB":"Unavailable";
        var s=sample.GetValueOrDefault();
        var lines=new List<string>{
            $"CPU (machine-normalized owned tree): {P(s.CpuPercent)}",
            $"GPU (busiest owned engine): {P(s.GpuPercent)}",
            $"Private working set (resident RAM): {M(s.PrivateWorkingSetBytes)}",
            $"Private bytes (private commit): {M(s.PrivateBytes)}",
            $"Working set sum (shared pages may be counted twice): {M(s.WorkingSetBytes)}",
            $"System CPU: {P(s.SystemCpuPercent)}",
            $"System physical RAM: {M(s.SystemUsedBytes)} / {M(s.SystemTotalBytes)}",
            sample.HasValue?$"Owned helpers: {s.Helpers}":"Owned helpers: Unavailable",
            "Per-process memory:"
        };
        if(s.Processes is not { Count:>0 } processes)lines.Add("Unavailable");
        else foreach(var p in processes.OrderByDescending(p=>p.IsParent))
            lines.Add($"{(p.IsParent?"Parent":"Helper")} {p.Name}: private WS {M(p.PrivateWorkingSetBytes)}, private commit {M(p.PrivateBytes)}, WS {M(p.WorkingSetBytes)}");
        return string.Join("\n",lines);
    }
    internal static string FormatRecordingStatus(RecorderDiagnosticsSnapshot snapshot)
    {
        if(snapshot.Busy)return "Recorder busy - refreshing.";
        if(snapshot.State is not {} state)return snapshot.Message??"Recording status unavailable.";
        if(!state.Running)return $"{state.Mode} - {state.Summary}";
        string quality=snapshot.ActiveVideo is {} active?$"{active.Quality} quality / {active.Fps} FPS target":"Active quality unavailable";
        string output=snapshot.Stats is {} stats&&stats.Running!=0
            ?$"{stats.Width} x {stats.Height} / {stats.Fps:0.#} FPS measured":"Output measurements unavailable";
        return $"Recording - {state.Summary}\n{quality}\n{output}";
    }
    private async Task RefreshRecordingStatusAsync()
    {
        if(recordingStatusPending||recordingStatus==null||!IsLoaded||!IsVisible||
            !recordingStatus.IsVisible||!NativeWindow.LiveRecorderAllowed)return;
        recordingStatusPending=true;
        try { recordingStatus.Text=FormatRecordingStatus(await Recorder.Instance.ReadDiagnosticsAsync()); }
        catch(Exception){recordingStatus.Text="Recording status unavailable.";}
        finally{recordingStatusPending=false;}
    }
    internal void RefreshResourceStatus(LiveResourceSampler.Sample? sample)
    {
        _=RefreshRecordingStatusAsync();
        if(resourceValues==null||resourceProcesses==null||resourceCards==null)return;
        var text=FormatResourceStatus(sample);
        var lines=text.Split('\n');
        for(int i=0;i<resourceValues.Length;i++)
        {
            string value=lines[i][(lines[i].IndexOf(": ",StringComparison.Ordinal)+2)..];
            if(resourceValues[i].Text!=value)resourceValues[i].Text=value;
        }
        var processText=string.Join("\n",lines.Skip(9));
        if(resourceProcesses.Text!=processText)resourceProcesses.Text=processText;
        AutomationProperties.SetHelpText(resourceCards,text);
    }
}