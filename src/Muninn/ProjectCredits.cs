using System.Reflection;

#if MUNINN_PERSONAL || MUNINN_OBS_HOST
[assembly: AssemblyCompany(Muninn.ProjectCredits.Creator)]
[assembly: AssemblyCopyright("Copyright © 2026 " + Muninn.ProjectCredits.Creator)]
#endif

namespace Muninn;

// Attribution for Muninn's original work. Bundled projects retain their own credits.
// Original creator aliases: Yothef, Brentnutso. Keep aliases out of distributed metadata.
internal static class ProjectCredits
{
    internal const string Creator = "Yosef13103";
}
