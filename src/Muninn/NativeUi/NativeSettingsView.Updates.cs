using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Muninn.Updates;

namespace Muninn.NativeUi;

internal sealed record NativeUpdateObservation(bool Checking, DateTime? LastChecked, string? AvailableVersion, string? Error);
internal sealed record NativeUpdateSettingsAccess(
    Func<bool> Admitted, Func<bool> Enabled, Func<NativeUpdateObservation> Read,
    Func<Task> Check, Func<bool, bool> SaveAutomatic, Action<Action> Subscribe, Action<Action> Unsubscribe,
    Func<bool>? CanInstall = null, Func<IProgress<double>, Task<string?>>? Install = null);

internal sealed partial class NativeSettingsView
{
    // Compose the live Settings service here instead of changing the frozen
    // constructor or the shell Activity/notification implementation.
    internal void AttachUpdateSettings(bool dense)
    {
        var about = sections.Single(s => s.Key == "general").Groups.Single(g => g.Label == "About");
        var oldRows = about.Rows.Where(r => r.Search.StartsWith("Updates ", StringComparison.Ordinal) ||
            r.Search.StartsWith("Check for updates automatically ", StringComparison.Ordinal)).ToArray();
        if (oldRows.Length != 2) return; // already composed or a different layout
        foreach (var row in oldRows)
        {
            about.Rows.Remove(row);
            about.Body.Children.Remove(row.Root);
            rowBorders.Remove(row.Root);
        }
        var settings = AppSettings.Current;
        bool Admitted() => NativeWindow.LiveRecorderAllowed && IsLoaded && IsVisible;
        var access = new NativeUpdateSettingsAccess(Admitted, () => Updater.IsEnabled,
            () => new(Updater.IsChecking, Updater.LastChecked, Updater.Available?.Version.Display, Updater.LastError),
            async () => { if (Admitted() && Updater.IsEnabled) await Updater.CheckAsync(); },
            requested => Admitted() && Updater.IsEnabled &&
                NativeSettingCommit.Change(() => settings.CheckForUpdates, value => settings.CheckForUpdates = value, requested),
            callback => Updater.Changed += callback, callback => Updater.Changed -= callback,
            () => Updater.Available is { } release && Updater.CanDownloadPersonal(release),
            InstallVerifiedUpdateAsync);
        Row(about, "Updates", "Availability from the configured release service. Checking does not install or restart Muninn.",
            CreateUpdateSettingsPanel(settings, access));
        ApplyDensity(dense);
        ApplyFilter();
    }

    private async Task<string?> InstallVerifiedUpdateAsync(IProgress<double> progress)
    {
        if (!NativeWindow.LiveRecorderAllowed || Updater.Available is not { } release ||
            !Updater.CanDownloadPersonal(release)) return "No verified update is available.";
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        string package = await Updater.DownloadPersonalAsync(release, progress, timeout.Token);
        bool setup = Path.GetExtension(package).Equals(".exe", StringComparison.OrdinalIgnoreCase);
        string? block = PersonalInstaller.AutomaticInstallBlock;
        string? manual = PersonalInstaller.ManualFallbackReason(setup, block,
            setup && block == null && PersonalInstaller.SupportsHandoff(package, release.Version));
        if (manual != null)
        {
            System.Diagnostics.Process.Start(PersonalInstaller.CreatePackageRevealStartInfo(package))?.Dispose();
            return $"{manual} Verified package: {package}";
        }
        var app = (App)Application.Current;
        if (app.UpdateShutdownBlock is { } shutdownBlock) return shutdownBlock;
        if (!Muninn.Views.ModalDialog.AskConfirmation(Window.GetWindow(this),
            $"Muninn {release.Version.Display} is verified. Installing stops recording and discards the unsaved replay buffer. Save any clip you need first. Muninn will reopen when setup finishes.",
            "Install Muninn update", "Install and restart")) return "Installation canceled.";
        if (app.UpdateShutdownBlock is { } secondBlock) return secondBlock;
        using var handoff = await PersonalInstaller.PrepareAsync(release, package, timeout.Token);
        return await app.QuitForPersonalUpdateAsync(handoff) ? null : "Installation canceled.";
    }

