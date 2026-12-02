namespace QuickClip.Recording;

internal sealed record RecordingCameraChoice(string? Id, string Label, bool Available);
internal sealed record RecordingCameraCapabilities(CameraOptions Saved,
    IReadOnlyList<RecordingCameraChoice> Choices, bool Probed, CameraStatus Status, string? Message)
{
    internal static bool ValidDevice(CaptureEngine.CameraDevice d) =>
        !string.IsNullOrWhiteSpace(d.Id) && !d.Id.Contains('\0') &&
        !string.IsNullOrWhiteSpace(d.Name) && !d.Name.Contains('\0');

    internal static RecordingCameraCapabilities Create(CameraOptions saved,
        IReadOnlyList<CaptureEngine.CameraDevice>? devices, CameraStatus status)
    {
        var rows = new List<RecordingCameraChoice> { new(null, "Choose a camera", true) };
        var names = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var d in (devices ?? []).Where(ValidDevice).GroupBy(d => d.Id, StringComparer.Ordinal)
            .Where(g => g.Select(d => d.Name).Distinct(StringComparer.Ordinal).Count() == 1).Select(g => g.First()))
        {
            int count = names.GetValueOrDefault(d.Name) + 1;
            names[d.Name] = count;
            rows.Add(new(d.Id, count == 1 ? d.Name : $"{d.Name} ({count})", true));
        }
        if (!string.IsNullOrEmpty(saved.DeviceId) && rows.All(x => x.Id != saved.DeviceId))
        {
            rows.Add(new(saved.DeviceId, saved.DeviceName ?? "Selected camera", false));
            if (devices != null && status == CameraStatus.Waiting) status = CameraStatus.Unavailable;
        }
        return new(saved, rows.AsReadOnly(), devices != null, status,
            devices == null ? "Camera inventory is unavailable or has not been checked." : null);
    }
}

internal sealed partial class Recorder
{
    private static IReadOnlyList<CaptureEngine.CameraDevice>? EnumerateCameraSettingsDevices()
    {
        try { return CaptureEngine.IsAvailable ? CaptureEngine.ListCameras() : null; }
        catch (Exception ex) when (PreviewUnavailable(ex)) { return null; }
    }

    internal Task<RecordingCameraCapabilities> ReadCameraCapabilitiesAsync() => Task.Run(() =>
    {
        if (!AppProfile.IsPersonal || AppSettings.SaveDisabled)
            return RecordingCameraCapabilities.Create(AppSettings.Current.Camera, null,
                AppSettings.Current.Camera.PreferenceStatus);
        var devices = EnumerateCameraSettingsDevices();
        var status = ReadCamera().Status;
        lock (_cameraConsent)
        {
            var result = RecordingCameraCapabilities.Create(AppSettings.Current.Camera, devices, status);
            return _cameraRevocationPending ? result with
            {
                Message = "Camera authorization is suspended. Save Hide or Off before showing it again."
            } : result;
        }
    });

    internal Task<RecordingPreferenceResult> SetCameraPreferencesAsync(CameraOptions expected,
        CameraOptions requested) => Task.Run(() =>
    {
        if (!AppProfile.IsPersonal || AppSettings.SaveDisabled)
            return RecordingPreferenceResult.Rejected("Camera settings are not admitted.");
        // Do not take the recorder gate or enumerate devices before revoking
        // an already-authorized camera. Hide/disable must not wait for hardware.
        var devices = CameraNeedsInventory(expected, requested) ? EnumerateCameraSettingsDevices() : null;
        RecordingPreferenceResult result;
        lock (_cameraConsent)
        {
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled)
                return RecordingPreferenceResult.Rejected("Camera settings are not admitted.");
            var settings = AppSettings.Current;
            result = ChangeCameraPreferences(settings, expected, requested, devices,
                next => SaveCamera(next), _cameraRevocationPending);
        }
        StateChanged?.Invoke(State);
        return result;
    });

    internal static bool CameraNeedsInventory(CameraOptions before, CameraOptions next) =>
        (!string.IsNullOrEmpty(next.DeviceId) && next.DeviceId != before.DeviceId) ||
        (next.PreferenceStatus == CameraStatus.Waiting && before.PreferenceStatus != CameraStatus.Waiting);

    internal static RecordingPreferenceResult ChangeCameraPreferences(AppSettings settings, CameraOptions expected,
        CameraOptions requested, IReadOnlyList<CaptureEngine.CameraDevice>? devices,
        Func<CameraOptions, bool> save, bool revocationPending = false)
    {
        var before = settings.Camera;
        if (before != expected) return RecordingPreferenceResult.Rejected("Camera settings changed; refresh before applying.");
        if (requested != requested.Normalized() ||
            requested.DeviceId is { } id && (string.IsNullOrWhiteSpace(id) || id.Contains('\0')) ||
            requested.DeviceName?.Contains('\0') == true)
            return RecordingPreferenceResult.Rejected("Choose a valid exact camera and layout.");
        if (revocationPending && requested.PreferenceStatus == CameraStatus.Waiting)
            return RecordingPreferenceResult.Rejected("Camera authorization is suspended. Save Hide or Off before showing it again.");
        if (requested == before && !revocationPending) return RecordingPreferenceResult.Success;
        if (CameraNeedsInventory(before, requested))
        {
            if (devices == null)
                return RecordingPreferenceResult.Rejected("Camera inventory could not be verified.");
            var matching = devices.Where(d => RecordingCameraCapabilities.ValidDevice(d) && d.Id == requested.DeviceId).ToArray();
            if (matching.Length == 0 || matching.Select(d => d.Name).Distinct(StringComparer.Ordinal).Count() != 1)
                return RecordingPreferenceResult.Rejected("Selected camera is disconnected or ambiguous.");
            requested = requested with { DeviceName = matching[0].Name };
        }
        else if (requested.DeviceId == before.DeviceId)
            requested = requested with { DeviceName = before.DeviceName };
        if (requested.DeviceId == null) requested = requested with { DeviceName = null };
        return save(requested) ? RecordingPreferenceResult.Success :
            RecordingPreferenceResult.Rejected("Could not apply camera settings. Previous preference retained; camera may remain suspended for safety.");
    }
}
