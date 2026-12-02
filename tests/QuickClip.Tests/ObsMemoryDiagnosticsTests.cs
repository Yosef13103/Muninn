using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using QuickClip.Recording;

namespace QuickClip.Tests;

[CollectionDefinition(nameof(ObsMemoryDiagnosticsTests), DisableParallelization = true)]
public sealed class ObsMemoryDiagnosticsCollection;

// The registry is process-wide, so these tests run serially and reset it around each case.
[Collection(nameof(ObsMemoryDiagnosticsTests))]
public sealed class ObsMemoryDiagnosticsTests : IDisposable
{
    public ObsMemoryDiagnosticsTests() => ObsHostMemoryDiagnostics.ResetForTests();
    public void Dispose() => ObsHostMemoryDiagnostics.ResetForTests();

    private sealed class FakeHost(int pid, long created, Func<ObsHostMemorySample> read) : IObsHostMemorySource
    {
        public int ProcessId => pid;
        public long CreatedFileTimeUtc => created;
        public int Reads { get; private set; }
        public ObsHostMemorySample SampleMemory() { Reads++; return read(); }
    }

    private static readonly long Created = new DateTime(2026, 11, 27, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc();

    [Fact]
    public void No_registered_host_yields_no_line_and_no_zero_reading()
    {
        Assert.Empty(ObsHostMemoryDiagnostics.TakeSamples());
    }

    [Fact]
    public void Identity_is_the_registrations_not_whatever_the_reading_claims()
    {
        var forged = ObsHostMemorySample.Running(10, 20, 30, 40) with { ProcessId = 999, Generation = 77, CreatedFileTimeUtc = 1 };
        var host = new FakeHost(4242, Created, () => forged);
        using var registration = ObsHostMemoryDiagnostics.Register(host);

        var sample = Assert.Single(ObsHostMemoryDiagnostics.TakeSamples());
        Assert.Equal(ObsHostMemoryState.Running, sample.State);
        Assert.Equal(4242, sample.ProcessId);
        Assert.Equal(Created, sample.CreatedFileTimeUtc);
        Assert.NotEqual(77, sample.Generation);
        Assert.Equal((10L, 20L, 30L, 40L), (sample.WorkingSetBytes!.Value, sample.PeakWorkingSetBytes!.Value,
            sample.PrivateBytes!.Value, sample.PeakCommitBytes!.Value));

        string line = sample.ToLogLine();
        Assert.StartsWith("obs-host-memory scope=child-process hostGeneration=", line, StringComparison.Ordinal);
        Assert.Contains(" hostPid=4242 hostCreatedUtc=2026-11-27T00:00:00.0000000Z state=running " +
            "hostWorkingSetBytes=10 hostPeakWorkingSetBytes=20 hostPrivateBytes=30 hostPeakCommitBytes=40", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Ended_session_is_reported_once_and_the_host_is_not_read_again()
    {
        var host = new FakeHost(11, Created, () => ObsHostMemorySample.Running(1, 2, 3, 4));
        var registration = ObsHostMemoryDiagnostics.Register(host);
        Assert.Single(ObsHostMemoryDiagnostics.TakeSamples());
        registration.Dispose();
        registration.Dispose(); // idempotent

        var ended = Assert.Single(ObsHostMemoryDiagnostics.TakeSamples());
        Assert.Equal(ObsHostMemoryState.Ended, ended.State);
        Assert.Equal(11, ended.ProcessId);
        Assert.Equal("session-ended", ended.Reason);
        Assert.Empty(ObsHostMemoryDiagnostics.TakeSamples());
        Assert.Equal(1, host.Reads);
    }

    [Fact]
    public void Stale_registration_cannot_remove_or_end_a_newer_host()
    {
        var first = ObsHostMemoryDiagnostics.Register(new FakeHost(1, Created, () => ObsHostMemorySample.Running(1, 1, 1, 1)));
        using var second = ObsHostMemoryDiagnostics.Register(new FakeHost(2, Created + 1, () => ObsHostMemorySample.Running(5, 5, 5, 5)));
        first.Dispose();

        var samples = ObsHostMemoryDiagnostics.TakeSamples();
        Assert.Equal(2, samples.Count);
        Assert.Equal((ObsHostMemoryState.Ended, 1, "superseded"), (samples[0].State, samples[0].ProcessId, samples[0].Reason));
        Assert.Equal((ObsHostMemoryState.Running, 2), (samples[1].State, samples[1].ProcessId));
        Assert.True(samples[1].Generation > samples[0].Generation);

        var next = Assert.Single(ObsHostMemoryDiagnostics.TakeSamples());
        Assert.Equal(2, next.ProcessId);
    }

    [Fact]
    public void Host_unregistered_during_the_read_reports_its_end_not_the_reading()
    {
        IDisposable? registration = null;
        var host = new FakeHost(7, Created, () =>
        {
            registration!.Dispose(); // the session ends while the sampler is inside the host read
            return ObsHostMemorySample.Running(9, 9, 9, 9);
        });
        registration = ObsHostMemoryDiagnostics.Register(host);

        var only = Assert.Single(ObsHostMemoryDiagnostics.TakeSamples());
        Assert.Equal(ObsHostMemoryState.Ended, only.State);
        Assert.Null(only.WorkingSetBytes);
        Assert.Empty(ObsHostMemoryDiagnostics.TakeSamples());
    }

    [Fact]
    public void Exited_and_unavailable_hosts_carry_no_measurement_fields()
    {
        using (ObsHostMemoryDiagnostics.Register(new FakeHost(3, Created, () => ObsHostMemorySample.Exited(-1073741510))))
        {
            var exited = Assert.Single(ObsHostMemoryDiagnostics.TakeSamples());
            string line = exited.ToLogLine();
            Assert.Contains(" state=exited hostExitCode=-1073741510", line, StringComparison.Ordinal);
            Assert.DoesNotContain("WorkingSetBytes", line, StringComparison.Ordinal);
            Assert.DoesNotContain("PrivateBytes", line, StringComparison.Ordinal);
            Assert.DoesNotContain("CommitBytes", line, StringComparison.Ordinal);
        }
        ObsHostMemoryDiagnostics.ResetForTests();

        using (ObsHostMemoryDiagnostics.Register(new FakeHost(4, Created, () => throw new Win32Exception(5))))
        {
            var failed = Assert.Single(ObsHostMemoryDiagnostics.TakeSamples());
            Assert.Equal((ObsHostMemoryState.Unavailable, "error", 4), (failed.State, failed.Reason, failed.ProcessId));
            string line = failed.ToLogLine();
            Assert.Contains(" state=unavailable reason=error", line, StringComparison.Ordinal);
            Assert.DoesNotContain("Bytes=", line, StringComparison.Ordinal);
        }

        Assert.Contains(" hostExitCode=unknown", (ObsHostMemorySample.Exited(null) with { ProcessId = 1 }).ToLogLine(), StringComparison.Ordinal);
        Assert.Contains(" hostCreatedUtc=unknown ", ObsHostMemorySample.Unavailable("identity").ToLogLine(), StringComparison.Ordinal);
    }

    [Fact]
    public void Reader_measures_the_exact_handle_and_refuses_a_mismatched_identity()
    {
        using var self = Process.GetCurrentProcess();
        SafeProcessHandle handle = self.SafeHandle;
        long created = ObsHostMemoryReader.CreationFileTimeUtc(handle);
        Assert.True(created > 0);

        var sample = ObsHostMemoryReader.Read(handle, created);
        Assert.Equal(ObsHostMemoryState.Running, sample.State);
        Assert.InRange(sample.WorkingSetBytes!.Value, 1, sample.PeakWorkingSetBytes!.Value);
        Assert.InRange(sample.PrivateBytes!.Value, 1, sample.PeakCommitBytes!.Value);

        var stale = ObsHostMemoryReader.Read(handle, created + 1);
        Assert.Equal((ObsHostMemoryState.Unavailable, "identity"), (stale.State, stale.Reason));
        Assert.Null(stale.WorkingSetBytes);
        Assert.Equal(ObsHostMemoryState.Unavailable, ObsHostMemoryReader.Read(handle, 0).State);
    }

    [Fact]
    public void Reader_reports_a_released_handle_as_unavailable()
    {
        var invalid = new SafeProcessHandle(IntPtr.Zero, ownsHandle: false);
        var sample = ObsHostMemoryReader.Read(invalid, Created);
        Assert.Equal((ObsHostMemoryState.Unavailable, "handle"), (sample.State, sample.Reason));
    }

    [Fact]
    public void App_and_host_lines_never_share_a_measurement_key()
    {
        var app = new ProcessMemorySample(100, 400, 200, 500, 30, 60, 5, 9000, 2);
        var ring = new CaptureEngine.ReplayMemoryStats { VideoPayloadBytes = 1 };
        var host = ObsHostMemorySample.Running(100, 400, 200, 500) with { ProcessId = 5, Generation = 1, CreatedFileTimeUtc = Created };

        var appKeys = Keys(app.ToLogLine(ring)).Union(Keys(app.ToLogLine(null))).ToHashSet(StringComparer.Ordinal);
        var hostKeys = Keys(host.ToLogLine()).ToHashSet(StringComparer.Ordinal);

        Assert.Empty(appKeys.Intersect(hostKeys));
        Assert.All(hostKeys.Where(k => k.EndsWith("Bytes", StringComparison.Ordinal)),
            k => Assert.StartsWith("host", k, StringComparison.Ordinal));
        Assert.DoesNotContain(appKeys, k => k.StartsWith("host", StringComparison.Ordinal));
    }

    [Fact]
    public void Rapid_replacement_between_ticks_reports_every_end_once_in_generation_order()
    {
        var a = ObsHostMemoryDiagnostics.Register(new FakeHost(1, Created, () => ObsHostMemorySample.Running(1, 1, 1, 1)));
        var b = ObsHostMemoryDiagnostics.Register(new FakeHost(2, Created + 1, () => ObsHostMemorySample.Running(2, 2, 2, 2)));
        var c = ObsHostMemoryDiagnostics.Register(new FakeHost(3, Created + 2, () => ObsHostMemorySample.Running(3, 3, 3, 3)));
        c.Dispose();
        a.Dispose(); // superseded: no second end
        b.Dispose();

        var samples = ObsHostMemoryDiagnostics.TakeSamples();
        Assert.Equal(new (int, string?)[] { (1, "superseded"), (2, "superseded"), (3, "session-ended") },
            samples.Select(s => (s.ProcessId, s.Reason)).ToArray());
        Assert.All(samples, s => Assert.Equal(ObsHostMemoryState.Ended, s.State));
        Assert.True(samples[0].Generation < samples[1].Generation && samples[1].Generation < samples[2].Generation);
        Assert.Equal(Created + 1, samples[1].CreatedFileTimeUtc);
        Assert.All(samples, s => Assert.Equal(0, s.DroppedEnds));
        Assert.Empty(ObsHostMemoryDiagnostics.TakeSamples());
    }

    [Fact]
    public void Ended_then_new_host_reports_the_end_before_the_new_reading()
    {
        ObsHostMemoryDiagnostics.Register(new FakeHost(1, Created, () => ObsHostMemorySample.Running(1, 1, 1, 1))).Dispose();
        using var next = ObsHostMemoryDiagnostics.Register(new FakeHost(2, Created + 1, () => ObsHostMemorySample.Running(2, 2, 2, 2)));

        var samples = ObsHostMemoryDiagnostics.TakeSamples();
        Assert.Equal(new[] { (ObsHostMemoryState.Ended, 1), (ObsHostMemoryState.Running, 2) },
            samples.Select(s => (s.State, s.ProcessId)).ToArray());
    }

    [Fact]
    public void Turnover_burst_is_bounded_and_counts_dropped_ends()
    {
        int total = ObsHostMemoryDiagnostics.MaxPendingEnds + 3;
        for (int pid = 1; pid <= total; pid++)
            ObsHostMemoryDiagnostics.Register(new FakeHost(pid, Created + pid, () => ObsHostMemorySample.Running(1, 1, 1, 1))).Dispose();

        var samples = ObsHostMemoryDiagnostics.TakeSamples();
        Assert.Equal(ObsHostMemoryDiagnostics.MaxPendingEnds, samples.Count);
        Assert.Equal(Enumerable.Range(4, ObsHostMemoryDiagnostics.MaxPendingEnds), samples.Select(s => s.ProcessId));
        Assert.Equal(3, samples[0].DroppedEnds);
        Assert.All(samples.Skip(1), s => Assert.Equal(0, s.DroppedEnds));
        Assert.Contains(" hostDroppedEnds=3", samples[0].ToLogLine(), StringComparison.Ordinal);
        Assert.DoesNotContain("hostDroppedEnds", samples[1].ToLogLine(), StringComparison.Ordinal);
        Assert.Empty(ObsHostMemoryDiagnostics.TakeSamples());
    }

    [Fact]
    public void Exited_host_is_reported_once_per_registration_then_its_end()
    {
        var host = new FakeHost(9, Created, () => ObsHostMemorySample.Exited(3));
        var registration = ObsHostMemoryDiagnostics.Register(host);

        var exited = Assert.Single(ObsHostMemoryDiagnostics.TakeSamples());
        Assert.Equal((ObsHostMemoryState.Exited, 3, 9), (exited.State, exited.ExitCode!.Value, exited.ProcessId));
        Assert.Empty(ObsHostMemoryDiagnostics.TakeSamples());
        Assert.Empty(ObsHostMemoryDiagnostics.TakeSamples());

        registration.Dispose();
        var ended = Assert.Single(ObsHostMemoryDiagnostics.TakeSamples());
        Assert.Equal((ObsHostMemoryState.Ended, 9), (ended.State, ended.ProcessId));
    }

    [Fact]
    public void Superseded_during_the_read_reports_the_end_not_the_stale_reading()
    {
        IDisposable? replacement = null;
        var first = new FakeHost(1, Created, () =>
        {
            replacement = ObsHostMemoryDiagnostics.Register(new FakeHost(2, Created + 1, () => ObsHostMemorySample.Running(2, 2, 2, 2)));
            return ObsHostMemorySample.Running(1, 1, 1, 1);
        });
        ObsHostMemoryDiagnostics.Register(first);

        var only = Assert.Single(ObsHostMemoryDiagnostics.TakeSamples());
        Assert.Equal((ObsHostMemoryState.Ended, 1, "superseded"), (only.State, only.ProcessId, only.Reason));
        Assert.Null(only.WorkingSetBytes);
        var next = Assert.Single(ObsHostMemoryDiagnostics.TakeSamples());
        Assert.Equal((ObsHostMemoryState.Running, 2), (next.State, next.ProcessId));
        replacement!.Dispose();
    }

    [Fact]
    public void Concurrent_sampling_and_turnover_never_loses_or_duplicates_an_end()
    {
        const int sessions = 200;
        var seen = new List<ObsHostMemorySample>();
        using var done = new ManualResetEventSlim();
        var sampler = Task.Run(() =>
        {
            while (!done.IsSet) seen.AddRange(ObsHostMemoryDiagnostics.TakeSamples());
        });
        for (int pid = 1; pid <= sessions; pid++)
        {
            var registration = ObsHostMemoryDiagnostics.Register(new FakeHost(pid, Created + pid, () => ObsHostMemorySample.Running(1, 1, 1, 1)));
            registration.Dispose();
            Thread.Yield(); // Let the concurrent sampler interleave; ends it cannot keep up with are counted as dropped.
        }
        done.Set();
        Assert.True(sampler.Wait(TimeSpan.FromSeconds(30)));
        seen.AddRange(ObsHostMemoryDiagnostics.TakeSamples());

        var ends = seen.Where(s => s.State == ObsHostMemoryState.Ended).ToList();
        int dropped = ends.Sum(s => s.DroppedEnds);
        Assert.Equal(sessions, ends.Count + dropped);
        Assert.Equal(ends.Count, ends.Select(s => s.Generation).Distinct().Count());
        Assert.True(ends.Zip(ends.Skip(1)).All(p => p.First.Generation < p.Second.Generation));
        Assert.All(ends, s => Assert.Equal("session-ended", s.Reason));
        // Every running reading belongs to a host that was current; none follows its own end.
        foreach (var running in seen.Where(s => s.State == ObsHostMemoryState.Running))
            Assert.DoesNotContain(seen.TakeWhile(s => !s.Equals(running)), s => s.State == ObsHostMemoryState.Ended && s.Generation == running.Generation);
    }

    [Fact]
    public void Reader_reports_a_test_owned_childs_actual_exit_code()
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add("/d");
        info.ArgumentList.Add("/c");
        info.ArgumentList.Add("exit 7");
        using var child = Process.Start(info)!;
        try
        {
            long created = ObsHostMemoryReader.CreationFileTimeUtc(child.SafeHandle);
            Assert.True(created > 0);
            Assert.True(child.WaitForExit(TimeSpan.FromSeconds(30)));

            var sample = ObsHostMemoryReader.Read(child.SafeHandle, created);
            Assert.Equal((ObsHostMemoryState.Exited, 7), (sample.State, sample.ExitCode!.Value));
            Assert.Null(sample.WorkingSetBytes);
            Assert.Null(sample.PrivateBytes);
        }
        finally
        {
            if (!child.HasExited) child.Kill();
        }
    }

    private static IEnumerable<string> Keys(string line) =>
        line.Split(' ').Where(t => t.Contains('=')).Select(t => t[..t.IndexOf('=')]);
}
