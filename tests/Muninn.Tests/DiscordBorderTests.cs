using Muninn.NativeUi;
using Muninn.Recording;
using static Muninn.Recording.CaptureEngine.DiscordBorderPermission;

namespace Muninn.Tests;

public sealed class DiscordBorderTests
{
    [Theory]
    [InlineData((int)Unsupported, false, 1)]
    [InlineData((int)PackageRequired, false, 1)]
    [InlineData((int)ConsentRequired, false, 1)]
    [InlineData((int)Denied, false, 1)]
    [InlineData((int)SystemDenied, false, 1)]
    [InlineData((int)Granted, false, 3)]
    [InlineData((int)Granted, true, 1)]
    public void Each_group_start_uses_current_consent_and_saved_preference(
        int consent, bool show, int expected)
    {
        Assert.Equal(expected, CaptureEngine.DiscordCaptureFlags(true, show, (CaptureEngine.DiscordBorderPermission)consent));
        Assert.Equal(expected & 2, CaptureEngine.DiscordCaptureFlags(false, show, (CaptureEngine.DiscordBorderPermission)consent));
    }

    [Fact]
    public void Existing_profiles_preserve_their_border_choice()
    {
        Assert.False(new AppSettings().DiscordShowCaptureBorder);
        Assert.True(AppSettings.Parse("{}").DiscordShowCaptureBorder);
        Assert.True(AppSettings.Parse("{}").DiscordCloakedMirror);
        Assert.False(AppSettings.Parse("""{"DiscordCloakedMirror":false}""").DiscordCloakedMirror);
        Assert.False(AppSettings.Parse("""{"DiscordCloakedMirror":true}""").DiscordShowCaptureBorder);
        Assert.True(AppSettings.Parse("""{"DiscordCloakedMirror":true,"DiscordShowCaptureBorder":true}""").DiscordShowCaptureBorder);
        Assert.Contains("Another app", NativeDiscordSettings.DescribeCaptureBorder(false, Granted));
        Assert.Contains("packaged app", NativeDiscordSettings.DescribeCaptureBorder(false, PackageRequired));
    }
}
