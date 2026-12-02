using QuickClip.Recording;
using QuickClip.Media;

namespace QuickClip.Web;

/// <summary>Window operations the bridge may request; only the owned host implements them.</summary>
internal interface IWebHostWindow
{
    void Minimize();
    void ToggleMaximize();
    /// <summary>Closes and disposes the web UI only. Must never quit the application core.</summary>
    void CloseUi();
}

/// <summary>
/// BRIDGE-V1 method set for one web UI instance. Read-only services plus,
/// only when a <see cref="PlaybackController"/> is supplied (explicit isolated
/// preview with the native renderer opted in), controlled native playback.*.
/// Settings mutation and export are not registered and answer unsupported_method.
/// </summary>
internal sealed class WebBridgeSession : IDisposable
{
    public static readonly string[] Methods =
        ["app.snapshot", "library.page", "ui.ready", "window.minimize", "window.toggleMaximize", "window.close"];

    private readonly BridgeDispatcher _dispatcher;
    private readonly WebHostLifecycle _lifecycle;
    private readonly AppSnapshotService _snapshot;
    private readonly LibraryPageService _library;
    private readonly IWebHostWindow _window;
    private readonly Action<Action> _post;
    private PlaybackController? _playback;
    private void OnPlaybackInvalidated(string id) => _dispatcher.Publish("playback.invalidated", () => new { id });

