using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace QuickClip.Recording.Obs;

internal readonly record struct ObsNtAdapterLuid(uint Low, int High);

// Only the trusted launcher may create this lease, from the process handle
// returned by launch and the source it independently admitted. The receipt
// comes exclusively from that child's private channel.
internal sealed class ObsNtBrokerLease : IDisposable
{
    internal const int ReceiptBytes = 72;
    private const uint SourceRights = 0x1000 | 0x100000; // QUERY_LIMITED_INFORMATION, SYNCHRONIZE
    private const uint ProducerRights = 0x40 | SourceRights; // Also DUP_HANDLE
    private const uint WaitTimeout = 258, DuplicateSameAccess = 2;
    private const ulong MaxAgeMs = 2000;
    private readonly object _gate = new();
    private readonly SafeProcessHandle _producer;
    private readonly SafeProcessHandle _sourceProcess;
    private readonly EventWaitHandle _stop;
    private readonly ObsAutomaticSource _source;
    private readonly CaptureDisplay[]? _displays;
    private readonly Func<ObsAutomaticSource?> _readCurrent;
    private readonly Func<ulong> _tickCount;
    private readonly uint _pid, _width, _height;
    private readonly long _created;
    private readonly ulong _epoch;
    private readonly ObsNtAdapterLuid _adapter;
    private SafeFileHandle? _resource;
    private CaptureEngine.ObsNtCapability? _capability;
    private ulong _remoteResource, _sequence, _captured;
    private bool _ended, _consuming, _stopGranted;

    internal ObsNtBrokerLease(SafeProcessHandle launched, uint pid, long created, ulong epoch,
        SafeProcessHandle admittedSource, ObsAutomaticSource source, ObsNtAdapterLuid adapter, uint width, uint height,
        Func<ObsAutomaticSource?> readCurrent, Func<ulong>? tickCount = null,
        IReadOnlyList<CaptureDisplay>? displays = null)
    {
        if (pid is 0 or 4 || pid == (uint)Environment.ProcessId || created <= 0 || epoch == 0 ||
            width is < 16 or > 8192 || height is < 16 or > 4320 || (width & 7) != 0 || (height & 1) != 0 ||
            !source.Runtime.Valid || source.Target is { Hwnd: 0 } or { Pid: 0 or 4 } or { ProcessCreated: <= 0 } ||
            source.Target.Window is { ThreadId: 0 } or { ThreadCreated: <= 0 } or { ClassAtom: 0 } ||
            string.IsNullOrWhiteSpace(source.GameId) || string.IsNullOrWhiteSpace(source.Executable) ||
            string.IsNullOrWhiteSpace(source.Display.Identity) || string.IsNullOrWhiteSpace(source.Display.Device))
            throw new ArgumentException("Invalid OBS NT producer or source binding.");

        _source = source;
        if (displays is not null)
        {
            _displays = displays.ToArray();
            if (_displays.Length is < 1 or > 64 || !_displays.Any(d => SameDisplay(d, source.Display)) ||
                _displays.Any(d => string.IsNullOrWhiteSpace(d.Device) || string.IsNullOrWhiteSpace(d.Identity)) ||
                _displays.Select(d => d.Device).Distinct(StringComparer.OrdinalIgnoreCase).Count() != _displays.Length ||
                _displays.Select(d => d.Identity).Distinct(StringComparer.OrdinalIgnoreCase).Count() != _displays.Length)
                throw new ArgumentException("Invalid OBS physical-display grant set.", nameof(displays));
        }
        _readCurrent = readCurrent;
        _tickCount = tickCount ?? GetTickCount64;
        (_pid, _created, _epoch, _adapter, _width, _height) = (pid, created, epoch, adapter, width, height);
        nint self = GetCurrentProcess();
        if (!DuplicateProcess(self, launched, self, out nint retained, ProducerRights, false, 0))
            throw new InvalidOperationException("Cannot retain the launched OBS NT producer handle.");
        _producer = new SafeProcessHandle(retained, ownsHandle: true);
        try
        {
            if (!DuplicateProcess(self, admittedSource, self, out nint sourceHandle, SourceRights, false, 0))
                throw new InvalidOperationException("Cannot retain the admitted OBS NT source handle.");
            _sourceProcess = new SafeProcessHandle(sourceHandle, ownsHandle: true);
            if (GetProcessId(_producer) != _pid ||
                ObsHostMemoryReader.CreationFileTimeUtc(_producer) != _created ||
                GetProcessId(_sourceProcess) != source.Target.Pid ||
                ObsHostMemoryReader.CreationFileTimeUtc(_sourceProcess) != source.Target.ProcessCreated || !SourceCurrent())
                throw new InvalidOperationException("OBS NT producer or source identity changed.");
            _stop = new EventWaitHandle(false, EventResetMode.ManualReset);
        }
        catch
        {
            _sourceProcess?.Dispose();
            _producer.Dispose();
            throw;
        }
    }

