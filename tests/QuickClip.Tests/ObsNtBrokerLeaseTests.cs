using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using QuickClip.Media;
using QuickClip.Recording;
using QuickClip.Recording.Obs;

namespace QuickClip.Tests;

public sealed class ObsNtBrokerLeaseTests
{
    [Fact]
    public void Duplicates_only_from_owned_child_and_signals_on_replay()
    {
        using var fixture = new ChildFixture();
        using var lease = fixture.CreateLease();
        Assert.NotEqual(0, lease.GrantProducerStop());
        Assert.Equal(0, lease.GrantProducerStop());
        SafeWaitHandle? stop = null;
        byte[] receipt = fixture.Receipt();
        try
        {
            Assert.True(lease.Consume(receipt, frame =>
            {
                Assert.Equal((uint)fixture.Child.Id, frame.Pid);
                Assert.Equal(fixture.Created, frame.Created);
                Assert.Equal(0u, WaitForSingleObject(frame.Resource.DangerousGetHandle(), 0)); // Signaled unnamed fixture event.
                Assert.True(DuplicateHandle(GetCurrentProcess(), frame.Revoked.DangerousGetHandle(), GetCurrentProcess(),
                    out nint signal, 0x100000, false, 0));
                stop = new SafeWaitHandle(signal, ownsHandle: true);
                return true;
            }));
            Assert.NotNull(stop);
            Assert.True(lease.Current());
            Assert.Equal(258u, WaitForSingleObject(stop.DangerousGetHandle(), 0));
            Assert.False(lease.Consume(receipt, _ => throw new InvalidOperationException("Replayed frame reached consumer.")));
            Assert.Equal(0u, WaitForSingleObject(stop.DangerousGetHandle(), 0));
            Assert.False(lease.Current());
        }
        finally { stop?.Dispose(); }
    }

