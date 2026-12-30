using Muninn.NativeUi;

namespace Muninn.Tests;

public sealed class AudioPickerTests
{
    [Fact]
    public Task Stalled_picker_does_not_block_dispatcher() => NativeOverlayTests.Sta(async () =>
    {
        using var release = new ManualResetEventSlim();
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        var pick = NativeWindow.PickSoundsAsync(() =>
        {
            Assert.Equal(ApartmentState.STA, Thread.CurrentThread.GetApartmentState());
            Assert.False(dispatcher.CheckAccess());
            Assert.True(release.Wait(TimeSpan.FromSeconds(5)));
            return ["fixture.wav"];
        });
        await dispatcher.InvokeAsync(() => release.Set());
        Assert.Equal("fixture.wav", Assert.Single(await pick));
        Assert.Empty(await NativeWindow.PickSoundsAsync(() => []));
        await Assert.ThrowsAsync<IOException>(() => NativeWindow.PickSoundsAsync(() => throw new IOException()));
    });
}
