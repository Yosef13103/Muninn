using System.Text.Json;
using System.Text.Json.Serialization;
using Muninn.Recording;
using Muninn.Discovery;

namespace Muninn;

internal enum ReplayOverlapMode { Separate = 0, CombineAfterRecording = 2 }

/// <summary>User preferences persisted in the active application profile.</summary>
internal sealed class AppSettings
{
    public GameCatalogSettings Games { get; set; } = new()
    {
        DiscoverGog = AppProfile.IsPersonal,
        EnabledLaunchers = AppProfile.IsPersonal ? [.. Enum.GetValues<CatalogSource>().Where(LocalLaunchers.IsSupported)] : [],
    };
    public string[] IgnoredGameIssues { get; set; } = [];
    public System.Collections.Immutable.ImmutableDictionary<string, Library.GameCollectionPreference> RecordingCollections { get; set; } =
        System.Collections.Immutable.ImmutableDictionary<string, Library.GameCollectionPreference>.Empty;

    // The editor's encoder, quality, size and frame rate start at "same as original" for every clip.
    public InterfaceScale InterfaceScale { get; set; } = new();
    public string Format { get; set; } = "source";
    public string Encoder { get; set; } = "";                    // the last one picked, used for the original's codec
    public double TargetSizeMB { get; set; } = 25;
    public int AudioBitrate { get; set; } = 192;
    public bool MergeAudio { get; set; }                         // legacy editor state; not a native export default
    // Default ordinary native export behaviour; Share and reversible replacement retain their own contracts.
    public bool NativeExportMixAudio { get; set; } = true;
    internal const string ExportNothing = "Nothing", ExportReveal = "Show in folder", ExportCopy = "Copy to clipboard";
    private string _nativeAfterExport = ExportReveal;
    public string? ShareFolder { get; set => field = Discovery.CatalogPaths.LocalPath(value) is { Length: > 3 } path ? path : null; }
    internal static string? ConfiguredShareFolder => Settings.IsValueCreated ? Current.ShareFolder : null;
    public string NativeAfterExport
    {
        get => _nativeAfterExport;
        set => _nativeAfterExport = value is ExportReveal or ExportCopy ? value : ExportNothing;
    }
    public bool Loop { get; set; } = !AppProfile.IsPersonal;
    // Personal: start the verified Editor preview after a Gallery open (owner preference, opt-out).
    public bool NativeDenseLayout { get; set; }
    public double NativeInterfaceScale { get; set; } = 1;
    // Native Settings detail sizing, relative to the existing whole-window zoom.
    public InterfaceScale NativeSettingsScale { get; set; } = new(100, 100);
    public string NativeOpenMode { get; set; } = "Watch";
    // Separate from library-open routing; do not override an existing editor draft.
    internal const string QuickEditDefault = "Quick Edit";
    internal const string AdvancedEditorMode = "Advanced";
    internal const string NewClipExport = "New clip";
    internal const string ReplaceOriginalExport = "Replace original";
    private string _nativeDefaultEditorMode = QuickEditDefault;
    private string _nativeDefaultExportAction = NewClipExport;
    public string NativeDefaultEditorMode
    {
        get => _nativeDefaultEditorMode;
        set => _nativeDefaultEditorMode = value == AdvancedEditorMode ? AdvancedEditorMode : QuickEditDefault;
    }
    public string NativeDefaultExportAction
    {
        get => _nativeDefaultExportAction;
        set => _nativeDefaultExportAction = value == ReplaceOriginalExport ? ReplaceOriginalExport : NewClipExport;
    }
    public bool GalleryEditorAutoplay { get; set; } = AppProfile.IsPersonal;
    // Playback-only: enlarge the picture by removing verified baked-in bars when that fills the viewport better. Never alters media, edits or export.
    public bool AutoFitPlayback { get; set; }
    public bool AutoCropNewRecordings { get; set; }
    // With auto-fit: keep overlay pixels found in verified bars (HUD, chat overlay, logo, burned-in text) visible by cropping around
    // them or not at all. Off (default): sparse localized overlays in otherwise verified bars do not prevent or undo the crop.
    public bool AutoFitPreserveOverlays { get; set; }
    public string? LastFolder { get; set; }
    public string? SoundFolder { get; set; }                     // where the editor last added a sound from

    // Recording (instant replay)
    private volatile bool _recordingEnabled = !AppProfile.IsPersonal;
    private int _recordingDisableRevision;
    private long _publicationRevision;
    internal long PublicationRevision => Interlocked.Read(ref _publicationRevision);

