using System.Diagnostics;
using System.Globalization;
using Muninn.Mpv;

namespace Muninn.Web;

/// <summary>Optional engine capability: the current decoded frame, for playback auto-fit sampling only.</summary>
internal interface IPlaybackLumaSource
{
    /// <summary>Runs background sampler work while the engine is alive; disposal waits for it, later calls return null.</summary>
    T? WhileAlive<T>(Func<T?> body) where T : struct;
    /// <summary>Borrowed view of the current decoded frame, valid only inside <paramref name="use"/>.</summary>
    T? WithVideoFrame<T>(Func<AutoCropFrame, T?> use, bool watch) where T : struct;
}

/// <summary>
/// Reversible, playback-only auto-fit: when verified baked-in bars would otherwise waste viewport area, the
/// existing mpv view zoom/pan is driven so the picture fills the real viewport. Decoded media, vf crops,
/// committed edit crops, export and recording are never touched. Manual zoom/pan always wins; a user reset
/// while auto-fit is active shows the original frame for the rest of the clip.
/// </summary>
internal sealed partial class PlaybackController
{
    internal const int AutoFitFastMs = 450;   // while cropped: bounds how long newly revealed picture can stay hidden
    internal const int AutoFitIdleMs = 900;

    private readonly object _autoGate = new();
    private readonly AutoCropTracker _autoTracker = new();
    private readonly Stopwatch _autoClock = Stopwatch.StartNew();
    private System.Threading.Timer? _autoTimer;
    private bool _sampleOpeningPause;
    private bool _openingSuperseded;

