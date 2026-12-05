using System.Diagnostics;
using System.Runtime.InteropServices;
using QuickClip.Recording;
using QuickClip.Recording.Obs;

namespace QuickClip.Tests;

[Collection("media")]
public sealed class ObsNtTransportTests
{
    private const string Device = "FixtureDisplay";
    private const string Identity = "FixtureIdentity";
    private const string Refused = "Invalid OBS NT texture authorization.";

    public ObsNtTransportTests()
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
    }

    [Fact]
    public void Adapter_and_texture_descriptor_must_match_exactly()
    {
        Assert.True(qc_test_obs_nt_descriptor_v1() != 0);
    }

    [Fact]
    public void Capability_retains_handles_and_accepts_only_its_exact_source()
    {
        using var window = new MessageWindow();
        using var capability = CreateWithCurrentProcess(window.Owner);
        Assert.Equal(Refused, Start(capability, window.Owner with { Started = window.Owner.Started + 1 }));
        Assert.Equal(Refused, Start(capability, window.Owner with { ThreadId = window.Owner.ThreadId + 1 }));
        Assert.Equal(Refused, Start(capability, window.Owner, identity: Identity + "2"));
        Assert.Equal(Refused, Start(capability, window.Owner, width: 328));

        // The exact grant clears admission, then the deliberately invalid duration
        // stops startup before graph replacement or touching any capture devices.
        Assert.Equal("Replay duration must be between 1 and 300 seconds.", Start(capability, window.Owner));
        Assert.Equal(Refused, Start(capability, window.Owner));
    }

    [Fact]
    public void Wrong_process_stamp_or_pid_is_refused_during_creation()
    {
        using var window = new MessageWindow();
        using var self = Process.GetCurrentProcess();
        using var resource = new EventWaitHandle(false, EventResetMode.ManualReset);
        Assert.Null(Create(self, window.Owner, resource, stampDelta: 1));
        Assert.Null(Create(self, window.Owner, resource, pidDelta: 1));
        Assert.Null(Create(self, window.Owner with { Started = window.Owner.Started + 1 }, resource));
    }

    [Fact]
    public void Revocation_and_source_destruction_end_independent_capabilities()
    {
        using var window = new MessageWindow();
        using var revoked = CreateWithCurrentProcess(window.Owner);
        using var destroyed = CreateWithCurrentProcess(window.Owner);
        revoked.Revoke();
        revoked.Revoke();
        Assert.Equal(Refused, Start(revoked, window.Owner));
        window.Dispose();
        Assert.Equal(Refused, Start(destroyed, window.Owner));
    }

    [Fact]
    public void Producer_exit_ends_capability_while_exact_source_stays_live()
    {
        using var window = new MessageWindow();
        using var resource = new EventWaitHandle(false, EventResetMode.ManualReset);
        // The owned child blocks on redirected stdin. No display or physical input.
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        foreach (string arg in new[] { "/d", "/q", "/c", "set /p fixture=" })
            start.ArgumentList.Add(arg);
        using var child = Process.Start(start)!;
        try
        {
            using var capability = Create(child, window.Owner, resource);
            Assert.NotNull(capability);
            child.StandardInput.Close();
            Assert.True(child.WaitForExit(5000));
            Assert.Equal(Refused, Start(capability, window.Owner));
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill();
                child.WaitForExit(5000);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Broker_receipts_refresh_one_native_capability(bool replay)
    {
        using var window = new MessageWindow();
        var owner = window.Owner;
        Assert.True(Win32TargetProbe.Instance.TryGetWindow(owner.Handle.ToInt64(), out uint pid, out var incarnation));
        Assert.Equal(owner.ProcessId, pid);
        using var fixture = new ObsNtBrokerLeaseTests.ChildFixture(
            new ObsGameTarget(owner.Handle.ToInt64(), pid, owner.Started, incarnation));
        Assert.Throws<InvalidOperationException>(() => fixture.CreateLease(source: fixture.Child.SafeHandle));

        using var source = Process.GetCurrentProcess();
        using var lease = fixture.CreateLease(source: source.SafeHandle, tickCount: GetTickCount64);
        source.Dispose();
        Assert.NotEqual(0, lease.GrantProducerStop());
        Assert.True(lease.ConsumeCapability(fixture.Receipt(captured: GetTickCount64()), out var capability));
        Assert.NotNull(capability);
        Assert.Equal(Refused, Start(capability, owner with { ThreadId = owner.ThreadId + 1 },
            "display", 16, 16, "device"));

        ulong captured = GetTickCount64();
        byte[] second = fixture.Receipt(sequence: 2, captured: captured);
        Assert.True(lease.ConsumeCapability(second, out var refreshed));
        Assert.Same(capability, refreshed);
        Assert.True(capability.Refresh(captured));

        if (!replay)
        {
            Assert.Equal("Replay duration must be between 1 and 300 seconds.",
                Start(capability, owner, "display", 16, 16, "device"));
            return;
        }
        Assert.False(lease.ConsumeCapability(second, out var replayed));
        Assert.Null(replayed);
        Assert.Equal(Refused, Start(capability, owner, "display", 16, 16, "device"));
        Assert.False(capability.Refresh(GetTickCount64()));
    }

    [Fact]
    public void Native_freshness_expires_without_a_managed_poll()
    {
        using var window = new MessageWindow();
        using var self = Process.GetCurrentProcess();
        using var resource = new EventWaitHandle(false, EventResetMode.ManualReset);
        ulong captured = GetTickCount64();
        using var capability = Create(self, window.Owner, resource, captured: captured);
        Assert.NotNull(capability);
        Assert.True(SpinWait.SpinUntil(() => GetTickCount64() - captured > 2000, TimeSpan.FromSeconds(5)));
        Assert.False(capability.Refresh(GetTickCount64()));
        Assert.Equal(Refused, Start(capability, window.Owner));
    }

    [Fact]
    public void Replay_generation_fence_rejects_stale_and_late_packets()
    {
        Assert.True(CaptureEngine.TestGameVideoInvalidation(CaptureEngine.MonitorBackend.GameWindowGraphics, stall: false));
    }

    private static CaptureEngine.ObsNtCapability CreateWithCurrentProcess(WindowOwner window)
    {
        using var self = Process.GetCurrentProcess();
        // Stand-in kernel handle for ownership tests only. No texture open occurs.
        using var resource = new EventWaitHandle(false, EventResetMode.ManualReset);
        var capability = Create(self, window, resource);
        Assert.NotNull(capability);
        return capability;
    }

    private static CaptureEngine.ObsNtCapability? Create(Process producer, WindowOwner window,
        EventWaitHandle resource, int stampDelta = 0, uint pidDelta = 0, ulong? captured = null)
    {
        using var source = Process.GetCurrentProcess();
        using var revoked = new EventWaitHandle(false, EventResetMode.ManualReset);
        return CaptureEngine.ObsNtCapability.TryCreate(producer.SafeHandle, (uint)producer.Id + pidDelta,
            (ulong)(producer.StartTime.ToFileTimeUtc() + stampDelta), source.SafeHandle, window,
            resource.SafeWaitHandle, revoked.SafeWaitHandle, Device, Identity, 17, -4, 320, 180,
            captured ?? GetTickCount64());
    }

    private static string? Start(CaptureEngine.ObsNtCapability capability, WindowOwner owner,
        string identity = Identity, int width = 320, int height = 180, string device = Device) =>
        CaptureEngine.StartWithStatus(device, "16:9", 30, width, height, "h264_nvenc", 6000, 160, 0,
            false, false, false, [], false, null, new() { Backend = CaptureEngine.MonitorBackend.ObsGame },
            identity, owner, null, obsNt: capability).Error;

    private sealed class MessageWindow : IDisposable
    {
        private IntPtr _handle = CreateWindowExW(0, "STATIC", null, 0, 0, 0, 0, 0,
            new IntPtr(-3), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

        public WindowOwner Owner { get; }

        public MessageWindow()
        {
            Assert.NotEqual(IntPtr.Zero, _handle);
            uint thread = GetWindowThreadProcessId(_handle, out uint pid);
            using var self = Process.GetCurrentProcess();
            Owner = new(_handle, thread, pid, self.StartTime.ToFileTimeUtc());
        }

        public void Dispose()
        {
            if (_handle == IntPtr.Zero) return;
            Assert.True(DestroyWindow(_handle));
            _handle = IntPtr.Zero;
        }
    }

    [DllImport("QuickClipCapture.dll", ExactSpelling = true)]
    private static extern int qc_test_obs_nt_descriptor_v1();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern ulong GetTickCount64();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string? windowName,
        uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
