using System.Runtime.InteropServices;
using QuickClip.Library;
using QuickClip.Recording;

namespace QuickClip.Tests;

public sealed class NativeStorageAccountingTests
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string link,string existing,IntPtr security);
    [Fact]
    public void Counts_real_file_lengths_and_deduplicates_hardlinks_across_categories()
    {
        var root=Directory.CreateTempSubdirectory("muninn-storage-").FullName;
        try
        {
            var pool=SharedReplayManifest.Pool(root);Directory.CreateDirectory(pool);
            var clip=Path.Combine(root,"clip.mp4");File.WriteAllBytes(clip,new byte[100]);
            var alias=Path.Combine(root,"alias.mp4");Assert.True(CreateHardLinkW(alias,clip,IntPtr.Zero));
            var shared=Path.Combine(pool,"source.mkv");File.WriteAllBytes(shared,new byte[200]);
            Assert.True(CreateHardLinkW(Path.Combine(pool,"cross.mkv"),clip,IntPtr.Zero));
            var result=NativeStorageAccounting.Measure([clip,alias,clip],[root],()=>50,CancellationToken.None);
            Assert.Equal(2,result.IndexedFiles);
            Assert.Equal(2,result.PoolFiles);
            Assert.Equal(100,result.IndexedBytes);
            Assert.Equal(300,result.PoolBytes);
            Assert.Equal(300,result.UniqueBytes);
            Assert.Equal(50,result.RecoveryBytes);
            Assert.False(result.Partial);
        }
        finally{Directory.Delete(root,true);}
    }
    [Fact]
    public void Missing_paths_and_budget_do_not_report_complete_measurement()
    {
        var root=Directory.CreateTempSubdirectory("muninn-storage-").FullName;
        try
        {
            var clip=Path.Combine(root,"clip.mp4");File.WriteAllBytes(clip,new byte[23]);
            var missing=Path.Combine(root,"missing.mp4");
            var partial=NativeStorageAccounting.Measure([clip,missing],[root],()=>0,CancellationToken.None);
            Assert.True(partial.Partial);Assert.Equal(1,partial.UnavailableEntries);Assert.Equal(23,partial.UniqueBytes);
            var limited=NativeStorageAccounting.Measure([clip,missing],[root],()=>0,CancellationToken.None,1);
            Assert.True(limited.Truncated);Assert.True(limited.Partial);
            using var cts=new CancellationTokenSource();cts.Cancel();
            Assert.Throws<OperationCanceledException>(()=>NativeStorageAccounting.Measure([clip],[root],()=>0,cts.Token));
        }
        finally{Directory.Delete(root,true);}
    }
}
