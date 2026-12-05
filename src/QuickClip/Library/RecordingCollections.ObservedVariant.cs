using QuickClip.Discovery;
using QuickClip.Recording;

namespace QuickClip.Library;

// Captured at the accepted save boundary. No raw observed caption is retained.
// This metadata choice never grants capture eligibility or redirects media.
internal sealed record RecordingCollectionRoute(Guid? ExplicitFolder = null,
    CatalogEntry? VerifiedGame = null, string? RelatedTitleId = null);

/// <summary>One optional lookup can outlive its caller's short wait for metadata.</summary>
internal sealed class RecordingCollectionLookup(TimeSpan waitBudget)
{
    private int _running;

    internal async Task<Guid?> ResolveAsync(Func<CancellationToken, Task<Guid?>> lookup)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return null;
        var pending = Task.Run(async () =>
        {
            using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { return await lookup(lifetime.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return null; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.Essential(DiagnosticCategory.Library,
                    $"Recording folder lookup failed ({ex.GetType().Name}).");
                return null;
            }
            finally { Volatile.Write(ref _running, 0); }
        });
        try { return await pending.WaitAsync(waitBudget).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            Log.Event(DiagnosticCategory.Library, "Recording folder lookup exceeded the replay save budget.");
            return null;
        }
    }
}

internal static partial class RecordingCollections
{
    internal static RecordingCollectionRoute CaptureRoute(AppSettings settings, string? gameId,
        string? executable, WindowOwner? sessionOwner, GameCaptureObservation? observation)
        => CaptureRoute(settings, gameId, executable, sessionOwner, observation,
            GameDetector.IsCurrent, GameCatalogRuntime.Match,
            owner => GameDetector.WindowTitle(owner.Handle, max: 257));

    internal static RecordingCollectionRoute CaptureRoute(AppSettings settings, string? gameId,
        string? executable, WindowOwner? sessionOwner, GameCaptureObservation? observation,
        Func<WindowOwner, bool> isCurrent, Func<string, bool, CatalogMatch> match, Func<WindowOwner, string> readTitle)
    {
        if (!settings.EnableLibraryIndex || !GameRecordingPolicy.IsId(gameId, 256) ||
            settings.RecordingCollections?.GetValueOrDefault(gameId!) is not { } preference)
            return new();

        // Original manual/default and explicit executable-link precedence.
        // A conflicting explicit path is not permission to infer another folder.
        var folder = preference.Resolve(executable);
        string? path = CatalogPaths.LocalPath(executable);
        if (!preference.Automatic || folder != null || path == null ||
            preference.Executables?.Keys.Any(key => StringComparer.OrdinalIgnoreCase.Equals(CatalogPaths.LocalPath(key), path)) == true)
            return new(folder);

        if (sessionOwner is not { } owner || observation == null || observation.Owner != owner ||
            observation.VerifiedTarget?.Owner != owner ||
            observation.Match is not { Kind: CatalogMatchKind.Game, Entry: { } original } ||
            original.Id != gameId || original.IsUnverified || original.RelatedTitles.IsDefaultOrEmpty ||
            !StringComparer.OrdinalIgnoreCase.Equals(CatalogPaths.LocalPath(observation.Executable), path))
            return new();

        // Refresh the already selected owner, never the unrelated foreground window.
        CatalogEntry? Verified()
        {
            if (!isCurrent(owner)) return null;
            var current = GameDetector.ApplyProcessRole(path, match(path, observation.IsForeground));
            if (current is not { Kind: CatalogMatchKind.Game, Entry: { } game } || game.Id != gameId ||
                game.IsUnverified || game.Rules.Inclusion == CatalogInclusion.Exclude ||
                game.Rules.Classification is not (AppClassification.Automatic or AppClassification.Game) ||
                game.RelatedTitles.IsDefaultOrEmpty ||
                !game.RelatedTitles.Any(child => child.SharedRenderers.Contains(path, StringComparer.OrdinalIgnoreCase)) ||
                !game.Executables.Contains(path, StringComparer.OrdinalIgnoreCase) ||
                game.UnverifiedExecutables.Contains(path, StringComparer.OrdinalIgnoreCase))
                return null;
            return game;
        }

        string? Identify(CatalogEntry game, string title)
        {
            if (string.Equals(game.Name, title, StringComparison.Ordinal)) return null;
            var ids = game.RelatedTitles.Where(child => child.Id != game.Id &&
                game.AliasIds.Contains(child.Id, StringComparer.Ordinal) &&
                GameRecordingPolicy.IsId(child.Id, 256) &&
                child.SharedRenderers.Contains(path, StringComparer.OrdinalIgnoreCase) &&
                string.Equals(child.FullName, title, StringComparison.Ordinal))
                .Select(child => child.Id).Distinct(StringComparer.Ordinal).Take(2).ToArray();
            return ids.Length == 1 ? ids[0] : null;
        }

        try
        {
            if (Verified() is not { } before) return new();
            string title = readTitle(owner);
            // Reject a full/truncated buffer, empty or malformed captions. No
            // substring or suffix guessing, normalization, logging or retention.
            if (string.IsNullOrWhiteSpace(title) || title.Length > 255 || title.Any(char.IsControl))
                return new();
            string? id = Identify(before, title);
            if (id == null || Verified() is not { } after || Identify(after, title) != id || !isCurrent(owner))
                return new();
            return new(VerifiedGame: after, RelatedTitleId: id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // A metadata observation failure never fails or authorizes a save.
            return new();
        }
    }

    internal static Task<Guid?> ResolveCapturedRouteAsync(RecordingCollectionRoute route, CancellationToken token) =>
        ResolveCapturedRouteAsync(route, PersonalLibrary.Current.ResolveDiscoveredRecordingFolderAsync, token);

    internal static async Task<Guid?> ResolveCapturedRouteAsync(RecordingCollectionRoute route,
        Func<CatalogEntry, string, CancellationToken, Task<Guid?>> lookup, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (route.ExplicitFolder is { } folder) return folder;
        if (route.VerifiedGame is not { } game || route.RelatedTitleId is not { } title) return null;
        try
        {
            return await lookup(game, title, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or ArgumentException)
        {
            // Index unavailable: keep the recording at its game root.
            return null;
        }
    }
}
