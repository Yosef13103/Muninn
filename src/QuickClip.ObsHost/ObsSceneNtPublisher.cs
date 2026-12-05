using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace QuickClip.ObsHost;

// The contained host owns the pinned producer DLL for the entire publisher lifetime.
// No stock initialization permission follows from this transport primitive.
// Only the OBS graphics thread calls Publish; the host's private pipe writer
// drains receipts separately, never blocking a rendered callback.
internal sealed unsafe class ObsSceneNtPublisher : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Grant(uint Version, uint Bytes, ulong Epoch,
        uint ConsumerPid, uint Reserved, ulong ConsumerCreated, nint Consumer, nint Stop);

    private readonly Grant _grant;
    private readonly delegate* unmanaged[Cdecl]<Grant*, nint, nint> _start;
    private readonly delegate* unmanaged[Cdecl]<nint, nint, byte*, uint> _publish;
    private readonly delegate* unmanaged[Cdecl]<nint, void> _stop;
    private readonly Channel<byte[]> _receipts = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(2)
    {
        SingleWriter = true, SingleReader = true, FullMode = BoundedChannelFullMode.Wait,
        AllowSynchronousContinuations = false
    });
    private nint _session;
    private volatile bool _ended;

    internal ObsSceneNtPublisher(nint pinnedProducer, Grant grant)
    {
        if (pinnedProducer == 0 || sizeof(Grant) != 48 || grant.Version != 1 || grant.Bytes != 48 ||
            grant.Epoch == 0 || grant.Reserved != 0 || grant.ConsumerPid <= 4 ||
            grant.ConsumerCreated == 0 || grant.Consumer == 0 || grant.Stop == 0)
            throw new ArgumentException("Invalid private scene transport grant.");
        _grant = grant;
        _start = (delegate* unmanaged[Cdecl]<Grant*, nint, nint>)NativeLibrary.GetExport(pinnedProducer, "qc_obs_scene_nt_start_v1");
        _publish = (delegate* unmanaged[Cdecl]<nint, nint, byte*, uint>)NativeLibrary.GetExport(pinnedProducer, "qc_obs_scene_nt_publish_v1");
        _stop = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(pinnedProducer, "qc_obs_scene_nt_stop_v1");
    }

    internal ChannelReader<byte[]> Receipts => _receipts.Reader;
    internal bool IsValid => !_ended;

    // The pointer is a real COM object returned by gs_texture_get_obj on
    // the host-owned stable, nonshared render target, not a uint KMT handle.
    internal bool Publish(nint texture)
    {
        if (_ended || texture == 0) return Fail();
        if (_session == 0)
        {
            Grant grant = _grant;
            _session = _start(&grant, texture);
            if (_session == 0) return Fail();
        }
        byte[] receipt = new byte[72];
        uint result;
        fixed (byte* p = receipt) result = _publish(_session, texture, p);
        if (result == 2) return true; // The consumer still holds the keyed slot.
        if (result != 1 || !_receipts.Writer.TryWrite(receipt)) return Fail();
        return true;
    }

    internal bool Fail()
    {
        _ended = true;
        _receipts.Writer.TryComplete(new IOException("OBS scene NT transport ended."));
        return false;
    }

    // Called only after callback removal and graphics serialization.
    public void Dispose()
    {
        Fail();
        if (_session != 0)
        {
            _stop(_session);
            _session = 0;
        }
    }
}
