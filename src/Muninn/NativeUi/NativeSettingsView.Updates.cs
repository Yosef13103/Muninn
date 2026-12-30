using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Muninn.Updates;

namespace Muninn.NativeUi;

internal sealed record NativeUpdateObservation(bool Checking, DateTime? LastChecked, string? AvailableVersion, string? Error, bool IsCached = false);
internal sealed record NativeUpdateSettingsAccess(
    Func<bool> Admitted, Func<bool> Enabled, Func<NativeUpdateObservation> Read,
    Func<Task> Check, Func<bool, bool> SaveAutomatic, Action<Action> Subscribe, Action<Action> Unsubscribe,
    Func<bool>? CanInstall = null, Func<IProgress<double>, Task<string?>>? Install = null,
    Func<bool, bool, bool>? SaveDelivery = null, Func<bool>? SupportsExitInstall = null);

internal sealed partial class NativeSettingsView
{
    // Compose the live Settings service here instead of changing the frozen
    // constructor or the shell Activity/notification implementation.
    internal void AttachUpdateSettings(bool dense)
    {
        var general = sections.Single(s => s.Key == "general");
        var about = general.Groups.Single(g => g.Label == "About");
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
        // Update checks do not issue recorder commands. Keep protected previews and isolated profiles out.
        bool Admitted() => Application.Current is App { NativeProduction: true } && IsLoaded && IsVisible;
        bool Save(bool check, bool download, bool install)
        {
            if (!Admitted() || !Updater.IsEnabled) return false;
            bool accepted = NativeSettingCommit.Change(
                () => (settings.CheckForUpdates, settings.AutoDownloadUpdates, settings.AutoInstallUpdates),
                value => (settings.CheckForUpdates, settings.AutoDownloadUpdates, settings.AutoInstallUpdates) = value,
                (check, check && download, check && download && install));
            if (accepted) Updater.RefreshAutomation();
            return accepted;
        }
        var access = new NativeUpdateSettingsAccess(Admitted, () => Updater.IsEnabled,
            () => new(Updater.IsChecking, Updater.LastChecked, Updater.Available?.Version.Display, Updater.LastError,
                Updater.AvailableIsCached),
            async () => { if (Admitted() && Updater.IsEnabled) await Updater.CheckAsync(); },
            requested => Save(requested, settings.AutoDownloadUpdates, settings.AutoInstallUpdates),
            callback => Updater.Changed += callback, callback => Updater.Changed -= callback,
            () => NativeWindow.LiveRecorderAllowed && Updater.Available is { } release && Updater.CanDownloadPersonal(release),
            InstallVerifiedUpdateAsync,
            (download, install) => Save(settings.CheckForUpdates, download, install),
            () => PersonalInstaller.CanApply);
        // Updates lead the General page so availability shown by the shell lands on the control itself.
        var updates = Group(general, "Updates");
        general.Root.Children.Remove(updates.Root);
        general.Root.Children.Insert(general.Root.Children.IndexOf(general.Heading) + 1, updates.Root);
        general.Groups.Remove(updates);
        general.Groups.Insert(0, updates);
        // The card heading already says Updates; the panel leads with the result instead of repeating it.
        AddRow(updates, CreateUpdateSettingsPanel(settings, access), "Updates",
            "Installed version availability release service last checked check for updates automatically download install");
        ApplyDensity(dense);
        ApplyFilter();
    }

    private TextBlock? generalUpdateMark;

    /// <summary>Shows a (!) on the General category while an update is available, since Updates lead that page.</summary>
    internal void ShowUpdateAttention(string? version) =>
        ShowCategoryMark("general", "General", ref generalUpdateMark, "SettingsGeneralUpdate",
            version == null ? null : $"update {version} available");

