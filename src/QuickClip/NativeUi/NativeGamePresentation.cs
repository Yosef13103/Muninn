using System.Windows.Media;
using QuickClip.Discovery;
namespace QuickClip.NativeUi;

// UI projection only. Catalogue identity and mutation remain owned by host services.
internal enum NativeGameCommandKind { Add, Rename, ToggleCapture, RemoveManual, Attach, ToggleBlock, ToggleLauncher, Detach, AssignProfile, EditProfile, ChooseArtwork, ResetArtwork, SetAutoScan, ShowClips, SetProvider, RefreshProvider, SetDiscord, ToggleApproval, AddGameFolder, AddSourceRoot, RemoveRoot, RefreshRoot, SetAllProviders, SetRootEnabled, SetDesktopCaptureEnabled, EditSaveLocation }
internal sealed record NativeGameCommand(NativeGameCommandKind Kind,string? Id=null,string? Value=null);
internal sealed record NativeGameActionResult(bool Success,string Message);
internal sealed record NativeGameExecutable(string Path,string Label,bool Blocked,bool Launcher,bool CanDetach)
{
    internal bool Approved { get; init; }
    internal bool CanApprove { get; init; }
}
internal sealed record NativeGameProfileChoice(string? Id, string Label, GameRecordingPreset? Preset = null)
{
    public override string ToString() => Label;
}
internal sealed record NativeGameDetails(string Id,bool Manual,string? ProfileId,NativeGameProfileChoice[] Profiles,NativeGameExecutable[] Executables,bool HasArtworkOverride)
{
    internal bool CanEditProfile { get; init; } = true;
    internal bool CanAssignProfile { get; init; } = true;
    internal string? SaveLocation { get; init; }
}
internal sealed record NativeGameBindings(
    Func<string,NativeGameDetails?> Details,
    Func<NativeGameCommand,Task<NativeGameActionResult>> Execute,
    Func<string,CancellationToken,Task<ImageSource?>> Artwork,
    Func<bool> AutoScan)
{
    internal Func<string,CancellationToken,Task<ImageSource?>>? DetailArtwork { get; init; }
    internal Func<NativeGameSource[]> Sources { get; init; } = () => [];
    internal Func<NativeGameRoot[]> Roots { get; init; } = () => [];
    internal Func<NativeGameApps> Apps { get; init; } = () => new(false, "Unavailable", "Manual only");
    internal Func<IReadOnlyDictionary<string,string>> ProfileLabels { get; init; } = () => new Dictionary<string,string>();
}
internal sealed record NativeGameSource(string Id,string Label,bool Enabled,bool Supported=true)
{
    public string LogoKey=>Id;
    public string TileName=>Label;
}
internal sealed record NativeGameRoot(string Key,string Path,bool IsCollection,bool Enabled)
{
    internal bool Excluded { get; init; }
}
internal sealed record NativeGameApps(bool DiscordEnabled,string DiscordStatus,string DesktopStatus)
{
    internal bool DesktopEnabled { get; init; }
}
