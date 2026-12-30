using System.Globalization;
using Muninn.Mpv;
using Muninn.Media;

namespace Muninn.Web;

/// <summary>
/// In-process native player seam. Production wraps <see cref="MpvPlayer"/>;
/// tests supply a fake. <see cref="Ready"/> may be raised on any thread.
/// </summary>
internal interface IPlaybackEngine : IDisposable
{
    /// <summary>(playlist entry, error): error 0 means the entry is loaded and ready.</summary>
    event Action<long, int>? Ready;

    /// <summary>Loads media paused; ownership of <paramref name="reads"/> always transfers. Returns 0 on rejection.</summary>
    long Load(string input, IDisposable? reads, CancellationToken token);
    void Stop();
    bool Set(string name, string value);
    string? Get(string name);
    bool Command(params string[] args);
}

/// <summary>Maps a page layout to a device rect relative to the native host client area.</summary>
internal interface ISurfaceGeometry
{
    bool TryMap(PlaybackLayoutRequest layout, out DeviceRect rect);
}

/// <summary>
/// A resolved, verified source. Either Input+Reads (held verified handles
/// whose ownership transfers to the engine) or a fixed path-free Error code.
/// </summary>
internal sealed record PlaybackSource(string? Input, IDisposable? Reads, string? Error, PlaybackAudioPlan? Audio = null)
{
    public static PlaybackSource Unavailable(string error) => new(null, null, error);
}

internal interface IPlaybackVideoGeometrySource { event Action<long>? VideoGeometryChanged; }

internal readonly record struct NativeVideoGeometry(double W,double H,double Left,double Top,double Right,double Bottom,int ClientW,int ClientH)
{
    internal (int X,int Y) Map(int x,int y) => ((int)Math.Round(x*W/ClientW),(int)Math.Round(y*H/ClientH));
    internal (int X,int Y) FromSource(double x,double y,int width,int height) =>
        ((int)Math.Round((Left+x*(W-Left-Right)/width)*ClientW/W),(int)Math.Round((Top+y*(H-Top-Bottom)/height)*ClientH/H));
}

internal interface IPlaybackPositionSource { event Action<long, double>? PositionChanged; }

/// <summary>Optional engine capability for interactive scrubbing: non-blocking commands and the
/// decoder restart that follows each completed seek (raised on the engine thread).</summary>
internal interface IPlaybackScrubEngine
{
    bool CommandAsync(params string[] args);
    event Action? Restarted;
}

/// <summary>Restores a paused decoder clock after a topology change, including actual seek completion.</summary>
internal interface IPlaybackRoutingSeek
{
    bool RestoreRoutingPosition(double seconds);
}

internal sealed class MpvPlaybackEngine : IPlaybackEngine, IPlaybackPositionSource, IPlaybackScrubEngine, IPlaybackVideoGeometrySource, IPlaybackRoutingSeek, IPlaybackLumaSource
{
    public T? WhileAlive<T>(Func<T?> body) where T : struct => _player.WhileAlive(body);
    public T? WithVideoFrame<T>(Func<AutoCropFrame, T?> use, bool watch) where T : struct => _player.WithVideoFrame(use, watch);
    private readonly MpvPlayer _player;
    private readonly object _routingClockGate = new();
    private long _routingSeekSerial, _routingRestartSerial, _routingFileEpoch;
    private bool _routingDisposed;

    public MpvPlaybackEngine(MpvPlayer player)
    {
        _player = player;
        _player.PreviewReadyOrFailed += OnReady;
        _player.PlaybackPropertyChanged += OnProperty;
        _player.EventReceived += OnEvent;
    }

    public event Action? Restarted;
    private void OnEvent(MpvEventId id, int error)
    {
        if (id is MpvEventId.Seek or MpvEventId.PlaybackRestart or MpvEventId.StartFile or MpvEventId.EndFile)
        {
            lock (_routingClockGate)
            {
                if (id == MpvEventId.Seek) _routingSeekSerial++;
                else if (id == MpvEventId.PlaybackRestart) _routingRestartSerial = _routingSeekSerial;
                else
                {
                    _routingFileEpoch++;
                    _routingRestartSerial = -1;
                }
                Monitor.PulseAll(_routingClockGate);
            }
        }
        if (id == MpvEventId.PlaybackRestart) Restarted?.Invoke();
    }

    internal enum RoutingRead { Retry, Accept, Wait }

    internal static RoutingRead CheckRoutingRead(long observed, long seek, long restart, bool settled) =>
        observed != seek || observed != restart ? RoutingRead.Retry :
        settled ? RoutingRead.Accept : RoutingRead.Wait;

    public bool RestoreRoutingPosition(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0 || _player.GetString("pause") != "yes") return false;
        long entry = _player.RequestedEntry;
        if (entry == 0) return false;
        double? fps = _player.GetDouble("container-fps");
        double tolerance = fps is double rate && double.IsFinite(rate) && rate > 0
            ? Math.Clamp(1 / rate + .005, .015, .25) : .05;
        return PlaybackAudioPlan.VerifyRestoredPosition(seconds, tolerance, SeekAndRead);

        double? SeekAndRead(double target)
        {
            long marker, epoch;
            lock (_routingClockGate)
            {
                if (_routingDisposed) return null;
                marker = _routingSeekSerial;
                epoch = _routingFileEpoch;
            }
            if (_player.RequestedEntry != entry ||
                !_player.TryCommand("seek", target.ToString("0.######", CultureInfo.InvariantCulture), "absolute+exact"))
                return null;
            // Only topology changes enter this path. Wait on native decoder
            // events, not an arbitrary delay or command acceptance. Bound each
            // attempt; failure leaves the player paused instead of playing the wrong position.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 500)
            {
                long observed;
                lock (_routingClockGate)
                {
                    if (_routingDisposed || epoch != _routingFileEpoch) return null;
                    if (_routingRestartSerial <= marker || _routingRestartSerial != _routingSeekSerial)
                    {
                        Monitor.Wait(_routingClockGate, (int)Math.Max(1, 500 - clock.ElapsedMilliseconds));
                        continue;
                    }
                    observed = _routingRestartSerial;
                }
                if (_player.RequestedEntry != entry || _player.GetString("pause") != "yes") return null;
                bool settled = _player.GetString("seeking") == "no";
                double? actual = settled ? _player.GetDouble("time-pos") : null;
                lock (_routingClockGate)
                {
                    if (_routingDisposed || epoch != _routingFileEpoch || _player.RequestedEntry != entry) return null;
                    // A newer seek may already have restarted and signalled while mpv
                    // was answering property reads. Recheck before waiting for a pulse.
                    var decision = CheckRoutingRead(observed, _routingSeekSerial, _routingRestartSerial, settled);
                    if (decision == RoutingRead.Retry) continue;
                    if (decision == RoutingRead.Accept) return actual;
                    Monitor.Wait(_routingClockGate, (int)Math.Max(1, 500 - clock.ElapsedMilliseconds));
                }
            }
            Log.Event(DiagnosticCategory.Editor, "Audio routing seek did not settle within its bounded wait", DiagnosticSeverity.Error);
            return null;
        }
    }
    public bool CommandAsync(params string[] args) => _player.CommandAsync(args);

    public event Action<long, int>? Ready;

    public event Action<long, double>? PositionChanged;
    public event Action<long>? VideoGeometryChanged;
    private void OnProperty(long entry, string name, object? value)
    {
        if (name == "time-pos" && value is double seconds) PositionChanged?.Invoke(entry, seconds);
        else if(name is "osd-dimensions" or "video-out-params") VideoGeometryChanged?.Invoke(entry);
    }
    private void OnReady(long entry, int error) => Ready?.Invoke(entry, error);

    public long Load(string input, IDisposable? reads, CancellationToken token) => _player.LoadPlayback(input, reads, token);
    public void Stop() => _player.StopPlayback();
    public bool Set(string name, string value) => _player.SetProperty(name, value);
    public string? Get(string name) => _player.GetString(name);
    public bool Command(params string[] args) => _player.TryCommand(args);

    public void Dispose()
    {
        lock (_routingClockGate)
        {
            _routingDisposed = true;
            Monitor.PulseAll(_routingClockGate);
        }
        _player.PreviewReadyOrFailed -= OnReady;
        _player.PlaybackPropertyChanged -= OnProperty;
        _player.EventReceived -= OnEvent;
        _player.Dispose();
    }
}

