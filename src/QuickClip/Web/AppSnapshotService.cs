using QuickClip.Discovery;
using QuickClip.Recording;

namespace QuickClip.Web;

internal sealed record RecordingDto(string Mode, bool Running, string Summary, string? Error);
internal sealed record SettingsDto(bool RecordingEnabled, int RecordFps, string? Theme, string OverlapMode);
internal sealed record GameDto(string Id, string Name, bool? Enabled, string? Readiness, string? Provider);
internal sealed record GamesDto(GameDto[] Items, bool Complete);
internal sealed record LibraryFacetDto(string Name, int Count);
internal sealed record LibraryFolderDto(string Id, string Name, int Count, string? Game);
// Native-only facets preserve exact catalog and tag identities without changing the web contract.
internal sealed record NativeGameFacet(string? GameId,string Name,int Count,int RootCount,
    LibraryFolderDto[] Folders,NativeTagFacet[] Tags)
{
    internal DateTimeOffset EarliestClip { get; init; }
    internal DateTimeOffset LatestClip { get; init; }
    internal Guid[] NewIds { get; init; } = [];
}
internal sealed record NativeTagFacet(long Id,string Name,int Count,string? GameId);
internal sealed record LibrarySummaryDto(int Total, bool Available)
{
    public int Favorites { get; init; }
    public int Combined { get; init; }
    public long IndexedBytes { get; init; }
    public LibraryFacetDto[] Games { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    internal Guid[] NewBadgeIds { get; init; } = [];
    public LibraryFacetDto[] Tags { get; init; } = [];
    public LibraryFolderDto[] Folders { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    internal LibraryFolderDto[] ReferenceCollections { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    internal NativeGameFacet[] NativeGames { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    internal NativeGameFacet[] NativeUnfolderedGames { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    internal NativeTagFacet[] NativeTags { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    internal LibraryFolderDto[] NativeGlobalFolders { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    internal NativeDiskFacet[] NativeDiskFolders { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool NativeDiskDiscoveryLimited { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool NativeDiskDiscoveryUnavailable { get; init; }
}
internal sealed record AppSnapshotDto(long Revision, string[] Capabilities, RecordingDto Recording, SettingsDto Settings,
    GamesDto Games, LibrarySummaryDto Library);

/// <summary>Read-only projections of existing core state. No raw settings serialization, no invented data.</summary>
internal static class AppSnapshotMapping
{
    public const int MaxSummary = 512;
    public const int MaxGames = 2000;
    private static readonly string[] Modes = ["off", "armed", "gameTriggered", "manualDesktop", "unavailable", "recovering", "companion"];
    private static readonly string[] OverlapModes = ["Separate", "ExtendPrevious", "CombineAfterRecording"];

    public static string CamelEnum(string name) =>
        name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];

    /// <summary>Maps by enum name; an unrecognized recorder mode is reported as unavailable, never guessed.</summary>
    public static RecordingDto Recording(RecorderState state)
    {
        string mode = CamelEnum(state.Mode.ToString());
        if (!Modes.Contains(mode, StringComparer.Ordinal)) mode = "unavailable";
        return new(mode, state.Running, Bound(state.Summary ?? "", MaxSummary), state.Error is { } e ? Bound(e, MaxSummary) : null);
    }

    public static SettingsDto Settings(AppSettings settings)
    {
        string overlap = settings.OverlapMode.ToString();
        if (!OverlapModes.Contains(overlap, StringComparer.Ordinal)) overlap = "Separate";
        return new(settings.RecordingEnabled, settings.RecordFps,
            settings.Theme is { Length: > 0 and <= 64 } theme ? theme : null, overlap);
    }

    /// <summary>
    /// Current catalog rows as already computed by the runtime from saved
    /// settings. Enablement/readiness are not projected yet (their exact
    /// semantics belong to the discovery coordinator), so they are null.
    /// </summary>
    public static GamesDto Games(GameCatalogSettings? settings)
    {
        if (settings == null) return new([], false);
        var rows = GameCatalogRuntime.Rows(settings);
        var items = rows.Take(MaxGames)
            .Select(row => new GameDto(Bound(row.Id, 256), Bound(row.DisplayName, 256), null, null,
                CamelEnum(row.Source.ToString())))
            .ToArray();
        bool complete = settings.Snapshot is { InProgress: false } && rows.Length <= MaxGames;
        return new(items, complete);
    }

    private static string Bound(string text, int max) => text.Length <= max ? text : text[..max];
}

/// <summary>Builds app.snapshot from injectable sources so it can be tested without the live core.</summary>
internal sealed class AppSnapshotService
{
    private readonly Func<RecordingDto> _recording;
    private readonly Func<SettingsDto> _settings;
    private readonly Func<GamesDto> _games;
    private readonly Func<CancellationToken, Task<LibrarySummaryDto>> _library;

    public AppSnapshotService(Func<RecordingDto> recording, Func<SettingsDto> settings, Func<GamesDto> games,
        Func<CancellationToken, Task<LibrarySummaryDto>> library)
    {
        _recording = recording;
        _settings = settings;
        _games = games;
        _library = library;
    }

    public async Task<AppSnapshotDto> BuildAsync(Func<long> revision, IEnumerable<string> capabilities, CancellationToken token)
    {
        GamesDto games;
        try { games = _games(); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Failure(DiagnosticCategory.General, "Web snapshot could not read the game catalog", ex);
            games = new([], false);
        }
        LibrarySummaryDto library;
        try { library = await _library(token); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Failure(DiagnosticCategory.General, "Web snapshot could not read the library index", ex);
            library = new(0, false);
        }
        token.ThrowIfCancellationRequested();
        // Revision is read after every source so a resync never predates the data it carries.
        return new(revision(), [.. capabilities], _recording(), _settings(), games, library);
    }

    public static AppSnapshotService ForCore(LibraryPageService library) => new(
        () => AppSnapshotMapping.Recording(Recorder.Instance.State),
        () => AppSnapshotMapping.Settings(AppSettings.Current),
        () => AppSnapshotMapping.Games(AppSettings.Current.Games),
        library.SummaryAsync);
}
