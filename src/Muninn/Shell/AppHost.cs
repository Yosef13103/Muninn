using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using Muninn.Discovery;
using Muninn.NativeUi;
using Muninn.Recording;
using Muninn.Updates;
using Muninn.Views;

namespace Muninn.Shell;

/// <summary>
/// The part of Muninn that lives while no window is open: a hidden window that owns the tray icon and
/// the global "save clip" hotkey, and drives the recorder.
/// </summary>
internal sealed partial class AppHost : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const int TrayCallback = 0x8000 + 1; // WM_APP + 1
    private static readonly int TaskbarCreated = RegisterWindowMessage("TaskbarCreated");

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private HwndSource? _window;
    private IntPtr _icon;
    private readonly Dictionary<RecordingBadge, IntPtr> _statusIcons = [];
    private bool _iconAdded;
    private DispatcherOperation? _trayOpen;
    internal PublishedClipCopies Copies { get; } = new();
    private DispatcherTimer? _updateTimer;
    private DispatcherTimer? _shareCleanupTimer;
    private DispatcherTimer? _nativeReconfigureTimer;
    private Task _nativeReconfigureTask=Task.CompletedTask;
    private Task _autoRemuxTail=Task.CompletedTask;
    private Task _combinedCleanupTail=Task.CompletedTask;
    private readonly CancellationTokenSource _autoRemuxStop=new();
    private readonly AutomaticRemuxScheduler _autoRemux = new();
    private DispatcherTimer? _autoRemuxTimer;
    private bool _recorderCommandsClosing;
    private bool _sourceBalloonShown;
    private long? _activityBalloonId;
    private string? _lastSourceGuidance;
    private bool _updateBalloonShown;   // the last notification was about an update
    private readonly ClipNotificationOverlay _clipOverlay = new();
    private ClipNotificationOverlay? _clipImageOverlay;
    private readonly RecordingIndicator _recordingIndicator = new();
    private readonly CaptureAlertPolicy _captureAlerts = new();
    private DispatcherTimer? _captureAlertTimer;
    private Dictionary<RecordingCommand, HotkeyRegistration> _hotkeys = [];
    private readonly Dictionary<RecordingCommand, int> _hotkeyIds = [];
    private readonly HashSet<RecordingCommand> _hotkeyCleanupPending=[];
    private Action<Hotkey>? _captureHotkey;
    private bool _replayEnabled;
    private bool _desktopRunning;
    private long? _announcedGameEpoch;

    public event Action? OpenRequested;
    /// <summary>The user clicked the "update available" notification.</summary>
    public event Action? UpdateRequested;
    public event Action? RecordingSettingsRequested;
    public event Action? QuitRequested;
    internal Func<bool>? CanRefresh { get; set; }
    internal event Action? RefreshRequested;

    /// <summary>True if the configured shortcut is registered (false if another app already uses it).</summary>
    public bool HotkeyActive => HotkeyState(RecordingCommand.SaveClip) == HotkeyRegistration.Registered;
    internal HotkeyRegistration HotkeyState(RecordingCommand command) => _hotkeys.GetValueOrDefault(command);

    internal Hotkey? ActiveSaveShortcut => HotkeyActive
        ? RecordingHotkeys.Read(AppSettings.Current, RecordingCommand.SaveClip) : null;

    private bool _readOnlyPreview;

    public void Start(bool readOnlyPreview = false)
    {
        _readOnlyPreview = readOnlyPreview;
        if (AppProfile.IsPersonal && !readOnlyPreview)
            _recordingIndicator.OpenDesktopDisplayMenu = CreateDesktopDisplayMenu;
        _window = new HwndSource(new HwndSourceParameters("Muninn host")
        {
            Width = 0,
            Height = 0,
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP, never shown
        });
        _window.AddHook(WndProc);
        ExtractIconEx(Environment.ProcessPath ?? "", 0, IntPtr.Zero, out _icon, 1);
        AddTrayIcon();
        if (!_readOnlyPreview) RegisterHotkey();
        if (AppProfile.IsPersonal && !_readOnlyPreview)
            _dispatcher.BeginInvoke(RecoverFullRecordings, DispatcherPriority.Background);

        var recorder = Recorder.Instance;
        _replayEnabled = AppSettings.Current.RecordingEnabled;
        recorder.ReplaySaved += OnReplaySaved;
        recorder.ReplayPublished += OnReplayPublished;
        recorder.SaveAccepted += OnSaveAccepted;
        ReplayAutoConsolidation.Current.ReleaseViewersAsync = ReleaseReplayViewersAsync;
        ReplayAutoConsolidation.Current.Combined += OnAutomaticReplayCombined;
        ReplayAutoConsolidation.Current.Pending += OnAutomaticReplayPending;
        ReplayAutoConsolidation.Current.LeftSeparate += OnAutomaticReplayLeftSeparate;
        recorder.SaveFailed += OnSaveFailed;
        recorder.StateChanged += OnRecorderState;
        if (RecorderCommandsAllowed)
        {
            if (AppProfile.IsPersonal && AppSettings.Current.AutoStartDiagnosticHistory)
            {
                try { DiagnosticSession.Current.StartIfRequested(AppSettings.Current); }
                catch (Exception ex)
                {
                    Log.Failure(DiagnosticCategory.General, "Could not start diagnostic history", ex);
                    NotifySource("Diagnostics unavailable", "Try starting a diagnostic session in Settings.");
                }
            }
            // Startup is an admitted recorder operation, drained before shutdown.
            _nativeReconfigureTask = ApplyNativeSettingsAfterAsync(Task.CompletedTask);
            if (AppProfile.IsPersonal)
            {
                if (!AppSettings.SaveDisabled && CaptureEngine.IsAvailable) _ = WarmRecordingEncodersAsync();
                recorder.StartReplayArchive((message, jobs) => _dispatcher.BeginInvoke(() =>
                {
                    var id = Application.Current is App { NativeProduction: true }
                        ? NativeUi.ShellActivityHistory.Current.RecordArchiveNotice(message, jobs) : null;
                    if (message != null && _window != null)
                        ShowSourceNotification(NativeUi.ShellActivityHistory.ArchiveNoticeTitle(message), message, id);
                }), receipt => _dispatcher.BeginInvoke(() =>
                {
                    if (receipt.ArchiveJobId != null) ReplayAutoConsolidation.Current.NotifyViewerReleased();
                    if (!TryQueueRecordingCrop(receipt)) QueueAutomaticRemux(receipt);
                }));
                Media.AutomaticCompression.Current.Compressed += OnClipCompressed;
                Media.AutomaticCompression.Current.Start();
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnManualDefaultTopologyChanged;
                _ = RefreshManualDefaultAsync();
                GameCatalogRuntime.Discovery.Start();
            }
        }
        // The isolated web preview must not register global shortcuts, run
        // update checks or clean shared media while an owner tests its UI.
        if (_readOnlyPreview) return;

        _shareCleanupTimer = new DispatcherTimer(TimeSpan.FromHours(1), DispatcherPriority.Background,
            (_, _) => RunLibraryMaintenance(), _dispatcher);
        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RunLibraryMaintenance));
        if (!Updater.IsEnabled) return;
        // Offer what an earlier session found, then ask the schedule once a minute whether a check is due: shortly
        // after start, every few hours while running, and sooner after a failure. The setting is read at each tick.
        Updater.RestoreCached();
        _updateTimer = new DispatcherTimer(UpdateSchedule.StartupDelay, DispatcherPriority.Background, async (_, _) =>
        {
            _updateTimer!.Interval = UpdateSchedule.TickInterval;
            if (AppSettings.Current.CheckForUpdates && Updater.DueAutomatic() is { } trigger) await CheckForUpdateAsync(trigger);
            else if (Updater.Automatic.RetryPending) Updater.RefreshAutomation(retry: true);
        }, _dispatcher);
    }

    private async Task CheckForUpdateAsync(UpdateTrigger trigger)
    {
        var release = await Updater.CheckAsync(trigger); var activityId=Application.Current is App { NativeProduction: true }?NativeUi.ShellActivityHistory.Current.ObserveUpdate(release?.Version.ToString(),Updater.LastError):null;
        if (release == null || !Updater.TryClaimNotification(release)) return;
        Notify("Update available", $"{AppProfile.Name} {release.Version.Display} is ready to install. Click to see what's new.");
        _updateBalloonShown = true; _activityBalloonId=activityId;
    }

    private void RegisterHotkey()
    {
        _hotkeys = RecordingHotkeys.Register(AppSettings.Current, AppProfile.IsPersonal, (command, key) =>
            RegisterShortcut((int)command, key));
        UpdateTooltip();
    }

    private bool RegisterShortcut(int id, Hotkey key) =>
        _window != null && RegisterHotKey(_window.Handle, id, (uint)key.Modifiers | 0x4000 /* MOD_NOREPEAT */, (uint)key.VirtualKey);

    private bool UnregisterShortcut(int id) => _window != null && UnregisterHotKey(_window.Handle, id);

    internal Hotkey SuggestBeginnerShortcut()
    {
        var settings = AppSettings.Current;
        var current = RecordingHotkeys.Read(settings, RecordingCommand.SaveClip);
        var preferred = new Hotkey(Hotkey.Alt, 0x79); // Alt+F10
        if (ActiveSaveShortcut is { } active) return active;
        if (!current.IsEmpty && (!settings.BeginnerSetupPending || current != preferred)) return current;

        const int probeId = 0x7A00;
        Hotkey[] suggestions = current.IsEmpty ? [preferred, new(Hotkey.Control | Hotkey.Alt, 0x78)] :
            [new(Hotkey.Control | Hotkey.Alt, 0x78)];
        foreach (var suggestion in suggestions)
        {
            if (!_hotkeys.Keys.Any(command => command != RecordingCommand.SaveClip &&
                RecordingHotkeys.Read(settings, command) == suggestion) && RegisterShortcut(probeId, suggestion))
            {
                UnregisterShortcut(probeId);
                return suggestion;
            }
        }
        return preferred;
    }

    internal void CaptureShortcut(Action<Hotkey>? capture) => _captureHotkey = RecorderCommandsAllowed ? capture : null;

    internal HotkeyRegistration SetHotkey(RecordingCommand command, Hotkey key)
    {
        if (_window == null || !RecorderCommandsAllowed || !_hotkeys.ContainsKey(command)) return HotkeyRegistration.Unavailable;
        if(_hotkeyCleanupPending.Contains(command))return HotkeyRegistration.CleanupFailed;
        var settings = AppSettings.Current;
        var validation = RecordingHotkeys.Validate(key);
        if (validation is HotkeyRegistration.Invalid or HotkeyRegistration.Reserved) return validation;
        if (!key.IsEmpty && _hotkeys.Keys.Any(other => other != command && RecordingHotkeys.Read(settings, other) == key))
            return HotkeyRegistration.Duplicate;

        var status = HotkeyState(command);
        if (key == RecordingHotkeys.Read(settings, command) &&
            status is HotkeyRegistration.Registered or HotkeyRegistration.Unbound) return status;

        int id = _hotkeyIds.GetValueOrDefault(command, (int)command);
        var previous=RecordingHotkeys.Read(settings,command);
        bool Persist(Hotkey requested)
        {
            var before=RecordingHotkeys.Read(settings,command);
            RecordingHotkeys.Write(settings,command,requested.IsEmpty?default:requested);
            if(settings.TrySave())return true;
            RecordingHotkeys.Write(settings,command,before);return false;
        }
        var result=RecordingHotkeys.ReplacePersisted(previous,key,id,status,RegisterShortcut,UnregisterShortcut,Persist);
        _hotkeyIds[command]=result.ActiveId;
        _hotkeys[command]=result.ActiveStatus;
        if(result.Outcome==HotkeyRegistration.CleanupFailed)
        {
            _hotkeyCleanupPending.Add(command);
            Log.Write("Shortcut replacement cleanup incomplete; inactive registration cannot dispatch. Restart before editing this shortcut.");
        }
        UpdateTooltip();
        return result.Outcome;
    }

    public void Notify(string title, string text, bool warning = false)
    {
        _updateBalloonShown = _sourceBalloonShown = false;
        _activityBalloonId = null;
        var data = NewIconData();
        data.uFlags = NIF_INFO;
        data.szInfoTitle = Truncate(title, 63);
        data.szInfo = Truncate(text, 255);
        data.dwInfoFlags = (warning ? NIIF_WARNING : NIIF_INFO) | NIIF_NOSOUND;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    internal void NotifyShare(string title, string message, bool warning)
    {
        var settings = AppSettings.Current;
        if (!settings.ClipNotificationsEnabled) return;
        if (settings.ClipWindowsNotification) Notify(title, message, warning);
        if (settings.ClipOverlay is { Enabled: true, HideSavedBannerFromCapture: false } overlay)
            _ = ShowOverlayAsync(overlay.Banner() with { Seconds = Math.Max(3, overlay.Seconds) }, title, !warning, null, message);
    }

    private Task<bool> ReleaseReplayViewersAsync(IReadOnlyList<Media.MediaSource> clips, CancellationToken token) =>
        _dispatcher.InvokeAsync(() => Application.Current.MainWindow switch
        {
            MainWindow window => window.ReleaseAutomaticReplayViewersAsync(clips, token),
            NativeUi.NativeWindow native => native.ReleaseAutomaticReplayViewersAsync(clips, token),
            _ => Task.FromResult(true)
        }, DispatcherPriority.Background, token).Task.Unwrap();

    private void OnAutomaticReplayPending(string message) => _dispatcher.BeginInvoke(() =>
        NativeUi.ShellActivityHistory.Current.RecordRecorderEvent("Combination pending", message, false));

    private void OnAutomaticReplayCombined(string _) => _dispatcher.BeginInvoke(() =>
    {
        NativeUi.ShellActivityHistory.Current.RecordRecorderEvent("Clips combined", "The verified MP4 is in Gallery.", false);
        var settings = AppSettings.Current;
        if (_window != null && settings.ClipNotificationsEnabled && settings.ClipWindowsNotification &&
            settings.ClipEvents.Saved)
            Notify("Clips combined", "Review the combined clip in Gallery for available recovery actions.");
    });

    // The log alone left a failed automatic join invisible: the owner saw two clips and no reason.
    private void OnAutomaticReplayLeftSeparate() => _dispatcher.BeginInvoke(() =>
    {
        if (_window != null && Application.Current is App { NativeProduction: true })
            NativeUi.ShellActivityHistory.Current.RecordClipsLeftSeparate();
    });

    // Acceptance is internal timing only. The durable save owns the user's feedback.
    private void OnSaveAccepted(int seconds)
    {
        if (!AppSettings.Current.RecordingDiagnostics) return;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        _dispatcher.BeginInvoke(new Action(() =>
        {
            if (_window == null || _readOnlyPreview) return;
            Log.Event(DiagnosticCategory.Capture, FormattableString.Invariant($"Save acceptance UI dispatch: {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms."));
        }), DispatcherPriority.Normal);
    }

    private void OnReplaySaved(ReplaySaveReceipt receipt) => _dispatcher.BeginInvoke(() =>
    {
        if (!_readOnlyPreview && Application.Current is App { NativeProduction: true })
        {
            Copies.Verify(receipt);
            if (receipt.ArchiveJobId.HasValue) NativeUi.ShellActivityHistory.Current.RecordSaved(receipt);
            _ = IngestNativeRecordedPublicationAsync(receipt.Path);
            if (!TryQueueRecordingCrop(receipt)) QueueAutomaticRemux(receipt);
        }
    });

    // A pending clip still has a private staging name and may be renamed at its final folder.
    internal static string? SavedClipTitle(ReplaySaveReceipt receipt) =>
        receipt.ArchivePending ? "Gallery transfer pending" : Path.GetFileNameWithoutExtension(receipt.Path);

    private void OnReplayPublished(ReplaySaveReceipt receipt)
    {
        long queued = System.Diagnostics.Stopwatch.GetTimestamp();
        _dispatcher.BeginInvoke(() =>
        {
        if (_window == null || _readOnlyPreview) return;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        string source = receipt.DiscordWindowSource ? receipt.SourceDescription : receipt.GameContext is { Length: > 0 } ? $"Game · {receipt.SourceDescription}" :
            receipt.DesktopSource != null ? $"Desktop · {receipt.SourceDescription}" : receipt.SourceDescription;
        string label = AppProfile.IsPersonal
            ? receipt.GameContext is { } game ? $"{game} · {receipt.SourceDescription}" : receipt.SourceDescription
            : receipt.Game;
        string message = receipt.ActualVideoDuration is { } actual
            ? $"{label} · {Fmt.FriendlyDuration(actual.TotalSeconds)} saved" : label;
        if (receipt.ArchivePending) message += " · On SSD, transfer to Gallery pending";
        var settings = AppSettings.Current;
        string? storageWarning = null;
        if (settings.ClipEvents.StorageWarnings && settings.ClipStorageLimitGB > 0 && receipt.ClipBytesAfterSave is long bytes)
        {
            var limit = new Library.ClipStorageLimit(settings.ClipStorageLimitGB, settings.ClipStorageWarningPercent);
            if (bytes >= limit.WarnAt)
            {
                storageWarning = bytes >= limit.Bytes ? "Clip storage limit reached"
                    : $"{(limit.Bytes - bytes) / 1e9:0.##} GB left before the clip limit";
                message += " · " + storageWarning;
            }
        }
        var partial = ClipNotificationDetails.PartialWarning(receipt);
        if (partial != null) message = string.Format(CopyText.Get("PartialMessage"), partial, message);
        var details = new ClipNotificationDetails(receipt.GameContext, receipt.ArchivePending ? null : SavedClipTitle(receipt),
            source,
            receipt.ActualVideoDuration is { } duration ? Fmt.CompactDuration(duration.TotalSeconds) : null,
            receipt.VideoOutput is { Width: > 0, Height: > 0 } video ? $"{video.Width} × {video.Height}" : null,
            receipt.VideoOutput?.AverageFps is > 0 and var fps && double.IsFinite(fps) ? $"{fps:0.##} FPS" : null,
            HotkeyActive ? $"Save clip · {new Hotkey(AppSettings.Current.HotkeyModifiers, AppSettings.Current.HotkeyKey)}" : null)
        { StorageWarning = storageWarning, Partial = partial, Pending = receipt.ArchivePending,
            Subject = receipt.DesktopSource != null ? "Desktop" : null };
        var activityId = Application.Current is App { NativeProduction: true } ? NativeUi.ShellActivityHistory.Current.RecordSaved(receipt) : (long?)null;
        if (activityId is long id) Copies.Publish(id, receipt);
        ShowClipFeedback(ClipEvent.Saved, message, details, activityId);
        if (AppSettings.Current.RecordingDiagnostics)
            Log.Event(DiagnosticCategory.Capture, FormattableString.Invariant($"Durable feedback: dispatcher {System.Diagnostics.Stopwatch.GetElapsedTime(queued, started).TotalMilliseconds:F0} ms, delivery {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms."));
        });
    }

    // Final media and its metadata are durable before ReplaySaved. Index the file
    // even when no window is open or the watcher has not attached to a new folder.
    private async Task IngestNativeRecordedPublicationAsync(string path)
    {
        bool indexed = false;
        try
        {
            indexed = await Library.PersonalLibrary.Current.IndexPublishedRecordingAsync(path, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Library, "Could not index saved recording", ex);
        }
        try
        {
            if (_window != null && Application.Current is App { NativeProduction: true } &&
                Application.Current.MainWindow is NativeUi.NativeWindow native)
            {
                if (indexed) native.RefreshRecordedLibraryPublication();
                else native.QueueRecordedLibraryPublication(path);
            }
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Library, "Could not queue saved recording refresh", ex);
        }
    }

    private readonly Queue<ReplaySaveReceipt> _cropQueue = new();
    private Task _cropWork = Task.CompletedTask;

    private bool TryQueueRecordingCrop(ReplaySaveReceipt receipt)
    {
        if (!AppSettings.Current.AutoCropNewRecordings || !Library.PersonalLibrary.Enabled ||
            _recorderCommandsClosing || receipt.ArchiveCleanupPending ||
            receipt.PublishedMedia == null || receipt.PublishedDetails == null) return false;
        if (_cropQueue.Count >= 8)
        {
            NativeUi.ShellActivityHistory.Current.RecordNotice("Auto crop is busy. Use Crop in the editor for this clip.");
            return false;
        }
        _cropQueue.Enqueue(receipt);
        if (_cropWork.IsCompleted) _cropWork = ProcessRecordingCropsAsync(_autoRemuxStop.Token);
        return true;
    }

    private async Task ProcessRecordingCropsAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _cropQueue.TryDequeue(out var receipt))
        {
            var source = receipt.PublishedMedia!;
            try
            {
                if (!AppSettings.Current.AutoCropNewRecordings) continue;
                bool preserve = AppSettings.Current.AutoFitPreserveOverlays;
                var library = Library.PersonalLibrary.Current;
                var draft = await Task.Run(async () =>
                {
                    if (await library.ReadEditDraftAsync(source.Path, source.Stamp).WaitAsync(token) != null) return null;
                    return await Media.AutomaticCropExport.AnalyzeRecordingAsync(source, receipt.PublishedDetails!, preserve, token);
                }, token);
                if (draft != null && AppSettings.Current.AutoCropNewRecordings && !token.IsCancellationRequested)
                    await library.SaveEditDraftAsync(source.Path, source.Stamp, null, draft, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Library.LibraryConflictException) { /* Preserve edits made during analysis. */ }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Editor, "Saved clip auto crop unavailable", ex); }
            finally
            {
                if (!token.IsCancellationRequested) QueueAutomaticRemux(receipt);
            }
        }
    }

    internal static bool ReadyForAutomaticRemux(ReplaySaveReceipt receipt) =>
        !receipt.ArchiveCleanupPending && receipt.PublishedMedia != null && receipt.PublishedDetails != null &&
        System.IO.Path.GetExtension(receipt.Path).Equals(".mkv", StringComparison.OrdinalIgnoreCase);

    private void QueueAutomaticRemux(ReplaySaveReceipt receipt)
    {
        _dispatcher.VerifyAccess();
        if (!RecorderCommandsAllowed || Application.Current is not App { NativeProduction: true } ||
            !ReadyForAutomaticRemux(receipt)) return;
        if (!_autoRemux.TryEnqueue(receipt, System.Diagnostics.Stopwatch.GetTimestamp()))
        {
            NotifySource("MKV retained", "Automatic MP4 conversion could not be queued. The original is available in Gallery.");
            return;
        }
        _autoRemuxTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250),
            DispatcherPriority.Background, (_, _) => PollAutomaticRemux(), _dispatcher);
        _autoRemuxTimer.Start();
    }

    private static bool ViewingClip(Media.MediaSource media) =>
        Application.Current?.MainWindow is NativeUi.NativeWindow window && window.IsViewing(media);

    private void PollAutomaticRemux()
    {
        var recorder = Recorder.Instance;
        bool allowed = RecorderCommandsAllowed;
        if (_autoRemux.Active is { } active)
        {
            // An open clip cannot be replaced: step aside without a failure and convert it after it closes.
            if (!allowed || _autoRemux.Running is { } converting && ViewingClip(converting) ||
                !recorder.TryWithAutomaticRemuxIdle(active.Idle, _ => true))
                active.Interrupt(recorderBusy: allowed);
            return;
        }
        if (_autoRemux.Count == 0)
        {
            _autoRemuxTimer?.Stop();
            return;
        }
        (long Capture, long Save)? idle = null;
        if (allowed)
            recorder.TryWithAutomaticRemuxIdle(null, observed => { idle = observed; return true; });
        if (_autoRemux.TryStart(idle, out var queued, session =>
            !recorder.IsRecordingSession(session) && !ReplayAutoConsolidation.Current.BlocksSession(session), ViewingClip) is { } attempt)
        {
            var completion = _autoRemuxTail = RunAutomaticRemuxAsync(recorder, queued.Receipt, queued.Queued, attempt);
            var original = queued.Receipt.PublishedMedia;
            Copies.AutomaticRemux = source => source == original ? completion : null;
        }
    }

    private async Task RunAutomaticRemuxAsync(Recorder recorder, ReplaySaveReceipt receipt,
        long queued, AutomaticRemuxAttempt attempt)
    {
        var token = attempt.Token;
        bool retry = false;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            Log.Structured(DiagnosticCategory.Library, "remux", new { stage = "automatic-start",
                receipt.SessionId, saveId = receipt.FollowUp?.SaveId, receipt.ArchiveJobId });
            var result = await Task.Run(async () =>
            {
                attempt.RequireAdmission(recorder.TryWithAutomaticRemuxIdle(attempt.Idle, _ => true));
                token.ThrowIfCancellationRequested();
                return await Library.PersonalLibrary.Current.RemuxFreshRecordingAsync(receipt, token,
                    beginAutomaticCommit: () => attempt.RequireAdmission(
                        recorder.TryWithAutomaticRemuxIdle(attempt.Idle, _ => attempt.TryBeginCommit())))
                    .ConfigureAwait(false);
            }, token);
            retry = attempt.ShouldRetry(result);
            if (result?.VerifiedReplacement is { } replacement && receipt.PublishedMedia == replacement.Original)
                Copies.Remux(replacement.Original, replacement.Output);
            Log.Structured(DiagnosticCategory.Library, "remux", new { stage = "automatic-finished",
                receipt.SessionId, saveId = receipt.FollowUp?.SaveId, receipt.ArchiveJobId,
                status = result?.Status.ToString() ?? "no-action", retry });
            if (AppSettings.Current.RecordingDiagnostics)
                Log.Event(DiagnosticCategory.Library, FormattableString.Invariant(
                    $"Automatic remux: queue {System.Diagnostics.Stopwatch.GetElapsedTime(queued, started).TotalMilliseconds:F0} ms, processing {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms."));
            if (result?.IndexChanged == true && _window != null &&
                Application.Current.MainWindow is NativeUi.NativeWindow native)
                native.QueueRecordedLibraryPublication(result.Output ?? result.Source);
            if (!retry && result?.Error is { } error && !_recorderCommandsClosing)
                NotifySource("MP4 conversion needs attention", error);
        }
        catch (AutomaticRemuxDeferredException)
        {
            retry = attempt.RecorderBusy;
        }
        catch (OperationCanceledException) when (attempt.WasInterrupted && token.IsCancellationRequested)
        {
            retry = attempt.RecorderBusy;
        }
        catch (Library.LibraryConflictException ex)
        {
            if (!_recorderCommandsClosing && _window != null) NotifySource("MP4 conversion needs attention", ex.Message);
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Library, "Automatic MP4 remux did not complete", ex);
            if (_window != null && !_recorderCommandsClosing)
                NotifySource("MP4 conversion not completed", "See Gallery or storage recovery.");
        }
        finally
        {
            try { await attempt.DisposeAsync(); }
            catch (Exception ex) { Log.Failure(DiagnosticCategory.Library, "Automatic remux cancellation failed", ex); }
            _autoRemux.Finish(retry && RecorderCommandsAllowed);
        }
    }

    private void OnClipCompressed(Media.MediaSource original, Media.MediaSource output) => _dispatcher.BeginInvoke(() =>
    {
        if (_window == null || _recorderCommandsClosing) return;
        Copies.Remux(original, output);
        if (Application.Current.MainWindow is NativeUi.NativeWindow native)
            native.QueueRecordedLibraryPublication(output.Path);
    });

    private void StopAutomaticRemux()
    {
        _autoRemuxTimer?.Stop();
        _autoRemux.Stop();
    }

    private void OnRecorderState(RecorderState state) => _dispatcher.BeginInvoke(() =>
    {
        if (_window == null) return;
        // A queued worker notification may describe a superseded graph.
        state = Recorder.Instance.State;
        UpdateTooltip();
        if (AppProfile.IsPersonal)
        {
            bool enabled = AppSettings.Current.RecordingEnabled;
            if (enabled && !_replayEnabled)
                ShowClipFeedback(ClipEvent.ReplayEnabled, "Ready to buffer eligible games.",
                    new(null, null, null, null, Hotkey: HotkeyActive
                        ? $"Save clip · {new Hotkey(AppSettings.Current.HotkeyModifiers, AppSettings.Current.HotkeyKey)}" : null));
            _replayEnabled = enabled;
            var current = Recorder.Instance.Feedback;
            bool desktopActive = state.Running && state.Mode == RecordingMode.ManualDesktop && enabled;
            if (!_desktopRunning && current?.Mode == RecordingMode.ManualDesktop)
            {
                ShowClipFeedback(ClipEvent.DesktopStarted, current.Summary,
                    new(null, null, null, null) { Subject = "Desktop" });
                _desktopRunning = true;
            }
            else if (_desktopRunning && !desktopActive)
            {
                ShowClipFeedback(ClipEvent.DesktopStopped, "Manual desktop capture has ended.",
                    new(null, null, null, null) { Subject = "Desktop" });
                _desktopRunning = false;
            }
            _recordingIndicator.Refresh(current);
            if (TryAnnounceGame(current, ref _announcedGameEpoch))
            {
                ShowClipFeedback(ClipEvent.GameStarted, current!.Summary,
                    current.Subject is { } game ? new(game, null, null, null) : null);
            }
        }
        // Critical recorder failures use independently enabled Windows and overlay channels.
        // The old source guidance path is Windows-only, so exclude these modes to avoid
        // an early Windows toast and a later duplicate critical alert.
        if (state.Mode is RecordingMode.Recovering or RecordingMode.Unavailable)
        {
            _captureAlertTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(5),
                DispatcherPriority.Background, (_, _) =>
                {
                    if (RecorderCommandsAllowed) CheckCaptureAlert(Recorder.Instance.State);
                }, _dispatcher);
            _captureAlertTimer.Start();
        }
        else _captureAlertTimer?.Stop();

        CheckCaptureAlert(state);
        if (Recorder.Instance.TakeCaptureNotice() is { } captureNotice) NotifySource("Capture method changed", captureNotice);
        string? guidance = state.Mode is RecordingMode.Recovering or RecordingMode.Unavailable
            ? null : state.Running ? null : SourceGuidance(state.Error);
        if (guidance != null && guidance != _lastSourceGuidance)
            NotifySource("Recording source unavailable", guidance);
        _lastSourceGuidance = guidance;
    });

    private void CheckCaptureAlert(RecorderState state)
    {
        var alert = _captureAlerts.Observe(state.Mode, AppSettings.Current.RecordingEnabled,
            !string.IsNullOrWhiteSpace(state.Error), state.Running && state.ReadyEpoch.HasValue);
        if (alert == CaptureAlertKind.None || _window == null) return;
        bool interrupted = alert == CaptureAlertKind.Interrupted;
        string title = interrupted ? $"{AppProfile.Name} recording interrupted" : $"{AppProfile.Name} recording restored";
        string message = interrupted
            ? state.Mode == RecordingMode.Recovering
                ? $"Capture has not recovered. {AppProfile.Name} is retrying automatically. The old replay buffer was cleared. " + state.Error
                : $"{AppProfile.Name} cannot record the authorized source. Check Recording settings. " + state.Error
            : "Capture resumed on an authorized display with a fresh replay buffer.";

        var channels = CriticalCaptureChannels(AppSettings.Current);
        var activityId = Application.Current is App { NativeProduction: true } ? NativeUi.ShellActivityHistory.Current.RecordRecorderEvent(title,message,interrupted) : (long?)null;
        if (channels.Windows) { Notify(title, message, warning: interrupted); _activityBalloonId=activityId; }
        if (channels.Overlay)
        {
            // A serious warning must stay readable even when the normal clip style is
            // image-only, a custom GIF/WebM, or a tiny short-duration badge.
            var options = CriticalCaptureOverlayOptions(AppSettings.Current.ClipOverlay);
            _ = ShowOverlayAsync(options, title, !interrupted, null, message, critical: true);
        }
    }

    internal static (bool Windows, bool Overlay) CriticalCaptureChannels(AppSettings settings) =>
        (settings.ClipWindowsNotification, settings.ClipOverlay?.Enabled == true);

    internal static ClipOverlayOptions CriticalCaptureOverlayOptions(ClipOverlayOptions? configured) =>
        (configured ?? new()).Banner() with
        {
            Style = OverlayStyle.Compact,
            ImageOnly = false,
            ImagePath = null,
            Seconds = 5,
            Size = Math.Max(72, (configured ?? new()).Size),
        };

    private static string? SourceGuidance(string? error) => AppProfile.IsPersonal ? error : null;

    internal static bool SourceWindowsNotificationAllowed(bool personal, AppSettings settings) =>
        !personal || settings.ClipWindowsNotification;

    private void NotifySource(string title, string message)
    {
        long? id = Application.Current is App { NativeProduction: true }
            ? NativeUi.ShellActivityHistory.Current.RecordRecorderEvent(title, message, title != "Manual default changed") : null;
        ShowSourceNotification(title, message, id);
    }

    private void ShowSourceNotification(string title, string message, long? activityId)
    {
        if (!SourceWindowsNotificationAllowed(AppProfile.IsPersonal, AppSettings.Current)) return;
        Notify(title, message);
        _sourceBalloonShown = true;
        _activityBalloonId = activityId;
    }

    internal static bool SuppressIdleClipWarning(bool isPersonal, bool notifyWhenInactive, RecordingMode mode) =>
        isPersonal && !notifyWhenInactive && mode is RecordingMode.Off or RecordingMode.Armed;

    private void OnSaveFailed(ReplaySaveFailure failure)
    {
        var kind = failure.Inactive ? ClipEvent.Inactive : ClipEvent.Failed;
        _dispatcher.BeginInvoke(() =>
        {
            var activityId = Application.Current is App { NativeProduction: true } ? NativeUi.ShellActivityHistory.Current.RecordSaveFailed(failure) : null;
            ShowClipFeedback(kind, failure.Message, activityId: activityId);
        });
    }

    internal static bool TryAnnounceGame(ReadyCapture? current, ref long? lastEpoch)
    {
        if (current is not { Mode: RecordingMode.GameTriggered } || lastEpoch == current.Epoch) return false;
        lastEpoch = current.Epoch;
        return true;
    }

    internal void RefreshRecordingIndicator() => _recordingIndicator.Refresh();
    internal string RecordingIndicatorStatus => _recordingIndicator.Status;
    internal string PreviewRecordingIndicator(bool warning = false) => _recordingIndicator.Preview(warning);

    private void ShowClipFeedback(ClipEvent kind, string message, ClipNotificationDetails? details = null, long? activityId = null)
    {
        if (_window == null)
        {
            if (kind == ClipEvent.Saved) Log.Event(DiagnosticCategory.General, "Saved notification skipped: host window unavailable");
            return;
        }
        var settings = AppSettings.Current;
        var feedback = ClipFeedback.From(settings, kind, message);
        if (kind == ClipEvent.Saved)
        {
            Log.Event(DiagnosticCategory.General, "Saved notification evaluated");
            if (feedback.BannerOverlay != null) Log.Event(DiagnosticCategory.General, "Saved notification banner selected");
            else Log.Event(DiagnosticCategory.General, "Saved notification banner not selected");
            if (feedback.ImageOverlay != null) Log.Event(DiagnosticCategory.General, "Saved notification image selected");
            else Log.Event(DiagnosticCategory.General, "Saved notification image not selected");
            if (feedback.Sound) Log.Event(DiagnosticCategory.General, "Saved notification sound selected");
            if (feedback.Windows) Log.Event(DiagnosticCategory.General, "Saved notification Windows channel selected");
        }
        if (feedback.Sound) _ = PlaySavedFeedbackAsync(settings.ClipSoundOutputId, settings.ClipSoundVolume, settings.ClipSoundFilePath);
        if (feedback.Windows) { Notify(feedback.Title, feedback.Message); _activityBalloonId=activityId; }
        if (feedback.BannerOverlay is { } banner)
            _ = ShowOverlayAsync(banner, feedback.Title, feedback.Success, details,
                details == null ? feedback.Message : null, saved: kind == ClipEvent.Saved, eventKind: kind);
        if (feedback.ImageOverlay is { } image)
            _ = ShowOverlayAsync(image, feedback.Title, feedback.Success, details,
                saved: kind == ClipEvent.Saved, imageChannel: true);
    }

    private static async Task PlaySavedFeedbackAsync(string? endpoint, int volume, string? customPath)
    {
        try
        {
            if (!await ClipSound.PlayAsync(endpoint, volume, customPath))
                Log.Event(DiagnosticCategory.General, "Saved notification sound could not be played", DiagnosticSeverity.Warning);
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.General, "Saved notification sound failed", ex);
        }
    }

    private ClipEvent? _feedbackBannerEvent;
    private bool _feedbackBannerCritical;

    internal static (bool Banner, bool Image) RetainFeedbackOverlays(AppSettings settings, ClipEvent? bannerEvent, bool critical)
    {
        var banner = critical ? CriticalCaptureChannels(settings).Overlay :
            bannerEvent is { } kind ? ClipFeedback.From(settings, kind, "").BannerOverlay != null :
            settings.ClipNotificationsEnabled && settings.ClipOverlay?.Enabled == true;
        return (banner, ClipFeedback.From(settings, ClipEvent.Saved, "").ImageOverlay != null);
    }

    internal void RefreshClipFeedbackPreferences()
    {
        var retain = RetainFeedbackOverlays(AppSettings.Current, _feedbackBannerEvent, _feedbackBannerCritical);
        if (!retain.Banner) _clipOverlay.Hide();
        if (!retain.Image) _clipImageOverlay?.Hide();
    }

    internal void HideClipOverlay()
    {
        _clipOverlay.Hide();
        _clipImageOverlay?.Hide();
    }

    internal void TestClipOverlay(bool banner = false, bool image = false, bool savedBanner = false)
    {
        var options = (AppSettings.Current.ClipOverlay ?? new()).Migrate();
        var details = new ClipNotificationDetails("Terraria", "Example clip", "Game · Entire display", "30 s", "1920 × 1080", "60 FPS", "Alt+F10");
        if (banner)
        {
            _ = ShowOverlayAsync(options.Banner(), "Instant replay enabled", true, null, "Waiting for an eligible game.");
            return;
        }
        if (savedBanner || image)
        {
            if (savedBanner)
                _ = ShowOverlayAsync(options.Banner(options.Style == OverlayStyle.Detailed) with { HideSavedBannerFromCapture = false }, "Clip Saved", true, details, saved: true);
            if (image)
                _ = ShowOverlayAsync(options.Image(), "Clip Saved", true, details, saved: true, imageChannel: true);
            return;
        }
        var feedback = ClipFeedback.From(AppSettings.Current, ClipEvent.Saved, "Example clip");
        if (feedback.BannerOverlay is { } saved)
            _ = ShowOverlayAsync(saved, "Clip Saved", true, details, saved: true);
        if (feedback.ImageOverlay is { } celebration)
            _ = ShowOverlayAsync(celebration, "Clip Saved", true, details, saved: true, imageChannel: true);
        // Settings preview must never emit a real Windows notification.
        // For Windows-only preference, show a clearly synthetic local overlay instead.
        if (feedback.Windows && feedback.BannerOverlay == null && feedback.ImageOverlay == null)
            _ = ShowOverlayAsync(options.Banner() with { HideSavedBannerFromCapture = false },
                "Clip Saved (preview)", true, details, saved: true);
    }

    // Explicit Settings preview, not a recorder event: no Windows notification, sound, history or recorder command.
    internal void TestEventBanner(BannerKind kind)
    {
        if(kind==BannerKind.Saved){TestClipOverlay(savedBanner:true);return;}
        if(kind==BannerKind.ReplayEnabled){TestClipOverlay(banner:true);return;}
        if(FeedbackEventPreview.For(kind) is not {} sample)return;
        var configured=AppSettings.Current.ClipOverlay??new();
        var options=sample.Critical?CriticalCaptureOverlayOptions(configured):configured.Banner();
        _=ShowOverlayAsync(options,sample.Title,sample.Success,null,sample.Message);
    }

    private async Task ShowOverlayAsync(ClipOverlayOptions options, string title, bool success,
        ClipNotificationDetails? details, string? message = null, ClipOverlayOptions? missingImageFallback = null,
        bool saved = false, bool imageChannel = false, ClipEvent? eventKind = null, bool critical = false)
    {
        if (!imageChannel) { _feedbackBannerEvent = eventKind; _feedbackBannerCritical = critical; }
        try
        {
            var overlay = imageChannel ? (_clipImageOverlay ??= new ClipNotificationOverlay()) : _clipOverlay;
            await overlay.ShowAsync(options, title, success, details, message, missingImageFallback,
                saved);
        }
        catch (Exception ex) { Log.Failure(DiagnosticCategory.General, "Clip overlay unavailable", ex); }
    }

    private void UpdateTooltip()
    {
        if (!_iconAdded) return;
        var r = Recorder.Instance;
        string state = r.IsRunning
            ? (ActiveSaveShortcut is { } shortcut ? $"Recording · {shortcut} saves a clip" : "Recording")
            : r.State.Mode == RecordingMode.Recovering ? "Recovering display capture…"
            : r.Error != null ? "Not recording: " + r.Error
            : r.State.Mode == RecordingMode.Armed ? "Waiting for a game · not capturing" : "Recording is off";
        var data = NewIconData();
        data.uFlags = NIF_TIP | NIF_SHOWTIP;
        if (AppProfile.IsPersonal)
        {
            var badge = RecordingStatusIcon.From(AppSettings.Current.RecordingEnabled, r.State, FullRecordingStatusNow.Phase);
            if (badge == RecordingBadge.Manual) state = NativeUi.RecordingText.Get("recording.taskbar.active");
            if (!_statusIcons.ContainsKey(badge))
                _statusIcons[badge] = RecordingStatusIcon.MakeTrayIcon(_icon, badge);
            var icon = _statusIcons.GetValueOrDefault(badge);
            data.hIcon = icon != IntPtr.Zero ? icon : _icon;
            data.uFlags |= NIF_ICON;
        }
        data.szTip = Truncate(AppProfile.Name + " — " + state, 127);
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private void AddTrayIcon()
    {
        var data = NewIconData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP;
        data.uCallbackMessage = TrayCallback;
        data.hIcon = _icon;
        data.szTip = AppProfile.Name;
        _iconAdded = Shell_NotifyIcon(NIM_ADD, ref data);
        data.uTimeoutOrVersion = 4; // NOTIFYICON_VERSION_4: event in LOWORD(lParam)
        Shell_NotifyIcon(NIM_SETVERSION, ref data);
        UpdateTooltip();
    }

    private NOTIFYICONDATAW NewIconData() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _window?.Handle ?? IntPtr.Zero,
        uID = 1,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            long receivedTick = System.Diagnostics.Stopwatch.GetTimestamp();
            int id = wParam.ToInt32();
            var command = (RecordingCommand)(id & 0xFF);
            var chord = lParam.ToInt32();
            var key = new Hotkey(chord & 0xF, (chord >> 16) & 0xFFFF);
            if (RecordingHotkeys.MatchesMessage(id, _hotkeyIds.GetValueOrDefault(command, (int)command),
                HotkeyState(command), RecordingHotkeys.Read(AppSettings.Current, command), key, RecorderCommandsAllowed))
            {
                if (_captureHotkey is { } capture) capture(key);
                else if (RecordingHotkeys.CanDispatch(command, AppSettings.Current, AppProfile.IsPersonal, Recorder.Instance.IsRunning))
                    RunRecordingCommand(command, receivedTick);
                handled = true;
            }
        }
        else if (msg == 0x0219 && wParam == (IntPtr)0x8000 && !_readOnlyPreview && AppProfile.IsPersonal)
        {
            // WM_DEVICECHANGE / DBT_DEVICEARRIVAL. The worker rechecks the pinned physical destination.
            Recorder.Instance.ResumePendingArchive();
        }
        else if (msg == TrayCallback)
        {
            switch (lParam.ToInt32() & 0xFFFF)
            {
                case 0x0202: // WM_LBUTTONUP
                case 0x0400: // NIN_SELECT
                case 0x0401: // NIN_KEYSELECT
                    QueueTrayOpen();
                    break;
                case 0x0405: // NIN_BALLOONUSERCLICK
                    if (_activityBalloonId is long activityId)
                    {
                        OpenRequested?.Invoke();
                        if(Application.Current.MainWindow is NativeUi.NativeWindow native)
                            _dispatcher.BeginInvoke(new Action(()=>native.RevealActivity(activityId)),DispatcherPriority.ApplicationIdle);
                    }
                    else if (_sourceBalloonShown) RecordingSettingsRequested?.Invoke();
                    else if (_updateBalloonShown) UpdateRequested?.Invoke();
                    else OpenRequested?.Invoke();
                    break;
                case 0x007B: // WM_CONTEXTMENU
                case 0x0205: // WM_RBUTTONUP
                    ShowMenu();
                    break;
            }
            handled = true;
        }
        else if (msg == TaskbarCreated)
        {
            AddTrayIcon(); // Explorer restarted
        }
        return IntPtr.Zero;
    }

    // Let Explorer finish dispatching the notification-area callback before
    // opening/activating our WPF window. Never manipulate Explorer's flyout.
    private void QueueTrayOpen()
    {
        if (_trayOpen?.Status == DispatcherOperationStatus.Pending) return;
        _trayOpen = _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _trayOpen = null;
            if (_window != null && !App.IsQuittingForUpdate) OpenRequested?.Invoke();
        }));
    }

    private void ShowMenu()
    {
        var recorder = Recorder.Instance;
        var s = AppSettings.Current;
        var menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        menu.Items.Add(Item("Open " + AppProfile.Name, QueueTrayOpen, bold: true));
        if (_readOnlyPreview)
        {
            menu.Items.Add(Item("Preview - recording disabled", () => { }, enabled: false));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Quit preview", () => QuitRequested?.Invoke()));
            if (_window != null) SetForegroundWindow(_window.Handle);
            menu.IsOpen = true;
            return;
        }
        if (Application.Current is App { NativeProduction: true })
        {
            var latest = Copies.LastPublication;
            var profile = PublishedClipCopies.Profile(s);
            menu.Items.Add(CopyLastItem(latest?.CopySource, profile, source => { if (latest != null) _ = Copies.CopyAsync(latest, profile); }));
        }
        if (CanRefresh?.Invoke() == true) menu.Items.Add(Item("Refresh visible page", () => RefreshRequested?.Invoke()));
        if (!recorder.IsRunning && SourceGuidance(recorder.Error) is { } guidance)
        {
            var sourceItem = Item("Recording source unavailable · Settings…", () => RecordingSettingsRequested?.Invoke());
            sourceItem.ToolTip = guidance;
            menu.Items.Add(sourceItem);
        }
        menu.Items.Add(Item(ActiveSaveShortcut is { } shortcut ? $"Save clip ({shortcut})" : "Save clip",
            () => RunRecordingCommand(RecordingCommand.SaveClip), enabled: recorder.IsRunning));
        if (AppProfile.IsPersonal && FullRecording is { } fullRecording)
        {
            bool recording = FullRecordingStatusNow.Active;
            menu.Items.Add(Item(RecordingText.Get(recording ? "recording.tray.stop" : "recording.tray.start"),
                ToggleFullRecording, enabled: recording || fullRecording.Admission.Allowed || OffersPrimaryRecording));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(s.RecordingEnabled ? "Turn recording off" : "Turn recording on",
            () => RunRecordingCommand(RecordingCommand.ToggleMaster)));
        if (AppProfile.IsPersonal)
        {
            bool desktopRequested = s.PersistentDesktopEnabled || recorder.ManualDesktopRequested;
            menu.Items.Add(Item(desktopRequested ? "Stop desktop recording" : "Start desktop recording",
                () => SetManualDesktop(recorder, start: !desktopRequested)));
            if (desktopRequested)
            {
                menu.Items.Add(Item("Switch to next authorized display", () => RunRecordingCommand(RecordingCommand.SwitchMonitor)));
                var authorize = new MenuItem { Header = "Switch desktop display…" };
                foreach (var monitor in Monitors.List().Where(m => m.CaptureIdentity is { } identity &&
                    CaptureSourcePolicy.HasExplicitDisplayPermission(AppSettings.Current, identity)))
                    authorize.Items.Add(Item(monitor.Label, () => SwitchManualDisplay(recorder, monitor)));
                authorize.IsEnabled = authorize.Items.Count > 0;
                menu.Items.Add(authorize);
            }
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Quit", () => QuitRequested?.Invoke()));
        if (_window != null) SetForegroundWindow(_window.Handle); // so the menu closes when clicking elsewhere
        menu.IsOpen = true;
    }

    private void RunRecordingCommand(RecordingCommand command, long? receivedTick = null)
    {
        if (!RecorderCommandsAllowed) return;
        var recorder = Recorder.Instance;
        var settings = AppSettings.Current;
        switch (command)
        {
            case RecordingCommand.SaveClip:
                _ = RequestSaveClipAsync(receivedTick);
                break;
            case RecordingCommand.ToggleMaster when AppProfile.IsPersonal:
                _ = ToggleRecordingMasterAsync(recorder);
                break;
            case RecordingCommand.ToggleMaster:
                settings.RecordingEnabled = !settings.RecordingEnabled;
                settings.Save();
                _ = recorder.ApplySettingsAsync();
                break;
            case RecordingCommand.ToggleDesktop when AppProfile.IsPersonal:
                SetManualDesktop(recorder, start: !(settings.PersistentDesktopEnabled || recorder.ManualDesktopRequested));
                break;
            case RecordingCommand.SwitchMonitor when AppProfile.IsPersonal:
                _ = SwitchMonitorAsync(recorder);
                break;
            case RecordingCommand.ToggleRecording when AppProfile.IsPersonal:
                ToggleFullRecording();
                break;
            case RecordingCommand.ToggleCameraVisibility when AppProfile.IsPersonal && settings.Camera.ToggleAllowed:
                if (recorder.SaveCamera(settings.Camera with { Visible = !settings.Camera.Visible }))
                    RefreshRecordingIndicator();
                else
                    NotifySource("Could not apply camera preference", "Camera visibility change was not confirmed.");
                break;
        }
    }

    private void RunLibraryMaintenance()
    {
        ClipSharing.CleanupExpired();
        if (_readOnlyPreview || AppSettings.SaveDisabled || _recorderCommandsClosing ||
            !Library.PersonalLibrary.Enabled || AppSettings.Current.CombinedOriginalRetentionDays < 0 ||
            Recorder.Instance.IsRunning || !ReplayAutoConsolidation.Current.WhenIdle().IsCompleted ||
            !_combinedCleanupTail.IsCompleted) return;
        _combinedCleanupTail = Library.PersonalLibrary.Current.ReplayOverlaps.CleanupDueAsync(
            AppSettings.Current, _autoRemuxStop.Token);
    }

    internal async Task CancelRecorderReconfigureAsync()
    {
        _recorderCommandsClosing = true;
        _voiceLab?.Dispose();
        _captureHotkey = null;
        _nativeReconfigureTimer?.Stop();
        await FinishFullRecordingForShutdownAsync();
        StopAutomaticRemux();
        _autoRemuxStop.Cancel();
        await _nativeReconfigureTask;
        await _autoRemuxTail;
        await Media.AutomaticCompression.Current.StopAsync();
        await _cropWork;
        await _combinedCleanupTail;
    }
    internal void ScheduleRecorderReconfigure()
    {
        if(!RecorderCommandsAllowed)return;
        _nativeReconfigureTimer??=new DispatcherTimer(TimeSpan.FromMilliseconds(350),DispatcherPriority.Background,async (_,_)=>{
            _nativeReconfigureTimer!.Stop();
            if(!RecorderCommandsAllowed)return;
            _nativeReconfigureTask=ApplyNativeSettingsAfterAsync(_nativeReconfigureTask);
            await _nativeReconfigureTask;
        },_dispatcher);
        _nativeReconfigureTimer.Stop();_nativeReconfigureTimer.Start();
    }
    private async Task ApplyNativeSettingsAfterAsync(Task prior)
    {
        await prior;if(!RecorderCommandsAllowed)return;
        try{await Recorder.Instance.ApplySettingsAsync();}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Settings,"Recording preferences could not be applied",ex);NotifySource("Recording configuration error","Settings were saved, but the recorder could not apply them.");}
    }
    internal Task<AudioRoutingApplyResult> RequestAudioRoutingAsync(AudioRoutingPreferences baseline, AudioRoutingPreferences requested)
    {
        _dispatcher.VerifyAccess();
        if (!RecorderCommandsAllowed) return Task.FromResult(AudioRoutingApplyResult.Rejected);
        var pending = ApplyAudioRoutingAfterAsync(_nativeReconfigureTask, baseline.Copy(), requested.Copy());
        _nativeReconfigureTask = pending;
        return pending;
    }

    private async Task<AudioRoutingApplyResult> ApplyAudioRoutingAfterAsync(Task prior, AudioRoutingPreferences baseline, AudioRoutingPreferences requested)
    {
        try
        {
            await prior;
            if (!RecorderCommandsAllowed) return AudioRoutingApplyResult.Rejected;
            return await Recorder.Instance.ApplyAudioRoutingAsync(baseline, requested);
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Audio, "Could not apply audio routing", ex);
            return AudioRoutingApplyResult.UnknownFailure;
        }
    }

    // Settings commands use the same queue as audio reconfiguration, so shutdown
    // drains the admitted operation and rejects queued work after closing begins.
    private Task<bool> QueueRecorderSetting(Func<Task<bool>> operation)
    {
        _dispatcher.VerifyAccess();
        if (!RecorderCommandsAllowed) return Task.FromResult(false);
        var pending = ExecuteAfterAsync(_nativeReconfigureTask);
        _nativeReconfigureTask = pending;
        return pending;

        async Task<bool> ExecuteAfterAsync(Task prior)
        {
            try
            {
                await prior;
                return RecorderCommandsAllowed && await operation();
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Recording setting could not be confirmed", ex);
                return false;
            }
        }
    }

    // Session-scoped diagnostic events are separate from persisted graph timing.
    // Use the existing bounded, categorized/redacted log, not private paths,
    // settings dumps, captures or raw process inventories.
    internal bool RecordingDiagnosticLogEnabled => RecorderCommandsAllowed && Log.IndependentlyEnabled;

    internal RecordingPreferenceResult RequestRecordingDiagnosticLog(bool expected, bool requested)
    {
        _dispatcher.VerifyAccess();
        if (!RecorderCommandsAllowed)
            return RecordingPreferenceResult.Rejected("Live diagnostics are not admitted.");
        if (Log.IndependentlyEnabled != expected)
            return RecordingPreferenceResult.Rejected("Diagnostic logging changed; refresh before applying.");
        if (expected != requested) Log.SetEnabled(requested);
        return Log.IndependentlyEnabled == requested ? RecordingPreferenceResult.Success :
            RecordingPreferenceResult.Rejected("Diagnostic logging could not be changed.");
    }

    internal DiagnosticSnapshot? ReadRecordingDiagnosticEvents()
    {
        _dispatcher.VerifyAccess();
        if (!RecorderCommandsAllowed || !Log.Enabled) return null;
        DiagnosticCursor cursor = default;
        return Log.Read(ref cursor);
    }

    internal async Task<RecorderDiagnosticsSnapshot> ReadRecordingDiagnosticsAsync()
    {
        _dispatcher.VerifyAccess();
        if (RecorderCommandsAllowed)
        {
            var result = await Recorder.Instance.ReadDiagnosticsAsync();
            if (RecorderCommandsAllowed) return result;
        }
        var settings = AppSettings.Current;
        return new(false, settings.RecordingDiagnostics, false, settings.RecordingEnabled,
            null, null, null, null, null, "Live diagnostics are not admitted.");
    }

    internal async Task<RecordingPreferenceResult> RequestRecordingDiagnosticsAsync(bool expected, bool requested)
    {
        RecordingPreferenceResult? result = null;
        await QueueRecorderSetting(async () =>
        {
            result = await Recorder.Instance.SetDiagnosticsAsync(expected, requested);
            return result.Accepted;
        });
        return result ?? RecordingPreferenceResult.Rejected("Timing sampling change was not admitted.");
    }

    internal async Task<RecordingPreferenceResult> RequestRecordingRetryAsync()
    {
        RecordingPreferenceResult? result = null;
        await QueueRecorderSetting(async () =>
        {
            result = await Recorder.Instance.RetryRecordingAsync();
            return result.Accepted;
        });
        return result ?? RecordingPreferenceResult.Rejected("Recording retry was not admitted.");
    }

    internal WindowsStartupStatus ReadWindowsStartupStatus()
    {
        _dispatcher.VerifyAccess();
        return RecorderCommandsAllowed ? Startup.ReadStatus() : new(false, null, "Windows startup is not admitted.");
    }

    internal Task<RecordingPreferenceResult> RequestWindowsStartupAsync(bool expected, bool requested)
    {
        _dispatcher.VerifyAccess();
        return Task.FromResult(RecorderCommandsAllowed ? Startup.ChangeRegistration(expected, requested) :
            RecordingPreferenceResult.Rejected("Windows startup change was not admitted."));
    }

    internal async Task<RecordingPreferenceResult> RequestRecordingStartupPreferencesAsync(
        RecordingStartupPreferences expected, RecordingStartupPreferences requested)
    {
        RecordingPreferenceResult? result = null;
        await QueueRecorderSetting(() =>
        {
            var settings = AppSettings.Current;
            result = RecordingStartupPreferences.Change(settings, expected, requested,
                next => settings.TrySave(startup: next));
            return Task.FromResult(result.Accepted);
        });
        return result ?? RecordingPreferenceResult.Rejected("Startup preference change was not admitted.");
    }

    private static async Task WarmRecordingEncodersAsync()
    {
        try { await Media.VideoEncoders.GetAvailableAsync().ConfigureAwait(false); }
        catch (Exception ex) { Log.Failure(DiagnosticCategory.Capture, "Startup encoder check failed", ex); }
    }

    internal async Task<RecordingEncoderCapabilities> ReadRecordingEncoderCapabilitiesAsync(bool refresh = false)
    {
        RecordingEncoderCapabilities? result = null;
        bool admitted = await QueueRecorderSetting(async () =>
        {
            result = await Recorder.Instance.ReadEncoderCapabilitiesAsync(refresh);
            return RecorderCommandsAllowed;
        });
        return admitted && result != null ? result :
            RecordingEncoderCapabilities.Create(RecordingEncoderPreferences.Read(AppSettings.Current), null, null);
    }

    internal async Task<RecordingCameraCapabilities> ReadRecordingCameraCapabilitiesAsync()
    {
        RecordingCameraCapabilities? result = null;
        bool admitted = await QueueRecorderSetting(async () =>
        {
            result = await Recorder.Instance.ReadCameraCapabilitiesAsync();
            return RecorderCommandsAllowed;
        });
        return admitted && result != null ? result :
            RecordingCameraCapabilities.Create(AppSettings.Current.Camera, null, AppSettings.Current.Camera.PreferenceStatus);
    }

    internal CaptureEngine.CameraPreview ReadRecordingCameraPreview(byte[]? pixels = null, int[]? info = null)
    {
        _dispatcher.VerifyAccess();
        if (!RecorderCommandsAllowed) return new(CameraStatus.Off);
        if ((pixels != null && pixels.Length < CaptureEngine.CameraPreviewCapacity) ||
            (info != null && info.Length < 4) || (pixels != null && info == null))
            throw new ArgumentException("Use the bounded camera preview buffer and four metadata slots.");
        return Recorder.Instance.ReadCamera(pixels, info);
    }

    internal long BeginSettingsCameraPreview(CameraOptions expected)
    {
        _dispatcher.VerifyAccess();
        return RecorderCommandsAllowed ? Recorder.Instance.BeginSettingsCamera(expected) : 0;
    }

    internal void EndSettingsCameraPreview(long token)
    {
        _dispatcher.VerifyAccess();
        Recorder.Instance.EndSettingsCamera(token);
    }

    internal CaptureEngine.CameraPreview ReadSettingsCameraPreview(long token, byte[] pixels, int[] info)
    {
        _dispatcher.VerifyAccess();
        if (!RecorderCommandsAllowed)
        {
            Recorder.Instance.EndSettingsCamera(token);
            return new(CameraStatus.Off);
        }
        if (pixels.Length < CaptureEngine.CameraPreviewCapacity || info.Length < 4)
            throw new ArgumentException("Use the bounded camera preview buffer and four metadata slots.");
        return Recorder.Instance.ReadSettingsCamera(token, pixels, info);
    }

    internal async Task<RecordingQualityCheck> CheckRecordingQualityAsync(bool refresh)
    {
        RecordingQualityCheck? result = null;
        await QueueRecorderSetting(async () =>
        {
            result = await RecordingQualityCheck.ReadAsync(refresh);
            return RecorderCommandsAllowed;
        });
        return result ?? new(null, "Recording settings are unavailable.");
    }

    internal async Task<BeginnerSetupResult> RequestBeginnerSetupAsync(string folder, Hotkey shortcut,
        FirstClipDisplay display, CancellationToken token)
    {
        if (!RecorderCommandsAllowed || !FirstClipGuideState.CanArm(AppSettings.Current))
            return BeginnerSetupResult.SettingsUnavailable;
        // Never broaden to another display when the chosen one disappeared or changed identity.
        if (!display.IsConnected(Monitors.List()))
            return new(BeginnerSetupRecovery.Display);
        if (RecordingHotkeys.Validate(shortcut) != HotkeyRegistration.Registered)
            return new(BeginnerSetupRecovery.Shortcut, "Choose another clip shortcut.");
        var registration = SetHotkey(RecordingCommand.SaveClip, shortcut);
        if (registration is HotkeyRegistration.SaveFailed or HotkeyRegistration.CleanupFailed)
            return BeginnerSetupResult.SettingsUnavailable;
        if (registration != HotkeyRegistration.Registered)
            return new(BeginnerSetupRecovery.Shortcut, "That shortcut is unavailable. Choose another shortcut.");
        BeginnerSetupResult result = BeginnerSetupResult.SettingsUnavailable;
        await QueueRecorderSetting(async () =>
        {
            try { result = await Recorder.Instance.BeginnerSetupAsync(folder, display, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
            return result.Accepted;
        });
        if (RecorderCommandsAllowed)
        {
            RefreshRecordingIndicator();
            if (result.Accepted) RefreshRequested?.Invoke();
        }
        return result;
    }

    internal async Task<RecordingPreferenceResult> RequestRecommendedQualityAsync(RecordingQualityPreferences expected, RecordingQualityPreferences requested)
    {
        RecordingPreferenceResult? result = null;
        await QueueRecorderSetting(async () =>
        {
            result = await Recorder.Instance.SetRecommendedQualityAsync(expected, requested);
            return result.Accepted;
        });
        return result ?? RecordingPreferenceResult.Rejected("Quality change was not admitted.");
    }

    internal async Task<RecordingPreferenceResult> RequestRecordingEncoderAsync(RecordingEncoderPreferences expected,
        RecordingEncoderPreferences requested)
    {
        RecordingPreferenceResult? result = null;
        bool accepted = await QueueRecorderSetting(async () =>
        {
            result = await Recorder.Instance.SetEncoderPreferencesAsync(expected, requested);
            return result.Accepted;
        });
        return result ?? RecordingPreferenceResult.Rejected(accepted ? "Encoder result unavailable." : "Encoder change was not admitted.");
    }

    internal async Task<RecordingPreferenceResult> RequestRecordingCameraAsync(CameraOptions expected, CameraOptions requested)
    {
        RecordingPreferenceResult? result = null;
        bool accepted = await QueueRecorderSetting(async () =>
        {
            result = await Recorder.Instance.SetCameraPreferencesAsync(expected, requested);
            return result.Accepted;
        });
        if (RecorderCommandsAllowed) RefreshRecordingIndicator();
        return result ?? RecordingPreferenceResult.Rejected(accepted ? "Camera result unavailable." : "Camera change was not admitted.");
    }

    internal Task<bool> RequestDisplayPermissionAsync(string identity, bool allow) =>
        QueueRecorderSetting(() => Recorder.Instance.SetDisplayPermissionAsync(identity, allow));
    private void OnManualDefaultTopologyChanged(object? sender, EventArgs e) =>
        _dispatcher.BeginInvoke(new Action(() => _ = RefreshManualDefaultAsync()));

    private async Task RefreshManualDefaultAsync()
    {
        if (!RecorderCommandsAllowed || !AppProfile.IsPersonal ||
            (AppSettings.Current.AllowedRecordingDisplays?.Length ?? 0) == 0) return;
        string? previous = null;
        string? replacement = null;
        bool accepted = await QueueRecorderSetting(async () =>
        {
            previous = AppSettings.Current.RecordMonitorIdentity;
            bool saved = await Recorder.Instance.SelectManualTargetAsync(null);
            if (saved && !StringComparer.OrdinalIgnoreCase.Equals(previous, AppSettings.Current.RecordMonitorIdentity))
                replacement = AppSettings.Current.RecordMonitor;
            return saved;
        });
        if (accepted && replacement != null && RecorderCommandsAllowed)
            NotifySource("Manual default changed", "Future manual capture will use " + replacement + ". Display permissions are unchanged.");
    }

    internal Task<bool> RequestManualTargetAsync(string? identity)
    {
        var settings = AppSettings.Current;
        int policy = settings.ManualDesktopPolicyRevision, revision = settings.RecordingDisableRevision;
        string expected = settings.PersistentDesktopDisplay;
        return QueueRecorderSetting(() => Recorder.Instance.SelectManualTargetAsync(identity, policy, revision, expected));
    }
    internal Task<bool> RequestManualCaptureMethodAsync(CaptureEngine.MonitorBackend method) =>
        QueueRecorderSetting(() => Recorder.Instance.SetManualCaptureMethodAsync(method));
    internal Task<bool> RequestExplicitDisplayPermissionsAsync() =>
        QueueRecorderSetting(() => Recorder.Instance.RequireExplicitDisplayPermissionsAsync());
    internal Task<bool> RequestGameCaptureSourceAsync(AutomaticGameCaptureSource source, string? identity = null) =>
        QueueRecorderSetting(() => Recorder.Instance.SetGameCaptureSourceAsync(source, identity));
    internal Task<bool> RequestAutomaticObsFallbackAsync(AutomaticObsFallback fallback) =>
        QueueRecorderSetting(() => Recorder.Instance.SetAutomaticObsFallbackAsync(fallback));

    internal bool RecorderCommandsAllowed=>!_recorderCommandsClosing&&!_readOnlyPreview&&!AppSettings.SaveDisabled&&!App.IsQuittingForUpdate;
    internal async Task<CaptureEngine.DiscordBorderPermission> RequestDiscordBorderPermissionAsync(bool request)
    {
        if (!RecorderCommandsAllowed) return CaptureEngine.DiscordBorderPermission.Unsupported;
        var access = await Task.Run(() => CaptureEngine.ReadDiscordBorderPermission(request));
        if (request && access == CaptureEngine.DiscordBorderPermission.Granted && RecorderCommandsAllowed)
            await QueueRecorderSetting(() => Recorder.Instance.RefreshDiscordCaptureBorderAsync());
        return access;
    }

    internal Task<bool> RequestManualDiscordAsync(bool requested) => QueueRecorderSetting(async () =>
    {
        await Recorder.Instance.SetManualDiscordAsync(requested);
        return Recorder.Instance.ManualDiscordRequested == requested;
    });
    internal Task<bool> RequestUtilityRulesAsync(UtilityRule[] expected, UtilityRule[] requested) =>
        QueueRecorderSetting(() => Recorder.Instance.SetUtilityRulesAsync(expected,requested));

    internal Task<bool> RequestDiscordEnabledAsync(bool enabled) => QueueRecorderSetting(() =>
        Recorder.Instance.SetDiscordEnabledAsync(enabled));

    internal Task<bool> RequestDiscordPolicyAsync(bool enabled, Recording.Companion.DiscordCaptureMode mode, string edition) =>
        QueueRecorderSetting(() => Recorder.Instance.SetDiscordPolicyAsync(enabled, mode, edition));
    internal Task<bool> RequestDiscordConfigurationAsync(Recording.DiscordConfiguration expected, Recording.DiscordConfiguration requested) =>
        QueueRecorderSetting(() => Recorder.Instance.SetDiscordConfigurationAsync(requested, expected));
    internal Task<bool> RequestRecordingFolderAsync(string expected, string folder, bool keepPrevious = true) =>
        QueueRecorderSetting(() => Recorder.Instance.SetRecordingFolderAsync(expected, folder, keepPrevious));

    internal Task<bool> RequestRemoveRecordingSourceAsync(string expected, string source) =>
        QueueRecorderSetting(() => Recorder.Instance.RemoveRecordingSourceAsync(expected, source));

    internal Task<bool> RequestBeginSetupReviewAsync() =>
        QueueRecorderSetting(() => Recorder.Instance.BeginSetupReviewAsync());

    internal async Task<string?> RequestCompleteSetupAsync()
    {
        string? error = null;
        bool accepted = await QueueRecorderSetting(async () =>
        {
            error = await Recorder.Instance.CompleteSetupAsync();
            return error == null;
        });
        return accepted ? null : error ?? "Setup was not admitted. Review recording settings and try again.";
    }

    internal Task<bool> RequestRecordingEnabledAsync(bool enabled) =>
        QueueRecorderSetting(() => Recorder.Instance.ChangeRecordingEnabledAsync(enabled));

    internal Task<bool> RequestPersistentDesktopAsync(bool enabled)
    {
        _dispatcher.VerifyAccess();
        if (!RecorderCommandsAllowed || !AppProfile.IsPersonal) return Task.FromResult(false);
        var settings = AppSettings.Current;
        int policyRevision = settings.ManualDesktopPolicyRevision, disableRevision = settings.RecordingDisableRevision;
        var identity = enabled ? CaptureSourcePolicy.ResolveManualDefault(settings, Monitors.List())?.CaptureIdentity : null;
        if (enabled && identity == null) return Task.FromResult(false);
        return QueueRecorderSetting(() => Recorder.Instance.SetPersistentDesktopAsync(enabled, identity, policyRevision, disableRevision));
    }

    internal async Task<ManualDesktopStatus> ReadPersistentDesktopStatusAsync()
    {
        _dispatcher.VerifyAccess();
        ManualDesktopStatus Unavailable() => ManualDesktopStatus.ProjectPersistent(AppSettings.Current,
            false, false, () => [], null, false);
        if (!RecorderCommandsAllowed || !AppProfile.IsPersonal) return Unavailable();
        var status = await Task.Run(() => Recorder.Instance.ReadPersistentDesktopStatus());
        return RecorderCommandsAllowed ? status : Unavailable();
    }

    internal Task<bool> RequestDesktopCaptureEnabledAsync(bool enabled) =>
        QueueRecorderSetting(() => Recorder.Instance.SetDesktopCaptureEnabledAsync(enabled));

    // Shell and Recording settings consume the same backend contract. The
    // status read is not a command; previews never initialize the recorder.
    internal async Task<ManualDesktopStatus> ReadManualDesktopStatusAsync()
    {
        _dispatcher.VerifyAccess();
        ManualDesktopStatus Unavailable() => ManualDesktopStatus.Project(AppSettings.Current,
            new(ManualDesktopAvailability.HostUnavailable), null, false);
        if (!RecorderCommandsAllowed || !AppProfile.IsPersonal) return Unavailable();
        var status = await Task.Run(() => Recorder.Instance.ReadManualDesktopStatus());
        return RecorderCommandsAllowed ? status : Unavailable();
    }

    internal Task<bool> RequestManualDesktopAsync(bool start)
    {
        _dispatcher.VerifyAccess();
        if (!RecorderCommandsAllowed || !AppProfile.IsPersonal) return Task.FromResult(false);
        var settings = AppSettings.Current;
        // Capture the user's consent and target before waiting behind other settings
        // commands. Never turn an old start into permission for a new master epoch.
        var recorder = Recorder.Instance;
        if (!start)
        {
            long stop = recorder.ReserveManualRequest();
            return QueueRecorderSetting(() => recorder.SetManualDesktopAsync(stop, null));
        }
        var intent = ManualDesktopIntent.Capture(settings);
        if (intent == null) return Task.FromResult(false);
        // Pin a verified default and consent at dispatch, not a replacement
        // found after queuing. Never acknowledge a start based on stale
        // ManualDesktopRequested: a previously reserved stop may still be queued.
        var admission = ManualDesktopAdmission.Inspect(settings, true, CaptureEngine.IsAvailable, Monitors.List);
        if (admission.Availability != ManualDesktopAvailability.Eligible ||
            admission.Target is not { CaptureIdentity: { } identity } selected ||
            !intent.IsCurrent(settings) || !intent.ExplicitGrants.Contains(identity, StringComparer.OrdinalIgnoreCase)) return Task.FromResult(false);
        // Freeze the eligible fallback at the actual start click. The queued
        // command cannot retarget to another screen after topology/consent changes.
        intent = intent with { PinnedTarget = identity };
        long sequence = recorder.ReserveManualRequest();
        return QueueRecorderSetting(() => recorder.SetManualDesktopAsync(sequence,
            identity, intent.Revision, expectedDevice: selected.DeviceName, intent: intent));
    }

    internal sealed record ManualDesktopIntent(int Revision, int PolicyRevision, string Device, string? Identity, string[] ExplicitGrants)
    {
        internal static ManualDesktopIntent? Capture(AppSettings settings)
        {
            int revision = settings.RecordingDisableRevision;
            return settings.AllowsManualDesktop(revision)
                ? new(revision, settings.ManualDesktopPolicyRevision, settings.RecordMonitor, settings.RecordMonitorIdentity,
                    (settings.AllowedRecordingDisplays ?? []).ToArray()) : null;
        }

        internal bool IsCurrent(AppSettings settings) => settings.AllowsManualDesktop(Revision) &&
            PolicyRevision == settings.ManualDesktopPolicyRevision &&
            string.Equals(Device, settings.RecordMonitor, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Identity, settings.RecordMonitorIdentity, StringComparison.OrdinalIgnoreCase);

        internal string? PinnedTarget { get; init; }

        internal bool AllowsTarget(string identity) =>
            ExplicitGrants.Contains(identity, StringComparer.OrdinalIgnoreCase) &&
            (PinnedTarget is { } pinned
                ? string.Equals(pinned, identity, StringComparison.OrdinalIgnoreCase)
                : string.IsNullOrWhiteSpace(Identity) || string.Equals(Identity, identity, StringComparison.OrdinalIgnoreCase));
    }
    internal Task<SavedClip?> RequestSaveClipAsync(long? receivedTick = null)=>RecorderCommandsAllowed?Recorder.Instance.SaveClipAsync(receivedTick):Task.FromResult<SavedClip?>(null);

    private async Task ToggleRecordingMasterAsync(Recorder recorder)
    {
        if (!await QueueRecorderSetting(() => recorder.ChangeRecordingEnabledAsync()))
            NotifySource("Could not save recording setting", "The recording setting has not changed.");
    }

    private async Task SwitchMonitorAsync(Recorder recorder)
    {
        var settings = AppSettings.Current;
        if (settings.PersistentDesktopEnabled)
        {
            var displays = Monitors.List();
            var allowed = displays.Where(d => d.CaptureIdentity is { } id && CaptureSourcePolicy.HasExplicitDisplayPermission(settings, id))
                .Select(d => d.CaptureIdentity!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var next = CaptureSourcePolicy.NextAuthorizedDisplay(displays, allowed, settings.PersistentDesktopDisplay);
            if (next != null && await RequestManualTargetAsync(next)) return;
        }
        else if (recorder.ManualDesktopRequested && await QueueRecorderSetting(() => recorder.CycleManualDisplayAsync())) return;
        NotifySource("No other allowed display", "Allow another connected display in Desktop Capture first.");
    }

    internal void SetManualDesktop(Recorder recorder, bool start) => _ = ApplyManualDesktopCommandAsync(start);

    private async Task ApplyManualDesktopCommandAsync(bool start)
    {
        if (!RecorderCommandsAllowed) return;
        if (await RequestPersistentDesktopAsync(start) || !RecorderCommandsAllowed) return;
        var status = await ReadPersistentDesktopStatusAsync();
        if (!RecorderCommandsAllowed) return;
        NotifySource("Desktop capture request rejected", status.Reason ??
            "The display or recording permission changed. Choose an allowed display and try again.");
        if (start && status.Availability is ManualDesktopAvailability.TargetUnavailable or ManualDesktopAvailability.DisplayPermissionRequired)
            RecordingSettingsRequested?.Invoke();
    }

    internal static MonitorInfo? ResolveManualTarget(AppSettings settings, IReadOnlyList<MonitorInfo> connected)
    {
        return CaptureSourcePolicy.ResolveManualDefault(settings, connected);
    }

    internal static bool HasManualTargetPreference(AppSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.RecordMonitor) || !string.IsNullOrWhiteSpace(settings.RecordMonitorIdentity);

    internal static bool CanRequestManualDisplay(AppSettings settings, MonitorInfo? selected, int revision,
        bool explicitSelection = false) =>
        settings.AllowsManualDesktop(revision) && CaptureSourcePolicy.SupportsManualDesktop(settings.CaptureBackend) &&
        selected?.CaptureIdentity is { } identity &&
        CaptureSourcePolicy.HasExplicitDisplayPermission(settings, identity);

    private ContextMenu? CreateDesktopDisplayMenu(ReadyCapture openedFor)
    {
        var recorder = Recorder.Instance;
        bool StillRecording() => RecorderCommandsAllowed &&
            recorder.Feedback is { Mode: RecordingMode.ManualDesktop } current && current.Epoch == openedFor.Epoch;
        if (!StillRecording()) return null;
        var menu = new ContextMenu();
        foreach (var monitor in Monitors.List().Where(m => m.CaptureIdentity is { } identity &&
            CaptureSourcePolicy.HasExplicitDisplayPermission(AppSettings.Current, identity)))
        {
            bool current = string.Equals(monitor.DeviceName, openedFor.Device, StringComparison.OrdinalIgnoreCase);
            var item = new MenuItem { Header = monitor.Label, IsCheckable = true, IsChecked = current, IsEnabled = !current };
            item.Click += (_, _) =>
            {
                if (StillRecording()) SwitchManualDisplay(recorder, monitor);
            };
            menu.Items.Add(item);
        }
        if (!menu.Items.OfType<MenuItem>().Any(item => item.IsEnabled))
            menu.Items.Add(new MenuItem { Header = "No other allowed display", IsEnabled = false });
        return menu;
    }

    private void SwitchManualDisplay(Recorder recorder, MonitorInfo selected)
    {
        int revision = AppSettings.Current.RecordingDisableRevision;
        var connected = Monitors.List().FirstOrDefault(m =>
            string.Equals(m.DeviceName, selected.DeviceName, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(m.CaptureIdentity, selected.CaptureIdentity, StringComparison.OrdinalIgnoreCase));
        if (connected == null)
        {
            NotifySource("Display changed", "Open the tray menu again to select a connected display.");
            return;
        }
        if (AppSettings.Current.PersistentDesktopEnabled)
            _ = SelectPersistentDisplayAsync(connected);
        else
            RequestManualDisplay(recorder, connected, revision, onlyIfActive: true);
    }

    private async Task SelectPersistentDisplayAsync(MonitorInfo selected)
    {
        if (selected.CaptureIdentity is not { } identity || !await RequestManualTargetAsync(identity))
            NotifySource("Display not changed", "Allow recording on the display and try again.");
    }

    // The deliberate switch or display selection grants only this physical target
    // for the current manual session. No recurring confirmation dialog is needed.
    private void RequestManualDisplay(Recorder recorder, MonitorInfo selected, int revision, bool onlyIfActive)
    {
        var settings = AppSettings.Current;
        if (!settings.AllowsManualDesktop(revision)) return;
        if (!CanRequestManualDisplay(settings, selected, revision, explicitSelection: onlyIfActive))
        {
            NotifySource("Display permission required", "Allow recording on this display in Recording settings first.");
            return;
        }
        var intent = onlyIfActive ? null : ManualDesktopIntent.Capture(settings);
        long sequence = recorder.ReserveManualRequest();
        _ = QueueRecorderSetting(async () =>
        {
            bool accepted = await recorder.SetManualDesktopAsync(sequence, selected.CaptureIdentity, revision, onlyIfActive,
                selected.DeviceName, intent);
            if (!accepted && RecorderCommandsAllowed)
                NotifySource("Desktop capture request rejected", "The display or recording permission changed. Choose an allowed display and try again.");
            return accepted;
        });
    }

    internal static MenuItem CopyLastItem(Media.MediaSource? source, SharingProfile profile, Action<Media.MediaSource> copy)
    {
        var item = Item(CopyText.Get("Last"), () => { if (source != null) copy(source); }, enabled: source != null);
        item.ToolTip = source == null ? CopyText.Get("Unavailable") : profile.Description;
        ToolTipService.SetShowOnDisabled(item, true);
        return item;
    }

    private static MenuItem Item(string text, Action action, bool bold = false, bool enabled = true)
    {
        var item = new MenuItem { Header = text, IsEnabled = enabled };
        if (bold) item.FontWeight = FontWeights.SemiBold;
        item.Click += (_, _) => action();
        return item;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    public void Dispose()
    {
        _recorderCommandsClosing=true;
        _voiceLab?.Dispose();
        _desktopStart?.Cancel();
        StopAutomaticRemux();
        Media.AutomaticCompression.Current.Compressed -= OnClipCompressed;
        Media.AutomaticCompression.Current.Stop();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnManualDefaultTopologyChanged;
        _trayOpen?.Abort();
        _trayOpen = null;
        if (AppProfile.IsPersonal) GameCatalogRuntime.Discovery.Dispose();
        _updateTimer?.Stop();
        Updater.Automatic.Stop();
        _shareCleanupTimer?.Stop();
        _captureAlertTimer?.Stop();
        _fullRecordingTimer?.Stop();
        Recorder.Instance.ReplaySaved -= OnReplaySaved;
        Recorder.Instance.ReplayPublished -= OnReplayPublished;
        Recorder.Instance.SaveAccepted -= OnSaveAccepted;
        ReplayAutoConsolidation.Current.ReleaseViewersAsync = null;
        ReplayAutoConsolidation.Current.Combined -= OnAutomaticReplayCombined;
        ReplayAutoConsolidation.Current.Pending -= OnAutomaticReplayPending;
        ReplayAutoConsolidation.Current.LeftSeparate -= OnAutomaticReplayLeftSeparate;
        Recorder.Instance.SaveFailed -= OnSaveFailed;
        Recorder.Instance.StateChanged -= OnRecorderState;
        _recordingIndicator.Dispose();
        _clipOverlay.Dispose();
        _clipImageOverlay?.Dispose();
        _clipImageOverlay = null;
        if (_window == null) return;
        _captureHotkey = null;
        foreach (var (command, status) in _hotkeys)
            if (status == HotkeyRegistration.Registered)
                UnregisterShortcut(_hotkeyIds.GetValueOrDefault(command, (int)command));
        foreach(var command in _hotkeyCleanupPending)
        {UnregisterShortcut((int)command);UnregisterShortcut((int)command^0x100);}
        _hotkeyCleanupPending.Clear();
        var data = NewIconData();
        Shell_NotifyIcon(NIM_DELETE, ref data);
        foreach (var icon in _statusIcons.Values) if (icon != IntPtr.Zero) DestroyIcon(icon);
        _statusIcons.Clear();
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        _window.Dispose();
        _window = null;
    }

    private const int NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const int NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_INFO = 0x10, NIF_SHOWTIP = 0x80;
    private const int NIIF_INFO = 0x1, NIIF_WARNING = 0x2, NIIF_NOSOUND = 0x10;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATAW data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint ExtractIconEx(string file, int index, IntPtr large, out IntPtr small, uint count);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessage(string name);
}
