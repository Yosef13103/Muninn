using Muninn.Recording;
using Xunit;

namespace Muninn.Tests;

public sealed class HrimthurTests
{
    [Theory]
    [InlineData(0, "border.installed")]
    [InlineData(14, "border.error.receipt")]
    [InlineData(15, "border.error.trust")]
    [InlineData(16, "border.error.deploy")]
    [InlineData(18, "border.error.cleanup")]
    [InlineData(-1, "border.failed")]
    public void Install_reports_the_failed_step(int code, string expected) =>
        Assert.Equal(expected, Hrimthur.InstallResult(code));

    [Theory]
    [InlineData(false, false, true, true, true, "border.windows11")]
    [InlineData(false, true, false, true, true, "border.installed.only")]
    [InlineData(false, true, true, false, true, "border.not.bundled")]
    [InlineData(false, true, true, true, false, "border.unavailable")]
    [InlineData(false, true, true, true, true, null)]
    [InlineData(true, true, true, false, false, null)]
    [InlineData(true, true, false, true, true, "border.installed.only")]
    public void Only_install_requires_the_payload(bool remove, bool supported, bool installed,
        bool bundled, bool payload, string? reason)
    {
        Assert.Equal(reason, Hrimthur.CheckRequirements(remove, supported, installed, bundled, payload));
    }

    [Fact]
    public void Missing_or_replaced_package_fails_before_elevation()
    {
        var folder=Directory.CreateTempSubdirectory();
        try
        {
            string path=Path.Combine(folder.FullName, Hrimthur.FileName);
            Assert.False(Hrimthur.Verify(path));
            File.WriteAllText(path,"different payload");
            Assert.False(Hrimthur.Verify(path));
            if (!OperatingSystem.IsWindowsVersionAtLeast(10,0,22000)) Assert.False(Hrimthur.Available);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void Package_contains_only_registration_and_icons()
    {
        if (Hrimthur.Digest.Length == 0)
        {
            Assert.False(Hrimthur.Available);
            return;
        }
        Assert.True(Hrimthur.Verify(Hrimthur.Payload));
        using var package = System.IO.Compression.ZipFile.OpenRead(Hrimthur.Payload);
        Assert.DoesNotContain(package.Entries, e => e.FullName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        using var stream = package.GetEntry("AppxManifest.xml")!.Open();
        var xml = System.Xml.Linq.XDocument.Load(stream);
        var identity = Assert.Single(xml.Descendants(), x => x.Name.LocalName == "Identity");
        Assert.Equal(Hrimthur.Publisher,identity.Attribute("Publisher")!.Value);
        Assert.DoesNotContain("OID.", Hrimthur.Publisher);
        Assert.NotNull(package.GetEntry("AppxSignature.p7x"));
        Assert.DoesNotContain(package.Entries, e => e.FullName.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase));
        // Setup upgrades Muninn independently. The registered package must still match
        // the identity used by the native capture check and the removal helper.
        string name = identity.Attribute("Name")!.Value;
        string version = identity.Attribute("Version")!.Value;
        string architecture = identity.Attribute("ProcessorArchitecture")!.Value;
        Assert.Equal($"{name}_{version}_{architecture}__{Hrimthur.Family.Split('_')[1]}", Hrimthur.FullName);
        var app = Assert.Single(xml.Descendants(), x => x.Name.LocalName == "Application");
        Assert.Equal("Muninn.exe", app.Attribute("Executable")!.Value);
        Assert.Equal("none", app.Elements().Single().Attribute("AppListEntry")!.Value);
        Assert.Contains(xml.Descendants(), e => e.Name.LocalName == "AllowExternalContent" && e.Value == "true");
        Assert.Contains(xml.Descendants(), e => e.Attribute("Name")?.Value == "graphicsCaptureWithoutBorder");
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(true, 1745)]
    public void Elevation_targets_only_the_offline_helper(bool remove, int waitFor)
    {
        var start = Hrimthur.Command(remove, waitFor);
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "Hrimthur", "Muninn.Hrimthur.exe"), start.FileName);
        Assert.True(start.UseShellExecute);
        Assert.Equal("runas", start.Verb);
        Assert.Equal(Environment.SystemDirectory, start.WorkingDirectory);
        Assert.Equal(3, start.ArgumentList.Count);
        Assert.Equal(remove ? "--remove" : "--install", start.ArgumentList[0]);
        Assert.StartsWith("S-1-", start.ArgumentList[1]);
        Assert.Equal(waitFor.ToString(), start.ArgumentList[2]);
        Assert.Throws<ArgumentOutOfRangeException>(() => Hrimthur.Command(false, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => Hrimthur.Command(true, -1));
    }

    [Fact]
    public void Private_build_pins_the_exact_helper()
    {
        if (Hrimthur.Digest.Length == 0) return;
        using var stream = typeof(Hrimthur).Assembly.GetManifestResourceStream(Hrimthur.HelperName);
        Assert.NotNull(stream);
        using var installed = File.OpenRead(Hrimthur.HelperPath);
        Assert.Equal(System.Security.Cryptography.SHA256.HashData(stream), System.Security.Cryptography.SHA256.HashData(installed));
        Assert.Equal("Muninn Hrimthur Setup", System.Diagnostics.FileVersionInfo.GetVersionInfo(Hrimthur.HelperPath).FileDescription);
        const string name = "Muninn.Hrimthur.Cleanup.exe";
        using var embedded = typeof(Hrimthur).Assembly.GetManifestResourceStream(name);
        Assert.NotNull(embedded);
        using var cleanup = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Hrimthur", name));
        Assert.Equal(System.Security.Cryptography.SHA256.HashData(embedded), System.Security.Cryptography.SHA256.HashData(cleanup));
        Assert.Equal("Muninn Hrimthur Cleanup", System.Diagnostics.FileVersionInfo.GetVersionInfo(cleanup.Name).FileDescription);
    }
}