    /// <param name="playback">
    /// Native playback for the explicit isolated preview with the native
    /// renderer enabled; null keeps every playback.* method unregistered
    /// (unsupported_method) and absent from capabilities.
    /// </param>
    public WebBridgeSession(IBridgeTransport transport, WebHostLifecycle lifecycle, AppSnapshotService snapshot,
        LibraryPageService library, IWebHostWindow window, Action<Action> post, PlaybackController? playback = null,
        Action<string>? startupStage = null, WebEditorService? editor = null, WebEditDraftService? drafts = null, Func<bool,bool>? fullscreen = null, WebSettingsService? settings = null, WebLibraryAnnotations? annotations = null, WebLibraryImport? importer = null)
    {
        _lifecycle = lifecycle;
        _snapshot = snapshot;
        _library = library;
        _window = window;
        _post = post;
        _dispatcher = new BridgeDispatcher(transport, post);
        _dispatcher.Register("app.snapshot", async (p, token) =>
        {
            BridgeParams.Empty(p);
            var snapshot = await _snapshot.BuildAsync(() => _dispatcher.Revision, Capabilities, token);
            startupStage?.Invoke("Web app snapshot retrieved");
            return snapshot;
        });
        _dispatcher.Register("library.page", async (p, token) =>
        {
            var query = LibraryPageQuery.Parse(p);
            return await _library.PageAsync(query, _dispatcher.Revision, token);
        });
        if (importer != null && editor != null)
            _dispatcher.Register("library.import", async (p, token) =>
            {
                BridgeParams.Empty(p);
                return new { queued = await importer.SubmitAsync(token) };
            });
        if(annotations != null)
        {
            _dispatcher.Register("library.annotation", async (p,token)=>
                await EditorCall(()=>annotations.ReadAsync(PlaybackContract.ParseId(p),token)));
            _dispatcher.Register("library.saveAnnotation", async (p,token)=>
            {
                var (id,request)=WebLibraryAnnotations.Parse(p);
                var saved=await EditorCall(()=>annotations.SaveAsync(id,request,token));
                InvalidateLibrary();
                return saved;
            });
        }
        if(settings != null)
            _dispatcher.Register("settings.update", async (p, token) =>
            {
                var updated = await settings.ApplyAsync(p,token);
                _dispatcher.Publish("settings.changed",()=>new {settings=updated});
                return updated;
            });
        _dispatcher.Register("ui.ready", (p, _) =>
        {
            BridgeParams.Empty(p);
            if (_lifecycle.MarkReady()) startupStage?.Invoke("Web bundle mounted");
            return Task.FromResult<object>(new { });
        });
        _dispatcher.Register("window.minimize", (p, _) => Window(p, _window.Minimize));
        _dispatcher.Register("window.toggleMaximize", (p, _) => Window(p, _window.ToggleMaximize));
        // Reply first, then close on the next dispatcher turn so the response is delivered.
        _dispatcher.Register("window.close", (p, _) => Window(p, () => _post(_window.CloseUi)));
        if (startupStage != null)
        {
            _dispatcher.Register("ui.presented", (p, _) =>
            {
                BridgeParams.Empty(p);
                startupStage("Web first usable render opportunity");
                return Task.FromResult<object>(new { });
            });
        }
        if (fullscreen != null)
            _dispatcher.Register("window.fullscreen", (p,_) =>
            {
                if(p.ValueKind!=System.Text.Json.JsonValueKind.Object || p.EnumerateObject().Count()!=1) throw new BridgeException(BridgeError.InvalidParams("Invalid fullscreen request."));
                return Task.FromResult<object>(new { enabled=fullscreen(new BridgeParams(p,"enabled").Bool("enabled")) });
            });
        if (editor != null)
        {
            _dispatcher.Register("editor.inspect", async (p, token) =>
                await EditorCall(() => editor.InspectAsync(PlaybackContract.ParseId(p), token)));
            _dispatcher.Register("editor.waveform", async (p, token) =>
            {
                if (p.ValueKind != System.Text.Json.JsonValueKind.Object || p.EnumerateObject().Count() != 2)
                    throw new BridgeException(BridgeError.InvalidParams("Invalid waveform request."));
                var args = new BridgeParams(p, "id", "index");
                return await EditorCall(async () => new { peaks = await editor.WaveformAsync(args.String("id", BridgeProtocol.MaxIdLength),
                    args.Int("index", 0, int.MaxValue), token) });
            });
            _dispatcher.Register("editor.export", async (p, token) =>
            {
                var (id, selection) = WebEditorService.Parse(p);
                return await EditorCall(() => editor.SubmitAsync(id, selection, token));
            });
            if (editor.CanReplace)
            {
                _dispatcher.Register("editor.replace", async (p,token) =>
                {
                    var (id, selection) = WebEditorService.Parse(p);
                    if (playback?.ActiveId == id) playback.Close(id);
                    return await EditorCall(()=>editor.ReplaceAsync(id,selection,token));
                });
                _dispatcher.Register("editor.replacements", async (p,token) =>
                {
                    BridgeParams.Empty(p);
                    return await EditorCall(()=>editor.ReplacementsAsync(token));
                });
                _dispatcher.Register("editor.undoReplacement", async (p,token) =>
                {
                    playback?.CloseAll();
                    return await EditorCall(()=>editor.UndoReplacementAsync(new BridgeParams(p,"id").String("id",32),token));
                });
            }
            _dispatcher.Register("editor.share", async (p, token) =>
            {
                var (id, selection) = WebEditorService.Parse(p);
                return await EditorCall(() => editor.SubmitAsync(id, selection, token, share: true));
            });
            _dispatcher.Register("editor.copyShare", async (p, token) =>
            {
                await editor.CopyShareAsync(PlaybackContract.ParseId(p), token);
                return new { };
            });
            _dispatcher.Register("editor.jobs", (p, _) =>
            {
                BridgeParams.Empty(p);
                return Task.FromResult<object>(new { items = editor.Snapshot() });
            });
            _dispatcher.Register("editor.cancel", (p, _) =>
            {
                editor.Cancel(PlaybackContract.ParseId(p));
                return Task.FromResult<object>(new { });
            });
        }
        if (drafts != null)
        {
            _dispatcher.Register("editor.readDraft", async (p, token) =>
                await EditorCall(() => drafts.ReadAsync(PlaybackContract.ParseId(p), token)));
            _dispatcher.Register("editor.saveDraft", async (p, token) =>
            {
                var (id, selection, revision, position) = WebEditDraftService.Parse(p);
                return await EditorCall(() => drafts.SaveAsync(id, selection, revision, position, token));
            });
        }
        if (playback != null)
        {
            _playback = playback;
            playback.StateInvalidated += OnPlaybackInvalidated;
            RegisterPlayback(playback);
        }
    }