/// <summary>
/// One native player per web host, one active media id. UI-thread affine:
/// every public method and every marshalled engine callback runs on the
/// host dispatcher. An open replaces earlier playback; late requests for an
/// older id are rejected as not_found and cannot affect the new media.
/// Reported state is read back from the engine, never echoed from requests.
/// </summary>
internal sealed partial class PlaybackController : IDisposable
{
    private readonly Func<IPlaybackEngine> _createEngine;
    private readonly Func<string, CancellationToken, Task<PlaybackSource>> _resolve;
    private readonly NativeSurfaceState _surface;
    private readonly ISurfaceGeometry _geometry;
    private readonly Action<Action> _post;
    private readonly Func<long> _nowMs;
    private IPlaybackEngine? _engine;
    private string? _activeId;
    private long _generation, _entry;
    private CancellationTokenSource? _opening;
    private System.Diagnostics.Stopwatch? _openClock;
    private bool _layoutMeasured;
    private string _status = PlaybackStateDto.Loading;
    private string? _error;
    private PlaybackStateDto? _cached;
    private long _cachedAt, _cachedGeneration;
    private PlaybackAudioPlan? _audio;
    private MediaRange[]? _previewRanges;
    private MediaRange? _nativeScope;
    private bool _nativeLoop,_nativeBoundaryReached;
    // SetNativeScope clears an old scope's EOF with an asynchronous seek to the retained cursor.
    // While mpv still sits at that cursor, a stale eof-reached is not the new scope's endpoint.
    private double? _nativeCursorRestoreAt;
    // The decoder can still report the old endpoint immediately after accepting
    // a paused seek. Do not replace the user's in-range seek with a restart.
    private bool _resumeScopedSeek;
    private double? _nativeEndLimit;
    private MediaRange? _nativeDecoderLoop;
    internal double? NativeStoppedScopeEnd=>_nativeBoundaryReached&&!_nativeLoop?_nativeScope?.End:null;
    private EditCrop? _previewCrop;
    private string _previewFilters = "";
    private int? _nativeSoundId;
    private string? _nativeSoundPath;
    internal string? NativeSoundPath=>_nativeSoundPath;
    private volatile bool _previewPlaying;
    private int _positionPosted;
    private readonly object _positionGate = new();
    private (long Entry,double Seconds) _latestPosition;
    // Native presentation consumes coalesced engine samples, without polling mpv per frame.
    internal event Action<double>? NativePositionChanged;
    internal event Action? NativeVideoGeometryChanged;
    private int _geometryPosted;
    /// <summary>A seek completed and the decoder restarted (a frame for the new position is presented). UI thread.</summary>
    internal event Action? NativeSeekRestarted;
    private int _restartPosted;
    private VideoPreviewZoom.Transform _zoom;
    private (int X,int Y)? _pan;
    public event Action? NativeReady;
    private bool _disposed;

    public PlaybackController(Func<IPlaybackEngine> createEngine,
        Func<string, CancellationToken, Task<PlaybackSource>> resolve, NativeSurfaceState surface,
        ISurfaceGeometry geometry, Action<Action> post, Func<long>? nowMs = null)
    {
        _createEngine = createEngine;
        _resolve = resolve;
        _surface = surface;
        _geometry = geometry;
        _post = post;
        _nowMs = nowMs ?? (() => Environment.TickCount64);
    }

    public event Action<string>? StateInvalidated;
    public string? ActiveId => _activeId;
    public bool HasEngine => _engine != null; internal (int Percent,bool OffCenter) ViewportState => (VideoPreviewZoom.Percent(_zoom.Zoom),Math.Abs(_zoom.PanX)>0.0001 || Math.Abs(_zoom.PanY)>0.0001);

    public Task<PlaybackStateDto> OpenAsync(string id, CancellationToken token) =>
        OpenAsync(id, token, prepareDuringProbe: false);

