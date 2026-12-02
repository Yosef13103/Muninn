using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Web.WebView2.Core;
using WebView2Control = Microsoft.Web.WebView2.Wpf.WebView2;

namespace QuickClip.Web;

/// <summary>Opt-in preview gate. The web host never replaces normal startup.</summary>
internal static class WebPreview
{
    public const string Argument = "--web-preview";
    /// <summary>Separate explicit opt-in for the native mpv sibling surface inside the preview.</summary>
    public const string NativePlaybackArgument = "--web-native-playback";

    /// <summary>Preview only runs in Personal with an explicit non-default (isolated) data profile.</summary>
    public static bool Allowed => AppProfile.IsPersonal && !AppProfile.UsesDefaultDataRoot;

    /// <summary>Native playback: isolated preview, explicit flag, libmpv present. Otherwise playback.* stays unregistered.</summary>
    public static bool NativePlaybackEnabled(IReadOnlyCollection<string> args) =>
        NativePlaybackAllowed(Allowed, args, Deps.HasLibMpv);

    internal static bool NativePlaybackAllowed(bool previewAllowed, IReadOnlyCollection<string> args, bool hasLibMpv) =>
        previewAllowed && hasLibMpv && args.Contains(Argument, StringComparer.Ordinal) &&
        args.Contains(NativePlaybackArgument, StringComparer.Ordinal);

    public static string BundleFolder => Path.Combine(AppContext.BaseDirectory, "web");
    public static bool BundlePresent => File.Exists(Path.Combine(BundleFolder, "index.html"));

    public static bool IsAllowedDocument(string? uri)
    {
        if (string.Equals(uri, BridgeProtocol.Document, StringComparison.Ordinal)) return true;
        // Same document with a fragment only (client-side routing); never query strings or other paths.
        return uri != null && uri.Length <= 512 && uri.StartsWith(BridgeProtocol.Document + "#", StringComparison.Ordinal);
    }
}

/// <summary>
/// Native WPF top-level window hosting the bundled web UI via WebView2.
/// Chrome: WindowChrome with no caption/glass (no white DWM rim), a thin
/// native resize rim around an inset WebView2, page drag via CSS
/// app-region (IsNonClientRegionSupportEnabled), native min/max/restore.
/// Content: only https://muninn.local mapped to the bundled folder; every
/// popup, download, permission, foreign navigation and remote request is denied.
/// Closing disposes the UI only; the recorder and AppHost keep running.
/// </summary>
internal sealed class WebHostWindow : Window, IWebHostWindow, IBridgeTransport, ISurfaceGeometry
{
    private const int ResizeRim = 4;
    private static readonly Color HostColor = Color.FromRgb(0x11, 0x13, 0x18);

    private readonly WebHostLifecycle _lifecycle = new();
    private readonly SessionMediaRegistry _registry = new();
    private readonly NativeSurfaceState _surfaceState = new();
    private NativeSurfaceHost? _surfaceHost;
    private PlaybackController? _playback;
    private readonly Border _root;
    private readonly TextBlock _status;
    private WebView2Control? _view;
    private CoreWebView2Environment? _environment;
    private WebBridgeSession? _session;
    private LibraryPageService? _library;
    private CancellationTokenSource? _resourceLifetime = new();
    private readonly System.Diagnostics.Stopwatch _startupClock = System.Diagnostics.Stopwatch.StartNew();
    private string? _profileFolder;
    private bool _closed;
    private (Rect Bounds, WindowState State, ResizeMode Resize)? _fullscreen;

