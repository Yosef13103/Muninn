using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;

namespace Muninn.Recording;

internal static partial class Hrimthur
{
    internal const string FileName = "Muninn.Hrimthur.msix";
    internal const string HelperName = "Muninn.Hrimthur.exe";
    internal static readonly string HelperPath = Path.Combine(AppContext.BaseDirectory, "Hrimthur", HelperName);
    private static readonly string HelperDigest = EmbeddedDigest(HelperName);
    private const string CleanupName = "Muninn.Hrimthur.Cleanup.exe";
    private const string CleanupEntry = "Muninn Hrimthur Cleanup";
    private static readonly string CleanupDigest = EmbeddedDigest(CleanupName);

    private static FileStream LockVerifiedHelper(string path, string digest)
    {
        if (!IsRegularPath(path) || digest.Length != 64) throw new InvalidDataException();
        var file = File.OpenRead(path);
        try
        {
            if (Convert.ToHexString(SHA256.HashData(file)) != digest) throw new InvalidDataException();
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    internal static bool SyncCleanup()
    {
        if (!Supported || CleanupDigest.Length != 64 || !InstalledApp || AppSettings.SaveDisabled) return true;
        try
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), CleanupName);
            string command = $"\"{path}\" --check";
            using var receipt = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Receipt);
            using var user = WindowsIdentity.GetCurrent();
            bool owned = receipt?.GetValue("OwnerAndHash") is string value &&
                value.StartsWith(user.User!.Value + "/", StringComparison.Ordinal);
            const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(run, writable: true);
            var existing = key?.GetValue(CleanupEntry);
            if (owned)
            {
                using var file = LockVerifiedHelper(path, CleanupDigest);
                if (existing != null) return command.Equals(existing);
                if (command.Length > 260) return false;
                using var writable = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(run);
                writable.SetValue(CleanupEntry, command);
            }
            else if (command.Equals(existing)) key!.DeleteValue(CleanupEntry, false);
            return true;
        }
        catch (Exception) { return false; }
    }

    internal static void RestartOnExit(bool remove)
    {
        try
        {
            if (!InstalledApp || AppSettings.SaveDisabled) throw new InvalidOperationException();
            string path = Path.Combine(AppContext.BaseDirectory, "Hrimthur", CleanupName);
            using var file = LockVerifiedHelper(path, CleanupDigest);
            var command = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory };
            command.ArgumentList.Add(remove ? "--remove-restart" : "--restart");
            command.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            using var child = Process.Start(command) ?? throw new IOException();
        }
        catch (Exception) { System.Windows.MessageBox.Show(NativeUi.UiText.Get("border.restart.failed"), AppProfile.Name); }
    }

    internal static ProcessStartInfo Command(bool remove, int waitFor = 0)
    {
        if (waitFor < 0 || (!remove && waitFor != 0)) throw new ArgumentOutOfRangeException(nameof(waitFor));
        using var identity = WindowsIdentity.GetCurrent();
        string owner = identity.User?.Value ?? throw new InvalidOperationException();
        var start = new ProcessStartInfo(HelperPath)
        {
            UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory
        };
        start.ArgumentList.Add(remove ? "--remove" : "--install");
        start.ArgumentList.Add(owner);
        start.ArgumentList.Add(waitFor.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return start;
    }

    private static Process StartChange(bool remove, int waitFor = 0)
    {
        // Deny replacement while ShellExecute hands the verified helper to Windows.
        using var file = LockVerifiedHelper(HelperPath, HelperDigest);
        return Process.Start(Command(remove, waitFor)) ?? throw new IOException();
    }
}