    private static async Task<object> EditorCall<T>(Func<Task<T>> call)
    {
        try { return (await call())!; }
        catch (QuickClip.Media.ExportException) { throw new BridgeException(BridgeError.InvalidParams("Invalid edit or unavailable source. Check selection, tracks and crop.")); }
    }

    private void RegisterPlayback(PlaybackController playback)
    {
        _dispatcher.Register("playback.open", async (p, token) =>
        {
            string id = PlaybackContract.ParseId(p);
            return await playback.OpenAsync(id, token);
        });
        _dispatcher.Register("playback.state", (p, _) =>
            Task.FromResult<object>(playback.State(PlaybackContract.ParseId(p))));
        _dispatcher.Register("playback.layout", (p, _) =>
        {
            // Malformed params are rejected before any id is known and touch nothing;
            // well-formed invalid geometry for the active id hides the surface in Layout.
            playback.Layout(PlaybackContract.ParseLayout(p));
            return Task.FromResult<object>(new { });
        });
        _dispatcher.Register("playback.command", (p, _) =>
            Task.FromResult<object>(playback.Command(PlaybackContract.ParseCommand(p))));
        _dispatcher.Register("playback.edit", (p, _) =>
        {
            if (p.ValueKind != System.Text.Json.JsonValueKind.Object || p.EnumerateObject().Count()!=2 ||
                !p.TryGetProperty("id",out var idValue) || idValue.ValueKind != System.Text.Json.JsonValueKind.String ||
                idValue.GetString() is not { } id || !BridgeProtocol.IsValidId(id) || !p.TryGetProperty("selection",out var raw))
                throw new BridgeException(BridgeError.InvalidParams("Invalid preview edit."));
            EditSelection? selection = null;
            if(raw.ValueKind != System.Text.Json.JsonValueKind.Null)
            {
                var parsed=WebEditorService.Parse(raw);
                if(parsed.Id!=id)throw new BridgeException(BridgeError.InvalidParams("Preview source mismatch."));
                selection=parsed.Selection;
            }
            playback.ApplyEdit(id,selection);
            return Task.FromResult<object>(new {});
        });
        _dispatcher.Register("playback.resetViewport", (p, _) =>
        {
            playback.ResetViewport(PlaybackContract.ParseId(p));
            return Task.FromResult<object>(new {});
        });
        _dispatcher.Register("playback.close", (p, _) =>
        {
            playback.Close(PlaybackContract.ParseId(p));
            return Task.FromResult<object>(new { });
        });
    }

    public BridgeDispatcher Dispatcher => _dispatcher;

    /// <summary>Exact method names, including cancellation. No media.thumbnail: no verified resource route yet.</summary>
    public IEnumerable<string> Capabilities => _library.ThumbnailsAvailable
        ? _dispatcher.Methods.Append(BridgeProtocol.CancelMethod).Append(WebThumbnailRoute.Capability).Append(WebThumbnailRoute.FilmstripCapability)
        : _dispatcher.Methods.Append(BridgeProtocol.CancelMethod);

    private Task<object> Window(System.Text.Json.JsonElement p, Action action)
    {
        BridgeParams.Empty(p);
        if (_dispatcher.IsClosed) throw new BridgeException(BridgeError.Closed());
        action();
        return Task.FromResult<object>(new { });
    }

    /// <summary>Attaches core change notifications once for this instance (coalesced, unsubscribed on close).</summary>
    public void AttachCoreEvents(Func<RecordingDto> recording)
    {
        void OnState(RecorderState _) => _dispatcher.Publish("recording.changed", () => new { recording = recording() });
        _lifecycle.Attach(() => Recorder.Instance.StateChanged += OnState, () => Recorder.Instance.StateChanged -= OnState);
    }

    /// <summary>Explicit invalidation (e.g. an index refresh finished); the page re-requests what it shows.</summary>
    public void InvalidateLibrary()
    {
        _library.Invalidate();
        _dispatcher.Publish("library.invalidated", () => new { });
    }

    public Task HandleAsync(string json, string? source) => _dispatcher.HandleAsync(json, source);

    public void Dispose()
    {
        if (_playback is { } playback) playback.StateInvalidated -= OnPlaybackInvalidated;
        _playback = null;
        _dispatcher.Dispose();
    }
}