    public WebHostWindow()
    {
        Title = "Muninn";
        Width = 1280;
        Height = 800;
        MinWidth = 960;
        MinHeight = 600;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowActivated = true;
        Background = new SolidColorBrush(HostColor);
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(ResizeRim),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });
        _status = new TextBlock
        {
            Foreground = Brushes.Gainsboro,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Visible,
            Text = "Opening Muninnâ€¦",
        };
        _root = new Border { Padding = new Thickness(ResizeRim), Child = new Grid { Children = { _status } } };
        Content = _root;
        SourceInitialized += (_, _) => RequestRoundedCorners();
        StateChanged += OnStateChanged;
        // Any host resize or DPI change hides the surface until the page re-reports layout.
        SizeChanged += (_, _) => _playback?.InvalidateLayout();
        DpiChanged += (_, _) => _playback?.InvalidateLayout();
        Loaded += async (_, _) => await StartAsync();
        Closed += (_, _) => Teardown();
    }

    public WebHostPhase Phase => _lifecycle.Phase;

    private async Task StartAsync()
    {
        if (!_lifecycle.TryBeginCreate()) return;
        if (!WebPreview.BundlePresent)
        {
            ShowStatus("The web UI bundle is not present in this build.");
            _lifecycle.Fail();
            return;
        }
        try
        {
            _profileFolder = Path.Combine(Path.GetTempPath(), "Muninn.WebPreview",
                $"{Environment.ProcessId}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_profileFolder);
            var options = new CoreWebView2EnvironmentOptions { AllowSingleSignOnUsingOSPrimaryAccount = false };
            _environment = await CoreWebView2Environment.CreateAsync(null, _profileFolder, options);
            StartupStage("Web environment ready");
            if (_closed) return;
            _view = new WebView2Control { DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, HostColor.R, HostColor.G, HostColor.B) };
            ((Grid)_root.Child).Children.Insert(0, _view);
            await _view.EnsureCoreWebView2Async(_environment);
            StartupStage("Web controller ready");
            if (_closed) return;
            var core = _view.CoreWebView2;
            Lockdown(core);
            Log.Event(DiagnosticCategory.General, "Web preview profile created", code: Environment.ProcessId);
            Log.Event(DiagnosticCategory.General, "Web preview browser process", code: unchecked((int)core.BrowserProcessId));

            var library = _library = LibraryPageService.ForPersonalLibrary(_registry, reconcileOnFirstLoad: true);
            if (WebPreview.NativePlaybackEnabled(Environment.GetCommandLineArgs()))
            {
                _playback = new PlaybackController(CreateEngine, library.OpenPlaybackAsync, _surfaceState, this, Post);
                _playback.NativeReady += () => _surfaceHost?.RefreshInput();
            }
            var replacements = new QuickClip.Media.EditorReplacement(Path.Combine(AppProfile.LocalDirectory,"editor-replacements"));
            bool RecoveryAllowed(string path) =>
                LibraryPageService.EligibleRoots(AppSettings.Current) is { Length: > 0 } roots &&
                roots.Any(root => LibraryPageService.IsUnderRoot(path,[root]) &&
                    !QuickClip.Library.LibraryFiles.IsExcluded(root,path,[.. AppSettings.Current.LibraryExclusions ?? []]));
            async Task ReconcileReplacement(string path, QuickClip.Library.FileStamp? original, CancellationToken token)
            {
                if (!RecoveryAllowed(path)) throw new IOException("Replacement root unavailable.");
                var settings = AppSettings.Current;
                var root = LibraryPageService.EligibleRoots(settings)!.First(r=>LibraryPageService.IsUnderRoot(path,[r]));
                string scope = Path.GetRelativePath(root,Path.GetDirectoryName(path)!);
                var loaded = await QuickClip.Library.PersonalLibrary.Current.LoadAsync(root,settings.LibraryExclusions ?? [],
                    scope=="." ? null : [scope],token);
                if (!loaded.Scan.Complete) throw new IOException("Replacement index refresh incomplete.");
                if (original is {} stamp)
                    await QuickClip.Library.PersonalLibrary.Current.RebindRestoredDraftAsync(path,stamp,QuickClip.Media.MediaSource.Capture(path).Stamp,token);
            }
            if (WebPreview.Allowed && !QuickClip.Media.MediaJobs.Current.Busy)
            {
                await Task.Run(()=>replacements.RecoverAll(RecoveryAllowed));
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try { await replacements.RecoverIndexAsync(RecoveryAllowed,ReconcileReplacement,deadline.Token); }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
            }
            var editor = WebPreview.Allowed && Deps.FFmpeg != null && Deps.FFprobe != null
                ? new WebEditorService(library, QuickClip.Media.MediaJobs.Current,
                    () => _session?.InvalidateLibrary(), async (path, token) =>
                    {
                        var settings = AppSettings.Current;
                        var root = LibraryPageService.EligibleRoots(settings)?.FirstOrDefault(r => LibraryPageService.IsUnderRoot(path, [r]));
                        if (root == null) return;
                        string scope = Path.GetRelativePath(root, Path.GetDirectoryName(path)!);
                        var loaded = await QuickClip.Library.PersonalLibrary.Current.LoadAsync(root, settings.LibraryExclusions ?? [],
                            scope == "." ? null : [scope], token);
                        if (!loaded.Scan.Complete) throw new IOException("Export index refresh incomplete.");
                    }, replacements, RecoveryAllowed, ReconcileReplacement) : null;
            var drafts = editor != null && QuickClip.Library.PersonalLibrary.Enabled
                ? new WebEditDraftService(library, editor,
                    source => QuickClip.Library.PersonalLibrary.Enabled
                        ? QuickClip.Library.PersonalLibrary.Current.ReadEditDraftAsync(source.Path, source.Stamp)
                        : throw new BridgeException(BridgeError.Unavailable("Library indexing is disabled.")),
                    (source, previous, draft, token) => QuickClip.Library.PersonalLibrary.Enabled
                        ? QuickClip.Library.PersonalLibrary.Current.SaveEditDraftAsync(source.Path, source.Stamp, previous, draft, token)
                        : throw new BridgeException(BridgeError.Unavailable("Library indexing is disabled."))) : null;
            var annotations = WebPreview.Allowed && QuickClip.Library.PersonalLibrary.Enabled
                ? new WebLibraryAnnotations(library,(path,ct)=>QuickClip.Library.PersonalLibrary.Current.ReadAsync(path,ct),
                    (target,draft,ct)=>QuickClip.Library.PersonalLibrary.Current.SaveIndexedDraftAsync(target,draft,ct)) : null;
            var importer = editor != null && QuickClip.Library.PersonalLibrary.Enabled
                ? new WebLibraryImport(QuickClip.Media.MediaJobs.Current, async token =>
                {
                    // Modal picker must run after WebView2's message callback unwinds.
                    return await Dispatcher.InvokeAsync(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        var dialog = new Microsoft.Win32.OpenFileDialog
                        {
                            Title = "Import a video copy", Filter = "Video files|*.mp4;*.mkv;*.mov;*.webm;*.m4v",
                            Multiselect = false, CheckFileExists = true, CheckPathExists = true
                        };
                        return !_closed && dialog.ShowDialog(this) == true ? dialog.FileName : null;
                    });
                },
                () => QuickClip.Library.PersonalLibrary.Enabled ? AppSettings.Current.ClipsFolder : null,
                () => LibraryPageService.EligibleRoots(AppSettings.Current) ?? [],
                (root, path) => QuickClip.Library.LibraryFiles.EligibleFile(path) &&
                    LibraryPageService.IsUnderRoot(path, [root]) &&
                    !QuickClip.Library.LibraryFiles.IsExcluded(root, path, [.. AppSettings.Current.LibraryExclusions ?? []]),
                async (path, token) =>
                {
                    var settings = AppSettings.Current;
                    var root = LibraryPageService.EligibleRoots(settings)?.FirstOrDefault(r => LibraryPageService.IsUnderRoot(path, [r]));
                    if (root == null) throw new IOException("Imported file root unavailable.");
                    var loaded = await QuickClip.Library.PersonalLibrary.Current.LoadAsync(root, settings.LibraryExclusions ?? [], null, token);
                    if (!loaded.Scan.Complete || loaded.Scan.RootAvailability != QuickClip.Library.ClipAvailability.Available || !loaded.Clips.Any(clip => string.Equals(clip.Path, path, StringComparison.OrdinalIgnoreCase)))
                        throw new IOException("Import index refresh incomplete.");
                }, () => { library.Invalidate(); _session?.InvalidateLibrary(); }) : null;
            _session = new WebBridgeSession(this, _lifecycle, AppSnapshotService.ForCore(library), library, this, Post, _playback,
                startupStage: StartupStage, editor: editor, drafts: drafts, fullscreen: SetFullscreen, annotations: annotations, importer: importer,
                settings: WebPreview.Allowed ? new WebSettingsService(AppSettings.Current,
                    ()=>AppSettings.Current.TrySave(),
                    enabled=>Recording.Recorder.Instance.ChangeRecordingEnabledAsync(enabled),
                    ()=>Recording.Recorder.Instance.ApplySettingsAsync(),
                    ()=>{ if(System.Windows.Application.Current is App app) app.Themes.Apply(app,AppSettings.Current); }) : null);
            _session.AttachCoreEvents(() => AppSnapshotMapping.Recording(Recording.Recorder.Instance.State));
            core.WebMessageReceived += OnWebMessage;
            _lifecycle.BeginNavigate();
            StartupStage("Web bridge registered");
            core.Navigate(BridgeProtocol.Document);
        }
        catch (Exception ex) when (ex is COMException or WebView2RuntimeNotFoundException or InvalidOperationException
            or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Failure(DiagnosticCategory.General, "Web preview could not start WebView2", ex);
            ShowStatus("The web UI could not start. The WebView2 runtime may be unavailable.");
            _lifecycle.Fail();
        }
    }

    private void Lockdown(CoreWebView2 core)
    {
        var s = core.Settings;
        s.AreDevToolsEnabled = false;
        s.AreDefaultContextMenusEnabled = false;
        s.AreDefaultScriptDialogsEnabled = false;
        s.AreHostObjectsAllowed = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsPinchZoomEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsWebMessageEnabled = true;
        s.IsScriptEnabled = true;
        s.IsNonClientRegionSupportEnabled = true;

        core.SetVirtualHostNameToFolderMapping(BridgeProtocol.Host, WebPreview.BundleFolder,
            CoreWebView2HostResourceAccessKind.Deny);
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.PermissionRequested += (_, e) =>
        {
            e.State = CoreWebView2PermissionState.Deny;
            e.Handled = true;
        };
        core.DownloadStarting += (_, e) =>
        {
            e.Cancel = true;
            e.Handled = true;
        };
        core.NavigationStarting += (_, e) =>
        {
            if (!IsAllowedDocument(e.Uri))
            {
                e.Cancel = true;
                return;
            }
            // A full reload of the allowed document needs a fresh ui.ready.
            _lifecycle.Renavigate();
            CancelResources(renew: true);
            _registry.Clear();
            // The page that owned playback is gone: close it and hide until navigation completes.
            _surfaceState.Hold(SurfaceHideReason.Navigating);
            _playback?.CloseAll();
        };
        core.NavigationCompleted += (_, e) =>
        {
            _surfaceState.Release(SurfaceHideReason.Navigating);
            if (e.IsSuccess)
            {
                StartupStage("Web document loaded");
                _status.Visibility = Visibility.Collapsed;
                if (IsActive) _view?.Focus();
            }
            else if (!_closed && _lifecycle.Phase != WebHostPhase.Failed)
            {
                _lifecycle.Fail();
                CancelResources(renew: false);
                ShowStatus("The web UI could not load. Close and reopen the preview.");
            }
        };
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnResourceRequested;
        core.ProcessFailed += (_, e) =>
        {
            Log.Event(DiagnosticCategory.General, "Web preview browser process failed", DiagnosticSeverity.Error, (int)e.ProcessFailedKind);
            _lifecycle.Fail();
            CancelResources(renew: false);
            _playback?.CloseAll();
            _surfaceState.Hold(SurfaceHideReason.Closing);
            ShowStatus("The web UI stopped. Close and reopen the preview.");
        };
    }

    private void StartupStage(string stage)
    {
        if (Log.Enabled)
            Log.OperationEvent(DiagnosticCategory.General, stage, code: (int)Math.Min(int.MaxValue, _startupClock.ElapsedMilliseconds));
    }

    private void CancelResources(bool renew)
    {
        var previous = _resourceLifetime;
        _resourceLifetime = renew ? new() : null;
        previous?.Cancel();
        previous?.Dispose();
    }

    private async void OnResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var environment = _environment;
        if (environment == null || _closed) return;
        string url = e.Request.Uri;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || (uri.Authority != BridgeProtocol.Host && uri.Authority != WebThumbnailRoute.Host) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            e.Response = environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
            return;
        }
        if (!WebThumbnailRoute.IsRoute(uri)) return;
        bool filmstrip = WebThumbnailRoute.TryParseFilmstrip(url, out string id, out int sample);
        int width = 480;
        bool known = filmstrip || WebThumbnailRoute.TryParse(url, out id, out width);
        if (e.Request.Method != "GET" || e.ResourceContext != CoreWebView2WebResourceContext.Image ||
            !known || _library is not { ThumbnailsAvailable: true } library ||
            _lifecycle.Phase is WebHostPhase.Failed or WebHostPhase.Closing or WebHostPhase.Closed)
        {
            e.Response = environment.CreateWebResourceResponse(null, 404, "Not Found", "Cache-Control: no-store");
            return;
        }
        // Fail closed even if the request is cancelled or the asynchronous route fails.
        e.Response = environment.CreateWebResourceResponse(null, 404, "Not Found", "Cache-Control: no-store");
        if (_resourceLifetime == null) return;
        var deferral = e.GetDeferral();
        var token = _resourceLifetime.Token;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(25));
            byte[]? bytes = await library.ThumbnailAsync(id, width, deadline.Token, filmstrip ? sample : null);
            if (!_closed && !token.IsCancellationRequested)
                e.Response = bytes == null
                    ? environment.CreateWebResourceResponse(null, 404, "Not Found", "Cache-Control: no-store")
                    : environment.CreateWebResourceResponse(new MemoryStream(bytes, writable: false), 200, "OK",
                        "Content-Type: image/jpeg\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException)
        {
            Log.Failure(DiagnosticCategory.Library, "Web thumbnail resource unavailable", ex);
        }
        finally
        {
            try { deferral.Complete(); }
            catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
        }
    }

    private static bool IsAllowedDocument(string? uri) => WebPreview.IsAllowedDocument(uri);

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_session == null || _closed) return;
        string json;
        try { json = e.WebMessageAsJson; }
        catch (ArgumentException) { return; }
        // Strip a fragment from the reported source before the exact-document check.
        string source = e.Source;
        int hash = source.IndexOf('#');
        if (hash >= 0) source = source[..hash];
        _ = _session.HandleAsync(json, source);
    }

    void IBridgeTransport.Send(string json)
    {
        if (Dispatcher.CheckAccess()) PostToPage(json);
        else Dispatcher.BeginInvoke(() => PostToPage(json));
    }

    private void PostToPage(string json)
    {
        if (_closed || _view?.CoreWebView2 is not { } core) return;
        core.PostWebMessageAsJson(json);
    }

    private void Post(Action action) => Dispatcher.BeginInvoke(action);

    private async void OnStateChanged(object? sender, EventArgs e)
    {
        // A maximized WindowChrome window extends past the work area by the frame size.
        _root.Padding = _fullscreen != null ? new Thickness(0) : WindowState == WindowState.Maximized
            ? SystemParameters.WindowResizeBorderThickness
            : new Thickness(ResizeRim);
        // Padding moved the WebView2 content origin: the page must re-report layout.
        _playback?.InvalidateLayout();
        if (WindowState == WindowState.Minimized) _surfaceState.Hold(SurfaceHideReason.Minimized);
        else _surfaceState.Release(SurfaceHideReason.Minimized);
        if (_view?.CoreWebView2 is not { } core) return;
        try
        {
            if (WindowState == WindowState.Minimized && _lifecycle.Suspend())
            {
                _view.Visibility = Visibility.Hidden;
                await core.TrySuspendAsync();
            }
            else if (WindowState != WindowState.Minimized && _lifecycle.Resume())
            {
                _view.Visibility = Visibility.Visible;
                core.Resume();
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            Log.Failure(DiagnosticCategory.General, "Web preview could not suspend or resume", ex);
        }
    }

    // Created lazily on the first verified open; the surface is a hidden sibling until a valid layout arrives.
    private IPlaybackEngine CreateEngine()
    {
        if (_closed) throw new InvalidOperationException("The web host is closed.");
        var hwnd = new WindowInteropHelper(this).Handle;
        _surfaceHost ??= new NativeSurfaceHost(hwnd, _surfaceState)
        {
            FocusRequested = () => { if (IsActive) _view?.Focus(); },
            Zoom = (x,y,delta) => _playback?.ZoomAt(x,y,delta),
            PanStart = (x,y) => _playback?.BeginPan(x,y) == true,
            PanMove = (x,y) => _playback?.MovePan(x,y),
            PanEnd = () => _playback?.EndPan(),
            ResetZoom = () => { if (_playback?.ActiveId is { } id) _playback.ResetViewport(id); }
        };
        return new MpvPlaybackEngine(new Mpv.MpvPlayer(_surfaceHost.Handle));
    }

    /// <summary>
    /// Independent native validation of a page rect: WebView2 content origin
    /// (including the root padding) and size from WPF layout in device
    /// pixels, the actual DPI transform and ZoomFactor, and the real client rect.
    /// </summary>
    bool ISurfaceGeometry.TryMap(PlaybackLayoutRequest layout, out DeviceRect rect)
    {
        rect = default;
        if (_closed || _view is not { IsVisible: true } view || WindowState == WindowState.Minimized) return false;
        if (PresentationSource.FromVisual(this)?.CompositionTarget is not { } target) return false;
        var device = target.TransformToDevice;
        double dpi = device.M11;
        if (!double.IsFinite(dpi) || dpi <= 0 || Math.Abs(device.M22 - dpi) > 0.001) return false;
        Point origin;
        try { origin = view.TranslatePoint(new Point(0, 0), this); }
        catch (InvalidOperationException) { return false; }
        double zoom = view.ZoomFactor;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !GetClientRect(hwnd, out var client)) return false;
        double ox = Math.Round(origin.X * dpi), oy = Math.Round(origin.Y * dpi);
        double vw = Math.Floor(view.ActualWidth * dpi), vh = Math.Floor(view.ActualHeight * dpi);
        if (!double.IsFinite(ox) || !double.IsFinite(oy) || !double.IsFinite(vw) || !double.IsFinite(vh) ||
            ox < 0 || oy < 0 || vw <= 0 || vh <= 0 || ox > int.MaxValue / 4 || oy > int.MaxValue / 4 ||
            vw > int.MaxValue / 4 || vh > int.MaxValue / 4) return false;
        return PlaybackContract.TryMapToClient(layout, ((int)ox, (int)oy), ((int)vw, (int)vh), dpi, zoom,
            (client.Right - client.Left, client.Bottom - client.Top), out rect);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);

    void IWebHostWindow.Minimize() => SystemCommands.MinimizeWindow(this);

    void IWebHostWindow.ToggleMaximize()
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private bool SetFullscreen(bool enabled)
    {
        if (_closed) throw new BridgeException(BridgeError.Closed());
        if (enabled == (_fullscreen != null)) return enabled;
        _playback?.InvalidateLayout();
        if (enabled)
        {
            var hwnd=new WindowInteropHelper(this).Handle;
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info)) throw new BridgeException(BridgeError.Unavailable("Monitor unavailable."));
            var screen = info.Monitor;
            var previous=WindowState;
            Rect bounds=previous==WindowState.Normal ? new Rect(Left,Top,Width,Height) : RestoreBounds;
            _fullscreen=(bounds,previous,ResizeMode);
            WindowState=WindowState.Normal;
            ResizeMode=ResizeMode.NoResize;
            _root.Padding=new Thickness(0);
            if(!SetWindowPos(hwnd,IntPtr.Zero,screen.Left,screen.Top,screen.Right-screen.Left,screen.Bottom-screen.Top,0x0014))
            {
                SetFullscreen(false);
                throw new BridgeException(BridgeError.Unavailable("Fullscreen could not be entered."));
            }
        }
        else if (_fullscreen is { } previous)
        {
            _fullscreen=null;
            WindowState=WindowState.Normal;
            ResizeMode=previous.Resize;
            Left=previous.Bounds.X;Top=previous.Bounds.Y;Width=previous.Bounds.Width;Height=previous.Bounds.Height;
            WindowState=previous.State;
            _root.Padding=WindowState==WindowState.Maximized ? SystemParameters.WindowResizeBorderThickness : new Thickness(ResizeRim);
        }
        return _fullscreen!=null;
    }

    [DllImport("user32.dll", SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int cx,int cy,uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, Work;
        public uint Flags;
    }
    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    void IWebHostWindow.CloseUi() => Close();

    private void ShowStatus(string text)
    {
        _status.Text = text;
        _status.Visibility = Visibility.Visible;
        if (_view != null) _view.Visibility = Visibility.Collapsed;
    }

    /// <summary>Releases UI-owned resources only. Never stops the recorder, AppHost or background jobs.</summary>
    private void Teardown()
    {
        if (_closed) return;
        _closed = true;
        // A failed browser may already have cancelled the resource lifetime.
        CancelResources(renew: false);
        _library = null;
        _surfaceState.Hold(SurfaceHideReason.Closing);
        _lifecycle.Close();
        _session?.Dispose();
        _session = null;
        // Player (and its held verified reads) before the HWND it renders into.
        _playback?.Dispose();
        _playback = null;
        _surfaceHost?.Dispose();
        _surfaceHost = null;
        _registry.Clear();
        if (_view?.CoreWebView2 is { } core)
        {
            core.WebMessageReceived -= OnWebMessage;
            core.WebResourceRequested -= OnResourceRequested;
        }
        var environment = _environment;
        string? profile = _profileFolder;
        if (environment != null && profile != null)
            environment.BrowserProcessExited += (_, _) => TryDeleteProfile(profile);
        _view?.Dispose();
        _view = null;
        Log.Event(DiagnosticCategory.General, "Web preview UI closed", code: Environment.ProcessId);
    }

    // Removes only the unique folder this window created, after its browser processes exit.
    private static void TryDeleteProfile(string profile)
    {
        string root = Path.Combine(Path.GetTempPath(), "Muninn.WebPreview") + Path.DirectorySeparatorChar;
        if (!profile.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return;
        try { Directory.Delete(profile, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void RequestRoundedCorners()
    {
        // Windows 11 only; Windows 10 rejects the attribute and keeps square corners.
        var hwnd = new WindowInteropHelper(this).Handle;
        int preference = 2; // DWMWCP_ROUND
        _ = DwmSetWindowAttribute(hwnd, 33, ref preference, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
