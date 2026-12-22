using System.IO;
using System.Reflection;
using Muninn.Shell;
using Muninn.Updates;
using Xunit;

namespace Muninn.Tests;

/// <summary>Muninn's identity must not overlap Muninn or Muninn Personal. No registry, disk or network access.</summary>
public class MuninnIdentityTests
{
    [Fact]
    public void AssemblyNameFollowsTheProfileAndUsesMuninnNamespace()
    {
        Assert.Equal(AppProfile.Name, typeof(AppProfile).Assembly.GetName().Name);
        Assert.Equal("Muninn", typeof(AppProfile).Namespace);
    }

    [Fact]
    public void ProcessIdentityIsMuninns()
    {
        if (!AppProfile.IsPersonal) return;
        Assert.Equal("Muninn", AppProfile.Name);
        Assert.StartsWith(@"Local\Muninn.Instance", AppProfile.MutexName);
        Assert.StartsWith("Muninn.Instance", AppProfile.PipeName);
        Assert.DoesNotContain("QuickClip", AppProfile.MutexName);
    }

    [Fact]
    public void DefaultDirectoriesAreMuninns()
    {
        if (!AppProfile.IsPersonal || !AppProfile.UsesDefaultDataRoot) return;
        Assert.Equal("Muninn", Path.GetFileName(AppProfile.SettingsDirectory));
        Assert.Equal("Muninn", Path.GetFileName(AppProfile.LocalDirectory));
        Assert.Equal("Muninn", Path.GetFileName(AppProfile.ClipsDirectory));
        Assert.Equal("Muninn Shared", Path.GetFileName(AppProfile.SharedDirectory));
        Assert.Equal("Muninn", Path.GetFileName(AppProfile.TempDirectory));
    }

    [Fact]
    public void DataRootPrefersMuninnsVariableAndNestsTheLegacyOne()
    {
        string own = Path.Combine(Path.GetTempPath(), "muninn-own");
        string legacy = Path.Combine(Path.GetTempPath(), "muninn-legacy");

        Assert.Null(AppProfile.ResolvePortableRoot(null, null));
        Assert.Null(AppProfile.ResolvePortableRoot("", ""));
        Assert.Equal(own, AppProfile.ResolvePortableRoot(own, null));
        Assert.Equal(own, AppProfile.ResolvePortableRoot(own, legacy));
        Assert.Equal(Path.Combine(legacy, "Muninn"), AppProfile.ResolvePortableRoot(null, legacy));
    }

    [Fact]
    public void RelativeDataRootsAreRejected()
    {
        Assert.Throws<InvalidOperationException>(() => AppProfile.ResolvePortableRoot("relative", null));
        Assert.Throws<InvalidOperationException>(() => AppProfile.ResolvePortableRoot(null, "relative"));
        // A bad Muninn value never silently falls through to the legacy one.
        Assert.Throws<InvalidOperationException>(() => AppProfile.ResolvePortableRoot("relative", Path.GetTempPath()));
    }

    [Fact]
    public void StartupRegistrationNamesAreMuninns()
    {
        Assert.Equal("Muninn", Startup.PersonalValueName);
        Assert.Equal(@"Software\Muninn\Install", Startup.PersonalInstallKey);
    }

    [Fact]
    public void InstallerIdentityIsMuninnsAndBlocked()
    {
        string installer = RepositoryText("installer", "Muninn.Personal.iss");

        Assert.Contains("#ifndef MuninnInstallerAccepted", installer);
        Assert.Contains("AppId={{6E0B7C3A-52D8-4B1F-9A64-C3F18D2E75B9}", installer);
        Assert.Contains("AppName=Muninn", installer);
        Assert.Contains(@"Name: ""{userdesktop}\Muninn""; Filename: ""{app}\Muninn.exe""; Tasks: desktopicon", installer);
        Assert.Contains(@"Name: ""desktopicon"";", installer);
        Assert.Contains(@"DefaultDirName={localappdata}\Programs\Muninn", installer);
        Assert.Contains("OutputBaseFilename=Muninn-{#AppVersion}-setup", installer);
        Assert.Contains(@"SetupMutex=Local\Muninn.Setup", installer);
        Assert.Contains(@"Name: ""{autoprograms}\Muninn""", installer);
        Assert.Contains($"InstallKey = '{Startup.PersonalInstallKey}';", installer);
        Assert.Contains($"RunValue = '{Startup.PersonalValueName}';", installer);
        Assert.Contains("CheckForMutexes('Local\\Muninn.Instance')", installer);
        Assert.Contains("VersionInfoDescription=" + PersonalInstaller.Protocol, installer);
        Assert.Contains("FileExists(AddBackslash(Destination) + 'QuickClip.exe')", installer);
        Assert.Contains("ProbeFile := AddBackslash(Destination) + 'Muninn.exe';", installer);
        Assert.Contains(@"UninstallDisplayIcon={app}\Muninn.exe", installer);
        // Neither earlier product's identifiers remain.
        Assert.DoesNotContain("90FB3786", installer);
        Assert.DoesNotContain("QuickClip Personal\\Install", installer);
        Assert.DoesNotContain("QuickClip.Personal.", installer);
    }

    [Fact]
    public void Hrimthur_identity_matches_native_capture_and_installer()
    {
        Assert.Contains(Recording.Hrimthur.FullName, RepositoryText("src", "Muninn.Capture", "GroupCapture.cpp"));
        Assert.Contains(Recording.Hrimthur.FullName, RepositoryText("installer", "Hrimthur", "Helper.cpp"));
    }

