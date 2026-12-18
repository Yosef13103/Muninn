using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using QuickClip.Recording;
using QuickClip.Shell;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using ListBox = System.Windows.Controls.ListBox;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using Path = System.Windows.Shapes.Path;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace QuickClip.NativeUi;

internal sealed partial class NativeSettingsView
{
    /// <summary>Replaces the live feedback host while a view is constructed on this thread.</summary>
    [ThreadStatic] internal static IFeedbackHost? FeedbackHostOverride;

    private void BuildNotifications(Panel page, AppSettings settings) =>
        new NotificationsPage(this, page, settings, FeedbackHostOverride ?? new LiveFeedbackHost()).Build();

    /// <summary>Settings &gt; Notifications. Presentation only: every preference goes through the
    /// existing commit path, samples are drawn locally and live previews go through the host.</summary>
    private sealed class NotificationsPage
    {
        private const string PreviewTooltip = "Requires admitted live host. Use the in-page synthetic sample instead.";
        private readonly NativeSettingsView view;
        private readonly AppSettings settings;
        private readonly IFeedbackHost host;
        private readonly SectionUi section;
        private readonly List<Action> updates = new();
        private readonly List<Action<string>> searches = new();
        private readonly ResourceDictionary styles;
        private bool refreshing;

        private FeedbackLayer layer = FeedbackLayer.Banner;
        private BannerKind kind = BannerKind.Saved;
        private bool hudWarning, hudQuiet, hudWaiting, entered;
        private CameraStatus hudCamera = CameraStatus.Off;
        private string iconStatus = "";

        private IReadOnlyList<ClipNotificationOverlay.Display>? displays;
        private readonly List<DevicePicker> displayPickers = new();
        private DevicePicker? outputPicker;
        private int displayRequest, outputRequest;

        // The selected saved-image asset. Frames are display-cropped copies of what was decoded.
        private ClipOverlayImage.Asset? asset, frames;
        private string? assetPath;
        private AssetState assetState = AssetState.Unread;
        private int assetRequest, frame;
        private readonly HashSet<string> decoded = new(StringComparer.Ordinal);
        private DispatcherTimer? frameTimer;
        private System.Diagnostics.Stopwatch? frameClock;
        private readonly List<Image> animated = new();

        private NativeFeedbackStage stage = null!;
        private NativeBannerSample actual = null!;
        private NativeFeedbackSample thumbnail = null!;
        private Action? refreshSound;
        private Action? stopSound;

        private enum AssetState { Unread, Reading, Ready, Failed, NotOpened }

        internal NotificationsPage(NativeSettingsView view, Panel page, AppSettings settings, IFeedbackHost host)
        {
            this.view = view;
            this.settings = settings;
            this.host = host;
            styles = (ResourceDictionary)System.Windows.Application.LoadComponent(new Uri(
                $"/{typeof(NativeSettingsView).Assembly.GetName().Name};component/NativeUi/NotificationControls.xaml", UriKind.Relative));
            section = view.Section(page, "notifications", "Notifications",
                "What tells you a clip was saved or recording changed — and where it appears. " +
                "Samples here are local; “On display” previews use the real feedback service.");
        }

        private ClipOverlayOptions Overlay() => (settings.ClipOverlay ?? new()).Migrate().Normalize();
        private ClipImageAppearance ImageAppearance() => Overlay().ImageAppearance ?? new();
        private ClipEventOptions Events() => settings.ClipEvents ?? new();
        private string? SelectedImagePath() => string.IsNullOrWhiteSpace(Overlay().ImagePath) ? null : Overlay().ImagePath;

        internal void Build()
        {
            BuildMaster();
            BuildChannels();
            BuildStage();
            BuildSound();
            BuildBanner();
            BuildImage();
            BuildStatusIcons();
            BuildEvents();
            Sync();
            view.search.TextChanged += (_, _) =>
            {
                string query = view.search.Text.Trim();
                foreach (var apply in searches) apply(query);
            };
            section.Root.IsVisibleChanged += (_, _) => {RunFrames();refreshSound?.Invoke();};
            view.Loaded+=(_,_)=>refreshSound?.Invoke();
            view.recordingPageChanged+=()=>refreshSound?.Invoke();
            view.Unloaded += (_, _) => {StopFrames();stopSound?.Invoke();};
            // Opening the page lists connected devices and reads the selected image.
            view.Present(() =>
            {
                bool open = view.selected is "notifications" or AllKey;
                if (!open) entered = false;
                else if (!entered)
                {
                    entered = true;
                    _ = LoadAsset();
                    _ = ListDevices(FeedbackDeviceKind.Display);
                    _ = ListDevices(FeedbackDeviceKind.AudioOutput);
                }
                refreshSound?.Invoke();
            });
        }

        private void Sync()
        {
            refreshing = true;
            try { foreach (var update in updates) update(); }
            finally { refreshing = false; }
        }

        private bool Commit<T>(string label, Func<T> read, Action<T> write, T requested, Func<T, bool>? valid = null)
        {
            bool accepted;
            try { accepted = NativeSettingCommit.Change(read, write, requested, valid: valid); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Log.Failure(DiagnosticCategory.Settings, "Feedback preference rejected", ex);
                accepted = false;
            }
            view.Report(label, accepted);
            if (accepted && NativeWindow.LiveRecorderAllowed)
            {
                if (label is "Recording status icons" or "Show microphone status" or "Status icon placement" or "Status icon opacity")
                    App.Host!.RefreshRecordingIndicator();
                App.Host!.RefreshClipFeedbackPreferences();
            }
            Sync();
            return accepted;
        }

        private bool SetOverlay(string label, Func<ClipOverlayOptions, ClipOverlayOptions> update)
        {
            var requested = NormalizeFeedbackOverlay(update(Overlay()));
            return Commit(label, () => settings.ClipOverlay, v => settings.ClipOverlay = v, requested);
        }

        private bool SetImage(string label, Func<ClipImageAppearance, ClipImageAppearance> update) =>
            SetOverlay(label, x => x with { ImageAppearance = update(ImageAppearance()) });

        private bool SetFlag(string label, Func<bool> read, Action<bool> write, bool value) => Commit(label, read, write, value);

        private bool SetStatusIcons(bool value) => Commit("Recording status icons",
            () => (settings.ShowGameRecordingIndicator, settings.AllowRecordingIconsInCapture),
            x => (settings.ShowGameRecordingIndicator, settings.AllowRecordingIconsInCapture) = x, (value, value));

        // ------------------------------------------------------------ preview stage

        private void BuildStage()
        {
            var (group, body) = Card("Preview", 14, new Thickness(14));

            var tabs = new StackPanel { Orientation = Orientation.Horizontal };
            KeyboardNavigation.SetDirectionalNavigation(tabs, KeyboardNavigationMode.Contained);
            foreach (var (value, name, icon, id) in new[]
            {
                (FeedbackLayer.Banner, "In-game banner", FeedbackIcons.BannerFrame, "Banner"),
                (FeedbackLayer.Image, "Saved image", FeedbackIcons.Picture, "Image"),
                (FeedbackLayer.Hud, "Status icons", FeedbackIcons.Record, "Hud"),
            })
            {
                var tab = Styled(new RadioButton { GroupName = "NotificationLayer" + view.GetHashCode() }, "NtTab");
                tab.Content = IconWords(tab, icon, name);
                AutomationProperties.SetAutomationId(tab, "NotificationLayer:" + id);
                AutomationProperties.SetName(tab, "Preview " + name);
                updates.Add(() => tab.IsChecked = layer == value);
                tab.Checked += (_, _) => { if (!refreshing) Show(value); };
                tabs.Children.Add(tab);
            }
            var tabHost = Surface(tabs, 9, "Sunken", "Line2", new Thickness(2));
            tabHost.HorizontalAlignment = HorizontalAlignment.Left;
            tabHost.Margin = new Thickness(0, 0, 10, 0);

            var onDisplay = LiveButton("Preview on display", "PreviewOnDisplay", FeedbackIcons.Open, () =>
            {
                if (layer == FeedbackLayer.Image) host.Preview.SavedImage();
                else if (layer == FeedbackLayer.Hud) ShowIconPreview(false);
                else PreviewEventOnDisplay(kind);
            });
            updates.Add(() =>
            {
                bool supported = layer != FeedbackLayer.Banner || !Proposed(kind);
                onDisplay.IsEnabled = host.Preview.Available && supported;
                if (host.Preview.Available)
                    Explain(onDisplay, supported ? "Explicit preview through the feedback service."
                        : "Proposed designs are local illustrations, not live feedback.");
            });
            var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(onDisplay);
            var top = new DockPanel();
            top.SizeChanged += (_, e) =>
            {
                if (!e.WidthChanged) return;
                bool narrow = e.NewSize.Width < 760;
                DockPanel.SetDock(tabHost, narrow ? Dock.Top : Dock.Left);
                buttons.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                buttons.Margin = new Thickness(0, narrow ? 8 : 0, 0, 0);
            };
            top.Children.Add(tabHost);
            top.Children.Add(buttons);
            Put(group, body, top, "Preview stage In-game banner Saved image Status icons Preview on display", false);

            var chips = new WrapPanel { Margin = new Thickness(0, 6, 0, -6) };
            KeyboardNavigation.SetDirectionalNavigation(chips, KeyboardNavigationMode.Contained);
            // Real recorder notices only; proposed designs are in their own closed drawer.
            var real = Enum.GetValues<BannerKind>().Where(k => !Proposed(k)).ToArray();
            foreach (var value in real) chips.Children.Add(EventChip(value));
            updates.Add(() => chips.Visibility = layer == FeedbackLayer.Banner ? Visibility.Visible : Visibility.Collapsed);
            Put(group, body, chips, "Example event " + string.Join(' ', real.Select(k => Example(k).Chip)), false);

            stage = new NativeFeedbackStage((Style)styles["NtZone"], ChooseAnchor);
            var footnote = Sub("");
            AutomationProperties.SetAutomationId(footnote, "NotificationStage:Display");
            var shared = Sub("Banner and image share a position — the image may cover the banner.");
            shared.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
            AutomationProperties.SetAutomationId(shared, "NotificationStage:Overlap");
            updates.Add(() => shared.Visibility = Overlapping() ? Visibility.Visible : Visibility.Collapsed);
            var left = new StackPanel();
            left.Children.Add(stage);
            left.Children.Add(stage.StatusLine);
            footnote.Margin = new Thickness(0, 6, 0, 0);
            left.Children.Add(footnote);
            left.Children.Add(shared);
            actual = new NativeBannerSample();
            var split = new NativeFeedbackSplitPanel { Margin = new Thickness(0, 6, 0, 0) };
            split.Children.Add(left);
            split.Children.Add(actual);
            updates.Add(() =>
            {
                UpdatePreview();
                footnote.Text = stage.Label + ". Dimmed shapes are the other enabled channels on the same display.";
            });
            Put(group, body, split, "Saved banner sample Saved image sample Actual size Placement", false);

        }

        private void PreviewEventOnDisplay(BannerKind value)
        {
            if(!host.Preview.Available||Proposed(value))return;
            if(value==BannerKind.Saved)host.Preview.SavedBanner();
            else if(value==BannerKind.ReplayEnabled)host.Preview.CompactBanner();
            else host.Preview.EventBanner(value);
        }

        private void Show(FeedbackLayer value, BannerKind? example = null)
        {
            layer = value;
            if (example is { } chosen) kind = chosen;
            Sync();
        }

        private static (string Chip, string Title, string Dot) Example(BannerKind kind) => kind switch
        {
            BannerKind.Saved => ("Clip Saved", "Clip Saved", "Ok"),
            BannerKind.ReplayEnabled => ("Replay enabled", "Instant replay enabled", "AccentFg"),
            BannerKind.GameStarted => ("Game recording", "Game recording started", "Game"),
            BannerKind.DesktopStarted => ("Desktop start", "Desktop recording started", "Desktop"),
            BannerKind.DesktopStopped => ("Desktop stop", "Desktop recording stopped", "Fg3"),
            BannerKind.Failed => ("Save failed", "Clip not saved", "Err"),
            BannerKind.Inactive => ("Save inactive", "No active recording", "Warn"),
            BannerKind.Interrupted => ("Interrupted", $"{AppProfile.Name} recording interrupted", "Err"),
            BannerKind.Recovered => ("Recovered", $"{AppProfile.Name} recording restored", "Ok"),
            BannerKind.ProposedJobDone => ("Export done", "Export finished", "Ok"),
            BannerKind.ProposedJobFailed => ("Export failed", "Export failed", "Err"),
            _ => ("Low space", "Low space on the recording drive", "Warn"),
        };

        // The sentences the recorder host sends today; summaries and errors vary at run time.
        private static string? ExampleMessage(BannerKind kind) => kind switch
        {
            BannerKind.GameStarted => "Example game · 1920 × 1080 · 60 fps",
            BannerKind.DesktopStarted => "Display 1 · manual desktop capture",
            BannerKind.DesktopStopped => "Manual desktop capture has ended.",
            BannerKind.Failed => "The replay buffer is not available.",
            BannerKind.Inactive => "Turn instant replay on, then save a clip.",
            BannerKind.Interrupted => $"Capture has not recovered. {AppProfile.Name} is retrying automatically. The old replay buffer was cleared.",
            BannerKind.Recovered => "Capture resumed on an authorized display with a fresh replay buffer.",
            BannerKind.ProposedJobDone => "Example clip · saved to Exports",
            BannerKind.ProposedJobFailed => "Example clip · open Jobs to retry",
            BannerKind.ProposedLowSpace => "3.8% free · new clips may not save",
            _ => null,
        };

