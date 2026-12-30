using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Muninn.NativeUi;
using Muninn.Updates;

namespace Muninn.Recording;

internal static partial class Hrimthur
{
    internal const string Family = "Muninn.Hrimthur_s8rrd2c4jkh72";
    internal const string FullName = "Muninn.Hrimthur_0.4.0.1_x64__s8rrd2c4jkh72";
    internal const string Publisher = "CN=Muninn Hrimthur";
    private const string Receipt = @"SOFTWARE\Muninn\Hrimthur";
    internal static readonly string Payload = Path.Combine(AppContext.BaseDirectory, "Hrimthur", FileName);
    internal static readonly string Digest = EmbeddedDigest(FileName);

    private static string EmbeddedDigest(string name)
    {
        using var stream = typeof(Hrimthur).Assembly.GetManifestResourceStream(name);
        return stream == null ? "" : Convert.ToHexString(SHA256.HashData(stream));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(ref uint length, StringBuilder name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagesByPackageFamily(string family, ref uint count, IntPtr names,
        ref uint length, IntPtr buffer);

    internal static bool Supported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
    private static bool InstalledApp => AppProfile.IsPersonal && AppProfile.UsesDefaultDataRoot &&
        Updater.IsPersonalInstalledCopy;

    // A missing offline payload prevents installation, never removal of an existing registration.
    internal static string? BlockedReason(bool remove) => CheckRequirements(remove, Supported,
        InstalledApp, Digest.Length == 64, File.Exists(Payload));

    internal static string? CheckRequirements(bool remove, bool supported, bool installedApp,
        bool bundled, bool payload) =>
        !supported ? "border.windows11" :
        !installedApp ? "border.installed.only" :
        remove ? null :
        !bundled ? "border.not.bundled" :
        !payload ? "border.unavailable" : null;

    internal static bool Available => BlockedReason(false) == null;

    internal static bool Active { get; } = HasIdentity();

    private static bool HasIdentity()
    {
        if (!Supported || !InstalledApp) return false;
        uint length = 256;
        var name = new StringBuilder((int)length);
        return GetCurrentPackageFullName(ref length, name) == 0 &&
            name.ToString().Equals(FullName, StringComparison.OrdinalIgnoreCase);
    }

    // A failed registration can leave just the certificate. Keep removal available.
    internal static bool CanRemove => Registered || HasReceipt();

    private static bool HasReceipt()
    {
        if (!Supported || !InstalledApp) return false;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Receipt);
            return key?.GetValue("OwnerAndHash") is string;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    internal static bool Registered
    {
        get
        {
            if (Active) return true;
            if (!Supported || !InstalledApp) return false;
            uint count = 0, length = 0;
            return GetPackagesByPackageFamily(Family, ref count, IntPtr.Zero, ref length, IntPtr.Zero) == 122 &&
                count > 0; // ERROR_INSUFFICIENT_BUFFER on sizing call
        }
    }

    private static bool IsRegularPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            !File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
        for (var dir = Directory.GetParent(path); dir != null; dir = dir.Parent)
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        return true;
    }

    internal static bool Verify(string path)
    {
        if (!IsRegularPath(path)) return false;
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)) == Digest;
    }

    internal static string Change(bool remove)
    {
        try
        {
            if (BlockedReason(remove) is string blocked) return blocked;
            if (CanRemove != remove) return "border.failed";
            if (!remove && !Verify(Payload)) return "border.error.payload";
            using var process = StartChange(remove);
            process.WaitForExit();
            if (!SyncCleanup() && process.ExitCode == 0) return "border.check.failed";
            return remove ? (process.ExitCode == 0 ? "border.removed" : "border.failed") : InstallResult(process.ExitCode);
        }
        catch (InvalidDataException) { return "border.error.payload"; }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { return "border.cancel"; }
        catch (Exception) { return "border.failed"; }
    }

    internal static string InstallResult(int code) => code switch
    {
        0 => "border.installed",
        4 => "border.error.existing",
        5 or 11 => "border.error.payload",
        10 => "border.error.account",
        12 => "border.error.signer",
        13 => "border.error.trusted",
        14 => "border.error.receipt",
        15 => "border.error.trust",
        16 => "border.error.deploy",
        17 => "border.error.verify",
        18 => "border.error.cleanup",
        19 => "border.error.staging",
        _ => "border.failed"
    };

    internal static void RemoveOnExit()
    {
        try
        {
            if (BlockedReason(true) != null || !CanRemove) return;
            using var process = StartChange(true, Environment.ProcessId);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { }
        catch (Exception) { MessageBox.Show(UiText.Get("border.failed"), AppProfile.Name); }
    }

    internal static int Setup(bool remove)
    {
        if (BlockedReason(remove) != null || CanRemove != remove) return 1;
        if (MessageBox.Show(UiText.Get(remove ? "border.remove.prompt" : "border.prompt"),
            UiText.Get("border.title"), MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) != MessageBoxResult.Yes) return 1;
        if (remove && Active)
        {
            RemoveOnExit();
            return 0;
        }
        string result = Change(remove);
        MessageBox.Show(UiText.Get(result), AppProfile.Name);
        return result is "border.installed" or "border.removed" ? 0 : 1;
    }
}
