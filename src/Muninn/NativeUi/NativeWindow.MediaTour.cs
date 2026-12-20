using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using Muninn.Media;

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
    private int mediaStop = -1;
    private bool mediaTourMoving;
    private Button? mediaOffer;
    private TourPreview? tourPreview;
    internal bool MediaTourActive => mediaStop >= 0;
    internal int MediaTourStopIndex => mediaStop;
    internal NativeTourCoach? MediaTourCoach => mediaCoach;

    private void OfferMediaTour()
    {
        if (!libraryReady || !IsGallery || closed || MediaTourActive || mediaOffer != null ||
            AppSettings.Current.MediaTourOffered) return;
        mediaOffer = RailItem(GuideText.Get("tour.media.short"), "help", async () => await StartMediaTourAsync());
        Auto(mediaOffer, "StartMediaTour", GuideText.Get("tour.media.start"));
        mediaOffer.ToolTip = GuideText.Get("tour.media.start");
        mediaOffer.Loaded += (_, _) =>
        {
            if (mediaOffer?.IsVisible != true || AppSettings.Current.MediaTourOffered) return;
            var settings = AppSettings.Current;
            NativeSettingCommit.Change(() => settings.MediaTourOffered, value => settings.MediaTourOffered = value, true);
        };
        RailBottom.Children.Insert(0, mediaOffer);
    }

    internal async Task StartMediaTourAsync()
    {
        if (closed || closingPending || mediaTourMoving || MediaTourActive || activeClip != null || modalDepth > 0) return;
        mediaTourMoving = true;
        try
        {
            if (!IsGallery) await ReturnToLibraryAsync();
            await DrainGalleryHoverAsync();
            if (closed || closingPending || !IsGallery || activeClip != null) return;
            EnsureMediaTour();
            if (mediaOffer != null) RailBottom.Children.Remove(mediaOffer);
            tourPreview = new TourPreview(this);
            Body.Children.Add(tourPreview);
        }
        finally { mediaTourMoving = false; }
        await ShowMediaStopAsync(0);
    }

    private void EnsureMediaTour()
    {
        if (mediaCoach != null) return;
        mediaCard = new NativeTourCard("MediaTour", GuideText.Get("tour.media.name"));
        mediaCoach = new NativeTourCoach { Background = Brushes.Transparent };
        KeyboardNavigation.SetTabNavigation(mediaCoach, KeyboardNavigationMode.Cycle);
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
    private async Task ShowMediaStopAsync(int index)
    {
        if (mediaTourMoving || mediaCoach == null || mediaCard == null || tourPreview == null) return;
        if (index >= MediaTourStops.Length) { EndMediaTour(); return; }
        var stop = MediaTourStops[index];
        var preview = tourPreview;
        mediaStop = index;
        mediaTourMoving = true;
        try
        {
            preview.Show(stop);
            await Dispatcher.InvokeAsync(Root.UpdateLayout, DispatcherPriority.Loaded);
            if (preview != tourPreview || mediaStop != index) return;
            string key = "tour.media." + stop.Key;
            bool last = index == MediaTourStops.Length - 1;
            mediaCard.Show(index, MediaTourStops.Length, GuideText.Get(key + ".title"), GuideText.Get(key + ".why"),
                last ? GuideText.Get("tour.media.finish") : GuideText.Format("tour.next", GuideText.Get($"tour.media.{MediaTourStops[index + 1].Key}.title")));
            var callouts = new List<TourCallout>();
            for (int i = 0; i < stop.Anchors.Length; i++)
                if (MediaTourAnchor(stop.Anchors[i]) is { } anchor)
                    callouts.Add(new(anchor, GuideText.Get($"{key}.{i + 1}.term"), GuideText.Get($"{key}.{i + 1}.text")));
            mediaCoach.Show(callouts.Select(c => c.Target).ToArray(), callouts);
            mediaCard.Next.Focus();
        }
        finally { mediaTourMoving = false; }
    }

    private FrameworkElement? MediaTourAnchor(string anchor)
    {
        if (anchor == "@clip") return tourPreview?.Tile;
        if (anchor == "GallerySearch") return Search;
        bool prefix = anchor.EndsWith(':');
        foreach (var element in MediaTourDescendants(tourPreview!).OfType<FrameworkElement>())
        {
            if (!element.IsVisible || element.ActualWidth <= 0) continue;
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

    internal void EndMediaTour()
    {
        if (tourPreview == null) return;
        mediaStop = -1;
        mediaCoach?.Hide();
        Body.Children.Remove(tourPreview);
        tourPreview.Dispose();
        tourPreview = null;
        if (!closed && IsGallery) FocusInWindow(rails["Clips"]);
    }

    // mpv owns a child HWND above the WPF surface. This isolated walkthrough uses
    // WPF video in the actual player and editor controls, never a library session.
    private sealed class TourPreview : Grid, IDisposable
    {
        private const int Duration = 12;
        private readonly WatchView view = new();
        private readonly NativeEditView editor;
        private readonly ModeSelector modes = new();
        private readonly MediaElement movie = new()
        {
            LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close,
            IsMuted = true, Volume = 0, Stretch = Stretch.Uniform, Opacity = 0
        };
        private readonly NativeMediaHeaderLayout header = new();
        private readonly Button export;
        private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(125) };
        internal Border Tile { get; }
        private bool playing, unavailable;

        internal TourPreview(NativeWindow owner)
        {
            SetColumn(this, 1);
            SetColumnSpan(this, 2);
            Panel.SetZIndex(this, 20);
            SetResourceReference(BackgroundProperty, "WorkspaceCanvas");
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(52) });
            RowDefinitions.Add(new RowDefinition());
            var poster = new BitmapImage(new Uri("pack://application:,,,/Muninn;component/Assets/Tour/Lake.jpg"));
            string name = GuideText.Get("tour.media.sample");
            var sample = new StackPanel();
            sample.Children.Add(new Image { Source = poster });
            var caption = T(name, 13, "Fg1", true);
            caption.Margin = new Thickness(10);
            sample.Children.Add(caption);
            Tile = Surface("Raised", 10);
            Tile.Width = 310;
            Tile.Margin = new Thickness(24, 8, 24, 0);
            Tile.HorizontalAlignment = HorizontalAlignment.Left;
            Tile.VerticalAlignment = VerticalAlignment.Top;
            Tile.Child = sample;
            SetRow(Tile, 1);
            Children.Add(Tile);
            var label = T(name, 13, "Fg1", true);
            label.HorizontalAlignment = HorizontalAlignment.Left;
            label.Margin = new Thickness(16, 0, 0, 0);
            header.Children.Add(label);
            modes.HorizontalAlignment = HorizontalAlignment.Center;
            modes.VerticalAlignment = VerticalAlignment.Center;
            header.Children.Add(modes);
            string action = GuideText.Get("tour.media.exportButton");
            export = HeaderButton("save", action, "PrimaryButton", "TourExport", action, caret: true);
            export.HorizontalAlignment = HorizontalAlignment.Right;
            export.Margin = new Thickness(0, 0, 16, 0);
            header.Children.Add(export);
            Children.Add(header);
            var source = new EditSourceInfo(Duration, 1280, 720, []);
            var selection = new EditSelection([new MediaRange(0, 7), new MediaRange(5, 12)], null, [], "mp4", "high", null);
            editor = new NativeEditView(source, selection, owner.session, "tour", owner.lifetime.Token);
            (string Key, string Value)[] facts = [
                (GuideText.Get("tour.media.duration"), "0:12"),
                (GuideText.Get("tour.media.video"), "1280 × 720"),
                (GuideText.Get("tour.media.audio"), GuideText.Get("tour.media.silent"))
            ];
            view.SetDetails(facts);
            editor.SetClipDetails(name, facts, []);
            view.SetVideoAspect(source.Width, source.Height);
            view.VideoSlot.Child = new Grid { Children = { new Image { Source = poster }, movie } };
            SetRow(view, 1);
            Children.Add(view);
            SizeChanged += (_, _) =>
            {
                view.SetTier(owner.TierFor());
                modes.SetCompact(ActualWidth < 950);
                label.Visibility = ActualWidth >= 850 ? Visibility.Visible : Visibility.Collapsed;
            };
            movie.MediaOpened += (_, _) => movie.Opacity = 1;
            movie.MediaFailed += (_, _) => { unavailable = true; movie.Opacity = 0; playing = false; clock.Stop(); Present(); };
            movie.MediaEnded += (_, _) => { if (playing) { movie.Position = TimeSpan.Zero; movie.Play(); } };
            clock.Tick += (_, _) => Present();
        }

        internal void Show(MediaTourStop stop)
        {
            bool library = stop.Mode == "Clips";
            Tile.Visibility = library ? Visibility.Visible : Visibility.Collapsed;
            header.Visibility = view.Visibility = library ? Visibility.Collapsed : Visibility.Visible;
            if (library) { Stop(); return; }
            modes.Select(stop.Mode, animate: false);
            bool editing = stop.Mode != "Watch";
            export.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
            editor.SetAdvanced(stop.Mode == "Advanced");
            view.SetMode(stop.Mode, editing ? editor : null);
            if (stop.InspectorTab is { } tab) { editor.SelectTab(tab); view.ShowInspector(); }
            if (!playing && !unavailable && !LayoutMotion.ReducedMotion)
            {
                movie.Source ??= new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Tour", "Lake.mp4"));
                playing = true;
                movie.Play();
                clock.Start();
            }
            Present();
        }

        private void Present()
        {
            double position = playing ? movie.Position.TotalSeconds : 0;
            editor.SetPosition(position);
            view.Present("1280 × 720", Duration, position, !playing, 0, true, true, "", "100%", false, false, false);
        }

        private void Stop()
        {
            clock.Stop();
            if (playing) movie.Pause();
            playing = false;
        }

        public void Dispose()
        {
            Stop();
            movie.Close();
            editor.Dispose();
        }
    }
}
