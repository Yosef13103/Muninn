using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using QuickClip.Shell;

namespace QuickClip.Updates;

/// <summary>Hands an approved update to a worker running outside the installation directory.</summary>
internal static class PersonalInstaller
{
    internal const string Protocol = "Muninn setup (in-place update v1)";
    internal const string Inventory = "quickclip-install-files.txt";
    private static string UpdateRoot => Path.Combine(AppProfile.LocalDirectory, "updates");
    internal static string LeasePath => Path.Combine(UpdateRoot, "install.lock");

    internal static string? PendingRecoveryScript()
    {
        string pending = Path.Combine(UpdateRoot, "pending");
        if (!File.Exists(pending)) return null;
        RequireOrdinaryPath(pending);
        string id = File.ReadAllText(pending);
        if (!Guid.TryParseExact(id, "N", out _))
            throw new InvalidOperationException("The pending update marker is damaged.");
        string script = Path.Combine(UpdateRoot, id, "install.ps1");
        RequireOrdinaryPath(script);
        return script;
    }

    internal static string? ShutdownBlock(bool editorExport, bool montageExport, bool savingClip) =>
        editorExport || montageExport ? "Finish the active export before installing the update." :
        savingClip ? "Finish saving the current clip before installing the update." : null;

    internal static string? AutomaticInstallBlock
    {
        get
        {
            bool enabled = Updater.IsEnabled;
            bool registered = enabled && Updater.IsPersonalInstalledCopy;
            return GetAutomaticInstallBlock(enabled, registered,
                registered && File.Exists(Path.Combine(AppContext.BaseDirectory, Inventory)));
        }
    }

    internal static bool CanApply => AutomaticInstallBlock == null;

    internal static string? GetAutomaticInstallBlock(bool enabled, bool registered, bool hasInventory) =>
        !enabled ? "Automatic updates are disabled in this profile." :
        !registered ? "This executable is not the registered Personal installation." :
        !hasInventory ? "The installation's owned-file inventory is missing." : null;

    internal static string? ManualFallbackReason(bool setup, string? installBlock, bool supportsHandoff) =>
        !setup ? "Portable copies require a manual update." :
        installBlock ?? (supportsHandoff ? null : "This setup does not support the expected automatic update protocol or version.");

