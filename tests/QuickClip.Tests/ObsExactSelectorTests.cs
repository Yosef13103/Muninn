using System.Reflection;

namespace QuickClip.Tests;

public sealed class ObsExactSelectorTests
{
    private static string? Encode(string title, string cls, string exe) =>
        (string?)Assembly.Load("QuickClip.ObsHost").GetType("QuickClip.ObsHost.ObsExactSelector", true)!
            .GetMethod("EncodeSelector", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [title, cls, exe]);

    [Theory]
    [InlineData("Nidhogg (2026-10-30 21:20) - Steam OK", "YYGameMakerYY", "Nidhogg.exe", "Nidhogg (2026-10-30 21#3A20) - Steam OK:YYGameMakerYY:Nidhogg.exe")]
    [InlineData("Portal", "Valve001", "hl2.exe", "Portal:Valve001:hl2.exe")]
    [InlineData("#3A:#22", "Class:Name", "game#1.exe", "#223A#3A#2222:Class#3AName:game#221.exe")]
    public void Encodes_like_stock_obs(string title,string cls,string exe,string expected)
    {
        var encoded=Encode(title,cls,exe);
        Assert.Equal(expected,encoded);
        Assert.Equal(new[]{title,cls,exe},encoded!.Split(':').Select(s=>s.Replace("#3A",":").Replace("#22","#")).ToArray());
    }
    [Theory]
    [InlineData("")]
    [InlineData("a\r")]
    [InlineData("a\n")]
    [InlineData("a\0")]
    public void Rejects_invalid_selector_parts(string invalid)
    {
        Assert.Null(Encode(invalid,"class","game.exe"));
        Assert.Null(Encode("title",invalid,"game.exe"));
        Assert.Null(Encode("title","class",invalid));
    }
}