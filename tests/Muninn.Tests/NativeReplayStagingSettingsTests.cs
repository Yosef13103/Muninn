using Muninn.Library;
using Muninn.NativeUi;

namespace Muninn.Tests;

public class NativeReplayStagingSettingsTests
{
    [Theory]
    [InlineData("ssd", "hdd", RecordingDestinationMedia.BackingMedia.Ssd, null)]
    [InlineData("same", "SAME", RecordingDestinationMedia.BackingMedia.Ssd, "different volume")]
    [InlineData("ssd", "hdd", RecordingDestinationMedia.BackingMedia.Unknown, "verified as an SSD")]
    [InlineData("disk1", "disk2", RecordingDestinationMedia.BackingMedia.Hdd, "verified as an SSD")]
    [InlineData(null, "hdd", RecordingDestinationMedia.BackingMedia.Unknown, "verify both drives")]
    [InlineData("ssd", null, RecordingDestinationMedia.BackingMedia.Ssd, "verify both drives")]
    public void Verify_separate_ssd_gate(string? source, string? target, object media, string? error)
    {
        var result = NativeSettingsView.ReplayStagingVolumeProblem(source, target, (RecordingDestinationMedia.BackingMedia)media);
        if (error == null) Assert.Null(result);
        else Assert.Contains(error, result);
    }

    [Theory]
    [InlineData(@"F:\staging", true)]
    [InlineData(@"E:\Clips\staging", false)]
    [InlineData(@"E:\", false)]
    [InlineData(@"E:\Clips", false)]
    [InlineData(@"E:\Clips-other", true)]
    [InlineData(@"F:\Imports\stage", false)]
    public void Staging_folder_must_not_overlap_any_library(string candidate, bool accepted) =>
        Assert.Equal(accepted, ReplayStagingRuntime.OutsideLibraries(candidate, [@"E:\Clips", @"F:\Imports"]));
}
