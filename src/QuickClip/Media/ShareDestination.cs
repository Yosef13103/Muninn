namespace QuickClip.Media;

// Numeric profile values persist on disk. Existing Discord entries now copy the file.
internal enum ShareDestination { Local = 0, Clipboard = 1, X = 2, TikTok = 3, Instagram = 4, YouTube = 5, Shorts = 6, Phone = 7 }

internal enum ShareFraming { Original, CenterCrop, FitPad }

internal static class ShareDestinations
{
    // Conservative public-account preparation limits, not account entitlement
    // detection. The actual browser composer remains the final authority.
    internal sealed record Rule(double MaxMB, double MaxDuration, int MaxLong, int MaxShort, double MaxFps,
        int MinDimension, double MaxRatio, string Url);
    internal static Rule? Get(ShareDestination value) => value switch
    {
        ShareDestination.X => new(512, 140, 1900, 1200, 40, 32, 2.39, "https://twitter.com/intent/tweet"),
        ShareDestination.TikTok => new(4000, 180, 4096, 4096, 60, 360, double.PositiveInfinity, "https://www.tiktok.com/upload"),
        ShareDestination.Instagram => new(1000, 90, 1920, 1080, 60, 2, 1.91, "https://www.instagram.com/"),
        ShareDestination.YouTube => new(4000, 900, 3840, 2160, 60, 2, double.PositiveInfinity, "https://studio.youtube.com/"),
        ShareDestination.Shorts => new(4000, 180, 1920, 1080, 60, 2, double.PositiveInfinity, "https://studio.youtube.com/"),
        _ => null,
    };
    internal static string Label(ShareDestination value) => value switch
    {
        ShareDestination.Local => "Local file",
        ShareDestination.X => "X / Twitter",
        ShareDestination.Shorts => "YouTube Shorts",
        _ => value.ToString()
    };
    internal static string? BrowserUrl(ShareDestination destination, string? postText = null)
    {
        string? url = Get(destination)?.Url;
        return destination == ShareDestination.X && !string.IsNullOrWhiteSpace(postText)
            ? url + "?text=" + Uri.EscapeDataString(postText.Trim()) : url;
    }

    internal static double Limit(SharingProfile profile) => Math.Min(profile.LimitMB, Get(profile.Destination)?.MaxMB ?? profile.LimitMB);
    internal static bool OffersVertical(ShareDestination value)=>value is ShareDestination.TikTok or ShareDestination.Instagram or ShareDestination.Shorts;
    internal static ExportRequest Constrain(ExportRequest plan, SharingProfile profile)
    {
        if (Get(profile.Destination) is not { } rule) return plan;
        var video = plan.Media.Video ?? throw new ExportException("Sharing requires video.");
        if(profile.Framing!=ShareFraming.Original){if(!OffersVertical(profile.Destination))throw new ExportException("Invalid destination framing.");plan=plan with{Framing=profile.Framing};}
        var (w, h) = plan.PartCanvas ?? (plan.Crop?.W ?? video.Width, plan.Crop?.H ?? video.Height);
        if(plan.FramedCanvas is {} canvas)(w,h)=canvas;
        if (w < 2 || h < 2 || plan.Duration > rule.MaxDuration)
            throw new ExportException("The selection is outside the conservative destination duration or dimensions. Edit it explicitly or choose a local share.");
        double ratio = w / (double)h;
        if (Math.Max(ratio, 1 / ratio) > rule.MaxRatio ||
            profile.Destination == ShareDestination.Shorts && ratio > 1)
            throw new ExportException("The destination requires a different aspect ratio. Choose an explicit crop in the editor or use a different destination.");
        int shortSide = Math.Min(w, h), longSide = Math.Max(w, h);
        int side = Math.Min(rule.MaxShort, (int)Math.Floor(shortSide * (double)rule.MaxLong / longSide));
        side = Math.Min(side, plan.MaxShortSide > 0 ? plan.MaxShortSide : shortSide);
        side = Math.Min(shortSide, side) / 2 * 2;
        if (side < rule.MinDimension)
            throw new ExportException("The requested size is too small for this destination. Raise the profile size or edit the selection.");
        // A destination copy uses encoded H.264/yuv420p, never an unchecked
        // stream copy. Size ceilings also bound average bitrate for X.
        return plan with { VideoMode = VideoMode.Encode, MaxShortSide = side < shortSide ? side : 0,
            Fps = Math.Min(plan.Fps > 0 ? plan.Fps : video.Fps > 0 ? video.Fps : rule.MaxFps, rule.MaxFps) };
    }
    internal static void Verify(MediaInfo output, SharingProfile profile)
    {
        if (Get(profile.Destination) is not { } rule) return;
        if (output.Video is not { } v || v.Codec != "h264" || output.Audio.Any(a => a.Codec != "aac") ||
            (profile.Framing!=ShareFraming.Original&&(long)v.Width*16!=(long)v.Height*9) || output.Size > Limit(profile) * TargetSizeExport.BytesPerMB || output.Duration > rule.MaxDuration ||
            Math.Max(v.Width, v.Height) > rule.MaxLong || Math.Min(v.Width, v.Height) > rule.MaxShort ||
            Math.Min(v.Width, v.Height) < rule.MinDimension || v.Fps > rule.MaxFps + .01 ||
            Math.Max(v.Width / (double)v.Height, v.Height / (double)v.Width) > rule.MaxRatio ||
            profile.Destination == ShareDestination.Shorts && v.Width > v.Height ||
            profile.Destination == ShareDestination.X && v.BitRate > 25_000_000)
            throw new ExportException("The prepared file did not meet the destination preparation limits. Adjust the selection or choose local sharing.");
    }
}
