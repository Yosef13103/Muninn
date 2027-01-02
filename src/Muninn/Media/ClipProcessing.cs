namespace Muninn.Media;

// For the moment a file is swapped, open players and editors let go of it and it cannot be
// reopened. Once the swap settles they can open the replacement where they left off.
internal static class ClipProcessing
{
    /// <summary>A viewer that could not let go, typically because its edits would not save.</summary>
    internal sealed class StillOpenException() :
        Exception("This clip is still open. Save or close it, then convert it again.");

    /// <summary>The last claim on a path ended: the path claimed, and the file that took its place, if any.</summary>
    internal static event Action<string, string?>? Settled;

    private static readonly Dictionary<string, int> Claimed = new(StringComparer.OrdinalIgnoreCase);

    // Each subscriber completes once it no longer holds the file.
    internal static event Func<string, CancellationToken, Task>? Releasing;

    internal static bool IsClaimed(string path)
    {
        lock (Claimed) return Claimed.ContainsKey(path);
    }

    internal static async Task<Claim> ClaimAsync(string path, CancellationToken token)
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

    internal sealed class Claim(string path) : IDisposable
    {
        private int _disposed;
        internal string? Replacement { get; set; }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (Claimed)
            {
                if (--Claimed[path] > 0) return;
                Claimed.Remove(path);
            }
            Settled?.Invoke(path, Replacement);
        }
    }
}
