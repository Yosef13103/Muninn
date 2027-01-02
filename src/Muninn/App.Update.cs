using System.Windows;
using Muninn.Shell;
using Muninn.Updates;

namespace Muninn;

public partial class App
{
    internal static bool IsQuittingForUpdate => Current is App { _quittingForUpdate: true };
    private bool _quittingForUpdate;

    private async Task<PersonalInstaller.Handoff?> PrepareExitUpdateAsync(bool windowOpen)
    {
        if (!_nativeProduction || _quittingForUpdate || !Updater.IsEnabled ||
            Updater.Automatic.Ready is not { Setup: true } ready) return null;
        bool Eligible() => AutomaticUpdates.CanApply(AppSettings.Current, ready, Updater.Available,
            Updater.IsPersonalInstalledCopy, Updater.AvailableIsCached, Updater.LastError, Updater.IsChecking)
            && Updater.Automatic.Ready == ready && UpdateShutdownBlock == null;
        try
        {
            if (!Eligible() || !PersonalInstaller.CanApply || PersonalInstaller.PendingRecoveryScript() != null) return null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var handoff = await Task.Run(() => PersonalInstaller.PrepareCachedAsync(ready, Updater.PackageCache, timeout.Token,
                showWindow: windowOpen));
            if (Eligible()) return handoff;
            handoff.Dispose();
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Updater, "Automatic install deferred", ex);
        }
        return null;
    }

    private bool CanOpenDuringUpdate(string[] args)
    {
        if (!Updater.IsEnabled || !Updater.IsPersonalInstalledCopy) return true;
        try
        {
            if (!PersonalInstaller.CanStartInstalledApp()) return false;
            if (PersonalInstaller.PendingRecoveryScript() is null) return true;
            // Shown at Windows startup too: not starting without a word looks like a broken install.
            MessageBox.Show($"An update was interrupted. Close Setup, then run the latest {AppProfile.Name} installer from GitHub in the same folder. Keep the update files and backup until the repair finishes.",
                AppProfile.Name + " update", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MessageBox.Show($"{AppProfile.Name} could not read its pending update. " + ex.Message, AppProfile.Name + " update",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        return false;
    }

    internal string? UpdateShutdownBlock =>
        PersonalInstaller.ShutdownBlock(_main?.HasActiveEditorExport == true || Media.MediaJobs.Current.Busy, false,
            _main?.IsSavingClip == true || BackgroundActivity.Snapshot(0).Any(a => a.Label == "Saving clip"));

    internal async Task<bool> QuitForPersonalUpdateAsync(PersonalInstaller.Handoff handoff)
    {
        if (_quitting || _quittingForUpdate) return false;
        if (UpdateShutdownBlock is { } block) throw new InvalidOperationException(block);
        _quittingForUpdate = true;
        try { return await QuitAsync(handoff.Commit); }
        finally { _quittingForUpdate = false; }
    }
}
