using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using QuickClip.Library;

namespace QuickClip.NativeUi;

internal sealed partial class NativeSettingsView
{
    private void BuildExcludedFolders(SectionUi section)
    {
        var group = Group(section, "Excluded folders");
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
        Row(group, "Hide folders from Gallery",
            "Each entry is hidden beneath every Gallery source, including its subfolders. Files are not moved or deleted.", panel);
    }

    // The same controls run with the native picker or disposable test delegates.
    internal FrameworkElement CreateExcludedFolderControls(Func<bool> admitted, Func<AppSettings> read,
        Func<string?> pickFolder, Func<string[], bool> save, Action refreshLibrary)
    {
        var panel = new StackPanel { MinWidth = 240 };
        var entries = new StackPanel();
        AutomationProperties.SetAutomationId(entries, "ExcludedFolderList");
        var status = RecordingStatus("ExcludedFolderResult");
        status.TextWrapping = TextWrapping.Wrap;
        var choose = ActionButton("Choose folder...", "ChooseExcludedFolder");
        var input = new System.Windows.Controls.TextBox { MinHeight = 32, MinWidth = 160, Margin = new Thickness(0, 0, 8, 0) };
        AutomationProperties.SetAutomationId(input, "ExcludedFolderInput");
        AutomationProperties.SetName(input, "Relative folder path to exclude");
        input.ToolTip = "A path inside each source, for example Terraria\\Old";
        var add = ActionButton("Add path", "AddExcludedFolder");
        var typed = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(add, Dock.Right);
        typed.Children.Add(add);
        typed.Children.Add(input);
        panel.Children.Add(entries);
        panel.Children.Add(choose);
        panel.Children.Add(typed);
        panel.Children.Add(status);

        void Refresh()
        {
            entries.Children.Clear();
            var settings = read();
            var values = settings.LibraryExclusions ?? [];
            if (values.Length == 0) entries.Children.Add(SubText("No folders are excluded."));
            for (int index = 0; index < values.Length; index++)
            {
                string value = values[index];
                var remove = ActionButton("Remove", "RemoveExcludedFolder:" + index);
                AutomationProperties.SetName(remove, "Stop excluding " + value);
                remove.Click += (_, _) => Commit(() => ExcludedFolders.Remove(read().LibraryExclusions, value),
                    "The folder is shown in the Gallery again after indexing.");
                var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var name = Text(value, "Fg1", null, FontWeights.Normal);
                name.TextWrapping = TextWrapping.Wrap;
                words.Children.Add(name);
                var hidden = ExcludedFolders.Hidden(settings, value);
                var detail = SubText(hidden.Length == 0 ? "No matching folder is currently available."
                    : "Hides " + string.Join(", ", hidden));
                detail.TextWrapping = TextWrapping.Wrap;
                words.Children.Add(detail);
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                row.Children.Add(words);
                entries.Children.Add(row);
            }
        }
        bool Commit(Func<string[]> plan, string saved)
        {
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
            Commit(() => ExcludedFolders.Add(read().LibraryExclusions, ExcludedFolders.FromFolder(read(), folder)), excluded);
        };
        add.Click += (_, _) =>
        {
            if (Commit(() => ExcludedFolders.Add(read().LibraryExclusions, input.Text), excluded)) input.Clear();
        };
        Refresh();
        return panel;
    }
}
