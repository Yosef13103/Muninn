using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuickClip.Recording;
using QuickClip.Discovery;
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
        BuildUtilityList(group, settings);
    }

    private void BuildUtilityList(GroupUi group, AppSettings settings)
    {
        var expected = UtilityRecordingPolicy.Get(settings);
        var draft = expected.ToList();
        bool busy=false;
        var panel = new StackPanel();
        var list = new ListBox { MaxHeight = 300, BorderThickness = new Thickness(0),
            Background = System.Windows.Media.Brushes.Transparent, Margin = new Thickness(0, 6, 0, 6) };
        list.SetResourceReference(ForegroundProperty,"Fg1");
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
        var add = ActionButton("+ Add app","AddUtility");
        var remove = NativeLiveReorder.IconAction(ActionButton("Remove selected","RemoveUtility"), "✕", "Remove selected application", true);
        var up = NativeLiveReorder.IconAction(ActionButton("Move up","UtilityUp"), "↑", "Move selected application up");
        var down = NativeLiveReorder.IconAction(ActionButton("Move down","UtilityDown"), "↓", "Move selected application down");

        var buttons = new WrapPanel();
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 4, 0, 4);
        foreach (var button in new[] { up, down, remove }) buttons.Children.Add(button);
        var frame = new FrameworkElementFactory(typeof(Border), "Card");
        frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        frame.SetValue(Border.MarginProperty, new Thickness(0, 2, 0, 2));
        frame.SetValue(Border.PaddingProperty, new Thickness(12, 8, 8, 8));
        frame.SetValue(Border.BackgroundProperty, new DynamicResourceExtension("Raised"));
        frame.SetValue(Border.BorderBrushProperty, new DynamicResourceExtension("Line2"));
        frame.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        frame.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var cardTemplate = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = frame };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Raised2"), "Card"));
        cardTemplate.Triggers.Add(hover);
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("AccentLine"), "Card"));
        selected.Setters.Add(new Setter(Border.BackgroundProperty,new DynamicResourceExtension("AccentTint"),"Card"));
        cardTemplate.Triggers.Add(selected);
        list.ItemContainerStyle = new Style(typeof(ListBoxItem));
        list.ItemContainerStyle.Setters.Add(new Setter(Control.TemplateProperty, cardTemplate));
        list.ItemContainerStyle.Setters.Add(new Setter(FocusVisualStyleProperty, new DynamicResourceExtension("FocusRing")));
        list.ItemContainerStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch));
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
                enabled.Visibility = condition.Visibility = remove.Visibility = ordinary ? Visibility.Visible : Visibility.Collapsed;
                enabled.IsChecked = ordinary && rule!.Enabled;
                condition.SelectedIndex = ordinary ? (int)rule!.Condition : -1;
                executable.Text = ordinary ? rule!.Executable : "Discord uses its separate companion settings.";
                up.Visibility = down.Visibility = draft.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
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
        async Task CommitAsync(UtilityRule[] requested, Guid selectedId)
        {
            if(busy||!NativeWindow.LiveRecorderAllowed)return;
            busy=true;
            panel.IsEnabled=false;
            bool accepted=false;
            try
            {
                // The recorder owns validation, one durable save, rollback and reconciliation.
                accepted=await App.Host!.RequestUtilityRulesAsync(expected,requested);
            }
            catch(Exception)
            {
                // Never leave a speculative list on screen if the service fails.
                accepted=false;
            }
            finally
            {
                expected=UtilityRecordingPolicy.Get(settings);
                draft=expected.ToList();
                Refresh(draft.FindIndex(rule=>rule.Id==selectedId));
                status.Text=accepted?"Saved. Highest eligible application wins after game and manual desktop recording."
                    :"Not saved. The current policy was reloaded.";
                busy=false;panel.IsEnabled=true;
            }
        }
        void Move(int from,int to)
        {
            if(busy||from<0||to<0||from>=draft.Count||to>=draft.Count||from==to)return;
            var rows=draft.ToList();
            var rule=rows[from];rows.RemoveAt(from);rows.Insert(to,rule);
            _=CommitAsync(rows.ToArray(),rule.Id);
        }
        void Edit()
        {
            int i=list.SelectedIndex;
            if(busy||updating||i<0||draft[i].Id==Guid.Empty||condition.SelectedIndex<0)return;
            var rows=draft.ToArray();
            rows[i]=rows[i] with{Enabled=enabled.IsChecked==true,Condition=(UtilityCondition)condition.SelectedIndex};
            if(rows[i]!=draft[i])_=CommitAsync(rows,rows[i].Id);
        }
        list.SelectionChanged+=(_,_)=>RefreshSelection();
        enabled.Checked+=(_,_)=>Edit();
        enabled.Unchecked+=(_,_)=>Edit();
        condition.SelectionChanged+=(_,_)=>Edit();
        up.Click+=(_,_)=>Move(list.SelectedIndex,list.SelectedIndex-1);
        down.Click+=(_,_)=>Move(list.SelectedIndex,list.SelectedIndex+1);
        remove.Click+=(_,_)=>{
            int i=list.SelectedIndex;
            if(busy||i<0||draft[i].Id==Guid.Empty)return;
            var rows=draft.Where((_,index)=>index!=i).ToArray();
            _=CommitAsync(rows,rows[Math.Min(i,rows.Length-1)].Id);
        };
        add.Click+=async (_,_)=>{
            if(busy||draft.Count>=UtilityRecordingPolicy.MaxRules||!NativeWindow.LiveRecorderAllowed)return;
            var dialog=new Microsoft.Win32.OpenFileDialog{Filter="Application executable (*.exe)|*.exe",
                CheckFileExists=true,Multiselect=false,RestoreDirectory=true};
            if(dialog.ShowDialog(Window.GetWindow(this))!=true)return;
            var name=System.IO.Path.GetFileNameWithoutExtension(dialog.FileName);
            var rule=UtilityRecordingPolicy.Normalize(new(Guid.NewGuid(),name,dialog.FileName,false,UtilityCondition.WhileVisible));
            if(rule==null||draft.Any(r=>StringComparer.OrdinalIgnoreCase.Equals(r.Executable,rule.Executable)))
            {status.Text="Choose a different supported application executable.";return;}
            if(IsFlaggedGame(rule.Executable,GameCatalogRuntime.Rows(settings.Games??new())))
            {
                busy=true;
                bool accepted;
                try
                {
                    accepted=Window.GetWindow(this) is NativeWindow window &&
                        await window.ConfirmOperationOverlayAsync("Add application as utility?",
                            "This application is already flagged as a game. Are you sure you want to add it as a utility?",
                            "Add as utility",warning:true,confirmId:"ConfirmGameAsUtility");
                }
                finally{busy=false;}
                if(!accepted)return;
            }
            if(!NativeWindow.LiveRecorderAllowed||draft.Count>=UtilityRecordingPolicy.MaxRules||
                draft.Any(r=>StringComparer.OrdinalIgnoreCase.Equals(r.Executable,rule.Executable)))return;
            await CommitAsync([..draft,rule],rule.Id);
        };

        var rowTemplate=new FrameworkElementFactory(typeof(DockPanel));
        var grip=new FrameworkElementFactory(typeof(NativeLiveReorder.Grip),"ReorderGrip");
        grip.SetValue(DockPanel.DockProperty,Dock.Right);
        rowTemplate.AppendChild(grip);
        var icon=new FrameworkElementFactory(typeof(System.Windows.Shapes.Path),"AppIcon");
        icon.SetValue(DockPanel.DockProperty,Dock.Left);
        icon.SetValue(WidthProperty,24d);icon.SetValue(HeightProperty,24d);
        icon.SetValue(MarginProperty,new Thickness(0,0,10,0));
        icon.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
        icon.SetValue(System.Windows.Shapes.Path.StretchProperty,System.Windows.Media.Stretch.Uniform);
        icon.SetValue(System.Windows.Shapes.Path.DataProperty,System.Windows.Media.Geometry.Parse("M2,2 H22 V22 H2 Z M5,7 H19 V19 H5 Z"));
        icon.SetResourceReference(System.Windows.Shapes.Path.FillProperty,"Fg2");
        rowTemplate.AppendChild(icon);
        var words=new FrameworkElementFactory(typeof(StackPanel));
        var title=new FrameworkElementFactory(typeof(TextBlock));
        title.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding("Name"));
        title.SetValue(TextBlock.FontWeightProperty,FontWeights.SemiBold);
        title.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
        words.AppendChild(title);
        var detail=new FrameworkElementFactory(typeof(TextBlock),"Policy");
        detail.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding("."));
        detail.SetValue(TextBlock.FontSizeProperty,11d);
        detail.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
        detail.SetResourceReference(TextBlock.ForegroundProperty,"Fg2");
        words.AppendChild(detail);rowTemplate.AppendChild(words);
        var itemTemplate=new DataTemplate{VisualTree=rowTemplate};
        HideSingleGrip(itemTemplate);
        var companion=new DataTrigger{Binding=new System.Windows.Data.Binding("Id"),Value=Guid.Empty};
        companion.Setters.Add(new Setter(TextBlock.TextProperty,"Companion recording policy","Policy"));
        companion.Setters.Add(new Setter(System.Windows.Shapes.Path.DataProperty,
            System.Windows.Media.Geometry.Parse("M20.317 4.3698A19.7913 19.7913 0 0 0 15.885 3.1l-.55 1.13a18.27 18.27 0 0 1 3.94 1.53 15.38 15.38 0 0 0-4.75-2.1 17.63 17.63 0 0 0-5.05 0 15.38 15.38 0 0 0-4.75 2.1 18.27 18.27 0 0 1 3.94-1.53L8.115 3.1A19.7913 19.7913 0 0 0 3.683 4.37C.877 8.55.117 12.62.497 16.63a19.9 19.9 0 0 0 6.11 3.08l1.31-2.13a12.86 12.86 0 0 1-2.07-1.03l.5-.39c3.98 1.85 8.29 1.85 12.22 0l.5.39a12.86 12.86 0 0 1-2.07 1.03l1.31 2.13a19.9 19.9 0 0 0 6.11-3.08c.45-4.65-.77-8.68-3.2-12.26ZM8.67 14.22c-1.22 0-2.21-1.11-2.21-2.47 0-1.36.97-2.47 2.21-2.47s2.23 1.11 2.21 2.47c0 1.36-.97 2.47-2.21 2.47Zm6.66 0c-1.22 0-2.21-1.11-2.21-2.47 0-1.36.97-2.47 2.21-2.47 1.24 0 2.23 1.11 2.21 2.47 0 1.36-.97 2.47-2.21 2.47Z"),"AppIcon"));
        companion.Setters.Add(new Setter(System.Windows.Shapes.Path.FillProperty,
            new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(88,101,242)),"AppIcon"));
        itemTemplate.Triggers.Add(companion);
        list.ItemTemplate=itemTemplate;
        NativeLiveReorder.Attach(list,()=>{},Move,_=>{},()=>!busy&&NativeWindow.LiveRecorderAllowed,installTemplate:false);
        NativeLiveReorder.KeyboardMove(list,delta=>Move(list.SelectedIndex,list.SelectedIndex+delta));

        panel.Children.Add(Note("Highest priority first. Drag to reorder. New apps start disabled."));
        panel.Children.Add(list);
        var actions = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(buttons, Dock.Right);
        actions.Children.Add(buttons);
        actions.Children.Add(add);
        panel.Children.Add(actions);
        panel.Children.Add(executable);
        panel.Children.Add(enabled);
        panel.Children.Add(condition);

        panel.Children.Add(status);
        Refresh(0);
        AddRow(group,panel,"Recordable applications","Eligible games and deliberate desktop capture take precedence. No automatic display fallback.");
    }
    // Resolve catalogue identity by exact normalized executable path and the same
    // classification logic as Games. Display names never participate.
    internal static bool IsFlaggedGame(string executable,IEnumerable<CatalogEntry> entries)
    {
        var path=CatalogPaths.LocalPath(executable);
        if(path==null||CatalogPaths.IsDiscordProcess(path))return false;
        foreach(var entry in entries)
        {
            if(!entry.Executables.Concat(entry.Rules.AttachedExecutables).Concat(entry.Rules.ApprovedExecutables)
                .Any(raw=>StringComparer.OrdinalIgnoreCase.Equals(CatalogPaths.LocalPath(raw),path)))continue;
            var exact=entry with{Executables=[..entry.Executables.Union([path],StringComparer.OrdinalIgnoreCase)],
                Rules=entry.Rules with{Inclusion=CatalogInclusion.Default}};
            if(new GameCatalogIndex(new([exact],[],0,false,default)).Match(path,true).Kind==CatalogMatchKind.Game)
                return true;
        }
        return false;
    }

}
