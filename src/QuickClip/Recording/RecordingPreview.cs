using System.Runtime.InteropServices;

namespace QuickClip.Recording;

internal enum RecordingPreviewStatus { Busy = -1, Ended = 0, Waiting = 1, Live = 2, Unsupported = 3 }
internal readonly record struct RecordingPreviewLease(Guid Session, long Token);
internal readonly record struct RecordingPreviewFrame(RecordingPreviewStatus Status, int Width = 0, int Height = 0,
    int SourceWidth = 0, int SourceHeight = 0)
{
    // UI should use the exact source aspect (not the rounded thumbnail dimensions)
    // and Bgr32 pixels, ignoring the encoder texture's undefined alpha.
    internal double Aspect => SourceHeight > 0 ? (double)SourceWidth / SourceHeight : 0;
}
internal readonly record struct RecordingPreviewAdmission(RecordingPreviewStatus Status, RecordingPreviewLease? Lease = null);

/// <summary>V2.1 popover contract. All calls belong to its UI dispatcher.
/// No timer or frame retention while closed. Poll Read at most 10 Hz while
/// visible; clear the displayed image on every non-Live result and on Dismiss.
/// In-app pointer interactions may dismiss only an unpinned preview. Explicit
/// close uses Dismiss (grace); privacy loss, deactivation and shutdown must
/// invalidate the lease immediately, even if pinned.</summary>
internal sealed class RecordingPreviewController(
    Func<RecordingPreviewLease?, RecordingPreviewAdmission> open,
    Func<RecordingPreviewLease, byte[], RecordingPreviewFrame> read,
    Action<RecordingPreviewLease> dismiss,
    Action<RecordingPreviewLease> release) : IDisposable
{
    private RecordingPreviewLease? lease;
    private bool disposed;
    internal bool Visible { get; private set; }
    internal bool Pinned { get; private set; }

    internal RecordingPreviewStatus Open()
    {
        if (disposed) return RecordingPreviewStatus.Ended;
        var admission = open(lease);
        if (admission.Status is RecordingPreviewStatus.Waiting or RecordingPreviewStatus.Live && admission.Lease is not null)
        {
            lease = admission.Lease;
            Visible = true;
        }
        else
        {
            if (lease is { } previous) release(previous);
            lease = null;
            Visible = Pinned = false;
        }
        return admission.Status;
    }

    internal void Pin(bool pinned) => Pinned = Visible && pinned;

    internal RecordingPreviewFrame Read(byte[] pixels)
    {
        if (disposed || !Visible || lease is not { } current)
        {
            Array.Clear(pixels);
            return new(RecordingPreviewStatus.Ended);
        }
        var frame = read(current, pixels);
        if (frame.Status != RecordingPreviewStatus.Live) Array.Clear(pixels);
        if (frame.Status is RecordingPreviewStatus.Ended or RecordingPreviewStatus.Unsupported)
        {
            release(current);
            lease = null;
            Visible = Pinned = false;
        }
        return frame;
    }

    internal void Dismiss()
    {
        if (disposed || !Visible) return;
        Visible = Pinned = false;
        if (lease is { } current) dismiss(current);
    }

    // Called for ordinary input elsewhere within the admitted app. It must
    // not dismiss an explicitly pinned preview or touch its native lease.
    internal bool DismissForInAppInteraction()
    {
        if (!Visible || Pinned) return false;
        Dismiss();
        return true;
    }

    // Unlike an ordinary close, privacy/context loss cannot retain a grace
    // lease. This is reusable only after a new explicit admission.
    internal void Invalidate()
    {
        Visible = Pinned = false;
        var previous = lease;
        lease = null;
        if (previous is { } current) release(current);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Invalidate();
    }
}

internal static partial class CaptureEngine
{
    internal const int RecordingPreviewCapacity = 320 * 320 * 4;
    internal static RecordingPreviewStatus OpenRecordingPreview(long token) => (RecordingPreviewStatus)qc_open_recording_preview(token);
    internal static RecordingPreviewStatus DismissRecordingPreview(long token) => (RecordingPreviewStatus)qc_dismiss_recording_preview(token);
    internal static void ReleaseRecordingPreview(long token) => qc_release_recording_preview(token);
    internal static RecordingPreviewFrame ReadRecordingPreview(long token, byte[] pixels)
    {
        if (pixels.Length < RecordingPreviewCapacity) return new(RecordingPreviewStatus.Unsupported);
        int[] info = new int[4];
        var status = (RecordingPreviewStatus)qc_read_recording_preview(token, pixels, pixels.Length, info);
        if (status != RecordingPreviewStatus.Live) return new(status);
        var (width, height, sourceWidth, sourceHeight) = (info[0], info[1], info[2], info[3]);
        if (width is < 1 or > 320 || height is < 1 or > 320 || sourceWidth <= 0 || sourceHeight <= 0)
            return new(RecordingPreviewStatus.Unsupported);
        return new(status, width, height, sourceWidth, sourceHeight);
    }
    internal static int TestRecordingPreview() => qc_test_recording_preview();

    [DllImport(Dll)] private static extern int qc_open_recording_preview(long token);
    [DllImport(Dll)] private static extern int qc_dismiss_recording_preview(long token);
    [DllImport(Dll)] private static extern void qc_release_recording_preview(long token);
    [DllImport(Dll)] private static extern int qc_read_recording_preview(long token, [Out] byte[] pixels, int capacity, [Out] int[] info);
    [DllImport(Dll)] private static extern int qc_test_recording_preview();
}
