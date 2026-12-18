using System.Collections;
using System.Globalization;

namespace QuickClip.Library;

/// <summary>Read-only, best-effort backing-media check for a recording destination.</summary>
internal static class RecordingDestinationMedia
{
    private const int HardDisk = 3;
    private const int SolidState = 4;
    private const int StorageSpaces = 16;
    private static int _probing;

    // Call from destination/settings UI and use the response only for the same
    // destination. Provider timeouts, access denials and ambiguity omit the warning.
    internal static async Task<bool> IsConfirmedHddAsync(string directory, CancellationToken token) =>
        await ClassifyAsync(directory, token).ConfigureAwait(false) == BackingMedia.Hdd;

    internal static bool AllBackingMediaAreHdd(IEnumerable<int?> mediaTypes) => Classify(mediaTypes) == BackingMedia.Hdd;

    /// <summary>Backing media of the destination's volume, discovered from the storage stack and
    /// never from the drive letter. Unknown unless every backing disk is positively identified.</summary>
    internal enum BackingMedia { Unknown, Ssd, Hdd }

    internal static BackingMedia Classify(IEnumerable<int?>? mediaTypes)
    {
        if (mediaTypes == null) return BackingMedia.Unknown;
        var result = BackingMedia.Unknown;
        foreach (int? type in mediaTypes)
        {
            var media = type switch
            {
                HardDisk => BackingMedia.Hdd,
                SolidState => BackingMedia.Ssd,
                _ => BackingMedia.Unknown
            };
            if (media == BackingMedia.Unknown || result != BackingMedia.Unknown && result != media)
                return BackingMedia.Unknown;
            result = media;
        }
        return result;
    }

    /// <summary>Same bounded, single-flight, fail-closed probe as the HDD check. A timeout, denial,
    /// ambiguity or concurrent probe is <see cref="BackingMedia.Unknown"/>, which callers treat as
    /// "do not stage / do not archive away from the gallery".</summary>
    internal static async Task<BackingMedia> ClassifyAsync(string directory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows() || Interlocked.CompareExchange(ref _probing, 1, 0) != 0)
            return BackingMedia.Unknown;
        var probe = Task.Run(() =>
        {
            try { return Classify(ProbeMediaTypes(directory)); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return BackingMedia.Unknown; }
            finally { Volatile.Write(ref _probing, 0); }
        });
        try { return await probe.WaitAsync(TimeSpan.FromSeconds(2), token).ConfigureAwait(false); }
        catch (TimeoutException) { return BackingMedia.Unknown; }
    }

    private static int?[]? ProbeMediaTypes(string directory)
    {
        if (VolumeGuidPath(directory) is not { } volumePath ||
            Type.GetTypeFromProgID("WbemScripting.SWbemLocator") is not { } locatorType)
            return null;
        dynamic locator = Activator.CreateInstance(locatorType)!;
        dynamic storage = locator.ConnectServer(".", @"root\Microsoft\Windows\Storage");
        object? volume = ReadObjects((object)storage.InstancesOf("MSFT_Volume"))
            .Where(item => string.Equals((Property(item, "Path") as string)?.TrimEnd('\\'), volumePath,
                StringComparison.OrdinalIgnoreCase) && Number(item, "DriveType") == (int)DriveType.Fixed)
            .SingleOrDefault();
        if (volume == null) return null;
        object? partition = Related(volume, "MSFT_PartitionToVolume", "MSFT_Partition").SingleOrDefault();
        if (partition == null) return null;
        object? disk = Related(partition, "MSFT_DiskToPartition", "MSFT_Disk").SingleOrDefault();
        if (disk == null) return null;

        int? bus = Number(disk, "BusType");
        IEnumerable<object> members;
        if (bus == StorageSpaces)
        {
            object? virtualDisk = Related(disk, "MSFT_VirtualDiskToDisk", "MSFT_VirtualDisk").SingleOrDefault();
            if (virtualDisk == null || Number(virtualDisk, "HealthStatus") != 0) return null;
            members = Related(virtualDisk, "MSFT_VirtualDiskToPhysicalDisk", "MSFT_PhysicalDisk");
        }
        else
        {
            // Match a direct ATA/SAS/SATA disk by its reported stable ID and format.
            // NVMe also reports direct storage.
            // RAID controllers and virtual/remote disk types cannot establish backing here.
            string? id = Property(disk, "UniqueId") as string;
            int? format = Number(disk, "UniqueIdFormat");
            if (bus is not (3 or 10 or 11 or 17) || string.IsNullOrWhiteSpace(id) || format is null or 0) return null;
            object? physical = ReadObjects((object)storage.InstancesOf("MSFT_PhysicalDisk"))
                .Where(item => Number(item, "BusType") == bus && Number(item, "UniqueIdFormat") == format &&
                    string.Equals(Property(item, "UniqueId") as string, id, StringComparison.OrdinalIgnoreCase))
                .SingleOrDefault();
            if (physical == null) return null;
            members = [physical];
        }
        int?[] types = members.Select(member => Number(member, "MediaType")).ToArray();
        // The volume must still be the one measured; a remount in between is "unknown".
        return string.Equals(VolumeGuidPath(directory), volumePath, StringComparison.OrdinalIgnoreCase) ? types : null;
    }

    internal static string? VolumeGuidPath(string directory)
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