    // All handle values are borrowed during the callback. Native must duplicate
    // any handles it retains, wait on revocation, and validate the D3D descriptor.
    internal readonly record struct Frame(SafeProcessHandle Producer, uint Pid, long Created, SafeFileHandle Resource,
        SafeWaitHandle Revoked, ObsNtAdapterLuid Adapter, uint Width, uint Height, ulong Epoch, ulong Sequence, ulong CapturedAtMs);

    // The capability remains broker-owned. The caller may use it after the first
    // receipt succeeds. Later receipts refresh the same native lease.
    internal bool ConsumeCapability(ReadOnlySpan<byte> receipt, out CaptureEngine.ObsNtCapability? capability)
    {
        bool accepted = Consume(receipt, frame =>
        {
            if (_capability is not null) return _capability.Refresh(frame.CapturedAtMs);
            var target = _source.Target;
            _capability = CaptureEngine.ObsNtCapability.TryCreate(frame.Producer, frame.Pid, (ulong)frame.Created,
                _sourceProcess, new((nint)target.Hwnd, target.Window.ThreadId, target.Pid, target.ProcessCreated),
                frame.Resource, frame.Revoked, _source.Display.Device, _source.Display.Identity,
                frame.Adapter.Low, frame.Adapter.High, frame.Width, frame.Height, frame.CapturedAtMs, _displays);
            return _capability is not null;
        });
        capability = accepted ? _capability : null;
        return accepted;
    }

    // The returned value exists in the child only. The launcher sends it once
    // in the private grant and terminates its owned child if delivery fails.
    internal nint GrantProducerStop()
    {
        lock (_gate)
        {
            if (_ended || _stopGranted) return 0;
            try
            {
                if (SourceCurrent() && DuplicateStop(GetCurrentProcess(), _stop.SafeWaitHandle,
                    _producer, out nint stop, 0x100000 /* SYNCHRONIZE */, false, 0))
                {
                    _stopGranted = true;
                    return stop;
                }
                End();
                return 0;
            }
            catch { End(); throw; }
        }
    }

