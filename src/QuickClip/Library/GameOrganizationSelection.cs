using QuickClip.Discovery;
using QuickClip.Gallery;

namespace QuickClip.Library;

// Native organization is metadata-only. Unknown clips stay unassociated until
// the user explicitly chooses a verified scoped folder and consents.
internal sealed record GameOrganizationSelection(int Count,string[] KnownGameIds,int UnknownCount)
{
    internal static GameOrganizationSelection From(IReadOnlyCollection<ClipAnnotationTarget> targets)
    {
        var known=targets.Where(t=>t.Details.GameId!=null).Select(t=>t.Details.GameId!)
            .Distinct(StringComparer.Ordinal).ToArray();
        if(known.Any(id=>!GameRecordingPolicy.IsId(id,256)))
            throw new LibraryConflictException("A recording has an invalid game identity. Refresh the library.");
        return new(targets.Count,known,targets.Count(t=>t.Details.GameId==null));
    }

    internal string? SingleKnownGame=>KnownGameIds.Length==1?KnownGameIds[0]:null;
    internal bool CanAssign(string? gameId)=>gameId==null||KnownGameIds.All(id=>id==gameId);
    internal bool CanTag(string? gameId)=>CanAssign(gameId)&&(gameId==null||UnknownCount==0);

    internal string? AssociationFor(LibraryCollection? folder,bool associateUnknown)
    {
        string? scope=folder?.GameId;
        if(!CanAssign(scope))throw new LibraryConflictException("A selected recording belongs to a different game. Existing game identities are not replaced.");
        if(scope==null||UnknownCount==0)return null;
        if(!associateUnknown)
            throw new LibraryConflictException("Confirm association of recordings without a game identity before assigning this folder.");
        return scope;
    }
}
