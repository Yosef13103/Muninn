using System.Runtime.CompilerServices;

namespace Muninn.Tests;

// Hardware probes must not run alongside another recorder, including a legacy install.
internal static class RuntimeAdmissionNames
{
    internal const string LegacyRecorder = "QuickClip";
}

internal static class TestSetup
{
    /// <summary>Keep logs and all profile paths inside a fresh test directory.</summary>
    [ModuleInitializer]
    internal static void IsolateProfile()
    {
        // Reserve a unique, short disposable profile; volume-GUID staging paths
        // must still satisfy the production 240-character path budget.
        AppProfile.TestRoot = Directory.CreateTempSubdirectory("muninn-test-profile-").FullName;
        AppSettings.SaveDisabled = true;
        if (Environment.GetEnvironmentVariable("MUNINN_CI") == "1")
        {
            var culture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
            System.Globalization.CultureInfo.DefaultThreadCurrentCulture = culture;
            System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = culture;
        }
    }
}
