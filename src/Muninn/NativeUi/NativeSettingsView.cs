using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Muninn.Recording;
using Muninn.Shell;
using Button = System.Windows.Controls.Button;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using RadioButton = System.Windows.Controls.RadioButton;
using ShapePath = System.Windows.Shapes.Path;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace Muninn.NativeUi;

/// <summary>
/// Native Settings workspace. The model and the typed
/// <see cref="AppSettings"/> values seed the controls; callbacks and writes happen only for
/// changes made after construction. Preview mutations are session-only; live
/// recorder effects require the admitted production host.
/// </summary>
internal sealed partial class NativeSettingsView : UserControl
{
    private const double MinTileWidth = 180;
    private const double NarrowWidth = 1000;
    private const double StackedRowWidth = 620;
    private const string AllKey = "all";

    // The model carries no option lists for theme, interface scale or open mode.
    // These tables must agree with the values the host callbacks accept.
    private static readonly (string Value, string Label)[] Themes =
    {
        ("Dark", "Dark"),
        ("Onyx", "Onyx"),
        ("Light", "Light"),
    };

    private static readonly double[] Scales = { 1.0, 1.15, 1.3 };

    private static readonly (string Value, string Label)[] OpenModes =
    {
        ("Watch", "Watch"),
        ("Quick Edit", "Quick Edit"),
        ("Advanced", "Advanced"),
    };


    private static readonly double[] ShareSizes = { 10, 25, 30, 50, 100 };

