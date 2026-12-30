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
    private const double NarrowWidth = 1032;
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
    private readonly Border sidebar = new() { Width = 248 };
    private readonly Border sidebarSearchSlot = new() { Margin = new Thickness(10, 0, 10, 4) };
    private readonly Border narrowSearchSlot = new();
    private readonly DockPanel narrowBar = new() { Margin = new Thickness(20, 0, 16, 0), Height = 52 };
    private readonly Border scrim = new() { Background = System.Windows.Media.Brushes.Transparent };
    private readonly Button categoriesButton = new() { Width = 32, Height = 32, Padding = new Thickness(0), Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBox search = new() { MaxLength = 128 };
    private readonly ScrollViewer scroller;
    private readonly TextBlock crumbs = Text("", "Fg3", null, FontWeights.Normal);
    private readonly TextBlock pageTitle = Text("", "Fg1", 22, FontWeights.SemiBold);
    private readonly TextBlock pageDescription = Text("", "Fg2", null, FontWeights.Normal);
    private readonly TextBlock rejection = Text("", "Warn", 12, FontWeights.Normal);
    private readonly StackPanel emptyState = new() { Margin = new Thickness(0, 60, 0, 0) };
    private readonly TextBlock emptyTitle = Text("", "Fg1", 18, FontWeights.SemiBold);

    private string selected = "recording";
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
        var page = new StackPanel { MaxWidth = 900, Margin = new Thickness(20, 16, 16, 48), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(page, "SettingsPage");
        pageTitle.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        pageTitle.Margin = new Thickness(0, 2, 0, 4);
        AutomationProperties.SetHeadingLevel(pageTitle, AutomationHeadingLevel.Level1);
        page.Children.Add(crumbs);
        page.Children.Add(pageTitle);
        page.Children.Add(pageDescription);

        rejection.Margin = new Thickness(0, 8, 0, 0);
        rejection.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(rejection, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(rejection, "SettingsStatus");
        page.Children.Add(rejection);
        InitializeSettingSearch(page);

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
        NavItem(nav, AllKey, "All settings", false);
        NavHead(nav, "Capture");
        AddNav(nav, "recording", "quality", "capture", "audio", "camera");
        nav.Children.Add(GamesEntry());
        NavHead(nav, "Feedback");
        AddNav(nav, "notifications");
        NavHead(nav, "Controls");
        AddNav(nav, "hotkeys");
        NavHead(nav, "Library");
        AddNav(nav, "storage", "sharing");
        NavHead(nav, "App");
        AddNav(nav, "appearance", "general", "labs");
        NavHead(nav, "Diagnostics");
        AddNav(nav, "status", "diagnostics");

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
        var glyph = new VIcon("menu",16);
        glyph.SetBinding(VIcon.InkProperty,new System.Windows.Data.Binding(nameof(Control.Foreground)){Source=categoriesButton});
        categoriesButton.Content = glyph;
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
        var category = location is { } saved && guideCategories.ContainsKey(saved.Category) ? saved.Category : "recording";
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
        string captureReason=live?"Enable or disable replay recording. Existing capture permissions still apply.":"Read-only. Capture cannot be turned on or off in this preview.";
        ToolTipService.SetShowOnDisabled(enabledToggle,true);enabledToggle.ToolTip=captureReason;AutomationProperties.SetHelpText(enabledToggle,captureReason);
        bool changingMaster=false;
        Action<RecorderState> refreshMaster=_=>Dispatcher.BeginInvoke(new Action(()=>{
            if(enabledToggle.IsLoaded&&!changingMaster){enabledToggle.IsChecked=settings.RecordingEnabled;enabledToggle.IsEnabled=NativeWindow.LiveRecorderAllowed;}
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
            finally{changingMaster=false;enabledToggle.IsChecked=settings.RecordingEnabled;enabledToggle.IsEnabled=NativeWindow.LiveRecorderAllowed;}
        };
        Row(replay,"Instant replay","Whether recording is enabled in your settings.",enabled,captureReason,live?null:"Read-only");

        string clipLength = live
            ? "How far back Save Clip reaches. Changing the length may restart active replay."
            : "How far back Save Clip reaches. Session preference; no replay buffer runs here.";
        ClipLengthRow(replay, clipLength, settings);
        BuildMinimizedGameSuspension(replay,settings);

        RecordingSummary(section, settings);

        var saved = Group(section, "Saved clips");
        const string overlapHelp = "Keep each save separate or combine verified overlaps after recording ends. Discord clips can combine sooner, once a new save can no longer overlap them. Originals remain available for recovery.";
        var modes = (model.OverlapModes ?? Array.Empty<string>())
            .Distinct(StringComparer.Ordinal)
            .Select(mode => (mode, mode=="CombineAfterRecording"?"After session":Humanize(mode), true))
            .ToList();
        EnsureCurrent(modes, model.OverlapMode, Humanize(model.OverlapMode));
        Row(saved, "Overlapping saves", overlapHelp, Segments("Overlap mode", overlapHelp, modes, model.OverlapMode,
            (requested, _) =>
            {
                overlap(requested);
                return settings.OverlapMode.ToString();
            }));

        var companion = Group(section, "Discord clips");
        BuildDiscordPolicy(companion, settings);
        BuildUtilityRules(Group(section, "Utility priority"), settings);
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

    private void BuildMinimizedGameSuspension(GroupUi group,AppSettings settings)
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
        Row(group,"Suspend minimized games","Window capture holds the last game frame and continues configured audio until timeout. At timeout, game capture stops and unsaved replay is discarded. Applications and Discord are excluded.",enabled);
        Row(group,"Match replay duration","Use the configured replay length as the minimized timeout.",linked);
        Row(group,"Custom minimized timeout","1 second to 60 minutes. Applies without restarting an active game.",controls);
        group.Rows[^1] = group.Rows[^1] with { Available = () => !settings.LinkMinimizedTimeoutToReplay };
        Sync();
    }

    private void BuildQuality(Panel page, NativeSettingsModel model, AppSettings settings, Action<int> fps)
    {
        var section = Section(page, "quality", "Video quality",
            NativeWindow.LiveRecorderAllowed ? "Bigger files do not automatically mean smoother footage. Supported changes are saved." : "Bigger files do not automatically mean smoother footage. These choices apply to this session only.");

        BuildRecommendedQuality(Group(section, "Recommended quality"), settings);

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
        HeadedRow(picture, "Picture size", sizeHelp, pictureSize, ChoiceTiles(pictureSize, "PicturesizeChoice", "Picture size",
            RecordingPresets.Resolutions.Select(value => (
                value.ToString(CultureInfo.InvariantCulture),
                value == 0 ? "Native" : string.Create(CultureInfo.CurrentCulture, $"{value}p"),
                value == 0 ? "Recorded area size" : string.Create(CultureInfo.CurrentCulture, $"Up to {value} px"))).ToArray(), 124, 6));

        Row(frame, "Aspect ratio", aspectHelp, Select("Aspect ratio", aspectHelp,
            RecordingPresets.Aspects,
            value => string.IsNullOrEmpty(value) ? "Whole display" : value,
            () => settings.RecordAspect, value => settings.RecordAspect = value));
        AddRow(frame, areaSample, "Recorded area example", "Aspect ratio and picture size on an example display.", visual: true);
        var details = Group(section, "Motion and detail");
        const string fpsHelp = "Frames per second recorded. Match your game or lower it for a lighter load.";
        var rates = (model.FrameRates ?? Array.Empty<int>())
            .Distinct()
            .Select(rate => (rate, string.Create(CultureInfo.CurrentCulture, $"{rate} fps"), true))
            .ToList();
        EnsureCurrent(rates, model.FrameRate, string.Create(CultureInfo.CurrentCulture, $"{model.FrameRate} fps"));
        HeadedRow(details, "Frame rate", fpsHelp, null, Segments("Frame rate", fpsHelp, rates, model.FrameRate,
            (requested, _) =>
            {
                fps(requested);
                return settings.RecordFps;
            },
            rate => rate > 0 ? string.Create(CultureInfo.CurrentCulture, $"{1000d / rate:0.#} ms") : "", readCurrent: () => settings.RecordFps));

        const string qualityHelp = "Higher detail makes larger files.";
        var qualities = Enum.GetValues<RecordingQuality>();
        var quality = Select("Recording quality", qualityHelp,
            qualities, RecordingPresets.Label,
            () => settings.RecordQuality, value => settings.RecordQuality = value);
        HeadedRow(details, "Recording quality", qualityHelp, quality, ChoiceTiles(quality, "RecordingqualityChoice", "Recording quality",
            qualities.Select(value => (value.ToString(), RecordingPresets.Label(value), RecordingPresets.BasicDetailLabel(value))).ToArray(), 150, 5));

        var advanced = Group(section, "Advanced encoding");
        BuildEncoderSettings(advanced, settings);
        var expansion=new System.Windows.Controls.Primitives.ToggleButton{Content="Show advanced encoding",HorizontalAlignment=HorizontalAlignment.Left};
        AutomationProperties.SetAutomationId(expansion,"AdvancedEncodingExpansion");
        advanced.Expansion=expansion;
        if(advanced.Body.Parent is Panel host)
        {
            host.Children.Insert(host.Children.IndexOf(advanced.Body),expansion);
            expansion.Margin=new Thickness(16,4,16,12);
            advanced.Body.Visibility=Visibility.Collapsed;
            expansion.Checked+=(_,_)=>{advanced.Body.Visibility=Visibility.Visible;expansion.Content="Hide advanced encoding";};
            expansion.Unchecked+=(_,_)=>{advanced.Body.Visibility=Visibility.Collapsed;expansion.Content="Show advanced encoding";};
        }
    }

    private void BuildCapture(Panel page, AppSettings settings)
    {
        var section = Section(page, "capture", "Capture & displays", "Where Muninn is allowed to record, and how.");

        BoolRow(Group(section, "Cursor"), "Capture cursor", "Include the mouse pointer in recordings.", () => settings.CaptureCursor, value => settings.CaptureCursor = value);
        BuildDisplayPermissions(Group(section, "Displays"), settings);
        BuildDesktopEligibility(Group(section, "Desktop recording"), settings);
        BuildHrimthur(section);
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
    }

    private void BuildCamera(Panel page,AppSettings settings)
    {
        var section=Section(page,"camera","Camera",NativeWindow.LiveRecorderAllowed ? "Picture-in-picture camera overlay. Off unless you turn it on." : "Picture-in-picture camera overlay. Layout changes stay in this preview session; no camera is listed or opened.");
        BuildCameraSettings(section,settings);
    }

    private void BuildHotkeys(Panel page)
    {
        var section = Section(page, "hotkeys", "Hotkeys", NativeWindow.LiveRecorderAllowed?"Select a shortcut to register it with Windows. Clear leaves it unbound; Reset restores its default.":"Select a shortcut to change it. Clear leaves it unbound; Reset restores its default. Preview changes are session-only and never register global shortcuts.");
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
        var usage=Group(section,"Storage usage");
        var cards=new StorageUsageCards();
        var status=SubText("Storage usage updates automatically when this section opens.");
        AutomationProperties.SetAutomationId(status,"StorageUsageResult");
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        status.TextWrapping=TextWrapping.Wrap;
        var measure=ActionButton("Refresh","MeasureStorage");
        measure.IsEnabled=readStorage!=null;
        HeadedRow(usage,"Verified file lengths","Shared files are deduplicated by identity. Not allocated disk space or reclaimable bytes. Recovery is not included in the total.",
            measure,cards,status);

        var group = Group(section, "Clips folder and exports");
        const string paths = "Folder paths are not shown or changed in this preview.";
        if (NativeWindow.LiveRecorderAllowed) BuildRecordingFolder(group, AppSettings.Current);
        else Unavailable(group, "Clips", null, paths);
        if (AppProfile.IsPersonal && NativeWindow.LiveRecorderAllowed) BuildReplayStagingFolder(group, AppSettings.Current);
        Row(group, "Exports", "New exports save beside the original. Use Save As to choose another folder.", null);
        if (NativeWindow.LiveRecorderAllowed) BuildExcludedFolders(group);

        var retention=Group(section,"Retention");
        var retentionDays=new[]{0}.Concat(Enumerable.Range(7,24)).ToArray();
        static string RetentionLabel(int days)=>days==0?"Disabled":$"{days} days";
        var keep=Select("Trash retention","Recently Deleted retention",retentionDays,
            RetentionLabel,()=>AppSettings.Current.TrashRetentionDays,v=>AppSettings.Current.TrashRetentionDays=v);
        HeadedRow(retention,"Keep deleted clips","Disabled hides Deleted and stops new retained deletions. Re-enable to recover existing files. Expiry follows the current setting; no automatic deletion.",
            keep,QuickChoices(keep,"TrashretentionChoice","Trash retention",new[]{0,7,14,30}.Select(days=>
                (Array.IndexOf(retentionDays,days),days.ToString(CultureInfo.InvariantCulture),RetentionLabel(days))).ToArray()));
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
                    "This permanently removes redundant originals of new combinations after the selected interval, measured from successful combination. Live extensions keep originals until recording stops. Existing combinations are not silently enrolled. Undo becomes unavailable after cleanup starts.","Enable automatic deletion");
                if(accepted)accepted=NativeSettingCommit.Change(()=>AppSettings.Current.CombinedOriginalRetentionDays,
                    v=>AppSettings.Current.CombinedOriginalRetentionDays=v,requested);
                Report("Combined original retention",accepted);
            }
            finally{originalKeep.SelectedIndex=Array.IndexOf(originalDays,AppSettings.Current.CombinedOriginalRetentionDays);
                originalKeep.IsEnabled=true;changingOriginalRetention=false;}
        };
        HeadedRow(retention,"Combined original retention","Never keeps originals for Undo. Automatic expiry applies to newly published combinations only; referenced media is protected.",originalKeep);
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
        Row(retention, "Storage limit", "New saves must fit within this size, including pending transfers. Counts visible videos in the Clips folder. Set 0 for unlimited.", warning);
        const string percentHelp = "Warn when this much of the clip limit remains.";
        var percent = Select("Clip storage warning percent", percentHelp, new[] { 5, 10, 15, 20, 25 },
            n => n + "%", () => settings.ClipStorageWarningPercent, v => settings.ClipStorageWarningPercent = v);
        AutomationProperties.SetAutomationId(percent, "ClipStorageWarningPercent");
        Row(retention, "Low storage warning", percentHelp, percent);
        CancellationTokenSource? running=null;
        bool autoRequested=false, restartOnReturn=false;
        async Task MeasureAsync(){
            if(readStorage==null||running!=null)return;
            using var cts=new CancellationTokenSource();running=cts;measure.IsEnabled=false;
            status.Text="Measuring verified files...";cards.Reset();
            try
            {
                var result=await readStorage(cts.Token);
                if(cts.IsCancellationRequested){status.Text="Measurement cancelled.";return;}
                cards.Show(result);
                status.Text=result.Partial
                    ? $"Partial: {result.UnavailableEntries} unavailable; {Fmt.Size(result.UnverifiedBytes)} unidentified"+(result.Truncated?"; scan limit reached":"")
                    : "Measurement up to date.";
            }
            catch(OperationCanceledException){status.Text="Measurement cancelled.";}
            catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Storage measurement failed",ex);status.Text="Storage measurement unavailable. Try again.";}
            finally
            {
                running=null;measure.IsEnabled=readStorage!=null;
                if(restartOnReturn)
                {
                    restartOnReturn=false;
                    if(cards.IsLoaded&&cards.IsVisible)await MeasureAsync();
                }
            }
        }
        async Task AutoMeasureAsync()
        {
            if(!cards.IsLoaded||!cards.IsVisible||autoRequested)return;
            autoRequested=true;
            if(running!=null){restartOnReturn=running.IsCancellationRequested;return;}
            await MeasureAsync();
        }
        void HideMeasurement(){autoRequested=false;restartOnReturn=false;running?.Cancel();}
        measure.Click+=async(_,_)=>await MeasureAsync();
        cards.Loaded+=async(_,_)=>await AutoMeasureAsync();
        cards.IsVisibleChanged+=async(_,_)=>{if(!cards.IsVisible)HideMeasurement();else await AutoMeasureAsync();};
        cards.Unloaded+=(_,_)=>HideMeasurement();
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
        BoolRow(export,"Motion blur when sharing","Blend frames when supported high-frame-rate footage is reduced to 60 fps (for example, 120 fps to 60 fps). Turn off for sharper individual frames. The original is unchanged.",()=>settings.ShareMotionBlur,value=>settings.ShareMotionBlur=value);
        BoolRow(export,"Mix enabled tracks into one audio stream","For new exports. Most players play only one track. Turn off to keep separate tracks in supported formats. Share always mixes; replacing a clip preserves editable stems.",()=>settings.NativeExportMixAudio,value=>settings.NativeExportMixAudio=value);
        const string afterHelp="After all new export files are successfully saved and verified. Copy puts the video files on the clipboard, not a link. Share and replacement are unchanged.";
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

        BoolRow(library,"Autoplay editor clips","Play a newly opened clip in Quick Edit or Advanced. Returning to an existing editor restores its previous playing or paused state.",
            ()=>settings.GalleryEditorAutoplay,value=>settings.GalleryEditorAutoplay=value);
        BoolRow(library,UiText.Get("fit.new"),UiText.Get("fit.new.hint"),
            ()=>settings.AutoCropNewRecordings,value=>settings.AutoCropNewRecordings=value);
        BoolRow(library,UiText.Get("fit.player"),UiText.Get("fit.player.hint"),
            ()=>settings.AutoFitPlayback,value=>settings.AutoFitPlayback=value);
        BoolRow(library,UiText.Get("fit.hud"),UiText.Get("fit.hud.hint"),
            ()=>settings.AutoFitPreserveOverlays,value=>settings.AutoFitPreserveOverlays=value);
        const string editorHelp = "Initial editor mode for a new edit, independently of how the library opens clips.";
        var editor = Select("Default editor mode", editorHelp,
            new[] { AppSettings.QuickEditDefault, AppSettings.AdvancedEditorMode }, value => value,
            () => settings.NativeDefaultEditorMode, value => settings.NativeDefaultEditorMode = value);
        HeadedRow(library, "Default editor mode", editorHelp, editor, ChoiceTiles(editor, "DefaulteditormodeChoice", "Default editor mode",
            [(AppSettings.QuickEditDefault, "Quick Edit", "Start a new edit in Quick Edit"),
             (AppSettings.AdvancedEditorMode, "Advanced", "Start a new edit in Advanced")], 200, 2));
        const string exportHelp = "Initial export action only. Replacing the original still requires the editor's reversible replacement flow.";
        var export = Select("Default export action", exportHelp,
            new[] { AppSettings.NewClipExport, AppSettings.ReplaceOriginalExport }, value => value,
            () => settings.NativeDefaultExportAction, value => settings.NativeDefaultExportAction = value);
        HeadedRow(library, "Default export action", exportHelp, export, ChoiceTiles(export, "DefaultexportactionChoice", "Default export action",
            [(AppSettings.NewClipExport, "Export as new", "Keeps the original clip"),
             (AppSettings.ReplaceOriginalExport, "Replace original", "Uses the reversible replacement flow")], 200, 2));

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


        var themes = Group(section, "Theme");
        // Built before the custom editor, which extends the tile refresh.
        AddRow(themes, ThemeTiles(model.Theme, theme), "Theme", "Light Dark Onyx colours", visual: true);


        var custom = Group(section, "Custom theme", showHeading: false);
        BuildCustomThemes(custom, theme);
        var layout = Group(section, "Layout");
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
            ApplyDensity(actual);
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

        BuildSettingsSizing(layout, AppSettings.Current);

        if(getThumbnailSize!=null&&setThumbnailSize!=null)
            BuildThumbnailChoice(layout);
        else Unavailable(layout,"Thumbnail size",null,"Gallery is unavailable.");
        string motionLabel = UiText.Get("settings.motion.label");
        var motion = StatusPill("SettingsReducedMotion", motionLabel, out var state);
        Present(() => state.Text = LayoutMotion.ReducedMotion
            ? UiText.Get("settings.motion.on") : UiText.Get("settings.motion.off"));
        Row(layout, motionLabel, UiText.Get("settings.motion.help"), motion);
    }

    private void BuildDiagnostics(Panel page)
    {
        var section = Section(page, "diagnostics", "Diagnostics",
            "Read recording status and manage diagnostic sampling and logs.");

        var connection = Group(section, "Connection");
        StatusRow(connection, "Connection", "Native window; no web bridge.", () => "Native");
        StatusRow(connection, "Capabilities", "How changes on these pages are kept.",
            () => NativeWindow.LiveRecorderAllowed ? "Saved settings" : "Session-only settings");
        StatusRow(connection, "Protocol", "The native view does not use a connection protocol.", () => "Not used");
        var logs = Group(section, "Logs");
        if (services is {} diagnosticAccess)
        {
            BuildDiagnosticBindings(connection, logs, diagnosticAccess);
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
            NavItem(nav, key, section.Title, section.Planned);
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
        var icon = new ShapePath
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

    private static string IconData(string key) => key switch
    {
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
        var query = search.Text.Trim();
        var searching = query.Length > 0;
        if (searching) pendingSettingJump?.Cancel();
        refreshSetupCoach?.Invoke();
        var found = 0;
        // Advanced areas opened only to show matches close again when the search changes or ends.
        ResetSearchExpansions();
        var jumpRows = BuildSettingJumps(query);

        foreach (var section in sections)
        {
            var sectionHasRow = false;
            var inCategory = selected == AllKey || selected == section.Key;
            foreach (var group in section.Groups)
            {
                var groupHasRow = false;
                var divided = false;
                foreach (var row in group.Rows)
                {
                    var show = searching
                        ? jumpRows.Contains(row) || row.Search.Contains(query, StringComparison.OrdinalIgnoreCase)
                        : inCategory;
                    if (row.Available?.Invoke() == false || (row.Root == setupReviewRow && canShowSetupReview?.Invoke() != true))
                        show = false;
                    row.Root.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                    if (!show)
                        continue;
                    // A divider separates rows; the first visible row of a card, and the row after an illustration, have none.
                    row.Root.BorderThickness = new Thickness(0, divided && row.Root.Parent is not NativeFeedbackPairPanel ? 1 : 0, 0, 0);
                    divided = !row.Visual;
                    groupHasRow = true;
                    found++;
                }
                group.Root.Visibility = groupHasRow ? Visibility.Visible : Visibility.Collapsed;
                if (searching && groupHasRow && group.Expansion is { IsChecked: not true } expansion)
                {
                    searchExpansions.Add(expansion);
                    expansion.IsChecked = true;
                }
                sectionHasRow |= groupHasRow;
            }
            section.Root.Visibility = sectionHasRow ? Visibility.Visible : Visibility.Collapsed;
            section.Heading.Visibility = searching || selected == AllKey ? Visibility.Visible : Visibility.Collapsed;
        }

        var current = sections.FirstOrDefault(section => section.Key == selected);
        if (searching)
        {
            crumbs.Text = "Search";
            pageTitle.Text = $"Results for “{query}”";
            pageDescription.Text = unavailableMatches > 0
                ? SettingsSearchText.Plural("settings.search.summary.unavailable", found, unavailableMatches)
                : SettingsSearchText.Plural("settings.search.summary", found);
        }
        else
        {
            crumbs.Text = "Settings ›";
            pageTitle.Text = current is null ? "All settings"
                : current.Planned ? current.Title + " · Planned" : current.Title;
            pageDescription.Text = current?.Description ?? "Every category in one list. Pick a category to narrow it.";
        }
        emptyTitle.Text = $"No settings match “{query}”";
        emptyState.Visibility = searching && found == 0 && settingJumpCard.Visibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        recordingPageChanged?.Invoke();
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
        var padding = dense ? new Thickness(14, 8, 14, 8) : new Thickness(16, 12, 16, 12);
        var feedbackRows = sections.Where(s => Carded(s.Key)).SelectMany(s => s.Groups).SelectMany(g => g.Rows).Select(r => r.Root).ToHashSet();
        foreach (var row in rowBorders)
        {
            row.Padding = feedbackRows.Contains(row) ? new Thickness(dense ? 14 : 16, dense ? 5 : 8, dense ? 14 : 16, dense ? 5 : 8) : padding;
            row.MinHeight = feedbackRows.Contains(row) ? (dense ? 42 : 48) : (dense ? 52 : 60);
        }
    }

    // ---------------------------------------------------------------- building blocks

    private SectionUi Section(Panel page, string key, string title, string description, bool planned = false)
    {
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

    private static GroupUi Group(SectionUi section, string label, bool showHeading = true)
    {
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
        group.Rows.Add(new RowUi(border, $"{label} {description} {group.Label} {group.Section.Title}", visual, Label: label));
    }

    private void Row(
        GroupUi group, string label, string? description, FrameworkElement? control,
        string? reason = null, string? tag = null)
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = new WrapPanel();
        title.Children.Add(Text(label, "Fg1", null, FontWeights.Normal));
        if (tag is not null)
        {
            var badge = Text(tag, "Fg3", 11, FontWeights.SemiBold);
            badge.Margin = new Thickness(8, 1, 0, 0);
            title.Children.Add(badge);
        }
        words.Children.Add(title);
        if (description is not null)
            words.Children.Add(SubText(description));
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
    }

    private sealed record GroupUi(SectionUi Section, string Label, FrameworkElement Root, Panel Body)
    {
        public List<RowUi> Rows { get; } = new();
        public System.Windows.Controls.Primitives.ToggleButton? Expansion { get; set; }
    }

    // Label is the row title as built, used to locate stable setting targets; never shown from here.
    private sealed record RowUi(Border Root, string Search, bool Visual, Func<bool>? Available = null, string? Label = null);
}
