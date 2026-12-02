using QuickClip.Recording;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class RecordingPreviewTests
{
    [Fact]
    public void Native_tap_lifecycle_and_aspect_geometry_are_bounded_without_capture()
    {
        Assert.True(CaptureEngine.IsAvailable);
        CaptureEngine.Initialize();
        Assert.Equal(1, CaptureEngine.TestRecordingPreview());
        Assert.Equal(RecordingPreviewStatus.Ended, CaptureEngine.OpenRecordingPreview(1));
        Assert.Equal(RecordingPreviewStatus.Ended,
            CaptureEngine.ReadRecordingPreview(1, new byte[CaptureEngine.RecordingPreviewCapacity]).Status);
    }

    [Fact]
    public void Controller_is_lazy_dismisses_even_pinned_reuses_lease_and_never_reads_when_closed()
    {
        var lease = new RecordingPreviewLease(Guid.NewGuid(), 1);
        int opens = 0, reads = 0, dismisses = 0, releases = 0;
        using var controller = new RecordingPreviewController(
            previous => { Assert.Equal(opens++ == 0 ? null : lease, previous); return new(RecordingPreviewStatus.Waiting, lease); },
            (current, bytes) => { Assert.Equal(lease, current); reads++; bytes[0] = 42; return new(RecordingPreviewStatus.Live,320,134,3440,1440); },
            current => { Assert.Equal(lease,current); dismisses++; },
            current => { Assert.Equal(lease,current); releases++; });
        var buffer = new byte[CaptureEngine.RecordingPreviewCapacity];
        Assert.Equal(RecordingPreviewStatus.Ended, controller.Read(buffer).Status);
        Assert.Equal(0, opens); Assert.Equal(0, reads);
        Assert.Equal(RecordingPreviewStatus.Waiting,controller.Open());
        controller.Pin(true);
        Assert.True(controller.Pinned);
        var frame = controller.Read(buffer);
        Assert.Equal(3440d/1440,frame.Aspect);
        Assert.Equal(42,buffer[0]);
        controller.Dismiss();
        Assert.False(controller.Visible); Assert.False(controller.Pinned);
        Assert.Equal(1,dismisses);
        Assert.Equal(RecordingPreviewStatus.Ended,controller.Read(buffer).Status);
        Assert.Equal(0,buffer[0]); Assert.Equal(1,reads);
        Assert.Equal(RecordingPreviewStatus.Waiting,controller.Open());
        Assert.Equal(2,opens);
        controller.Dispose();
        Assert.Equal(1,releases);
        Assert.Equal(RecordingPreviewStatus.Ended,controller.Open());
    }

    [Fact]
    public void Pinned_preview_survives_in_app_input_but_not_privacy_loss()
    {
        var first = new RecordingPreviewLease(Guid.NewGuid(), 1);
        var second = new RecordingPreviewLease(Guid.NewGuid(), 2);
        int opens = 0, dismisses = 0;
        var releases = new List<RecordingPreviewLease>();
        using var controller = new RecordingPreviewController(
            previous =>
            {
                Assert.Null(previous);
                return new(RecordingPreviewStatus.Waiting, ++opens == 1 ? first : second);
            },
            (_, bytes) => { bytes[0] = 42; return new(RecordingPreviewStatus.Live, 320, 180, 1920, 1080); },
            _ => dismisses++, releases.Add);
        var buffer = new byte[CaptureEngine.RecordingPreviewCapacity];
        controller.Open();
        controller.Pin(true);
        Assert.False(controller.DismissForInAppInteraction());
        Assert.True(controller.Visible);
        Assert.True(controller.Pinned);
        Assert.Equal(RecordingPreviewStatus.Live, controller.Read(buffer).Status);
        Assert.Equal(0, dismisses);
        Assert.Empty(releases);
        controller.Invalidate();
        Assert.False(controller.Visible);
        Assert.False(controller.Pinned);
        Assert.Equal(new[] { first }, releases);
        Assert.Equal(RecordingPreviewStatus.Ended, controller.Read(buffer).Status);
        Assert.Equal(0, buffer[0]);
        controller.Invalidate();
        Assert.Single(releases);
        controller.Open();
        Assert.True(controller.DismissForInAppInteraction());
        Assert.Equal(1, dismisses);
        controller.Invalidate(); // release even when hidden in grace
        Assert.Equal(new[] { first, second }, releases);
    }

    [Theory]
    [InlineData((int)RecordingPreviewStatus.Ended)]
    [InlineData((int)RecordingPreviewStatus.Unsupported)]
    public void Lost_or_unsupported_source_discards_pixels_and_requires_explicit_open(int statusCode)
    {
        var status = (RecordingPreviewStatus)statusCode;
        var lease = new RecordingPreviewLease(Guid.NewGuid(), 2);
        int opens = 0, reads = 0, releases = 0;
        using var controller = new RecordingPreviewController(
            _ => { opens++; return new(RecordingPreviewStatus.Waiting,lease); },
            (_, pixels) => { reads++; pixels[0]=123; return new(status); },
            _ => throw new InvalidOperationException(), _ => releases++);
        controller.Open();
        controller.Pin(true);
        var buffer = new byte[CaptureEngine.RecordingPreviewCapacity];
        Assert.Equal(status, controller.Read(buffer).Status);
        Assert.Equal(0,buffer[0]);
        Assert.False(controller.Visible); Assert.False(controller.Pinned);
        Assert.Equal(1,releases);
        Assert.Equal(RecordingPreviewStatus.Ended, controller.Read(buffer).Status);
        Assert.Equal(1,reads); Assert.Equal(1,opens);
    }

    [Fact]
    public void Contended_admission_never_starts_polling_and_busy_read_cannot_expose_stale_pixels()
    {
        var lease = new RecordingPreviewLease(Guid.NewGuid(), 3);
        int opens=0, reads=0;
        using var controller = new RecordingPreviewController(
            _ => ++opens == 1 ? new(RecordingPreviewStatus.Busy) : new(RecordingPreviewStatus.Waiting,lease),
            (_, pixels) => { reads++; pixels[0]=123; return new(RecordingPreviewStatus.Busy); },
            _ => {}, _ => {});
        var buffer=new byte[CaptureEngine.RecordingPreviewCapacity];
        Assert.Equal(RecordingPreviewStatus.Busy,controller.Open());
        Assert.False(controller.Visible);
        Assert.Equal(RecordingPreviewStatus.Ended,controller.Read(buffer).Status);
        Assert.Equal(0,reads);
        Assert.Equal(RecordingPreviewStatus.Waiting,controller.Open());
        Assert.Equal(RecordingPreviewStatus.Busy,controller.Read(buffer).Status);
        Assert.Equal(0,buffer[0]); Assert.True(controller.Visible);
    }
}