    internal async Task<PlaybackStateDto> OpenAsync(string id, CancellationToken token, bool prepareDuringProbe)
    {
        ThrowIfClosed();
        long generation = ++_generation;
        Reset();
        _activeId = id;
        _openClock = Log.Enabled ? System.Diagnostics.Stopwatch.StartNew() : null;
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(token);
        _opening = opening;
        PlaybackSource source;
        Exception? preparationFailure = null;
        try
        {
            var resolving = _resolve(id, opening.Token);
            // Native Watch already holds a verified pending lease. Initialize the empty
            // player on its owning thread while the worker probes that file. Always
            // await the worker so even failed initialization releases its read handles.
            if (prepareDuringProbe && !resolving.IsCompleted && !opening.IsCancellationRequested &&
                !_disposed && generation == _generation && _engine == null)
            {
                try { EnsureEngine(); }
                catch (Exception ex) { preparationFailure = ex; }
            }
            source = await resolving;
        }
        catch
        {
            if (generation == _generation) Reset();
            throw;
        }
        finally
        {
            if (ReferenceEquals(_opening, opening)) _opening = null;
        }
        if (_disposed || generation != _generation)
        {
            source.Reads?.Dispose();
            throw new BridgeException(_disposed ? BridgeError.Closed() : BridgeError.Cancelled());
        }
        if (token.IsCancellationRequested)
        {
            source.Reads?.Dispose();
            Reset();
            token.ThrowIfCancellationRequested();
        }
        OpenStage("source resolved");

        _activeId = id;
        if (source.Error != null || source.Input == null)
        {
            source.Reads?.Dispose();
            return Fail(source.Error ?? PlaybackStateDto.Unavailable);
        }
        IPlaybackEngine engine;
        try
        {
            if (preparationFailure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(preparationFailure);
            engine = EnsureEngine();
        }
        catch (Exception ex)
        {
            source.Reads?.Dispose();
            if (ex is not (InvalidOperationException or DllNotFoundException or EntryPointNotFoundException
                or BadImageFormatException)) throw;
            Log.Event(DiagnosticCategory.General, "Web preview native player unavailable", DiagnosticSeverity.Error);
            return Fail(PlaybackStateDto.Unavailable);
        }
        OpenStage("native player available");
        // A reused player may have been playing. Pause before the native load,
        // and replace the old audio graph before any new decoder is opened.
        _audio = source.Audio;
        if (!engine.Set("vf", "") || !engine.Set("video-zoom", "0") || !engine.Set("video-pan-x", "0") || !engine.Set("video-pan-y", "0") || !engine.Set("pause", "yes") ||
            (_audio != null ? !_audio.Configure(engine) :
                !engine.Set("lavfi-complex", "") || !engine.Set("af", "")))
        {
            source.Reads?.Dispose();
            return Fail(PlaybackStateDto.UnsupportedSource);
        }
        OpenStage("audio configured");
        _status = PlaybackStateDto.Loading;
        long entry = engine.Load(source.Input, source.Reads, token);
        OpenStage("load command returned");
        if (entry == 0) return Fail(PlaybackStateDto.LoadFailed);
        _entry = entry;
        return Snapshot(force: true);
    }

    public PlaybackStateDto State(string id)
    {
        RequireActive(id);
        return Snapshot(force: false);
    }

    public PlaybackStateDto Command(PlaybackCommandRequest request)
    {
        RequireActive(request.Id);
        if (_engine is not { } engine || _entry == 0 ||
            _status is not (PlaybackStateDto.Ready or PlaybackStateDto.Ended))
            throw new BridgeException(BridgeError.Unavailable("Playback is not ready."));
        bool ok;
        switch (request.Action)
        {
            case PlaybackAction.Play:
                if(_nativeScope is { Length: <= 0 })
                    throw new BridgeException(BridgeError.Unavailable("This part starts after the last playable frame."));
                bool atEof=NativeEofReached(engine);
                MarkNativeBoundary(engine);
                if(_resumeScopedSeek)
                {
                    _nativeBoundaryReached=false;
                    _resumeScopedSeek=false;
                }
                else if(_nativeScope is {} scope&&(_nativeBoundaryReached||atEof||
                    ReadDouble(engine,"time-pos") is double current&&(current<scope.Start||current>=scope.End)))
                {
                    SetNativeDecoderLoop(engine,null);
                    SetNativeEndLimit(engine,null);
                    if(!engine.Command("seek",Format(scope.Start),"absolute+exact"))throw new BridgeException(BridgeError.Unavailable("Scope restart failed."));
                    _nativeBoundaryReached=false;
                }
                else if(atEof&&_previewRanges==null)
                {
                    if(!engine.Command("seek","0","absolute+exact"))throw new BridgeException(BridgeError.Unavailable("Playback restart failed."));
                }
                else if (_previewRanges is { Length: > 0 } ranges && ReadDouble(engine,"time-pos") is double at &&
                    !ranges.Any(r => at >= r.Start && at < r.End))
                {
                    double targetStart = ranges.FirstOrDefault(r => r.Start > at).Start;
                    if (targetStart <= at) targetStart = ranges[0].Start;
                    if (!engine.Command("seek", Format(targetStart), "absolute+exact")) throw new BridgeException(BridgeError.Unavailable("Preview seek failed."));
                }
                // Both repeat and stop are armed before unpausing the decoder.
                // Neither depends on a position callback reaching the UI dispatcher.
                ArmNativePlayback(engine);
                ok = engine.Set("pause", "no");
                _previewPlaying = ok && _previewRanges != null;
                break;
            case PlaybackAction.Pause:
                _previewPlaying=false;ok=engine.Set("pause","yes");
                MarkNativeBoundary(engine);
                SetNativeDecoderLoop(engine,null);
                SetNativeEndLimit(engine,null);
                break;
            case PlaybackAction.Seek:
                AutoFitSeek();
                double target = request.Value!.Value;
                _nativeBoundaryReached=false;
                if (!PlaybackContract.IsSeekAllowed(target, EffectiveDuration(engine)))
                    throw new BridgeException(BridgeError.InvalidParams("Seek position is out of range."));
                // Manual navigation is allowed across the entire source when paused.
                // A direct seek during scoped playback cannot start outside that scope.
                string? pauseState=engine.Get("pause");
                if(pauseState=="no")
                {
                    if(_nativeScope is {} active&&(target<active.Start||target>=active.End))target=active.Start;
                    ArmNativePlayback(engine);
                }
                else
                {
                    SetNativeDecoderLoop(engine,null);
                    SetNativeEndLimit(engine,null);
                }
                ok = engine.Command("seek", Format(target), "absolute+exact");
                _resumeScopedSeek=ok&&pauseState=="yes"&&_nativeScope is {} selected&&
                    target>=selected.Start&&target<selected.End;
                break;
            case PlaybackAction.Volume: ok = engine.Set("volume", Format(request.Value!.Value)); break;
            case PlaybackAction.Mute: ok = engine.Set("mute", "yes"); break;
            case PlaybackAction.Unmute: ok = engine.Set("mute", "no"); break;
            case PlaybackAction.StepForward:
            case PlaybackAction.StepBackward:
                _resumeScopedSeek=false;
                _nativeBoundaryReached=false;_previewPlaying=false;SetNativeDecoderLoop(engine,null);SetNativeEndLimit(engine,null);
                ok=engine.Command(request.Action==PlaybackAction.StepForward?"frame-step":"frame-back-step");break;
            case PlaybackAction.Speed:
                if (request.Value is not double speed || !double.IsFinite(speed) || speed < 0.25 || speed > 4)
                    throw new BridgeException(BridgeError.InvalidParams("Speed is out of range."));
                ok = engine.Set("speed", Format(speed));
                break;
            default: throw new BridgeException(BridgeError.InvalidParams("Invalid action."));
        }
        if (!ok) throw new BridgeException(BridgeError.Unavailable("The player rejected the command."));
        return Snapshot(force: true);
    }

    /// <summary>Actual mpv playback speed read back from the player (1 when unavailable).</summary>
    public double Speed => _engine is { } engine && _entry != 0 && ReadDouble(engine, "speed") is double s && double.IsFinite(s) && s > 0 ? s : 1;

    private static (int Id,string? Path,bool External)[] AudioRows(IPlaybackEngine engine)
    {
        if(!int.TryParse(engine.Get("track-list/count"),NumberStyles.None,CultureInfo.InvariantCulture,out int count)||count<0||count>256)
            throw new BridgeException(BridgeError.Unavailable("Could not read audio tracks."));
        var rows=new List<(int,string?,bool)>();
        for(int i=0;i<count;i++)
        {
            string key=$"track-list/{i}/";
            if(engine.Get(key+"type")!="audio")continue;
            if(!int.TryParse(engine.Get(key+"id"),NumberStyles.None,CultureInfo.InvariantCulture,out int track)||track<=0||rows.Any(r=>r.Item1==track))
                throw new BridgeException(BridgeError.Unavailable("Could not identify audio tracks."));
            rows.Add((track,engine.Get(key+"external-filename"),engine.Get(key+"external")=="yes"));
        }
        return rows.ToArray();
    }
    private static bool SameSoundPath(string? actual,string expected)
    {
        if(string.IsNullOrWhiteSpace(actual))return false;
        try{return string.Equals(Path.GetFullPath(actual),Path.GetFullPath(expected),StringComparison.OrdinalIgnoreCase);}
        catch(ArgumentException){return false;}
    }
    private void ChangeNativeSound(IPlaybackEngine engine,string? path)
    {
        if(_nativeSoundPath!=null)
        {
            // Route the verified original streams before removing a demuxer.
            if(!_audio!.Configure(engine,preservePosition:true))
                throw new BridgeException(BridgeError.Unavailable("Could not detach added audio routing."));
            var rows=AudioRows(engine);
            var candidates=rows.Where(t=>t.External&&SameSoundPath(t.Path,_nativeSoundPath)).ToArray();
            int? id=_nativeSoundId??(candidates.Length==1?candidates[0].Id:null);
            if(id is not int old||!engine.Command("audio-remove",old.ToString(CultureInfo.InvariantCulture))||
                AudioRows(engine).Any(t=>t.Id==old))
                throw new BridgeException(BridgeError.Unavailable("Could not detach added audio; reopen the clip."));
            _nativeSoundId=null;_nativeSoundPath=null;
        }
        if(path==null)return;
        var before=AudioRows(engine).Select(t=>t.Id).ToHashSet();
        // Track the possible attachment before issuing the command; callers keep
        // the scratch file until verified removal or complete engine teardown.
        _nativeSoundPath=path;
        bool accepted=engine.Command("audio-add",path,"auto");
        var added=AudioRows(engine).Where(t=>!before.Contains(t.Id)).ToArray();
        if(added.Length==1)_nativeSoundId=added[0].Id;
        if(!accepted||added.Length!=1||!added[0].External||!SameSoundPath(added[0].Path,path))
        {
            if(added.Length==0){_nativeSoundPath=null;_nativeSoundId=null;}
            throw new BridgeException(BridgeError.Unavailable("The native player could not identify the added audio track."));
        }
    }

    public void ApplyEdit(string id, EditSelection? selection,bool constrainRanges=true,string? preparedSoundPath=null)
    {
        RequireActive(id);
        if (_engine is not { } engine || _entry == 0 || _status is not (PlaybackStateDto.Ready or PlaybackStateDto.Ended) || _audio == null)
            throw new BridgeException(BridgeError.Unavailable("Playback is not ready for editing."));
        if((selection?.HasSounds==true)!=(preparedSoundPath!=null)||preparedSoundPath!=null&&constrainRanges)
            throw new BridgeException(BridgeError.InvalidParams("Added audio preview has not been prepared."));
        bool soundChanged=!string.Equals(_nativeSoundPath,preparedSoundPath,StringComparison.OrdinalIgnoreCase);
        double? soundPosition=soundChanged?ReadDouble(engine,"time-pos"):null;
        bool resumeSound=soundChanged&&engine.Get("pause")=="no";
        if(soundChanged)
        {
            if(resumeSound&&!engine.Set("pause","yes"))throw new BridgeException(BridgeError.Unavailable("Could not pause for audio routing."));
            ChangeNativeSound(engine,preparedSoundPath);
        }
        if(preparedSoundPath!=null&&_nativeSoundId==null)throw new BridgeException(BridgeError.Unavailable("Added sound is not attached."));
        void CompleteSoundChange()
        {
            if(!soundChanged)return;
            if(soundPosition is double at&&!PlaybackAudioPlan.RestorePosition(engine,at))
                throw new BridgeException(BridgeError.Unavailable("Could not restore audio preview position."));
            if(resumeSound&&!engine.Set("pause","no"))
                throw new BridgeException(BridgeError.Unavailable("Could not resume audio preview."));
        }
        if (selection == null)
        {
            if(constrainRanges){SetNativeDecoderLoop(engine,null);SetNativeEndLimit(engine,null);_previewPlaying=false;_previewRanges=null;_nativeScope=null;_nativeLoop=false;_nativeBoundaryReached=false;_nativeCursorRestoreAt=null;_resumeScopedSeek=false;}
            bool cropChanged=_previewFilters.Length!=0;
            _previewFilters="";
            _previewCrop = null;
            if (!engine.Set("vf","") || !_audio.Configure(engine, preservePosition: true))
                throw new BridgeException(BridgeError.Unavailable("Unable to restore original preview."));
            // Reapplying source audio/preview is not a video viewport reset.
            // Only a changed decoded crop geometry requires refitting.
            if(cropChanged)ResetViewport();
            CompleteSoundChange();
            return;
        }
        double duration = EffectiveDuration(engine) ?? 0;
        // The native editor validates edits against the probed source. It sets its decoder
        // scope independently because mpv can report a shorter timeline than the container.
        MediaRange[]? ranges;
        try { ranges = constrainRanges ? MediaRanges.Normalize(selection.Ranges, duration) : null; }
        catch (ExportException) { throw new BridgeException(BridgeError.InvalidParams("Invalid preview ranges.")); }
        var crop = selection.Crop;
        if (crop is { } c && (c.X < 0 || c.Y < 0 || c.W < 2 || c.H < 2 ||
            ((c.X | c.Y | c.W | c.H) & 1) != 0 || (long)c.X+c.W>_audio.Width || (long)c.Y+c.H>_audio.Height))
            throw new BridgeException(BridgeError.InvalidParams("Preview crop is unavailable or out of bounds."));
        if (!_audio.ConfigureEdited(engine,selection.Tracks,_nativeSoundId,selection.Sound?.Gain??1,selection.Sounds?.Count(s=>!s.Muted)>1))
        {
            _audio.Configure(engine, preservePosition: true);
            throw new BridgeException(BridgeError.Unavailable("The native player rejected the audio preview."));
        }
        string filters = crop == null ? "" : $"crop={crop.W}:{crop.H}:{crop.X}:{crop.Y}";
        if (selection.PreviewCanvas is {} combined)
        {
            var video = new VideoStreamInfo { Width=_audio.Width, Height=_audio.Height };
            filters = MultiRangeExportGraph.PartFilters(video,crop,combined).TrimStart(',');
            crop = new(0,0,combined.W,combined.H);
        }
        if (selection.NativeParts?.Selected is { Framing: not null } part)
        {
            var canvas = selection.PreviewCanvas ?? (crop?.W ?? _audio.Width,crop?.H ?? _audio.Height);
            string zoom = FrameFilters.Zoom(part,_audio.Width,_audio.Height,canvas,0);
            if (zoom.Length != 0) filters = filters.Length == 0 ? zoom : filters + "," + zoom;
        }
        if (filters != _previewFilters)
        {
            if (!engine.Set("vf",filters.Length == 0 ? "" : $"lavfi=[{filters}]"))
            {
                _audio.Configure(engine, preservePosition: true);
                engine.Set("vf","");
                _previewFilters = "";
                _previewCrop = null;
                throw new BridgeException(BridgeError.Unavailable("The native player rejected the crop preview."));
            }
            _previewFilters = filters;
            _previewCrop = crop;
            ResetViewport();
        }
        if(ranges != null)
        {
            SetNativeDecoderLoop(engine,null);SetNativeEndLimit(engine,null);_nativeScope=null;_nativeLoop=false;_nativeBoundaryReached=false;_nativeCursorRestoreAt=null;_resumeScopedSeek=false;
            _previewRanges = ranges.Length==1 && ranges[0].Start==0 && Math.Abs(ranges[0].End-duration)<.001 ? null : ranges;
            _previewPlaying = _previewRanges!=null && engine.Get("pause") == "no";
        }
        CompleteSoundChange();
        _cached = null;
    }

    internal void SetNativeScope(string id,MediaRange? scope,bool loop,double? sourceDuration=null)
    {
        RequireActive(id);
        if(_engine is not {} engine||!ViewportReady)return;
        if(scope is {} r)
        {
            double duration = EffectiveDuration(engine) ?? 0;
            if(MediaRanges.Validate([r],sourceDuration??duration)!=null)
                throw new BridgeException(BridgeError.InvalidParams("Invalid playback scope."));
            // Container and decoder durations can differ when audio extends beyond the video.
            // Only clamp the decoder limit. The saved edit keeps the original source range.
            scope=new(Math.Clamp(r.Start,0,duration),Math.Min(duration,r.End));
        }
        bool playable=scope is { Length: > 0 };
        if(!playable)loop=false;
        if(_nativeScope==scope&&_nativeLoop==loop&&(_previewRanges!=null)==playable)return;
        bool changed=_nativeScope!=scope;
        bool wasPlaying=engine.Get("pause")=="no";
        bool wasStopped=engine.Get("eof-reached")=="yes"||_nativeBoundaryReached;
        // Disarm the old scope while paused; no frame may run between changing
        // the old A/B endpoints and seeking into the new selection.
        if(wasPlaying&&!engine.Set("pause","yes"))
            throw new BridgeException(BridgeError.Unavailable("Could not pause to change playback scope."));
        _previewPlaying=false;
        SetNativeDecoderLoop(engine,null);
        SetNativeEndLimit(engine,null);
        if(changed){_nativeBoundaryReached=false;_nativeCursorRestoreAt=null;_resumeScopedSeek=false;}
        _nativeScope=scope;_nativeLoop=loop;
        _previewRanges=playable?[scope!.Value]:null;
        if(scope.HasValue&&!playable)
        {
            _cached=null;
            throw new BridgeException(BridgeError.Unavailable("This part starts after the last playable frame."));
        }
        if(changed&&ReadDouble(engine,"time-pos") is double at)
        {
            if(wasPlaying&&scope is {} current&&(at<current.Start||at>=current.End))
            {
                if(!engine.Command("seek",Format(current.Start),"absolute+exact"))
                    throw new BridgeException(BridgeError.Unavailable("Scope seek failed."));
            }
            else if(wasStopped&&(scope==null||scope is {} selected&&at>=selected.Start&&at<selected.End)&&
                at<(EffectiveDuration(engine)??0)-.001)
            {
                // An old truncated EOF is not the new scope's endpoint. Clear
                // decoder EOF at the actual retained frame, not at source zero.
                if(!engine.Command("seek",Format(at),"absolute+exact"))
                    throw new BridgeException(BridgeError.Unavailable("Scope cursor restore failed."));
                _nativeCursorRestoreAt=at;
            }
        }
        if(wasPlaying)
        {
            ArmNativePlayback(engine);
            if(!engine.Set("pause","no"))
                throw new BridgeException(BridgeError.Unavailable("Could not resume the selected playback scope."));
            _previewPlaying=scope!=null;
        }
        _cached=null;
    }

    private void ArmNativePlayback(IPlaybackEngine engine)
    {
        SetNativeEndLimit(engine,NativePlayEnd(engine));
        SetNativeDecoderLoop(engine,_nativeLoop?_nativeScope:null);
    }

    private double? NativePlayEnd(IPlaybackEngine engine)=>
        _nativeScope is {} r&&!_nativeLoop&&r.End<(EffectiveDuration(engine)??r.End)-.001?r.End:null;

    private void SetNativeEndLimit(IPlaybackEngine engine,double? end)
    {
        if(_nativeEndLimit==end)return;
        if(!engine.Set("options/end",end is double at?Format(at):"none"))
        {
            // Fail closed if the player rejects a promised playback boundary.
            engine.Set("pause","yes");_previewPlaying=false;
            throw new BridgeException(BridgeError.Unavailable("The decoder rejected the selected playback endpoint."));
        }
        _nativeEndLimit=end;
    }

    private bool NativeEofReached(IPlaybackEngine engine)
    {
        bool eof=engine.Get("eof-reached")=="yes";
        if(_nativeCursorRestoreAt is double at)
        {
            // Playback that moved on, or a cleared EOF, ends the restore; a real endpoint is then reported.
            if(eof&&ReadDouble(engine,"time-pos") is double now&&Math.Abs(now-at)<=.05)return false;
            _nativeCursorRestoreAt=null;
        }
        return eof;
    }

    private void MarkNativeBoundary(IPlaybackEngine engine)
    {
        if(_nativeScope is not {} r||_nativeLoop||!NativeEofReached(engine))return;
        if(_nativeEndLimit==r.End||r.End>=(EffectiveDuration(engine)??double.PositiveInfinity)-.001)
        {
            _nativeBoundaryReached=true;_previewPlaying=false;
        }
    }

    // Keep the latest position, not the first event in a queued dispatcher burst.
    private void OnPosition(long entry, double seconds)
    {
        if (!double.IsFinite(seconds) || (!_previewPlaying && NativePositionChanged == null)) return;
        lock (_positionGate) _latestPosition = (entry,seconds);
        if (Interlocked.Exchange(ref _positionPosted,1)!=0) return;
        _post(() =>
        {
            Interlocked.Exchange(ref _positionPosted,0);
            (long Entry,double Seconds) sample;
            lock (_positionGate) sample = _latestPosition;
            if (_disposed || sample.Entry != _entry || !ViewportReady || _engine is not { } engine) return;
            if (_previewPlaying && _previewRanges is { Length: > 0 } ranges)
            {
                // Never skip on stale samples; read engine only when a boundary may be crossed.
                if (!ranges.Any(r => sample.Seconds >= r.Start && sample.Seconds < r.End) &&
                    engine.Get("pause") == "no" && ReadDouble(engine,"time-pos") is double at &&
                    !ranges.Any(r => at >= r.Start && at < r.End))
                {
                    if(_nativeScope is {} scope)
                    {
                        // A-B/file looping is decoder-owned, including while the
                        // dispatcher is stalled. Do not race its own restart.
                        if(_nativeLoop||engine.Get("seeking")=="yes")return;
                        if(at<scope.Start)
                        {
                            if(!engine.Command("seek",Format(scope.Start),"absolute+exact"))_previewPlaying=false;
                        }
                        else
                        {
                            // Safety fallback for a scope changed during playback.
                            // The normal path stops in mpv at options/end. Do not
                            // seek to the next decoded frame past the endpoint.
                            _previewPlaying=false;_nativeBoundaryReached=true;
                            engine.Set("pause","yes");
                        }
                    }
                    else
                    {
                    var next = ranges.FirstOrDefault(r => r.Start > at);
                    if (next.End > next.Start) engine.Command("seek",Format(next.Start),"absolute+exact");
                    else
                    {
                        _previewPlaying=false;
                        engine.Set("pause","yes");
                        engine.Command("seek",Format(ranges[^1].End),"absolute+exact");
                    }
                    }
                    _cached=null;
                    if (_activeId is { } id) StateInvalidated?.Invoke(id);
                    return;
                }
            }
            NativePositionChanged?.Invoke(Math.Max(0,sample.Seconds));
        });
    }

    // Coalesced like positions: a burst of restarts posts one dispatcher callback.
    private void OnRestarted()
    {
        if (Interlocked.Exchange(ref _restartPosted, 1) != 0) return;
        var engine = _engine;
        _post(() =>
        {
            Interlocked.Exchange(ref _restartPosted, 0);
            if (_disposed || engine == null || engine != _engine || !ViewportReady) return;
            AutoFitSeek();
            NativeSeekRestarted?.Invoke();
        });
    }

    /// <summary>
    /// Interactive scrub seek: queued without waiting for mpv's core and without reading state back,
    /// so pointer input never blocks on decoding. mpv keeps only the newest queued seek. The duration
    /// comes from the caller's verified probe; the bridge seek contract is unchanged.
    /// </summary>
    internal bool Scrub(string id, double seconds, double duration, bool exact)
    {
        RequireActive(id);
        if (_engine is not { } engine || _entry == 0 || _status is not (PlaybackStateDto.Ready or PlaybackStateDto.Ended)) return false;
        if (!PlaybackContract.IsSeekAllowed(seconds, duration)) return false;
        _resumeScopedSeek=false;
        _nativeBoundaryReached=false;
        _previewPlaying=false;
        SetNativeDecoderLoop(engine,null);
        SetNativeEndLimit(engine,null);
        string mode = exact ? "absolute+exact" : "absolute+keyframes";
        bool ok = engine is IPlaybackScrubEngine scrub ? scrub.CommandAsync("seek", Format(seconds), mode) : engine.Command("seek", Format(seconds), mode);
        _cached = null;
        return ok;
    }

    /// <summary>Read authoritative seek settlement only at a decoder restart or
    /// bounded fallback poll. time-pos alone can report the requested position
    /// while the previous frame remains visible. This is never a per-frame or
    /// per-pointer synchronous read.</summary>
    internal bool TryReadSettledPosition(string id, out double position)
    {
        RequireActive(id);
        position=0;
        if (!ViewportReady || _engine is not { } engine || engine.Get("seeking") != "no") return false;
        if (ReadDouble(engine,"time-pos") is not double at || engine.Get("seeking") != "no") return false;
        position=Math.Max(0,at);
        _cached=null;
        return true;
    }

    /// <summary>Decoder-owned repeat. A-B for selected parts; file loop for the
    /// entire source so physical EOF is handled without a dispatcher callback.</summary>
    private void SetNativeDecoderLoop(IPlaybackEngine engine,MediaRange? range)
    {
        if(_nativeDecoderLoop==range)return;
        bool Clear()=>engine.Set("ab-loop-a","no") & engine.Set("ab-loop-b","no") & engine.Set("loop-file","no");
        bool ok=Clear();
        if(ok&&range is {} r)
        {
            bool full=r.Start==0&&r.End>=(EffectiveDuration(engine)??double.PositiveInfinity)-.001;
            ok=full?engine.Set("loop-file","inf"):
                engine.Set("ab-loop-a",Format(r.Start))&&engine.Set("ab-loop-b",Format(r.End));
        }
        if(!ok)
        {
            engine.Set("pause","yes");_previewPlaying=false;
            Clear();_nativeDecoderLoop=null;
            throw new BridgeException(BridgeError.Unavailable("The decoder rejected the playback loop."));
        }
        _nativeDecoderLoop=range;
    }

    private double? EffectiveDuration(IPlaybackEngine engine) => _audio?.TimelineDurationOverride ?? ReadDouble(engine, "duration");

    private bool ViewportReady => _engine != null && _entry != 0 && _status is PlaybackStateDto.Ready or PlaybackStateDto.Ended;
    private double Aspect(DeviceRect r) => _previewCrop is { } c ? (double)c.W / c.H :
        _audio is { Width: > 0, Height: > 0 } a ? (double)a.Width/a.Height : (double)r.Width/r.Height;
    // mpv can retain a full D3D11 texture and apply crop metadata at the VO,
    // whereas software filters generally allocate a smaller frame. w/h are
    // storage dimensions; dw/dh also incorporate SAR. Read the actual visible
    // sample rectangle atomically, never infer it from the requested filter.
    internal static DeviceRect? ParseVideoOutput(string? parameters)
    {
        if(string.IsNullOrEmpty(parameters))return null;
        try
        {
            using var doc=System.Text.Json.JsonDocument.Parse(parameters);
            var root=doc.RootElement;
            if(root.ValueKind!=System.Text.Json.JsonValueKind.Object)return null;
            bool Int(string key,out int value)
            {
                value=0;
                return root.TryGetProperty(key,out var p)&&p.ValueKind==System.Text.Json.JsonValueKind.Number&&p.TryGetInt32(out value);
            }
            if(!Int("w",out int w)||!Int("h",out int h)||w<2||h<2)return null;
            if(!root.TryGetProperty("crop-x",out _)&&!root.TryGetProperty("crop-y",out _)&&
                !root.TryGetProperty("crop-w",out _)&&!root.TryGetProperty("crop-h",out _))return new(0,0,w,h);
            if(!Int("crop-x",out int x)||!Int("crop-y",out int y)||!Int("crop-w",out int cw)||!Int("crop-h",out int ch)||
                x<0||y<0||cw<2||ch<2||(long)x+cw>w||(long)y+ch>h)return null;
            return new(x,y,cw,ch);
        }
        catch(System.Text.Json.JsonException){return null;}
    }
    internal DeviceRect? VideoOutputRegion()=>ViewportReady&&_engine is {} engine?ParseVideoOutput(engine.Get("video-out-params")):null;
    internal (int W,int H)? VideoOutputSize()=>VideoOutputRegion() is {} region?(region.Width,region.Height):null;

    // Explicitly used only in contained synthetic native qualification.
    // "video" reads decoded video, not a desktop/window screenshot.
    internal bool SaveQualificationVideoFrame(string name)=>SaveQualificationVideoFrame(name,false,out _);
    internal bool SaveQualificationVideoFrame(string name,out (double Before,double After) shot)=>SaveQualificationVideoFrame(name,true,out shot);
    private bool SaveQualificationVideoFrame(string name,bool timed,out (double Before,double After) shot)
    {
        shot=default;
        if(!ViewportReady||_engine is not {} engine||!AppSettings.SaveDisabled||
            !Environment.GetCommandLineArgs().Contains("--native-preview-test",StringComparer.Ordinal)||
            !Muninn.NativeUi.NativePreviewGate.Allowed()||name.Length==0||
            name.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='-'))return false;
        var path=Path.Combine(AppProfile.LocalDirectory,"native-qualification",name+".png");
        if(File.Exists(path))return false;
        if(!timed)return engine.Command("screenshot-to-file",path,"video");
        var entry=_entry;
        if(ReadDouble(engine,"time-pos") is not double before||!double.IsFinite(before)||before<0||
            !engine.Command("screenshot-to-file",path,"video")||
            ReadDouble(engine,"time-pos") is not double after||!double.IsFinite(after)||after<0||
            !ReferenceEquals(_engine,engine)||entry!=_entry)return false;
        shot=(before,after);return true;
    }

