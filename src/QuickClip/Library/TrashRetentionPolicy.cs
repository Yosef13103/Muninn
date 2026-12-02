namespace QuickClip.Library;

// Policy changes never destroy existing receipts/media. Expiry is informational
// until a separate reference-safe expiry workflow is qualified.
internal static class TrashRetentionPolicy
{
    internal const int DefaultDays=7;
    internal static int Normalize(int days)=>days is >=7 and <=30?days:0;
    internal static DateTimeOffset? ExpiresAt(DateTimeOffset trashedAt,int days)
    {
        days=Normalize(days);
        if(days==0)return null;
        var utc=trashedAt.ToUniversalTime();
        return utc> DateTimeOffset.MaxValue.AddDays(-days)
            ? DateTimeOffset.MaxValue : utc.AddDays(days);
    }
}