        private static bool Proposed(BannerKind kind) =>
            kind is BannerKind.ProposedJobDone or BannerKind.ProposedJobFailed or BannerKind.ProposedLowSpace or
                BannerKind.JobProgress or BannerKind.JobCancelled or BannerKind.JobAttention or BannerKind.CriticalSpace;

        private static bool Critical(BannerKind kind) => kind is BannerKind.Interrupted or BannerKind.Recovered;

        private static ClipEvent? RecorderEvent(BannerKind kind) => kind switch
        {
            BannerKind.Saved => ClipEvent.Saved, BannerKind.ReplayEnabled => ClipEvent.ReplayEnabled,
            BannerKind.GameStarted => ClipEvent.GameStarted, BannerKind.DesktopStarted => ClipEvent.DesktopStarted,
            BannerKind.DesktopStopped => ClipEvent.DesktopStopped, BannerKind.Failed => ClipEvent.Failed,
            BannerKind.Inactive => ClipEvent.Inactive, _ => null,
        };

        private bool EventOn(BannerKind value)
        {
            if (Critical(value)) return settings.ClipWindowsNotification || Overlay().Enabled;
            return RecorderEvent(value) is not { } real || Events().Allows(real, settings.ShowInactiveSaveNotifications);
        }

        private RadioButton EventChip(BannerKind value)
        {
            var (name, _, dotKey) = Example(value);
            var chip = Styled(new RadioButton { GroupName = "NotificationEvent" + view.GetHashCode() }, "NtEventChip");
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            var dot = new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(dot);
            content.Children.Add(Follow(chip, name));
            if (Proposed(value))
            {
                var tag = Tag("Proposed", "Warn");
                tag.Margin = new Thickness(6, 0, -4, 0);
                content.Children.Add(tag);
            }
            chip.Content = content;
            AutomationProperties.SetAutomationId(chip, "NotificationEvent:" + value);
            AutomationProperties.SetName(chip, Proposed(value) ? $"Example: {name}, proposed design only" : "Example: " + name);
            updates.Add(() =>
            {
                chip.IsChecked = kind == value;
                bool on = EventOn(value);
                chip.Opacity = on ? 1 : .55;
                AutomationProperties.SetItemStatus(chip, on ? "" : "Notice off");
                if (dotKey is "Game" or "Desktop") dot.Fill = SourceBrush(dotKey == "Game");
                else dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, on ? dotKey : "Fg3");
            });
            chip.Checked += (_, _) => { if (!refreshing) Show(FeedbackLayer.Banner, value); };
            return chip;
        }

        // Teal game and sky desktop, darkened on light pages.
        private Brush SourceBrush(bool game)
        {
            bool light = view.TryFindResource("Panel") is SolidColorBrush panel &&
                panel.Color.R * 299 + panel.Color.G * 587 + panel.Color.B * 114 > 128000;
            return game ? light ? FeedbackPalette.Frozen(255, 0x0F, 0x76, 0x6E) : FeedbackPalette.Game
                : light ? FeedbackPalette.Frozen(255, 0x03, 0x69, 0xA1) : FeedbackPalette.Desktop;
        }

        private OverlayAnchor Anchor(FeedbackLayer value)
        {
            if (value == FeedbackLayer.Image) return Overlay().Image().Anchor;
            if (value == FeedbackLayer.Banner) return Overlay().Banner().Anchor;
            var anchor = settings.GameRecordingIndicatorAnchor;
            return Enum.IsDefined(anchor) && anchor != OverlayAnchor.Center ? anchor : OverlayAnchor.TopRight;
        }

        private void ChooseAnchor(OverlayAnchor anchor)
        {
            if (layer == FeedbackLayer.Image) SetImage("Image placement", x => x with { Anchor = anchor });
            else if (anchor == OverlayAnchor.Center) Sync();
            else if (layer == FeedbackLayer.Banner) SetOverlay("Banner placement", x => x with { Anchor = anchor });
            else Commit("Status icon placement", () => settings.GameRecordingIndicatorAnchor,
                v => settings.GameRecordingIndicatorAnchor = v, anchor);
        }

        private bool SameDisplay(string? first, string? second)
        {
            if (displays == null)
                return string.Equals(first ?? "", second ?? "", StringComparison.OrdinalIgnoreCase);
            return ClipNotificationOverlay.SelectDisplay(displays, first)?.Device ==
                ClipNotificationOverlay.SelectDisplay(displays, second)?.Device;
        }

        private bool Overlapping() => NativeFeedbackSample.PlacementOverlap(settings, displays);

        private ClipOverlayOptions BannerOptions(BannerKind value) => Critical(value)
            ? Shell.AppHost.CriticalCaptureOverlayOptions(settings.ClipOverlay)
            : Overlay().Banner(value == BannerKind.Saved && Overlay().Style == OverlayStyle.Detailed);

        private static ClipNotificationDetails? ExampleDetails(BannerKind value) => value switch
        {
            BannerKind.Saved => NativeBannerSample.ExampleDetails,
            BannerKind.ReplayEnabled => new(null, null, null, null, Hotkey: "Save clip · Alt+F10"),
            _ => null,
        };

        private FrameworkElement BannerElement(BannerKind value)
        {
            var options = BannerOptions(value);
            var banner = new NotificationBanner(value, options, Example(value).Title, ExampleDetails(value), ExampleMessage(value));
            banner.LayoutTransform = new ScaleTransform(options.Size / 72, options.Size / 72);
            return banner;
        }

        private Image ImageElement()
        {
            var image = ClipNotificationOverlay.CreateOverlayImage(CurrentFrame() ?? NativeFeedbackSample.SyntheticImage(), Overlay().Image());
            if (frames != null) animated.Add(image);
            return image;
        }

        private System.Windows.Media.Imaging.BitmapSource? CurrentFrame() =>
            frames is { Frames.Length: > 0 } loaded ? loaded.Frames[Math.Min(frame, loaded.Frames.Length - 1)].Bitmap : null;

        private string AssetName() => SelectedImagePath() is { } path ? System.IO.Path.GetFileName(path)
            : ClipOverlayImage.HasDefault ? "Muninn default animation" : "Muninn default unavailable";

        private void UpdatePreview()
        {
            animated.Clear();
            var overlay = Overlay();
            var banner = overlay.Banner();
            var image = overlay.Image();
            bool master = settings.ClipNotificationsEnabled;
            bool icons = RecordingIndicator.IsEnabled(settings);

            // HUD follows the recording display, not the saved banner's configured monitor.
            // The detached stage uses the default display as an example, not live recorder telemetry.
            string? preferred = layer == FeedbackLayer.Hud ? null : layer == FeedbackLayer.Image ? image.Display : banner.Display;
            var chosen = displays == null ? null : ClipNotificationOverlay.SelectDisplay(displays, preferred);
            int width = chosen == null ? 1920 : (int)chosen.Bounds.Width, height = chosen == null ? 1080 : (int)chosen.Bounds.Height;
            string label = chosen == null ? "Example display · 1920 × 1080 · displays not listed · select a zone to place"
                : $"{chosen.Label} · true proportions · select a zone to place";
            if (layer == FeedbackLayer.Hud) label = (chosen == null ? "Example display" : chosen.Label) + " · icons follow the recording display";

            var items = new List<StageItem>();
            bool bannerOn = Critical(kind) && layer == FeedbackLayer.Banner ? overlay.Enabled : master && overlay.Enabled;
            if (layer == FeedbackLayer.Banner || bannerOn && SameDisplay(banner.Display, preferred))
            {
                var shownKind = layer == FeedbackLayer.Banner ? kind : BannerKind.Saved;
                var options = BannerOptions(shownKind);
                bool off = layer == FeedbackLayer.Banner && !bannerOn;
                items.Add(new(FeedbackLayer.Banner, BannerElement(shownKind), options.Anchor,
                    options.Opacity * (off ? NativeFeedbackStage.Dimmed : 1), layer == FeedbackLayer.Banner, factor => factor));
            }
            bool imageOn = master && overlay.WantsImage;
            if (layer == FeedbackLayer.Image || imageOn && SameDisplay(image.Display, preferred))
            {
                double size = image.Size;
                items.Add(new(FeedbackLayer.Image, ImageElement(), image.Anchor,
                    image.Opacity * (layer == FeedbackLayer.Image && !imageOn ? NativeFeedbackStage.Dimmed : 1),
                    layer == FeedbackLayer.Image, factor => Math.Max(factor, 8 / size)));
            }
            if (layer == FeedbackLayer.Hud || icons)
                items.Add(new(FeedbackLayer.Hud, NativeFeedbackSample.Hud(settings, hudWarning, hudQuiet, out _, hudWaiting, hudCamera), Anchor(FeedbackLayer.Hud),
                    settings.GameRecordingIndicatorOpacity * (layer == FeedbackLayer.Hud && !icons ? NativeFeedbackStage.Dimmed : 1), layer == FeedbackLayer.Hud,
                    // The icons have one fixed size (28 DIP): true proportions, never under eight pixels.
                    factor => Math.Max(factor, 8d / 28)));
            stage.Update(width, height, label, items, Anchor(layer), layer == FeedbackLayer.Image,
                StageMessage(overlay, bannerOn, imageOn, icons), chosen?.DpiScale ?? 1);

            if (layer == FeedbackLayer.Banner)
                actual.Update(BannerOptions(kind), kind, Example(kind).Title, ExampleDetails(kind), ExampleMessage(kind));
            else if (layer == FeedbackLayer.Image)
            {
                var element = ImageElement();
                actual.Present(element, image.Opacity,
                    $"{AssetName()} · {overlay.ImageFit} · {NativeFeedbackSample.AnchorWords(image.Anchor.ToString())} · " +
                    $"{image.Animation} · {image.Seconds:0.##} s", image);
            }
            else
                actual.Present(NativeFeedbackSample.Hud(settings, hudWarning, hudQuiet, out var anchor, hudWaiting, hudCamera), 1,
                    $"{(icons ? "Shown" : "Off")} · {NativeFeedbackSample.AnchorWords(anchor.ToString())} · " +
                    NativeFeedbackSample.HudDescription(settings, hudWarning, hudQuiet, hudWaiting, hudCamera));
        }

        private string? StageMessage(ClipOverlayOptions overlay, bool bannerOn, bool imageOn, bool icons)
        {
            if (layer == FeedbackLayer.Hud) return icons ? null : "Status icons are off — this shows where they would appear.";
            if (layer == FeedbackLayer.Image)
                return imageOn ? null : !settings.ClipNotificationsEnabled
                    ? "Clip notifications are off — visual feedback is paused." : "This channel is off — this shows where it would appear.";
            if (Proposed(kind)) return "Proposed design only — Muninn does not show this banner.";
            if (!overlay.Enabled) return "This channel is off — this shows where it would appear.";
            if (!bannerOn) return "Clip notifications are off — visual feedback is paused.";
            if (kind == BannerKind.Saved && overlay.HideSavedBannerFromCapture)
                return "Show saved banner in recordings is off, so the saved banner is not shown.";
            return EventOn(kind) ? null : "This event’s notice is off in Event notices.";
        }

        // ------------------------------------------------------------ master and channels

        private void BuildMaster()
        {
            var (group, body) = Card("Clip notifications", 10, new Thickness(12, 10, 12, 10), "Raised", "Line2");
            var enabled = Switch("Clip notifications", "Clipnotifications",
                "Master for visual feedback (banner, image, Windows). Sound and status icons are independent.",
                () => settings.ClipNotificationsEnabled,
                v => SetFlag("Clip notifications", () => settings.ClipNotificationsEnabled, x => settings.ClipNotificationsEnabled = x, v));
            var preview = LiveButton("Preview configured save feedback", "PreviewConfiguredSaveFeedback", FeedbackIcons.Open,
                () => host.Preview.ConfiguredSave(), "NtButtonSmall");
            var words = Words("Clip notifications",
                "Master for visual feedback (banner, image, Windows). Sound and status icons are independent.", FontWeights.SemiBold);
            var bell = Glyph(FeedbackIcons.Bell, "Fg1", 16);
            bell.Margin = new Thickness(0, 0, 12, 0);

            var layout = new Grid();
            foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.Children.Add(bell);
            Grid.SetColumn(words, 1); layout.Children.Add(words);
            Grid.SetColumn(preview, 2); layout.Children.Add(preview);
            Grid.SetColumn(enabled, 3); layout.Children.Add(enabled);
            enabled.Margin = new Thickness(12, 0, 0, 0);
            layout.SizeChanged += (_, e) =>
            {
                if (!e.WidthChanged) return;
                bool narrow = e.NewSize.Width < 620;
                Grid.SetRow(preview, narrow ? 1 : 0);
                Grid.SetColumn(preview, narrow ? 1 : 2);
                preview.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                preview.Margin = new Thickness(narrow ? 0 : 12, narrow ? 8 : 0, 0, 0);
            };
            preview.Margin = new Thickness(12, 0, 0, 0);
            preview.VerticalAlignment = VerticalAlignment.Center;
            Put(group, body, layout, "Clip notifications Preview configured save feedback Master for visual feedback", false);
        }