    // Disposable qualification diagnostic; not polled during normal playback.
    internal (IPlaybackEngine? Engine,long Entry) NativeDecoderIdentity=>(_engine,_entry);
    internal object NativeCropDiagnostic()
    {
        var engine=_engine;
        return new{requested=_previewCrop,output=VideoOutputSize()?.ToString(),status=_status switch{PlaybackStateDto.Ready=>"Ready",PlaybackStateDto.Ended=>"Ended",_=>_status},rawStatus=_status,
            vf=engine?.Get("vf"),hwdec=engine?.Get("hwdec-current"),vo=engine?.Get("current-vo"),
            pause=engine?.Get("pause"),seeking=engine?.Get("seeking"),position=engine?.Get("time-pos"),scope=_nativeScope,loop=_nativeLoop,audio=engine?.Get("aid"),audioFilter=engine?.Get("af"),audioComplex=engine?.Get("lavfi-complex"),audioPts=engine?.Get("audio-pts"),mute=engine?.Get("mute"),volume=engine?.Get("volume"),
            source=engine?.Get("video-params"),outputParams=engine?.Get("video-out-params")};
    }

    internal NativeVideoGeometry? CropGeometry(string id,int width,int height)
    {
        RequireActive(id);
        if(!ViewportReady||_previewCrop!=null||!_surface.Visible||_surface.Bounds is not {} rect||rect.Width<=0||rect.Height<=0||_engine is not {} engine||VideoOutputRegion()!=new DeviceRect(0,0,width,height))return null;
        if(ReadDouble(engine,"osd-dimensions/w") is not double w||ReadDouble(engine,"osd-dimensions/h") is not double h||
            ReadDouble(engine,"osd-dimensions/ml") is not double l||ReadDouble(engine,"osd-dimensions/mt") is not double t||
            ReadDouble(engine,"osd-dimensions/mr") is not double r||ReadDouble(engine,"osd-dimensions/mb") is not double b||
            w<=0||h<=0||w>int.MaxValue||h>int.MaxValue||w-l-r<=0||h-t-b<=0)return null;
        return new(w,h,l,t,r,b,rect.Width,rect.Height);
    }