    internal bool Consume(ReadOnlySpan<byte> receipt, Func<Frame, bool> consume)
    {
        lock (_gate)
        {
            if (_ended || _consuming) return End();
            _consuming = true;
            try
            {
                if (!_stopGranted || !SourceCurrent() || (_sequence != 0 && !Fresh(_captured)) ||
                    receipt.Length != ReceiptBytes ||
                    U32(receipt, 0) != 1 || U32(receipt, 4) != ReceiptBytes || U32(receipt, 68) != 0 ||
                    U64(receipt, 8) != _epoch || U32(receipt, 48) != _pid || U64(receipt, 32) != (ulong)_created ||
                    U32(receipt, 60) != _width || U32(receipt, 64) != _height)
                    return End();

                var adapter = new ObsNtAdapterLuid(U32(receipt, 52), unchecked((int)U32(receipt, 56)));
                ulong sequence = U64(receipt, 16), captured = U64(receipt, 24), remote = U64(receipt, 40);
                if (adapter != _adapter || _sequence == ulong.MaxValue || sequence != _sequence + 1 ||
                    captured < _captured || !Fresh(captured) || remote is 0 or >= long.MaxValue ||
                    remote is uint.MaxValue or (uint.MaxValue - 1UL) ||
                    (_resource != null && remote != _remoteResource))
                    return End();

                if (_resource == null)
                {
                    if (!DuplicateResource(_producer, unchecked((nint)remote), GetCurrentProcess(),
                        out nint resource, 0, false, DuplicateSameAccess))
                        return End();
                    _resource = new SafeFileHandle(resource, ownsHandle: true);
                    _remoteResource = remote;
                }

                if (!SourceCurrent() || !Fresh(captured) ||
                    !consume(new(_producer, _pid, _created, _resource, _stop.SafeWaitHandle,
                        _adapter, _width, _height, _epoch, sequence, captured)) ||
                    _ended || !SourceCurrent() || !Fresh(captured))
                    return End();
                (_sequence, _captured) = (sequence, captured);
                return true;
            }
            catch
            {
                End();
                throw;
            }
            finally
            {
                _consuming = false;
                if (_ended) _resource?.Dispose();
            }
        }
    }

    internal bool Current()
    {
        lock (_gate)
        {
            if (_ended) return false;
            try
            {
                if (!SourceCurrent()) return End();
                return _sequence != 0 && (Fresh(_captured) || End());
            }
            catch { End(); throw; }
        }
    }

    private bool Fresh(ulong captured)
    {
        ulong now = _tickCount();
        return captured != 0 && captured <= now && now - captured <= MaxAgeMs;
    }

    private bool SourceCurrent() =>
        WaitForSingleObject(_producer, 0) == WaitTimeout &&
        WaitForSingleObject(_sourceProcess, 0) == WaitTimeout && MatchesCurrent(_readCurrent());

    // readCurrent must freshly revalidate catalog, foreground eligibility,
    // exclusions, current display identity AND individual consent.
    private bool MatchesCurrent(ObsAutomaticSource? current) =>
        current is not null && (_displays is null ? current == _source :
            current with { Display = _source.Display } == _source &&
            _displays.Any(d => SameDisplay(d, current.Display)));

    private static bool SameDisplay(CaptureDisplay a, CaptureDisplay b) =>
        StringComparer.OrdinalIgnoreCase.Equals(a.Device, b.Device) &&
        StringComparer.OrdinalIgnoreCase.Equals(a.Identity, b.Identity);

    internal void Revoke()
    {
        lock (_gate) End();
    }

    private bool End()
    {
        if (_ended) return false;
        _ended = true;
        _stop.Set();
        if (!_consuming) _resource?.Dispose();
        return false;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_consuming) throw new InvalidOperationException("Cannot dispose an OBS NT lease from its consumer callback.");
            End();
            _capability?.Dispose();
            _stop.Dispose();
            _sourceProcess.Dispose();
            _producer.Dispose();
        }
    }

    private static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    private static ulong U64(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt64LittleEndian(data[offset..]);

    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern ulong GetTickCount64();
    [DllImport("kernel32.dll")] private static extern uint GetProcessId(SafeProcessHandle process);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
    [DllImport("kernel32.dll", EntryPoint = "DuplicateHandle")]
    private static extern bool DuplicateProcess(nint source, SafeProcessHandle handle, nint target,
        out nint duplicate, uint access, bool inherit, uint options);
    [DllImport("kernel32.dll", EntryPoint = "DuplicateHandle")]
    private static extern bool DuplicateResource(SafeProcessHandle source, nint handle, nint target,
        out nint duplicate, uint access, bool inherit, uint options);
    [DllImport("kernel32.dll", EntryPoint = "DuplicateHandle")]
    private static extern bool DuplicateStop(nint source, SafeWaitHandle handle, SafeProcessHandle target,
        out nint duplicate, uint access, bool inherit, uint options);
}
