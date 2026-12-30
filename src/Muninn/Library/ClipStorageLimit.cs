using System.Collections.Immutable;

namespace Muninn.Library;

// Applied only to new replay saves. Existing media and durable archive jobs are never evicted.
internal readonly record struct ClipStorageLimit(int Gigabytes, int WarningPercent)
{
    internal long Bytes => Gigabytes * 1_000_000_000L;
    internal long WarnAt => Bytes / 100 * (100 - WarningPercent);

    // The save gate serializes publication. Use the actual mux size and a fresh metadata
    // inventory, not the footer cache (which can be stale or truncated), before committing.
    internal long CheckSave(string root, ImmutableArray<string> exclusions, long incoming, long pending,
        CancellationToken cancellation, Func<long>? refreshPending = null)
    {
        long remaining;
        void Count(long size)
        {
            if (size < 0 || size > remaining)
                throw new IOException("This clip would exceed the storage limit. Free space or raise the limit in Storage & library.");
            remaining -= size;
        }
        void Visit(string path, int depth)
        {
            cancellation.ThrowIfCancellationRequested();
            if (depth > 64) throw new IOException("The clips folder is too deeply nested to verify the storage limit.");
            using var pin = LibraryFiles.OpenSafeDirectory(path);
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                cancellation.ThrowIfCancellationRequested();
                if ((entry.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;
                if (entry is DirectoryInfo directory)
                {
                    if (!LibraryFiles.IsExcluded(root, directory.FullName, exclusions)) Visit(directory.FullName, depth + 1);
                }
                else if (entry is FileInfo file && LibraryFiles.EligibleFile(file.FullName)) Count(file.Length);
            }
        }
        // A placement can move bytes from the pending snapshot into this inventory.
        // Only a warning or refusal needs a rescan. The serialized save gate keeps
        // the set finite and each retry must observe strictly fewer pending bytes.
        while (true)
        {
            remaining = Bytes;
            Count(incoming);
            Visit(root, 0);
            if (pending <= 0 || pending < remaining - (Bytes - WarnAt) || refreshPending == null) break;
            cancellation.ThrowIfCancellationRequested();
            long current = refreshPending();
            if (current >= pending) break;
            pending = current;
        }
        Count(pending);
        return Bytes - remaining;
    }
}
