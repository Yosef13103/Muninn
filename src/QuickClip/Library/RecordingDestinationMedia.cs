using System.Collections;
using System.Globalization;

namespace QuickClip.Library;

/// <summary>Read-only, best-effort backing-media check for a recording destination.</summary>
internal static class RecordingDestinationMedia
{
    private const int HardDisk = 3;
    private const int StorageSpaces = 16;
    private static int _probing;

    // Call from destination/settings UI and use the response only for the same
    // destination. Provider timeouts, access denials and ambiguity omit the warning.
    internal static async Task<bool> IsConfirmedHddAsync(string directory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows() || Interlocked.CompareExchange(ref _probing, 1, 0) != 0)
            return false;
        var probe = Task.Run(() =>
        {
            try { return Probe(directory); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
            finally { Volatile.Write(ref _probing, 0); }
        });
        try { return await probe.WaitAsync(TimeSpan.FromSeconds(2), token).ConfigureAwait(false); }
        catch (TimeoutException) { return false; }
    }

    internal static bool AllBackingMediaAreHdd(IEnumerable<int?> mediaTypes)
    {
        using var members = mediaTypes.GetEnumerator();
        if (!members.MoveNext()) return false;
        do
        {
            if (members.Current != HardDisk) return false;
        }
        while (members.MoveNext());
        return true;
    }

    private static bool Probe(string directory)
    {
        if (VolumeGuidPath(directory) is not { } volumePath ||
            Type.GetTypeFromProgID("WbemScripting.SWbemLocator") is not { } locatorType)
            return false;
        dynamic locator = Activator.CreateInstance(locatorType)!;
        dynamic storage = locator.ConnectServer(".", @"root\Microsoft\Windows\Storage");
        object? volume = ReadObjects((object)storage.InstancesOf("MSFT_Volume"))
            .Where(item => string.Equals((Property(item, "Path") as string)?.TrimEnd('\\'), volumePath,
                StringComparison.OrdinalIgnoreCase) && Number(item, "DriveType") == (int)DriveType.Fixed)
            .SingleOrDefault();
        if (volume == null) return false;
        object? partition = Related(volume, "MSFT_PartitionToVolume", "MSFT_Partition").SingleOrDefault();
        if (partition == null) return false;
        object? disk = Related(partition, "MSFT_DiskToPartition", "MSFT_Disk").SingleOrDefault();
        if (disk == null) return false;

        int? bus = Number(disk, "BusType");
        IEnumerable<object> members;
        if (bus == StorageSpaces)
        {
            object? virtualDisk = Related(disk, "MSFT_VirtualDiskToDisk", "MSFT_VirtualDisk").SingleOrDefault();
            if (virtualDisk == null || Number(virtualDisk, "HealthStatus") != 0) return false;
            members = Related(virtualDisk, "MSFT_VirtualDiskToPhysicalDisk", "MSFT_PhysicalDisk");
        }
        else
        {
            // Match a direct ATA/SAS/SATA disk by its reported stable ID and format.
            // RAID controllers and virtual/remote disk types cannot establish backing here.
            string? id = Property(disk, "UniqueId") as string;
            int? format = Number(disk, "UniqueIdFormat");
            if (bus is not (3 or 10 or 11) || string.IsNullOrWhiteSpace(id) || format is null or 0) return false;
            object? physical = ReadObjects((object)storage.InstancesOf("MSFT_PhysicalDisk"))
                .Where(item => Number(item, "BusType") == bus && Number(item, "UniqueIdFormat") == format &&
                    string.Equals(Property(item, "UniqueId") as string, id, StringComparison.OrdinalIgnoreCase))
                .SingleOrDefault();
            if (physical == null) return false;
            members = [physical];
        }
        return AllBackingMediaAreHdd(members.Select(member => Number(member, "MediaType"))) &&
            string.Equals(VolumeGuidPath(directory), volumePath, StringComparison.OrdinalIgnoreCase);
    }

    private static string? VolumeGuidPath(string directory)
    {
        if (!Path.IsPathFullyQualified(directory) || Gallery.ClipLibrary.IsMomentsPath(directory)) return null;
        using var handle = LibraryFiles.OpenSafeDirectory(Path.GetFullPath(directory));
        string path = LibraryFiles.StablePath(handle);
        const string prefix = @"\\?\Volume{";
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        int end = path.IndexOf('}', prefix.Length);
        return end > prefix.Length && Guid.TryParse(path.AsSpan(prefix.Length, end - prefix.Length), out _)
            ? path[..(end + 1)] : null;
    }

    private static IEnumerable<object> ReadObjects(object values) => ((IEnumerable)values).Cast<object>();

    private static IEnumerable<object> Related(dynamic item, string association, string resultClass) =>
        ReadObjects(item.Associators_(association, resultClass));

    private static object? Property(dynamic item, string name) => item.Properties_.Item(name).Value;

    private static int? Number(object item, string name) => Property(item, name) is { } value
        ? Convert.ToInt32(value, CultureInfo.InvariantCulture) : null;
}