        private void BuildChannels()
        {
            var cards = new NativeSettingsColumnsPanel
                { MinColumnWidth = 190, MaxColumns = 5, ColumnGap = 8, RowGap = 8, Margin = new Thickness(0, 0, 0, 12) };
            var group = NewGroup("Feedback channels", cards, cards);

            void Channel(string title, FeedbackIcons.Icon icon, string description, string label, string id,
                Func<bool> read, Func<bool, bool> write, Func<string> status, bool gated)
            {
                var toggle = Switch(label, id, description, read, write);
                var heading = new DockPanel();
                DockPanel.SetDock(toggle, Dock.Right);
                heading.Children.Add(toggle);
                var art = Glyph(icon, "Fg1", 16);
                art.Margin = new Thickness(0, 0, 8, 0);
                DockPanel.SetDock(art, Dock.Left);
                heading.Children.Add(art);
                var name = Text(title, "Fg1", 13, FontWeights.SemiBold);
                name.VerticalAlignment = VerticalAlignment.Center;
                heading.Children.Add(name);
                var words = Text(description, "Fg3", 11.5, FontWeights.Normal);
                words.Margin = new Thickness(0, 6, 0, 0);
                var state = Text("", "Fg2", 12, FontWeights.Normal);
                state.Margin = new Thickness(0, 6, 0, 0);
                AutomationProperties.SetAutomationId(state, "NotificationChannelStatus:" + id);
                var content = new StackPanel();
                content.Children.Add(heading);
                content.Children.Add(words);
                content.Children.Add(state);
                var card = Surface(content, 10, "Raised", "Line2", new Thickness(12, 10, 12, 10));
                updates.Add(() =>
                {
                    state.Text = status();
                    card.SetResourceReference(Border.BackgroundProperty, read() ? "Raised" : "Panel");
                    card.Opacity = gated && !settings.ClipNotificationsEnabled ? .6 : 1;
                });
                Put(group, cards, card, $"{title} {label} {description}", false, new Thickness(0));
            }

            Channel("In-game banner", FeedbackIcons.BannerFrame, "Show a notice in game. May be visible in display recordings.",
                "Show a notice in game", "Showanoticeingame", () => Overlay().Enabled,
                v => SetOverlay("Show a notice in game", x => x with { Enabled = v }),
                () => Overlay().Enabled
                    ? $"{NativeFeedbackSample.AnchorWords(Overlay().Banner().Anchor.ToString())} · {Overlay().Seconds:0.##} s" : "Off", true);
            Channel("Saved image", FeedbackIcons.Picture, "Image or animation after a save. Independent of the banner.",
                "Show saved image", "Showsavedimage", () => Overlay().WantsImage, SetSavedImage,
                () => Overlay().WantsImage
                    ? $"{AssetName()} · {NativeFeedbackSample.AnchorWords(Overlay().Image().Anchor.ToString())}" : "Off", true);
            Channel("Sound", FeedbackIcons.Volume, "Independent of the master switch.", "Play a sound", "Playasound",
                () => settings.ClipSound, SetSound, () => settings.ClipSound
                    ? $"{settings.ClipSoundVolume}% · {SoundName()}" : "Off", false);
            Channel("Windows notification", FeedbackIcons.WindowsNotice, "Action Center notice.", "Windows notification",
                "Windowsnotification", () => settings.ClipWindowsNotification,
                v => SetFlag("Windows notification", () => settings.ClipWindowsNotification, x => settings.ClipWindowsNotification = x, v),
                () => settings.ClipWindowsNotification ? "On" : "Off", true);
            Channel("Status icons", FeedbackIcons.Record, "Recording indicators may appear in display recordings.",
                "Show recording status icons", "RecordingStatusIconsChannel",
                () => RecordingIndicator.IsEnabled(settings), SetStatusIcons,
                () => RecordingIndicator.IsEnabled(settings) ? "On" : "Off", false);
        }

        private bool SetSavedImage(bool value) => SetOverlay("Show saved image",
            x => x with { ImageOnly = value, Style = x.Style == OverlayStyle.ImageOnly ? OverlayStyle.Compact : x.Style });

        private bool SetSound(bool value) => SetFlag("Play a sound", () => settings.ClipSound, x => settings.ClipSound = x, value);

        private string SoundName() => string.IsNullOrWhiteSpace(settings.ClipSoundFilePath)
            ? "Muninn default" : System.IO.Path.GetFileName(settings.ClipSoundFilePath);

        // ------------------------------------------------------------ banner

        private void BuildBanner()
        {
            var header = Switch("In-game banner section: Show a notice in game", "NotificationSectionSwitch:Banner",
                "Same preference as the In-game banner channel.", () => Overlay().Enabled,
                v => SetOverlay("Show a notice in game", x => x with { Enabled = v }));
            var (group, body) = Section("In-game banner", "Saved banner appearance", "Banner", FeedbackIcons.BannerFrame, header, () =>
            {
                var o = Overlay().Banner(Overlay().Style == OverlayStyle.Detailed);
                return $"{(o.Enabled ? "On" : "Off")} · {(o.Style == OverlayStyle.Detailed ? "Detailed" : "Compact")} · " +
                    $"{NativeFeedbackSample.AnchorWords(o.Anchor.ToString())} · {o.Animation} · {o.Seconds:0.##} s · " +
                    $"{Math.Round(o.Opacity * 100)}% · size {o.Size:0.##}";
            });

            AddLocalAppearance(group, body, false);

            var (top, topRight) = Columns(body);
            const string recordedHelp = "Off suppresses the saved banner everywhere, including on your screen. " +
                "Muninn can’t keep a visible banner out of a display recording.";
            Line(group, top, "Show saved banner in recordings", recordedHelp, Switch("Show saved banner in recordings",
                "Showsavedbannerinrecordings", recordedHelp, () => !Overlay().HideSavedBannerFromCapture,
                v => SetOverlay("Show saved banner in recordings", x => x with { HideSavedBannerFromCapture = !v })));
            const string styleHelp = "Compact shows one line; Detailed lists the clip details below the title.";
            Line(group, top, "Style", styleHelp, Segment("Detailed saved banner", "Detailedsavedbanner", new[] { false, true },
                () => Overlay().Style == OverlayStyle.Detailed,
                v => SetOverlay("Detailed saved banner",
                    x => x with { ImageOnly = x.WantsImage, Style = v ? OverlayStyle.Detailed : OverlayStyle.Compact }),
                v => v ? "Detailed" : "Compact"), "Detailed saved banner");

            var details = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 300 };
            var labels = new List<string>();
            foreach (var (label, shown, read, update) in new (string, string, Func<ClipOverlayOptions, bool>, Func<ClipOverlayOptions, bool, ClipOverlayOptions>)[]
            {
                ("Show clip title", "Clip title", x => x.ShowTitle, (x, v) => x with { ShowTitle = v }),
                ("Show game", "Game", x => x.ShowGame, (x, v) => x with { ShowGame = v }),
                ("Show capture source", "Capture source", x => x.ShowSource, (x, v) => x with { ShowSource = v }),
                ("Show clip duration", "Duration", x => x.ShowDuration, (x, v) => x with { ShowDuration = v }),
                ("Show resolution", "Resolution", x => x.ShowResolution, (x, v) => x with { ShowResolution = v }),
                ("Show FPS", "FPS", x => x.ShowFps, (x, v) => x with { ShowFps = v }),
                ("Show save hotkey", "Save hotkey", x => x.ShowHotkey, (x, v) => x with { ShowHotkey = v }),
            })
            {
                var chip = Styled(new ToggleButton { Content = shown }, "NtDetailChip");
                AutomationProperties.SetAutomationId(chip, label.Replace(" ", ""));
                AutomationProperties.SetName(chip, label);
                updates.Add(() => chip.IsChecked = read(Overlay()));
                void Changed(bool value) { if (!refreshing) SetOverlay(label, x => update(x, value)); }
                chip.Checked += (_, _) => Changed(true);
                chip.Unchecked += (_, _) => Changed(false);
                details.Children.Add(chip);
                labels.Add(label);
            }
            Line(group, topRight, "Details shown", "Apply to the saved banner in both styles.", details, string.Join(' ', labels), false);
            topRight.Visibility = Visibility.Visible;

            var (left, right) = Columns(body);
            Placement(group, left, "Banner placement", "Position on the chosen display. Also selectable on the preview above.",
                false, () => Overlay().Banner().Anchor, v => SetOverlay("Banner placement", x => x with { Anchor = v }));
            Line(group, right, "Animation", "Entrance and exit used by the banner.", Choice("Banner animation", "Banneranimation",
                Enum.GetValues<OverlayAnimation>(), () => Overlay().Animation,
                v => SetOverlay("Banner animation", x => x with { Animation = v })), "Banner animation");
            Line(group, right, "Opacity", null, Opacity("Banner opacity", () => Overlay().Opacity,
                v => SetOverlay("Banner opacity", x => x with { Opacity = v })), "Banner opacity");
            Number(group, right, "Banner size", "Size", "24–240 DIP", 24, 240, 1, "DIP", () => Overlay().Size,
                text => (ClipOverlayOptions.TryParseSize(text, out double value), value),
                v => SetOverlay("Banner size", x => x with { Size = v }));
            Number(group, right, "Banner duration", "Duration", "0.6–60 seconds", ClipOverlayOptions.MinSeconds,
                ClipOverlayOptions.MaxSeconds, .1, "s", () => Overlay().Seconds,
                text => (ClipOverlayOptions.TryParseSeconds(text, out double value), value),
                v => SetOverlay("Banner duration", x => x with { Seconds = v }), last: true);

            var drawer = Drawer(body, "Display and reset", "BannerDisplayDrawer", () => DisplayName(Overlay().Display),
                "Banner display Refresh Reset appearance");
            displayPickers.Add(Device(group, drawer, "Banner display", FeedbackDeviceKind.Display,
                "Displays are listed when this page opens. Unavailable saved choices are kept.", "Default (main display)",
                "SettingsUnavailable:Bannerdisplay", () => Overlay().Display,
                v => SetOverlay("Banner display", x => x with { Display = v })));
            ResetRow(group, drawer);

