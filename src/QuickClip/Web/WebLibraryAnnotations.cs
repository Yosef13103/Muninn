using System.Text.Json;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using ClipBookmark = QuickClip.Gallery.ClipBookmark;

namespace QuickClip.Web;

internal sealed record WebBookmark(string? Id, double Seconds, string Label);
internal sealed record WebAnnotation(string Revision, string? Title, string Game, bool Favorite, string[] Tags, WebBookmark[] Bookmarks);

/// <summary>Indexed annotations only; the document cannot supply paths, source stamps, or bookmark ownership.</summary>
internal sealed class WebLibraryAnnotations(LibraryPageService library,
    Func<string,CancellationToken,Task<ClipDetails?>> read,
    Func<ClipAnnotationTarget,ClipDetails,CancellationToken,Task<ClipAnnotationResult>> save)
{
    private static string Revision(ClipDetails details) =>
        details.IndexId is Guid id && details.IndexRevision >= 0
            ? $"{id:N}:{details.IndexRevision.ToString(System.Globalization.CultureInfo.InvariantCulture)}"
            : throw Conflict();
    private static WebAnnotation Describe(ClipDetails details) => new(Revision(details),details.Title,details.Game,
        details.IsFavorite,details.Tags,details.Bookmarks.Select(b=>new WebBookmark(b.Id?.ToString("N"),b.Seconds,b.Label)).ToArray());
    private static BridgeException Conflict()=>new(new BridgeError("conflict","The clip or its details changed. Reload before saving."));
    private static BridgeException Invalid()=>new(BridgeError.InvalidParams("Invalid clip annotations."));

    internal async Task<WebAnnotation> ReadAsync(string id,CancellationToken token)
    {
        var (source,_) = await library.ResolveEditAsync(id,token);
        using var held=source.OpenVerified();
        var details=await read(source.Path,token)??throw Conflict();
        if(!library.CanEditPath(source.Path))throw Conflict();
        return Describe(details);
    }

    // Favorite-only command: one verified source/read, the same optimistic
    // revision and identity fence as details edits, no unrelated normalization.
    internal async Task<(WebAnnotation Annotation,bool Changed)> ChangeFavoriteAsync(string id,bool? value,CancellationToken token)
    {
        var (source,_) = await library.ResolveEditAsync(id,token);
        using var held=source.OpenVerified();
        var current=await read(source.Path,token)??throw Conflict();
        token.ThrowIfCancellationRequested();
        if(!library.CanEditPath(source.Path))throw Conflict();
        bool favorite=value??!current.IsFavorite;
        if(favorite==current.IsFavorite)return (Describe(current),false);
        var target=new ClipAnnotationTarget(source.Path,new ClipMediaStamp(source.Stamp.Bytes,
            new DateTime(source.Stamp.Modified,DateTimeKind.Utc),new DateTime(source.Stamp.Created,DateTimeKind.Utc)),current){Source=source.Stamp};
        var saved=await save(target,current with{IsFavorite=favorite},token);
        if(saved.Details==null||saved.Error!=null)throw Conflict();
        return (Describe(saved.Details),true);
    }

    internal async Task<WebAnnotation> SaveAsync(string id,WebAnnotation request,CancellationToken token)
    {
        var (source,_) = await library.ResolveEditAsync(id,token);
        using var held=source.OpenVerified();
        var current=await read(source.Path,token)??throw Conflict();
        if(Revision(current)!=request.Revision)throw Conflict();
        string? title=request.Title?.Trim();
        if(title?.Length==0)title=null;
        string game=request.Game.Trim();
        if(title is {Length:>256}||title?.Any(char.IsControl)==true||game.Length is <1 or >256||game.Any(char.IsControl))
            throw Invalid();
        var tags=request.Tags.Select(t=>t.Trim()).ToArray();
        if(tags.Length>ClipDetails.MaxTags||tags.Any(t=>!ClipDetails.IsValidTag(t))||
            tags.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=tags.Length)throw Invalid();
        if(request.Bookmarks.Length>ClipDetails.MaxBookmarks||request.Bookmarks.Any(b=>!double.IsFinite(b.Seconds)||b.Seconds<0||
            b.Seconds>TimeSpan.MaxValue.TotalSeconds-1||b.Label.Trim().Length is <1 or >ClipBookmark.MaxLabelLength||b.Label.Any(char.IsControl))||
            request.Bookmarks.DistinctBy(b=>b.Seconds).Count()!=request.Bookmarks.Length)throw Invalid();
        var marks=new List<ClipBookmark>();
        var used=new HashSet<Guid>();
        foreach(var mark in request.Bookmarks)
        {
            if(mark.Id==null)marks.Add(new(mark.Seconds,mark.Label.Trim()));
            else
            {
                if(!Guid.TryParseExact(mark.Id,"N",out var key)||!used.Add(key)||
                    current.Bookmarks.SingleOrDefault(b=>b.Id==key) is not { } existing)throw Invalid();
                marks.Add(existing with {Seconds=mark.Seconds,Label=mark.Label.Trim()});
            }
        }
        var target=new ClipAnnotationTarget(source.Path,new ClipMediaStamp(source.Stamp.Bytes,
            new DateTime(source.Stamp.Modified,DateTimeKind.Utc),new DateTime(source.Stamp.Created,DateTimeKind.Utc)),current){Source=source.Stamp};
        var draft=current with {Title=title,Game=game,IsFavorite=request.Favorite,Tags=tags,Bookmarks=marks.ToArray()};
        token.ThrowIfCancellationRequested();
        if(!library.CanEditPath(source.Path))throw Conflict();
        var saved=await save(target,draft,token);
        if(saved.Details==null || saved.Error!=null)throw Conflict();
        return Describe(saved.Details);
    }

    internal static (string Id,WebAnnotation Request) Parse(JsonElement p)
    {
        if(p.ValueKind!=JsonValueKind.Object||p.EnumerateObject().Count()!=7)throw Invalid();
        var fields=new BridgeParams(p,"id","revision","title","game","favorite","tags","bookmarks");
        string id=fields.String("id",BridgeProtocol.MaxIdLength);
        if(!BridgeProtocol.IsValidId(id))throw Invalid();
        string revision=fields.String("revision",64);
        string? title=p.TryGetProperty("title",out var t)&&t.ValueKind==JsonValueKind.Null?null:fields.String("title",256);
        string game=fields.String("game",256);
        bool favorite=fields.Bool("favorite");
        if(!p.TryGetProperty("tags",out var tags)||tags.ValueKind!=JsonValueKind.Array||tags.GetArrayLength()>ClipDetails.MaxTags||
            !p.TryGetProperty("bookmarks",out var bookmarks)||bookmarks.ValueKind!=JsonValueKind.Array||bookmarks.GetArrayLength()>ClipDetails.MaxBookmarks)
            throw Invalid();
        string[] values=tags.EnumerateArray().Select(t=>t.ValueKind==JsonValueKind.String&&t.GetString() is {Length:<=ClipDetails.MaxTagLength} tag
            ?tag:throw Invalid()).ToArray();
        var marks=bookmarks.EnumerateArray().Select(b=>
        {
            if(b.ValueKind!=JsonValueKind.Object||b.EnumerateObject().Count()!=3||!b.TryGetProperty("seconds",out var seconds)||
                seconds.ValueKind!=JsonValueKind.Number||!seconds.TryGetDouble(out double value)||!double.IsFinite(value))throw Invalid();
            var args=new BridgeParams(b,"id","seconds","label");
            string? key=b.TryGetProperty("id",out var raw)&&raw.ValueKind==JsonValueKind.Null?null:args.String("id",32);
            return new WebBookmark(key,value,args.String("label",ClipBookmark.MaxLabelLength));
        }).ToArray();
        return (id,new(revision,title,game,favorite,values,marks));
    }
}