    internal bool SetCropOverlay((string Ass,int ResX,int ResY)? overlay)
    {
        if(!ViewportReady||_engine is not {} engine)return false;
        return overlay is {} o?engine.Command("osd-overlay","1","ass-events",o.Ass,Format(o.ResX),Format(o.ResY)):
            engine.Command("osd-overlay","1","none","");
    }

    private void OnVideoGeometry(long entry)
    {
        if(NativeVideoGeometryChanged==null||Interlocked.Exchange(ref _geometryPosted,1)!=0)return;
        _post(()=>{Interlocked.Exchange(ref _geometryPosted,0);if(!_disposed&&entry==_entry&&ViewportReady)NativeVideoGeometryChanged?.Invoke();});
    }

    public void ZoomAt(int x,int y,int delta)
    {
        if (!ViewportReady || _surface.Bounds is not { } r || !_surface.Visible) return;
        _zoom=VideoPreviewZoom.ZoomAt(CurrentView,delta,x,y,r.Width,r.Height,Aspect(r));
        ApplyViewport();AutoFitReapply();
    }
    public bool BeginPan(int x,int y)
    {
        if (!ViewportReady || !_surface.Visible) return false;
        _pan=(x,y);return true;
    }
    public void MovePan(int x,int y)
    {
        if (_pan is not { } last || !ViewportReady || _surface.Bounds is not { } r) return;
        _pan=(x,y);
        _zoom=VideoPreviewZoom.PanBy(CurrentView,x-last.X,y-last.Y,r.Width,r.Height,Aspect(r));
        ApplyViewport();AutoFitReapply();
    }
    public void EndPan()=>_pan=null;
    public void ResetViewport(string id) { RequireActive(id); AutoFitUserReset(); ResetViewport(); }
    private void ResetViewport(){_pan=null;_zoom=default;ApplyViewport();AutoFitReapply();}
    private void ApplyViewport()
    {
        if (_engine is not { } engine) return;
        var view = CurrentView; // manual zoom/pan if any, otherwise the reversible auto-fit view
        engine.Set("video-zoom",Format(view.Zoom));
        engine.Set("video-pan-x",Format(view.PanX));
        engine.Set("video-pan-y",Format(view.PanY));
    }