            var actions = Actions(
                LiveButton("Preview compact banner", "PreviewCompactBanner", FeedbackIcons.Open, () => host.Preview.CompactBanner()),
                LiveButton("Preview saved banner", "PreviewSavedBanner", FeedbackIcons.Open, () => host.Preview.SavedBanner()));
            Put(group, body, actions, "Preview compact banner Preview saved banner", false);
        }

        private void AddLocalAppearance(GroupUi group, Panel body, bool image)
        {
            var sample = new NativeBannerSample(image ? "LocalImageAppearance" : "LocalBannerAppearance",
                image ? "Saved image appearance" : "Saved banner appearance");
            var status = Sub("Preview only. Replay the entrance using the play icon.");
            AutomationProperties.SetAutomationId(status, image ? "ImageSampleMotion" : "BannerSampleMotion");
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            var replay = Plain("", image ? "PlayImageSample" : "PlayBannerSample", "NtButtonGhost");
            replay.Content = Glyph(FeedbackIcons.Play, "Fg2", 14);
            replay.Margin = new Thickness(8, 0, 0, 0);
            replay.Padding = new Thickness(8, 0, 8, 0);
            AutomationProperties.SetName(replay, image ? "Replay image entrance" : "Replay banner entrance");
            Explain(replay, "Replay the configured entrance here only.");
            replay.Click += (_, _) => status.Text = sample.Play(SystemParameters.ClientAreaAnimation);
            sample.AddEntranceAction(replay);
            var local = new StackPanel();
            local.Children.Add(sample);
            local.Children.Add(status);
            updates.Add(() =>
            {
                if (image)
                {
                    var overlay = Overlay();
                    var options = overlay.Image();
                    sample.Present(ImageElement(), options.Opacity,
                        $"{(CurrentFrame() == null ? "Synthetic placeholder (asset not decoded)" : AssetName())} / {overlay.ImageFit} / {NativeFeedbackSample.AnchorWords(options.Anchor.ToString())} / {options.Animation} / {options.Seconds:0.##} s", options);
                }
                else sample.Update(BannerOptions(BannerKind.Saved), BannerKind.Saved, "Clip Saved", NativeBannerSample.ExampleDetails);
            });
            Put(group, body, local, image ? "Saved image appearance replay entrance" : "Saved banner appearance replay entrance", false);
        }

        private void ResetRow(GroupUi group, Panel parent)
        {
            ClipOverlayOptions? before = null;
            var reset = Plain("Reset appearance", "ResetFeedbackAppearance", "NtButtonSmall");
            var undo = Plain("Undo", "UndoResetFeedbackAppearance", "NtButtonGhost");
            AutomationProperties.SetName(undo, "Undo reset appearance");
            undo.Visibility = Visibility.Collapsed;
            reset.Click += (_, _) =>
            {
                var previous = settings.ClipOverlay;
                bool done = SetOverlay("Notification appearance", x => new()
                {
                    Enabled = x.Enabled, ImageOnly = x.WantsImage, ImagePath = x.ImagePath, ImageAppearance = new(),
                    HideSavedBannerFromCapture = x.HideSavedBannerFromCapture, HideImageFromCapture = x.HideImageFromCapture,
                });
                if (!done || previous == null) return;
                before = previous;
                undo.Visibility = Visibility.Visible;
            };
            undo.Click += (_, _) =>
            {
                if (before is { } restore && Commit("Notification appearance", () => settings.ClipOverlay,
                    v => settings.ClipOverlay = v, restore))
                    undo.Visibility = Visibility.Collapsed;
            };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(undo);
            buttons.Children.Add(reset);
            Line(group, parent, "Reset appearance",
                "Resets placement, size, opacity, duration, animation and details for banner and image. Channels and chosen assets are kept.",
                buttons, last: true);
        }

        // ------------------------------------------------------------ saved image

        private void BuildImage()
        {
            var header = Switch("Saved image section: Show saved image", "NotificationSectionSwitch:Image",
                "Same preference as the Saved image channel.", () => Overlay().WantsImage, SetSavedImage);
            var (group, body) = Section("Saved image or animation", "Saved image or animation", "Image", FeedbackIcons.Picture, header, () =>
            {
                var o = Overlay();
                var i = o.Image();
                return $"{(o.WantsImage ? "On" : "Off")} · {AssetName()} · {o.ImageFit} · " +
                    $"{NativeFeedbackSample.AnchorWords(i.Anchor.ToString())} · {i.Seconds:0.##} s";
            });
            AssetCard(group, body);
            AddLocalAppearance(group, body, true);

            var (left, right) = Columns(body);
            const string fitHelp = "Contain shows the whole image; Cover fills and crops.";
            Line(group, left, "Fit", fitHelp, Segment("Image fit", "Imagefit", Enum.GetValues<OverlayImageFit>(), () => Overlay().ImageFit,
                v => SetOverlay("Image fit", x => x with { ImageFit = v }), v => v.ToString()), "Image fit");
            Placement(group, left, "Image placement", "Independent of the banner. Center allowed.", true,
                () => ImageAppearance().Anchor, v => SetImage("Image placement", x => x with { Anchor = v }));
            Line(group, right, "Animation", "Entrance and exit. GIF and WebM frames play independently.", Choice("Image animation",
                "Imageanimation", Enum.GetValues<OverlayAnimation>(), () => ImageAppearance().Animation,
                v => SetImage("Image animation", x => x with { Animation = v })), "Image animation");
            Line(group, right, "Opacity", null, Opacity("Image opacity", () => ImageAppearance().Opacity,
                v => SetImage("Image opacity", x => x with { Opacity = v })), "Image opacity");
            Number(group, right, "Image size", "Size", "24–240 DIP", 24, 240, 1, "DIP", () => ImageAppearance().Size,
                text => (ClipOverlayOptions.TryParseSize(text, out double value), value),
                v => SetImage("Image size", x => x with { Size = v }));
            Number(group, right, "Image duration", "Duration", "0.6–60 seconds. A chosen animation starts at its own length.",
                ClipOverlayOptions.MinSeconds, ClipOverlayOptions.MaxSeconds, .1, "s", () => ImageAppearance().Seconds,
                text => (ClipOverlayOptions.TryParseSeconds(text, out double value), value),
                v => SetImage("Image duration", x => x with { Seconds = v }), last: true);

            var overlap = Note("");
            overlap.FontSize = 12;
            AutomationProperties.SetAutomationId(overlap, "FeedbackPlacementWarning");
            AutomationProperties.SetLiveSetting(overlap, AutomationLiveSetting.Polite);
            updates.Add(() =>
            {
                bool shared = Overlapping();
                overlap.Text = shared
                    ? "Both saved notifications use the same position and display. The image may cover the banner."
                    : "Banner and image placement are independent.";
                overlap.SetResourceReference(TextBlock.ForegroundProperty, shared ? "Warn" : "Fg3");
            });
            Put(group, body, overlap, "Placement overlap", false);

            var drawer = Drawer(body, "Display and formats", "ImageDisplayDrawer", () => DisplayName(ImageAppearance().Display),
                "Image display Refresh Format status GIF PNG JPEG WebP WebM");
            displayPickers.Add(Device(group, drawer, "Image display", FeedbackDeviceKind.Display,
                "Independent of the banner display.", "Default (main display)", "SettingsUnavailable:Imagedisplayandasset",
                () => ImageAppearance().Display, v => SetImage("Image display", x => x with { Display = v })));
            Put(group, drawer, FormatTable(), "Format status GIF PNG JPEG WebP WebM", false);

            Put(group, body, Actions(
                LiveButton("Preview saved image", "PreviewSavedImage", FeedbackIcons.Open, () => host.Preview.SavedImage())),
                "Preview saved image", false);
        }

        private void AssetCard(GroupUi group, Panel body)
        {
            thumbnail = new NativeFeedbackSample("SavedImageSample", "Saved image appearance example", 88) { Width = 108 };
            thumbnail.HideCaption();
            updates.Add(() =>
            {
                var image = thumbnail.UpdateImage(Overlay(), settings.ClipNotificationsEnabled, CurrentFrame());
                if (frames != null) animated.Add(image);
            });
            var name = Text("", "Fg1", 13, FontWeights.SemiBold);
            AutomationProperties.SetAutomationId(name, "SavedImageAsset:Name");
            var badge = Tag("", "Fg2");
            badge.Margin = new Thickness(8, 0, 0, 0);
            var meta = Text("", "Fg3", 12, FontWeights.Normal);
            AutomationProperties.SetAutomationId(meta, "SavedImageAsset:Facts");
            var source = Text("", "Fg3", 12, FontWeights.Normal);
            source.TextTrimming = TextTrimming.CharacterEllipsis;
            source.TextWrapping = TextWrapping.NoWrap;
            var title = new WrapPanel();
            title.Children.Add(name);
            title.Children.Add(badge);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
            words.Children.Add(title);
            words.Children.Add(meta);
            words.Children.Add(source);
            updates.Add(() =>
            {
                var path = SelectedImagePath();
                if (entered && !string.Equals(path, assetPath, StringComparison.OrdinalIgnoreCase)) _ = LoadAsset();
                name.Text = AssetName();
                var (state, tone) = assetState switch
                {
                    AssetState.Ready => ("Decoded here", "Ok"), AssetState.Reading => ("Reading", "Fg2"),
                    AssetState.Failed => ("Could not be decoded", "Err"), AssetState.NotOpened => ("Not opened in preview", "Fg2"),
                    _ => ("Not read yet", "Fg2"),
                };
                SetTag(badge, state, tone);
                meta.Text = asset != null ? FeedbackAssets.Describe(asset, path)
                    : FeedbackAssets.FormatOf(path) + (assetState == AssetState.Failed
                        ? " · the saved file is missing or unreadable" : " · frames not read");
                source.Text = path ?? "Muninn default";
                source.ToolTip = path;
            });
            var picker = view.CreateFeedbackAssetPicker("Custom image", () => host.AssetsAdmitted(view), () => Overlay().ImagePath,
                () => host.PickFile(view, "Custom image", "Images and animations|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.webm"),
                PrepareImage, () => SetOverlay("Custom image", x => x.RestoreDefaultImage()), updates.Add,
                path => FeedbackAssets.RejectionReason(path, sound: false), "Restore Muninn default");
            Dress(picker);
            picker.MaxWidth = 170;
            picker.VerticalAlignment = VerticalAlignment.Center;

            var layout = new Grid();
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.Children.Add(thumbnail);
            Grid.SetColumn(words, 1); layout.Children.Add(words);
            Grid.SetColumn(picker, 2); layout.Children.Add(picker);
            layout.SizeChanged += (_, e) =>
            {
                if (!e.WidthChanged) return;
                bool narrow = e.NewSize.Width < 560;
                Grid.SetRow(picker, narrow ? 1 : 0);
                Grid.SetColumn(picker, narrow ? 1 : 2);
                picker.Margin = narrow ? new Thickness(12, 8, 0, 0) : new Thickness(0);
            };
            var card = Surface(layout, 10, "Raised", "Line2", new Thickness(10));
            Put(group, body, card, "Custom image Choose local file Restore Muninn default Saved image sample PNG JPEG GIF WebP WebM 16 MiB", false);
        }

        private async Task<Func<bool>?> PrepareImage(string path)
        {
            var chosen = await ClipOverlayImage.LoadAssetAsync(path);
            if (chosen == null) return null;
            return () => SetOverlay("Custom image", x => x with
            {
                ImagePath = path,
                ImageAppearance = FeedbackAssets.AnimationSeconds(chosen) is { } seconds
                    ? ImageAppearance() with { Seconds = seconds } : ImageAppearance(),
            });
        }

        private async Task LoadAsset()
        {
            var path = SelectedImagePath();
            int request = ++assetRequest;
            assetPath = path;
            asset = frames = null;
            frame = 0;
            StopFrames();
            // The bundled animation is part of the app. A chosen file is read only by the live host.
            if (path != null && !host.Preview.Available)
            {
                assetState = AssetState.NotOpened;
                Sync();
                return;
            }
            assetState = AssetState.Reading;
            Sync();
            (ClipOverlayImage.Asset? Loaded, ClipOverlayImage.Asset? Shown) result = default;
            try
            {
                result = await Task.Run(async () =>
                {
                    var loaded = path == null ? ClipOverlayImage.LoadDefaultAsset() : await ClipOverlayImage.LoadAssetAsync(path);
                    return (loaded, ClipOverlayImage.Tighten(loaded));
                });
            }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Settings, "Saved image sample unavailable", ex); }
            if (request != assetRequest) return;
            (asset, frames) = result;
            assetState = asset == null ? AssetState.Failed : AssetState.Ready;
            if (asset != null) decoded.Add(FeedbackAssets.FormatOf(path));
            Sync();
            RunFrames();
        }

        // Frames follow their own delays, as on screen, only while the page is visible.
        private void RunFrames()
        {
            if (frames is not { Frames.Length: > 1 } loaded || !section.Root.IsVisible || !SystemParameters.ClientAreaAnimation)
            {
                StopFrames();
                return;
            }
            if (frameTimer != null) return;
            var ends = new TimeSpan[loaded.Frames.Length];
            var cycle = TimeSpan.Zero;
            for (int i = 0; i < ends.Length; i++) ends[i] = cycle += loaded.Frames[i].Delay;
            frameClock = System.Diagnostics.Stopwatch.StartNew();
            frameTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(40) };
            frameTimer.Tick += (_, _) =>
            {
                if (!ReferenceEquals(frames, loaded)) { StopFrames(); return; }
                var (current, due) = ClipNotificationOverlay.FrameAtElapsed(frameClock!.Elapsed, ends, cycle);
                if (current != frame)
                {
                    frame = current;
                    foreach (var image in animated) image.Source = loaded.Frames[current].Bitmap;
                }
                frameTimer!.Interval = TimeSpan.FromMilliseconds(Math.Max(16, Math.Ceiling(due.TotalMilliseconds)));
            };
            frameTimer.Start();
        }

        private void StopFrames()
        {
            frameTimer?.Stop();
            frameTimer = null;
            frameClock = null;
        }

        private FrameworkElement FormatTable()
        {
            var table = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            int row = 0;
            void Cell(FrameworkElement element, int column)
            {
                element.Margin = new Thickness(0, 5, column < 2 ? 12 : 0, 5);
                Grid.SetRow(element, row);
                Grid.SetColumn(element, column);
                table.Children.Add(element);
            }
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Cell(Text("Format", "Fg3", 11, FontWeights.SemiBold), 0);
            Cell(Text("Decoding", "Fg3", 11, FontWeights.SemiBold), 1);
            Cell(Text("Status", "Fg3", 11, FontWeights.SemiBold), 2);
            foreach (var (format, name, rule) in new[]
            {
                ("GIF", "GIF (animated)", "Up to 120 frames and 32 MP of frames; frame delays set the duration"),
                ("PNG", "PNG", "One frame, transparency kept, decoded to at most 128 px"),
                ("JPEG", "JPEG / JPG", "One frame, no transparency"),
                ("WebP", "WebP", "One frame only; needs the Windows WebP codec"),
                ("WebM", "WebM (animated)", "VP8 or VP9 with transparency, up to 30 s"),
            })
            {
                row++;
                table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Cell(Text(name, "Fg1", 12, FontWeights.Normal), 0);
                Cell(Text(rule, "Fg2", 12, FontWeights.Normal), 1);
                var state = Tag("", "Fg2");
                AutomationProperties.SetAutomationId(state, "SavedImageFormat:" + format);
                updates.Add(() =>
                {
                    // Decoding a file here is the only thing that earns "decoded"; picking one does not.
                    bool seen = decoded.Contains(format);
                    SetTag(state, seen ? format == "WebM" ? "Decoded here · playback not verified" : "Decoded here"
                        : format == "WebM" ? "Acceptance pending" : "In source · not verified here",
                        seen ? "Ok" : format == "WebM" ? "Warn" : "Fg2");
                });
                Cell(state, 2);
            }
            var layout = new StackPanel();
            layout.Children.Add(table);
            layout.Children.Add(Sub("The file picker accepting a format is not proof that it plays. All files: 16 MiB maximum."));
            return layout;
        }

        // ------------------------------------------------------------ sound

        private void BuildSound()
        {
            var header = Switch("Sound section: Play a sound", "NotificationSectionSwitch:Sound",
                "Same preference as the Sound channel.", () => settings.ClipSound, SetSound);
            var (group, body) = Section("Sound", "Notification sound", "Sound", FeedbackIcons.Volume, header, () =>
                $"{(settings.ClipSound ? "On" : "Off")} · {settings.ClipSoundVolume}% · {SoundName()} · {OutputName()}");

            var wave = new NativeFeedbackSample("NotificationSoundSample", "Silent notification sound sample", 56);
            var bundled = ClipSound.Load();
            NativeSoundWaveform sample=null!;
            void Draw()=>wave.UpdateSound(settings,bundled,sample.Wave,sample.Status);
            sample=new NativeSoundWaveform(ClipSoundCustom.LoadAsync,Draw);
            bool Admitted()=>entered&&view.selected is ("notifications" or AllKey)&&section.Root.Visibility==Visibility.Visible&&group.Root.Visibility==Visibility.Visible&&(!view.IsLoaded||wave.IsVisible)&&host.AssetsAdmitted(view);
            void Refresh()
            {
                string? path=settings.ClipSoundFilePath;
                _=sample.RefreshAsync(path,Admitted(),()=>Admitted()&&string.Equals(path,settings.ClipSoundFilePath,StringComparison.OrdinalIgnoreCase));
                Draw();
            }
            wave.IsVisibleChanged+=(_,_)=>Refresh();
            refreshSound=Refresh;
            stopSound=()=>{sample.Stop();Draw();};
            updates.Add(Refresh);
            Put(group, body, wave, "Notification sound sample Silent waveform", false);

            var (column, _) = Columns(body);
            Line(group, column, "Play a sound", "Plays after a clip is saved. Independent of the visual channels.",
                Switch("Play a sound", "SoundSection:Playasound", "Play the configured chime after successful publication.",
                    () => settings.ClipSound, SetSound));
            Volume(group, column);

            var picker = view.CreateFeedbackAssetPicker("Custom sound", () => host.AssetsAdmitted(view), () => settings.ClipSoundFilePath,
                () => host.PickFile(view, "Custom sound", "Audio|*.wav;*.mp3;*.flac;*.ogg;*.opus;*.m4a;*.aac;*.aiff;*.aif"),
                async path =>
                {
                    if (await ClipSoundCustom.LoadAsync(path) == null) return null;
                    return () => Commit("Custom sound", () => settings.ClipSoundFilePath, v => settings.ClipSoundFilePath = v, path);
                }, () => Commit("Custom sound", () => settings.ClipSoundFilePath, v => settings.ClipSoundFilePath = v, null),
                updates.Add, path => FeedbackAssets.RejectionReason(path, sound: true));
            Dress(picker);
            picker.MaxWidth = 290;
            Line(group, column, "Custom sound", "WAV, MP3, FLAC, OGG, OPUS, M4A, AAC, AIFF · up to 16 MiB · first 3 seconds.", picker);

            outputPicker = Device(group, column, "Sound output", FeedbackDeviceKind.AudioOutput,
                "Listed when this page opens. Your choice is saved as soon as you pick it.", "Default output",
                "SettingsUnavailable:Soundoutputandcustomsound", () => settings.ClipSoundOutputId,
                v => Commit("Sound output", () => settings.ClipSoundOutputId, x => settings.ClipSoundOutputId = x, v));

            var routing = Callout(FeedbackIcons.Alert, "Warn",
                "A recording track also captures this output, so the sound may be heard in a later clip. Choose another output to avoid it.",
                "SoundRoutingWarning");
            var routingRow = Put(group, column, routing, "Sound routing recording track captures this output", false);
            updates.Add(() => routing.Visibility = SoundIsRecorded() ? Visibility.Visible : Visibility.Collapsed);

            BuildAuditions(group, body);
        }

        private bool SoundIsRecorded() => settings.ClipSoundOutputId is { Length: > 0 } id && settings.UseAudioEndpoints &&
            (settings.EndpointTracks ?? []).Any(track => track.Enabled && track.Flow == EndpointFlow.Playback &&
                string.Equals(track.DeviceId, id, StringComparison.OrdinalIgnoreCase));

        private string OutputName() => string.IsNullOrWhiteSpace(settings.ClipSoundOutputId) ? "Default output"
            : outputPicker?.NameOf(settings.ClipSoundOutputId) ?? "saved output";

        private void BuildAuditions(GroupUi group, Panel body)
        {
            var bundled = LiveButton("Play Muninn default", "AuditionDefaultSound", FeedbackIcons.Play, null);
            var custom = LiveButton("Play custom sound", "AuditionCustomSound", FeedbackIcons.Play, null);
            bool busy = false;
            void Update()
            {
                bool allowed = host.Preview.Available && !busy && settings.ClipSoundVolume > 0;
                bundled.IsEnabled = allowed;
                custom.IsEnabled = allowed && !string.IsNullOrWhiteSpace(settings.ClipSoundFilePath);
                string reason = !host.Preview.Available ? "Audio audition requires the admitted live host. This sample is silent."
                    : settings.ClipSoundVolume == 0 ? "Volume is 0%."
                    : "Explicit audio audition using configured volume/output; does not alter your choice.";
                foreach (var button in new[] { bundled, custom }) Explain(button, reason);
            }
            async Task Audition(string? path)
            {
                if (!host.Preview.Available || busy || settings.ClipSoundVolume <= 0) return;
                busy = true;
                Update();
                try { view.Report("Sound playback", await host.Preview.AuditionAsync(settings.ClipSoundOutputId, settings.ClipSoundVolume, path)); }
                catch (Exception ex)
                {
                    Log.Failure(DiagnosticCategory.Settings, "Sound audition failed", ex);
                    view.Report("Sound playback", false);
                }
                finally { busy = false; Update(); }
            }
            bundled.Click += async (_, _) => await Audition(null);
            custom.Click += async (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(settings.ClipSoundFilePath)) await Audition(settings.ClipSoundFilePath);
            };
            updates.Add(Update);
            var layout = new StackPanel();
            layout.Children.Add(Actions(bundled, custom));
            layout.Children.Add(Sub("Auditions use the live recorder host and play out loud."));
            Put(group, body, layout, "Sound audition Play Muninn default Play custom sound", false);
        }

        private void Volume(GroupUi group, Panel parent)
        {
            var slider = NewSlider("Sound volume", "Soundvolume", 0, 100, 1, 10, 180);
            slider.IsSnapToTickEnabled = true;
            slider.TickFrequency = 1;
            var value = Text("", "Fg2", 12, FontWeights.Normal);
            value.Width = 44;
            value.TextAlignment = TextAlignment.Right;
            value.VerticalAlignment = VerticalAlignment.Center;
            updates.Add(() =>
            {
                slider.Value = settings.ClipSoundVolume;
                value.Text = settings.ClipSoundVolume + "%";
                AutomationProperties.SetItemStatus(slider, value.Text);
            });
            Bind(slider, v => value.Text = Math.Round(v) + "%", v => Commit("Sound volume", () => settings.ClipSoundVolume,
                x => settings.ClipSoundVolume = x, (int)Math.Round(v), x => x is >= 0 and <= 100));
            var controls = new StackPanel { Orientation = Orientation.Horizontal };
            controls.Children.Add(slider);
            controls.Children.Add(value);
            Line(group, parent, "Volume", "0–100%", controls, "Sound volume");
        }

        // ------------------------------------------------------------ status icons

        private void BuildStatusIcons()
        {
            var header = Switch("Recording status icons section: Show recording status icons", "NotificationSectionSwitch:Hud",
                "Explicitly allow the icons to appear in display capture.", () => RecordingIndicator.IsEnabled(settings), SetStatusIcons);
            var (group, body) = Section("Recording status icons", "Recording status icons", "Hud", FeedbackIcons.Record, header, () =>
                $"{(RecordingIndicator.IsEnabled(settings) ? "Shown in display capture" : "Off")} · " +
                $"{NativeFeedbackSample.AnchorWords(Anchor(FeedbackLayer.Hud).ToString())} · " +
                $"mic status {(settings.ShowRecordingMicrophoneIndicator ? "on" : "off")}");

            var (left, right) = Columns(body);
            var sample = new NativeFeedbackSample("RecordingHudSample", "Recording HUD example", 112, NativeFeedbackSample.Skyline());
            updates.Add(() => sample.UpdateHud(settings, hudWarning, hudQuiet, hudWaiting, hudCamera));
            Put(group, left, sample, "Recording HUD example Synthetic recording microphone camera state", false);

            var examples = new WrapPanel { Orientation = Orientation.Horizontal };
            KeyboardNavigation.SetDirectionalNavigation(examples, KeyboardNavigationMode.Contained);
            foreach (var (label, id, warning, quiet, waiting, camera) in new[]
            {
                ("Healthy", "SampleHudHealthy", false, false, false, CameraStatus.Off),
                ("Mic waiting", "SampleHudWaiting", false, false, true, CameraStatus.Off),
                ("Mic not heard", "SampleHudQuiet", false, true, false, CameraStatus.Off),
                ("Missed frames", "SampleHudWarning", true, false, false, CameraStatus.Off),
                ("Camera live", "SampleHudCameraLive", false, false, false, CameraStatus.Live),
                ("Camera unavailable", "SampleHudCameraMissing", false, false, false, CameraStatus.Unavailable)
            })
            {
                var choice = Styled(new RadioButton { Content = label, FontSize = 12, GroupName = "HudExample" + view.GetHashCode() }, "NtTab");
                AutomationProperties.SetAutomationId(choice, id);
                AutomationProperties.SetName(choice, "Example: " + label);
                updates.Add(() => choice.IsChecked = hudWarning == warning && hudQuiet == quiet && hudWaiting == waiting && hudCamera == camera);
                choice.Checked += (_, _) =>
                {
                    if (refreshing) return;
                    hudWarning = warning;
                    hudQuiet = quiet;
                    hudWaiting = waiting;
                    hudCamera = camera;
                    Show(FeedbackLayer.Hud);
                };
                examples.Children.Add(choice);
            }
            var exampleRow = new WrapPanel();
            var exampleLabel = Text("Example", "Fg3", 12, FontWeights.Normal);
            exampleLabel.VerticalAlignment = VerticalAlignment.Center;
            exampleLabel.Margin = new Thickness(0, 0, 8, 0);
            exampleRow.Children.Add(exampleLabel);
            exampleRow.Children.Add(Surface(examples, 9, "Sunken", "Line2", new Thickness(2)));
            Put(group, left, exampleRow, "HUD examples Healthy Mic waiting Mic not heard Missed frames Camera live Camera unavailable", false);

            const string consent = "Explicit consent: the icons are drawn on the recorded display and will be visible in recordings of it.";
            Line(group, right, "Show recording status icons", consent, Switch("Show recording status icons", "Showrecordingstatusicons",
                consent, () => RecordingIndicator.IsEnabled(settings), SetStatusIcons));
            Line(group, right, "Show microphone status", "Adds the microphone signal to the icons.", Switch("Show microphone status",
                "Showmicrophonestatus", "Show microphone signal information on the recording HUD.",
                () => settings.ShowRecordingMicrophoneIndicator, v => SetFlag("Show microphone status",
                    () => settings.ShowRecordingMicrophoneIndicator, x => settings.ShowRecordingMicrophoneIndicator = x, v)));
            Line(group, right, "Opacity", "Applies to the entire recording HUD.", Opacity("Status icon opacity",
                () => settings.GameRecordingIndicatorOpacity, v => Commit("Status icon opacity",
                    () => settings.GameRecordingIndicatorOpacity, x => settings.GameRecordingIndicatorOpacity = x, v,
                    x => double.IsFinite(x) && x is >= .3 and <= 1)), "Status icon opacity");
            Placement(group, right, "Status icon placement", "On the recording display.", false,
                () => Anchor(FeedbackLayer.Hud), v => Commit("Status icon placement",
                    () => settings.GameRecordingIndicatorAnchor, x => settings.GameRecordingIndicatorAnchor = x, v), last: true);

            var status = Text("", "Fg2", 12.5, FontWeights.Normal);
            AutomationProperties.SetAutomationId(status, "RecordingIconStatus");
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            void RefreshIconStatus()
            {
                if (!host.Preview.Available) iconStatus = "";
                string current = "Current icon status: " + host.Preview.IconStatus + "  From the recorder HUD service.";
                if (iconStatus.Length > 0) current += "\nLast preview: " + iconStatus;
                if (status.Text != current) status.Text = current;
            }
            updates.Add(RefreshIconStatus);
            view.Present(RefreshIconStatus);
            var liveStatusTimer = new DispatcherTimer(DispatcherPriority.Background)
                { Interval = TimeSpan.FromSeconds(1) };
            liveStatusTimer.Tick += (_, _) => RefreshIconStatus();
            void RefreshLiveStatusTimer()
            {
                if (status.IsLoaded && status.IsVisible)
                {
                    RefreshIconStatus();
                    liveStatusTimer.Start();
                }
                else liveStatusTimer.Stop();
            }
            status.Loaded += (_, _) => RefreshLiveStatusTimer();
            status.Unloaded += (_, _) => liveStatusTimer.Stop();
            status.IsVisibleChanged += (_, _) => RefreshLiveStatusTimer();
            var line = new DockPanel();
            var info = new NativeSettingsInfoButton("RecordingIconStatus:Help", "About recording icon status",
                "Current status comes from the recorder HUD service. Local sample icons are illustrations; use explicit live previews to see the actual overlay.");
            info.Margin = new Thickness(0, 1, 10, 0);
            info.VerticalAlignment = VerticalAlignment.Top;
            line.Children.Add(info);
            line.Children.Add(status);
            Put(group, body, Surface(line, 10, "Sunken", null, new Thickness(12, 10, 12, 10)), "Current icon status", false);


            Put(group, body, Actions(
                LiveButton("Preview recording icons", "PreviewRecordingIcons", FeedbackIcons.Open, () => ShowIconPreview(false)),
                LiveButton("Preview capture health warning", "PreviewCaptureHealthWarning", FeedbackIcons.Open, () => ShowIconPreview(true))),
                "Preview recording icons Preview capture health warning", false);
        }

        private void ShowIconPreview(bool warning)
        {
            iconStatus = host.Preview.RecordingIcons(warning);
            Sync();
        }

        // ------------------------------------------------------------ events and problems

        private void BuildEvents()
        {
            var (group, body) = Section("Event notices and problems", "Event notices", "Events", FeedbackIcons.Bell, null, () =>
            {
                var e = Events();
                int on = new[] { e.Saved, e.ReplayEnabled, e.GameStarted, e.DesktopStarted, e.DesktopStopped, e.Failed,
                    settings.ShowInactiveSaveNotifications,e.JobProgress,e.JobCompletion,e.JobFailure,e.StorageWarnings }.Count(value => value);
                return $"{on} of 11 on · critical interruption alerts always use the enabled channels";
            });

            void EventRow(Panel parent, BannerKind example, string label, string shown, string help, Func<bool> read,
                Func<bool, bool> write, string? id = null, bool last = false)
            {
                var style = BannerStyle.For(example);
                var tone = Example(example).Dot;
                var art = Glyph(style.Icon, tone is "Game" or "Desktop" ? "Fg2" : tone, 16);
                if (tone is "Game" or "Desktop")
                    updates.Add(() => Paint(art, SourceBrush(tone == "Game")));
                art.Margin = new Thickness(0, 0, 10, 0);
                var eye = Plain("", "NotificationEventPreview:" + example, "NtButtonGhost");
                eye.Content = Glyph(FeedbackIcons.Eye, "Fg2", 14);
                eye.Padding = new Thickness(8, 0, 8, 0);
                eye.Margin = new Thickness(0, 0, 10, 0);
                updates.Add(()=>
                {
                    var label=host.Preview.Available?"Preview on display: ":"Show local sample: ";
                    AutomationProperties.SetName(eye,label+shown);
                    Explain(eye,host.Preview.Available?"Explicit sample on the configured display; no recorder event or sound.":"Local illustration only in protected preview.");
                });
                eye.Click += (_, _) => { Show(FeedbackLayer.Banner, example); PreviewEventOnDisplay(example); };
                var controls = new StackPanel { Orientation = Orientation.Horizontal };
                controls.Children.Add(eye);
                controls.Children.Add(Switch(label, id ?? label.Replace(" ", ""), help, read, write));
                Line(group, parent, shown, help, controls, label, false, last, art);
            }

            bool SetEvent(string label, Func<ClipEventOptions, bool, ClipEventOptions> update, bool value) =>
                Commit(label, () => settings.ClipEvents, x => settings.ClipEvents = x, update(Events(), value));

            const string actualEvent = "Applies to the actual recorder event.";
            var (left, right) = Columns(body);
            EventRow(left, BannerKind.Saved, "Notify when clip is saved", "Clip Saved",
                "Saved text and Windows notice only; sound and image stay independent.", () => Events().Saved,
                v => SetEvent("Notify when clip is saved", (x, on) => x with { Saved = on }, v));
            EventRow(left, BannerKind.ReplayEnabled, "Notify when replay is enabled", "Replay enabled", actualEvent,
                () => Events().ReplayEnabled, v => SetEvent("Notify when replay is enabled", (x, on) => x with { ReplayEnabled = on }, v));
            EventRow(left, BannerKind.GameStarted, "Notify when game recording starts", "Game recording starts", actualEvent,
                () => Events().GameStarted, v => SetEvent("Notify when game recording starts", (x, on) => x with { GameStarted = on }, v), last: true);
            EventRow(right, BannerKind.DesktopStarted, "Notify when desktop recording starts", "Desktop recording starts", actualEvent,
                () => Events().DesktopStarted, v => SetEvent("Notify when desktop recording starts", (x, on) => x with { DesktopStarted = on }, v));
            EventRow(right, BannerKind.DesktopStopped, "Notify when desktop recording stops", "Desktop recording stops", actualEvent,
                () => Events().DesktopStopped, v => SetEvent("Notify when desktop recording stops", (x, on) => x with { DesktopStopped = on }, v), last: true);

            var heading = Text("Problems", "Fg1", 13, FontWeights.SemiBold);
            AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level3);
            heading.Margin = new Thickness(0, 6, 0, 0);
            Put(group, body, heading, "Problems", false);
            var (problems, notes) = Columns(body);
            EventRow(problems, BannerKind.Failed, "Notify when saving fails", "Saving fails",
                "Critical capture interruption alerts use their own channel rules.", () => Events().Failed,
                v => SetEvent("Notify when saving fails", (x, on) => x with { Failed = on }, v), "Notifyoncapturefailure");
            EventRow(problems, BannerKind.Inactive, "Notify when save is inactive", "Save pressed while inactive",
                "Warns when the save shortcut has no active recording.", () => settings.ShowInactiveSaveNotifications,
                v => SetFlag("Notify when save is inactive", () => settings.ShowInactiveSaveNotifications,
                    x => settings.ShowInactiveSaveNotifications = x, v), last: true);

            const string stopHelp = "Interruption and recovery alerts always use the enabled Windows and banner channels. " +
                "There is no separate preference to turn them off.";
            var notSetting = Tag("Not a setting", "Fg3");
            AutomationProperties.SetAutomationId(notSetting, "SettingsUnavailable:Alertmeifrecordingstops");
            AutomationProperties.SetName(notSetting, "Alert me if recording stops, not a setting");
            Line(group, notes, "Alert me if recording stops", stopHelp, notSetting);
            var jobHeading=Text("Job and storage notices","Fg1",13,FontWeights.SemiBold);
            Put(group,body,jobHeading,"Job storage notices",false);
            Put(group,body,Sub("Choose which notices appear as cards in Activity. Jobs and history stay available."),"Job storage notices",false);
            var examples = new StackPanel();
            AutomationProperties.SetAutomationId(examples, "JobStorageBannerPreviews");
            void NoticeSetting(string label, string id, Func<bool> read, Func<ClipEventOptions,bool,ClipEventOptions> change,
                params (BannerKind Kind, string Text, string Tone)[] samples)
            {
                var row = new DockPanel { Margin = new Thickness(0, 8, 0, 8) };
                var toggle = Switch(label, id, "Show notice in Activity", read, v => SetEvent(label, change, v));
                DockPanel.SetDock(toggle, Dock.Right);
                toggle.Margin = new Thickness(12, 0, 0, 0);
                row.Children.Add(toggle);
                var words = new StackPanel();
                words.Children.Add(Text(label, "Fg1", 13, FontWeights.Medium));
                var sampleLine = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
                foreach (var (kind, text, tone) in samples)
                {
                    var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 18, 0) };
                    AutomationProperties.SetAutomationId(item, "NoticeExample:" + kind);
                    AutomationProperties.SetName(item, "Example: " + text);
                    var icon = Glyph(BannerStyle.For(kind).Icon, tone, 14);
                    icon.Margin = new Thickness(0, 0, 6, 0);
                    item.Children.Add(icon);
                    item.Children.Add(Text(text, "Fg2", 12, FontWeights.Normal));
                    if (kind == BannerKind.JobProgress)
                    {
                        var progress = new ProgressBar { Maximum = 1, Value = .42, Height = 4, Width = 64,
                            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
                        NativeWindow.StyleJobProgress(progress);
                        AutomationProperties.SetAutomationId(progress, "JobStorageProgress:preview");
                        AutomationProperties.SetName(progress, "Export running progress");
                        item.Children.Add(progress);
                    }
                    sampleLine.Children.Add(item);
                }
                updates.Add(() => sampleLine.Opacity = read() && settings.ClipNotificationsEnabled ? 1 : .55);
                words.Children.Add(sampleLine);
                row.Children.Add(words);
                examples.Children.Add(row);
            }
            NoticeSetting("Job progress","JobProgressNotices",()=>Events().JobProgress,(x,v)=>x with {JobProgress=v},
                (BannerKind.JobProgress, "Export running · 42%", "AccentFg"));
            NoticeSetting("Job completion and cancellation","JobCompletionNotices",()=>Events().JobCompletion,(x,v)=>x with {JobCompletion=v},
                (BannerKind.ProposedJobDone, "Remux completed", "Ok"), (BannerKind.JobCancelled, "Share cancelled", "Fg2"));
            NoticeSetting("Job failures and recovery","JobFailureNotices",()=>Events().JobFailure,(x,v)=>x with {JobFailure=v},
                (BannerKind.ProposedJobFailed, "Export failed · Retry in Jobs", "Err"));
            NoticeSetting("Storage warnings","StorageWarningNotices",()=>Events().StorageWarnings,(x,v)=>x with {StorageWarnings=v},
                (BannerKind.ProposedLowSpace, "Low storage space", "Warn"), (BannerKind.CriticalSpace, "Critical storage space", "Err"));
            Put(group,body,examples,"Job storage banner previews progress completion cancellation failures recovery storage warnings export running remux completed failed share cancelled critical",false);
        }

        // ------------------------------------------------------------ device pickers

        private string DisplayName(string? device)
        {
            if (string.IsNullOrWhiteSpace(device)) return "Default (main display)";
            if (displays == null) return "Saved display";
            return displays.FirstOrDefault(d => string.Equals(d.Device, device, StringComparison.OrdinalIgnoreCase))?.Label
                ?? "Saved selection (unavailable)";
        }

        private sealed class DevicePicker
        {
            internal readonly ComboBox Choice = new() { MinWidth = 220 };
            internal required Button Reload;
            internal required TextBlock Status;
            internal required Border Warning;
            internal required FeedbackDeviceKind Kind;
            internal required Action Render;
            internal IReadOnlyList<CatalogDevice>? Listed;
            internal string? NameOf(string? id) =>
                Listed?.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))?.Name;
        }

        private DevicePicker Device(GroupUi group, Panel parent, string label, FeedbackDeviceKind deviceKind, string help,
            string defaultName, string unavailableId, Func<string?> read, Func<string?, bool> write)
        {
            bool available = host.Devices.Available;
            string id = label.Replace(" ", "");
            var reload = Plain("Refresh", id + ":Refresh", "NtButtonSmall");
            reload.Content = IconWords(reload, FeedbackIcons.Refresh, "Refresh");
            AutomationProperties.SetName(reload, "Refresh " + label.ToLower(CultureInfo.CurrentCulture) + " list");
            var status = Text(available ? "Not listed yet." : "Device lists are available only with the live recorder.",
                "Fg3", 12, FontWeights.Normal);
            AutomationProperties.SetAutomationId(status, available ? id + ":Status" : unavailableId);
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            status.VerticalAlignment = VerticalAlignment.Center;
            var warning = Callout(FeedbackIcons.Alert, "Warn", deviceKind == FeedbackDeviceKind.Display
                ? "The saved display isn’t connected. It stays selected and the main display is used until it returns."
                : "The saved output isn’t connected. It stays selected; the sound does not play until it returns.", id + ":Unavailable");
            warning.Visibility = Visibility.Collapsed;

            DevicePicker picker = null!;
            string?[] ids = [];
            bool changing = false;
            void Render()
            {
                changing = true;
                try
                {
                    string? selected = string.IsNullOrWhiteSpace(read()) ? null : read();
                    var items = new List<(string? Id, string Name)> { (null, defaultName) };
                    items.AddRange(picker.Listed?.Select(d => ((string?)d.Id, d.Name)) ?? []);
                    bool missing = !items.Any(x => StringComparer.OrdinalIgnoreCase.Equals(x.Id, selected));
                    if (missing)
                        items.Add((selected, picker.Listed == null ? "Saved selection (not checked yet)" : "Saved selection (unavailable)"));
                    ids = items.Select(x => x.Id).ToArray();
                    picker.Choice.ItemsSource = items.Select(x => x.Name).ToArray();
                    picker.Choice.SelectedIndex = Array.FindIndex(ids, x => StringComparer.OrdinalIgnoreCase.Equals(x, selected));
                    warning.Visibility = missing && picker.Listed != null ? Visibility.Visible : Visibility.Collapsed;
                }
                finally { changing = false; }
            }
            picker = new DevicePicker { Reload = reload, Status = status, Warning = warning, Kind = deviceKind, Render = Render };
            AutomationProperties.SetAutomationId(picker.Choice, id);
            AutomationProperties.SetName(picker.Choice, label);
            AutomationProperties.SetHelpText(picker.Choice, help);
            picker.Choice.IsEnabled = reload.IsEnabled = available;
            if (!available) Explain(reload, "Device lists are available only with the live recorder.");
            picker.Choice.SelectionChanged += (_, _) =>
            {
                int index = picker.Choice.SelectedIndex;
                // The stand-in for a missing choice is not itself a new choice.
                bool real = index >= 0 && index < ids.Length && (ids[index] == null ||
                    picker.Listed?.Any(d => StringComparer.OrdinalIgnoreCase.Equals(d.Id, ids[index])) == true);
                if (!changing && !refreshing && real) write(ids[index]);
            };
            reload.Click += (_, _) => { if (host.Devices.Available) _ = ListDevices(deviceKind); };
            updates.Add(Render);

            var row = new WrapPanel();
            picker.Choice.Margin = new Thickness(0, 0, 8, 0);
            reload.Margin = new Thickness(0, 0, 10, 0);
            row.Children.Add(picker.Choice);
            row.Children.Add(reload);
            row.Children.Add(status);
            var layout = new StackPanel();
            layout.Children.Add(Words(label, help, FontWeights.Medium));
            row.Margin = new Thickness(0, 8, 0, 0);
            layout.Children.Add(row);
            warning.Margin = new Thickness(0, 8, 0, 0);
            layout.Children.Add(warning);
            Put(group, parent, layout, $"{label} {help} Refresh", false);
            return picker;
        }

        private async Task ListDevices(FeedbackDeviceKind deviceKind)
        {
            if (!host.Devices.Available) return;
            bool display = deviceKind == FeedbackDeviceKind.Display;
            var pickers = display ? displayPickers.ToArray() : outputPicker == null ? [] : [outputPicker];
            int request = display ? ++displayRequest : ++outputRequest;
            foreach (var picker in pickers)
            {
                picker.Status.Text = "Listing connected devices…";
                picker.Status.SetResourceReference(TextBlock.ForegroundProperty,"Fg3");
                AutomationProperties.SetItemStatus(picker.Status,"");
                picker.Reload.IsEnabled = false;
            }
            IReadOnlyList<CatalogDevice>? listed = null;
            try { listed = await host.Devices.ListAsync(deviceKind, CancellationToken.None); }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Settings, "Feedback device enumeration failed", ex); }
            if (request != (display ? displayRequest : outputRequest)) return;
            foreach (var picker in pickers)
            {
                picker.Reload.IsEnabled = true;
                if (listed == null)
                {
                    picker.Status.Text = "⚠ Could not list devices. Saved selection retained.";
                    picker.Status.SetResourceReference(TextBlock.ForegroundProperty,"Err");
                    AutomationProperties.SetItemStatus(picker.Status,"Error");
                    continue;
                }
                picker.Listed = listed;
                string noun = display ? listed.Count == 1 ? "display" : "displays" : listed.Count == 1 ? "output" : "outputs";
                picker.Status.Text = $"{listed.Count} {noun} found · Refresh to retry";
            }
            if (display && listed != null) displays = listed.Select(d => d.Display).OfType<ClipNotificationOverlay.Display>().ToArray();
            Sync();
        }

        // ------------------------------------------------------------ building blocks

        private T Styled<T>(T element, string style) where T : FrameworkElement
        {
            element.Style = (Style)styles[style];
            return element;
        }

        private static Border Surface(UIElement child, double radius, string fill, string? line, Thickness padding)
        {
            var border = new Border { Child = child, CornerRadius = new CornerRadius(radius), Padding = padding };
            border.SetResourceReference(Border.BackgroundProperty, fill);
            if (line != null)
            {
                border.BorderThickness = new Thickness(1);
                border.SetResourceReference(Border.BorderBrushProperty, line);
            }
            return border;
        }

        private GroupUi NewGroup(string label, FrameworkElement root, Panel body, ToggleButton? expansion = null)
        {
            var group = new GroupUi(section, label, root, body) { Expansion = expansion };
            section.Groups.Add(group);
            section.Root.Children.Add(root);
            return group;
        }

        private (GroupUi Group, StackPanel Body) Card(string label, double radius, Thickness padding,
            string fill = "Panel", string line = "Line")
        {
            var body = new StackPanel();
            var root = Surface(body, radius, fill, line, padding);
            root.Margin = new Thickness(0, 0, 0, 12);
            return (NewGroup(label, root, body), body);
        }

        // One searchable row. The shared filter shows it, hides it and draws its divider.
        private Border Put(GroupUi group, Panel parent, UIElement content, string search, bool divider,
            Thickness? padding = null)
        {
            var row = new Border { Child = content, Padding = padding ?? new Thickness(0, 5, 0, 5) };
            row.SetResourceReference(Border.BorderBrushProperty, "Line");
            parent.Children.Add(row);
            group.Rows.Add(new RowUi(row, $"{search} {group.Label} {section.Title}", !divider));
            return row;
        }

        private (GroupUi Group, StackPanel Body) Section(string title, string searchLabel, string id, FeedbackIcons.Icon icon,
            ToggleButton? toggle, Func<string> summary)
        {
            var chevron = Styled(new ToggleButton { IsChecked = true }, "NtChevron");
            AutomationProperties.SetAutomationId(chevron, "NotificationSection:" + id);
            AutomationProperties.SetName(chevron, "Expand " + title);
            var disclosure = Styled(new ToggleButton { IsChecked = true, Padding = new Thickness(14, 12, 4, 12) }, "NtDisclosure");
            AutomationProperties.SetAutomationId(disclosure, "NotificationSection:" + id + ":Title");
            AutomationProperties.SetName(disclosure, title);

            var tile = Surface(Glyph(icon, "Fg2", 16), 8, "Raised2", null, new Thickness(7));
            tile.Margin = new Thickness(0, 0, 12, 0);
            var name = Text(title, "Fg1", 14, FontWeights.SemiBold);
            AutomationProperties.SetHeadingLevel(name, AutomationHeadingLevel.Level3);
            var line = Text("", "Fg3", 12, FontWeights.Normal);
            line.TextWrapping = TextWrapping.NoWrap;
            line.TextTrimming = TextTrimming.CharacterEllipsis;
            AutomationProperties.SetAutomationId(line, "NotificationSection:" + id + ":Summary");
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(name);
            words.Children.Add(line);
            var titleContent = new DockPanel();
            titleContent.Children.Add(tile);
            titleContent.Children.Add(words);
            disclosure.Content = titleContent;
            updates.Add(() => line.Text = summary());

            var heading = new DockPanel { Margin = new Thickness(0, 0, 10, 0) };
            chevron.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(chevron, Dock.Right);
            heading.Children.Add(chevron);
            if (toggle != null)
            {
                toggle.Margin = new Thickness(8, 0, 10, 0);
                DockPanel.SetDock(toggle, Dock.Right);
                heading.Children.Add(toggle);
            }
            heading.Children.Add(disclosure);

            var body = new StackPanel { Margin = new Thickness(14, 4, 14, 14) };
            void Open(bool open)
            {
                chevron.IsChecked = disclosure.IsChecked = open;
                body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            }
            chevron.Checked += (_, _) => Open(true);
            chevron.Unchecked += (_, _) => Open(false);
            disclosure.Checked += (_, _) => Open(true);
            disclosure.Unchecked += (_, _) => Open(false);

            var layout = new StackPanel();
            layout.Children.Add(heading);
            layout.Children.Add(body);
            var root = Surface(layout, 14, "Panel", "Line", new Thickness(0));
            root.Margin = new Thickness(0, 0, 0, 12);
            return (NewGroup(searchLabel, root, body, chevron), body);
        }

        // A collapsed sub-section inside a section body. Search opens it when a row inside matches.
        private StackPanel Drawer(Panel parent, string title, string id, Func<string> value, string search)
        {
            var toggle = Styled(new ToggleButton(), "NtDisclosure");
            AutomationProperties.SetAutomationId(toggle, id);
            AutomationProperties.SetName(toggle, title);
            var current = Text("", "Fg3", 12, FontWeights.Normal);
            current.HorizontalAlignment = HorizontalAlignment.Right;
            current.TextWrapping = TextWrapping.NoWrap;
            current.TextTrimming = TextTrimming.CharacterEllipsis;
            updates.Add(() => current.Text = value());
            var arrow = Glyph(new FeedbackIcons.Icon("M4,6 L8,10 L12,6"), "Fg2", 14);
            arrow.Margin = new Thickness(10, 0, 0, 0);
            var header = new DockPanel();
            var art = Glyph(FeedbackIcons.Display, "Fg1", 14);
            art.Margin = new Thickness(0, 0, 10, 0);
            header.Children.Add(art);
            var name = Text(title, "Fg1", 13, FontWeights.Medium);
            name.Margin = new Thickness(0, 0, 10, 0);
            header.Children.Add(name);
            DockPanel.SetDock(arrow, Dock.Right);
            header.Children.Add(arrow);
            header.Children.Add(current);
            toggle.Content = header;
            var inner = new StackPanel { Margin = new Thickness(12, 0, 12, 10), Visibility = Visibility.Collapsed };
            toggle.Checked += (_, _) => { inner.Visibility = Visibility.Visible; arrow.RenderTransform = new RotateTransform(180, 7, 7); };
            toggle.Unchecked += (_, _) => { inner.Visibility = Visibility.Collapsed; arrow.RenderTransform = Transform.Identity; };
            var layout = new StackPanel();
            layout.Children.Add(toggle);
            layout.Children.Add(inner);
            var surface = Surface(layout, 10, "Raised", "Line", new Thickness(0));
            surface.Margin = new Thickness(0, 6, 0, 6);
            parent.Children.Add(surface);
            bool openedBySearch = false;
            searches.Add(query =>
            {
                bool match = query.Length > 0 && $"{search} {title}".Contains(query, StringComparison.OrdinalIgnoreCase);
                surface.Visibility = query.Length == 0 || match ? Visibility.Visible : Visibility.Collapsed;
                if (match && toggle.IsChecked != true) { toggle.IsChecked = true; openedBySearch = true; }
                else if (query.Length == 0 && openedBySearch) { toggle.IsChecked = false; openedBySearch = false; }
            });
            return inner;
        }

        // Two equal columns that become one; with nothing on the right the left keeps half the width.
        private static (StackPanel Left, StackPanel Right) Columns(Panel parent)
        {
            var columns = new NativeSettingsColumnsPanel { MinColumnWidth = 340, MaxColumns = 2, ColumnGap = 24 };
            var left = new StackPanel();
            var right = new StackPanel();
            columns.Children.Add(left);
            columns.Children.Add(right);
            parent.Children.Add(columns);
            return (left, right);
        }

        private static StackPanel Words(string title, string? help, FontWeight weight)
        {
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(Text(title, "Fg1", 13, weight));
            if (help != null) words.Children.Add(Text(help, "Fg3", 12, FontWeights.Normal));
            return words;
        }

        // A labelled control: beside its label when there is room, below it otherwise.
        private Border Line(GroupUi group, Panel parent, string title, string? help, FrameworkElement control,
            string? search = null, bool stackable = true, bool last = false, FrameworkElement? art = null)
        {
            var layout = new Grid { MinHeight = 34 };
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (art != null)
            {
                art.VerticalAlignment = VerticalAlignment.Center;
                layout.Children.Add(art);
            }
            var words = Words(title, help, FontWeights.Medium);
            Grid.SetColumn(words, 1);
            layout.Children.Add(words);
            Grid.SetColumn(control, 2);
            control.VerticalAlignment = VerticalAlignment.Center;
            control.HorizontalAlignment = HorizontalAlignment.Right;
            control.Margin = new Thickness(12, 0, 0, 0);
            layout.Children.Add(control);
            layout.SizeChanged += (_, e) =>
            {
                if (!e.WidthChanged) return;
                // Switches and badges stay beside their label; wider controls drop below it.
                bool narrow = e.NewSize.Width < (stackable && control is not ToggleButton ? 380 : 260);
                Grid.SetRow(control, narrow ? 1 : 0);
                Grid.SetColumn(control, narrow ? 1 : 2);
                control.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                control.Margin = narrow ? new Thickness(0, 6, 0, 0) : new Thickness(12, 0, 0, 0);
            };
            var row = Put(group, parent, layout, $"{search} {title} {help}", !last);
            return row;
        }

        private static WrapPanel Actions(params Button[] buttons)
        {
            var panel = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            foreach (var button in buttons) panel.Children.Add(button);
            return panel;
        }

        private ToggleButton Switch(string name, string id, string help, Func<bool> read, Func<bool, bool> write)
        {
            var toggle = NativeSettingsView.Toggle(name, id, help, read());
            updates.Add(() => toggle.IsChecked = read());
            toggle.Checked += (_, _) => { if (!refreshing) write(true); };
            toggle.Unchecked += (_, _) => { if (!refreshing) write(false); };
            return toggle;
        }

        private ListBox Segment<T>(string label, string id, T[] values, Func<T> read, Func<T, bool> write, Func<T, string> display)
        {
            var list = Styled(new ListBox(), "NtSegmentList");
            AutomationProperties.SetAutomationId(list, id);
            AutomationProperties.SetName(list, label);
            // A stored value outside the offered set stays visible but is not offered again.
            var items = values.Append(read()).Distinct().ToArray();
            list.ItemsSource = items.Select(display).ToArray();
            updates.Add(() => list.SelectedIndex = Array.IndexOf(items, read()));
            list.SelectionChanged += (_, _) =>
            {
                int index = list.SelectedIndex;
                if (!refreshing && index >= 0 && index < items.Length && values.Contains(items[index])) write(items[index]);
            };
            return list;
        }

        private ListBox Opacity(string label, Func<double> read, Func<double, bool> write) =>
            Segment(label, label.Replace(" ", ""), new[] { .3, .5, .7, .9, 1.0 }, read, write, v => v.ToString("P0", CultureInfo.CurrentCulture));

        private ComboBox Choice<T>(string label, string id, T[] values, Func<T> read, Func<T, bool> write,
            System.Windows.Data.IValueConverter? words = null)
        {
            var combo = new ComboBox { MinWidth = 130 };
            AutomationProperties.SetAutomationId(combo, id);
            AutomationProperties.SetName(combo, label);
            var items = values.Append(read()).Distinct().ToArray();
            if (words != null)
            {
                var text = new FrameworkElementFactory(typeof(TextBlock));
                text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding { Converter = words });
                combo.ItemTemplate = new DataTemplate { VisualTree = text };
            }
            combo.ItemsSource = items.Select(v => v?.ToString() ?? "").ToArray();
            updates.Add(() => combo.SelectedIndex = Array.IndexOf(items, read()));
            combo.SelectionChanged += (_, _) =>
            {
                int index = combo.SelectedIndex;
                if (!refreshing && index >= 0 && index < items.Length && values.Contains(items[index])) write(items[index]);
            };
            return combo;
        }

        // The 3 by 3 grid and the exact selector write the same preference.
        private void Placement(GroupUi group, Panel parent, string label, string help, bool centreAllowed,
            Func<OverlayAnchor> read, Func<OverlayAnchor, bool> write, bool last = false)
        {
            string id = label.Replace(" ", "");
            var grid = new UniformGrid { Rows = 3, Columns = 3 };
            KeyboardNavigation.SetDirectionalNavigation(grid, KeyboardNavigationMode.Contained);
            string groupName = id + Guid.NewGuid().ToString("N");
            foreach (var anchor in Enum.GetValues<OverlayAnchor>())
            {
                var cell = Styled(new RadioButton { GroupName = groupName }, "NtCell");
                AutomationProperties.SetAutomationId(cell, id + ":" + anchor);
                AutomationProperties.SetName(cell, label + ": " + Humanize(anchor.ToString()));
                cell.ToolTip = Humanize(anchor.ToString());
                cell.IsEnabled = centreAllowed || anchor != OverlayAnchor.Center;
                if (!cell.IsEnabled) Explain(cell, "Center is available for the saved image only.");
                updates.Add(() => cell.IsChecked = read() == anchor);
                cell.Click += (_, _) => { if (!refreshing && cell.IsEnabled) write(anchor); };
                grid.Children.Add(cell);
            }
            var surface = Surface(grid, 10, "Sunken", "Line2", new Thickness(6));
            var anchors = Enum.GetValues<OverlayAnchor>().Where(a => centreAllowed || a != OverlayAnchor.Center).ToArray();
            var combo = Choice(label, id, anchors, read, write, new AnchorWordsConverter());
            combo.Margin = new Thickness(0, 8, 0, 0);
            combo.HorizontalAlignment = HorizontalAlignment.Right;
            var controls = new StackPanel();
            controls.Children.Add(surface);
            controls.Children.Add(combo);
            Line(group, parent, "Placement", help, controls, label, last: last);
        }

        private sealed class AnchorWordsConverter : System.Windows.Data.IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
                NativeFeedbackSample.AnchorWords(value as string ?? "");
            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
                System.Windows.Data.Binding.DoNothing;
        }

        private Slider NewSlider(string label, string id, double minimum, double maximum, double small, double large, double width)
        {
            var slider = new Slider
            {
                Minimum = minimum, Maximum = maximum, SmallChange = small, LargeChange = large, Width = width,
                IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center,
            };
            slider.SetResourceReference(FrameworkElement.StyleProperty, "EdScrub");
            AutomationProperties.SetAutomationId(slider, id);
            AutomationProperties.SetName(slider, label);
            return slider;
        }

        // One preference commit per drag, on release; keys and clicks commit at once.
        private void Bind(Slider slider, Action<double> preview, Func<double, bool> commit)
        {
            bool dragging = false;
            slider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => dragging = true), true);
            slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, e) =>
            {
                dragging = false;
                if (e.Canceled) Sync();
                else commit(slider.Value);
            }), true);
            slider.ValueChanged += (_, _) =>
            {
                if (refreshing) return;
                if (dragging) preview(slider.Value);
                else commit(slider.Value);
            };
        }

        // Slider and exact field. The unit beside the field also applies it.
        private void Number(GroupUi group, Panel parent, string label, string shown, string help, double minimum, double maximum,
            double step, string unit, Func<double> read, Func<string, (bool Valid, double Value)> parse, Func<double, bool> write,
            bool last = false)
        {
            string id = label.Replace(" ", "");
            var slider = NewSlider(label, id, minimum, maximum, step, step * 10, 130);
            var box = new TextBox { Width = 64, MinHeight = 28, Margin = new Thickness(10, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(box, id + ":Apply");
            AutomationProperties.SetName(box, label);
            AutomationProperties.SetHelpText(box, help + ". Enter applies; an invalid value is rejected.");
            box.ToolTip = help + ". Enter applies; an invalid value is rejected.";
            var suffix = Text(unit, "Fg2", 12, FontWeights.Normal);
            suffix.Width = 28;
            suffix.VerticalAlignment = VerticalAlignment.Center;
            string Format() => read().ToString("0.##", CultureInfo.CurrentCulture);
            updates.Add(() =>
            {
                slider.Value = read();
                AutomationProperties.SetItemStatus(slider, Format() + " " + unit);
                if (!box.IsKeyboardFocusWithin) box.Text = Format();
            });
            Bind(slider, v => box.Text = v.ToString("0.#", CultureInfo.CurrentCulture), v => write(Math.Round(v, step < 1 ? 1 : 0)));
            void Apply()
            {
                if (box.Text == Format()) return;
                var parsed = parse(box.Text);
                if (parsed.Valid) write(parsed.Value);
                else view.Report(label, false);
                box.Text = Format();
            }
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Apply(); e.Handled = true; } };
            box.LostKeyboardFocus += (_, _) => Apply();
            box.LostFocus += (_, _) => Apply();
            var controls = new StackPanel { Orientation = Orientation.Horizontal };
            controls.Children.Add(slider);
            controls.Children.Add(box);
            controls.Children.Add(suffix);
            Line(group, parent, shown, help, controls, label, last: last);
        }

        private Button Plain(string label, string id, string style)
        {
            var button = Styled(new Button { Content = label }, style);
            button.Margin = new Thickness(0, 0, 8, 6);
            AutomationProperties.SetAutomationId(button, id);
            AutomationProperties.SetName(button, label);
            return button;
        }

        private Button LiveButton(string label, string id, FeedbackIcons.Icon icon, Action? act, string style = "NtButton")
        {
            var button = Plain(label, id, style);
            var content = IconWords(button, icon, label);
            content.Children.Add(KindTag("On display", live: true));
            button.Content = content;
            button.IsEnabled = host.Preview.Available;
            if (!button.IsEnabled) Explain(button, PreviewTooltip);
            // Guarded even when a routed event reaches a disabled button.
            if (act != null) button.Click += (_, _) => { if (button.IsEnabled && host.Preview.Available) act(); };
            return button;
        }

        private static void Explain(FrameworkElement element, string reason)
        {
            element.ToolTip = reason;
            ToolTipService.SetShowOnDisabled(element, true);
            AutomationProperties.SetHelpText(element, reason);
        }

        // The shared picker in this page's button style. Choosing or restoring needs the live host.
        private void Dress(DependencyObject picker)
        {
            foreach (var button in Descendants(picker).OfType<Button>())
            {
                Styled(button, "NtButtonSmall");
                button.Margin = new Thickness(0, 0, 6, 6);
                if (host.Preview.Available) continue;
                button.IsEnabled = false;
                Explain(button, "Choosing a local file requires the admitted live host.");
            }

            static IEnumerable<DependencyObject> Descendants(DependencyObject root)
            {
                foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                {
                    yield return child;
                    foreach (var next in Descendants(child)) yield return next;
                }
            }
        }

        private static TextBlock Follow(Control owner, string value)
        {
            var text = new TextBlock { Text = value, VerticalAlignment = VerticalAlignment.Center };
            text.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(Control.Foreground)) { Source = owner });
            return text;
        }

        private static StackPanel IconWords(Control owner, FeedbackIcons.Icon icon, string value)
        {
            var paths = new List<Path>();
            var art = FeedbackIcons.Create(icon, null, 14, paths);
            foreach (var path in paths)
                path.SetBinding(path.Tag as string == "fill" ? System.Windows.Shapes.Shape.FillProperty : System.Windows.Shapes.Shape.StrokeProperty,
                    new System.Windows.Data.Binding(nameof(Control.Foreground)) { Source = owner });
            art.Margin = new Thickness(0, 0, 6, 0);
            art.VerticalAlignment = VerticalAlignment.Center;
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(art);
            panel.Children.Add(Follow(owner, value));
            return panel;
        }

        private static Viewbox Glyph(FeedbackIcons.Icon icon, string brush, double size)
        {
            var paths = new List<Path>();
            var art = FeedbackIcons.Create(icon, null, size, paths);
            foreach (var path in paths)
                path.SetResourceReference(path.Tag as string == "fill"
                    ? System.Windows.Shapes.Shape.FillProperty : System.Windows.Shapes.Shape.StrokeProperty, brush);
            return art;
        }

        private static void Paint(Viewbox art, Brush brush)
        {
            foreach (var path in ((Canvas)art.Child).Children.OfType<Path>())
                if (path.Tag as string == "fill") path.Fill = brush;
                else path.Stroke = brush;
        }

        private static TextBlock Tag(string value, string tone)
        {
            var tag = new TextBlock { FontSize = 10.5, FontWeight = FontWeights.SemiBold, Padding = new Thickness(7, 1, 7, 2),
                VerticalAlignment = VerticalAlignment.Center };
            tag.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
            tag.SetResourceReference(TextBlock.BackgroundProperty, "Raised2");
            SetTag(tag, value, tone);
            return tag;
        }

        private static void SetTag(TextBlock tag, string value, string tone)
        {
            tag.Text = value;
            tag.SetResourceReference(TextBlock.ForegroundProperty, tone);
        }

        private TextBlock KindTag(string value, bool live)
        {
            var tag = Tag(value, "Fg2");
            tag.Margin = new Thickness(8, 0, 0, 0);
            if (live) updates.Add(() => tag.Foreground = SourceBrush(game: false));
            return tag;
        }

        private static Border Callout(FeedbackIcons.Icon icon, string tone, string value, string id)
        {
            var art = Glyph(icon, tone, 14);
            art.Margin = new Thickness(0, 1, 10, 0);
            art.VerticalAlignment = VerticalAlignment.Top;
            var text = Text(value, tone, 12.5, FontWeights.Normal);
            AutomationProperties.SetAutomationId(text, id);
            var layout = new DockPanel();
            layout.Children.Add(art);
            layout.Children.Add(text);
            return Surface(layout, 10, "Sunken", null, new Thickness(12, 10, 12, 10));
        }

        private static TextBlock Sub(string value) => SubText(value);
    }

    // Validation may await a decoder; it must never write until the UI has
    // rechecked admission and the selected asset against the original snapshot.
    internal FrameworkElement CreateFeedbackAssetPicker(string label, Func<bool> admitted,
        Func<string?> read, Func<string?> pick, Func<string, Task<Func<bool>?>> prepare,
        Func<bool> restore, Action<Action> registerRefresh, Func<string, string>? explain = null,
        string restoreLabel = "Restore default")
    {
        var panel = new StackPanel();
        string id = label.Replace(" ", "");
        var status = Text("", "Fg3", 12, FontWeights.Normal);
        AutomationProperties.SetAutomationId(status, id + ":Status");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        status.Margin = new Thickness(0, 0, 0, 6);
        var choose = ActionButton("Choose local file", id + ":Choose");
        var clear = ActionButton(restoreLabel, id + ":Reset");
        AutomationProperties.SetName(choose, label + ": choose local file");
        AutomationProperties.SetName(clear, label + ": " + restoreLabel.ToLower(CultureInfo.CurrentCulture));
        bool busy = false;
        void Refresh()
        {
            var path = read();
            status.SetResourceReference(TextBlock.ForegroundProperty,"Fg3");
            AutomationProperties.SetItemStatus(status,"");
            status.Text = string.IsNullOrWhiteSpace(path)
                ? label == "Custom image" && !ClipOverlayImage.HasDefault ? "Muninn default unavailable" : "Muninn default"
                : System.IO.Path.GetFileName(path) + " (saved selection)";
        }
        registerRefresh(Refresh);
        Refresh();
        var buttons = new WrapPanel();
        buttons.Children.Add(choose); buttons.Children.Add(clear);
        panel.Children.Add(status); panel.Children.Add(buttons);
        choose.Click += async (_, _) =>
        {
            if (busy || !admitted()) return;
            busy = true;
            panel.IsEnabled = false;
            string? outcome = null;
            try
            {
                var expected = read();
                bool Current() => admitted() && string.Equals(expected, read(), StringComparison.OrdinalIgnoreCase);
                var selected = pick();
                if (selected == null) return;
                if (!Current()) { outcome = "Selection changed or no longer admitted; choose again."; return; }
                var commit = await prepare(selected);
                if (!Current()) { outcome = "Selection changed or no longer admitted; choose again."; return; }
                if (commit == null)
                    outcome = explain == null ? "Asset rejected or not saved."
                        : $"{System.IO.Path.GetFileName(selected)} wasn’t used. {explain(selected)} Previous choice kept.";
                else if (!commit()) outcome = "Asset rejected or not saved.";
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Feedback asset rejected", ex);
                outcome = "Asset rejected.";
            }
            finally
            {
                busy = false; panel.IsEnabled = true; Refresh();
                if (outcome != null){status.Text = "⚠ "+outcome + " " + status.Text;status.SetResourceReference(TextBlock.ForegroundProperty,"Err");AutomationProperties.SetItemStatus(status,"Error");}
            }
        };
        clear.Click += (_, _) =>
        {
            if (busy || !admitted()) return;
            void Rejected(){Refresh();status.Text="⚠ Restore rejected. "+status.Text;status.SetResourceReference(TextBlock.ForegroundProperty,"Err");AutomationProperties.SetItemStatus(status,"Error");}
            try { if (!restore()) Rejected(); else Refresh(); }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Settings, "Feedback restore rejected", ex); Rejected(); }
        };
        return panel;
    }

    internal static ClipOverlayOptions NormalizeFeedbackOverlay(ClipOverlayOptions options)
    {
        var current = options.Migrate().Normalize();
        var image = current.ImageAppearance ?? new();
        var normalizedImage = current.Image();
        return current with { ImageAppearance = image with
        {
            Anchor = normalizedImage.Anchor, Size = normalizedImage.Size, Opacity = normalizedImage.Opacity,
            Seconds = normalizedImage.Seconds, Animation = normalizedImage.Animation
        } };
    }
}
