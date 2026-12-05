namespace QuickClip.Recording;

internal sealed partial class Recorder
{
    private readonly object _cameraConsent = new();
    private CameraOptions? _appliedCamera;
    private bool _cameraConfigured;
    private bool _cameraRevocationPending;
    private int _cameraUpdateQueued;
    private long _settingsCameraSequence, _settingsCameraToken;
    private CameraOptions? _settingsCameraConsent;
    private bool _settingsCameraOpened, _settingsCameraBorrowed;

    internal bool SaveCamera(CameraOptions options) => SaveCamera(options, RevokeCamera);

    internal bool SaveCamera(CameraOptions options, Func<bool> revoke)
    {
        bool saved;
        lock (_cameraConsent)
        {
            var settings = AppSettings.Current;
            var previous = settings.Camera;
            if (!previous.SameConsent(options)) EndSettingsCameraLocked();
            // A failed privacy fence is not an implicit invitation to resume.
            // Legacy controls/hotkeys also require a committed Hide/Off first.
            if (_cameraRevocationPending && options.PreferenceStatus == CameraStatus.Waiting) return false;
            bool revoking = previous.PreferenceStatus == CameraStatus.Waiting &&
                (options.PreferenceStatus != CameraStatus.Waiting || previous.DeviceId != options.DeviceId);
            // Serialize with ApplyCamera without waiting for the recorder gate.
            // Keep admission closed if either native acknowledgement or persistence fails.
            if (revoking) _cameraRevocationPending = true;
            bool needsFence = revoking || (_cameraRevocationPending && options.PreferenceStatus != CameraStatus.Waiting);
            bool acknowledged = !needsFence || revoke();
            if (needsFence)
            {
                _cameraConfigured = false;
                if (acknowledged) _appliedCamera = null;
            }
            saved = acknowledged && settings.TrySave(camera: options);
            if (needsFence && saved) _cameraRevocationPending = false;
        }
        UpdateCamera();
        return saved;
    }

