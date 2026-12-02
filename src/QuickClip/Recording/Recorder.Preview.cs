namespace QuickClip.Recording;

internal sealed partial class Recorder
{
    private static long _previewToken;
    // Preview cannot start capture or change any preferences. The actual graph
    // and its authorization are inspected under the existing recorder gate.
    internal RecordingPreviewController CreateRecordingPreview() => new(
        OpenRecordingPreview, ReadRecordingPreview, DismissRecordingPreview, ReleaseRecordingPreview);

    private bool PreviewAuthorized() => !AppSettings.SaveDisabled && AppProfile.IsPersonal &&
        CameraGraphAuthorized(AppSettings.Current) && _replaySession != Guid.Empty;

    private RecordingPreviewAdmission OpenRecordingPreview(RecordingPreviewLease? previous)
    {
        if (!Monitor.TryEnter(_gate)) return new(RecordingPreviewStatus.Busy);
        try
        {
            if (!PreviewAuthorized()) return new(RecordingPreviewStatus.Ended);
            if (previous is { } prior && prior.Session == _replaySession)
            {
                var reopened = CaptureEngine.OpenRecordingPreview(prior.Token);
                if (reopened != RecordingPreviewStatus.Ended) return new(reopened, prior);
            }
            var lease = new RecordingPreviewLease(_replaySession, Interlocked.Increment(ref _previewToken));
            var status = CaptureEngine.OpenRecordingPreview(lease.Token);
            return new(status, status == RecordingPreviewStatus.Waiting ? lease : null);
        }
        catch (Exception ex) when (PreviewUnavailable(ex)) { return new(RecordingPreviewStatus.Unsupported); }
        finally { Monitor.Exit(_gate); }
    }

    private RecordingPreviewFrame ReadRecordingPreview(RecordingPreviewLease lease, byte[] pixels)
    {
        if (!Monitor.TryEnter(_gate)) return new(RecordingPreviewStatus.Busy);
        try
        {
            if (lease.Session != _replaySession || !PreviewAuthorized())
            {
                ReleaseRecordingPreview(lease);
                return new(RecordingPreviewStatus.Ended);
            }
            return CaptureEngine.ReadRecordingPreview(lease.Token, pixels);
        }
        catch (Exception ex) when (PreviewUnavailable(ex)) { return new(RecordingPreviewStatus.Unsupported); }
        finally { Monitor.Exit(_gate); }
    }

    private static void DismissRecordingPreview(RecordingPreviewLease lease)
    {
        try { CaptureEngine.DismissRecordingPreview(lease.Token); }
        catch (Exception ex) when (PreviewUnavailable(ex)) { }
    }

    private static void ReleaseRecordingPreview(RecordingPreviewLease lease)
    {
        try { CaptureEngine.ReleaseRecordingPreview(lease.Token); }
        catch (Exception ex) when (PreviewUnavailable(ex)) { }
    }

    private static bool PreviewUnavailable(Exception ex) =>
        ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException;
}