    public void Layout(PlaybackLayoutRequest layout)
    {
        RequireActive(layout.Id);
        if (layout.Hidden)
        {
            InvalidateLayout();
            return;
        }
        if (_status == PlaybackStateDto.Failed || !PlaybackContract.IsVisibleGeometryValid(layout) ||
            !_geometry.TryMap(layout, out var rect))
        {
            InvalidateLayout();
            throw new BridgeException(BridgeError.InvalidParams("Invalid geometry."));
        }
        _surface.ApplyLayout(rect, []);
        AutoFitReapply();
        if (!_layoutMeasured)
        {
            _layoutMeasured = true;
            OpenStage("first geometry admitted");
            ScheduleOpeningAutoFit();
        }
    }

    public void Close(string id)
    {
        RequireActive(id);
        _generation++;
        Reset();
    }

    /// <summary>Navigation, reload or host teardown: drop any playback without an id check.</summary>
    public void CloseAll()
    {
        _generation++;
        Reset();
    }

    /// <summary>Hides the surface without closing playback (resize, DPI change); the page must re-report layout.</summary>
    public void InvalidateLayout()
    {
        bool wasVisible = _surface.Visible;
        _surface.ApplyLayout(null, []);
        // Playback may advance through a scene change while sampling is suspended.
        if (wasVisible) AutoFitSeek();
    }

