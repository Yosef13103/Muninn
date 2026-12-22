using System.Windows;
using System.Windows.Automation;
using Muninn.NativeUi;
namespace Muninn.Tests;

// The Record lane is part of the title bar. Where recording is not allowed (protected preview, no live recorder) it
// must not occupy space or take input, and it must never claim a state it has not been told about.
[Collection("WPF controls")]
public sealed class NativeRecordLaneTests
{
    [Fact]
    public Task Lane_is_built_with_stable_automation_and_stays_out_of_the_way_when_recording_is_not_allowed() =>
        NativeOverlayTests.Sta(() =>
        {
            Assert.False(NativeWindow.LiveRecorderAllowed);
            var window = new NativeWindow();
            var lane = window.RecordLaneForTest;
            Assert.NotNull(lane);
            Assert.Equal("RecordLane", AutomationProperties.GetAutomationId(lane));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(lane)));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(lane)));
            Assert.Equal(Visibility.Collapsed, lane!.Visibility);
            Assert.False(lane.IsHitTestVisible && lane.Visibility == Visibility.Visible);
            return Task.CompletedTask;
        });
}
