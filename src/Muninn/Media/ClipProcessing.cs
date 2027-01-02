namespace Muninn.Media;

// A file being replaced comes first: open players and editors let go of it, and it cannot
// be reopened until the work settles. Everything else stays usable.
internal static class ClipProcessing
{
    /// <summary>A viewer that could not let go, typically because its edits would not save.</summary>
    internal sealed class StillOpenException() :
        Exception("This clip is still open. Save or close it, then convert it again.");

    private static readonly Dictionary<string, int> Claimed = new(StringComparer.OrdinalIgnoreCase);

    // Each subscriber completes once it no longer holds the file.
    internal static event Func<string, CancellationToken, Task>? Releasing;

    internal static bool IsClaimed(string path)
    {
        lock (Claimed) return Claimed.ContainsKey(path);
    }

    internal static async Task<IDisposable> ClaimAsync(string path, CancellationToken token)
    {
        lock (Claimed) Claimed[path] = Claimed.GetValueOrDefault(path) + 1;
        var claim = new Claim(path);
        try
        {
            foreach (Func<string, CancellationToken, Task> release in Releasing?.GetInvocationList() ?? [])
                await release(path, token).ConfigureAwait(false);
            return claim;
        }
        catch { claim.Dispose(); throw; }
    }

    private sealed class Claim(string path) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (Claimed)
                if (--Claimed[path] == 0) Claimed.Remove(path);
        }
    }
}
