namespace MuninnE2E;

// A failed observation is terminal even when another observer later succeeds.
internal sealed class OwnedWindowCaptureAdapterLifetime(
    CancellationToken cancellation, TimeProvider clock, TimeSpan maximumAge)
{
    private readonly long startedAt = clock.GetTimestamp();
    private int state; // fresh, running, revoked

    internal void Begin()
    {
        if (Interlocked.CompareExchange(ref state, 1, 0) != 0)
            throw new InvalidOperationException("Owned capture adapter is one-shot.");
        RequireCurrent(static () => { });
    }

    internal void RequireCurrent(Action verify)
    {
        try
        {
            CheckCurrent();
            verify();
            CheckCurrent();
        }
        catch
        {
            Revoke();
            throw;
        }
    }

    internal void Revoke() => Interlocked.Exchange(ref state, 2);

    private void CheckCurrent()
    {
        cancellation.ThrowIfCancellationRequested();
        if (Volatile.Read(ref state) != 1)
            throw new InvalidOperationException("Owned capture adapter is inactive.");
        if (clock.GetElapsedTime(startedAt) >= maximumAge)
            throw new TimeoutException("Owned capture adapter deadline expired.");
    }

    internal static int SelfTest() => OwnedWindowCaptureAdapterTests.Run();
}
