using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using QuickClip.Recording;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using ListBoxItem = System.Windows.Controls.ListBoxItem;

namespace QuickClip.NativeUi;

internal sealed partial class NativeSettingsView
{
    internal void SelectUtilityPriorityFromShell()
    {
        SelectFromShell("recording");
        var group=sections.FirstOrDefault(s=>s.Key=="recording")?.Groups.FirstOrDefault(g=>g.Label=="Utility priority");
        if(group==null)return;
        if(group.Expansion is {} expansion)expansion.IsChecked=true;
        // Navigation only; the existing policy editor remains the single writer.
        group.Root.BringIntoView();
        _=Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(()=>
        {
            if(IsLoaded&&IsVisible&&selected=="recording"&&search.Text.Length==0)group.Root.BringIntoView();
        }));
    }

    private void BuildUtilityRules(GroupUi group, AppSettings settings)
    {
        if (!NativeWindow.LiveRecorderAllowed)
        {
            Unavailable(group,"Recordable utilities","Configure exact executable rules in the production recorder.",
                "Utility capture configuration is disabled in preview.");
            return;
        }
        var expected = UtilityRecordingPolicy.Get(settings);
        var draft = expected.ToList();
        var panel = new StackPanel { MinWidth = 240 };
        var list = new ListBox { MaxHeight = 260, AllowDrop = true };
        AutomationProperties.SetAutomationId(list,"UtilityPriority");
        AutomationProperties.SetName(list,"Utility recording priority, highest first");
        var enabled = new CheckBox { Content = "Allow selected application recording" };
        AutomationProperties.SetAutomationId(enabled,"UtilityEnabled");
        var condition = new ComboBox { ItemsSource = new[] { "While window is visible", "Foreground only" } };
        AutomationProperties.SetAutomationId(condition,"UtilityCondition");
        AutomationProperties.SetName(condition,"Application capture condition");
        var executable = Note("");
        var status = Note(CaptureSourcePolicy.GameWindowOptionsAvailable
            ? "Window-only capture. Audio follows the current recording settings, not per-app isolation."
            : "Ordinary utility window capture is unavailable on this Windows version.");
        var add = ActionButton("Add executable","AddUtility");
        var remove = ActionButton("Remove selected","RemoveUtility");
        var up = ActionButton("Move up","UtilityUp");
        var down = ActionButton("Move down","UtilityDown");
        var apply = ActionButton("Apply utility priority","ApplyUtilities");
        var buttons = new WrapPanel();
        foreach (var button in new[] { add, remove, up, down }) buttons.Children.Add(button);
        bool updating = false;
        void RefreshSelection()
        {
            updating = true;
            try
            {
                int index = list.SelectedIndex;
                var rule = index >= 0 && index < draft.Count ? draft[index] : null;
                bool ordinary = rule != null && rule.Id != Guid.Empty;
                enabled.IsEnabled = condition.IsEnabled = remove.IsEnabled = ordinary;
                enabled.IsChecked = ordinary && rule!.Enabled;
                condition.SelectedIndex = ordinary ? (int)rule!.Condition : -1;
                executable.Text = ordinary ? rule!.Executable : "Discord uses its separate companion settings.";
                up.IsEnabled = index > 0;
                down.IsEnabled = index >= 0 && index < draft.Count-1;
                add.IsEnabled = draft.Count < UtilityRecordingPolicy.MaxRules;
            }
            finally { updating = false; }
        }
        void Refresh(int index)
        {
            list.ItemsSource = draft.ToArray();
            list.SelectedIndex = Math.Clamp(index,0,draft.Count-1);
            RefreshSelection();
        }
        void Move(int from,int to)
        {
            if (from < 0 || to < 0 || from >= draft.Count || to >= draft.Count || from == to) return;
            var rule = draft[from]; draft.RemoveAt(from); draft.Insert(to,rule); Refresh(to);
        }
        void Edit()
        {
            int i = list.SelectedIndex;
            if (updating || i < 0 || draft[i].Id == Guid.Empty || condition.SelectedIndex < 0) return;
            draft[i] = draft[i] with { Enabled = enabled.IsChecked == true, Condition = (UtilityCondition)condition.SelectedIndex };
            Refresh(i);
        }
        list.SelectionChanged += (_,_) => RefreshSelection();
        enabled.Checked += (_,_) => Edit();
        enabled.Unchecked += (_,_) => Edit();
        condition.SelectionChanged += (_,_) => Edit();
        up.Click += (_,_) => Move(list.SelectedIndex,list.SelectedIndex-1);
        down.Click += (_,_) => Move(list.SelectedIndex,list.SelectedIndex+1);
        remove.Click += (_,_) =>
        {
            int i = list.SelectedIndex;
            if (i < 0 || draft[i].Id == Guid.Empty) return;
            draft.RemoveAt(i); Refresh(i);
        };
        add.Click += (_,_) =>
        {
            if (draft.Count >= UtilityRecordingPolicy.MaxRules) return;
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Application executable (*.exe)|*.exe", CheckFileExists = true };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            var name = System.IO.Path.GetFileNameWithoutExtension(dialog.FileName);
            var rule = UtilityRecordingPolicy.Normalize(new(Guid.NewGuid(),name,dialog.FileName,false,UtilityCondition.WhileVisible));
            if (rule == null || draft.Any(r => StringComparer.OrdinalIgnoreCase.Equals(r.Executable,rule.Executable)))
            { status.Text = "Choose a different supported application executable."; return; }
            draft.Add(rule); Refresh(draft.Count-1);
        };

        // Internal drag payload only; external file drops never authorize capture.
        const string dragFormat = "Muninn.UtilityPriority.Internal";
        Point start = default;
        int dragged = -1;
        list.PreviewMouseLeftButtonDown += (_,e) =>
        {
            start = e.GetPosition(list);
            dragged = ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) is ListBoxItem item
                ? list.ItemContainerGenerator.IndexFromContainer(item) : -1;
        };
        list.PreviewMouseMove += (_,e) =>
        {
            if (dragged < 0 || e.LeftButton != MouseButtonState.Pressed) return;
            var point = e.GetPosition(list);
            if (Math.Abs(point.X-start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(point.Y-start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            int index = dragged; dragged = -1;
            System.Windows.DragDrop.DoDragDrop(list,new System.Windows.DataObject(dragFormat,draft[index].Id.ToString()),System.Windows.DragDropEffects.Move);
        };
        list.Drop += (_,e) =>
        {
            if (!e.Data.GetDataPresent(dragFormat,false) || e.Data.GetData(dragFormat,false) is not string id ||
                !Guid.TryParse(id,out var parsed) ||
                ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) is not ListBoxItem item) return;
            Move(draft.FindIndex(r=>r.Id==parsed),list.ItemContainerGenerator.IndexFromContainer(item));
            e.Handled = true;
        };

        apply.Click += async (_,_) =>
        {
            if (!NativeWindow.LiveRecorderAllowed) return;
            panel.IsEnabled = false;
            try
            {
                var accepted = await App.Host!.RequestUtilityRulesAsync(expected,draft.ToArray());
                expected = UtilityRecordingPolicy.Get(settings);
                draft = expected.ToList(); Refresh(0);
                status.Text = accepted ? "Saved. Highest eligible application wins after game and manual desktop recording."
                    : "Not saved. The current policy was reloaded.";
            }
            finally { panel.IsEnabled = true; }
        };
        panel.Children.Add(Note("Highest priority first. Drag a row or use Move up/down. Newly added apps start disabled."));
        panel.Children.Add(list);
        panel.Children.Add(buttons);
        panel.Children.Add(executable);
        panel.Children.Add(enabled);
        panel.Children.Add(condition);
        panel.Children.Add(apply);
        panel.Children.Add(status);
        Refresh(0);
        Row(group,"Recordable applications","Eligible games and deliberate desktop capture take precedence. No automatic display fallback.",panel);
    }
}
