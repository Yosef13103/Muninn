using System.Text.Json;
using static QuickClip.Library.LibraryDatabase;

namespace QuickClip.Library;

internal sealed partial class LibraryIndex
{
    // IDs come from the exact Gallery snapshot/actual opened clip. Never clear
    // by a wall-clock cutoff: a newly indexed old file could otherwise be swept.
    // Stable clip identity survives rename/restore; no media or annotation write.
    internal Task<int> MarkNewSeenAsync(Guid[] ids,CancellationToken token=default)
    {
        if(ids.Length>200_000)throw new ArgumentException("Invalid clip acknowledgement.");
        // Freeze the command before scheduling SQLite work.
        var frozen=ids.Distinct().ToArray();
        if(frozen.Any(id=>id==Guid.Empty))throw new ArgumentException("Invalid clip acknowledgement.");
        if(frozen.Length==0)return Task.FromResult(0);
        string payload=JsonSerializer.Serialize(frozen.Select(Id));
        return Run(token,ct=>
        {
            using var connection=_database.Open();
            using var tx=connection.BeginTransaction(deferred:false);
            int count=Execute(connection,tx,"""
                UPDATE clips SET new_seen=1
                WHERE new_seen=0 AND id IN (SELECT value FROM json_each($ids));
                """,("$ids",payload));
            ct.ThrowIfCancellationRequested();tx.Commit();return count;
        });
    }
}

internal static class LibraryNewBadgePolicy
{
    internal static bool IsNew(DateTime fileCreatedUtc,bool seen,DateTime utcNow)=>
        !seen&&fileCreatedUtc!=default&&utcNow>=fileCreatedUtc&&utcNow-fileCreatedUtc<TimeSpan.FromHours(24);
}

// One uninterrupted Clips viewing session, measured with a monotonic clock.
// Arrivals start independent cohorts; rebuilding/reordering the same snapshot
// cannot reset their deadlines. Leaving or minimizing ends the visit; transient focus loss does not.
internal sealed class NewBadgeCohorts
{
    private readonly Dictionary<Guid,long> firstObserved=new();
    private readonly HashSet<Guid> earned=new();
    private HashSet<Guid> lastEligible=[];
    internal bool HasPending=>earned.Count!=0;
    internal Guid[] Pending()=>earned.ToArray();
    internal TimeSpan? UntilNextDue(long now)=>UntilNextDue(now,lastEligible);

    // Reset only unfinished dwell time. A cohort that already earned its
    // acknowledgement stays pending through a busy database or departure.
    internal void Reset()=>EndVisit(System.Diagnostics.Stopwatch.GetTimestamp());
    internal void EndVisit(long now)
    {
        EarnDue(now);
        firstObserved.Clear();
        lastEligible.Clear();
    }
    internal void EarnDue(long now)
    {
        foreach(var id in Due(now,lastEligible))
        {
            earned.Add(id);
            firstObserved.Remove(id);
        }
    }
    internal void Observe(IEnumerable<Guid> ids,long now)
    {
        var current=ids.Where(id=>id!=Guid.Empty&&!earned.Contains(id)).ToHashSet();
        lastEligible=current;
        // An incomplete/stale summary must not restart a previously observed deadline.
        foreach(var id in current)firstObserved.TryAdd(id,now);
    }
    internal Guid[] Due(long now,IEnumerable<Guid>? eligible=null){var current=eligible?.ToHashSet();return firstObserved.Where(p=>(current==null||current.Contains(p.Key))&&
        System.Diagnostics.Stopwatch.GetElapsedTime(p.Value,now)>=TimeSpan.FromMinutes(5)).Select(p=>p.Key).ToArray();}
    internal TimeSpan? UntilNextDue(long now,IEnumerable<Guid> eligible)
    {
        long? earliest=null;
        foreach(var id in eligible)
            if(firstObserved.TryGetValue(id,out long at)&&(earliest==null||at<earliest.Value))earliest=at;
        if(earliest==null)return null;
        var remaining=TimeSpan.FromMinutes(5)-System.Diagnostics.Stopwatch.GetElapsedTime(earliest.Value,now);
        return remaining>TimeSpan.Zero?remaining:TimeSpan.Zero;
    }
    internal void Acknowledge(IEnumerable<Guid> ids)
    {
        foreach(var id in ids){firstObserved.Remove(id);lastEligible.Remove(id);earned.Remove(id);}
    }
}