    public void Dispose() => DetachEngineForDisposal()?.Dispose();

    // Controller state and surface callbacks are dispatcher-affine. Transfer only
    // the engine so native shutdown can run while the parent HWND pumps messages.
    internal IPlaybackEngine? DetachEngineForDisposal()
    {
        if (_disposed) return null;
        _disposed = true;
        // Detach before resetting controller state. A synchronous mpv stop or
        // property reset can wait for the very window thread running this method.
        // Engine disposal owns decoder termination and releases pinned sources.
        var engine = _engine;
        _engine = null;
        CloseAll();
        _autoWanted = false; StopAutoFitTimer();
        if (engine != null)
        {
            engine.Ready -= OnEngineReady;
            if(engine is IPlaybackPositionSource positions) positions.PositionChanged-=OnPosition;
            if(engine is IPlaybackVideoGeometrySource video)video.VideoGeometryChanged-=OnVideoGeometry;
            if(engine is IPlaybackScrubEngine scrub) scrub.Restarted-=OnRestarted;
        }
        NativeReady=null;StateInvalidated=null;NativePositionChanged=null;NativeVideoGeometryChanged=null;NativeSeekRestarted=null;
        return engine;
    }

    private IPlaybackEngine EnsureEngine()
    {
        if (_engine != null) return _engine;
        var engine = _createEngine();
        engine.Ready += OnEngineReady;
        if(engine is IPlaybackPositionSource positions) positions.PositionChanged+=OnPosition;
        if(engine is IPlaybackVideoGeometrySource video)video.VideoGeometryChanged+=OnVideoGeometry;
        if(engine is IPlaybackScrubEngine scrub) scrub.Restarted+=OnRestarted;
        _engine = engine;
        return engine;
    }

