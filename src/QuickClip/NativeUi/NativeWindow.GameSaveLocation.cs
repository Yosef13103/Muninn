using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using QuickClip.Library;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    internal async Task<bool> EditGameSaveLocationAsync(string gameId, string gameName)
    {
        const string title = "Recording save location";
        var settings = AppSettings.Current;
        string root = Path.GetFullPath(settings.ClipsFolder);
        string initial = settings.RecordingCollections?.GetValueOrDefault(gameId)?.SaveSubfolder ?? "";
        return await ShowInWindowOverlayAsync(title, 600, overlay =>
        {
            var layout = new LibraryDialogLayout("GameSaveLocation");
            layout.Header.Children.Add(T(title, 18, "Fg1", true));
            var description = T($"Choose where future recordings for {gameName} are saved. Existing recordings stay where they are.", 13, "Fg2");
            description.TextWrapping = TextWrapping.Wrap; layout.Header.Children.Add(description);
            var location = FolderSection(layout.Body, "Save location", "Use the default game folder or a custom path inside Clips. Nested folders are supported.", "GameSaveLocationCard");
            var choices = new WrapPanel { Margin = new(0, 0, 0, 8) };
            var defaultChoice = new RadioButton { Content = "Default game folder", GroupName = "GameSaveLocationMode", IsChecked = string.IsNullOrWhiteSpace(initial), MinHeight = 34 };
            var customChoice = new RadioButton { Content = "Custom folder", GroupName = "GameSaveLocationMode", IsChecked = !string.IsNullOrWhiteSpace(initial), MinHeight = 34, Margin = new(12, 0, 0, 0) };
            defaultChoice.SetResourceReference(StyleProperty, "SegmentButton");
            customChoice.SetResourceReference(StyleProperty, "SegmentButton");
            Auto(defaultChoice, "DefaultGameSaveLocation", "Use default game folder");
            Auto(customChoice, "CustomGameSaveLocation", "Use custom relative folder");
            choices.Children.Add(defaultChoice); choices.Children.Add(customChoice); location.Children.Add(choices);
            var input = new TextBox { Text = initial, MaxLength = 240, MinHeight = 34 };
            Auto(input, "GameSaveSubfolder", "Relative save folder");
            FolderField(location, "Path relative to Clips", input);
            var hint = T(@"For example Terraria\tModLoader\Calamity. No folders are created until a future recording is saved.", 12, "Fg2");
            hint.TextWrapping = TextWrapping.Wrap; hint.Margin = new(0, 6, 0, 8); location.Children.Add(hint);
            var tools = new WrapPanel(); location.Children.Add(tools);
            var feedback = T("", 12, "Err");
            feedback.TextWrapping = TextWrapping.Wrap; feedback.Margin = new(0, 6, 0, 0);
            Auto(feedback, "GameSaveLocationError", "Save location validation error"); location.Children.Add(feedback);
            var destination = FolderSection(layout.Body, "Destination", "Preview of the folder used for new recordings only.", "GameSaveDestinationCard");
            var breadcrumb = T("", 12, "Fg2"); breadcrumb.TextWrapping = TextWrapping.Wrap;
            Auto(breadcrumb, "GameSaveLocationBreadcrumb", "Destination breadcrumb"); destination.Children.Add(breadcrumb);
            var preview = T("", 13, "Fg1");
            preview.TextWrapping = TextWrapping.Wrap;
            Auto(preview, "GameSaveLocationPreview", "Destination preview");
            FolderField(destination, "Full destination", preview);

            var status = T("Changes apply to future saves. Existing recordings are not moved.", 12, "Fg2");
            status.TextWrapping = TextWrapping.Wrap; layout.Finish(status);
            layout.Actions.Children.Add(Btn("Cancel", () => overlay.RequestDismiss(false), null, "StandardButton", 32, "CancelGameSaveLocation"));
            var save = Btn("Save", () => {}, null, "PrimaryButton", 32, "SaveGameSaveLocation");
            save.Click += (_, _) => Save();
            Append(layout.Actions, save, 8);
            overlay.InitialFocus = customChoice.IsChecked == true ? input : defaultChoice;
            bool discard = false;
            string Requested() => customChoice.IsChecked == true ? input.Text : "";
            bool Dirty() => !string.Equals(Requested(), initial, StringComparison.Ordinal);
            var guard = new StackPanel { Visibility = Visibility.Collapsed };
            Auto(guard, "GameSaveLocationDirtyGuard", "Unsaved save location changes");
            guard.Children.Add(T("You have unsaved changes.", 13, "Fg1", true));
            var guardActions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 6, 0, 0) };
            guard.Children.Add(guardActions); layout.Footer.Children.Add(guard);
            void KeepEditing() { guard.Visibility = Visibility.Collapsed; layout.Actions.Visibility = Visibility.Visible; input.Focus(); }
            guardActions.Children.Add(Btn("Keep editing", KeepEditing, null, "StandardButton", 32, "KeepEditingGameSaveLocation"));
            Append(guardActions, Btn("Discard changes", () => { discard = true; overlay.RequestDismiss(false); }, null, "GhostButton", 32, "DiscardGameSaveLocation"), 8);
            overlay.AllowOutsideDismiss = () => true;
            overlay.AllowDismiss = () =>
            {
                if (discard || !Dirty()) return true;
                layout.Actions.Visibility = Visibility.Collapsed; guard.Visibility = Visibility.Visible;
                guardActions.Children[0].Focus(); return false;
            };

            bool RefreshPreview()
            {
                input.IsEnabled = customChoice.IsChecked == true;
                preview.Text = "";
                breadcrumb.Text = "";
                feedback.Text = "";
                input.ClearValue(Control.BorderBrushProperty); input.ClearValue(Control.BorderThicknessProperty);
                try
                {
                    var current = AppSettings.Current;
                    if (!string.Equals(root, Path.GetFullPath(current.ClipsFolder), StringComparison.OrdinalIgnoreCase))
                        throw new IOException("The Clips folder changed. Reopen this dialog to use the new location.");
                    if (customChoice.IsChecked == true && string.IsNullOrWhiteSpace(input.Text))
                        throw new ArgumentException("Enter a relative folder or choose Default game folder.");
                    preview.Text = RecordingCollections.PreviewSaveDirectory(current, gameName, Requested());
                    breadcrumb.Text = "Clips / " + Path.GetRelativePath(root, preview.Text).Replace('\\', '/').Replace("/", " / ");
                    save.IsEnabled = Dirty();
                    return true;
                }
                catch (Exception ex) when (ex is ArgumentException || LibraryFiles.IsAccessError(ex))
                {
                    feedback.Text = ex.Message;
                    Res(input, Control.BorderBrushProperty, "Err"); input.BorderThickness = new(1.5);
                    return save.IsEnabled = false;
                }
            }

            void Save()
            {
                if (!RefreshPreview() || !Dirty()) return;
                var preference = AppSettings.Current.RecordingCollections?.GetValueOrDefault(gameId) ?? new GameCollectionPreference();
                try
                {
                    if (RecordingCollections.SavePreference(gameId, preference with { SaveSubfolder = Requested() }))
                        overlay.Complete();
                    else
                        feedback.Text = "Unable to save the recording location. Try again.";
                }
                catch (Exception ex) when (ex is ArgumentException || LibraryFiles.IsAccessError(ex))
                { feedback.Text = ex.Message; }
            }

            void Browse()
            {
                try
                {
                    var picker = new OpenFolderDialog { Title = "Choose a folder inside Clips", InitialDirectory = root };
                    if (picker.ShowDialog(this) != true) return;
                    string chosen = Path.GetFullPath(picker.FolderName);
                    if (!LibraryFiles.Within(chosen, root) || LibraryFiles.InspectPath(chosen, directory: true) != ClipAvailability.Available)
                        throw new IOException("Choose an available local folder inside Clips.");
                    string relative = Path.GetRelativePath(root, chosen);
                    RecordingCollections.PreviewSaveDirectory(AppSettings.Current, gameName, relative);
                    customChoice.IsChecked = true;
                    input.Text = relative;
                    RefreshPreview();
                }
                catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.COMException || LibraryFiles.IsAccessError(ex))
                {
                    feedback.Text = ex.Message;
                }
            }

            Append(tools, Btn("Browse…", Browse, null, "GhostButton", 32, "BrowseGameSaveLocation"));
            Append(tools, Btn("Reset to default", () => { input.Text = ""; defaultChoice.IsChecked = true; RefreshPreview(); }, null, "GhostButton", 32, "ResetGameSaveLocation"), 6);
            input.TextChanged += (_, _) => { KeepEditing(); RefreshPreview(); };
            defaultChoice.Checked += (_, _) => { KeepEditing(); RefreshPreview(); };
            customChoice.Checked += (_, _) => { KeepEditing(); RefreshPreview(); };
            input.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Save(); } };
            RefreshPreview();
            return layout.Root;
        }, contentOwnsScroll: true) == true;
    }
}