    // Claim either Play or the initial read under the same lock. A click can
    // arrive after the worker has observed pause, before it asks mpv for pixels.
    internal Task PrepareWatchPlay(bool largeVideo = false)
    {
        lock (_autoGate)
        {
            if (!_openingSuperseded && largeVideo && _engine is MpvPlaybackEngine engine)
            {
                // The first property read can wait for 4K presentation even after
                // the screenshot returns. Let the renderer catch up off the UI
                // thread. Command still checks the live EOF and scope on Play.
                var pending = _autoRead;
                Volatile.Write(ref _autoRead, Task.Run(async () =>
                {
                    await pending.ConfigureAwait(false);
                    try { engine.WhileAlive<bool>(() => engine.Get("eof-reached") == "yes"); }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        Log.Failure(DiagnosticCategory.Editor, "Watch renderer check failed", ex);
                    }
                }));
            }
            _openingSuperseded = true;
            return _autoRead;
        }
    }

    private bool _autoWanted, _autoSuppressed;
    private volatile bool _autoPreserveOverlays;
    /// <summary>While mpv produces a sample frame, engine reads from the UI thread would wait behind it.</summary>
    private Task _autoRead = Task.CompletedTask;
    internal Task AutoFitRead => Volatile.Read(ref _autoRead);
    private int _autoGeneration;
    private VideoPreviewZoom.Transform? _auto;
    /// <summary>Display aspect the host should give the video slot while auto-fit shapes it; kept through a manual zoom started from it.</summary>
    private double? _autoAspect;
    private double _autoAreaW, _autoAreaH;
    private (int W, int H, double Par)? _autoSource;
    private long _autoSamples, _autoCaptureTicks, _autoAnalyzeTicks, _autoCaptureMax;
    private double _autoCaptureEmaMs, _autoLastPos = double.NaN;
    private int _autoSamePos;
    private (int Generation, double Position, (int W, int H, double Par) Source)? _settledSample;
    private int _autoFullFrames;

    /// <summary>Raised on the UI thread when auto-fit engages, releases or changes.</summary>
    internal event Action? AutoFitChanged;

    internal readonly record struct AutoFitInfo(bool Enabled, bool Active, bool Suppressed, int Percent);
    internal AutoFitInfo AutoFit => new(_autoWanted, _auto != null, _autoSuppressed,
        _auto is { } a ? VideoPreviewZoom.Percent(a.Zoom) : 100);
    /// <summary>Sampling cost since the controller was created: count, mean capture ms, max capture ms, mean analyze ms.</summary>
    internal (long Samples, double CaptureMs, double CaptureMaxMs, double AnalyzeMs) AutoFitCost
    {
        get
        {
            long n = Math.Max(1, Interlocked.Read(ref _autoSamples)), f = Stopwatch.Frequency / 1000;
            return (Interlocked.Read(ref _autoSamples), Interlocked.Read(ref _autoCaptureTicks) / (double)f / n,
                Interlocked.Read(ref _autoCaptureMax) / (double)f, Interlocked.Read(ref _autoAnalyzeTicks) / (double)f / n);
        }
    }
    /// <summary>
    /// Slot shape for the host: the fitted picture's display aspect while auto-fit is engaged (and through a manual
    /// zoom started from it), otherwise null for the source aspect. A host that sizes the slot to the source would
    /// otherwise leave auto-fit no room to gain anything.
    /// </summary>
    internal double? AutoFitAspect => _autoAspect;
    /// <summary>Area the host could give the video slot (any unit; only its shape matters). UI thread.</summary>
    internal void SetAutoFitArea(double width, double height)
    {
        if (!(width > 0 && height > 0)) width = height = 0;
        if (width == _autoAreaW && height == _autoAreaH) return;
        _autoAreaW = width; _autoAreaH = height;
        AutoFitReapply();
    }
    internal AutoCropRect? AutoFitConfirmed { get { lock (_autoGate) return _autoTracker.Confirmed; } }

    /// <summary>Host decision (setting on, Watch not Edit). UI thread. Turning it off releases the view immediately.</summary>
    /// <param name="preserveOverlays">Keep overlay pixels in a matte visible (crop around them or not at all); off, sparse overlays in verified bars are ignored.</param>
    internal void SetAutoFit(bool on, bool preserveOverlays = false)
    {
        if (_autoPreserveOverlays != preserveOverlays)
        {
            // Takes effect at the next sample (widening is immediate, narrowing re-confirms), also on a paused frame.
            _autoPreserveOverlays = preserveOverlays;
            Interlocked.Increment(ref _autoGeneration);
            _autoSamePos = 0;
            lock (_autoGate) _autoFullFrames = 0;
            if (_autoWanted && on) ScheduleAutoFit(AutoFitFastMs);
        }
        if (_autoWanted == on) return;
        _autoWanted = on;
        if (on) { _autoSuppressed = false; _autoSamePos = 0; _autoLastPos = double.NaN; ScheduleAutoFit(AutoFitIdleMs); return; }
        StopAutoFitTimer();
        Interlocked.Increment(ref _autoGeneration);
        lock (_autoGate) { _autoTracker.Reset(); _autoFullFrames = 0; }
        _autoSource = null;
        ReleaseAuto();
    }

    // GPU-next's first 10-bit readback can stall presentation for several frames.
    // Let Ready and any cursor restoration finish before using the opening pause.
    private void ScheduleOpeningAutoFit()
    {
        if (!_autoWanted || _status != PlaybackStateDto.Ready || _engine is not { } engine) return;
        long generation = _generation, entry = _entry;
        _post(() =>
        {
            if (_disposed || generation != _generation || entry != _entry || engine != _engine ||
                !_autoWanted || _openingSuperseded || !_surface.Visible || _status != PlaybackStateDto.Ready || !AutoFitRead.IsCompleted) return;
            if (engine.Get("hwdec-current") == "d3d11va" && engine.Get("video-params/hw-pixelformat") == "p010" &&
                SourceInfo(engine) is { W: >= 3840, H: >= 2160 } && engine.Get("seeking") == "no" && engine.Get("pause") == "yes")
                ScheduleAutoFit(1, opening: true);
        });
    }

    private void ScheduleAutoFit(int ms, bool opening = false)
    {
        lock (_autoGate)
        {
            if (!_autoWanted || _disposed) return;
            _sampleOpeningPause = opening;
            if (opening) _openingSuperseded = false;
            (_autoTimer ??= new System.Threading.Timer(AutoFitTick)).Change(ms, Timeout.Infinite);
        }
    }

    private void StopAutoFitTimer()
    {
        lock (_autoGate) { _autoTimer?.Dispose(); _autoTimer = null; }
    }

    private void AutoFitTick(object? _)
    {
        bool opening;
        lock (_autoGate) opening = _sampleOpeningPause;
        try { AutoFitSampleOnce(opening); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Failure(DiagnosticCategory.Editor, "Playback auto-fit sample failed", ex);
        }
        finally
        {
            lock (_autoGate)
            {
                // Slow only expensive readbacks after repeated full frames. The first
                // hint of bars resumes confirmation at the ordinary cadence.
                int interval = AutoFitIdleMs;
                if (_autoTracker.Confirmed != null) interval = AutoFitFastMs;
                else if (_autoFullFrames >= AutoCropTracker.Needed && _autoCaptureEmaMs > 1000.0 / 60)
                    interval = 2 * AutoFitIdleMs;
                // Cadence follows measured readback cost (about a tenth of one core at most): 4K frames sample slower than 720p.
                ScheduleAutoFit((int)Math.Clamp(Math.Max(interval, 10 * _autoCaptureEmaMs), AutoFitFastMs, 1800));
            }
        }
    }

    /// <summary>One bounded sample: capture, analyse off the UI thread, then post the observation. Also driven directly by tests.</summary>
    internal void AutoFitSampleOnce(bool opening = false)
    {
        int generation = Volatile.Read(ref _autoGeneration);
        if (!_autoWanted || _disposed || !_surface.Visible) return;
        var engine = _engine;
        long entry = _entry;
        if (engine is not IPlaybackLumaSource source || entry == 0 || !ViewportReady || _previewCrop != null || _autoSuppressed) return;
        bool preserve = _autoPreserveOverlays;
        // The engine may be detached and disposed on another thread meanwhile: all engine work runs inside its alive gate.
        if (source.WhileAlive(() => generation == Volatile.Read(ref _autoGeneration) && _surface.Visible
            ? AutoFitSample(engine, source, preserve, opening: opening) : null) is not { } sample) return;
        lock (_autoGate)
        {
            if (generation != _autoGeneration) return;
            _autoFullFrames = sample.Observation is { Kind: AutoCropKind.NoBars, Revealed: false }
                ? Math.Min(AutoCropTracker.Needed, _autoFullFrames + 1) : 0;
        }
        double now = _autoClock.Elapsed.TotalSeconds;
        _post(() =>
        {
            // A captured frame may still be waiting on the dispatcher after a seek or policy change.
            if (_disposed || !_autoWanted || !_surface.Visible || engine != _engine || entry != _entry || generation != _autoGeneration) return;
            lock (_autoGate)
            {
                _autoTracker.Observe(sample.Observation, now);
                // Only cache a decision accepted by the dispatcher. A held crop during
                // a fade or an ambiguous frame must still reach its release timeout.
                bool settled = !sample.Observation.Revealed && (sample.Observation.Kind switch
                {
                    AutoCropKind.Bars => _autoTracker.Confirmed == sample.Observation.Active,
                    AutoCropKind.NoBars => _autoTracker.Confirmed == null && _autoFullFrames >= AutoCropTracker.Needed,
                    _ => false
                });
                _settledSample = settled ? (generation, sample.Time, sample.Source) : null;
            }
            _autoSource = sample.Source;
            AutoFitReapply();
        });
    }

    internal async Task<(AutoCropObservation Observation, double Time)?> SampleEditorCropAsync(
        int width, int height, bool preserve, CancellationToken token)
    {
        if (!ViewportReady || _autoWanted || _previewCrop != null || _engine is not IPlaybackLumaSource source) return null;
        var engine = _engine;
        var entry = _entry;
        var sample = await Task.Run(() => source.WhileAlive(() =>
            AutoFitSample(engine, source, preserve, editor: true)), token);
        if (_disposed || _autoWanted || _engine != engine || entry != _entry || sample is not { } frame ||
            frame.Source.W != width || frame.Source.H != height || Math.Abs(frame.Source.Par - 1) > .001 ||
            !double.IsFinite(frame.Time)) return null;
        return (frame.Observation, frame.Time);
    }

    private (AutoCropObservation Observation, (int W, int H, double Par) Source, double Time)? AutoFitSample(
        IPlaybackEngine engine, IPlaybackLumaSource source, bool preserve, bool editor = false, bool opening = false)
    {
        if (engine.Get("seeking") != "no" || SourceInfo(engine) is not { } si) return null;
        // A paused, unchanged picture cannot change the answer: stop re-reading it after a few confirming samples.
        double pos = double.TryParse(engine.Get("time-pos"), NumberStyles.Float, CultureInfo.InvariantCulture, out var p) ? p : double.NaN;
        bool paused = engine.Get("pause") == "yes";
        if ((editor && paused) || (opening && !paused)) return null;
        if (paused && pos == _autoLastPos) { if (++_autoSamePos > 6) return null; }
        else _autoSamePos = 0;
        _autoLastPos = pos;
        AutoCropRect? applied;
        TaskCompletionSource read;
        lock (_autoGate)
        {
            if (opening && _openingSuperseded) return null;
            if (paused && _autoSamePos >= AutoCropTracker.Needed &&
                _settledSample == (_autoGeneration, pos, si)) return null;
            applied = _autoTracker.Confirmed;
            read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _autoRead, read.Task);
        }
        long t0 = Stopwatch.GetTimestamp(), t1 = 0;
        AutoCropObservation? obs;
        try
        {
            obs = source.WithVideoFrame<AutoCropObservation>(frame =>
            {
                t1 = Stopwatch.GetTimestamp(); read.TrySetResult();
                if (frame.Width != si.W || frame.Height != si.H) return null;
                return editor ? AutoCropDetector.AnalyzePreview(frame, preserve) : AutoCropDetector.Analyze(frame, applied, preserve);
            }, watch: !editor);
        }
        finally { read.TrySetResult(); }
        long t2 = Stopwatch.GetTimestamp(), cap = (t1 == 0 ? t2 : t1) - t0;
        _autoCaptureEmaMs = _autoCaptureEmaMs == 0 ? cap * 1000.0 / Stopwatch.Frequency : .7 * _autoCaptureEmaMs + .3 * cap * 1000.0 / Stopwatch.Frequency;
        if (obs is not { } o) return null;
        Interlocked.Increment(ref _autoSamples);
        Interlocked.Add(ref _autoCaptureTicks, cap);
        Interlocked.Add(ref _autoAnalyzeTicks, t2 - t1);
        long seen;
        while (cap > (seen = Interlocked.Read(ref _autoCaptureMax)) && Interlocked.CompareExchange(ref _autoCaptureMax, cap, seen) != seen) { }
        return (o, si, pos);
    }

    private static (int W, int H, double Par)? SourceInfo(IPlaybackEngine engine)
    {
        static int Int(string? s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
        int w = Int(engine.Get("video-params/w")), h = Int(engine.Get("video-params/h"));
        int dw = Int(engine.Get("video-params/dw")), dh = Int(engine.Get("video-params/dh"));
        string? rotate = engine.Get("video-params/rotate");
        if (w < 64 || h < 64 || dw <= 0 || dh <= 0 || (Int(rotate) != 0 && rotate != null)) return null; // rotated: stay uncropped
        return (w, h, (double)dw / dh / ((double)w / h));
    }

    /// <summary>Recompute whether the confirmed bars are worth removing in the current viewport. UI thread.</summary>
    internal void AutoFitReapply()
    {
        if (!_autoWanted) return;
        VideoPreviewZoom.Transform? next = null;
        double? shape = null;
        if (_autoSource is { } s && ViewportReady && _previewCrop == null && !_autoSuppressed && _zoom == default &&
            _surface.Visible && _surface.Bounds is { } r && r.Width > 0 && r.Height > 0)
        {
            AutoCropRect? confirmed;
            lock (_autoGate) confirmed = _autoTracker.Confirmed;
            // Benefit is judged against the area the slot may take; the transform fits the slot as it is now.
            double aw = _autoAreaW > 0 ? _autoAreaW : r.Width, ah = _autoAreaW > 0 ? _autoAreaH : r.Height;
            if (confirmed is { } rect && AutoCropGeometry.Beneficial(s.W, s.H, s.Par, rect, aw, ah, _auto != null))
            {
                next = AutoCropGeometry.ViewTransform(s.W, s.H, s.Par, rect, r.Width, r.Height);
                shape = rect.W * s.Par / rect.H;
            }
        }
        if (_zoom != default) shape = _autoAspect; // a manual view keeps the slot it started in
        if (Nullable.Equals(next, _auto) && Nullable.Equals(shape, _autoAspect)) return;
        _auto = next; _autoAspect = shape;
        ApplyViewport();
        AutoFitChanged?.Invoke();
    }

    /// <summary>A seek or source discontinuity: the old crop proves nothing about the new picture. UI thread.</summary>
    private void AutoFitSeek()
    {
        if (!_autoWanted) return;
        Interlocked.Increment(ref _autoGeneration);
        bool had;
        _autoSamePos = 0; _autoLastPos = double.NaN;
        lock (_autoGate)
        {
            if (_autoFullFrames >= AutoCropTracker.Needed) ScheduleAutoFit(AutoFitIdleMs);
            _autoFullFrames = 0;
            had = _autoTracker.Seek();
        }
        if (had) AutoFitReapply();
    }

    /// <summary>New clip or teardown.</summary>
    private void AutoFitReset()
    {
        Interlocked.Increment(ref _autoGeneration);
        lock (_autoGate) { _autoTracker.Reset(); _autoFullFrames = 0; }
        _openingSuperseded = false; _autoSuppressed = false; _autoSource = null; _autoSamePos = 0; _autoLastPos = double.NaN;
        _auto = null; _autoAspect = null;
    }

    /// <summary>User reset (badge or Ctrl+0): from auto-fit it shows the original frame for this clip; from a manual view it returns to the automatic one.</summary>
    private void AutoFitUserReset()
    {
        if (_autoWanted && _zoom == default && _auto != null) { _autoSuppressed = true; ReleaseAuto(); }
        // From a manual view the caller's ResetViewport() returns to default and re-engages auto-fit.
    }

    private void ReleaseAuto()
    {
        if (_auto == null && _autoAspect == null) return;
        _auto = null; _autoAspect = null;
        ApplyViewport();
        AutoFitChanged?.Invoke();
    }

    /// <summary>Manual zoom/pan continues seamlessly from whatever view is on screen.</summary>
    private VideoPreviewZoom.Transform CurrentView => _zoom != default ? _zoom : _auto ?? default;
}
