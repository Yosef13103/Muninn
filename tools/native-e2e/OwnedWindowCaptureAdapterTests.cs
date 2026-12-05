using System.IO;

namespace MuninnE2E;

internal static class OwnedWindowCaptureAdapterTests
{
    internal static int Run()
    {
        static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException($"Expected {typeof(T).Name}.");
        }

        var clock = new ManualClock();
        var maximumAge = TimeSpan.FromSeconds(45);
        OwnedWindowCaptureAdapterLifetime Create(CancellationToken token = default) =>
            new(token, clock, maximumAge);

        var lifetime = Create();
        int observations = 0;
        void Observe() => observations++;
        Reject<InvalidOperationException>(() => lifetime.RequireCurrent(Observe));
        Reject<InvalidOperationException>(lifetime.Begin);

        lifetime = Create();
        lifetime.Begin();
        Reject<InvalidOperationException>(lifetime.Begin);
        lifetime.RequireCurrent(Observe);
        Reject<IOException>(() => lifetime.RequireCurrent(() => throw new IOException("Isolation lost.")));
        Reject<InvalidOperationException>(() => lifetime.RequireCurrent(Observe));
        Reject<InvalidOperationException>(lifetime.Begin);

        lifetime = Create();
        lifetime.Begin();
        Reject<InvalidOperationException>(() => lifetime.RequireCurrent(lifetime.Revoke));
        Reject<InvalidOperationException>(() => lifetime.RequireCurrent(Observe));

        using var cancellation = new CancellationTokenSource();
        lifetime = Create(cancellation.Token);
        lifetime.Begin();
        Reject<OperationCanceledException>(() => lifetime.RequireCurrent(cancellation.Cancel));
        Reject<OperationCanceledException>(() => lifetime.RequireCurrent(Observe));
        Reject<InvalidOperationException>(lifetime.Begin);

        lifetime = Create(cancellation.Token);
        Reject<OperationCanceledException>(lifetime.Begin);
        Reject<InvalidOperationException>(lifetime.Begin);
        if (observations != 1) throw new InvalidOperationException("Inactive verifier was called.");

        lifetime = Create();
        lifetime.Begin();
        clock.Advance(maximumAge - TimeSpan.FromTicks(1));
        lifetime.RequireCurrent(Observe);
        Reject<TimeoutException>(() => lifetime.RequireCurrent(() => clock.Advance(TimeSpan.FromTicks(1))));
        Reject<InvalidOperationException>(() => lifetime.RequireCurrent(Observe));

        lifetime = Create();
        lifetime.Begin();
        clock.Advance(maximumAge);
        Reject<TimeoutException>(() => lifetime.RequireCurrent(Observe));
        if (observations != 2) throw new InvalidOperationException("Expired verifier was called.");
        Console.WriteLine("Owned window capture adapter lifetime tests passed.");
        return 0;
    }

    private sealed class ManualClock : TimeProvider
    {
        private long timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => timestamp;
        internal void Advance(TimeSpan amount) => timestamp += amount.Ticks;
    }

#if OWNED_WINDOW_CAPTURE_ADAPTER
    internal static async Task<int> RunAdmissionAsync()
    {
        var broker = new RejectedBroker();
        try
        {
            await OwnedWindowCaptureAdapter.RunAsync(broker);
            throw new Exception("Rejected broker reached capture.");
        }
        catch (IOException ex) when (ex.Message == RejectedBroker.Refusal) { }
        if (broker.Verifications != 1 || !broker.Disposed)
            throw new InvalidOperationException("Broker refusal did not drain adapter ownership.");
        try
        {
            await OwnedWindowCaptureAdapter.RunAsync(broker);
            throw new Exception("Rejected adapter admitted a retry.");
        }
        catch (InvalidOperationException ex) when (ex.Message == "Owned capture requires a fresh host process.") { }
        Console.WriteLine("Owned window capture broker refusal test passed.");
        return 0;
    }

    private sealed class RejectedBroker : OwnedWindowCaptureAdapterBroker
    {
        internal const string Refusal = "No authenticated isolation lease.";
        internal int Verifications { get; private set; }
        internal bool Disposed { get; private set; }
        public override CancellationToken Revoked => default;
        public override int SessionId => throw new Exception("Unexpected session access.");
        public override string WindowStation => throw new Exception("Unexpected station access.");
        public override string Desktop => throw new Exception("Unexpected desktop access.");
        public override string DisplayIdentity => throw new Exception("Unexpected display access.");
        public override string SourceExecutable => throw new Exception("Unexpected source access.");
        public override string SourceSha256 => throw new Exception("Unexpected source hash access.");
        public override void RequireCurrent()
        {
            Verifications++;
            throw new IOException(Refusal);
        }
        public override Task<(System.Diagnostics.Process Child, nint Window)> LaunchSourceAsync(
            int sourceCode, CancellationToken cancellation) => throw new Exception("Unexpected source launch.");
        public override ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
#endif
}
