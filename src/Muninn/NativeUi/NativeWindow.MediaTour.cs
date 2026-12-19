using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    /// <summary>
    /// One stop of the clips and editor tour. <paramref name="Mode"/> is Clips or an editor mode; anchors are
    /// automation IDs (a trailing ':' matches the first ID with that prefix) or '@' names resolved by the shell.
    /// Strings live under <c>tour.media.{Key}</c>.
    /// </summary>
    internal sealed record MediaTourStop(string Key, string Mode, string[] Anchors, string? InspectorTab = null);

    internal static readonly MediaTourStop[] MediaTourStops =
    [
        new("clips", "Clips", ["@clip", "GallerySearch"]),
        new("player", "Watch", ["PlaybackSeek", "Playbackquick"]),
        new("trim", "Quick Edit", ["NativeTimeline", "AddRange", "QuickPreviewEdits"]),
        new("frame", "Quick Edit", ["QuickAspect"]),
        new("advanced", "Advanced", ["StemTracks", "InspectorToggle"]),
        new("parts", "Advanced", ["KeptParts", "AddRange", "NativeTimeline"], "Part"),
        new("crop", "Advanced", ["InspectorTabCrop", "AdvancedVideoCrop", "CopyPartCrop"], "Crop"),
        new("export", "Advanced", ["InspectorTabExport", "ExportOptions"], "Export"),
    ];

    private NativeTourCoach? mediaCoach;
    private NativeTourCard? mediaCard;
    private int mediaStop = -1, mediaTourGeneration;
    private bool mediaTourMoving;

    internal bool MediaTourActive => mediaStop >= 0;
    internal int MediaTourStopIndex => mediaStop;
    internal NativeTourCoach? MediaTourCoach => mediaCoach;

    /// <summary>Shows the library, the player and the editor using the newest clip. Viewing changes nothing.</summary>
    internal async Task StartMediaTourAsync()
    {
        if (closed) return;
        EnsureMediaTour();
        await ShowMediaStopAsync(0);
    }

    private void EnsureMediaTour()
    {
        if (mediaCoach != null) return;
        mediaCard = new NativeTourCard("MediaTour", GuideText.Get("tour.media.name"));
        mediaCoach = new NativeTourCoach();
        AutomationProperties.SetAutomationId(mediaCoach, "MediaTourCoach");
        mediaCoach.Host(mediaCard, mediaCard.Legend);
        // Over the whole window, so the title bar search and the library list can be pointed at too.
        Grid.SetRowSpan(mediaCoach, 2);
        Panel.SetZIndex(mediaCoach, 40);
        Root.Children.Add(mediaCoach);
        mediaCard.Back.Click += async (_, _) => { if (mediaStop > 0) await ShowMediaStopAsync(mediaStop - 1); };
        mediaCard.Next.Click += async (_, _) => await ShowMediaStopAsync(mediaStop + 1);
        mediaCard.End.Click += (_, _) => EndMediaTour();
        mediaCoach.PauseRequested += () => EndMediaTour();
    }

    // Without clips the tour shows the library only and says how to get a first clip.
    private int MediaTourLength => clips.Length == 0 ? 1 : MediaTourStops.Length;

    private async Task ShowMediaStopAsync(int index)
    {
        if (mediaTourMoving || mediaCoach == null || mediaCard == null) return;
        if (index >= MediaTourLength) { await FinishMediaTourAsync(); return; }
        var stop = MediaTourStops[index];
        int generation = ++mediaTourGeneration;
        mediaStop = index;
        mediaTourMoving = true;
        try
        {
            if (stop.Mode == "Clips")
            {
                if ((page is "Player" or "Editor") && !await LeaveMediaAsync(rememberEditor: true)) { EndMediaTour(); return; }
                if (page != "Clips") await ReturnToLibraryAsync();
            }
            else if (activeClip == null)
            {
                if (clips.FirstOrDefault() is not { } first) { EndMediaTour(); return; }
                await OpenClipAsync(first, stop.Mode);
            }
            else if (mode != stop.Mode) await ChangeModeAsync(stop.Mode);
        }
        finally { mediaTourMoving = false; }
        if (generation != mediaTourGeneration || mediaStop != index) return;
        if (!MediaTourPageMatches(stop)) { EndMediaTour(); return; }

        if (stop.InspectorTab is { } tab)
        {
            edit?.SelectTab(tab);
            watch?.ShowInspector();
        }

        // Let the page lay out so the real controls can be found and measured.
        // A new inspector body may still be waiting for its first measure under load.
        await Dispatcher.InvokeAsync(Root.UpdateLayout, DispatcherPriority.Loaded);
        if (generation != mediaTourGeneration) return;
        string key = clips.Length == 0 ? "tour.media.empty" : "tour.media." + stop.Key;
        bool last = index == MediaTourLength - 1;
        mediaCard.Show(index, MediaTourLength, GuideText.Get(key + ".title"), GuideText.Get(key + ".why"),
            last ? GuideText.Get("tour.media.finish") : GuideText.Format("tour.next", GuideText.Get($"tour.media.{MediaTourStops[index + 1].Key}.title")));
        var callouts = new List<TourCallout>();
        if (clips.Length > 0)
            for (int i = 0; i < stop.Anchors.Length; i++)
                if (MediaTourAnchor(stop.Anchors[i]) is { } anchor)
                    callouts.Add(new(anchor, GuideText.Get($"{key}.{i + 1}.term"), GuideText.Get($"{key}.{i + 1}.text")));
        mediaCoach.Show(callouts.Select(c => c.Target).ToArray(), callouts);
    }

    private bool MediaTourPageMatches(MediaTourStop stop) =>
        stop.Mode == "Clips" ? page == "Clips" : page is ("Player" or "Editor") && mode == stop.Mode;

    private FrameworkElement? MediaTourAnchor(string anchor)
    {
        switch (anchor)
        {
            case "@clip":
                // The first clip tile; its ID is "Clip" followed by the clip's identity.
                return MediaTourDescendants(GalleryList).OfType<Button>().FirstOrDefault(b => b.IsVisible &&
                    AutomationProperties.GetAutomationId(b) is { Length: > 4 } id && id.StartsWith("Clip", StringComparison.Ordinal));
        }
        bool prefix = anchor.EndsWith(':');
        foreach (var element in MediaTourDescendants(Root).OfType<FrameworkElement>())
        {
            if (element is NativeTourCoach || !element.IsVisible || element.ActualWidth <= 0) continue;
            string id = AutomationProperties.GetAutomationId(element);
            if (prefix ? id.StartsWith(anchor, StringComparison.Ordinal) : id == anchor) return element;
        }
        return null;
    }

    internal static IEnumerable<DependencyObject> MediaTourDescendants(DependencyObject root)
    {
        if (root is NativeTourCoach) yield break;
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var nested in MediaTourDescendants(VisualTreeHelper.GetChild(root, i))) yield return nested;
    }

    private async Task FinishMediaTourAsync()
    {
        EndMediaTour();
        if ((page is "Player" or "Editor") && !await LeaveMediaAsync(rememberEditor: true)) return;
        if (page != "Clips") await ReturnToLibraryAsync();
    }

    /// <summary>Closes the tour where it is. The clip and any edits made meanwhile stay as they are.</summary>
    internal void EndMediaTour()
    {
        mediaStop = -1;
        mediaTourGeneration++;
        mediaCoach?.Hide();
    }

    // A page change the tour did not make ends it.
    private void MediaTourPageChanged()
    {
        if (MediaTourActive && !mediaTourMoving && !MediaTourPageMatches(MediaTourStops[mediaStop])) EndMediaTour();
    }
}
