using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using QuickClip.Library;

namespace QuickClip.NativeUi;

internal sealed partial class NativeSettingsView
{
    private const string ExclusionHelp = "Hide the same path and its subfolders in every Gallery source. Files stay on disk.";

    private void BuildExcludedFolders(GroupUi group)
    {
        var panel = CreateExcludedFolderControls(
            () => NativeWindow.LiveRecorderAllowed || AppSettings.SaveDisabled,
            () => AppSettings.Current,
            () =>
            {
                var picker = new OpenFolderDialog { Title = "Choose a folder to hide from the Gallery" };
                if (Directory.Exists(AppSettings.Current.ClipsFolder)) picker.InitialDirectory = AppSettings.Current.ClipsFolder;
                var owner = Window.GetWindow(this);
                return (owner == null ? picker.ShowDialog() : picker.ShowDialog(owner)) == true ? picker.FolderName : null;
            },
            next => NativeSettingCommit.Change(() => AppSettings.Current.LibraryExclusions,
                value => AppSettings.Current.LibraryExclusions = value, next),
            () => { if (Window.GetWindow(this) is NativeWindow window) window.RequestRecorderLibraryRefresh(); });
        AddRow(group, panel, "Excluded folders", ExclusionHelp);
    }

    // The same controls run with the native picker or disposable test delegates.
    internal FrameworkElement CreateExcludedFolderControls(Func<bool> admitted, Func<AppSettings> read,
        Func<string?> pickFolder, Func<string[], bool> save, Action refreshLibrary)
    {
        var panel = new StackPanel();
        var header = new DockPanel();
        var toggle = ActionButton("+ Exclude folder", "EditExcludedFolders");
        toggle.Margin = new Thickness(16, 0, 0, 0);
        toggle.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(toggle, Dock.Right);
        header.Children.Add(toggle);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Text("Excluded folders", "Fg1", null, FontWeights.Normal));
        var help = SubText("");
        words.Children.Add(help);
        header.Children.Add(words);
        panel.Children.Add(header);

        var editor = new StackPanel { Margin = new Thickness(0, 12, 0, 4), Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(editor, "ExcludedFolderEditor");
        var tools = new DockPanel();
        var choose = ActionButton("Choose folder…", "ChooseExcludedFolder");
        choose.Margin = new Thickness(0);
        tools.Children.Add(choose);
        var or = SubText("or");
        or.Margin = new Thickness(12, 0, 12, 0);
        or.VerticalAlignment = VerticalAlignment.Center;
        tools.Children.Add(or);
        var add = ActionButton("Exclude path", "AddExcludedFolder");
        add.Margin = new Thickness(8, 0, 0, 0);
        add.IsEnabled = false;
        DockPanel.SetDock(add, Dock.Right);
        tools.Children.Add(add);
        var input = new System.Windows.Controls.TextBox { MinHeight = 32 };
        AutomationProperties.SetAutomationId(input, "ExcludedFolderInput");
        AutomationProperties.SetName(input, "Relative folder path to exclude");
        input.TextChanged += (_, _) => add.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
        tools.Children.Add(input);
        editor.Children.Add(tools);
        editor.Children.Add(SubText(@"Choose a folder inside a Gallery source or enter a relative path like Game\Drafts."));
        panel.Children.Add(editor);
        var status = RecordingStatus("ExcludedFolderResult");
        status.Visibility = Visibility.Collapsed;
        panel.Children.Add(status);
        var entries = new StackPanel();
        AutomationProperties.SetAutomationId(entries, "ExcludedFolderList");
        panel.Children.Add(entries);

        void Edit(bool open)
        {
            editor.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            string action = open ? "Cancel" : "+ Exclude folder";
            toggle.Content = action;
            AutomationProperties.SetName(toggle, open ? "Cancel excluding a folder" : "Exclude folder");
            if (open) choose.Focus();
            else { input.Clear(); toggle.Focus(); }
        }
        toggle.Click += (_, _) =>
        {
            status.Visibility = Visibility.Collapsed;
            Edit(editor.Visibility != Visibility.Visible);
        };
        input.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter && add.IsEnabled)
            {
                e.Handled = true;
                AddPath();
            }
        };

        void Refresh()
        {
            entries.Children.Clear();
            var settings = read();
            var values = settings.LibraryExclusions ?? [];
            help.Text = values.Length == 0 ? "No folders excluded. Excluding a folder only hides it from Gallery." : ExclusionHelp;
            for (int index = 0; index < values.Length; index++)
            {
                string value = values[index];
                var row = new DockPanel();
                var remove = ActionButton("Show in Gallery", "RemoveExcludedFolder:" + index);
                remove.Margin = new Thickness(16, 0, 0, 0);
                remove.VerticalAlignment = VerticalAlignment.Center;
                AutomationProperties.SetName(remove, "Show " + value + " in Gallery");
                remove.Click += (_, _) =>
                {
                    if (Commit(() => ExcludedFolders.Remove(read().LibraryExclusions, value),
                        "Exclusion removed. Gallery will refresh after indexing.")) toggle.Focus();
                };
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                var icon = new VIcon("folder", 18) { Margin = new Thickness(0, 0, 12, 0) };
                icon.SetResourceReference(VIcon.InkProperty, "Fg2");
                row.Children.Add(icon);
                var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                names.Children.Add(Text(value, "Fg1", null, FontWeights.SemiBold));
                var hidden = ExcludedFolders.Hidden(settings, value);
                names.Children.Add(SubText(hidden.Length == 0
                    ? "Will be hidden if this path appears." : string.Join(Environment.NewLine, hidden)));
                row.Children.Add(names);
                var divider = new Border { Child = row, Padding = new Thickness(0, 10, 0, 3),
                    Margin = new Thickness(0, 8, 0, 0), BorderThickness = new Thickness(0, 1, 0, 0) };
                divider.SetResourceReference(Border.BorderBrushProperty, "Line");
                entries.Children.Add(divider);
            }
        }
        bool Commit(Func<string[]> plan, string saved)
        {
            status.Visibility = Visibility.Visible;
            if (!admitted()) { status.Text = "Excluded folders cannot be changed here."; return false; }
            try
            {
                var next = plan();
                if (ReferenceEquals(next, read().LibraryExclusions)) { status.Text = "That folder is already excluded."; return true; }
                if (!save(next)) { status.Text = "The change was not saved."; return false; }
                status.Text = saved;
                Refresh();
                refreshLibrary();
                return true;
            }
            catch (ArgumentException ex) { status.Text = ex.Message.Split(" (Parameter")[0]; return false; }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Excluded folder change failed", ex);
                status.Text = "The change could not be verified.";
                return false;
            }
        }
        const string excluded = "Folder excluded. Its files remain on disk.";
        choose.Click += (_, _) =>
        {
            if (!admitted()) return;
            string? folder = pickFolder();
            if (string.IsNullOrWhiteSpace(folder)) return;
            if (Commit(() => ExcludedFolders.Add(read().LibraryExclusions, ExcludedFolders.FromFolder(read(), folder)), excluded)) Edit(false);
        };
        void AddPath()
        {
            if (Commit(() => ExcludedFolders.Add(read().LibraryExclusions, input.Text), excluded)) Edit(false);
        }
        add.Click += (_, _) => AddPath();
        Refresh();
        return panel;
    }
}