    // Raised on the mpv event thread: marshal to the dispatcher and carry the
    // entry so a stale callback for replaced media is discarded there.
    private void OnEngineReady(long entry, int error)
    {
        var engine = _engine;
        _post(() => Ready(engine, entry, error));
    }

    private void Ready(IPlaybackEngine? engine, long entry, int error)
    {
        if (_disposed || engine == null || engine != _engine || entry == 0 || entry != _entry ||
            _status != PlaybackStateDto.Loading) return;
        if (error != 0)
        {
            _entry = 0;
            Fail(PlaybackStateDto.LoadFailed);
            return;
        }
        if (!(_audio?.Matches(engine) ?? SelectAudio(engine)))
        {
            // Never play a stem or an arbitrary first track in place of the mix.
            engine.Stop();
            _entry = 0;
            Fail(PlaybackStateDto.UnsupportedSource);
            return;
        }
        engine.Set("pause", "yes");
        OpenStage("mpv ready");
        _status = PlaybackStateDto.Ready;
        // NativeReady consumers must observe Ready, not the cached Loading snapshot.
        _cached = null;
        NativeReady?.Invoke();
        _cached = null;
        if (_activeId is { } id) StateInvalidated?.Invoke(id);
    }

    /// <summary>
    /// Zero or one audio track plays as-is. Several tracks play only when the
    /// first audio track is the recorder's generated Full Mix, selected explicitly.
    /// </summary>
    internal static bool SelectAudio(IPlaybackEngine engine)
    {
        if (!int.TryParse(engine.Get("track-list/count"), NumberStyles.None, CultureInfo.InvariantCulture, out int count) ||
            count < 0 || count > 256) return false;
        string? firstAudioId = null, firstAudioTitle = null;
        int audio = 0;
        for (int i = 0; i < count; i++)
        {
            if (engine.Get($"track-list/{i}/type") != "audio") continue;
            if (audio++ == 0)
            {
                firstAudioId = engine.Get($"track-list/{i}/id");
                firstAudioTitle = engine.Get($"track-list/{i}/title");
            }
        }
        if (audio <= 1) return true;
        if (!Muninn.Media.ExportBuilder.IsFullMixTitle(firstAudioTitle) ||
            !int.TryParse(firstAudioId, NumberStyles.None, CultureInfo.InvariantCulture, out int aid) || aid <= 0)
            return false;
        return engine.Set("aid", aid.ToString(CultureInfo.InvariantCulture));
    }

    private PlaybackStateDto Fail(string error)
    {
        _status = PlaybackStateDto.Failed;
        _error = error;
        _cached = null;
        _surface.ApplyLayout(null, []);
        if (_activeId is { } id) StateInvalidated?.Invoke(id);
        return Snapshot(force: true);
    }

    private void OpenStage(string stage)
    {
        if (_openClock != null)
            Log.OperationEvent(DiagnosticCategory.Editor, $"Web playback generation {_generation}: {stage}",
                code: (int)Math.Min(int.MaxValue, _openClock.ElapsedMilliseconds));
    }

    private void Reset()
    {
        _opening?.Cancel();
        _opening = null;
        _openClock = null;
        _layoutMeasured = false;
        long entry = _entry;
        _entry = 0;
        _activeId = null;
        _audio = null;
        _nativeSoundId=null;_nativeSoundPath=null;
        if(_engine is {} engine)
        {
            if(_nativeEndLimit!=null)engine.Set("options/end","none");
            if(_nativeDecoderLoop!=null)
            {
                engine.Set("ab-loop-a","no");engine.Set("ab-loop-b","no");engine.Set("loop-file","no");
            }
        }
        _nativeEndLimit=null;_nativeDecoderLoop=null;
        AutoFitReset();
        _previewPlaying=false;_previewRanges=null;_nativeScope=null;_nativeLoop=false;_nativeBoundaryReached=false;_nativeCursorRestoreAt=null;_resumeScopedSeek=false;_previewCrop=null;_previewFilters="";_zoom=default;_pan=null;
        _status = PlaybackStateDto.Loading;
        _error = null;
        _cached = null;
        _surface.ApplyLayout(null, []);
        if (entry != 0) _engine?.Stop();
    }

    private PlaybackStateDto Snapshot(bool force)
    {
        long now = _nowMs();
        // While auto-fit is reading a frame (tens of ms at 4K) mpv answers nothing; a poll keeps the last state rather than stall the UI.
        if (!force && _cached != null && _cachedGeneration == _generation &&
            (now - _cachedAt < PlaybackContract.MinPollIntervalMs || !AutoFitRead.IsCompleted))
            return _cached;
        var engine = _engine;
        bool live = engine != null && _entry != 0 &&
            (_status == PlaybackStateDto.Ready || _status == PlaybackStateDto.Ended);
        double? position = null, duration = null;
        bool paused = true;
        if (live)
        {
            _status = engine!.Get("eof-reached") == "yes" ? PlaybackStateDto.Ended : PlaybackStateDto.Ready;
            if(_status==PlaybackStateDto.Ended)MarkNativeBoundary(engine);
            paused = engine.Get("pause") != "no";
            if (ReadDouble(engine, "time-pos") is { } p) position = Math.Max(0, p);
            if (EffectiveDuration(engine) is { } d && d > 0) duration = d;
        }
        double volume = engine != null ? Math.Clamp(ReadDouble(engine, "volume") ?? 0, 0, PlaybackContract.MaxVolume) : 0;
        bool muted = engine?.Get("mute") == "yes";
        var state = new PlaybackStateDto(_activeId!, _status, paused, position, duration, volume, muted,
            _status == PlaybackStateDto.Failed ? _error : null);
        _cached = state;
        _cachedAt = now;
        _cachedGeneration = _generation;
        return state;
    }

    private static double? ReadDouble(IPlaybackEngine engine, string name) =>
        double.TryParse(engine.Get(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v : null;

    private static string Format(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private void RequireActive(string id)
    {
        ThrowIfClosed();
        if (_activeId == null || !string.Equals(id, _activeId, StringComparison.Ordinal))
            throw new BridgeException(BridgeError.NotFound());
    }

    private void ThrowIfClosed()
    {
        if (_disposed) throw new BridgeException(BridgeError.Closed());
    }
}
