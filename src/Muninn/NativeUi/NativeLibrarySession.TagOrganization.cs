using Muninn.Gallery;
using Muninn.Library;
using Muninn.Web;

namespace Muninn.NativeUi;

internal sealed partial class NativeLibrarySession
{
    internal static LibraryPageQuery CreatePageQuery(int offset, string query, bool newest, bool favorite,
        string filter, string value, IReadOnlyList<GalleryTagFilter> tags, bool matchAll)
    {
        var page = CreatePageQuery(offset, query, newest, favorite, filter, value);
        var snapshot = tags.ToArray();
        if (snapshot.Any(tag => tag is null || (tag.Id is long id ? id <= 0 : (tag.Name is null || !ClipDetails.IsValidTag(tag.Name)))))
            throw new ArgumentException("Invalid tag filter.");

        return snapshot.Length == 0 ? page : page with
        {
            NativeTagFilter = new("", "", false, false)
            {
                DefinitionFilters = snapshot.DistinctBy(tag => tag.Id is long id ? "id:" + id.ToString(System.Globalization.CultureInfo.InvariantCulture) : "name:" + tag.Name.Normalize().ToUpperInvariant()).ToArray(),
                MatchAllTags = matchAll
            }
        };
    }

    internal Task<int> MatchCountAsync(string query,bool favorite,string filter,string value,
        IReadOnlyList<GalleryTagFilter> tags,bool matchAll,CancellationToken ct)
    {
        var page=CreatePageQuery(0,query,true,favorite,filter,value,tags,matchAll);
        return ReadAsync(()=>Library.NativeMatchCountAsync(page,ct),ct);
    }

    internal Task<LibraryPageDto> PageAsync(int offset, string query, bool newest, bool favorite,
        string filter, string value, IReadOnlyList<GalleryTagFilter> tags, bool matchAll, CancellationToken ct)
    {
        var page = CreatePageQuery(offset, query, newest, favorite, filter, value, tags, matchAll);
        return ReadAsync(() => Library.PageAsync(page, PersonalLibrary.Current.OrganizationRevision, ct), ct);
    }

    internal Task<NativeGalleryWindow> GalleryWindowAsync(int requested,string query,bool newest,bool favorite,
        string filter,string value,IReadOnlyList<GalleryTagFilter> tags,bool matchAll,NativeGalleryWindow? previous,CancellationToken ct)
    {
        var page=CreatePageQuery(0,query,newest,favorite,filter,value,tags,matchAll);
        return ReadAsync(()=>Library.NativeWindowAsync(page,requested,previous,ct),ct);
    }

    internal Task<NativeGalleryWindow> ExtendWatchQueueAsync(NativeGalleryWindow previous, CancellationToken ct) =>
        ReadAsync(() => Library.NativeWindowAsync(previous.Query,
            (int)Math.Min(previous.Total, (long)previous.Scanned + LibraryPageQuery.MaxLimit), previous, ct), ct);

    internal Task<LibraryTagDefinition[]> AvailableGalleryTagsAsync(string filter, string value, CancellationToken ct)
    {
        var query = CreatePageQuery(0, "", true, false, filter, value);
        return ReadAsync(async () =>
        {
            var definitions = await PersonalLibrary.Current.ReadTagDefinitionsAsync(ct);
            if (filter == "all") return definitions;
            var ids = (await Library.NativeTagGameScopesAsync(query, ct)).ToHashSet(StringComparer.Ordinal);
            return definitions.Where(tag => tag.GameId == null || ids.Contains(tag.GameId)).ToArray();
        }, ct);
    }

    internal Task<int> SetTagDefinitionColorAsync(LibraryTagDefinition expected, string? color, CancellationToken ct) =>
        RecolorAsync(() => PersonalLibrary.Current.UpdateTagDefinitionAsync(expected, expected with { Color = color }, ct), ct);

    internal Task<int> SetCollectionColorAsync(LibraryCollection expected, string? color, CancellationToken ct) =>
        RecolorAsync(() => PersonalLibrary.Current.UpdateCollectionAsync(expected, expected with { Color = color }, ct), ct);

    private Task<int> RecolorAsync(Func<Task<int>> update, CancellationToken ct) =>
        RunMutationAsync(async () =>
        {
            int result = await update();
            Library.Invalidate();
            return result;
        }, ct);
}
