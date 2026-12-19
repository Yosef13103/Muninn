using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using Muninn.Discovery;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Recording;

namespace Muninn.NativeUi;

internal sealed partial class NativeSettingsView
{
    private void BuildReplayStagingFolder(GroupUi group, AppSettings settings)
    {
        const string help = "Save replays to a separate SSD first, then transfer them to the Clips folder in the background when it is on a hard drive.";
        var panel = new StackPanel();
        var path = SubText("");
        path.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(path, "ReplayStagingFolderPath");
        panel.Children.Add(path);
        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var choose = ActionButton("Choose SSD folder", "ChooseReplayStagingFolder");
        var automatic = ActionButton("Use automatic", "AutomaticReplayStagingFolder");
        var clear = ActionButton("Turn off staging", "ClearReplayStagingFolder");
        automatic.Margin = clear.Margin = new Thickness(8, 0, 0, 0);
        actions.Children.Add(choose);
        if (AppProfile.UsesDefaultDataRoot) actions.Children.Add(automatic);
        actions.Children.Add(clear);
        panel.Children.Add(actions);
        var status = SubText("");
        status.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        panel.Children.Add(status);
        bool busy = false;

        bool Allowed() => NativeWindow.LiveRecorderAllowed && !NativePreviewGate.Protected;
        void Refresh()
        {
            path.Text = settings.ReplayStagingDisabled ? "Off" : settings.ReplayStagingFolder ??
                (AppProfile.UsesDefaultDataRoot ? "Automatic: use Muninn's local storage if it is on a separate SSD" : "No SSD folder selected");
            choose.IsEnabled = Allowed() && !busy;
            automatic.IsEnabled = choose.IsEnabled && (settings.ReplayStagingDisabled || settings.ReplayStagingFolder != null);
            clear.IsEnabled = choose.IsEnabled && !settings.ReplayStagingDisabled;
        }

        void Save(string? next, bool disabled = false)
        {
            if (!Allowed()) return;
            if (!NativeSettingCommit.Change(() => (settings.ReplayStagingFolder, settings.ReplayStagingDisabled),
                value => (settings.ReplayStagingFolder, settings.ReplayStagingDisabled) = value, (next, disabled)))
            {
                status.Text = "Could not save the staging folder. The previous choice is unchanged.";
                return;
            }
            Recorder.Instance.RecordingFolderChanged();
            status.Text = disabled ? "Staging is off for new replays. Existing transfers will continue." :
                next == null ? "Automatic SSD staging selected. Saves go directly to Clips if the SSD cannot be verified." :
                    "SSD staging folder saved. It will be used for eligible saves to a separate hard drive.";
        }

        choose.Click += async (_, _) =>
        {
            if (!Allowed() || busy) return;
            var picker = new OpenFolderDialog { Title = "Choose a folder on a separate SSD" };
            try
            {
                if (settings.ReplayStagingFolder is { } initial) picker.InitialDirectory = initial;
                var owner = Window.GetWindow(this);
                if ((owner == null ? picker.ShowDialog() : picker.ShowDialog(owner)) != true) return;
                busy = true;
                status.Text = "Verifying the SSD folder...";
                Refresh();
                string? selected = CatalogPaths.LocalPath(picker.FolderName);
                if (selected == null) { status.Text = "Choose an ordinary local folder on a fixed SSD."; return; }
                string destination = settings.ClipsFolder;
                string[] roots = [destination, .. settings.AdditionalClipSources ?? []];
                string? problem = await Task.Run(() => VerifyReplayStagingFolderAsync(selected, destination, roots));
                if (!SavedRecordingFolders.Paths.Equals(destination, settings.ClipsFolder) ||
                    !roots.SequenceEqual(new[] { settings.ClipsFolder }.Concat(settings.AdditionalClipSources ?? []), SavedRecordingFolders.Paths))
                    status.Text = "The clip folders changed. Choose the SSD folder again.";
                else if (problem != null) status.Text = problem;
                else Save(selected);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                status.Text = "Could not access that folder. Choose a different local SSD folder.";
            }
            finally { busy = false; Refresh(); }
        };
        automatic.Click += (_, _) => { if (!busy) Save(null); Refresh(); };
        clear.Click += (_, _) => { if (!busy) Save(null, disabled: true); Refresh(); };
        Refresh();
        Row(group, "Replay staging folder", help, panel);
    }

    internal static string? ReplayStagingVolumeProblem(string? sourceVolume, string? destinationVolume,
        RecordingDestinationMedia.BackingMedia media)
    {
        if (sourceVolume == null || destinationVolume == null)
            return "Could not verify both drives. Make sure the SSD and Clips folder are accessible.";
        if (StringComparer.OrdinalIgnoreCase.Equals(sourceVolume, destinationVolume))
            return "Choose an SSD on a different volume from the Clips folder.";
        return media == RecordingDestinationMedia.BackingMedia.Ssd ? null :
            "That drive could not be verified as an SSD. Choose a fixed SSD folder.";
    }

    private static async Task<string?> VerifyReplayStagingFolderAsync(string path, string destination, string[] roots)
    {
        string area = ReplayArchiveStore.SelectedStagingRoot(path)!;
        if (ClipLibrary.IsMomentsPath(area) || ManagedLibraryArea.Contains(area) ||
            !ReplayStagingRuntime.OutsideLibraries(path, roots))
            return "Choose a staging folder outside your clip libraries and Muninn's managed folders.";
        if (new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed ||
            LibraryFiles.InspectPath(area, directory: true) == ClipAvailability.Unavailable)
            return "Choose an accessible local SSD folder that is not linked or redirected.";
        using var sourcePin = LibraryFiles.OpenSafeDirectory(path);
        string? sourceVolume = LibraryFiles.RootVolume(path), destinationVolume = LibraryFiles.RootVolume(destination);
        var media = RecordingDestinationMedia.BackingMedia.Unknown;
        if (sourceVolume != null && destinationVolume != null && sourceVolume != destinationVolume)
            media = await RecordingDestinationMedia.ClassifyAsync(path, CancellationToken.None).ConfigureAwait(false);
        if (sourceVolume != LibraryFiles.RootVolume(path) || destinationVolume != LibraryFiles.RootVolume(destination))
            return "A drive changed during verification. Choose the SSD folder again.";
        return ReplayStagingVolumeProblem(sourceVolume, destinationVolume, media);
    }
}
