using QuickClip.Gallery;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.Library;

// Logical = sum of full verified backing-file lengths per clip, including
// manifests. Unique = distinct backing-file identities within this game only.
// Neither is allocated disk space, a proportional slice estimate, or reclaimable.
internal sealed record LibraryGameStatistics(string Game,int Count,long LogicalBytes,long UniqueBytes,int UnverifiedClips,
    string? TopDay,int TopDayCount,string? TopMonth,int TopMonthCount,int ThisMonth,int ThisYear,bool Truncated)
{
    internal bool Partial=>UnverifiedClips!=0||Truncated;
    internal bool ByGameId { get; init; }
    internal bool LegacyOnly { get; init; }
    internal string? FolderKind { get; init; }
    internal static LibraryGameStatistics Measure(string game,IReadOnlyList<ClipItem> items,AppSettings settings,
        Func<string,bool> allowed,DateTime today,CancellationToken token,int maxClips=100_000,bool byGameId=false,bool legacyOnly=false)
    {
        var clips=items.Where(c=>byGameId?string.Equals(c.Details.GameId,game,StringComparison.Ordinal):
            (!legacyOnly||c.Details.GameId==null)&&string.Equals(c.Folder,game,StringComparison.OrdinalIgnoreCase)).ToArray();
        return MeasureMembers(game,clips,settings,allowed,today,token,maxClips) with {ByGameId=byGameId,LegacyOnly=legacyOnly};
    }

    // Physical folder projections use the same verified backing-file accounting
    // as capture identities, but must never infer membership from a game name.
    internal static LibraryGameStatistics MeasureMembers(string scope,ClipItem[] clips,AppSettings settings,
        Func<string,bool> allowed,DateTime today,CancellationToken token,int maxClips=100_000)
    {
        var unique=new HashSet<(string Identity,long Created)>();
        long logical=0,bytes=0;int unavailable=0,visited=0;
        foreach(var clip in clips)
        {
            token.ThrowIfCancellationRequested();
            if(visited++>=maxClips)break;
            try
            {
                if(!allowed(clip.Path)||clip.IndexedStamp is not {Identity:not null} stamp)
                {unavailable++;continue;}
                var source=new MediaSource(clip.Path,stamp);
                using var pin=source.OpenVerified();
                MediaSource[] backing=[];
                if(SharedReplayManifest.IsManifest(clip.Path))
                    backing=SharedReplayManifest.Read(clip.Path).ResolveSources(clip.Path,settings);
                using var reads=MediaSource.HoldVerifiedReads(backing,token);
                var files=backing.Prepend(source).Select(s=>s.Stamp).DistinctBy(s=>(s.Identity,s.Created)).ToArray();
                if(files.Any(s=>s.Identity==null)){unavailable++;continue;}
                foreach(var f in files)
                {
                    logical=checked(logical+f.Bytes);
                    if(unique.Add((f.Identity!,f.Created)))bytes=checked(bytes+f.Bytes);
                }
            }
            catch(Exception ex)when(ex is ExportException or InvalidDataException or System.Text.Json.JsonException||
                LibraryFiles.IsAccessError(ex)){unavailable++;}
        }
        token.ThrowIfCancellationRequested();
        var dates=clips.Select(c=>c.Details.CapturedAt.LocalDateTime).ToArray();
        var day=dates.GroupBy(d=>d.Date).OrderByDescending(g=>g.Count()).ThenByDescending(g=>g.Key).FirstOrDefault();
        var month=dates.GroupBy(d=>(d.Year,d.Month)).OrderByDescending(g=>g.Count()).ThenByDescending(g=>g.Key).FirstOrDefault();
        return new(scope,clips.Length,logical,bytes,unavailable,day?.Key.ToString("yyyy-MM-dd"),day?.Count()??0,
            month==null?null:$"{month.Key.Year:D4}-{month.Key.Month:D2}",month?.Count()??0,
            dates.Count(d=>d.Year==today.Year&&d.Month==today.Month),dates.Count(d=>d.Year==today.Year),clips.Length>maxClips);
    }
}