    /// <summary>Opens General at the Updates group and focuses its install control when one is offered, otherwise the manual check.</summary>
    internal void SelectUpdatesFromShell()
    {
        SelectFromShell("general");
        var group = sections.FirstOrDefault(s => s.Key == "general")?.Groups.FirstOrDefault(g => g.Label == "Updates");
        if (group == null) return;
        group.Root.BringIntoView();
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            if (!IsLoaded || !IsVisible || selected != "general" || search.Text.Length != 0) return;
            group.Root.BringIntoView();
            var buttons = new List<Button>();
            Collect(group.Root, buttons);
            (buttons.FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == "InstallMuninnUpdate" && b.IsVisible && b.IsEnabled) ??
                buttons.FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == "CheckForUpdatesNow" && b.IsEnabled))?.Focus();
        }));
        static void Collect(DependencyObject node, List<Button> found)
        {
            if (node is Button button) found.Add(button);
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) Collect(child, found);
        }
    }

    private async Task<string?> InstallVerifiedUpdateAsync(IProgress<double> progress)
    {
        if (!NativeWindow.LiveRecorderAllowed || Updater.Available is not { } release ||
            !Updater.CanDownloadPersonal(release)) return "No verified update is available.";
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        string package = await Updater.DownloadPersonalAsync(release, progress, timeout.Token);
        bool setup = Path.GetExtension(package).Equals(".exe", StringComparison.OrdinalIgnoreCase);
        string? manual=await Task.Run(() =>
        {
            string? block=PersonalInstaller.AutomaticInstallBlock;
            return PersonalInstaller.ManualFallbackReason(setup,block,
                setup&&block==null&&PersonalInstaller.SupportsHandoff(package,release.Version));
        },timeout.Token);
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
        AutomationProperties.SetAutomationId(panel, "UpdateSettingsPanel");
        var status = Text("", "Fg1", 14, FontWeights.SemiBold);
        AutomationProperties.SetAutomationId(status, "UpdateAvailabilityStatus");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var version = SubText(UiText.Format("settings.about.installed.version", AppVersion.InstalledDisplay));
        AutomationProperties.SetAutomationId(version, "UpdateInstalledVersion");
        version.Margin = new Thickness(0, 2, 16, 0);
        var checkedAt = SubText("");
        AutomationProperties.SetAutomationId(checkedAt, "UpdateLastChecked");
        var facts = new WrapPanel();
        facts.Children.Add(version);
        facts.Children.Add(checkedAt);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(status);
        words.Children.Add(facts);
        var mark = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        mark.SetResourceReference(Border.BackgroundProperty, "Sunken");
        var summary = new DockPanel { MinWidth = 260 };
        DockPanel.SetDock(mark, Dock.Left);
        summary.Children.Add(mark);
        summary.Children.Add(words);

        var manual = ActionButton(InterfaceText.Get("updates.check"), "CheckForUpdatesNow");
        var install = ActionButton(InterfaceText.Get("updates.install"), "InstallMuninnUpdate");
        install.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        install.Visibility = Visibility.Collapsed;
        manual.Margin = new Thickness(0, 4, 0, 4);
        var actions = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(install);
        actions.Children.Add(manual);
        // Result and actions share a line, and stack when the card is narrow.
        var lead = new Grid();
        lead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        lead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lead.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        lead.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        lead.Children.Add(summary);
        lead.Children.Add(actions);
        void Place(bool stacked)
        {
            Grid.SetRow(actions, stacked ? 1 : 0);
            Grid.SetColumn(actions, stacked ? 0 : 1);
            Grid.SetColumnSpan(actions, stacked ? 2 : 1);
            Grid.SetColumnSpan(summary, stacked ? 2 : 1);
            actions.Margin = stacked ? new Thickness(54, 8, 0, 0) : new Thickness(20, 0, 0, 0);
        }
        Place(false);
        lead.SizeChanged += (_, e) => { if (e.WidthChanged) Place(e.NewSize.Width < 560); };
        panel.Children.Add(lead);

        var divider = new Border { Height = 1, Margin = new Thickness(0, 12, 0, 10) };
        divider.SetResourceReference(Border.BackgroundProperty, "Line");
        panel.Children.Add(divider);
        ToggleButton Preference(string label, string help, string id, bool initial)
        {
            var control = SwitchControl(label, id, initial, out var button);
            AutomationProperties.SetHelpText(button, help);
            control.VerticalAlignment = VerticalAlignment.Center;
            control.Margin = new Thickness(16, 0, 2, 0);
            var line = new DockPanel { Margin = new Thickness(0, 4, 0, 6) };
            DockPanel.SetDock(control, Dock.Right);
            line.Children.Add(control);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Text(label, "Fg1", null, FontWeights.Normal));
            text.Children.Add(SubText(help));
            line.Children.Add(text);
            panel.Children.Add(line);
            return button;
        }
        var toggle = Preference(InterfaceText.Get("updates.automatic"), InterfaceText.Get("updates.automatic.help"),
            "Checkforupdatesautomatically", settings.CheckForUpdates);
        var download = Preference(InterfaceText.Get("updates.fetch"), InterfaceText.Get("updates.fetch.help"),
            "AutoDownloadUpdates", settings.AutoDownloadUpdates);
        bool installed = access.SupportsExitInstall?.Invoke() == true;
        var onExit = Preference(InterfaceText.Get("updates.exit"),
            installed ? InterfaceText.Get("updates.exit.help") : InterfaceText.Get("updates.exit.manual"),
            "AutoInstallUpdates", settings.AutoInstallUpdates);

        // The icon repeats the status text for a quick scan; it carries nothing of its own.
        string? shownMark = null;
        void Mark(string icon, string brush)
        {
            if (shownMark == icon + brush) return;
            shownMark = icon + brush;
            var glyph = new VIcon(icon, 18) { HorizontalAlignment = HorizontalAlignment.Center };
            glyph.SetResourceReference(VIcon.InkProperty, brush);
            mark.Child = glyph;
        }
        bool busy = false, syncing = false, subscribed = false;
        bool Allowed() => access.Admitted() && access.Enabled();

        void Render()
        {
            syncing = true;
            try
            {
                toggle.IsChecked = settings.CheckForUpdates;
                toggle.IsEnabled = Allowed() && !busy;
                download.IsEnabled = toggle.IsEnabled && settings.CheckForUpdates && access.SaveDelivery != null;
                download.IsChecked = settings.CheckForUpdates && settings.AutoDownloadUpdates;
                onExit.IsEnabled = download.IsEnabled && download.IsChecked == true && installed;
                onExit.IsChecked = installed && download.IsChecked == true && settings.AutoInstallUpdates;
                manual.IsEnabled = false;
                install.IsEnabled = false;
                install.Visibility = Visibility.Collapsed;
                checkedAt.Text = "";
                if (!access.Admitted())
                {
                    status.Text = InterfaceText.Get("updates.preview");
                    Mark("info", "Fg3");
                    return;
                }
                if (!access.Enabled())
                {
                    status.Text = InterfaceText.Get("updates.isolated");
                    Mark("info", "Fg3");
                    return;
                }
                var state = access.Read();
                bool fetching = access.SaveDelivery != null && Updater.Automatic.Downloading;
                bool ready = access.SaveDelivery != null && Updater.Automatic.Ready is { } package &&
                    package.Release.Version.Display == state.AvailableVersion;
                manual.IsEnabled = !busy && !state.Checking;
                if (state.AvailableVersion != null && access.Install != null && access.CanInstall?.Invoke() == true)
                {
                    install.Visibility = Visibility.Visible;
                    install.IsEnabled = !busy && !state.Checking && !fetching;
                    install.Content = !installed ? InterfaceText.Get("updates.zip") :
                        ready ? InterfaceText.Get("updates.apply") : InterfaceText.Get("updates.install");
                }
                if (state.LastChecked is { } time)
                    checkedAt.Text = InterfaceText.Format("updates.checked", time);
                bool checking = busy || state.Checking;
                if (checking) Mark("refresh", "Fg2");
                else if (state.AvailableVersion != null) Mark("import", "AccentFg");
                else if (state.Error != null) Mark("warn", "Warn");
                else if (state.LastChecked.HasValue) Mark("check", "Ok");
                else Mark("info", "Fg3");
                status.Text = checking ? InterfaceText.Get("updates.checking") :
                    fetching ? InterfaceText.Get("updates.downloading") :
                    ready ? InterfaceText.Format(onExit.IsChecked == true ? "updates.queued" : "updates.ready", state.AvailableVersion!) :
                    access.SaveDelivery != null && Updater.Automatic.RetryPending ? InterfaceText.Get("updates.retry") :
                    state.AvailableVersion != null ? state.Error != null
                        ? InterfaceText.Format("updates.available.stale", state.AvailableVersion, state.Error)
                        : InterfaceText.Format(state.IsCached ? "updates.available.cached" : "updates.available", state.AvailableVersion) :
                    state.Error != null ? InterfaceText.Format("updates.failed.reason", state.Error) :
                    InterfaceText.Get(state.LastChecked.HasValue ? "updates.none" : "updates.unchecked");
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
                failure = InterfaceText.Get("updates.failed");
            }
            finally
            {
                busy = false;
                Render();
                if (failure != null && Allowed()) { status.Text = failure; Mark("warn", "Warn"); }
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
                status.Text = InterfaceText.Get("updates.downloading");
                result = await access.Install(new Progress<double>(value =>
                    { if (busy) status.Text = InterfaceText.Format("updates.downloading.progress", value); }));
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Updater, "Update installation failed", ex);
                result = ex.Message;
            }
            finally { busy = false; Render(); }
            if (result != null && Allowed()) status.Text = result;
        };
        download.Click += (_, _) => SavePreference(() => download.IsEnabled &&
            access.SaveDelivery?.Invoke(download.IsChecked == true, onExit.IsChecked == true) == true);
        onExit.Click += (_, _) => SavePreference(() => onExit.IsEnabled &&
            access.SaveDelivery?.Invoke(true, onExit.IsChecked == true) == true);
        toggle.Click += (_, _) => SavePreference(() => access.SaveAutomatic(toggle.IsChecked == true));
        void SavePreference(Func<bool> save)
        {
            if (syncing) return;
            bool accepted = false;
            try { if (Allowed() && !busy) accepted = save(); }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Settings, "Update preference could not be saved", ex); }
            Render();
            if (!accepted && Allowed()) status.Text = InterfaceText.Get("updates.automatic.failed");
        }
        Render();
        return panel;
    }
}