    // A temporary revocation or destination change also invalidates in-flight saves.
    private void SetPublicationPolicy<T>(ref T target, T value)
    {
        if (EqualityComparer<T>.Default.Equals(target, value)) return;
        Interlocked.Increment(ref _publicationRevision);
        target = value;
    }

    public bool RecordingEnabled
    {
        get => _recordingEnabled;
        set
        {
            if (_recordingEnabled == value || (value && LoadFailed)) return;
            _recordingEnabled = value;
            if (!value) Interlocked.Increment(ref _recordingDisableRevision);
        }
    }

    internal int RecordingDisableRevision => Volatile.Read(ref _recordingDisableRevision);
    // A successful display-policy/default edit invalidates queued starts, not
    // an already admitted session on a still-authorized physical display.
    private int _manualDesktopPolicyRevision;
    internal int ManualDesktopPolicyRevision => Volatile.Read(ref _manualDesktopPolicyRevision);
    internal void InvalidateManualDesktopIntents() => Interlocked.Increment(ref _manualDesktopPolicyRevision);
    // Manual desktop eligibility is separate from recording master and display consent.
    // A missing legacy property preserves the prior deliberate-manual-request behavior.
    private volatile bool _desktopCaptureEnabled = true;
    public bool DesktopCaptureEnabled
    {
        get => _desktopCaptureEnabled;
        set
        {
            if (_desktopCaptureEnabled == value) return;
            _desktopCaptureEnabled = value;
            if (!value) Interlocked.Increment(ref _recordingDisableRevision);
        }
    }
    // Legacy eligibility alone is not consent to automatically record a desktop.
    public string PersistentDesktopDisplay { get; set; } = "";
    internal bool PersistentDesktopEnabled => !string.IsNullOrWhiteSpace(PersistentDesktopDisplay);
    internal bool AllowsManualDesktop(int revision) =>
        RecordingEnabled && DesktopCaptureEnabled && revision == RecordingDisableRevision;
    public int GalleryThumbnailWidth { get; set; } = 440; // Ctrl+wheel in Gallery: 180–800 WPF pixels
    public int GallerySidebarWidth { get; set; } = 230;        // Folder navigation width, 190–520 WPF pixels
    public string RecordMonitor { get; set; } = "";             // GDI device name; empty = main monitor
    public string? RecordMonitorIdentity { get; set; }          // Physical display identity for deliberate manual selection
    public string RecordAspect { get; set; } = "";              // "16:9" records the monitor's 16:9 center; empty = all of it
    public int RecordFps { get; set; } = 60;
    public int RecordResolution { get; set; }                   // short side; 0 = native
    public RecordingQuality RecordQuality { get; set; } = RecordingQuality.High;
    public string RecordEncoder { get; set; } = "";             // empty = newest GPU codec available
    public CaptureEngine.MonitorBackend CaptureBackend { get; set => SetPublicationPolicy(ref field, value); }
    public AutomaticGameCaptureSource AutomaticGameCaptureSource { get; set => SetPublicationPolicy(ref field, value); }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(AutomaticObsFallbackConverter))]
    public AutomaticObsFallback? AutomaticObsFallback { get; set => SetPublicationPolicy(ref field, value); }
    public string? Windows10GameDisplayIdentity { get; set => SetPublicationPolicy(ref field, value); }
    public CaptureEngine.NvencSpeed NvencPreset { get; set; } = AppProfile.IsPersonal
        ? CaptureEngine.NvencSpeed.FastestP2 : CaptureEngine.NvencSpeed.BalancedP4;
    public bool RecordingDiagnostics { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AutoStartDiagnosticHistory { get; set; }
    public int BufferSeconds { get; set; } = 60;
    public bool SuspendMinimizedGames { get; set; } = true;
    public bool LinkMinimizedTimeoutToReplay { get; set; } = true;
    public int MinimizedGameTimeoutSeconds { get; set; } = 60;
    internal const int MinimumCombinedReplaySeconds = 30;
    internal const int MaximumCombinedReplaySecondsLimit = 3600;
    internal const int DefaultCombinedReplaySeconds = 600;

    [JsonConverter(typeof(ReplayOverlapModeConverter))]
    public ReplayOverlapMode OverlapMode { get; set; } = ReplayOverlapMode.Separate;

    // Independent of Recently Deleted. Missing/unknown values always keep originals.
    private int _combinedOriginalRetentionDays = -1;
    public int CombinedOriginalRetentionDays
    {
        get => _combinedOriginalRetentionDays;
        set => _combinedOriginalRetentionDays = value is -1 or 0 or 1 or 7 or 30 ? value : -1;
    }

    private int _maximumCombinedReplaySeconds = DefaultCombinedReplaySeconds;
    public int MaximumCombinedReplaySeconds
    {
        get => _maximumCombinedReplaySeconds;
        set => _maximumCombinedReplaySeconds = Math.Clamp(value, MinimumCombinedReplaySeconds, MaximumCombinedReplaySecondsLimit);
    }

    public bool CaptureCursor { get; set; } = true;
    public bool PreferGameWindow { get; set; } = AppProfile.IsPersonal;
    // Discord companion capture is always opt-in, separately from display/game permission.
    [JsonConverter(typeof(UtilityRecordingPolicy.ListConverter))]
    public UtilityRule[] UtilityRecordingRules { get; set; } = [UtilityRule.Discord];
    public bool DiscordCaptureEnabled { get; set; }
    private string discordEdition = "Discord";
    // Explicitly select one verified installation; unknown values cannot authorize capture.
    public string DiscordEdition
    {
        get => discordEdition;
        set => discordEdition = Recording.Companion.ActivityProbe.IsSupportedEdition(value) ? value : "";
    }
    // The DWM mirror is the default source for authorized Discord windows.
    // Discord capture itself still requires separate opt-in.
    public bool DiscordCloakedMirror { get; set; } = true;
    public bool DiscordShowCaptureBorder { get; set; }
    public Recording.Companion.DiscordCaptureMode DiscordCaptureMode { get; set; } =
        Recording.Companion.DiscordCaptureMode.DuringCalls;

    internal const int DiscordMainWidthMinimum = 60;
    internal const int DiscordMainWidthMaximum = 85;
    internal const int DiscordMainWidthDefault = 75;
    internal const string DiscordDefaultLayoutAspectRatio = "21:9";
    internal const string DiscordStandardLayoutAspectRatio = "16:9";
    internal const string DiscordMessagePlaceholder = "Message";
    internal const string DiscordImagePlaceholder = "CustomImage";
    internal const string DiscordDefaultPlaceholderText = "Discord is minimized";

    private int _discordMainWindowWidthPercent = DiscordMainWidthDefault;
    private string _discordMaxLayoutAspectRatio = DiscordDefaultLayoutAspectRatio;
    private string _discordPlaceholderMode = DiscordMessagePlaceholder;
    private string _discordPlaceholderText = DiscordDefaultPlaceholderText;
    private string _discordPlaceholderImagePath = "";

    public bool DiscordIncludeMainWindow { get; set; } = true;
    public bool DiscordIncludePopouts { get; set; } = true;
    public int DiscordMainWindowWidthPercent
    {
        get => _discordMainWindowWidthPercent;
        set => _discordMainWindowWidthPercent = Math.Clamp(value, DiscordMainWidthMinimum, DiscordMainWidthMaximum);
    }
    public string DiscordMaxLayoutAspectRatio
    {
        get => _discordMaxLayoutAspectRatio;
        set => _discordMaxLayoutAspectRatio = value == DiscordStandardLayoutAspectRatio
            ? DiscordStandardLayoutAspectRatio : DiscordDefaultLayoutAspectRatio;
    }
    public string DiscordPlaceholderMode
    {
        get => _discordPlaceholderMode;
        set => _discordPlaceholderMode = value == DiscordImagePlaceholder
            ? DiscordImagePlaceholder : DiscordMessagePlaceholder;
    }
    public string DiscordPlaceholderText
    {
        get => _discordPlaceholderText;
        set => _discordPlaceholderText = string.IsNullOrWhiteSpace(value) ? DiscordDefaultPlaceholderText : value.Trim();
    }
    public string DiscordPlaceholderImagePath
    {
        get => _discordPlaceholderImagePath;
        set => _discordPlaceholderImagePath = DiscordPlaceholderImage.LocalImagePath(value) ?? "";
    }

    // Preserve the original physical-display grant without broadening it on upgrade.
    // New Personal profiles require explicit per-display consent. Existing serialized
    // defaults and legacy whitelists retain their previous permission decisions.
    public bool AllowRecordingDisplaysByDefault { get; set => SetPublicationPolicy(ref field, value); } = false;
    public string[] AllowedRecordingDisplays { get; set => SetPublicationPolicy(ref field, value); } = [];
    public string[] ExcludedGameDisplays { get; set => SetPublicationPolicy(ref field, value); } = [];
    public bool SplitChatAudio { get; set; } = true;
    public bool SplitMusicAudio { get; set; } = true;
    public bool RecordMic { get; set; } = !AppProfile.IsPersonal;
    public List<string> MicDeviceIds { get; set; } = [""];      // empty id = Windows default
    public bool SeparateMicTracks { get; set; }                 // a track per microphone instead of one shared Mic track
    public bool UseAudioEndpoints { get; set; }
    // An explicit null in a damaged profile must not select Desktop by omission.
    public AppAudioSelection AppAudio { get; set => field = value ?? new(Enabled: true); } = new();
    public List<EndpointTrack> EndpointTracks { get; set; } = [];
    public CameraOptions Camera { get; set; } = new();

    /// <summary>The single microphone of settings from before several could be recorded, moved into <see cref="MicDeviceIds"/>
    /// when loaded.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MicDeviceId { get; set; }
    public int HotkeyModifiers { get; set; } = 1;               // MOD_ALT
    public int HotkeyKey { get; set; } = 0x79;                   // Alt+F10 for a new profile
    public Shell.Hotkey MasterHotkey { get; set; }
    public Shell.Hotkey DesktopHotkey { get; set; }
    public Shell.Hotkey SwitchMonitorHotkey { get; set; }
    public Shell.Hotkey CameraVisibilityHotkey { get; set; }
    /// <summary>Start or stop an explicit recording. Unbound by default so it can never collide with an existing shortcut.</summary>
    public Shell.Hotkey RecordHotkey { get; set; }
    public bool ClipSound { get; set; } = true;
    public int ClipSoundVolume { get; set; } = 100;
    public string? ClipSoundOutputId { get; set; }
    public string? ClipSoundFilePath { get; set; } // Optional user-selected local chime; null uses bundled shutter.
    public Shell.ClipEventOptions ClipEvents { get; set; } = new();
    // Phrase clips: opt-in, off by default and for older profiles. No caller reads it yet.
    public Recording.Voice.VoiceClipSettings Voice { get; set; } = new();
    // A display HUD can appear in footage. Require explicit opt-in for fresh profiles;
    // existing saved choices remain authoritative.
    public bool ShowGameRecordingIndicator { get; set; }
    public bool AllowRecordingIconsInCapture { get; set; }
    public bool ShowRecordingMicrophoneIndicator { get; set; } = true;
    public Shell.OverlayAnchor GameRecordingIndicatorAnchor { get; set; } = Shell.OverlayAnchor.BottomRight;
    private double gameRecordingIndicatorOpacity = 1;
    public double GameRecordingIndicatorOpacity
    {
        get => gameRecordingIndicatorOpacity;
        set => gameRecordingIndicatorOpacity = double.IsFinite(value) ? Math.Clamp(value, .3, 1) : 1;
    }
    public bool ClipNotificationsEnabled { get; set; } = true;
    public bool ClipWindowsNotification { get; set; } = !AppProfile.IsPersonal;
    // Suppress expected no-game/off hotkey warnings by default in Personal, not actual capture errors.
    public bool ShowInactiveSaveNotifications { get; set; } = !AppProfile.IsPersonal;
    // First-run prompt is explicit: a new Personal profile never silently starts screen capture.
    public bool MediaTourOffered { get; set; }
    public bool ReplayOnboardingCompleted { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool BeginnerSetupPending { get; set; }
    // Retired first-clip guide and Explore progress. Kept so files written by 0.2.2 round-trip unchanged.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FirstClipGuideDeferred { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int FirstClipGuideStep { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ExploreGuideStep { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ExploreStopsSeen { get; set; }
    // A new install opens on the setup tour until it is started; a paused tour waits in Settings.
    internal bool ShouldStartSetupTour => CanRunBeginnerSetup && !GuidedSetupStep.HasValue;
    internal bool CanRunBeginnerSetup => AppProfile.IsPersonal && !LoadFailed && !ReplayOnboardingCompleted &&
        (BeginnerSetupPending || LegacyMigrationReview) && !RecordingEnabled;
    // Keep inherited recording disarmed until an explicit master command or
    // guide completion. The master command persists acknowledgement atomically.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LegacyMigrationReview { get; set; }
    internal bool RequiresLegacyMigrationReview => AppProfile.IsPersonal && LegacyMigrationReview && !ReplayOnboardingCompleted;
    // Presentation only. Existing profiles retain Advanced; fresh Personal profiles start in Basic.
    public bool BasicSettings { get; set; } = AppProfile.IsPersonal;
    // Null until the setup tour starts; a new install opens on it once (see ShouldStartSetupTour).
    public int? GuidedSetupStep { get; set; }
    public Shell.ClipOverlayOptions ClipOverlay { get; set; } = new() { Enabled = AppProfile.IsPersonal };
    public bool EnableLibraryIndex { get; set; } = AppProfile.IsPersonal;
    public double ShareSizeMB { get; set; } = 30;                // shared copies are made to fit under this
    [JsonConverter(typeof(SharingProfiles.ListConverter))]
    public SharingProfile[]? ShareProfiles { get; set; }
    [JsonConverter(typeof(SharingProfiles.IdConverter))]
    public string? DefaultShareProfile { get; set; }
    public int MediaJobConcurrency { get; set; } = 1;
    public int ClipStorageLimitGB { get; set; }
    public int ClipStorageWarningPercent { get; set; } = 10;
    public bool ShareMotionBlur { get; set; } = true;             // sharing a 120 fps clip blends it into 60 fps motion blur
    public string ClipsFolder { get; set => SetPublicationPolicy(ref field, value); } = AppProfile.ClipsDirectory;
    // Optional owner-selected SSD folder. When the clips folder is on a verified HDD and this folder is on a
    // different, verified SSD volume, each saved replay is finalized here first, then moved to the clips
    // folder in the background; the SSD copy is kept until the HDD copy is verified. Null saves directly.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReplayStagingFolder { get; set => field = Discovery.CatalogPaths.LocalPath(value); }
    public bool ReplayStagingDisabled { get; set; }
    public int ReplayCombinationLimitSeconds { get; set; } = Recording.ReplayOverlap.DefaultLimitSeconds;
    public string[] AdditionalClipSources { get; set; } = [];
    public string ClipFilenameTemplate { get; set; } = Gallery.ClipNaming.DefaultTemplate;
    public string[] LibraryExclusions { get; set; } = [];
    private int trashRetentionDays = Library.TrashRetentionPolicy.DefaultDays;
    public int TrashRetentionDays
    {
        get => trashRetentionDays;
        set => trashRetentionDays = Library.TrashRetentionPolicy.Normalize(value);
    }
    public bool ConfirmClipDeletion { get; set; } = true;
    public bool ConfirmSaveOverOriginal { get; set; } = true;
    public string? ExternalPlayerPath { get; set; }

    // Window behaviour
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? EnableReplayOnStartup { get; set; }
    public string? Theme { get; set; }
    public string? CustomThemeJson { get; set; }
    public string[] SavedCustomThemes { get; set; } = [];
    public bool StartInTray { get; set; } = true;
    public bool CloseToTray { get; set; } = true;

    internal void ApplyReplayStartupPreference(bool windowsStartup)
    {
        if (RequiresLegacyMigrationReview)
        {
            RecordingEnabled = false;
            return;
        }
        if (!windowsStartup || !AppProfile.IsPersonal || EnableReplayOnStartup is not bool enabled ||
            !(LoadedFromFile || ReplayOnboardingCompleted)) return;
        RecordingEnabled = enabled;
        if (enabled) PreferGameWindow = true;
    }

    public bool CheckForUpdates { get; set; } = true;
    public bool AutoDownloadUpdates { get; set; }
    public bool AutoInstallUpdates { get; set; }
    public bool AutoCompressClips { get; set; }
    public string? UpdateChannel { get; set; }
    public string? SeenVersion { get; set; }                      // the version whose "what's new" was last shown

    /// <summary>Read from an existing settings file (Muninn has run here before).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool LoadedFromFile { get; private set; }                   // "stable" or "nightly"; unset = the kind of build this is
    internal bool LoadFailed { get; private set; }
    private string? _settingsFilePath;
    private bool _createSettingsFile;

    public string? EncoderCacheKey { get; set; }
    public List<string>? EncoderCache { get; set; }

    internal static string FilePath => Path.Combine(AppProfile.SettingsDirectory, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private static readonly Lazy<AppSettings> Settings = new(() => Load(FilePath));
    public static AppSettings Current => Settings.Value;

    internal static AppSettings Load(string filePath)
    {
        string? json = null;
        try
        {
            json = File.ReadAllText(filePath, new System.Text.UTF8Encoding(false, true));
            var loaded = Parse(json);
            loaded.LoadedFromFile = true;
            loaded._settingsFilePath = filePath;
            return loaded;
        }
        catch (Exception ex) when (json is null && (ex is FileNotFoundException or DirectoryNotFoundException))
        {
            // Only a new Personal profile starts video-only. Deserializing an existing
            // profile must preserve its chosen desktop or endpoint routing.
            return new AppSettings
            {
                _settingsFilePath = filePath, _createSettingsFile = true, BeginnerSetupPending = AppProfile.IsPersonal,
                UseAudioEndpoints = AppProfile.IsPersonal
            };
        }
        catch (Exception ex)
        {
            Log.Essential(DiagnosticCategory.Settings, "Could not read settings", ex);
            return new AppSettings { _settingsFilePath = filePath, LoadFailed = true, RecordingEnabled = false };
        }
    }

    internal static AppSettings Parse(string json)
    {
        var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)
            ?? throw new JsonException("Settings must contain a JSON object.");
        settings.NativeSettingsScale = (settings.NativeSettingsScale ?? new InterfaceScale(100,100)).Normalize();
        settings.Camera = (settings.Camera ?? new()).Normalized();
        settings.ClipOverlay = (settings.ClipOverlay ?? new()).Migrate();
        settings.ClipEvents ??= new();
        if (settings.ClipStorageWarningPercent is not (5 or 10 or 15 or 20 or 25)) settings.ClipStorageWarningPercent = 10;
        if (settings.ClipStorageLimitGB < 0) settings.ClipStorageLimitGB = 0;
        settings.ClipSoundVolume = Math.Clamp(settings.ClipSoundVolume, 0, 100);
        if (AppProfile.IsPersonal)
        {
            var active = Themes.ThemeResources.ReadSaved(settings.CustomThemeJson);
            if (active is { CanApply: true })
                settings.CustomThemeJson = Themes.SavedThemes.Encode(active);
            settings.SavedCustomThemes = Themes.SavedThemes.Normalize(settings.SavedCustomThemes, settings.CustomThemeJson);
        }
        // V1 shared a preference between minimizing and Windows startup. Only
        // the startup behavior survives; the newer key takes precedence.
        using (var legacy = JsonDocument.Parse(json))
        {
            var root = legacy.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                // Preserve legacy notification choices when only one channel was serialized.
                if (root.TryGetProperty(nameof(ClipWindowsNotification), out _) &&
                    !root.TryGetProperty(nameof(ClipOverlay), out _))
                    settings.ClipOverlay = new();
                if (root.TryGetProperty(nameof(ClipOverlay), out _) &&
                    !root.TryGetProperty(nameof(ClipWindowsNotification), out _))
                    settings.ClipWindowsNotification = true;
                // Old saved profiles treated recording HUD icons as opt-in.
                // Do not silently enable visible-in-capture artwork on upgrade.
                if (!root.TryGetProperty(nameof(ShowGameRecordingIndicator), out _))
                    settings.ShowGameRecordingIndicator = false;
                if (!root.TryGetProperty(nameof(AllowRecordingIconsInCapture), out _))
                    settings.AllowRecordingIconsInCapture = false;
                if (!root.TryGetProperty(nameof(BasicSettings), out _)) settings.BasicSettings = false;
                // Window-only choices never grant permission to record a whole display.
                if (!CaptureSourcePolicy.GameWindowOptionsAvailable)
                {
                    if (!Hrimthur.Active && settings.AutomaticGameCaptureSource == AutomaticGameCaptureSource.GameWindowOnly)
                        settings.AutomaticGameCaptureSource = AutomaticGameCaptureSource.ObsGameHook;
                    else if (settings.AutomaticGameCaptureSource == AutomaticGameCaptureSource.AllowDisplayFallback)
                        settings.AutomaticGameCaptureSource = AutomaticGameCaptureSource.Automatic;
                    if (settings.AutomaticObsFallback == Recording.AutomaticObsFallback.GameWindow)
                        settings.AutomaticObsFallback = Recording.AutomaticObsFallback.None;
                }
                if (!root.TryGetProperty(nameof(DiscordShowCaptureBorder), out _))
                    settings.DiscordShowCaptureBorder =
                        !root.TryGetProperty(nameof(DiscordCloakedMirror), out _) || !settings.DiscordCloakedMirror;
                if (!root.TryGetProperty(nameof(GuidedSetupStep), out _)) settings.GuidedSetupStep = null;
                if (settings.GuidedSetupStep is < 0 or > Recorder.LastSetupStep) settings.GuidedSetupStep = Recorder.FirstSetupStep;
                if (!root.TryGetProperty(nameof(AllowRecordingDisplaysByDefault), out _))
                    settings.AllowRecordingDisplaysByDefault = false;
                // Only the old exact physical identity is safe to migrate. The former
                // global toggle does not identify which monitors the owner had used.
                if (AppProfile.IsPersonal && !root.TryGetProperty(nameof(AllowedRecordingDisplays), out _) &&
                    root.TryGetProperty("AuthorizedGameDisplay", out var legacyDisplay) &&
                    legacyDisplay.ValueKind == JsonValueKind.String && legacyDisplay.GetString() is { } identity &&
                    (settings.PreferGameWindow ||
                        root.TryGetProperty("AllowGameDisplayFollowing", out var following) && following.ValueKind == JsonValueKind.True) &&
                    !CaptureSourcePolicy.IsDisplayExcluded(settings, identity))
                    settings.AllowedRecordingDisplays = [identity];
                settings.AllowedRecordingDisplays = [.. (settings.AllowedRecordingDisplays ?? [])
                    .Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase)];
            }
            if (root.ValueKind == JsonValueKind.Object &&
                !root.TryGetProperty(nameof(StartInTray), out _) &&
                root.TryGetProperty("MinimizeToTray", out var oldTray) &&
                oldTray.ValueKind is JsonValueKind.True or JsonValueKind.False)
                settings.StartInTray = oldTray.GetBoolean();
        }
        settings.Games = GameCatalogRuntime.RestoreSavedScan(settings.Games);
        if (AppProfile.IsPersonal && settings.HotkeyKey == 0x79)
        {
            using var existing = JsonDocument.Parse(json);
            if (existing.RootElement.ValueKind != JsonValueKind.Object ||
                !existing.RootElement.TryGetProperty(nameof(HotkeyKey), out _))
                settings.HotkeyKey = 0; // older Personal profiles with no saved key were unbound
        }
        if (settings.MicDeviceId != null)
        {
            settings.MicDeviceIds = [settings.MicDeviceId];
            settings.MicDeviceId = null;
        }
        settings.MicDeviceIds = [.. (settings.MicDeviceIds ?? [])
            .Where(id => id != null && !id.Contains('\0')).Distinct(StringComparer.OrdinalIgnoreCase)];
        settings.EndpointTracks = EndpointAudio.Normalize(settings.EndpointTracks);
        if (settings.RequiresLegacyMigrationReview)
        {
            settings.RecordingEnabled = false;
        }
        return settings;
    }

    internal string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    private sealed class ReplayOverlapModeConverter : JsonConverter<ReplayOverlapMode>
    {
        public ReplayOverlapModeConverter() { }

        public override ReplayOverlapMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                string? name = reader.GetString();
                if (string.Equals(name, "ExtendPrevious", StringComparison.OrdinalIgnoreCase))
                    return ReplayOverlapMode.CombineAfterRecording;
                if (Enum.TryParse(name, ignoreCase: true, out ReplayOverlapMode mode) &&
                    string.Equals(name, Enum.GetName(mode), StringComparison.OrdinalIgnoreCase))
                    return mode;
            }
            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int number))
                return number is 1 or 2 ? ReplayOverlapMode.CombineAfterRecording : ReplayOverlapMode.Separate;

            // An unrecognized policy must not opt in or discard the rest of the profile.
            reader.Skip();
            return ReplayOverlapMode.Separate;
        }

        public override void Write(Utf8JsonWriter writer, ReplayOverlapMode value, JsonSerializerOptions options) =>
            writer.WriteStringValue(Enum.GetName(value) ?? nameof(ReplayOverlapMode.Separate));
    }

    internal sealed class AutomaticObsFallbackConverter : JsonConverter<AutomaticObsFallback?>
    {
        public override bool HandleNull => true;

        public override AutomaticObsFallback? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            // Missing remains null. An explicit invalid value must never activate the legacy route.
            if (reader.TokenType == JsonTokenType.String && reader.GetString() is { } text)
            {
                if (text.Equals(nameof(Recording.AutomaticObsFallback.None), StringComparison.OrdinalIgnoreCase))
                    return Recording.AutomaticObsFallback.None;
                if (text.Equals(nameof(Recording.AutomaticObsFallback.GameWindow), StringComparison.OrdinalIgnoreCase))
                    return Recording.AutomaticObsFallback.GameWindow;
                if (text.Equals(nameof(Recording.AutomaticObsFallback.WholeDisplay), StringComparison.OrdinalIgnoreCase))
                    return Recording.AutomaticObsFallback.WholeDisplay;
            }
            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int number) && number is >= 0 and <= 2)
                return (Recording.AutomaticObsFallback)number;
            reader.Skip();
            return Recording.AutomaticObsFallback.Unknown;
        }

        public override void Write(Utf8JsonWriter writer, AutomaticObsFallback? value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value is { } selected ? Enum.GetName(selected) ?? "Unknown" : "Unknown");
    }

    /// <summary>Debug runs that point Muninn at test folders must not overwrite the real settings.</summary>
    internal static bool SaveDisabled { get; set; }

    public void Save() => TrySave();

    internal bool TrySave(bool? recordingEnabled = null, CameraOptions? camera = null, AudioRoutingPreferences? audioRouting = null, RecordingEncoderPreferences? encoder = null, bool? recordingDiagnostics = null, Shell.RecordingStartupPreferences? startup = null, bool? desktopCaptureEnabled = null, RecordingQualityPreferences? recommendedQuality = null, AutomaticObsFallback? automaticObsFallback = null, string? persistentDesktopDisplay = null, BeginnerSetupPreferences? beginnerSetup = null, bool? autoStartDiagnosticHistory = null)
    {
        if (LoadFailed || beginnerSetup != null && (SaveDisabled || !FirstClipGuideState.CanArm(this) || string.IsNullOrWhiteSpace(beginnerSetup.Display))) return false;
        if (SaveDisabled)
        {
            if (recordingEnabled is { } inMemory) RecordingEnabled = inMemory;
            if (desktopCaptureEnabled is { } desktopInMemory) DesktopCaptureEnabled = desktopInMemory;
            if (persistentDesktopDisplay != null) PersistentDesktopDisplay = persistentDesktopDisplay;
            if (camera != null) Camera = camera;
            audioRouting?.Write(this);
            encoder?.Write(this);
            if (recordingDiagnostics is { } diagnostics) RecordingDiagnostics = diagnostics;
            if (autoStartDiagnosticHistory is { } history) AutoStartDiagnosticHistory = history;
            startup?.Write(this);
            recommendedQuality?.Write(this);
            if (automaticObsFallback is { } fallback) AutomaticObsFallback = fallback;
            return true;
        }
        string? staged = null;
        try
        {
            string filePath = _settingsFilePath ?? FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            lock (JsonOptions)
            {
                staged = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                var snapshot = autoStartDiagnosticHistory.HasValue || recordingEnabled.HasValue || camera != null || audioRouting != null || encoder != null || recordingDiagnostics.HasValue || startup != null || desktopCaptureEnabled.HasValue || recommendedQuality != null || automaticObsFallback.HasValue || persistentDesktopDisplay != null || beginnerSetup != null ? (AppSettings)MemberwiseClone() : this;
                if (recordingEnabled is { } enabled) snapshot.RecordingEnabled = enabled;
                if (desktopCaptureEnabled is { } desktop) snapshot.DesktopCaptureEnabled = desktop;
                if (persistentDesktopDisplay != null) snapshot.PersistentDesktopDisplay = persistentDesktopDisplay;
                if (camera != null) snapshot.Camera = camera;
                audioRouting?.Write(snapshot);
                encoder?.Write(snapshot);
                if (recordingDiagnostics is { } diagnostics) snapshot.RecordingDiagnostics = diagnostics;
                if (autoStartDiagnosticHistory is { } history) snapshot.AutoStartDiagnosticHistory = history;
                startup?.Write(snapshot);
                recommendedQuality?.Write(snapshot);
                if (automaticObsFallback is { } fallback) snapshot.AutomaticObsFallback = fallback;
                beginnerSetup?.Write(snapshot);
                File.WriteAllText(staged, snapshot.ToJson());
                // First-run defaults must not replace a profile that appeared after loading.
                File.Move(staged, filePath, overwrite: !_createSettingsFile);
                _createSettingsFile = false;
                staged = null;
                beginnerSetup?.Write(this);
                if (recordingEnabled is { } committed) RecordingEnabled = committed;
                if (desktopCaptureEnabled is { } desktopCommitted) DesktopCaptureEnabled = desktopCommitted;
                if (persistentDesktopDisplay != null) PersistentDesktopDisplay = persistentDesktopDisplay;
                if (camera != null) Camera = camera;
                audioRouting?.Write(this);
                encoder?.Write(this);
                if (recordingDiagnostics is { } committedDiagnostics) RecordingDiagnostics = committedDiagnostics;
                if (autoStartDiagnosticHistory is { } committedHistory) AutoStartDiagnosticHistory = committedHistory;
                startup?.Write(this);
                recommendedQuality?.Write(this);
                if (automaticObsFallback is { } committedFallback) AutomaticObsFallback = committedFallback;
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Essential(DiagnosticCategory.Settings, "Could not save settings", ex);
            return false;
        }
        finally
        {
            if (staged != null)
            {
                try { File.Delete(staged); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