    [Fact]
    public void Host_pin_mismatch_refuses_before_scratch_or_launch()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "obs-pin-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string executable = Path.Combine(root, "synthetic.exe");
        string scratch = Path.Combine(root, "scratch");
        try
        {
            File.WriteAllText(executable, "synthetic bytes");
            Assert.Throws<IOException>(() => ObsHostProcess.Start(executable, root, scratch, TimeSpan.FromSeconds(1),
                hostPins: new Dictionary<string, string> { ["synthetic.exe"] = new string('0', 64) }));
            Assert.False(Directory.Exists(scratch));
            // A failed pin releases its file lock.
            using var writable = File.Open(executable, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally
        {
            File.Delete(executable);
            Directory.Delete(root);
        }
    }

    [Theory]
    [InlineData(0, 2)]    // Version
    [InlineData(4, 71)]   // Length
    [InlineData(8, 2)]    // Epoch
    [InlineData(16, 2)]   // Sequence gap
    [InlineData(24, 7999)] // Stale with a 10000 ms clock
    [InlineData(24, 10001)] // Future
    [InlineData(32, 0)]   // Process creation stamp
    [InlineData(40, -1)]  // Pseudo-handle
    [InlineData(48, 4)]   // PID
    [InlineData(52, 9)]   // Adapter
    [InlineData(60, 24)]  // Width
    [InlineData(64, 18)]  // Height
    [InlineData(68, 1)]   // Reserved
    public void Invalid_receipt_is_terminal(int offset, int value)
    {
        using var fixture = new ChildFixture();
        using var lease = fixture.CreateLease();
        Assert.NotEqual(0, lease.GrantProducerStop());
        byte[] receipt = fixture.Receipt();
        BinaryPrimitives.WriteInt32LittleEndian(receipt.AsSpan(offset), value);
        Assert.False(lease.Consume(receipt, _ => throw new InvalidOperationException("Invalid receipt reached consumer.")));
        Assert.False(lease.Consume(fixture.Receipt(), _ => true));
    }

    [Theory]
    [InlineData("exit")]
    [InlineData("revoked")]
    [InlineData("display-change")]
    [InlineData("expiry")]
    public void Invalidated_lifetime_cannot_be_readopted(string loss)
    {
        using var fixture = new ChildFixture();
        using var lease = fixture.CreateLease();
        Assert.NotEqual(0, lease.GrantProducerStop());
        Assert.True(lease.Consume(fixture.Receipt(), _ => true));
        switch (loss)
        {
            case "exit": fixture.Stop(); break;
            case "revoked": lease.Revoke(); break;
            case "display-change": fixture.Current = fixture.Source with { Display = new("device", "another-display") }; break;
            case "expiry": fixture.Tick += 2001; break;
        }
        Assert.False(lease.Current());
        fixture.Current = fixture.Source;
        Assert.False(lease.Consume(fixture.Receipt(sequence: 2), _ => true));
    }

    [Fact]
    public void Refuses_wrong_creation_stamp_and_source_change_during_consume()
    {
        using var fixture = new ChildFixture();
        Assert.Throws<InvalidOperationException>(() => fixture.CreateLease(fixture.Created + 1));
        using var lease = fixture.CreateLease();
        Assert.NotEqual(0, lease.GrantProducerStop());
        Assert.False(lease.Consume(fixture.Receipt(), _ => { fixture.Current = null; return true; }));
        Assert.False(lease.Current());
    }

    [Fact]
    public void Fresh_receipt_cannot_restart_expired_lease_without_a_poll()
    {
        using var fixture = new ChildFixture();
        using var lease = fixture.CreateLease();
        Assert.NotEqual(0, lease.GrantProducerStop());
        Assert.True(lease.Consume(fixture.Receipt(), _ => true));
        fixture.Tick += 2001;
        Assert.False(lease.Consume(fixture.Receipt(sequence: 2), _ => throw new InvalidOperationException(
            "An expired lease reached the consumer.")));
        Assert.False(lease.Current());
    }

    [Fact]
    public void Explicit_display_grants_keep_the_same_lease_and_revoke_on_ungranted_move()
    {
        using var fixture = new ChildFixture();
        var second = new CaptureDisplay("device2", "display2");
        using var lease = fixture.CreateLease(displays: [fixture.Source.Display, second]);
        Assert.NotEqual(0, lease.GrantProducerStop());
        Assert.True(lease.Consume(fixture.Receipt(), _ => true));
        fixture.Current = fixture.Source with { Display = second };
        Assert.True(lease.Consume(fixture.Receipt(sequence: 2), _ => true));
        fixture.Current = fixture.Source with { Display = new("device3", "display3") };
        Assert.False(lease.Current());
        fixture.Current = fixture.Source;
        Assert.False(lease.Consume(fixture.Receipt(sequence: 3), _ => true));
    }

    [Fact]
    public void Display_grants_reject_duplicate_devices_and_missing_initial_display()
    {
        using var fixture = new ChildFixture();
        Assert.Throws<ArgumentException>(() => fixture.CreateLease(displays: [new("device2", "display2")]));
        Assert.Throws<ArgumentException>(() => fixture.CreateLease(displays: [fixture.Source.Display, new("DEVICE", "display2")]));
        Assert.Throws<ArgumentException>(() => fixture.CreateLease(displays: [fixture.Source.Display, new("device2", "DISPLAY")]));
    }

    [Fact]
    public void Owns_its_process_handle_after_original_is_closed()
    {
        using var fixture = new ChildFixture();
        Assert.True(DuplicateHandle(GetCurrentProcess(), fixture.Child.SafeHandle.DangerousGetHandle(),
            GetCurrentProcess(), out nint duplicate, 0, false, 2));
        using var input = new SafeProcessHandle(duplicate, ownsHandle: true);
        using var lease = fixture.CreateLease(producer: input);
        input.Dispose();
        Assert.NotEqual(0, lease.GrantProducerStop());
        Assert.True(lease.Consume(fixture.Receipt(), _ => true));
        fixture.Stop();
        Assert.False(lease.Current());
    }

    // A directly owned inert stdin waiter. An unnamed event stands in for
    // the transported kernel handle. D3D descriptor checks belong to native tests.
    internal sealed class ChildFixture : IDisposable
    {
        private readonly ExportProcessScope _job = new();
        private readonly EventWaitHandle _event = new(true, EventResetMode.ManualReset);
        private readonly nint _remote;
        internal Process Child { get; }
        internal long Created { get; }
        internal ulong Tick { get; set; } = 10000;
        internal ObsAutomaticSource Source { get; }
        internal ObsAutomaticSource? Current { get; set; }

        internal ChildFixture(ObsGameTarget? target = null)
        {
            using var self = Process.GetCurrentProcess();
            Source = new(target ?? new(123, (uint)self.Id,
                QuickClip.ObsHostMemoryReader.CreationFileTimeUtc(self.SafeHandle), new(10, 11, 12)),
                "synthetic", "synthetic.exe", new("device", "display"), new(new string('A', 64), 19045, "synthetic"));
            Current = Source;
            try
            {
                Child = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /q")
                {
                    UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true
                })!;
                _job.Attach(Child);
                Created = QuickClip.ObsHostMemoryReader.CreationFileTimeUtc(Child.SafeHandle);
                Assert.True(DuplicateHandle(GetCurrentProcess(), _event.SafeWaitHandle.DangerousGetHandle(),
                    Child.SafeHandle.DangerousGetHandle(), out _remote, 0, false, 2));
            }
            catch
            {
                try { if (Child is { HasExited: false }) Child.Kill(); }
                finally { Dispose(); }
                throw;
            }
        }

        internal ObsNtBrokerLease CreateLease(long? created = null, SafeProcessHandle? producer = null,
            SafeProcessHandle? source = null, Func<ulong>? tickCount = null, IReadOnlyList<CaptureDisplay>? displays = null)
        {
            using var self = Process.GetCurrentProcess();
            return new(producer ?? Child.SafeHandle, (uint)Child.Id, created ?? Created, 1, source ?? self.SafeHandle,
                Source, new(0, 0), 16, 16, () => Current, tickCount ?? (() => Tick), displays);
        }

        internal byte[] Receipt(ulong sequence = 1, ulong? captured = null)
        {
            var receipt = new byte[ObsNtBrokerLease.ReceiptBytes];
            BinaryPrimitives.WriteUInt32LittleEndian(receipt, 1);
            BinaryPrimitives.WriteUInt32LittleEndian(receipt.AsSpan(4), (uint)receipt.Length);
            BinaryPrimitives.WriteUInt64LittleEndian(receipt.AsSpan(8), 1);
            BinaryPrimitives.WriteUInt64LittleEndian(receipt.AsSpan(16), sequence);
            BinaryPrimitives.WriteUInt64LittleEndian(receipt.AsSpan(24), captured ?? Tick);
            BinaryPrimitives.WriteUInt64LittleEndian(receipt.AsSpan(32), (ulong)Created);
            BinaryPrimitives.WriteUInt64LittleEndian(receipt.AsSpan(40), (ulong)_remote);
            BinaryPrimitives.WriteUInt32LittleEndian(receipt.AsSpan(48), (uint)Child.Id);
            BinaryPrimitives.WriteUInt32LittleEndian(receipt.AsSpan(60), 16);
            BinaryPrimitives.WriteUInt32LittleEndian(receipt.AsSpan(64), 16);
            return receipt;
        }

        internal void Stop()
        {
            Child.Kill();
            Assert.True(Child.WaitForExit(5000));
        }

        public void Dispose()
        {
            _job.Dispose();
            Child?.Dispose();
            _event.Dispose();
        }
    }

    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(nint handle, uint milliseconds);
    [DllImport("kernel32.dll")] private static extern bool DuplicateHandle(nint source, nint handle, nint target,
        out nint duplicate, uint access, bool inherit, uint options);
}