    [Fact]
    public void Hrimthur_removal_precedes_unregister_even_during_silent_uninstall()
    {
        string script = RepositoryText("installer", "Muninn.Personal.iss");
        int handler = script.IndexOf("procedure CurUninstallStepChanged", StringComparison.Ordinal);
        Assert.True(handler >= 0);
        Assert.DoesNotContain("UninstallSilent", script[..handler], StringComparison.OrdinalIgnoreCase);
        int guard = script.IndexOf("if CurUninstallStep <> usUninstall then exit", handler, StringComparison.Ordinal);
        int remove = script.IndexOf("if not RemoveOwnedHrimthur(Exe)", handler, StringComparison.Ordinal);
        Assert.Contains("GetSHA256OfFile(Helper)", script);
        Assert.Contains("'--remove ' + Owner", script);
        int unregister = script.IndexOf("RegDeleteValue(HKCU, InstallKey", handler, StringComparison.Ordinal);
        Assert.True(handler < guard && guard < remove && remove < unregister);
        Assert.DoesNotContain("UninstallSilent", script[handler..remove]);
        Assert.Contains("Abort", script[remove..unregister]);
    }

    [Fact]
    public void UpdateWorkerTargetsOnlyMuninnsRegistration()
    {
        string worker = RepositoryText("src", "Muninn", "Updates", "PersonalInstall.ps1");

        Assert.Contains(@"HKCU:\Software\Muninn\Install", worker);
        Assert.Contains("{6E0B7C3A-52D8-4B1F-9A64-C3F18D2E75B9}_is1", worker);
        Assert.Contains(@"Local\Muninn.Setup", worker);
        Assert.Contains(PersonalInstaller.Protocol, worker);
        Assert.DoesNotContain("90FB3786", worker);
        Assert.DoesNotContain(@"Software\QuickClip Personal", worker);
        Assert.DoesNotContain(@"Local\QuickClip.Personal", worker);
    }

    [Fact]
    public void PackagingNamesAndVersionFollowTheProfile()
    {
        string script = RepositoryText("scripts", "package.ps1");

        Assert.Contains("$name = 'Muninn'", script);
        // The project declares one Version per profile, so an unfiltered //Version query would return both.
        Assert.Contains("//Version[contains(@Condition,", script);
        Assert.DoesNotContain("MuninnInstallerAccepted", script);
    }

    [Fact]
    public void PlayerAndGameExclusionNamesCoverMuninn()
    {
        string player = RepositoryText("src", "Muninn", "Mpv", "MpvPlayer.cs");
        string detector = RepositoryText("src", "Muninn", "Recording", "GameDetector.cs");

        Assert.Contains("SetOption(\"audio-client-name\", AppProfile.Name);", player);
        Assert.Contains("SetOption(\"title\", AppProfile.Name);", player);
        // Neither Muninn nor a Muninn copy running beside it is ever treated as a game.
        Assert.Contains("\"QuickClip\", \"Muninn\",", detector);
    }

    [Theory]
    [InlineData("workspace.ps1")]
    [InlineData("launch-built.ps1")]
    public void IsolatedLaunchersOverrideAnInheritedMuninnDataRoot(string name)
    {
        string script = RepositoryText("scripts", name);

        Assert.Contains("'MUNINN_DATA_DIR'", script); // saved and restored with the other variables
        Assert.Contains("$env:MUNINN_DATA_DIR = Join-Path $profileRoot 'Muninn'", script);
        Assert.DoesNotContain("$env:MUNINN_DATA_DIR = $null", script);
    }

    [Fact]
    public void InstallerSmokeTestChecksMuninnsRegistrationAndProbe()
    {
        string script = RepositoryText("scripts", "test-personal-installer.ps1");

        Assert.Contains($@"HKCU:\{Startup.PersonalInstallKey}", script);
        // Must match the installer's probe name, or the leftover check can never fail.
        Assert.Contains(".muninn-write-test-*", script);
        Assert.Contains(".muninn-write-test-", RepositoryText("installer", "Muninn.Personal.iss"));
        Assert.DoesNotContain("QuickClip Personal", script);
        Assert.DoesNotContain("MuninnInstallerAccepted", script);
    }

    private static string RepositoryText(params string[] parts)
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
        {
            string path = Path.Combine([folder.FullName, .. parts]);
            if (File.Exists(path)) return File.ReadAllText(path);
        }
        throw new FileNotFoundException("Repository file not found: " + Path.Combine(parts));
    }

    [Fact]
    public async Task UpdaterIsDisabled()
    {
        if (!AppProfile.IsPersonal) return;
        Assert.False(Updater.IsEnabled);
        Assert.Null(await Updater.CheckAsync());
    }

    [Fact]
    public void AssemblyCarriesMuninnProductAndVersion()
    {
        if (!AppProfile.IsPersonal) return;
        var assembly = typeof(AppProfile).Assembly;
        Assert.Equal("Muninn", assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product);
        Assert.Equal("Muninn", assembly.GetCustomAttribute<AssemblyTitleAttribute>()?.Title);
        // The release version is declared once (the project's <Version>); the assembly and informational versions
        // must agree with it, so a release bump cannot leave this test behind (it did for 0.1.2).
        var running = AppVersion.Current;
        Assert.Equal(running.ToString(), AppVersion.InstalledDisplay);
        Assert.False(running.IsPrerelease);
        Assert.NotEqual(new AppVersion(0, 0, 0, null), running);
        Assert.Equal(new Version(running.Major, running.Minor, running.Patch, 0), assembly.GetName().Version);
        // The Personal assembly is Muninn; the source namespace stays Muninn.
        Assert.Equal("Muninn", assembly.GetName().Name);
        Assert.Equal("Muninn", typeof(AppProfile).Namespace);
    }
}
