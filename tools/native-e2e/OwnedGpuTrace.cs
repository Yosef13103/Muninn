using System.Runtime.InteropServices;

namespace MuninnE2E;

// WDDM PDH process counters only. Missing/invalid counter samples are null,
// not zero. No ETW screen capture, driver changes or device-wide attribution.
internal sealed class OwnedGpuTrace : IDisposable
{
    private const uint MoreData=0x800007D2, FmtDouble=0x00000200;
    private readonly int pid;
    private nint query;
    private nint engines, dedicated, shared;
    private bool collected;
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)] private static extern uint PdhOpenQueryW(string? source,nint user,out nint query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(nint query,string path,nint user,out nint counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(nint query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)] private static extern uint PdhGetFormattedCounterArrayW(nint counter,uint format,ref uint bytes,ref uint count,nint buffer);
    [StructLayout(LayoutKind.Sequential)] private struct Item { public nint Name; public uint Status; public double Value; }
    internal OwnedGpuTrace(int ownedPid)
    {
        pid=ownedPid;
        if(PdhOpenQueryW(null,0,out query)!=0){query=0;return;}
        engines=Add($@"\GPU Engine(pid_{pid}_*)\Utilization Percentage");
        dedicated=Add($@"\GPU Process Memory(pid_{pid}_*)\Dedicated Usage");
        shared=Add($@"\GPU Process Memory(pid_{pid}_*)\Shared Usage");
        Check.Log("gpu_trace_capability",new{pid,engines=engines!=0,dedicated=dedicated!=0,shared=shared!=0,source="WDDM PDH process counters, no desktop or frame capture"});
    }
    private nint Add(string path)=>PdhAddEnglishCounterW(query,path,0,out var c)==0?c:0;
    private Dictionary<string,double>? Read(nint counter)
    {
        if(counter==0)return null;
        uint bytes=0,count=0;
        if(PdhGetFormattedCounterArrayW(counter,FmtDouble,ref bytes,ref count,0)!=MoreData||bytes==0||bytes>4*1024*1024)return null;
        nint buffer=Marshal.AllocHGlobal((int)bytes);
        try{
            if(PdhGetFormattedCounterArrayW(counter,FmtDouble,ref bytes,ref count,buffer)!=0)return null;
            var result=new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
            int size=Marshal.SizeOf<Item>();
            if(count>bytes/size)return null;
            for(int i=0;i<count;i++){
                var item=Marshal.PtrToStructure<Item>(buffer+i*size);
                var name=Marshal.PtrToStringUni(item.Name);
                if(name==null||!name.StartsWith($"pid_{pid}_",StringComparison.OrdinalIgnoreCase))continue;
                if(item.Status>1||!double.IsFinite(item.Value)||item.Value<0)continue;
                result[name]=item.Value;
            }
            return result.Count>0?result:null;
        }finally{Marshal.FreeHGlobal(buffer);}
    }
    internal object Sample()
    {
        if(query==0||PdhCollectQueryData(query)!=0)return new{available=false};
        var e=collected?Read(engines):null;collected=true;
        var d=Read(dedicated);var s=Read(shared);
        // Multiple physical adapters/engines may each report utilization.
        // Preserve individual engine identity; do not sum into a "GPU %".
        return new{available=e!=null||d!=null||s!=null,engines=e,dedicatedBytes=d?.Values.Sum(),sharedBytes=s?.Values.Sum()};
    }
    public void Dispose(){if(query!=0){PdhCloseQuery(query);query=0;}}
}