    private readonly List<SectionUi> sections = new();
    private readonly List<Border> rowBorders = new();
    private readonly Grid root = new();
    private readonly Border sidebar = new() { Width = 220 };
    private readonly Border sidebarSearchSlot = new() { Margin = new Thickness(10, 0, 10, 4) };
    private readonly Border narrowSearchSlot = new();
    private readonly DockPanel narrowBar = new() { Margin = new Thickness(20, 0, 16, 0), Height = 52 };
    private readonly Border scrim = new() { Background = System.Windows.Media.Brushes.Transparent };
    private readonly Button categoriesButton = new() { MaxWidth = 190, MinHeight = 32, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBox search = new() { MaxLength = 128 };
    private readonly ScrollViewer scroller;
    private readonly TextBlock pageTitle = Text("", "Fg1", 22, FontWeights.SemiBold);
    private readonly TextBlock pageDescription = Text("", "Fg2", null, FontWeights.Normal);
    private readonly TextBlock rejection = Text("", "Warn", 12, FontWeights.Normal);
    private readonly StackPanel emptyState = new() { Margin = new Thickness(0, 60, 0, 0) };
    private readonly TextBlock emptyTitle = Text("", "Fg1", 18, FontWeights.SemiBold);

    private string selected = EssentialsKey;
    private readonly Dictionary<string,double> categoryOffsets=new(StringComparer.Ordinal);
    internal sealed record Location(string Category, string Search, double Offset, IReadOnlyDictionary<string,double>? CategoryOffsets=null);
    internal Location RememberLocation()
    {
        if(string.IsNullOrWhiteSpace(search.Text))categoryOffsets[selected]=scroller.VerticalOffset;
        return new(selected,search.Text,scroller.VerticalOffset,new Dictionary<string,double>(categoryOffsets));
    }
    private readonly Action? openGames;
    private readonly Action<string>? setThumbnailSize;
    private readonly Func<string>? getThumbnailSize;
    private readonly Func<CancellationToken,Task<Muninn.Library.NativeStorageUsage>>? readStorage;
    private bool narrow;
    private bool drawerOpen;
    private bool syncing;
    internal event Action? TrashRetentionChanged;

    public NativeSettingsView(
        NativeSettingsModel model,
        Action<string> theme,
        Action<bool> dense,
        Action<double> scale,
        Action<string> openMode,
        Action<int> fps,
        Action<string> overlap, Action? openGames=null,
        Func<string>? getThumbnailSize=null, Action<string>? setThumbnailSize=null,
        Func<CancellationToken,Task<Muninn.Library.NativeStorageUsage>>? readStorage=null,
        NativeSettingsServiceAccess? serviceAccess=null, Location? location=null, SetupGuide? setupGuide=null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(dense);
        ArgumentNullException.ThrowIfNull(scale);
        ArgumentNullException.ThrowIfNull(openMode);
        ArgumentNullException.ThrowIfNull(fps);
        ArgumentNullException.ThrowIfNull(overlap);

        this.openGames=openGames;this.getThumbnailSize=getThumbnailSize;this.setThumbnailSize=setThumbnailSize;
        this.readStorage=readStorage;
        var settings = AppSettings.Current;
        services = serviceAccess ?? LiveServices(settings);

        Focusable = false;
        AutomationProperties.SetName(this, "Settings");

        // Page header, status and the section host.
        var page = new StackPanel { MaxWidth = 840, Margin = new Thickness(20, 16, 16, 48), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(page, "SettingsPage");
        pageTitle.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        pageTitle.Margin = new Thickness(0, 2, 0, 4);
        AutomationProperties.SetHeadingLevel(pageTitle, AutomationHeadingLevel.Level1);
        page.Children.Add(pageTitle);
        page.Children.Add(pageDescription);

        rejection.Margin = new Thickness(0, 8, 0, 0);
        rejection.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(rejection, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(rejection, "SettingsStatus");
        page.Children.Add(rejection);
        InitializeSettingSearch(page);
        BuildEssentials(page, settings);

        BuildRecording(page, model, settings, overlap);
        BuildQuality(page, model, settings, fps);
        BuildCapture(page, settings);
        BuildAudio(page, settings);
        BuildCamera(page,settings);
        BuildHotkeys(page);
        notifications = new NotificationsPage(this, page, settings, FeedbackHostOverride ?? new LiveFeedbackHost());
        BuildStorage(page);
        BuildSharing(page, settings);
        BuildGeneral(page, model, settings, openMode, setupGuide);
        BuildAppearance(page, model, theme, dense, scale);
        ApplySettingsSizing(settings.NativeSettingsScale);
        BuildResourceStatus(page);
        BuildDiagnostics(page);
        BuildLabs(page);
        FinishSections();

        emptyTitle.HorizontalAlignment = HorizontalAlignment.Center;
        var emptyHint = Note("Try “frame”, “audio”, “display” or “storage”.");
        emptyHint.HorizontalAlignment = HorizontalAlignment.Center;
        emptyState.Children.Add(emptyTitle);
        emptyState.Children.Add(emptyHint);
        page.Children.Add(emptyState);

        scroller = new ScrollViewer
        {
            Content = page,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };
        scroller.Background = System.Windows.Media.Brushes.Transparent;
        scroller.PreviewMouseWheel += RouteSettingsWheel;
        AutomationProperties.SetAutomationId(scroller, "SettingsContentScroll");
        scroller.ScrollChanged += (_, e) => { if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0 || e.ViewportWidthChange != 0) ApplyPageGutter(); };
        scroller.SizeChanged += (_, _) => ApplyPageGutter();

        // Sidebar: title, search, categories.
        var nav = new StackPanel { Margin = new Thickness(8, NativeFocusRing.Gutter, 8, 12) };
        NavItem(nav, EssentialsKey, SettingsLayoutText.Get("nav.essentials"), false);
        NavHead(nav, SettingsLayoutText.Get("nav.record"));
        AddNav(nav, "recording", "quality", "capture", "audio", "camera");
        nav.Children.Add(GamesEntry());
        NavHead(nav, SettingsLayoutText.Get("nav.save"));
        AddNav(nav, "hotkeys", "notifications", "storage", "sharing");
        NavHead(nav, "App");
        AddNav(nav, "general", "appearance");
        NavHead(nav, SettingsLayoutText.Get("nav.help"));
        AddNav(nav, "status", "diagnostics", "labs");
        NavItem(nav, AllKey, "All settings", false);

        search.SetResourceReference(StyleProperty, "SearchTextBox");
        search.Tag = "Search settings";
        AutomationProperties.SetName(search, "Search settings");
        AutomationProperties.SetAutomationId(search, "SettingsSearch");
        search.TextChanged += (_, _) =>
        {
            ClearSettingReturn();
            ApplyFilter();
            scroller.ScrollToTop();
        };

        var sideTitle = Text("Settings", "Fg1", 14, FontWeights.SemiBold);
        sideTitle.VerticalAlignment = VerticalAlignment.Center;
        var titleRow = new Border { Height = 48, Padding = new Thickness(14, 12, 10, 6), Child = sideTitle };
        var sideLayout = new DockPanel();
        DockPanel.SetDock(titleRow, Dock.Top);
        DockPanel.SetDock(sidebarSearchSlot, Dock.Top);
        sideLayout.Children.Add(titleRow);
        sideLayout.Children.Add(sidebarSearchSlot);
        if (!NativeWindow.LiveRecorderAllowed)
        {
            var notice = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(8, 8, 8, 12),
                Child = Text(UiText.Get("settings.preview.notice"), "Fg2", 12, FontWeights.Normal),
            };
            notice.SetResourceReference(Border.BackgroundProperty, "Sunken");
            AutomationProperties.SetAutomationId(notice, "SettingsPreviewNotice");
            DockPanel.SetDock(notice, Dock.Bottom);
            sideLayout.Children.Add(notice);
        }
        sideLayout.Children.Add(new ScrollViewer
        {
            Content = nav,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        });
        sidebar.Child = sideLayout;
        sidebar.BorderThickness = new Thickness(0, 0, 1, 0);
        sidebar.CornerRadius=new CornerRadius(12,0,0,0);
        sidebar.SetResourceReference(Border.BackgroundProperty, "WorkspaceSidebar");
        sidebar.SetResourceReference(Border.BorderBrushProperty, "Line");
        AutomationProperties.SetName(sidebar, UiText.Get("settings.categories.open"));
        sidebarSearchSlot.Child = search;

        AutomationProperties.SetAutomationId(categoriesButton, "SettingsCategories");
        categoriesButton.SetResourceReference(StyleProperty,"GhostButton");
        categoriesButton.Content = SettingsLayoutText.Get("nav.essentials");
        categoriesButton.ToolTip = UiText.Get("settings.categories.open");
        AutomationProperties.SetName(categoriesButton, (string)categoriesButton.ToolTip);
        categoriesButton.Click += (_, _) => SetDrawer(!drawerOpen);
        DockPanel.SetDock(categoriesButton, Dock.Left);
        narrowBar.Children.Add(categoriesButton);
        if (!NativeWindow.LiveRecorderAllowed)
        {
            var previewLabel=Text("Preview only","Fg3",12,FontWeights.Normal);
            previewLabel.ToolTip = UiText.Get("settings.preview.notice");
            previewLabel.VerticalAlignment=VerticalAlignment.Center;
            previewLabel.Margin=new Thickness(12,0,0,0);
            DockPanel.SetDock(previewLabel,Dock.Right);
            narrowBar.Children.Add(previewLabel);
        }
        narrowBar.Children.Add(narrowSearchSlot);

        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.Children.Add(narrowBar);
        Grid.SetRow(scroller, 1);
        content.Children.Add(scroller);
        content.SetResourceReference(Panel.BackgroundProperty, "WorkspaceCanvas");

        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(content, 1);
        Grid.SetColumnSpan(scrim, 2);
        Panel.SetZIndex(scrim, 1);
        Panel.SetZIndex(sidebar, 2);
        scrim.MouseLeftButtonDown += (_, e) =>
        {
            SetDrawer(false);
            e.Handled = true;
        };
        root.Children.Add(content);
        root.Children.Add(scrim);
        root.Children.Add(sidebar);
        // The guided tour floats over the whole view; it never takes space in the page.
        Grid.SetColumnSpan(setupCoach, 2);
        Panel.SetZIndex(setupCoach, 3);
        if (setupGuide != null) root.Children.Add(setupCoach);
        root.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged)
                SetNarrow(e.NewSize.Width <= NarrowWidth);
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape)
                return;
            if (drawerOpen)
            {
                SetDrawer(false);
                categoriesButton.Focus();
                e.Handled = true;
            }
            else if (search.IsKeyboardFocusWithin && search.Text.Length > 0)
            {
                search.Clear();
                e.Handled = true;
            }
        };

        ApplyLayoutMode();
        ApplyDensity(model.Dense);
        var category = location is { } saved && guideCategories.ContainsKey(saved.Category) ? saved.Category : EssentialsKey;
        if(location?.CategoryOffsets is {} offsets)foreach(var (key,offset) in offsets)categoryOffsets[key]=offset;
        guideCategories[category].IsChecked = true;
        if (location != null)
        {
            search.Text = location.Search;
            // ScrollViewer applies queued scroll commands during layout and clamps to the new extent.
            scroller.ScrollToVerticalOffset(location.Offset);
        }
        Content = root;
    }

    // ---------------------------------------------------------------- sections

    private void BuildRecording(Panel page, NativeSettingsModel model, AppSettings settings, Action<string> overlap)
    {
        var section = Section(page, "recording", "Recording",
            "Instant replay keeps the last moments in memory. Nothing is written to disk until you save.");

        var replay = Group(section, "Instant replay");
        var enabled = SwitchControl("Instant replay", "Instantreplay", settings.RecordingEnabled, out var enabledToggle);
        bool live=NativeWindow.LiveRecorderAllowed;
        enabledToggle.IsEnabled=live;
        string captureReason=live?InterfaceText.Get("recording.replay.help"):"Read-only. Capture cannot be turned on or off in this preview.";
        ToolTipService.SetShowOnDisabled(enabledToggle,true);enabledToggle.ToolTip=captureReason;AutomationProperties.SetHelpText(enabledToggle,captureReason);
        bool changingMaster=false;
        Action<RecorderState> refreshMaster=_=>Dispatcher.BeginInvoke(new Action(()=>{
            if (!enabledToggle.IsLoaded || changingMaster) return;
            enabledToggle.IsEnabled = NativeWindow.LiveRecorderAllowed;
            if (enabledToggle.IsChecked != settings.RecordingEnabled)
            {
                enabledToggle.IsChecked = settings.RecordingEnabled;
                refreshEssentials?.Invoke();
            }
        }));
        if(live)
        {
            enabledToggle.Loaded+=(_,_)=>{Recorder.Instance.StateChanged-=refreshMaster;Recorder.Instance.StateChanged+=refreshMaster;enabledToggle.IsChecked=settings.RecordingEnabled;};
            enabledToggle.Unloaded+=(_,_)=>Recorder.Instance.StateChanged-=refreshMaster;
        }
        enabledToggle.Click+=async(_,_)=>{
            if(!NativeWindow.LiveRecorderAllowed){enabledToggle.IsChecked=settings.RecordingEnabled;return;}
            changingMaster=true;enabledToggle.IsEnabled=false;
            try{Report("Instant replay",await App.Host!.RequestRecordingEnabledAsync(enabledToggle.IsChecked==true));}
            catch(Exception ex){Log.Failure(DiagnosticCategory.Settings,"Native recording master rejected",ex);Report("Instant replay",false);}
            finally{changingMaster=false;enabledToggle.IsChecked=settings.RecordingEnabled;enabledToggle.IsEnabled=NativeWindow.LiveRecorderAllowed;refreshEssentials?.Invoke();}
        };
        Row(replay,"Instant replay",InterfaceText.Get("recording.replay.help"),enabled,live?null:captureReason);

        string clipLength = live
            ? "How far back Save Clip reaches. Changing the length may restart active replay."
            : "How far back Save Clip reaches. Session preference; no replay buffer runs here.";
        ClipLengthRow(replay, clipLength, settings);


        var saved = Group(section, "Saved clips");
        string overlapHelp = InterfaceText.Get("recording.overlap.help");
        var modes = (model.OverlapModes ?? Array.Empty<string>())
            .Distinct(StringComparer.Ordinal)
            .Select(mode => (mode, mode == "CombineAfterRecording" ? SettingsLayoutText.Get("row.joinAfter")
                : mode == "Separate" ? SettingsLayoutText.Get("row.keepSeparate") : Humanize(mode), true))
            .ToList();
        EnsureCurrent(modes, model.OverlapMode, Humanize(model.OverlapMode));
        Row(saved, "Overlapping saves", overlapHelp, Segments("Overlap mode", overlapHelp, modes, model.OverlapMode,
            (requested, _) =>
            {
                overlap(requested);
                return settings.OverlapMode.ToString();
            }));

        BuildMinimizedGameSuspension(section, Group(section, SettingsLayoutText.Get("row.minimized")), settings);
        var apps = Group(section, "Utility priority");
        BuildDiscordPolicy(apps, settings);
        BuildUtilityRules(apps, settings);
    }

    private static StackPanel UnitInput(TextBox value, string unit, Button apply)
    {
        var label = Text(unit, "Fg2", 12, FontWeights.Normal);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = new Thickness(8, 0, 12, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(value);
        row.Children.Add(label);
        row.Children.Add(apply);
        return row;
    }

    private void BuildMinimizedGameSuspension(SectionUi section,GroupUi group,AppSettings settings)
    {
        var enabled=SwitchControl("Suspend minimized games","SuspendMinimizedGames",settings.SuspendMinimizedGames,out var enabledToggle);
        var linked=SwitchControl("Match replay duration","LinkMinimizedTimeoutToReplay",settings.LinkMinimizedTimeoutToReplay,out var linkToggle);
        var custom=new TextBox{Width=86,Text=Math.Clamp(settings.MinimizedGameTimeoutSeconds,1,MinimizedGameSuspension.MaxCustomSeconds).ToString(CultureInfo.InvariantCulture)};
        AutomationProperties.SetName(custom,"Minimized timeout in seconds");
        AutomationProperties.SetAutomationId(custom,"MinimizedGameTimeoutSeconds");
        var apply=ActionButton("Apply","ApplyMinimizedGameTimeout");
        var input = UnitInput(custom, "seconds", apply);
        var status=Text("","Fg2",12,FontWeights.Normal);status.TextWrapping=TextWrapping.Wrap;
        var controls=new StackPanel();controls.Children.Add(input);controls.Children.Add(status);
        bool updating=false;
        bool Valid()=>int.TryParse(custom.Text,NumberStyles.None,CultureInfo.InvariantCulture,out int seconds)&&MinimizedGameSuspension.ValidCustomSeconds(seconds);
        void Sync()
        {
            updating=true;
            try
            {
                enabledToggle.IsChecked=settings.SuspendMinimizedGames;linkToggle.IsChecked=settings.LinkMinimizedTimeoutToReplay;
                linkToggle.IsEnabled=settings.SuspendMinimizedGames;
                custom.IsEnabled=settings.SuspendMinimizedGames&&!settings.LinkMinimizedTimeoutToReplay;
                bool valid=Valid();
                apply.IsEnabled=custom.IsEnabled&&valid;
                status.Text=!settings.SuspendMinimizedGames?"Suspension disabled.":settings.LinkMinimizedTimeoutToReplay?
                    "Uses your replay duration automatically.":!valid?"Enter 1–3600 seconds.":$"Saved timeout: {MinimizedGameSuspension.TimeoutSeconds(settings)} seconds.";
                string help=apply.IsEnabled?"":status.Text;
                AutomationProperties.SetHelpText(custom,help);
                AutomationProperties.SetHelpText(apply,help);
            }finally{updating=false;}
        }
        enabledToggle.Click+=(_,_)=>{
            if(updating)return;
            Report("Suspend minimized games",NativeSettingCommit.Change(()=>settings.SuspendMinimizedGames,v=>settings.SuspendMinimizedGames=v,enabledToggle.IsChecked==true));
            Sync();
        };
        linkToggle.Click+=(_,_)=>{
            if(updating)return;
            Report("Match replay duration",NativeSettingCommit.Change(()=>settings.LinkMinimizedTimeoutToReplay,v=>settings.LinkMinimizedTimeoutToReplay=v,linkToggle.IsChecked==true));
            Sync();
            ApplyFilter();
        };
        custom.TextChanged+=(_,_)=>{if(!updating)Sync();};
        apply.Click+=(_,_)=>{
            if(!Valid()||!custom.IsEnabled)return;
            int seconds=int.Parse(custom.Text,CultureInfo.InvariantCulture);
            Report("Minimized timeout",NativeSettingCommit.Change(()=>settings.MinimizedGameTimeoutSeconds,v=>settings.MinimizedGameTimeoutSeconds=v,seconds,valid:MinimizedGameSuspension.ValidCustomSeconds));
            custom.Text=settings.MinimizedGameTimeoutSeconds.ToString(CultureInfo.InvariantCulture);Sync();
        };
        Row(group,"Suspend minimized games",InterfaceText.Get("recording.minimized.help"),enabled);
        // The timeout follows the replay length unless it was unlinked; only then is it worth a place on the page.
        var timing=TechnicalGroup(section,"Instant replay",SettingsLayoutText.Get("layout.advanced.minimized"),()=>!settings.LinkMinimizedTimeoutToReplay);
        Row(timing,"Match replay duration","Use the configured replay length as the minimized timeout.",linked);
        Row(timing,"Custom minimized timeout","1 second to 60 minutes. Applies without restarting an active game.",controls);
        timing.Rows[^1] = timing.Rows[^1] with { Available = () => !settings.LinkMinimizedTimeoutToReplay };
        Sync();
    }

    private void BuildQuality(Panel page, NativeSettingsModel model, AppSettings settings, Action<int> fps)
    {
        var section = Section(page, "quality", "Video quality",
            NativeWindow.LiveRecorderAllowed ? InterfaceText.Get("quality.intro") : InterfaceText.Get("quality.intro.preview"));

        BuildRecommendedQuality(Group(section, "Recommended quality", showHeading: false), settings);

        // V2.2: resolution first, then aspect, then the measured recorded-area illustration.
        var picture = Group(section, "Picture");
        var frame = picture;
        var areaSample = new NativeRecordingAreaSample(settings);
        Present(areaSample.Update);
        const string aspectHelp = "Custom ratios record a centred area of the allowed display.";
        const string sizeHelp = "Resolution of recorded video, by its short side.";
        var pictureSize = Select("Picture size", sizeHelp,
            RecordingPresets.Resolutions,
            value => value == 0 ? "Native" : string.Create(CultureInfo.CurrentCulture, $"{value}p"),
            () => settings.RecordResolution, value => settings.RecordResolution = value);
        Row(picture, "Picture size", sizeHelp, pictureSize);

        Row(frame, "Aspect ratio", aspectHelp, Select("Aspect ratio", aspectHelp,
            RecordingPresets.Aspects,
            value => string.IsNullOrEmpty(value) ? "Whole display" : value,
            () => settings.RecordAspect, value => settings.RecordAspect = value));
        var example = new StackPanel();
        var preview = DetailsToggle("AreaPreviewDetails", SettingsLayoutText.Get("row.preview"), areaSample);
        string? previousAspect = null;
        Present(() =>
        {
            if (!string.IsNullOrEmpty(settings.RecordAspect) && previousAspect != settings.RecordAspect)
                preview.IsChecked = true;
            previousAspect = settings.RecordAspect;
        });
        example.Children.Add(preview);
        example.Children.Add(areaSample);
        AddRow(frame, example, "Recorded area example", SettingsLayoutText.Get("row.preview") + " Aspect ratio and picture size on an example display.", visual: true);
        frame.Rows[^1] = frame.Rows[^1] with { Details = preview };
        var details = Group(section, "Motion and detail");
        const string fpsHelp = "Frames per second recorded. Match your game or lower it for a lighter load.";
        var rates = (model.FrameRates ?? Array.Empty<int>())
            .Distinct()
            .Select(rate => (rate, string.Create(CultureInfo.CurrentCulture, $"{rate} fps"), true))
            .ToList();
        EnsureCurrent(rates, model.FrameRate, string.Create(CultureInfo.CurrentCulture, $"{model.FrameRate} fps"));
        var frameRates = Segments("Frame rate", fpsHelp, rates, model.FrameRate,
            (requested, _) =>
            {
                fps(requested);
                return settings.RecordFps;
            }, readCurrent: () => settings.RecordFps);
        HeadedRow(details, "Frame rate", fpsHelp, frameRates);

        const string qualityHelp = "Higher detail makes larger files.";
        var qualities = Enum.GetValues<RecordingQuality>();
        var quality = Select("Recording quality", qualityHelp,
            qualities, RecordingPresets.Label,
            () => settings.RecordQuality, value => settings.RecordQuality = value);
        HeadedRow(details, "Recording quality", qualityHelp, Chooser(quality, ChoiceTiles(quality, "RecordingqualityChoice", "Recording quality",
            qualities.Select(value => (value.ToString(), RecordingPresets.Label(value), RecordingPresets.BasicDetailLabel(value))).ToArray(), 5)));

        var advanced = TechnicalGroup(section, "Advanced encoding", SettingsLayoutText.Get("layout.advanced.encoding"),
            () => RecordingEncoderPreferences.Read(settings) != RecordingEncoderPreferences.Read(SettingDefaults),
            () => encoderNeedsAttention);
        BuildEncoderSettings(advanced, settings);
    }

    private void BuildCapture(Panel page, AppSettings settings)
    {
        var section = Section(page, "capture", "Capture & displays", "Where Muninn is allowed to record, and how.");
        BuildHrimthur(section);

        BoolRow(Group(section, "Cursor", showHeading: false), "Capture cursor", "Include the mouse pointer in recordings.", () => settings.CaptureCursor, value => settings.CaptureCursor = value);
        BuildDisplayPermissions(Group(section, "Displays", showHeading: false), settings);
        EssentialsLink(section, settings);
        // The status line belongs to the switch above it, so both share one card.
        BuildDesktopEligibility(Group(section, "Desktop recording", grouped: true), settings);
        BuildCaptureMethods(Group(section, "Capture Methods"), settings);
    }

    private void BuildAudio(Panel page, AppSettings settings)
    {
        var section = Section(page, "audio", "Audio",
            UiText.Get("appaudio.section"));
        var sources = Group(section, "Sources");
        BuildAudioRouting(sources, settings);
        // The panel supplies separate route, device and apply cards.
        Unframe(sources);
        EssentialsLink(section, settings);
    }

    private void BuildCamera(Panel page,AppSettings settings)
    {
        var section=Section(page,"camera","Camera",NativeWindow.LiveRecorderAllowed ? "Picture-in-picture camera overlay. Off unless you turn it on." : "Picture-in-picture camera overlay. Layout changes stay in this preview session; no camera is listed or opened.");
        BuildCameraSettings(section,settings);
    }

    private void BuildHotkeys(Panel page)
    {
        var section = Section(page, "hotkeys", "Hotkeys", NativeWindow.LiveRecorderAllowed?InterfaceText.Get("hotkeys.intro"):InterfaceText.Get("hotkeys.intro.preview"));
        var group = Group(section, "Recording hotkeys");
        foreach(var (command,label,description) in new[]{
            (RecordingCommand.SaveClip,"Save clip","Save the last moments of your recording."),
            (RecordingCommand.ToggleMaster,"Toggle recording","Turn instant replay on or off."),
            (RecordingCommand.ToggleDesktop,"Toggle desktop recording","Start or stop manual display recording."),
            (RecordingCommand.ToggleRecording,RecordingText.Get("recording.hotkey.label"),RecordingText.Get("recording.hotkey.description")),
            (RecordingCommand.SwitchMonitor,"Switch recording display","Switch the manual-capture display."),
            (RecordingCommand.ToggleCameraVisibility,"Toggle camera visibility","Show or hide the recording camera.")})
        {
            var controls=new StackPanel();var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};controls.Children.Add(buttons);
            var assign=new Button{MinWidth=104};var clear=new Button{Content="Clear",Margin=new Thickness(6,0,0,0)};var reset=new Button{Content="Reset",Margin=new Thickness(6,0,0,0)};
            foreach(var button in new[]{assign,clear,reset}){button.SetResourceReference(FrameworkElement.StyleProperty,button==assign?"GhostButton":"SmallTextActionButton");button.VerticalAlignment=VerticalAlignment.Center;buttons.Children.Add(button);}
            AutomationProperties.SetAutomationId(assign,"HotkeyAssign:"+command);AutomationProperties.SetName(assign,"Change "+label+" shortcut");
            AutomationProperties.SetAutomationId(clear,"HotkeyClear:"+command);AutomationProperties.SetName(clear,"Clear "+label+" shortcut");
            AutomationProperties.SetHelpText(clear,"Clear the assigned shortcut. Unavailable when no shortcut is assigned.");
            ToolTipService.SetShowOnDisabled(clear,true);clear.ToolTip="No shortcut can be cleared when unassigned.";
            AutomationProperties.SetAutomationId(reset,"HotkeyReset:"+command);AutomationProperties.SetName(reset,"Reset "+label+" shortcut");
            var status=Note("");status.Visibility=Visibility.Collapsed;controls.Children.Add(status);
            AutomationProperties.SetAutomationId(status,"HotkeyStatus:"+command);AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
            bool capturing=false;
            void Say(string text){status.Text=text;status.Visibility=text.Length>0?Visibility.Visible:Visibility.Collapsed;}
            void Show()
            {
                var binding=RecordingHotkeys.Read(AppSettings.Current,command);
                assign.Content=Keycaps(binding);clear.IsEnabled=!binding.IsEmpty;
                AutomationProperties.SetItemStatus(assign,binding.IsEmpty?"Not assigned":binding.ToString());
                if (command == RecordingCommand.SaveClip) refreshEssentials?.Invoke();
            }
            void End(){if(capturing&&NativeWindow.LiveRecorderAllowed)App.Host?.CaptureShortcut(null);capturing=false;assign.Tag=null;Show();}
            void Apply(Hotkey value){
                End();
                if(NativeWindow.LiveRecorderAllowed)
                {
                    var registration=App.Host!.SetHotkey(command,value);Show();
                    Say(Muninn.Views.SettingsView.HotkeyMessage(registration));
                    return;
                }
                if(!AppSettings.SaveDisabled||AppSettings.Current.RecordingEnabled||!NativePreviewGate.Allowed()){Say("Preview safety gate rejected change.");return;}
                var result=RecordingHotkeys.Validate(value);
                if(result!=HotkeyRegistration.Registered&&result!=HotkeyRegistration.Unbound){Say(result+" shortcut. Previous binding kept.");return;}
                if(!value.IsEmpty&&Enum.GetValues<RecordingCommand>().Any(c=>c!=command&&RecordingHotkeys.Read(AppSettings.Current,c)==value)){Say("Shortcut already assigned. Previous binding kept.");return;}
                RecordingHotkeys.Write(AppSettings.Current,command,value);Show();Say("Session only; not registered globally.");
            }
            assign.Click+=(_,_)=>{
                if(!assign.Focus())return;
                capturing=true;assign.Tag="NativeHotkeyCapture";assign.Content=Keycap("Press keys...","AccentFg");Say("Esc cancels; Backspace clears.");
                AutomationProperties.SetItemStatus(assign,"Press keys");
                if(NativeWindow.LiveRecorderAllowed)App.Host!.CaptureShortcut(Apply);
            };
            assign.Unloaded+=(_,_)=>{if(capturing)End();};
            assign.LostKeyboardFocus+=(_,_)=>{if(capturing){End();Say("Cancelled.");}};
            assign.PreviewKeyDown+=(_,e)=>{if(!capturing)return;var key=e.Key==Key.System?e.SystemKey:e.Key;if(key==Key.Tab){End();return;}e.Handled=true;if(key==Key.Escape){End();Say("Cancelled.");return;}if(e.IsRepeat||Hotkey.IsModifierKey(key))return;Apply(key==Key.Back&&Keyboard.Modifiers==ModifierKeys.None?default:Hotkey.FromWpf(Keyboard.Modifiers,key));};
            clear.Click+=(_,_)=>Apply(default);reset.Click+=(_,_)=>Apply(RecordingHotkeys.Default(command));Show();
            Row(group,label,description,controls);
        }

        var help=Group(section,UiText.Get("settings.shortcuts.title"));
        AddRow(help,NativeWindow.BuildShortcutGuide(),UiText.Get("settings.shortcuts.guide"),UiText.Get("settings.shortcuts.hint"));
    }

    private void BuildStorage(Panel page)
    {
        var section = Section(page, "storage", "Storage & library",
            "Where clips live, how long deleted ones are kept, and tidy-up tools.");
        var group = Group(section, "Clips folder and exports");
        const string paths = "Folder paths are not shown or changed in this preview.";
        if (NativeWindow.LiveRecorderAllowed) BuildRecordingFolder(group, AppSettings.Current);
        else Unavailable(group, "Clips", null, paths);
        if (AppProfile.IsPersonal && NativeWindow.LiveRecorderAllowed)
            BuildReplayStagingFolder(TechnicalGroup(section, "Clips folder and exports", SettingsLayoutText.Get("layout.advanced.staging"),
                () => AppSettings.Current.ReplayStagingDisabled || AppSettings.Current.ReplayStagingFolder != null), AppSettings.Current);
        Row(group, "Exports", "New exports save beside the original. Use Save As to choose another folder.", null);
        if (NativeWindow.LiveRecorderAllowed)
            BuildExcludedFolders(TechnicalGroup(section, "Clips folder and exports", SettingsLayoutText.Get("layout.advanced.excluded"),
                () => AppSettings.Current.LibraryExclusions is { Length: > 0 }));

        if (AppProfile.IsPersonal && NativeWindow.LiveRecorderAllowed) BuildCompression(section);

        var usage=Group(section,"Storage usage");
        var cards=new StorageUsageCards();
        var status=SubText("");
        status.Visibility=Visibility.Collapsed;
        void Say(string words){status.Text=words;status.Visibility=Visibility.Visible;}
        AutomationProperties.SetAutomationId(status,"StorageUsageResult");
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        status.TextWrapping=TextWrapping.Wrap;
        var measure=ActionButton("Refresh","MeasureStorage");
        measure.IsEnabled=readStorage!=null;
        var breakdown = DetailsToggle("StorageBreakdown", SettingsLayoutText.Get("row.breakdown"), cards);
        HeadedRow(usage,"Verified file lengths",InterfaceText.Get("storage.lengths.help"),
            measure,cards.Summary,status,breakdown,cards);
        usage.Rows[^1] = usage.Rows[^1] with { Details = breakdown };

        var retention=Group(section,"Retention");
        var retentionDays=new[]{0}.Concat(Enumerable.Range(7,24)).ToArray();
        static string RetentionLabel(int days)=>days==0?"Disabled":$"{days} days";
        var keep=Select("Trash retention","Recently Deleted retention",retentionDays,
            RetentionLabel,()=>AppSettings.Current.TrashRetentionDays,v=>AppSettings.Current.TrashRetentionDays=v);
        Row(retention, "Keep deleted clips", InterfaceText.Get("storage.deleted.help"), keep);
        var originalDays=new[]{-1,0,1,7,30};
        var originalKeep=new ComboBox{MinWidth=170,ItemsSource=new[]{"Never","Immediately","1 day","7 days","30 days"},
            SelectedIndex=Array.IndexOf(originalDays,AppSettings.Current.CombinedOriginalRetentionDays)};
        AutomationProperties.SetName(originalKeep,"Combined original retention");
        AutomationProperties.SetAutomationId(originalKeep,"CombinedOriginalRetention");
        bool changingOriginalRetention=false;
        originalKeep.SelectionChanged+=async (_,_)=>{
            if(changingOriginalRetention||originalKeep.SelectedIndex<0)return;
            changingOriginalRetention=true;originalKeep.IsEnabled=false;
            try
            {
                int requested=originalDays[originalKeep.SelectedIndex];
                bool accepted=requested<0||Window.GetWindow(this) is NativeWindow owner&&
                    await owner.ConfirmLibraryOverlayAsync("Automatically delete combined originals?",
                    InterfaceText.Get("storage.originals.confirm"),"Enable automatic deletion");
                if(accepted)accepted=NativeSettingCommit.Change(()=>AppSettings.Current.CombinedOriginalRetentionDays,
                    v=>AppSettings.Current.CombinedOriginalRetentionDays=v,requested);
                Report("Combined original retention",accepted);
            }
            finally{originalKeep.SelectedIndex=Array.IndexOf(originalDays,AppSettings.Current.CombinedOriginalRetentionDays);
                originalKeep.IsEnabled=true;changingOriginalRetention=false;}
        };
        HeadedRow(retention,"Combined original retention",InterfaceText.Get("storage.originals.help"),originalKeep);
        var settings = AppSettings.Current;
        var limit = new TextBox { Width = 110, MaxLength = 10, Text = settings.ClipStorageLimitGB.ToString(CultureInfo.InvariantCulture) };
        AutomationProperties.SetName(limit, "Clip storage limit in GB");
        AutomationProperties.SetAutomationId(limit, "ClipStorageLimitGB");
        var applyLimit = ActionButton("Apply", "ApplyClipStorageLimit");
        var warning = UnitInput(limit, "GB", applyLimit);
        bool ReadLimit(out int value) => int.TryParse(limit.Text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        void RefreshLimit()
        {
            applyLimit.IsEnabled = ReadLimit(out int value) && value != settings.ClipStorageLimitGB;
            AutomationProperties.SetHelpText(limit, ReadLimit(out _) ? "0 turns off the limit." : "Enter a whole number of GB.");
        }
        limit.TextChanged += (_, _) => RefreshLimit();
        applyLimit.Click += (_, _) =>
        {
            if (!ReadLimit(out int value)) return;
            Report("Storage limit", NativeSettingCommit.Change(() => settings.ClipStorageLimitGB, v => settings.ClipStorageLimitGB = v, value));
            limit.Text = settings.ClipStorageLimitGB.ToString(CultureInfo.InvariantCulture);
            RefreshLimit();
        };
        RefreshLimit();
        Row(usage, "Storage limit", InterfaceText.Get("storage.limit.help"), warning);
        const string percentHelp = "Warn when this much of the clip limit remains.";
        var percent = Select("Clip storage warning percent", percentHelp, new[] { 5, 10, 15, 20, 25 },
            n => n + "%", () => settings.ClipStorageWarningPercent, v => settings.ClipStorageWarningPercent = v);
        AutomationProperties.SetAutomationId(percent, "ClipStorageWarningPercent");
        Row(usage, "Low storage warning", percentHelp, percent);
        CancellationTokenSource? running=null;
        bool autoRequested=false, restartOnReturn=false;
        async Task MeasureAsync(){
            if(readStorage==null||running!=null)return;
            using var cts=new CancellationTokenSource();running=cts;measure.IsEnabled=false;
            Say("Measuring verified files...");cards.Reset();
            try
            {
                var result=await readStorage(cts.Token);
                if(cts.IsCancellationRequested){Say("Measurement cancelled.");return;}
                cards.Show(result);
                Say(result.Partial
                    ? $"Partial: {result.UnavailableEntries} unavailable; {Fmt.Size(result.UnverifiedBytes)} unidentified"+(result.Truncated?"; scan limit reached":"")
                    : "Measurement up to date.");
            }
            catch(OperationCanceledException){Say("Measurement cancelled.");}
            catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Storage measurement failed",ex);Say("Storage measurement unavailable. Try again.");}
            finally
            {
                running=null;measure.IsEnabled=readStorage!=null;
                if(restartOnReturn)
                {
                    restartOnReturn=false;
                    if(cards.Summary.IsLoaded&&cards.Summary.IsVisible)await MeasureAsync();
                }
            }
        }
        async Task AutoMeasureAsync()
        {
            if(!cards.Summary.IsLoaded||!cards.Summary.IsVisible||autoRequested)return;
            autoRequested=true;
            if(running!=null){restartOnReturn=running.IsCancellationRequested;return;}
            await MeasureAsync();
        }
        void HideMeasurement(){autoRequested=false;restartOnReturn=false;running?.Cancel();}
        measure.Click+=async(_,_)=>await MeasureAsync();
        cards.Summary.Loaded+=async(_,_)=>await AutoMeasureAsync();
        cards.Summary.IsVisibleChanged+=async(_,_)=>{if(!cards.Summary.IsVisible)HideMeasurement();else await AutoMeasureAsync();};
        cards.Summary.Unloaded+=(_,_)=>HideMeasurement();
    }

    internal static bool ApplyShareDefaults(AppSettings settings,Guid id,double? limit)
    {
        if(!NativeWindow.LiveRecorderAllowed&&(!AppSettings.SaveDisabled||settings.RecordingEnabled))return false;
        var profiles=SharingProfiles.Get(settings);
        if(!profiles.Any(p=>p.Id==id)||limit is double v&&!Muninn.Media.TargetSizeExport.IsValidLimit(v))return false;
        if(limit is double mb)profiles=profiles.Select(p=>p.Id==id?p with{LimitMB=mb}:p).ToArray();
        return SharingProfiles.TrySave(settings,profiles,id);
    }

    private void BuildSharing(Panel page, AppSettings settings)
    {
        var section = Section(page, "sharing", "Sharing",
            "Defaults for Share and Export. Your recordings are never changed by sharing.");
        var order=Group(section,"Sharing profiles");
        BuildShareOrder(order,settings);

        var export=Group(section,"Sharing and export");
        BuildShareFolder(export,settings);
        BoolRow(export,"Motion blur when sharing",InterfaceText.Get("sharing.blur.help"),()=>settings.ShareMotionBlur,value=>settings.ShareMotionBlur=value);
        var mix=TechnicalGroup(section,"Sharing and export",SettingsLayoutText.Get("layout.advanced.mix"),()=>settings.NativeExportMixAudio!=SettingDefaults.NativeExportMixAudio);
        BoolRow(mix,"Mix enabled tracks into one audio stream",InterfaceText.Get("sharing.mix.help"),()=>settings.NativeExportMixAudio,value=>settings.NativeExportMixAudio=value);
        string afterHelp=InterfaceText.Get("sharing.after.help");
        Row(export,"After exporting",afterHelp,Select("After exporting",afterHelp,
            new[]{AppSettings.ExportNothing,AppSettings.ExportReveal,AppSettings.ExportCopy},v=>v,
            ()=>settings.NativeAfterExport,v=>settings.NativeAfterExport=v));
        // Full-width profile list keeps the three add fields in one row.
    }

    private void BuildGeneral(
        Panel page, NativeSettingsModel model, AppSettings settings, Action<string> openMode, SetupGuide? setupGuide)
    {
        var section = Section(page, "general", "General", "Startup, how clips open, and version.");

        var startup = Group(section, "Startup");
        if (services is {} startupAccess)
            BuildStartupBindings(startup, startupAccess);
        else
        {
            Unavailable(startup, "Start with Windows", null, "This preview does not change Windows startup.");
            BoolRow(startup, "Start in tray", "Session preference. Windows startup is not changed.",
                () => settings.StartInTray, value => settings.StartInTray = value);
            const string closeHelp = "Session preference for closing the main window.";
            var close = new List<(bool Value, string Label, bool Enabled)>
            {
                (true, "Keep in tray", true),
                (false, "Exit", true),
            };
            Row(startup, "When you close the window", closeHelp,
                Segments("When you close the window", closeHelp, close, settings.CloseToTray, (requested, _) =>
                {
                    NativeSettingCommit.Change(()=>settings.CloseToTray,v=>settings.CloseToTray=v,requested);
                    return settings.CloseToTray;
                }));
        }

        var library = Group(section, "Opening clips");
        const string openHelp = "Choose how clips open from the library.";
        var modes = OpenModes.Select(option => (option.Value, option.Label, true)).ToList();
        EnsureCurrent(modes, model.OpenMode, Humanize(model.OpenMode));
        Row(library, "Open mode", openHelp, Segments("Open mode", openHelp, modes, model.OpenMode,
            (requested, previous) =>
            {
                if (!OpenModes.Any(option => option.Value == requested))
                    return previous;
                openMode(requested);
                return NativeWindow.LiveRecorderAllowed?settings.NativeOpenMode:requested;
            }));

        BoolRow(library,"Autoplay editor clips",InterfaceText.Get("library.autoplay.help"),
            ()=>settings.GalleryEditorAutoplay,value=>settings.GalleryEditorAutoplay=value);
        var bars = Group(section, SettingsLayoutText.Get("row.bars"));
        BoolRow(bars,UiText.Get("fit.new"),UiText.Get("fit.new.hint"),
            ()=>settings.AutoCropNewRecordings,value=>settings.AutoCropNewRecordings=value);
        BoolRow(bars,UiText.Get("fit.player"),UiText.Get("fit.player.hint"),
            ()=>settings.AutoFitPlayback,value=>settings.AutoFitPlayback=value);
        BoolRow(bars,UiText.Get("fit.hud"),UiText.Get("fit.hud.hint"),
            ()=>settings.AutoFitPreserveOverlays,value=>settings.AutoFitPreserveOverlays=value);
        string editorHelp = InterfaceText.Get("library.editor.help");
        var editor = Select("Default editor mode", editorHelp,
            new[] { AppSettings.QuickEditDefault, AppSettings.AdvancedEditorMode }, value => value,
            () => settings.NativeDefaultEditorMode, value => settings.NativeDefaultEditorMode = value);
        HeadedRow(library, "Default editor mode", editorHelp, Chooser(editor, ChoiceTiles(editor, "DefaulteditormodeChoice", "Default editor mode",
            [(AppSettings.QuickEditDefault, "Quick Edit", "Start a new edit in Quick Edit"),
             (AppSettings.AdvancedEditorMode, "Advanced", "Start a new edit in Advanced")], 2)));
        string exportHelp = InterfaceText.Get("library.export.help");
        var export = Select("Default export action", exportHelp,
            new[] { AppSettings.NewClipExport, AppSettings.ReplaceOriginalExport }, value => value,
            () => settings.NativeDefaultExportAction, value => settings.NativeDefaultExportAction = value);
        HeadedRow(library, "Default export action", exportHelp, Chooser(export, ChoiceTiles(export, "DefaultexportactionChoice", "Default export action",
            [(AppSettings.NewClipExport, "New clip", "Keeps the original clip"),
             (AppSettings.ReplaceOriginalExport, "Replace original", "Uses the reversible replacement flow")], 2)));

        BuildExternalPlayer(Group(section, "Opening clips outside Muninn"), settings);

        var group = Group(section, "Help and troubleshooting");
        var mediaTour = ActionButton(GuideText.Get("tour.media.start"), "StartMediaTourFromSettings");
        mediaTour.Click += async (_, _) =>
        {
            if (Window.GetWindow(this) is NativeWindow owner) await owner.StartMediaTourAsync();
        };
        Row(group, GuideText.Get("tour.media.name"), GuideText.Get("tour.media.row"), mediaTour);
        if (setupGuide != null)
        {
            var review = ActionButton("Review recording settings", "ReviewNativeGuidedSetup");
            // Row replaces a direct control's margin; inside this stack the button keeps its own.
            review.Margin = new Thickness(0, 4, 0, 4);
            var status = RecordingStatus("NativeSetupReviewStatus");
            var actions = new StackPanel();
            actions.Children.Add(review);
            actions.Children.Add(status);
            Row(group, "Recording preferences", "Review capture, audio, and other recording options.", actions);
            canShowSetupReview = () => settings.ReplayOnboardingCompleted && !setupGuide.Active && !setupGuide.ShowingCompletion;
            setupReviewRow = group.Rows[^1].Root;
            review.Click += async (_, _) =>
            {
                review.IsEnabled = false;
                try
                {
                    status.Text = await setupGuide.ReviewAsync() ? "" : "Could not start guided setup review.";
                }
                finally { review.IsEnabled = true; }
            };
        }

        var about = Group(section, "About");
        var brand = Text("Never lose a memory.", "Fg2", 13, FontWeights.SemiBold);
        AutomationProperties.SetAutomationId(brand, "SettingsBrandTagline");
        Row(about, "Muninn", "Named for Odin's raven, traditionally associated with memory.", brand);
        var creator = Text(ProjectCredits.Creator, "Fg2", 12, FontWeights.Normal);
        AutomationProperties.SetAutomationId(creator, "SettingsCreator");
        Row(about, UiText.Get("settings.about.creator"), null, creator);
        var versionText = Text(Muninn.Updates.AppVersion.InstalledDisplay, "Fg2", 12, FontWeights.Normal);
        AutomationProperties.SetAutomationId(versionText, "SettingsVersion");
        Row(about, "Version", null, versionText);
        BoolRow(about, "Check for updates automatically", "Session preference. No update check is started here.",
            () => settings.CheckForUpdates, value => settings.CheckForUpdates = value);
        Unavailable(about, "Updates", null, "This preview does not contact an update service.", action: true);
    }

    private void BuildAppearance(
        Panel page, NativeSettingsModel model,
        Action<string> theme, Action<bool> dense, Action<double> scale)
    {
        var section = Section(page, "appearance", "Appearance",
            NativeWindow.LiveRecorderAllowed ? "Theme and layout preferences are saved to your profile." : "Theme and layout choices apply to this preview session only.");


        var settings = AppSettings.Current;
        var themes = Group(section, "Theme");
        // Built before the custom editor, which extends the tile refresh.
        AddRow(themes, ThemeTiles(model.Theme, theme), "Theme", "Light Dark Onyx colours", visual: true);


        var custom = Group(section, "Custom theme", showHeading: false, grouped: true);
        // The editor is the costliest part of Settings and rarely seen: build it the first time
        // Appearance, All settings or a search can show it.
        buildThemeEditor = () =>
        {
            BuildCustomThemes(custom, theme);
            ApplyDensity(densityShown);
        };
        // Registered ahead of the shared filter, so the first query already finds the editor.
        search.TextChanged += (_, _) => { if (search.Text.Trim().Length > 0) EnsureThemeEditor(); };
        var layout = Group(section, "Layout");
        densityShown = model.Dense;
        const string densityHelp = "Compact fits more on screen.";
        var densityState = Text(model.Dense ? "Compact" : "Default", "Fg3", 12, FontWeights.Normal);
        densityState.VerticalAlignment = VerticalAlignment.Center;
        densityState.Margin = new Thickness(0, 0, 8, 0);
        var density = Toggle("Dense layout", "Denselayout", densityHelp, model.Dense);
        void DensityChanged(bool value)
        {
            if(syncing)return;
            dense(value);
            bool actual=NativeWindow.LiveRecorderAllowed?AppSettings.Current.NativeDenseLayout:value;
            if(actual!=value){syncing=true;try{density.IsChecked=actual;}finally{syncing=false;}}
            densityState.Text = actual ? "Compact" : "Default";
            ApplyDensity(densityShown = actual);
            Report("Density",actual==value);
        }
        density.Checked += (_, _) => DensityChanged(true);
        density.Unchecked += (_, _) => DensityChanged(false);
        var densityControl = new StackPanel { Orientation = Orientation.Horizontal };
        densityControl.Children.Add(densityState);
        densityControl.Children.Add(density);
        Row(layout, "Density", densityHelp, densityControl);

        const string scaleHelp = "Size of text and controls.";
        var current = NearestKnownScale(model.Scale);
        var scales = Scales
            .Select(value => (value, value.ToString("P0", CultureInfo.CurrentCulture), true))
            .ToList();
        if (double.IsFinite(current) && current > 0)
            EnsureCurrent(scales, current, current.ToString("P0", CultureInfo.CurrentCulture));
        Row(layout, "Interface scale", scaleHelp, Segments("Interface scale", scaleHelp,
            scales.OrderBy(option => option.value).ToList(), current,
            (requested, previous) =>
            {
                if (!double.IsFinite(requested) || requested < 1 || requested > 1.3)
                    return previous;
                scale(requested);
                return NativeWindow.LiveRecorderAllowed?AppSettings.Current.NativeInterfaceScale:requested;
            }));

        BuildSettingsSizing(TechnicalGroup(section, "Workspace text and control size", SettingsLayoutText.Get("row.scales"),
            () => (settings.NativeSettingsScale ?? new InterfaceScale(100, 100)).Normalize() != new InterfaceScale(100, 100)), settings);

        if(getThumbnailSize!=null&&setThumbnailSize!=null)
            BuildThumbnailChoice(layout);
        else Unavailable(layout,"Thumbnail size",null,"Gallery is unavailable.");
        string motionLabel = UiText.Get("settings.motion.label");
        var motion = StatusPill("SettingsReducedMotion", motionLabel, out var state);
        Present(() => state.Text = LayoutMotion.ReducedMotion
            ? UiText.Get("settings.motion.on") : UiText.Get("settings.motion.off"));
        Row(layout, motionLabel, UiText.Get("settings.motion.help"), motion);
    }

    private Action? buildThemeEditor;
    private bool densityShown;

    private void EnsureThemeEditor()
    {
        var build = buildThemeEditor;
        buildThemeEditor = null;
        build?.Invoke();
    }

    private void BuildDiagnostics(Panel page)
    {
        var section = Section(page, "diagnostics", "Diagnostics",
            "Read recording status and manage diagnostic sampling and logs.");

        var connection = Group(section, "Connection");
        var transport = TechnicalGroup(section, "Connection", SettingsLayoutText.Get("layout.advanced.connection"), () => false);
        StatusRow(transport, "Connection", "Native window; no web bridge.", () => "Native");
        StatusRow(connection, "Capabilities", "How changes on these pages are kept.",
            () => NativeWindow.LiveRecorderAllowed ? "Saved settings" : "Session-only settings");
        StatusRow(transport, "Protocol", "The native view does not use a connection protocol.", () => "Not used");
        var logs = Group(section, "Logs");
        if (services is {} diagnosticAccess)
        {
            BuildDiagnosticBindings(section, connection, logs, diagnosticAccess);
            return;
        }

        StatusRow(connection, "Capture", "Recording preference only. Frames, drops and the encoder are not read by this page.",
            () => AppSettings.Current.RecordingEnabled ? "Enabled in settings" : "Off in settings");
        StatusRow(connection, "Last problem", "Problems are not sent to this page.", () => "Not reported");
        Unavailable(connection, "Refresh from Muninn", null,
            "No live refresh. Reopen Settings to read values again.", action: true);
        Unavailable(logs, "Diagnostic bundle", null, "This preview does not create bundles.", action: true);
    }

    // ---------------------------------------------------------------- navigation and layout

    private void NavHead(Panel nav, string label)
    {
        var head = Text(label, "Fg3", 12, FontWeights.SemiBold);
        head.Margin = new Thickness(6, 14, 6, 6);
        AutomationProperties.SetHeadingLevel(head, AutomationHeadingLevel.Level2);
        nav.Children.Add(head);
    }

    private void AddNav(Panel nav, params string[] keys)
    {
        foreach (var key in keys)
        {
            var section = sections.First(item => item.Key == key);
            NavItem(nav, key, PageName(section), section.Planned);
        }
    }

    private RadioButton NavItem(Panel nav, string key, string title, bool planned)
    {
        var item = new RadioButton { Margin = new Thickness(0, 1, 0, 1) };
        item.SetResourceReference(StyleProperty, "SidebarButton");
        item.Content = NavContent(item, key, title, planned ? "Planned" : null);
        AutomationProperties.SetName(item, planned ? title + ", planned" : title);
        AutomationProperties.SetAutomationId(item, "SettingsCategory:" + key);
        // Checked covers keyboard and UI Automation; Click also returns from search to the current category.
        guideCategories[key] = item;
        item.Checked += (_, _) => Select(key);
        item.Click += (_, _) =>
        {
            // Checked has already selected a new category. A click on the current one
            // still exits search, closes the drawer or dismisses the return bar.
            if (selected != key || search.Text.Length > 0 || drawerOpen || settingReturn != null)
                Select(key);
            else
                scroller.ScrollToVerticalOffset(categoryOffsets.GetValueOrDefault(key));
        };
        nav.Children.Add(item);
        return item;
    }

    private Button GamesEntry()
    {
        const string reason = "Open Games & apps in this Muninn window.";
        var item = new Button { IsEnabled = openGames!=null, ToolTip = reason, Margin = new Thickness(0, 1, 0, 1) };
        item.Click+=(_,_)=>{if(item.IsEnabled)openGames?.Invoke();};
        item.SetResourceReference(StyleProperty, "SidebarButton");
        item.Content = NavContent(item, "games", "Games & apps", "\u2192");
        ToolTipService.SetShowOnDisabled(item, true);
        AutomationProperties.SetName(item, "Games & apps");
        AutomationProperties.SetHelpText(item, reason);
        AutomationProperties.SetAutomationId(item, "SettingsCategory:games");
        return item;
    }

    private static DockPanel NavContent(ButtonBase owner, string key, string title, string? tag)
    {
        var content = new DockPanel();
        var icon = CategoryIcon(key);
        icon.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,
            new System.Windows.Data.Binding(nameof(Foreground)) { Source = owner });
        var iconSlot = new Grid { Width = 22, Height = 22, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        iconSlot.Children.Add(icon);
        DockPanel.SetDock(iconSlot, Dock.Left);
        content.Children.Add(iconSlot);
        if (key == "games" && tag is not null)
        {
            var arrow = new ShapePath
            {
                Data = System.Windows.Media.Geometry.Parse("M2,7 H12 M8,3 L12,7 L8,11"),
                Width = 14, Height = 14, Stretch = System.Windows.Media.Stretch.Uniform,
                StrokeThickness = 1.6, StrokeStartLineCap = System.Windows.Media.PenLineCap.Round,
                StrokeEndLineCap = System.Windows.Media.PenLineCap.Round,
                StrokeLineJoin = System.Windows.Media.PenLineJoin.Round,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
                IsHitTestVisible = false,
            };
            arrow.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,
                new System.Windows.Data.Binding(nameof(Foreground)) { Source = owner });
            AutomationProperties.SetAutomationId(arrow, "GamesWorkspaceArrow");
            DockPanel.SetDock(arrow, Dock.Right);
            content.Children.Add(arrow);
        }
        else if (tag is not null)
        {
            var badge = Text(tag, key == "games" ? "Fg2" : "Warn", 11, FontWeights.SemiBold);
            badge.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(badge, Dock.Right);
            content.Children.Add(badge);
        }
        // Inherits the button foreground so hover and selection colours apply.
        content.Children.Add(new TextBlock
        {
            Text = title,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return content;
    }

    private static ShapePath CategoryIcon(string key) => new()
    {
        Data = System.Windows.Media.Geometry.Parse(IconData(key)),
        Width = 16,
        Height = 16,
        Stretch = System.Windows.Media.Stretch.Uniform,
        StrokeThickness = 1.4,
        StrokeLineJoin = System.Windows.Media.PenLineJoin.Round,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        StrokeStartLineCap = System.Windows.Media.PenLineCap.Round,
        StrokeEndLineCap = System.Windows.Media.PenLineCap.Round,
    };

    private static string IconData(string key) => key switch
    {
        EssentialsKey => "M4,6 H20 M4,12 H14 M4,18 H10",
        "recording" => "M12,3 A9,9 0 1 1 11.9,3 Z M12,9 A3,3 0 1 1 11.9,9 Z",
        "quality" => "M4,4 H20 V20 H4 Z M8,4 V20 M16,4 V20 M4,12 H20",
        "capture" => "M3,4 H21 V17 H3 Z M8,21 H16 M12,17 V21",
        "audio" => "M4,9 H8 L13,5 V19 L8,15 H4 Z M16,9 C18,11 18,13 16,15",
        "camera" => "M3,7 H15 V18 H3 Z M15,11 L21,7 V18 L15,14",
        "games" => "M7,7 H17 A5,5 0 0 1 17,17 L14,14 H10 L7,17 A5,5 0 0 1 7,7 Z",
        "hotkeys" => "M3,6 H21 V18 H3 Z M7,10 H8 M11.5,10 H12.5 M16,10 H17 M8,14 H16",
        "notifications" => "M6,17 V10 A6,6 0 0 1 18,10 V17 L20,18 H4 Z M10,21 H14",
        "storage" => "M3,7 H21 V17 H3 Z M7,14 H8 M11,14 H17",
        "sharing" => "M10,5 H5 V19 H19 V14 M14,4 H20 V10 M20,4 L11,13",
        "general" => "M4,7 H20 M4,12 H20 M4,17 H20 M9,5 V9 M15,10 V14 M8,15 V19",
        "appearance" => "M12,3 A9,9 0 1 0 12,21 C15,21 11,15 16,15 H21 V12 C21,7 17,3 12,3 Z",
        "status" => "M3,12 H7 L10,5 L14,19 L17,12 H21",
        "labs" => "M9,3 H15 M10,3 V10 L4,20 H20 L14,10 V3 M8,14 H16",
        "diagnostics" => "M12,3 A9,9 0 1 1 11.9,3 Z M12,11 V17 M12,7 V8",
        _ => "M4,4 H10 V10 H4 Z M14,4 H20 V10 H14 Z M4,14 H10 V20 H4 Z M14,14 H20 V20 H14 Z",
    };

    internal void SelectFromShell(string key)
    {
        if (key == "desktop") key = "capture";
        if (!guideCategories.TryGetValue(key, out var category)) return;
        if (category.IsChecked == true)
            Select(key);
        else
            category.IsChecked = true; // Checked synchronously calls Select.
    }

    private void Select(string key)
    {
        if (!settingJumpActive) ClearSettingReturn();
        if(selected!=key&&string.IsNullOrWhiteSpace(search.Text))categoryOffsets[selected]=scroller.VerticalOffset;
        selected = key;
        if (key is "notifications" or AllKey) notifications.EnsureBuilt();
        if (key is "appearance" or AllKey) EnsureThemeEditor();
        ResetSurfaced();
        RefreshPresentation();
        if (search.Text.Length > 0)
            search.Clear(); // TextChanged applies the filter for the new selection.
        else
            ApplyFilter();
        scroller.ScrollToVerticalOffset(categoryOffsets.GetValueOrDefault(key));
        if (drawerOpen)
        {
            SetDrawer(false);
            categoriesButton.Focus();
        }
    }

    private void ApplyFilter()
    {
        // Opening or closing Advanced for a search must not start a second filter pass.
        bool nested = filtering;
        filtering = true;
        try { FilterRows(); }
        finally { filtering = nested; }
        recordingPageChanged?.Invoke();
    }

    private void FilterRows()
    {
        var query = search.Text.Trim();
        var searching = query.Length > 0;
        if (searching) pendingSettingJump?.Cancel();
        refreshSetupCoach?.Invoke();
        var found = 0;
        // Advanced areas opened only to show matches close again when the search changes or ends.
        ResetSearchExpansions();
        var jumpRows = BuildSettingJumps(query);
        bool essentials = !searching && selected == EssentialsKey;
        essentialsIntro.Visibility = essentials ? Visibility.Visible : Visibility.Collapsed;

        foreach (var section in sections)
        {
            var margin = essentials ? default : new Thickness(0, Carded(section.Key) ? 14 : 0, 0, 0);
            if (section.Root.Margin != margin) section.Root.Margin = margin;
            var sectionHasRow = false;
            var inCategory = selected == AllKey || selected == section.Key;
            foreach (var group in section.Groups)
            {
                var groupHasRow = false;
                var divided = false;
                UpdateTechnicalState(group);
                foreach (var row in group.Rows)
                {
                    bool show = essentials ? IsEssential(group, row)
                        : !group.EssentialsOnly && (searching
                            ? jumpRows.Contains(row) || row.Search.Contains(query, StringComparison.OrdinalIgnoreCase)
                            : inCategory && TechnicalShown(group));
                    if (row.Available?.Invoke() == false || (row.Root == setupReviewRow && canShowSetupReview?.Invoke() != true))
                        show = false;
                    row.Root.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                    if (!show)
                        continue;
                    // A divider separates rows; the first visible row of a card, and the row after an illustration, have none.
                    // A setting on its own card keeps that card's outline.
                    row.Root.BorderThickness = new Thickness(0, divided && row.Root.Parent is not NativeFeedbackPairPanel ? 1 : 0, 0, 0);
                    if (searching && row.Details is { IsChecked: not true } details)
                    {
                        searchExpansions.Add(details);
                        details.IsChecked = true;
                    }
                    divided = !row.Visual;
                    groupHasRow = true;
                    found++;
                }
                if (group.Surface is { } surface)
                {
                    group.Root.Margin = essentials ? default : new Thickness(0, 0, 0, 16);
                    surface.CornerRadius = !essentials ? new CornerRadius(12) : section.Key switch
                    {
                        "recording" => new CornerRadius(12, 12, 0, 0),
                        "general" => new CornerRadius(0, 0, 12, 12),
                        _ => default,
                    };
                    surface.BorderThickness = essentials ? new Thickness(0, section.Key == "recording" ? 0 : 1, 0, 0) : new Thickness(1);
                }
                if (group.Heading is { } heading)
                    heading.Visibility = essentials || group.Rows is [var only] && only.Label == group.Label
                        ? Visibility.Collapsed : Visibility.Visible;
                group.Root.Visibility = groupHasRow ? Visibility.Visible : Visibility.Collapsed;
                if (searching && groupHasRow && group.Expansion is { IsChecked: not true } expansion)
                {
                    searchExpansions.Add(expansion);
                    expansion.IsChecked = true;
                }
                sectionHasRow |= groupHasRow;
            }
            UpdateAdvancedArea(section, searching, inCategory);
            section.Root.Visibility = sectionHasRow ? Visibility.Visible : Visibility.Collapsed;
            section.Heading.Visibility = searching || selected == AllKey ? Visibility.Visible : Visibility.Collapsed;
        }

        var current = sections.FirstOrDefault(section => section.Key == selected);
        string title = selected == EssentialsKey ? SettingsLayoutText.Get("nav.essentials")
            : current is null ? "All settings" : PageName(current);
        categoriesButton.Content = SettingsLayoutText.Format("nav.drawer", title);
        pageDescription.Visibility = Visibility.Visible;
        if (searching)
        {
            pageTitle.Text = $"Results for “{query}”";
            pageDescription.Text = unavailableMatches > 0
                ? SettingsSearchText.Plural("settings.search.summary.unavailable", found, unavailableMatches)
                : SettingsSearchText.Plural("settings.search.summary", found);
        }
        else
        {
            pageTitle.Text = current?.Planned == true ? title + " · Planned" : title;
            pageDescription.Text = current?.Description ?? (selected == EssentialsKey ? SettingsLayoutText.Get("page.essentials")
                : "Every category in one list. Pick a category to narrow it.");
        }
        emptyTitle.Text = $"No settings match “{query}”";
        emptyState.Visibility = searching && found == 0 && settingJumpCard.Visibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetNarrow(bool value)
    {
        if (narrow == value)
            return;
        narrow = value;
        drawerOpen = false;
        var hadFocus = search.IsKeyboardFocusWithin;
        sidebarSearchSlot.Child = null;
        narrowSearchSlot.Child = null;
        (narrow ? narrowSearchSlot : sidebarSearchSlot).Child = search;
        ApplyLayoutMode();
        if (hadFocus)
            Dispatcher.BeginInvoke(new Action(() => search.Focus()));
    }

    private void SetDrawer(bool open)
    {
        drawerOpen = narrow && open;
        ApplyLayoutMode();
        if (drawerOpen)
            Dispatcher.BeginInvoke(new Action(() =>
                sidebar.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))));
    }

    private void ApplyLayoutMode()
    {
        // Narrow widths turn the sidebar into an overlay drawer.
        Grid.SetColumnSpan(sidebar, narrow ? 2 : 1);
        sidebar.HorizontalAlignment = HorizontalAlignment.Left;
        sidebar.Visibility = !narrow || drawerOpen ? Visibility.Visible : Visibility.Collapsed;
        sidebarSearchSlot.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        sidebar.SetResourceReference(Border.BackgroundProperty, narrow ? "WorkspaceDrawer" : "WorkspaceSidebar");
        narrowBar.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
        ApplyPageGutter();
        scrim.Visibility = drawerOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    // The page is centred, and the scrollbar only appears on long pages. Reserve its width when it is
    // hidden so every category starts at the same x instead of shifting by half a scrollbar.
    private void ApplyPageGutter()
    {
        if (scroller.Content is not FrameworkElement page) return;
        // Only spare width is reserved: a page that already fills the viewport keeps its full width.
        double spare = scroller.ActualWidth - 36 - page.MaxWidth;
        double bar = scroller.ComputedVerticalScrollBarVisibility == Visibility.Visible ? 0 : Math.Clamp(spare, 0, SettingsScrollBarWidth);
        var margin = new Thickness(20, narrow ? 0 : 16, 16 + bar, 48);
        if (page.Margin != margin) page.Margin = margin;
    }

    private const double SettingsScrollBarWidth = 12; // Design.xaml ScrollBar Width

    private void ApplyDensity(bool dense)
    {
        var padding = dense ? new Thickness(14, 6, 14, 6) : new Thickness(16, 10, 16, 10);
        foreach (var row in rowBorders)
        {
            row.Padding = padding;
            row.MinHeight = dense ? 40 : 48;
        }
    }

    // ---------------------------------------------------------------- building blocks

    private static string PageCopy(string key, string fallback)
    {
        string copy = SettingsLayoutText.Get("page." + key);
        return copy == "page." + key ? fallback : copy;
    }

    private SectionUi Section(Panel page, string key, string title, string description, bool planned = false)
    {
        description = PageCopy(key, description);
        var body = new StackPanel { Margin = new Thickness(0, Carded(key) ? 14 : 0, 0, 0) };
        var heading = new StackPanel { Margin = new Thickness(0, Carded(key) ? 14 : 28, 0, Carded(key) ? 10 : 0) };
        var headingText = Text(planned ? title + " · Planned" : title, "Fg1", 16, FontWeights.SemiBold);
        AutomationProperties.SetHeadingLevel(headingText, AutomationHeadingLevel.Level2);
        heading.Children.Add(headingText);
        heading.Children.Add(Note(description));
        body.Children.Add(heading);
        page.Children.Add(body);

        var section = new SectionUi(key, title, description, planned, body, heading);
        sections.Add(section);
        return section;
    }

    private static GroupUi Group(SectionUi section, string label, bool showHeading = true, bool grouped = false)
    {
        if ((RowCards(section.Key) || section.Key == "audio" && !showHeading) && !grouped)
        {
            var list = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            var caption = showHeading ? GroupHeading(GroupLabel(label)) : null;
            if (caption != null) list.Children.Add(caption);
            var body = new StackPanel();
            var surface = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Child = body };
            surface.SetResourceReference(Border.BackgroundProperty, "Raised");
            surface.SetResourceReference(Border.BorderBrushProperty, "Line");
            list.Children.Add(surface);
            section.Root.Children.Add(list);
            var groupList = new GroupUi(section, label, list, body) { Heading = caption, Surface = surface };
            section.Groups.Add(groupList);
            return groupList;
        }

        // A Grid host stretches its card to the height of a neighbouring card.
        Panel host = Carded(section.Key) && section.Key != "notifications" ? new Grid() : new StackPanel();
        var heading = Text(label, "Fg1", null, FontWeights.SemiBold);
        heading.Margin = new Thickness(0, 22, 0, 8);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level3);
        var rows = new StackPanel();
        var card = new Border { CornerRadius = new CornerRadius(12), Child = rows };
        card.SetResourceReference(Border.BackgroundProperty, "Raised");
        if (Carded(section.Key))
        {
            var cardContent = new StackPanel();
            heading.Margin = new Thickness(16, 12, 16, 4);
            if (showHeading) cardContent.Children.Add(heading);
            card.Child = null;
            cardContent.Children.Add(rows);
            card.Child = cardContent;
            card.BorderThickness = new Thickness(1);
            card.SetResourceReference(Border.BorderBrushProperty, "Line");
            host.Margin = new Thickness(0, 0, 0, 12);
            host.Children.Add(card);
        }
        else
        {
            if (showHeading) host.Children.Add(heading);
            host.Children.Add(card);
        }
        section.Root.Children.Add(host);

        var group = new GroupUi(section, label, host, rows);
        section.Groups.Add(group);
        return group;
    }

    private void AddRow(GroupUi group, UIElement child, string label, string? description, bool visual = false)
    {
        var border = new Border { Child = child, MinHeight=60 };
        border.SetResourceReference(Border.BorderBrushProperty, "Line");
        rowBorders.Add(border);
        group.Body.Children.Add(border);
        group.Rows.Add(new RowUi(border, $"{label} {description} {group.Label} {group.Section.Title} {PageName(group.Section)} {GroupLabel(group.Label)} {DisplayLabel(label)}", visual, Label: label));
    }

    private static NativeSettingsInfoButton HelpButton(GroupUi group, string label, string description) =>
        new($"SettingHelp:{group.Section.Key}:{label}", SettingsLayoutText.Format("row.help", DisplayLabel(label)), description);

    private void Row(
        GroupUi group, string label, string? description, FrameworkElement? control,
        string? reason = null, string? tag = null)
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = new WrapPanel();
        title.Children.Add(Text(DisplayLabel(label), "Fg1", null, RowTitleWeight(group)));
        if (tag is not null)
        {
            var badge = Text(tag, "Fg3", 11, FontWeights.SemiBold);
            badge.Margin = new Thickness(8, 1, 0, 0);
            title.Children.Add(badge);
        }
        words.Children.Add(title);
        if (!string.IsNullOrWhiteSpace(description))
        {
            string? help = label switch
            {
                "Instant replay" => NativeWindow.LiveRecorderAllowed ? "row.replayHelp" : "",
                "Capture cursor" => "row.cursorHelp",
                "Overlapping saves" => "row.overlapHelp",
                "Suspend minimized games" => "row.suspendHelp",
                "Save clip" or "Start with Windows" or "Match replay duration" or "Toggle recording"
                    or "Toggle desktop recording" or "Switch recording display" or "Toggle camera visibility"
                    or "After exporting" or "Start in tray" or "When you close the window" or "Open mode" or "Autoplay editor clips" or "Density" or "Picture size" or "Interface scale" => "",
                _ => null,
            };
            string? line = ShortHelp(label);
            if (line != null)
            {
                string words2 = SettingsLayoutText.Get(line);
                if (description != words2) title.Children.Add(HelpButton(group, label, description));
                words.Children.Add(SubText(words2));
            }
            else if (help != null)
            {
                title.Children.Add(HelpButton(group, label, description));
                if (help.Length > 0) words.Children.Add(SubText(SettingsLayoutText.Get(help)));
            }
            else words.Children.Add(SubText(description));
        }
        if (reason is not null)
            words.Children.Add(SubText(reason));

        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(words);

        if (control is { } element)
        {
            element.MaxWidth = 440;
            layout.Children.Add(element);
            void Place(bool stacked)
            {
                Grid.SetRow(element, stacked ? 1 : 0);
                Grid.SetColumn(element, stacked ? 0 : 1);
                Grid.SetColumnSpan(element, stacked ? 2 : 1);
                element.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                element.VerticalAlignment = VerticalAlignment.Center;
                element.Margin = stacked ? new Thickness(0, 8, 0, 0) : new Thickness(20, 0, 0, 0);
            }
            Place(false);
            // Switches and short badges stay beside their label in half-width cards.
            var compact = element is StackPanel { Orientation: Orientation.Horizontal } or Border { Child: TextBlock };
            var stackBelow = group.Section.Key == "notifications" ? 325
                : compact && Carded(group.Section.Key) ? 280 : StackedRowWidth;
            layout.SizeChanged += (_, e) =>
            {
                if (e.WidthChanged)
                    Place(e.NewSize.Width < stackBelow);
            };
        }

        AddRow(group, layout, label, description);
    }

    private static string? ShortHelp(string label) => label switch
    {
        "Instant replay" => NativeWindow.LiveRecorderAllowed ? "help.replay" : null,
        "Overlapping saves" => "help.overlap",
        "Suspend minimized games" => "help.suspend",
        "Match replay duration" => "help.match",
        "Save clip" => "help.saveClip",
        "Start or stop recording" => "help.record",
        "Capture cursor" => "help.cursor",
        "Motion blur when sharing" => "help.blur",
        "Mix enabled tracks into one audio stream" => "help.mix",
        "Exports" => "help.exports",
        "Discord clips" => "help.discord",
        "Keep deleted clips" => "help.deleted",
        "Storage limit" => "help.limit",
        "Start in tray" => NativeWindow.LiveRecorderAllowed ? "help.startTray" : null,
        _ when label == UiText.Get("fit.new") => "help.cropNew",
        _ when label == UiText.Get("fit.hud") => "help.hud",
        _ when label == UiText.Get("desktop.replay.label") => "help.desktop",
        _ when label == GuideText.Get("tour.media.name") => "help.tour",
        "Automatic fallback" => "help.fallback",
        _ => null,
    };

    private void Unavailable(
        GroupUi group, string label, string? description, string reason,
        bool action = false)
    {
        var id = "SettingsUnavailable:" + label.Replace(" ", "");
        FrameworkElement control;
        if (action)
        {
            var button = new Button { Content = "Unavailable", IsEnabled = false, ToolTip = reason };
            ToolTipService.SetShowOnDisabled(button, true);
            AutomationProperties.SetName(button, label + ", unavailable");
            AutomationProperties.SetHelpText(button, reason);
            AutomationProperties.SetAutomationId(button, id);
            control = button;
        }
        else
        {
            var words = Text("Unavailable", "Fg3", 11, FontWeights.SemiBold);
            AutomationProperties.SetName(words, label + ", unavailable");
            AutomationProperties.SetHelpText(words, reason);
            AutomationProperties.SetAutomationId(words, id);
            var pill = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 2, 8, 3),
                Child = words,
                ToolTip = reason,
            };
            pill.SetResourceReference(Border.BackgroundProperty, "Panel");
            control = pill;
        }
        Row(group, label, description, control, reason);
    }

    private static RadioButton SegmentButton(string label)
    {
        var button = new RadioButton { Content = label };
        button.SetResourceReference(StyleProperty, "SegmentButton");
        return button;
    }

    private static Border SegmentHost(UIElement child)
    {
        var host = new Border { Child = child };
        host.SetResourceReference(StyleProperty, "SegmentHost");
        return host;
    }

    // commit(requested, previous) returns the value actually in effect, so a rejected
    // choice is never left looking selected.
    private FrameworkElement Segments<T>(
        string title,
        string description,
        IReadOnlyList<(T Value, string Label, bool Enabled)> options,
        T initial,
        Func<T, T, T> commit,
        Func<T, string>? caption = null, Func<T>? readCurrent = null)
    {
        if (options.Count == 0)
            return Text("No options are available.", "Fg3", 12, FontWeights.Normal);

        // Radio buttons sharing a parent panel form one exclusive group.
        // With captions the same choices are compact tiles; identity and commit are unchanged.
        Panel panel = caption is null ? new WrapPanel()
            : new NativeSettingsColumnsPanel { MinColumnWidth = 96, MaxColumns = 7, ColumnGap = 8, RowGap = 8 };
        KeyboardNavigation.SetDirectionalNavigation(panel, KeyboardNavigationMode.Contained);
        var buttons = new List<(T Value, RadioButton Button)>();
        var current = initial;
        var comparer = EqualityComparer<T>.Default;

        foreach (var (value, label, enabled) in options)
        {
            var button = caption is null ? SegmentButton(label) : ChoiceTile(label, caption(value));
            button.IsEnabled = enabled;
            AutomationProperties.SetName(button, $"{title}: {label}");
            AutomationProperties.SetAutomationId(button, title.Replace(" ", "") + ":" + value);
            AutomationProperties.SetHelpText(button, description);

            // Seed before subscribing so initialization never invokes a callback.
            button.IsChecked = comparer.Equals(value, initial);
            button.Checked += (_, _) =>
            {
                if (syncing)
                    return;
                var actual = commit(value, current);
                current = actual;
                var accepted = comparer.Equals(actual, value);
                if (!accepted)
                {
                    syncing = true;
                    try
                    {
                        foreach (var (other, candidate) in buttons)
                            candidate.IsChecked = comparer.Equals(other, actual);
                    }
                    finally
                    {
                        syncing = false;
                    }
                }
                Report(title, accepted);
            };
            buttons.Add((value, button));
            panel.Children.Add(button);
        }

        if (readCurrent != null)
            Present(() =>
            {
                var actual = readCurrent();
                current = actual;
                bool previousSync = syncing;
                syncing = true;
                try { foreach (var (value, button) in buttons) button.IsChecked = comparer.Equals(value, actual); }
                finally { syncing = previousSync; }
            });
        return caption is null ? SegmentHost(panel) : panel;
    }

    private ComboBox Select<T>(
        string title,
        string description,
        IReadOnlyList<T> presets,
        Func<T, string> label,
        Func<T> read,
        Action<T> write)
    {
        var comparer = EqualityComparer<T>.Default;
        var id = title.Replace(" ", "");
        var values = presets.Distinct().ToList();
        var initial = read();
        // A stored value outside the presets stays visible but cannot be chosen again.
        var custom = !values.Contains(initial);
        if (custom)
            values.Add(initial);

        var combo = new ComboBox { MinWidth = 170 };
        AutomationProperties.SetName(combo, title);
        AutomationProperties.SetAutomationId(combo, id);
        AutomationProperties.SetHelpText(combo, description);
        for (var i = 0; i < values.Count; i++)
        {
            var isCustom = custom && i == values.Count - 1;
            var text = initialLabel(values[i], isCustom);
            var item = new ComboBoxItem { Content = text, IsEnabled = !isCustom };
            AutomationProperties.SetName(item, $"{title}: {text}");
            AutomationProperties.SetAutomationId(item, id + ":" + values[i]);
            combo.Items.Add(item);
        }

        combo.SelectedIndex = values.FindIndex(value => comparer.Equals(value, initial));
        combo.SelectionChanged += (_, _) =>
        {
            var index = combo.SelectedIndex;
            if (syncing || index < 0 || index >= values.Count)
                return;
            var requested = values[index];
            if (presets.Contains(requested))
                NativeSettingCommit.Change(read,write,requested,RecordingPreference(title));
            var actual = read();
            var accepted = comparer.Equals(actual, requested);
            if (!accepted)
            {
                syncing = true;
                try
                {
                    combo.SelectedIndex = values.FindIndex(value => comparer.Equals(value, actual));
                }
                finally
                {
                    syncing = false;
                }
            }
            Report(title, accepted);
        };
        if (title is "Picture size" or "Recording quality")
            Present(() =>
            {
                int index = values.FindIndex(value => comparer.Equals(value, read()));
                if (index < 0 || combo.SelectedIndex == index) return;
                bool previousSync = syncing;
                syncing = true;
                try { combo.SelectedIndex = index; }
                finally { syncing = previousSync; }
            });
        return combo;

        string initialLabel(T value, bool isCustom)
        {
            if (!isCustom)
                return label(value);
            var text = label(value);
            return (string.IsNullOrWhiteSpace(text) ? "Unnamed" : text) + " (current)";
        }
    }

    private static bool RecordingPreference(string name)=>name is "Clip length" or "Picture size" or "Aspect ratio" or "Recording quality" or "NVENC preset" or "Capture cursor" or "Record microphone" or "Separate microphone tracks" or "Mirror camera" or "Crop camera to frame";
    private void Report(string title, bool accepted)
    {
        rejection.Text = accepted ? "" : $"{title} was not changed. The value in effect is shown.";
        rejection.Visibility = accepted ? Visibility.Collapsed : Visibility.Visible;
        // Previews and summaries follow the value in effect, including after a rollback.
        RefreshPresentation();
        if(title=="Trash retention")TrashRetentionChanged?.Invoke();
        if (!accepted)
            UIElementAutomationPeer.CreatePeerForElement(rejection)?
                .RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private static ToggleButton Toggle(string name, string id, string description, bool current)
    {
        var toggle = new ToggleButton { IsChecked = current };
        toggle.SetResourceReference(StyleProperty, "MuninnSettingsSwitch");
        AutomationProperties.SetName(toggle, name);
        AutomationProperties.SetAutomationId(toggle, id);
        AutomationProperties.SetHelpText(toggle, description);
        return toggle;
    }

    // A switch preceded by its On/Off wording.
    private static StackPanel SwitchControl(string name, string id, bool current, out ToggleButton toggle)
    {
        var state = Text(current ? "On" : "Off", "Fg3", 12, FontWeights.Normal);
        state.VerticalAlignment = VerticalAlignment.Center;
        state.Margin = new Thickness(0, 0, 8, 0);
        var created = Toggle(name, id, "", current);
        created.Checked += (_, _) => state.Text = "On";
        created.Unchecked += (_, _) => state.Text = "Off";
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 2, 2) };
        panel.Children.Add(state);
        panel.Children.Add(created);
        toggle = created;
        return panel;
    }

    private StackPanel BoundSwitch(string name, string description, Func<bool> read, Action<bool> write)
    {
        var panel = SwitchControl(name, name.Replace(" ", ""), read(), out var toggle);
        AutomationProperties.SetHelpText(toggle, description);
        void Changed(bool requested)
        {
            if (syncing)
                return;
            NativeSettingCommit.Change(read,write,requested,RecordingPreference(name));
            var actual = read();
            if (actual != requested)
            {
                syncing = true;
                try
                {
                    toggle.IsChecked = actual;
                }
                finally
                {
                    syncing = false;
                }
            }
            Report(name, actual == requested);
        }
        toggle.Checked += (_, _) => Changed(true);
        toggle.Unchecked += (_, _) => Changed(false);
        return panel;
    }

    private void BoolRow(GroupUi group, string label, string description, Func<bool> read, Action<bool> write) =>
        Row(group, label, description, BoundSwitch(label, description, read, write));

    private StackPanel CaptionedSwitch(
        string caption, string name, string description, Func<bool> read, Action<bool> write)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 0, 0, 0) };
        var words = Text(caption, "Fg2", 12, FontWeights.SemiBold);
        words.VerticalAlignment = VerticalAlignment.Center;
        words.Margin = new Thickness(0, 0, 8, 0);
        panel.Children.Add(words);
        panel.Children.Add(BoundSwitch(name, description, read, write));
        return panel;
    }

    private FrameworkElement ThemeTiles(string initial, Action<string> theme)
    {
        var options = Themes.Select(option => (option.Value, option.Label, Enabled: true)).ToList();
        if (initial != "Custom") EnsureCurrent(options, initial, Humanize(initial));

        // The negative margin cancels the outer half of each tile's gutter.
        var tiles = new UniformGrid { Columns = 1, Margin = new Thickness(-4) };
        KeyboardNavigation.SetDirectionalNavigation(tiles, KeyboardNavigationMode.Contained);
        tiles.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged)
                return;
            var columns = Math.Clamp((int)(e.NewSize.Width / MinTileWidth), 1, options.Count);
            if (tiles.Columns != columns)
                tiles.Columns = columns;
        };

        var buttons = new List<(string Value, RadioButton Button)>();
        var current = initial;
        foreach (var (value, label, enabled) in options)
        {
            var body = new StackPanel();
            var preview = ThemePreview(value);
            if (preview is not null)
                body.Children.Add(preview);
            body.Children.Add(Text(label, "Fg1", 12, FontWeights.SemiBold));

            var tile = new RadioButton
            {
                Content = body,
                Margin = new Thickness(4),
                MinHeight = 44,
                IsEnabled = enabled,
            };
            tile.SetResourceReference(StyleProperty, "MuninnSettingsChoiceTile");
            AutomationProperties.SetName(tile, $"Theme: {label}");
            AutomationProperties.SetAutomationId(tile, "Theme:" + value);

            // Seed before subscribing so initialization never invokes a callback.
            tile.IsChecked = value == initial;
            tile.Checked += (_, _) =>
            {
                if (syncing)
                    return;
                theme(value);
                var accepted = AppSettings.Current.Theme == value;
                if (accepted)
                {
                    current = value;
                    refreshThemeTiles?.Invoke();
                }
                else
                {
                    syncing = true;
                    try
                    {
                        foreach (var (other, candidate) in buttons)
                            candidate.IsChecked = other == current;
                    }
                    finally
                    {
                        syncing = false;
                    }
                }
                Report("Theme", accepted);
            };
            buttons.Add((value, tile));
            tiles.Children.Add(tile);
        }

        refreshThemeTiles = () =>
        {
            current = AppSettings.Current.Theme ?? "Dark";
            syncing = true;
            try { foreach (var (value, button) in buttons) button.IsChecked = value == current; }
            finally { syncing = false; }
        };
        return new Border { Child = tiles };
    }

    // Miniature of each theme. These are fixed sample colours, independent of the active theme.
    private static FrameworkElement? ThemePreview(string theme)
    {
        (string Frame, string Side, string Panel)? colours = theme switch
        {
            "Light" => ("#E9E9EC", "#F2F2F4", "#FFFFFF"),
            "Dark" => ("#0E0E10", "#131315", "#19191C"),
            "Onyx" => ("#000000", "#08080A", "#000000"),
            _ => null,
        };
        if (colours is not { } c)
            return null;

        var layout = new Grid { Margin = new Thickness(8) };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var fills = new[] { c.Frame, c.Side, c.Panel };
        for (var i = 0; i < fills.Length; i++)
        {
            var block = new Border
            {
                Background = Fill(fills[i]),
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(0, 0, i < 2 ? 4 : 0, 0),
            };
            Grid.SetColumn(block, i);
            layout.Children.Add(block);
        }
        var accent = new Border
        {
            Background = Fill("#7C3AED"),
            CornerRadius = new CornerRadius(3),
            Width = 30,
            Height = 8,
            Margin = new Thickness(8, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        Grid.SetColumn(accent, 2);
        layout.Children.Add(accent);

        var frame = new Border
        {
            Height = 64,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = Fill(c.Frame),
            Margin = new Thickness(0, 0, 0, 8),
            Child = layout,
        };
        frame.SetResourceReference(Border.BorderBrushProperty, "Line2");
        return frame;
    }

    private static System.Windows.Media.Brush Fill(string colour) =>
        (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromInvariantString(colour)!;

    private static TextBlock Note(string value)
    {
        var note = Text(value, "Fg2", null, FontWeights.Normal);
        note.Margin = new Thickness(0, 3, 0, 0);
        return note;
    }

    private static TextBlock SubText(string value)
    {
        var text = Text(value, "Fg3", 12, FontWeights.Normal);
        text.Margin = new Thickness(0, 2, 0, 0);
        return text;
    }

    private static TextBlock Text(string value, string brushKey, double? size, FontWeight weight)
    {
        var text = new TextBlock
        {
            Text = value,
            FontWeight = weight,
            TextWrapping = TextWrapping.Wrap,
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        text.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        if (size is double fixedSize)
            text.SetResourceReference(TextBlock.FontSizeProperty, SettingsTextKey(fixedSize));
        else
            text.SetResourceReference(TextBlock.FontSizeProperty, "FontBody");
        return text;
    }

    // Keeps an unlisted current value visible and selected instead of showing a different one.
    private static void EnsureCurrent<T>(List<(T Value, string Label, bool Enabled)> options, T current, string label)
    {
        if (current is null || current is string name && string.IsNullOrWhiteSpace(name))
            return;
        if (!options.Any(option => EqualityComparer<T>.Default.Equals(option.Value, current)))
            options.Add((current, label, false));
    }

    private static double NearestKnownScale(double current)
    {
        foreach (var known in Scales)
        {
            if (Math.Abs(known - current) < 0.001)
                return known;
        }
        return current;
    }

    // Display text only; callbacks always receive the original value.
    private static string Humanize(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "Unnamed";
        var characters = new List<char>(value.Length + 4);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c is '-' or '_')
            {
                characters.Add(' ');
                continue;
            }
            if (i > 0 && char.IsUpper(c) && char.IsLower(value[i - 1]))
            {
                characters.Add(' ');
                c = char.ToLower(c, CultureInfo.CurrentCulture);
            }
            characters.Add(c);
        }
        characters[0] = char.ToUpper(characters[0], CultureInfo.CurrentCulture);
        return new string(characters.ToArray());
    }

    private sealed record SectionUi(
        string Key, string Title, string Description, bool Planned, StackPanel Root, FrameworkElement Heading)
    {
        public List<GroupUi> Groups { get; } = new();
        public AdvancedArea? Advanced { get; set; }
    }

    private sealed record GroupUi(SectionUi Section, string Label, FrameworkElement Root, Panel Body)
    {
        public List<RowUi> Rows { get; } = new();
        public System.Windows.Controls.Primitives.ToggleButton? Expansion { get; set; }
        public FrameworkElement? Heading { get; init; }
        public Border? Surface { get; init; }
        public bool EssentialsOnly { get; set; }
        public TechnicalState? Technical { get; set; }
    }

    // Label is the row title as built, used to locate stable setting targets; never shown from here.
    private sealed record RowUi(Border Root, string Search, bool Visual, Func<bool>? Available = null, string? Label = null, ToggleButton? Details = null);
}
