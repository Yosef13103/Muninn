using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Muninn.Recording;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;

namespace Muninn.NativeUi;

internal sealed partial class NativeSettingsView
{
    [DllImport("user32.dll")]
    private static extern bool GetPhysicalCursorPos(out System.Drawing.Point point);

    private void BuildLabRecording(SectionUi section)
    {
        var group = Group(section, UiText.Get("lab.rec"));
        var list = new StackPanel();
        var refresh = ActionButton(UiText.Get("lab.load"), "LabDiscover");
        var selections = new StackPanel();
        list.Children.Add(refresh);
        list.Children.Add(selections);
        Row(group,UiText.Get("lab.displays"),UiText.Get("lab.pick"),list);
        var mode = new ComboBox { ItemsSource = new[] {UiText.Get("labs.native"),UiText.Get("labs.up"),
            UiText.Get("labs.down"), UiText.Get("labs.separate"),UiText.Get("lab.cursor")}, SelectedIndex=0 };
        AutomationProperties.SetAutomationId(mode,"LabMode");
        Row(group,UiText.Get("labs.mode"),UiText.Get("lab.mode"),mode);
        var start = ActionButton(UiText.Get("lab.start"),"LabStart");
        var status = Note(UiText.Get("lab.ready"));
        status.TextWrapping=TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        var actions = new StackPanel();
        actions.Children.Add(start);
        actions.Children.Add(status);
        Row(group,UiText.Get("lab.video"),UiText.Get("lab.limit"),actions);
        CancellationTokenSource? session = null;
        bool Live() => NativeWindow.LiveRecorderAllowed && App.Host is { RecorderCommandsAllowed:true } && !AppSettings.SaveDisabled;
        MonitorInfo[] Selected() => selections.Children.OfType<CheckBox>().Where(b=>b.IsChecked==true)
            .Select(b=>(MonitorInfo)b.Tag).ToArray();
        static DisplayLayoutMode Output(int index) => index switch
        {
            1=>DisplayLayoutMode.UpscaleSmaller,2=>DisplayLayoutMode.DownscaleLarger,
            3=>DisplayLayoutMode.Separate,_=>DisplayLayoutMode.Native
        };
        void Preview(bool keepResult = false)
        {
            if (session != null) return;
            var selected=Selected();
            var settings=AppSettings.Current;
            var plan=selected.Length is 1 or 2 ? DisplayLayout.Create(settings.PublicationRevision,settings,
                selected,selected.Select(m=>m.CaptureIdentity!).ToArray(),Output(mode.SelectedIndex),LabDesktopRecording.Limits) : null;
            bool pointer=mode.SelectedIndex==4 && selected.Length is 1 or 2;
            var blocked = LabDesktopRecording.BlockedReason(Live(), settings, selected.Length, pointer || plan != null);
            start.IsEnabled = blocked == null;
            if (!keepResult)
                status.Text = blocked switch
                {
                    LabDesktopRecording.Block.Unavailable => UiText.Get("lab.unavailable"),
                    LabDesktopRecording.Block.Disabled => UiText.Get("lab.disabled"),
                    LabDesktopRecording.Block.Selection => UiText.Get("lab.choose"),
                    LabDesktopRecording.Block.Layout => UiText.Get("lab.layout"),
                    _ => pointer ? UiText.Get("lab.move") : PlanSummary(plan!)
                };
        }
        mode.SelectionChanged+=(_,_)=>Preview();
        refresh.IsEnabled=Live();
        start.IsEnabled=false;
        async Task RefreshAllowedAsync()
        {
            if (!Live() || session != null || !refresh.IsEnabled) return;
            refresh.IsEnabled=start.IsEnabled=false;
            selections.Children.Clear();
            try
            {
                var connected = await Task.Run(Monitors.List);
                if (!Live() || !start.IsVisible) return;
                foreach (var monitor in connected.Where(m => m.CaptureIdentity != null &&
                    CaptureSourcePolicy.HasExplicitDisplayPermission(AppSettings.Current,m.CaptureIdentity!)))
                {
                    var box = new CheckBox { Content = monitor.Label, Tag = monitor, Margin=new Thickness(0,6,0,0) };
                    box.Checked+=(_,_)=>Preview();
                    box.Unchecked+=(_,_)=>Preview();
                    selections.Children.Add(box);
                }
                Preview();
                if (selections.Children.Count==0) status.Text=UiText.Get("lab.none");
            }
            catch (Exception) { status.Text=UiText.Get("lab.none"); }
            finally { refresh.IsEnabled=Live(); }
        }
        refresh.Click += async (_, _) => await RefreshAllowedAsync();
        void Stop()
        {
            if (session == null) return;
            session.Cancel();
            start.IsEnabled=false;
            status.Text=UiText.Get("lab.stopping");
        }
        start.Unloaded += (_,_) => Stop();
        DisplaySelectionChanged += () => { if (session!=null) Stop(); else Preview(); };
        start.IsVisibleChanged += async (_,_) =>
        {
            if (!start.IsVisible) Stop();
            else await RefreshAllowedAsync();
        };
        start.Click += async (_,_) =>
        {
            if (session != null) { Stop(); return; }
            if (!Live() || !start.IsVisible) return;
            var settings = AppSettings.Current;
            int revision = settings.RecordingDisableRevision;
            long generation = settings.PublicationRevision;
            var chosen = Selected();
            int choice = mode.SelectedIndex;
            if (!LabDesktopRecording.RecordingAllowed(settings, revision) || chosen.Length is < 1 or > 2 || choice < 0)
            { Preview(); return; }
            using var token = session = new CancellationTokenSource();
            list.IsEnabled=mode.IsEnabled=false;
            start.Content=UiText.Get("lab.stop");
            AutomationProperties.SetName(start,UiText.Get("lab.stop"));
            status.Text=UiText.Get(choice==4 ? "lab.move" : "lab.starting");
            try
            {
                (int X,int Y)? cursor = null;
                if (choice==4)
                {
                    await Task.Delay(3000,token.Token);
                    if (!GetPhysicalCursorPos(out var point)) throw new InvalidOperationException();
                    cursor=(point.X,point.Y);
                }
                var connected=await Task.Run(Monitors.List,token.Token);
                var plan=DisplayLayout.Create(generation,settings,connected,
                    cursor.HasValue ? [] : chosen.Select(m=>m.CaptureIdentity!).ToArray(),
                    Output(choice),LabDesktopRecording.Limits,cursor);
                if (plan==null || plan.Outputs.SelectMany(o=>o.Tiles).Any(t=>!chosen.Contains(t.Source)) ||
                    !Live() || !start.IsVisible) { status.Text=UiText.Get("lab.choose"); return; }
                void Started() => Dispatcher.InvokeAsync(() =>
                {
                    if (session==token && !token.IsCancellationRequested) status.Text=UiText.Get("lab.active");
                });
                var files=await Task.Run(()=>LabDesktopRecording.RunAsync(plan,settings,revision,Started,token.Token));
                status.Text=UiText.Format("lab.saved",string.Join(Environment.NewLine,files));
            }
            catch(OperationCanceledException) when (token.IsCancellationRequested) { status.Text=UiText.Get("lab.ready"); }
            catch(Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings,"Display recording stopped",ex);
                status.Text=UiText.Get("lab.failed");
            }
            finally
            {
                session=null;
                start.Content=UiText.Get("lab.start");
                AutomationProperties.SetName(start,UiText.Get("lab.start"));
                list.IsEnabled=mode.IsEnabled=true;
                Preview(keepResult: true);
            }
        };
    }
}
