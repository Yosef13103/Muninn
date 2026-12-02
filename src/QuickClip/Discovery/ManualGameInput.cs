using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace QuickClip.Discovery;

internal static class ManualGameInput
{
    private static readonly HashSet<string> GenericProductNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Unreal Engine", "UnrealGame", "UE4Game", "BootstrapPackagedGame", "Unity",
        "Microsoft® Windows® Operating System", "Microsoft Windows Operating System",
    };

    internal sealed record Selection(string Executable, string? Shortcut);

    public static Selection Read(string input)
    {
        string path = CheckLocal(input, directory: false);
        if (CatalogPaths.IsExecutable(path))
        {
            RequireOrdinaryGameExecutable(path);
            return new(path, null);
        }
        if (!Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a Windows executable or shortcut.");

        string target;
        var link = (IShellLink)Activator.CreateInstance(Type.GetTypeFromCLSID(
            new("00021401-0000-0000-C000-000000000046"), throwOnError: true)!)!;
        try
        {
            ((IPersistFile)link).Load(path, 0);
            var buffer = new StringBuilder(32768);
            // Read the stored target only. Resolve can search other locations or invoke shell handlers.
            link.GetPath(buffer, buffer.Capacity, IntPtr.Zero, 4); // SLGP_RAWPATH
            target = Environment.ExpandEnvironmentVariables(buffer.ToString());
        }
        catch (COMException)
        {
            throw new IOException("Windows could not read this shortcut. Choose the executable directly.");
        }
        finally { Marshal.FinalReleaseComObject(link); }

        if (!CatalogPaths.IsExecutable(target))
            throw new IOException("The shortcut must point directly to a local Windows executable.");
        target = CheckLocal(target, directory: false);
        if (Path.GetFileNameWithoutExtension(target).ToUpperInvariant() is
            "CMD" or "POWERSHELL" or "PWSH" or "WSCRIPT" or "CSCRIPT" or "RUNDLL32" or "EXPLORER")
            throw new IOException("This shortcut opens a command or script host. Choose the game executable directly.");
        RequireOrdinaryGameExecutable(target);
        return new(target, path);
    }

    private static void RequireOrdinaryGameExecutable(string path)
    {
        if (CatalogPaths.IsDiscordProcess(path))
            throw new IOException("Configure Discord through its dedicated integration, not as an ordinary game.");
    }

    // Original single-install versus collection-root distinction, with the
    // same local-path/reparse validation as exact executable selection.
    internal static (GameCatalogSettings Settings,CatalogScope Scope) AddRoot(GameCatalogSettings state,string input,bool collection)
    {
        string path=CheckLocal(input,directory:true);
        if(path.Length<=3)throw new IOException("Choose a specific game folder, not an entire drive.");
        var request=state.Request;
        if(request.GameRoots.Any(root=>string.Equals(CatalogPaths.LocalPath(root.Path),path,StringComparison.OrdinalIgnoreCase)))
            throw new IOException("This folder is already in your game sources. Remove it first to change its type.");
        if(request.GameRoots.Length+request.SteamLibraryRoots.Length>=128)
            throw new IOException("Remove a game folder before adding another.");
        if(CatalogScope.Exclusions(request).Any(root=>CatalogPaths.IsWithin(path,root)))
            throw new IOException("This folder is excluded from discovery. Change the exclusion explicitly first.");
        var scope=new CatalogScope(CatalogSource.Folder,path,collection);
        return (state with
        {
            Request=request with{GameRoots=request.GameRoots.Add(new(path,collection))},
            DisabledSourceKeys=state.DisabledSourceKeys.Remove(scope.Key)
        },scope);
    }

    internal static bool RootExcluded(GameCatalogSettings state,CatalogScope scope)=>
        scope.Root!=null&&CatalogScope.Exclusions(state.Request).Any(path=>CatalogPaths.IsWithin(scope.Root,path));

    internal static GameCatalogSettings SetRootEnabled(GameCatalogSettings state,string? key,bool enabled)
    {
        var scope=CatalogScope.Configured(state).SingleOrDefault(s=>s.Kind==CatalogSource.Folder&&s.Root!=null&&s.Key==key)
            ??throw new IOException("The source folder is no longer configured.");
        if(RootExcluded(state,scope))
            throw new IOException("This source is excluded. Change the exclusion explicitly first.");
        var disabled=state.DisabledSourceKeys;
        if(enabled==!disabled.Contains(scope.Key,StringComparer.Ordinal))return state;
        return state with{DisabledSourceKeys=enabled?disabled.RemoveAll(k=>k==scope.Key):disabled.Add(scope.Key)};
    }

    internal static GameCatalogSettings RemoveRoot(GameCatalogSettings state,string key)
    {
        var scope=CatalogScope.Configured(state).SingleOrDefault(s=>s.Kind==CatalogSource.Folder&&s.Root!=null&&s.Key==key)
            ??throw new IOException("The source folder is no longer configured.");
        return state with
        {
            Request=state.Request with{GameRoots=state.Request.GameRoots.RemoveAll(r=>
                string.Equals(CatalogPaths.LocalPath(r.Path),scope.Root,StringComparison.OrdinalIgnoreCase)&&r.IsCollection==scope.IsCollection)},
            DisabledSourceKeys=state.DisabledSourceKeys.Remove(scope.Key)
        };
    }

    private static ManualCatalogEntry? ManualEntry(GameCatalogSettings state,string id)
    {
        if(!id.StartsWith("manual:",StringComparison.Ordinal) ||
            !Guid.TryParseExact(id.AsSpan(7),"N",out var key) || id!="manual:"+key.ToString("N"))
            return null;
        var matches=state.Request.ManualEntries.Where(e=>e.Id==key).Take(2).ToArray();
        return matches.Length==1?matches[0]:null;
    }

    // The active catalogue is a discovery projection, not the complete set of
    // explicit user ownership. A disabled provider or excluded manual path
    // must not silently lose its existing attachment when a new game is added.
    internal static void RequireAvailableAttachment(GameCatalogSettings state,CatalogEntry? target,IEnumerable<string> paths)
    {
        var selected=paths.Select(CatalogPaths.LocalPath).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Overlaps(IEnumerable<string> values)=>values.Select(CatalogPaths.LocalPath).OfType<string>().Any(selected.Contains);
        var allowed=target==null?new HashSet<string>(StringComparer.Ordinal):
            target.AliasIds.Prepend(target.Id).ToHashSet(StringComparer.Ordinal);
        if(state.Request.ManualEntries.Any(entry=>!allowed.Contains("manual:"+entry.Id.ToString("N"))&&Overlaps(entry.Executables))||
           state.Request.Overrides.GroupBy(rule=>rule.Id,StringComparer.Ordinal).Select(group=>group.Last()).Any(rule=>!rule.Id.StartsWith("manual:",StringComparison.Ordinal)&&
               !allowed.Contains(rule.Id)&&Overlaps(rule.Rules.AttachedExecutables)))
            throw new InvalidOperationException("A selected executable already belongs to another explicit game entry. Restore or detach that association first.");
    }

    internal static GameCatalogSettings Attach(GameCatalogSettings state,CatalogEntry target,ImmutableArray<string> paths)
    {
        if(target.Source!=CatalogSource.Manual)throw new InvalidOperationException("Choose a manual game.");
        var entry=ManualEntry(state,target.Id)??throw new InvalidOperationException("Manual game changed.");
        if(paths.IsEmpty)throw new ArgumentException("Choose at least one executable.");
        RequireAvailableAttachment(state,target,paths);
        // Rows() omits paths under discovery exclusions. Append to the saved
        // entry, not that filtered projection, or those paths are lost forever.
        var all=entry.Executables.Union(paths,StringComparer.OrdinalIgnoreCase).ToImmutableArray();
        var request=state.Request;
        var prior=request.Overrides.LastOrDefault(item=>item.Id==target.Id);
        var rule=new CatalogOverride(target.Id,(prior?.Rules??new()) with{AttachedExecutables=all})
        {
            DeniedExecutables=prior?.DeniedExecutables??[]
        };
        return state with{Request=request with{
            ManualEntries=request.ManualEntries.Replace(entry,entry with{Executables=all}),
            Overrides=request.Overrides.RemoveAll(item=>item.Id==target.Id).Add(rule)
        }};
    }

    internal static bool CanDetach(GameCatalogSettings state,string id,string path)
    {
        var entry=ManualEntry(state,id);
        return entry!=null && entry.Executables.Contains(path,StringComparer.OrdinalIgnoreCase) &&
            entry.Executables.Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any();
    }

    // Revokes only this exact association; independent discovery and explicit
    // blocks/exclusions still apply. Offline files need no filesystem access.
    internal static GameCatalogSettings Detach(GameCatalogSettings state,string id,string path)
    {
        var entry=ManualEntry(state,id)??throw new InvalidOperationException("Manual game changed.");
        bool Match(string value)=>StringComparer.OrdinalIgnoreCase.Equals(value,path);
        if(!entry.Executables.Any(Match))
            throw new InvalidOperationException("This executable is no longer associated with the game.");
        var remaining=entry.Executables.RemoveAll(Match);
        if(remaining.IsEmpty)
            throw new InvalidOperationException("Use Remove manual game to remove the last executable.");
        var request=state.Request;
        return state with{Request=request with{
            ManualEntries=request.ManualEntries.Replace(entry,entry with{Executables=remaining}),
            Overrides=[..request.Overrides.Select(item=>item.Id==id?item with{Rules=item.Rules with{
                ApprovedExecutables=item.Rules.ApprovedExecutables.RemoveAll(Match),
                AttachedExecutables=item.Rules.AttachedExecutables.RemoveAll(Match),
                LauncherExecutables=item.Rules.LauncherExecutables.RemoveAll(Match)
            },DeniedExecutables=item.Rules.Inclusion==CatalogInclusion.Exclude
                ?[..item.DeniedExecutables.Concat(entry.Executables.Where(Match)).Distinct(StringComparer.OrdinalIgnoreCase)]
                :item.DeniedExecutables}:item)]
        }};
    }

    public static (IReadOnlyList<string> Paths, bool Limited) FindCandidates(string input)
    {
        string root = CheckLocal(input, directory: true);
        if (root.Length <= 3) throw new IOException("Choose the game's installation folder inside the drive.");
        var candidates = new List<string>();
        var pending = new Queue<(string Path, int Depth)>();
        pending.Enqueue((root, 0));
        var clock = Stopwatch.StartNew();
        int visited = 0;
        bool limited = false;
        while (pending.TryDequeue(out var folder))
        {
            try
            {
                foreach (var path in Directory.EnumerateFileSystemEntries(folder.Path))
                {
                    if (++visited > 4000 || clock.ElapsedMilliseconds > 1500)
                        return (Rank(candidates, root), true);
                    if (!CatalogPaths.SafeLeaf(Path.GetFileName(path))) continue;
                    var attrs = File.GetAttributes(path);
                    if ((attrs & FileAttributes.ReparsePoint) != 0) continue;
                    if ((attrs & FileAttributes.Directory) != 0)
                    {
                        if (folder.Depth < 5) pending.Enqueue((path, folder.Depth + 1));
                        else limited = true;
                    }
                    else if (CatalogPaths.IsExecutable(path) && CatalogPaths.DefaultRole(path) == CatalogMatchKind.Unknown &&
                        !IsSupportFile(path, root))
                        candidates.Add(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { limited = true; }
        }
        return (Rank(candidates, root), limited);
    }

    internal static bool IsSupportFile(string path, string root)
    {
        string name = Path.GetFileNameWithoutExtension(path).ToUpperInvariant();
        return name is "7Z" or "7ZR" or "UNRAR" or "DXSETUP" or "PREREQUISITES" or "WERFAULT" ||
            name.Contains("CRASH") || name.Contains("REDIST") || name.Contains("DIAGNOSTIC") ||
            name.Contains("UPDATER") || name.Contains("UNINSTALL") || name.Contains("LAUNCHHELPER") ||
            Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar).SkipLast(1).Any(part =>
                part.ToUpperInvariant() is "_COMMONREDIST" or "REDIST" or "PREREQUISITES" or "INSTALLERS" or
                    "SUPPORT" or "TOOLS" or "UTILITIES" or "EXTRAS");
    }

    private static string[] Rank(List<string> paths, string root)
    {
        string folder = Path.GetFileName(root);
        return paths.OrderByDescending(path => Path.GetFileNameWithoutExtension(path)
                .StartsWith(folder, StringComparison.OrdinalIgnoreCase))
            .ThenBy(path => Path.GetRelativePath(root, path).Count(c => c == Path.DirectorySeparatorChar))
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static string FriendlyName(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return FriendlyName(path, info.ProductName, info.FileDescription);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return FriendlyName(path, null, null);
    }

    internal static string FriendlyName(string path, string? productName, string? fileDescription)
    {
        foreach (var value in new[] { productName?.Trim(), fileDescription?.Trim() })
            if (value is { Length: > 0 and <= 120 } && !GenericProductNames.Contains(value))
                return value;
        return Path.GetFileNameWithoutExtension(path).Replace('_', ' ');
    }

    private static string CheckLocal(string input, bool directory)
    {
        string? path = CatalogPaths.LocalPath(input);
        if (path == null) throw new IOException("Choose a path on a local drive.");
        var drive = new DriveInfo(Path.GetPathRoot(path)!);
        if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("Choose a file or folder on a local fixed or removable drive.");
        var parts = new Stack<string>();
        for (string? part = path; part != null; part = Path.GetDirectoryName(part)) parts.Push(part);
        while (parts.TryPop(out var part))
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(part); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException("The selected file, folder, or shortcut target is missing or inaccessible.", ex);
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Choose the actual local file or folder instead of a linked location.");
            if (((attributes & FileAttributes.Directory) != 0) != (parts.Count > 0 || directory))
                throw new IOException(directory ? "Choose an installation folder." : "Choose an executable file or shortcut.");
        }
        return path;
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int length, IntPtr findData, uint flags);
    }
}
