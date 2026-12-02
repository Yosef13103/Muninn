using System.IO;
using System.Windows;
using QuickClip.Shell;

namespace QuickClip.NativeUi;

/// <summary>Live feedback the Notifications page may request. Every member does nothing unless
/// the recorder host is admitted.</summary>
internal interface IFeedbackPreview
{
    bool Available { get; }
    void ConfiguredSave();
    void CompactBanner();
    void SavedBanner();
    void SavedImage();
    void EventBanner(BannerKind kind);
    string RecordingIcons(bool warning);
    string IconStatus { get; }
    Task<bool> AuditionAsync(string? endpointId, int volume, string? customPath);
}

internal enum FeedbackDeviceKind { Display, AudioOutput }

internal sealed record CatalogDevice(string Id, string Name, ClipNotificationOverlay.Display? Display = null);

/// <summary>Names of connected devices. Listing never opens a stream, a camera or a capture.</summary>
internal interface IDeviceCatalog
{
    bool Available { get; }
    Task<IReadOnlyList<CatalogDevice>> ListAsync(FeedbackDeviceKind kind, CancellationToken cancellationToken);
}

/// <summary>Everything on the page that reaches outside it.</summary>
internal interface IFeedbackHost
{
    IFeedbackPreview Preview { get; }
    IDeviceCatalog Devices { get; }
    bool AssetsAdmitted(FrameworkElement page);
    string? PickFile(FrameworkElement page, string title, string filter);
}

internal sealed class LiveFeedbackHost : IFeedbackHost, IFeedbackPreview, IDeviceCatalog
{
    public IFeedbackPreview Preview => this;
    public IDeviceCatalog Devices => this;
    public bool Available => NativeWindow.LiveRecorderAllowed;

    public bool AssetsAdmitted(FrameworkElement page) => Available && page.IsLoaded && page.IsVisible;

    public string? PickFile(FrameworkElement page, string title, string filter)
    {
        if (!Available) return null;
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = filter, CheckFileExists = true, Title = title };
        return dialog.ShowDialog(Window.GetWindow(page)) == true ? dialog.FileName : null;
    }

    public void ConfiguredSave() { if (Available) App.Host!.TestClipOverlay(); }
    public void CompactBanner() { if (Available) App.Host!.TestClipOverlay(banner: true); }
    public void SavedBanner() { if (Available) App.Host!.TestClipOverlay(savedBanner: true); }
    public void SavedImage() { if (Available) App.Host!.TestClipOverlay(image: true); }
    public void EventBanner(BannerKind kind) { if (Available) App.Host!.TestEventBanner(kind); }

    public string RecordingIcons(bool warning) => Available ? App.Host!.PreviewRecordingIndicator(warning) : IconStatus;

    public string IconStatus => Available ? App.Host!.RecordingIndicatorStatus : "Actual recording HUD unavailable in protected preview.";

    public async Task<bool> AuditionAsync(string? endpointId, int volume, string? customPath) =>
        Available && await ClipSound.PlayAsync(endpointId, volume, customPath);

    public async Task<IReadOnlyList<CatalogDevice>> ListAsync(FeedbackDeviceKind kind, CancellationToken cancellationToken)
    {
        if (!Available) return [];
        return await Task.Run<IReadOnlyList<CatalogDevice>>(() => kind == FeedbackDeviceKind.Display
            ? ClipNotificationOverlay.Displays().Select(d => new CatalogDevice(d.Device, d.Label, d)).ToArray()
            : ClipSoundOutput.Devices().Select(d => new CatalogDevice(d.Id, d.Name)).ToArray(), cancellationToken);
    }
}

/// <summary>Plain wording for the saved image and its rejection.</summary>
internal static class FeedbackAssets
{
    internal static string FormatOf(string? path) => string.IsNullOrWhiteSpace(path) ? "GIF"
        : Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "JPEG", ".png" => "PNG", ".gif" => "GIF", ".webp" => "WebP", ".webm" => "WebM",
            _ => "Unsupported",
        };

    /// <summary>What the decoded frames are. Dimensions are the decoded, bounded ones.</summary>
    internal static string Describe(ClipOverlayImage.Asset asset, string? path)
    {
        var first = asset.First;
        string size = $"{FormatOf(path)} · decoded at {first.PixelWidth} × {first.PixelHeight}";
        if (asset.Frames.Length < 2) return size + " · still image";
        double seconds = asset.Frames.Sum(frame => frame.Delay.TotalSeconds);
        return size + $" · {asset.Frames.Length} frames · {seconds:0.##} s per loop";
    }

    internal static double? AnimationSeconds(ClipOverlayImage.Asset asset) => asset.Frames.Length > 1
        ? Math.Clamp(asset.Frames.Sum(frame => frame.Delay.TotalSeconds), ClipOverlayOptions.MinSeconds, ClipOverlayOptions.MaxSeconds)
        : null;

    /// <summary>Why a file that was just chosen could not be used. Reads only its name and length.</summary>
    internal static string RejectionReason(string path, bool sound)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) return "The file is no longer there.";
            if (file.Length > ClipOverlayImage.MaxBytes)
                return $"{file.Length / 1048576d:0.#} MiB is over the 16 MiB limit.";
            if (file.Length == 0) return "The file is empty.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "The file could not be read.";
        }
        return sound
            ? "It could not be decoded as WAV, MP3, FLAC, OGG, OPUS, M4A, AAC or AIFF audio."
            : "It could not be decoded within the limits: PNG, JPEG, GIF up to 120 frames, single-frame WebP or transparent WebM.";
    }
}
