namespace QuickClip.Media;

/// <summary>
/// Session-local small LRU of completed ordinary-file waveform envelopes.
/// The caller must resolve the current library binding and hold verified
/// reads for the exact MediaSource before lookup or publication. Never caches
/// handles, decoder contexts, shared manifests, errors or in-flight requests.
/// </summary>
internal sealed class VerifiedWaveformCache
{
    internal const int Capacity = 24;
    internal const int MaxBins = 768;
    private readonly object _gate = new();
    private readonly Dictionary<(MediaSource Source, int Index), LinkedListNode<Entry>> _entries = new();
    private readonly LinkedList<Entry> _lru = new();
    private sealed record Entry((MediaSource Source, int Index) Key, float[] Peaks);

    internal float[]? Get(MediaSource source, int index)
    {
        if (source.Stamp.Identity == null) return null;
        lock (_gate)
        {
            if (!_entries.TryGetValue((source, index), out var node)) return null;
            _lru.Remove(node);
            _lru.AddFirst(node);
            return (float[])node.Value.Peaks.Clone();
        }
    }

    internal void Put(MediaSource source, int index, float[] peaks)
    {
        if (source.Stamp.Identity == null || peaks.Length is < 1 or > MaxBins) return;
        lock (_gate)
        {
            var key = (source, index);
            if (_entries.Remove(key, out var old)) _lru.Remove(old);
            _entries[key] = _lru.AddFirst(new Entry(key, (float[])peaks.Clone()));
            if (_entries.Count > Capacity)
            {
                var victim = _lru.Last!;
                _entries.Remove(victim.Value.Key);
                _lru.RemoveLast();
            }
        }
    }

    internal int Count { get { lock (_gate) return _entries.Count; } }
}
