using QuickClip.Gallery;
using QuickClip.Media;
using QuickClip.Recording;
using QuickClip.Web;

namespace QuickClip.Library;

/// <summary>Native UI adapter for the existing packet-proof replay union engine.
/// The UI selects verified offers; no duration/metadata heuristic can authorize a union.</summary>
internal sealed class NativeReplayOverlapWorkflow(LibraryPageService library,
    Func<ReplayOverlapService> service,Func<AppSettings> settings,
    Func<Guid,CancellationToken,Task<bool>> undo)
{
    /// <summary>Verified offers, the other timelines the search read, and the opaque Gallery
    /// cards (keyed by path) used only to present them.</summary>
    internal sealed record Review(ReplayOverlap.Group[] Groups,ReplayOverlap.Candidate[] Candidates,
        IReadOnlyDictionary<string,ClipDto> Cards);

    internal async Task<ReplayOverlap.Group[]> FindAsync(string[]? ids,CancellationToken token)=>
        (await SearchAsync(ids,token).ConfigureAwait(false)).Groups;

    internal async Task<Review> ReviewAsync(string[]? ids,CancellationToken token)
    {
        var (groups,candidates)=await SearchAsync(ids,token).ConfigureAwait(false);
        var cards=groups.Length==0?[]:await library.CardsForPathsAsync(
            groups.SelectMany(g=>g.Clips).Concat(candidates).Select(c=>c.Media.Path).ToArray(),token).ConfigureAwait(false);
        return new(groups,candidates,cards.ToDictionary(c=>c.Path,c=>c.Card,StringComparer.OrdinalIgnoreCase));
    }

    private async Task<(ReplayOverlap.Group[] Groups,ReplayOverlap.Candidate[] Candidates)> SearchAsync(string[]? ids,CancellationToken token)
    {
        Dictionary<string,MediaSource>? expected=null;
        string[] paths;
        if(ids==null)paths=await library.StoragePathsAsync(token).ConfigureAwait(false);
        else
        {
            if(ids.Length is <2 or >ReplayOverlap.MaxClips||ids.Distinct(StringComparer.Ordinal).Count()!=ids.Length)
                throw new ArgumentException("Select 2 to 128 distinct clips.");
            expected=new(SavedRecordingFolders.Paths);
            foreach(var id in ids)
            {
                var (source,details)=await library.ResolveEditAsync(id,token).ConfigureAwait(false);
                if(details.IsHidden||details.IndexId==null||!expected.TryAdd(source.Path,source))
                    throw new LibraryConflictException("A selected clip changed. Refresh and try again.");
            }
            paths=expected.Keys.ToArray();
        }
        var (groups,candidates)=await service().FindReviewAsync(paths,token).ConfigureAwait(false);
        if(expected!=null&&groups.SelectMany(g=>g.Clips).Any(c=>!expected.TryGetValue(c.Media.Path,out var s)||s!=c.Media))
            throw new LibraryConflictException("A selected clip changed. Refresh and try again.");
        return (groups,candidates);
    }

    internal async Task<(MediaJobView Job, Guid? ResultId)> CombineAsync(
        ReplayOverlap.Group offer, int limitSeconds, MediaJobs jobs, CancellationToken token)
    {
        if(limitSeconds is <30 or >3600)throw new ArgumentOutOfRangeException(nameof(limitSeconds));
        var group=ReplayOverlap.Select(offer.Clips,limitSeconds) with { CustomName = offer.CustomName };
        if(group.Clips.Select(c=>c.Media.Path).Distinct(SavedRecordingFolders.Paths).Count()!=group.Clips.Length||
            group.Clips.Any(c=>c.Row.Details.IndexId==null||c.Row.Details.IsHidden||!library.CanEditPath(c.Media.Path)))
            throw new LibraryConflictException("The selected clips are no longer eligible.");
        // The engine rechecks media stamps, packet proofs, indexed revisions, visibility,
        // draft conflicts and exclusive ownership before publishing. Do not silently refresh
        // a stale selection into a different set of media.
        token.ThrowIfCancellationRequested();
        Guid? resultId = null;
        var submission = jobs.SubmitReplayUnion($"{group.Clips.Length} verified replay clips", async (job, ct) =>
        {
            try
            {
                job.Validating();
                var result = await service().CombineWithPublicationAsync(group, settings(), limitSeconds, ct).ConfigureAwait(false);
                resultId = result.Id;
                library.Invalidate();
                return result.Media;
            }
            catch (LibraryConflictException ex)
            {
                throw new ExportException(ex.Message);
            }
        });
        using var cancel = token.Register(() => jobs.Cancel(submission.Id));
        var completed = await submission.Completion.ConfigureAwait(false);
        return (completed, resultId);
    }

    internal async Task<bool> UndoAsync(string id,CancellationToken token)
    {
        var (source,details)=await library.ResolveEditAsync(id,token).ConfigureAwait(false);
        if(details.IndexId is not Guid indexId||details.IsHidden)return false;
        source.Verify();
        // The index validates the exact active union result and all originals/footage.
        bool restored=await undo(indexId,token).ConfigureAwait(false);
        if(restored)library.Invalidate();return restored;
    }
}
