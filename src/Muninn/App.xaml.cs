using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Muninn.Recording;
using Muninn.Shell;
using Muninn.Themes;

namespace Muninn;

public partial class App : Application
{
    /// <summary>Tray icon, hotkey and recorder; alive for the whole session.</summary>
    internal static AppHost? Host { get; private set; }
    internal ThemeResources Themes { get; } = new();

    private bool _quitting;

    // The window, tracked here rather than through Application.MainWindow, which WPF can point at another window
    // (and then a second Muninn window would open beside this one).
    private Muninn.MainWindow? _main;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnFatalException;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var args = e.Args;
        if (args.Length == 1 && args[0] is "--install-hrimthur" or "--remove-hrimthur")
        {
            // Setup invokes the installed executable before the UI, tray or recorder starts.
            Shutdown(Hrimthur.Setup(args[0] == "--remove-hrimthur"));
            return;
        }
        if (args.Length == 3 && args[0] == "--benchmark-video" && AppProfile.IsPersonal)
        {
            _ = BenchmarkAndQuitAsync(args[1], args[2]);
            return;
        }
        if (args.Length == 1 && args[0] == "--check-personal-runtime")
        {
            Shutdown(CheckPersonalRuntime());
            return;
        }
        if (args.Length > 0 && args[0] is "--register" or "--unregister")
        {
            if (AppProfile.IsPersonal)
            {
                Shutdown(1);
                return;
            }
            try
            {
                if (args[0] == "--register") ShellIntegration.Register();
                else ShellIntegration.Unregister();
                Shutdown(0);
            }
            catch (Exception ex)
            {
                Log.Essential(DiagnosticCategory.General, "Shell registration command failed", ex);
                Shutdown(1);
            }
            return;
        }

        bool renderTest = false;
#if DEBUG
        // Page renders run beside a normal Muninn, without recording or touching its settings.
        renderTest = args.Any(a => a.StartsWith("--render=", StringComparison.Ordinal));
        if (renderTest)
        {
            AppSettings.SaveDisabled = true;
            AppSettings.Current.RecordingEnabled = false;
        }
#endif
        _renderOffscreen = renderTest;
        // Opt-in web UI preview: isolated data profile only, never saves settings and
        // keeps the master switch off so no capture hardware starts for the preview.
        bool webPreview = args.Contains(Web.WebPreview.Argument, StringComparer.Ordinal);
        bool nativePreview=args.Contains("--native-preview",StringComparer.Ordinal);
        if(nativePreview){if(webPreview || !NativeUi.NativePreviewGate.Admit()){Shutdown(2);return;} AppSettings.SaveDisabled=true;AppSettings.Current.RecordingEnabled=false;_nativePreview=true;_nativeTest=args.Contains("--native-preview-test");}
        if(!nativePreview&&!webPreview&&!renderTest&&AppProfile.IsPersonal) _nativeProduction=true;
        if (webPreview)
        {
            if (!Web.WebPreview.Allowed)
            {
                Shutdown(2);
                return;
            }
            AppSettings.SaveDisabled = true;
            AppSettings.Current.RecordingEnabled = false;
            _webPreview = true;
        }
        (AppProfile.IsPersonal ? AppSettings.Current.InterfaceScale ?? new() : new InterfaceScale(100, 100)).Apply(Resources);
        Themes.Attach(this);
        Themes.Apply(this, AppSettings.Current);

        if (!CanOpenDuringUpdate(args))
        {
            Shutdown(0);
            return;
        }

        // One Muninn per user: a second launch (e.g. "Edit with Muninn") hands its file to the first.
        if (!renderTest && !SingleInstance.TryBecomePrimary())
        {
            SingleInstance.SendToPrimary(args);
            Shutdown(0);
            return;
        }
        if (!CanOpenDuringUpdate(args) || args.Contains("--quit") || args.Contains("--save-clip"))
        {
            Shutdown(0); // nothing running to talk to
            return;
        }

        if (!renderTest || !AppProfile.UsesDefaultDataRoot) Log.StartDevelopmentDiagnostics(Dispatcher);