    internal static ProcessStartInfo CreatePackageRevealStartInfo(string package)
    {
        if (!Path.IsPathFullyQualified(package) || package.Contains('"'))
            throw new ArgumentException("Expected an absolute package path.", nameof(package));
        // Explorer parses its own /select, syntax, not a conventional argv array.
        return new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
            $"/select,\"{package}\"") { UseShellExecute = true };
    }

    internal static bool CanStartInstalledApp()
    {
        if (!Updater.IsEnabled || !Updater.IsPersonalInstalledCopy) return true;
        try
        {
            using var lease = File.Open(LeasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (IOException) { return false; }
    }

    internal static string CreateStagingDirectory()
    {
        RequireOrdinaryPath(AppProfile.LocalDirectory);
        Directory.CreateDirectory(UpdateRoot);
        RequireOrdinaryPath(UpdateRoot);
        string work = Path.Combine(UpdateRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        return work;
    }

    // Inspect existing ancestors too. Unknown or redirected locations are left for manual installation.
    internal static void RequireOrdinaryPath(string path)
    {
        string? root = Path.GetPathRoot(path);
        if (!Path.IsPathFullyQualified(path) || root?.Length != 3 || root[1] != ':')
            throw new InvalidOperationException("The updater requires a local drive.");
        for (string? entry = path; entry != null; entry = Path.GetDirectoryName(entry))
        {
            try
            {
                if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("The updater cannot use a redirected file or folder.");
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        }
    }

    internal static bool SupportsHandoff(string package, AppVersion version)
    {
        var info = FileVersionInfo.GetVersionInfo(package);
        // Inno pads its PE string resources. Compare the description without that padding.
        return info.FileDescription?.TrimEnd(' ') == Protocol &&
            (info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart) ==
            (version.Major, version.Minor, version.Patch, 0);
    }

    internal sealed record MigrationSetup(string Path, AppVersion Version, long Bytes, string Sha256);

    // The fixture adapter holds both application lifecycles quiescent, including through restore.
    // It owns registration and installation changes. This seam does not resolve any Windows locations.
    internal static async Task<PersonalProfileMigration.PortableActivation?> TryMigrateInstalledFixtureAsync(
        string fixtureRoot, LegacyInstallRegistration registration, AppVersion legacyVersion,
        ReleaseInfo bridgeRelease, string bridgePackage, MigrationSetup setup, PersonalProfileMigrationRequest profile,
        Func<IDisposable> acquireQuiescence, Func<string, bool> approve,
        Func<string, PersonalProfileMigration.PortableActivation, Task> installAndSwitch, Action restoreInstall,
        CancellationToken token = default)
    {
        if (!Path.IsPathFullyQualified(fixtureRoot))
            throw new InvalidOperationException("The fixture requires an absolute root.");
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fixtureRoot));
        RequireOrdinaryPath(root);
        if (root.Length <= 3 || root.IndexOf(':', 2) >= 0 || !Directory.Exists(root))
            throw new InvalidOperationException("An existing disposable fixture root is required.");

        string Confine(string? path)
        {
            if (path is null || !Path.IsPathFullyQualified(path))
                throw new InvalidOperationException("The fixture requires explicit absolute paths.");
            string full = Path.GetFullPath(path);
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                full.IndexOf(':', 2) >= 0)
                throw new InvalidOperationException("A migration path is outside the disposable fixture.");
            RequireOrdinaryPath(full);
            return full;
        }

        foreach (string? path in new[] { registration.Executable, registration.InstallLocation,
                     profile.SourceSettingsDirectory, profile.SourceLocalDirectory, profile.LegacyDefaultClipsDirectory,
                     profile.LegacySharedDirectory, profile.StagingRoot, profile.TargetSettingsDirectory,
                     profile.TargetLocalDirectory })
            Confine(path);
        if (registration.UninstallString.Length < 3 || registration.UninstallString[0] != '"' ||
            registration.UninstallString[^1] != '"')
            throw new InvalidOperationException("The fixture requires an exact registered legacy uninstaller.");
        Confine(registration.UninstallString[1..^1]);

        string bridge = Confine(bridgePackage);
        string package = Confine(setup.Path);
        token.ThrowIfCancellationRequested();
        using var lifecycle = acquireQuiescence() ?? throw new InvalidOperationException("The fixture lifecycle is occupied.");
        using var legacyLock = File.Open(Confine(registration.Executable), FileMode.Open, FileAccess.Read, FileShare.Read);
        using var bridgeLock = File.Open(bridge, FileMode.Open, FileAccess.Read, FileShare.Read);
        LegacyMigrationBridgePreflight.Verify(registration, legacyVersion, bridgeRelease, bridge);

        using var packageLock = File.Open(package, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (setup.Version.IsPrerelease || Path.GetFileName(package) != $"Muninn-{setup.Version}-setup.exe" ||
            !Updater.HasPersonalPackagePin(setup.Bytes, setup.Sha256) || packageLock.Length != setup.Bytes ||
            !SupportsHandoff(package, setup.Version) ||
            !Convert.ToHexString(SHA256.HashData(packageLock)).Equals(setup.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The Muninn setup does not match the trusted package pin.");

        // A published profile alone is not proof that the installation switch
        // completed. Do not replay an installer callback against an existing
        // target (including an interrupted or already successful transaction).
        if (Path.Exists(Path.GetDirectoryName(Confine(profile.TargetSettingsDirectory))!))
            throw new InvalidOperationException("A migration target already exists. Verify the retained activation and installation state before retrying.");
        token.ThrowIfCancellationRequested();
        if (!approve($"Move your QuickClip Personal settings and clip library to Muninn {setup.Version}? " +
                     "Your recordings will stay in their current folders."))
            return null;

        var activated = PersonalProfileMigration.ActivatePortable(profile, token);
        bool switching = false;
        try
        {
            token.ThrowIfCancellationRequested();
            switching = true;
            await installAndSwitch(package, activated);
            return activated;
        }
        catch (Exception failure)
        {
            // Restore installation state and profile independently while the lifecycle
            // lease is still held. A registration rollback failure must not suppress
            // the profile rollback, nor be reported as successful recovery.
            var recoveryFailures = new List<Exception> { failure };
            if (switching)
            {
                try { restoreInstall(); }
                catch (Exception recoveryFailure) { recoveryFailures.Add(recoveryFailure); }
            }
            try { PersonalProfileMigration.RollbackPortable(profile.StagingRoot, activated, quiescenceConfirmed: true); }
            catch (Exception recoveryFailure) { recoveryFailures.Add(recoveryFailure); }
            if (recoveryFailures.Count > 1)
                throw new AggregateException("Migration recovery is incomplete. Keep the profile and backup for recovery.",
                    recoveryFailures);
            throw;
        }
    }

    internal static async Task<Handoff> PrepareAsync(ReleaseInfo release, string package, CancellationToken ct)
    {
        if (!CanApply || release.Setup is not { Sha256: { } hash } asset || !SupportsHandoff(package, release.Version) ||
            !Updater.TryPersonalVersion(release.Tag, out var version) || version != release.Version || !(version > AppVersion.Current))
            throw new InvalidOperationException("This installation requires the manual setup.");
        string exe = Environment.ProcessPath!;
        string work = Path.GetDirectoryName(package)!;
        RequireOrdinaryPath(exe);
        RequireOrdinaryPath(package);
        if (!string.Equals(Path.GetDirectoryName(work), UpdateRoot, StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(package) != $"QuickClip-Personal-{version}-setup.exe")
            throw new InvalidOperationException("Unexpected update staging location.");

        using var current = Process.GetCurrentProcess();
        string script = Path.Combine(work, "install.ps1");
        using (var resource = typeof(PersonalInstaller).Assembly.GetManifestResourceStream("QuickClip.PersonalInstall.ps1")!)
        using (var output = new FileStream(script, FileMode.CreateNew))
            await resource.CopyToAsync(output, ct);

        var plan = new
        {
            Executable = exe, Package = Path.GetFileName(package), asset.Size, Sha256 = hash,
            CurrentVersion = AppVersion.Current.ToString(), Version = version.ToString(), ParentId = current.Id,
            ParentStart = current.StartTime.ToFileTimeUtc().ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        await File.WriteAllTextAsync(Path.Combine(work, "plan.json"), JsonSerializer.Serialize(plan), ct);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = work
        };
        foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-STA", "-ExecutionPolicy", "Bypass", "-File", script })
            start.ArgumentList.Add(argument);

        var process = Process.Start(start) ?? throw new Win32Exception("Could not start the update worker.");
        var handoff = new Handoff(work, process);
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromMinutes(2));
            while (!File.Exists(Path.Combine(work, "ready")))
            {
                if (process.HasExited)
                {
                    string error = Path.Combine(work, "error.txt");
                    throw new InvalidOperationException(File.Exists(error) ? File.ReadAllText(error) : "The update worker did not start.");
                }
                await Task.Delay(100, deadline.Token);
            }
            return handoff;
        }
        catch
        {
            handoff.Dispose();
            throw;
        }
    }

    internal sealed class Handoff(string work, Process worker) : IDisposable
    {
        private bool _committed;

        internal void Commit()
        {
            if (worker.HasExited) throw new InvalidOperationException("The update worker stopped before QuickClip could close.");
            using (new FileStream(Path.Combine(work, "commit"), FileMode.CreateNew)) { }
            _committed = true;
        }

        public void Dispose()
        {
            try
            {
                if (!_committed && !worker.HasExited) worker.Kill();
            }
            catch (InvalidOperationException) { }
            catch (Win32Exception ex) { Log.Failure(DiagnosticCategory.Updater, "Could not stop the update worker", ex); }
            finally { worker.Dispose(); }
        }
    }
}