    private static bool RevokeCamera()
    {
        try { return CaptureEngine.ConfigureCamera(null, false, false, default) == CaptureEngine.CameraConfiguration.Applied; }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException)
        {
            // An engine without camera exports cannot submit PiP.
            return true;
        }
    }

    internal void UpdateCamera()
    {
        if (Interlocked.Exchange(ref _cameraUpdateQueued, 1) != 0) return;
        _ = Task.Run(() =>
        {
            lock (_gate)
            {
                Interlocked.Exchange(ref _cameraUpdateQueued, 0);
                ApplyCamera();
            }
        });
    }

    // Called under the recorder gate after the existing source authorization.
    // No camera operation starts, switches or restarts a recording graph.
    private void ApplyCamera()
    {
        lock (_cameraConsent)
        {
            var settings = AppSettings.Current;
            var options = settings.Camera;
            var requested = !_cameraRevocationPending &&
                options.MayOpen(AppProfile.IsPersonal, settings.RecordingEnabled, CameraGraphAuthorized(settings))
                ? options : null;
            if (requested == _appliedCamera) return;
            try
            {
                var result = requested == null
                    ? CaptureEngine.ConfigureCamera(null, false, false, default)
                    : CaptureEngine.ConfigureCamera(requested.DeviceId, true, true, requested.Layout);
                if (result == CaptureEngine.CameraConfiguration.Busy ||
                    (requested == null && result != CaptureEngine.CameraConfiguration.Applied)) return;
                _cameraConfigured = requested != null && result == CaptureEngine.CameraConfiguration.Applied;
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException)
            {
                _cameraConfigured = false;
            }
            _appliedCamera = requested;
        }
    }

    internal CaptureEngine.CameraPreview ReadCamera(byte[]? pixels = null, int[]? info = null)
    {
        var status = AppSettings.Current.Camera.PreferenceStatus;
        if (status != CameraStatus.Waiting) return new(status);
        if (!Monitor.TryEnter(_gate)) return new(CameraStatus.Waiting);
        try
        {
            if (!Monitor.TryEnter(_cameraConsent)) return new(CameraStatus.Waiting);
            try
            {
                var settings = AppSettings.Current;
                status = settings.Camera.PreferenceStatus;
                if (status != CameraStatus.Waiting) return new(status);
                if (_cameraRevocationPending) return new(CameraStatus.Waiting);
                if (!CameraGraphAuthorized(settings))
                    return new(CameraStatus.Waiting, AwaitingRecording: true);
                if (_appliedCamera?.DeviceId != settings.Camera.DeviceId)
                    return new(CameraStatus.Waiting);
                if (!_cameraConfigured) return new(CameraStatus.Unsupported);
                var preview = CaptureEngine.ReadCameraPreview(pixels, info);
                return preview.Status == CameraStatus.Off ? new(CameraStatus.Waiting) : preview;
            }
            finally { Monitor.Exit(_cameraConsent); }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException)
        {
            return new(CameraStatus.Unsupported);
        }
        finally { Monitor.Exit(_gate); }
    }

    // Explicit Settings consent is ephemeral and never changes recording admission.
    internal long BeginSettingsCamera(CameraOptions expected)
    {
        lock (_cameraConsent)
        {
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled || _cameraRevocationPending ||
                expected != AppSettings.Current.Camera || !expected.CanPreview) return 0;
            EndSettingsCameraLocked();
            _settingsCameraConsent = expected;
            return _settingsCameraToken = ++_settingsCameraSequence;
        }
    }

    internal void EndSettingsCamera(long token)
    {
        lock (_cameraConsent)
            if (token != 0 && token == _settingsCameraToken) EndSettingsCameraLocked();
    }

    private void EndSettingsCameraLocked()
    {
        long token = _settingsCameraToken;
        _settingsCameraToken = 0;
        _settingsCameraConsent = null;
        _settingsCameraBorrowed = false;
        if (!_settingsCameraOpened) return;
        _settingsCameraOpened = false;
        try { CaptureEngine.EndSettingsCamera(token); }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException) { }
    }

    internal CaptureEngine.CameraPreview ReadSettingsCamera(long token, byte[] pixels, int[] info)
    {
        if (!Monitor.TryEnter(_gate)) return new(CameraStatus.Waiting);
        try
        {
            if (!Monitor.TryEnter(_cameraConsent)) return new(CameraStatus.Waiting);
            try
            {
                var settings = AppSettings.Current;
                var options = settings.Camera;
                if (token == 0 || token != _settingsCameraToken) return new(CameraStatus.Off);
                if (!AppProfile.IsPersonal || AppSettings.SaveDisabled || _cameraRevocationPending ||
                    _ownedFixture != null || _settingsCameraConsent == null || !_settingsCameraConsent.SameConsent(options))
                {
                    EndSettingsCameraLocked();
                    return new(CameraStatus.Off);
                }
                if (IsRunning)
                {
                    // Do not open a competing camera while a graph exists.
                    // Only borrow the graph's independently authorized selection.
                    _settingsCameraBorrowed = true;
                    if (!CameraGraphAuthorized(settings) || options.PreferenceStatus != CameraStatus.Waiting)
                        return new(CameraStatus.Unsupported);
                    return ReadCamera(pixels, info);
                }
                if (_settingsCameraBorrowed) return new(CameraStatus.Off);
                if (!_settingsCameraOpened)
                {
                    var result = CaptureEngine.BeginSettingsCamera(token, options.DeviceId!);
                    if (result == CaptureEngine.CameraConfiguration.Busy) return new(CameraStatus.Waiting);
                    if (result != CaptureEngine.CameraConfiguration.Applied) return new(CameraStatus.Unsupported);
                    _settingsCameraOpened = true;
                }
                return CaptureEngine.ReadSettingsCamera(token, pixels, info);
            }
            finally { Monitor.Exit(_cameraConsent); }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException)
        { return new(CameraStatus.Unsupported); }
        finally { Monitor.Exit(_gate); }
    }

    private bool CameraGraphAuthorized(AppSettings settings) => _ownedFixture == null && settings.RecordingEnabled && IsRunning && (_discordActive
        ? MaySaveDiscord(settings, _discordEvidence.SaveGrant)
        : MaySaveActiveDisplay(settings) && !CaptureEngine.VideoSourceLost());
}
