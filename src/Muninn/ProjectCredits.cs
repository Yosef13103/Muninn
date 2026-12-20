using System.Reflection;

#if MUNINN_PERSONAL || MUNINN_OBS_HOST
[assembly: AssemblyCompany(Muninn.ProjectCredits.Creator)]
[assembly: AssemblyCopyright("Copyright © 2026 " + Muninn.ProjectCredits.Creator + " (" + Muninn.ProjectCredits.Tag + ")")]
[assembly: AssemblyMetadata("Muninn.Creator", Muninn.ProjectCredits.Creator)]
[assembly: AssemblyMetadata("Muninn.Tag", Muninn.ProjectCredits.Tag)]
#endif

namespace Muninn;

// Attribution for Muninn's original work. Bundled projects retain their own credits.
internal static class ProjectCredits
{
    internal const string Creator = "Yosef 'Yothef' Ahmed";
    internal const string Tag = "Brentnutso";
}
