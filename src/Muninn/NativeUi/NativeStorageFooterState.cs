using Muninn.Library;

namespace Muninn.NativeUi;

/// <summary>Everything the Capacity card shows for one snapshot. Applied to the controls in one step.</summary>
internal sealed record StorageFooterView(string Clips, string Free, (double Clips, double Other, double Free) Split,
    string Legend, string BarTip, bool LowSpace, bool Stale);

/// <summary>
/// Keeps the Capacity card steady between measurements. The measurement cache returns nothing while a refresh
/// is running or after it fails, which used to flash "measuring" or "Capacity unavailable". This holds the
/// last valid reading for the same folder and volume and replaces it only with a newer valid one. A genuine
/// failure keeps the reading but marks it stale. A different folder or volume never inherits an old reading.
/// </summary>
internal sealed class StorageFooterState
{
    private string? destination;
    private ShellVolumeCapacity? volume;
    private ShellClipMeasurement? clips;
    private DateTimeOffset? measuredAt;

    internal StorageFooterView Next(ShellStorageValue? value, string folder, bool refreshing)
    {
        if (!string.Equals(destination, folder, StringComparison.OrdinalIgnoreCase))
        {
            destination = folder;
            volume = null; clips = null; measuredAt = null;
        }
        bool fresh = false;
        if (value?.Volume is { } now)
        {
            // Clip totals belong to the volume they were measured on.
            if (volume != null && volume.Identity != now.Identity) clips = null;
            volume = now; fresh = true;
            if (value.Clips != null) clips = value.Clips;
            measuredAt = value.MeasuredAt;
        }
        // No volume in this snapshot is either a refresh in flight or a real failure; only a real failure is stale.
        bool stale = volume != null && !fresh && !refreshing;
        // Clips are missing while the index is not ready or a mutation holds it. They stay as last measured.
        stale |= fresh && value?.Clips == null && clips != null && !refreshing;
        var shown = new ShellStorageValue(volume, clips, measuredAt ?? DateTimeOffset.UtcNow);
        return Render(shown, folder, hasReading: volume != null || clips != null, measuring: refreshing, stale);
    }

    private static StorageFooterView Render(ShellStorageValue value, string folder, bool hasReading, bool measuring, bool stale)
    {
        var clipsText = value.Clips?.LogicalBytes is long bytes
            ? "Clips · " + (value.Clips.Partial ? "at least " : "") + NativeWindow.Bytes(bytes) + " · " + value.Clips.Files.ToString("N0") + " files"
            : "Clips · " + (measuring ? "measuring" : "unavailable");
        var free = value.Volume == null
            ? "Free space · " + (measuring ? "measuring" : "unavailable")
            : $"{NativeWindow.Bytes(value.Volume.FreeBytes)} free · {value.Volume.FreeFraction:P0}";
        var split = NativeWindow.StorageSplit(hasReading ? value : null);
        string legend = value.PublicAllocationEstimate is long ? "Clips / Other / Free"
            : value.Volume != null ? "Used / Free" : measuring ? "Measuring capacity" : "Capacity unavailable";
        string tip = value.PublicAllocationEstimate is long
            ? "Public clips / Other used (including retained/internal) / Free · estimated allocation" : legend;
        if (stale)
        {
            legend += " · stale";
            tip += $" · last measured {value.MeasuredAt.ToLocalTime():t}; the latest measurement failed";
        }
        return new(clipsText, free, split, legend, tip, value.Volume?.FreeFraction < .05, stale);
    }
}
