namespace QuickClip.Library;

// Exactly one physical recording volume. Allocations are estimates, not
// reclaimable space. Categories are assigned once by stable file identity.
internal sealed record BetaDiskUsage(ShellVolumeCapacity Volume,long Clips,long Replaced,long Deleted,bool Partial)
{
    internal bool Attributed=>!Partial&&Clips>=0&&Replaced>=0&&Deleted>=0&&Volume.TotalBytes>0&&
        Volume.UsedBytes>=0&&Clips<=Volume.UsedBytes&&Replaced<=Volume.UsedBytes-Clips&&
        Deleted<=Volume.UsedBytes-Clips-Replaced;
    internal long? Other=>Attributed?Volume.UsedBytes-Clips-Replaced-Deleted:null;
    internal double[] Fractions()
    {
        if(Volume.TotalBytes<=0)return [0,0,0,1,0];
        double total=Volume.TotalBytes;
        double free=Math.Clamp(Volume.FreeBytes/total,0,1);
        return Attributed?[Clips/total,Replaced/total,Deleted/total,Other!.Value/total,free]:
            [0,0,0,1-free,free];
    }
}