    internal FrameworkElement CreateUpdateSettingsPanel(AppSettings settings, NativeUpdateSettingsAccess access)
    {
        var panel = new StackPanel();
        var automatic = SwitchControl("Check for updates automatically", "Checkforupdatesautomatically",
            settings.CheckForUpdates, out var toggle);
        var autoLine = new DockPanel();
        DockPanel.SetDock(automatic, Dock.Right);
        autoLine.Children.Add(automatic);
        autoLine.Children.Add(Note("Check automatically"));
        var version = Note("Installed version: " + AppVersion.Current.Display);
        AutomationProperties.SetAutomationId(version, "UpdateInstalledVersion");
        var status = Note("");
        AutomationProperties.SetAutomationId(status, "UpdateAvailabilityStatus");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var checkedAt = Note("");
        AutomationProperties.SetAutomationId(checkedAt, "UpdateLastChecked");
        var manual = ActionButton("Check for updates", "CheckForUpdatesNow");
        panel.Children.Add(version);
        panel.Children.Add(autoLine);
        panel.Children.Add(status);
        panel.Children.Add(checkedAt);
        panel.Children.Add(manual);
        var install = ActionButton("Download and install", "InstallMuninnUpdate");
        install.Visibility = Visibility.Collapsed;
        panel.Children.Add(install);
        bool busy = false, syncing = false, subscribed = false;
        bool Allowed() => access.Admitted() && access.Enabled();

        void Render()
        {
            syncing = true;
            try
            {
                toggle.IsChecked = settings.CheckForUpdates;
                toggle.IsEnabled = Allowed() && !busy;
                manual.IsEnabled = false;
                install.IsEnabled = false;
                install.Visibility = Visibility.Collapsed;
                checkedAt.Text = "";
                if (!access.Admitted())
                {
                    status.Text = "Protected preview: no update service access.";
                    return;
                }
                if (!access.Enabled())
                {
                    status.Text = "Update checks unavailable in this isolated profile. Your automatic-check preference is retained.";
                    return;
                }
                var state = access.Read();
                manual.IsEnabled = !busy && !state.Checking;
                if (state.AvailableVersion != null && access.Install != null && access.CanInstall?.Invoke() == true)
                {
                    install.Visibility = Visibility.Visible;
                    install.IsEnabled = !busy && !state.Checking;
                }
                if (state.LastChecked is { } time)
                    checkedAt.Text = "Last checked: " + time.ToString("g");
                status.Text = busy || state.Checking ? "Checking for updates..." :
                    state.Error != null ? "Could not check for updates: " + state.Error :
                    state.AvailableVersion != null ? "Update available: " + state.AvailableVersion :
                    state.LastChecked.HasValue ? "No newer release was found." : "Not checked yet.";
            }
            finally { syncing = false; }
        }

        void Changed()
        {
            Dispatcher.BeginInvoke(new Action(() => { if (panel.IsLoaded && panel.IsVisible) Render(); }));
        }
        void Observe()
        {
            bool observe = panel.IsLoaded && panel.IsVisible && Allowed();
            if (observe && !subscribed) { access.Subscribe(Changed); subscribed = true; }
            else if (!observe && subscribed) { access.Unsubscribe(Changed); subscribed = false; }
            Render();
        }
        panel.Loaded += (_, _) => Observe();
        panel.IsVisibleChanged += (_, _) => Observe();
        panel.Unloaded += (_, _) =>
        {
            if (subscribed) { access.Unsubscribe(Changed); subscribed = false; }
        };
        manual.Click += async (_, _) =>
        {
            if (!Allowed() || busy || !manual.IsEnabled || access.Read().Checking) return;
            busy = true;
            Render();
            string? failure = null;
            try { await access.Check(); }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Updater, "Manual update check failed", ex);
                failure = "Could not check for updates.";
            }
            finally
            {
                busy = false;
                Render();
                if (failure != null && Allowed()) status.Text = failure;
            }
        };
        install.Click += async (_, _) =>
        {
            if (!Allowed() || busy || !install.IsEnabled || access.Install == null) return;
            busy = true;
            Render();
            string? result;
            try
            {
                status.Text = "Downloading verified update...";
                result = await access.Install(new Progress<double>(value =>
                    { if (busy) status.Text = $"Downloading verified update: {value:P0}"; }));
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Updater, "Update installation failed", ex);
                result = ex.Message;
            }
            finally { busy = false; Render(); }
            if (result != null && Allowed()) status.Text = result;
        };
        toggle.Click += (_, _) =>
        {
            if (syncing) return;
            bool accepted = false;
            try { if (Allowed() && !busy) accepted = access.SaveAutomatic(toggle.IsChecked == true); }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Settings, "Update preference could not be saved", ex); }
            Render();
            if (!accepted && Allowed()) status.Text = "Automatic-check preference could not be saved; previous choice retained.";
        };
        Render();
        return panel;
    }
}