        var missing = new List<string>();
        if (!Deps.HasLibMpv) missing.Add("libmpv-2.dll (video preview)");
        if (Deps.FFmpeg == null) missing.Add("ffmpeg.exe (export)");
        if (Deps.FFprobe == null) missing.Add("ffprobe.exe (reading files)");
        if (missing.Count > 0)
        {
            MessageBox.Show(
                AppProfile.Name + " is missing some of its components:\n\n  • " + string.Join("\n  • ", missing) +
                "\n\nRun scripts\\get-deps.ps1 from the source folder and rebuild, or reinstall " + AppProfile.Name + ".",
                AppProfile.Name, MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        bool windowsStartup = AppProfile.IsPersonal && args.Contains(Shell.Startup.WindowsStartupArgument);
        if (windowsStartup && (!Shell.Startup.IsAvailable || !Shell.Startup.IsEnabled))
        {
            Shutdown(0);
            return;
        }
        if (AppProfile.IsPersonal && args.Contains("--reset-theme", StringComparer.OrdinalIgnoreCase)) ResetTheme();
        bool tray = !AppSettings.Current.ShouldStartSetupTour &&
            (args.Contains("--tray") || (windowsStartup && AppSettings.Current.StartInTray));
        string? file = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
#if DEBUG
        // Test runs: point clips at a scratch folder without touching the saved settings.
        string? clipsArg = args.FirstOrDefault(a => a.StartsWith("--clips=", StringComparison.Ordinal));
        if (clipsArg != null)
        {
            AppSettings.SaveDisabled = true;
            AppSettings.Current.ClipsFolder = clipsArg["--clips=".Length..];
        }
        if (args.FirstOrDefault(a => a.StartsWith("--render=", StringComparison.Ordinal)) is { } render)
        {
            AppSettings.SaveDisabled = true;
            // Renders make projects and exports, and show the gallery: never in the real clips folder.
            if (clipsArg == null)
            {
                AppSettings.Current.ClipsFolder = Path.Combine(render["--render=".Length..], "clips");
                Directory.CreateDirectory(AppSettings.Current.ClipsFolder);
            }
            ShowMain();

            var window = _main!;
            Dispatcher.BeginInvoke(async () =>
            {
                try { await window.RenderPagesAsync(render["--render=".Length..], file); }
                catch (Exception ex) { Log.Essential(DiagnosticCategory.General, "render failed", ex); }
                Quit();
            }, DispatcherPriority.ApplicationIdle);
            return;
        }
#endif
        // Launching or rebuilding Development must honor the saved master switch.
        // The separate replay-on-Windows-startup option applies only to an actual
        // Windows autostart invocation, not every manual application launch.
        if (!AppSettings.SaveDisabled) AppSettings.Current.ApplyReplayStartupPreference(windowsStartup);
        if (!Hrimthur.SyncCleanup()) Log.Essential(DiagnosticCategory.General, "Hrimthur sign-in cleanup unavailable");
        _ = Task.Run(Media.MediaStaging.Recover);
        Host = new AppHost();
        Host.OpenRequested += () => ShowMain();
        Host.CanRefresh = () => _nativeProduction ? _native is { IsVisible: true, IsGallery: true } : _main is { IsVisible: true, CanRefreshVisiblePage: true };
        Host.RefreshRequested += () => {if(_nativeProduction)_native?.RequestRecorderLibraryRefresh();else _main?.RefreshVisiblePage();};
        Host.UpdateRequested += () =>
        {
            ShowMain();
            if(_nativeProduction)_native?.OpenUpdateSettings();else _main?.ShowUpdateSettings();
        };
        Host.RecordingSettingsRequested += () =>
        {
            ShowMain();
            if(_nativeProduction)_native?.OpenRecordingSettings();else _main?.ShowSettings();
        };
        Host.QuitRequested += Quit;
        Host.Start(readOnlyPreview: webPreview || nativePreview);
        if (!AppSettings.SaveDisabled && AppSettings.Current.LoadFailed)
            Host.Notify("Settings could not be read",
                "Recording is off and saving settings is paused for this session. Close and reopen to retry.", warning: true);
        SingleInstance.Listen(a => Dispatcher.BeginInvoke(() => HandleArgs(a)));

        if (webPreview)
        {
            // The web window is UI only; closing it leaves AppHost/tray running (explicit shutdown mode).
            ShowWebPreview();
            return;
        }
        if(nativePreview){ShowNativePreview();return;}
        if(_nativeProduction){if(!tray)ShowNativePreview();return;}
        else TrimMemorySoon();
    }

    /// <summary>
    /// Start-up (theme parsing, device probing) leaves a lot of garbage that the GC may not collect for a long
    /// time in a mostly idle tray app; collect it and hand the pages back once things have settled.
    /// </summary>
    private void TrimMemorySoon() =>
        Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(6000);
            if (_main == null) TrimMemory();
        });

    private static void TrimMemory()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        EmptyWorkingSet(System.Diagnostics.Process.GetCurrentProcess().Handle);
    }

    /// <summary>Arguments from a later launch: a file to edit, or a command for the running Muninn.</summary>
    private void HandleArgs(string[] args)
    {
        if (_quittingForUpdate) return;
        if (AppProfile.IsPersonal && args.Contains(Shell.Startup.WindowsStartupArgument)) return;
        if (AppProfile.IsPersonal && args.Contains("--reset-theme", StringComparer.OrdinalIgnoreCase))
        {
            ResetTheme();
            return;
        }
        if (args.Contains("--quit"))
        {
            // An external installer or uninstaller may already be waiting for us.
            _ = QuitAsync();
            return;
        }
        if (args.Contains("--save-clip"))
        {
            if (!_webPreview && !_nativePreview && Host is { } host) _ = host.RequestSaveClipAsync();
            return;
        }
        string? file = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
        if (args.Contains("--tray") && file == null) return;
        ShowMain(file);
    }

    private void ResetTheme()
    {
        var settings = AppSettings.Current;
        settings.Theme = nameof(ThemeChoice.Dark);
        Themes.Apply(this, settings);
        settings.Save();
    }

    private bool _renderOffscreen;
    private bool _webPreview;
    private bool _nativePreview,_nativeTest,_nativeProduction;
    internal bool NativeProduction => !_quitting && _nativeProduction && !_nativePreview && !_webPreview && !AppSettings.SaveDisabled;
    private NativeUi.NativeWindow? _native;
    private readonly NativeUi.NativeWindow.TrayPlacement _trayPlacement = new();
    private int _trayGeneration;

    private async Task ReleaseNativeWindowMemoryAsync()
    {
        int generation = ++_trayGeneration;
        await Task.Delay(6000);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (generation != _trayGeneration || _native != null || _quitting ||
            Recorder.Instance.IsRunning || Host?.FullRecordingStatusNow.Active == true ||
            BackgroundActivity.Snapshot(0).Length != 0) return;

        // A closed WPF tree can sit in an idle tray process indefinitely. Return
        // unused managed pages without evicting the live backend's working set.
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    private void ShowNativePreview()
    {
        if (_quitting) return;
        if (_native is { } live)
        {
            live.Show();
            if (live.WindowState == WindowState.Minimized) live.WindowState = WindowState.Normal;
            if (!_nativeTest) live.Activate();
            return;
        }

        var window = _native = new NativeUi.NativeWindow();
        if (_nativeProduction) MainWindow = window;
        window.Closed += (_, _) =>
        {
            if (_native != window) return;
            _native = null;
            // The interactive preview has no tray to reopen the closed window.
            if (_nativePreview && !_nativeTest && !_quitting)
            {
                _ = QuitAsync();
                return;
            }
            if (!_nativeProduction) return;
            MainWindow = null;
            if (_quitting) return;
            if (!AppSettings.Current.CloseToTray) Quit();
            else _ = ReleaseNativeWindowMemoryAsync();
        };
        if (_nativeTest)
        {
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -32000;
            window.Top = 0;
            window.Loaded += async (_, _) => { await window.QualifyAsync(); await QuitAsync(); };
        }
        // Left to Windows, a first open cascades down the screen and can end up behind the taskbar.
        // A placement kept from an earlier close replaces this one.
        if (_nativeProduction && !_nativeTest)
        {
            var start = NativeUi.NativeWindow.StartBounds(SystemParameters.WorkArea, new Size(window.Width, window.Height));
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            (window.Left, window.Top, window.Width, window.Height) = (start.X, start.Y, start.Width, start.Height);
        }
        if (_nativeProduction) _trayPlacement.Attach(window);
        window.Show();
    }

    private Web.WebHostWindow? _web;

    /// <summary>
    /// Opt-in web preview: reopen (or restore) the single live web window
    /// instead of the WPF window. Never creates a second web host.
    /// </summary>
    private void ShowWebPreview()
    {
        if (_quitting) return;
        if (_web is { } live)
        {
            live.Show();
            if (live.WindowState == WindowState.Minimized) live.WindowState = WindowState.Normal;
            live.Activate();
            return;
        }
        var window = new Web.WebHostWindow();
        window.Closed += (_, _) =>
        {
            if (_web == window) _web = null;
        };
        _web = window;
        window.Show();
    }

    private async Task BenchmarkAndQuitAsync(string input, string output)
    {
        try { Shutdown(await VideoBenchmark.RunAsync(input, output)); }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); Shutdown(1); }
    }

    private static int CheckPersonalRuntime()
    {
        try
        {
            if (!AppProfile.IsPersonal || Updates.Updater.Repository != Updates.MuninnReleaseFeed.Repository)
                throw new InvalidOperationException("Expected the Personal profile with its own release repository.");
            if (!CaptureEngine.IsAvailable || !Deps.HasLibMpv)
                throw new InvalidOperationException("MuninnCapture.dll and libmpv-2.dll must be bundled.");
            CaptureEngine.Initialize();
            var endpoints = CaptureEngine.EnumAudioEndpoints();
            IntPtr mpv = Mpv.MpvNative.mpv_create();
            if (mpv == IntPtr.Zero) throw new InvalidOperationException("libmpv could not create a context.");
            Mpv.MpvNative.mpv_terminate_destroy(mpv);
            Console.WriteLine($"Native capture and libmpv loaded. Windows reported {endpoints.Count} active audio endpoints.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    /// <summary>Shows (or recreates) the window, optionally opening a file in the editor.</summary>
    internal void ShowMain(string? file = null)
    {
        if (_quitting) return;
        if(_nativePreview||_nativeProduction){ShowNativePreview();return;}
        // Web preview routes every open request (tray, second launch, settings) to the web window.
        if (_webPreview && !_renderOffscreen)
        {
            ShowWebPreview();
            return;
        }
        if (_main is not { IsLoaded: true } window)
        {
            window = _main = new Muninn.MainWindow();
            MainWindow = window;
            // Use the primary monitor's work area in DIPs, not saved window coordinates
            // or the custom chrome's outer rectangle. Debug offscreen renders override this.
            if (AppProfile.IsPersonal)
            {
                var work = SystemParameters.WorkArea;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Width = Math.Min(window.Width, work.Width);
                window.Height = Math.Min(window.Height, work.Height);
                window.Left = work.Left + Math.Max(0, (work.Width - window.Width) / 2);
                window.Top = work.Top + Math.Max(0, (work.Height - window.Height) / 2);
            }
            if (_renderOffscreen)
            {
                // Page renders don't need to be seen: off the screen, without taking focus from whatever's in front.
                window.ShowActivated = false;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = -32000;
                window.Top = 0;
            }
            window.Show();
        }
        else
        {
            window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        }
        if (!_renderOffscreen) window.Activate();
        if (file != null) _ = window.OpenInEditorAsync(file);
    }

    /// <summary>Called when the window closes: keep running in the tray, or quit.</summary>
    internal void OnMainWindowClosed(Muninn.MainWindow window)
    {
        if (window != _main) return; // not the window Muninn is using
        _main = null;
        MainWindow = null;
        if (_quitting || !AppSettings.Current.CloseToTray)
        {
            Quit();
            return;
        }
        // Give back the memory the window used; the recorder carries on.
        TrimMemorySoon();
    }

    internal async void Quit() => await QuitAsync(allowAutomaticUpdate: true);

    /// <summary>
    /// Closes the window, stops recording and exits. <paramref name="beforeExit"/> runs only once the exit is certain
    /// (it's how an update gets installed). Returns false if the user kept the window open.
    /// </summary>
    internal async Task<bool> QuitAsync(Action? beforeExit = null, bool allowAutomaticUpdate = false)
    {
        if (_quitting) return true;
        _quitting = true;
        // Asked before the windows close: an update applied on a tray exit stays out of sight unless it fails.
        bool windowOpen = _native is { IsVisible: true, WindowState: not WindowState.Minimized } ||
            _main is { IsVisible: true, WindowState: not WindowState.Minimized };
        if (_main is { IsLoaded: true } window && !await window.RequestCloseAsync())
        {
            _quitting = false; // the user kept the window open
            return false;
        }
        // Web UI first (disposes its player, surface and WebView2), then the core.
        if(_native is {} native && !await native.RequestCloseAsync()){_quitting=false;return false;}
        _web?.Close();
        _web = null;
        using var quit = Log.Begin(DiagnosticCategory.General, "Application quit");
        ClipSharing.IgnorePendingClipboardCopies();
        async Task StopAndDrainAsync()
        {
            // Close hotkey intake immediately. Include outstanding reconfiguration,
            // remux and media jobs in the same visible shutdown wait.
            Task intake = Recorder.Instance.CloseReplayIntakeAsync();
            if (Host != null) await Host.CancelRecorderReconfigureAsync();
            await Media.MediaJobs.Current.StopAsync();
            await intake.ConfigureAwait(false);
            await Recorder.Instance.StopAsync().ConfigureAwait(false);
            await Recorder.Instance.FinishReplayAdmissionsAsync().ConfigureAwait(false);
        }
        Task pendingSaves = StopAndDrainAsync();
        // Never silently abandon a forced flush. A stalled device must not leave
        // a hidden, unresponsive application with no way to complete shutdown.
        while (!pendingSaves.IsCompleted)
        {
            try { await pendingSaves.WaitAsync(TimeSpan.FromSeconds(90)); }
            catch (TimeoutException)
            {
                if (pendingSaves.IsCompleted) break;
                if (MessageBox.Show("Muninn is still finishing saves. Exiting now can lose pending clips. Keep waiting?",
                    AppProfile.Name, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes) == MessageBoxResult.No)
                {
                    beforeExit = null;
                    allowAutomaticUpdate = false;
                    ReplayAutoConsolidation.Current.CancelForExplicitExit();
                    break;
                }
            }
        }
        if (pendingSaves.IsCompleted) await pendingSaves;
        try { await Recorder.Instance.StopReplayArchiveAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (TimeoutException)
        {
            allowAutomaticUpdate = false;
            Log.Essential(DiagnosticCategory.Library, "Archive pending for next startup");
        }
        using var automatic = allowAutomaticUpdate && beforeExit == null && pendingSaves.IsCompletedSuccessfully
            ? await PrepareExitUpdateAsync(windowOpen) : null;
        Host?.Dispose();
        AppSettings.Current.Save();
        ShellClipboard.KeepAfterExit();
        try
        {
            if (automatic != null) automatic.Commit();
            else beforeExit?.Invoke();
        }
        catch (Exception ex) when (automatic != null)
        {
            Log.Failure(DiagnosticCategory.Updater, "Automatic install deferred", ex);
        }
        catch (Exception ex) when (_quittingForUpdate)
        {
            Log.Write("Could not hand off the approved update: " + ex.Message);
            MessageBox.Show($"The update could not start. Open {AppProfile.Name} to continue using the current version.\n\n" + ex.Message,
                AppProfile.Name + " update", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        quit?.Complete();
        quit?.Dispose();
        await Log.StopDevelopmentDiagnosticsAsync();
        Shutdown(0);
        return true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppDomain.CurrentDomain.UnhandledException -= OnFatalException;
        Log.Shutdown();
        base.OnExit(e);
    }

    private static void OnFatalException(object sender, UnhandledExceptionEventArgs e) =>
        Log.Essential(DiagnosticCategory.General, "Unhandled process exception", e.ExceptionObject as Exception, crash: true);

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Essential(DiagnosticCategory.General, "Unhandled dispatcher exception", e.Exception, crash: true);
        Views.ModalDialog.Show(_main, e.Exception.Message, "Muninn – unexpected error", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    [DllImport("psapi.dll")] private static extern bool EmptyWorkingSet(IntPtr process);
}
