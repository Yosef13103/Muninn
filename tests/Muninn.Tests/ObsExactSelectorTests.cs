using System.Runtime.InteropServices;
using System.Reflection;

namespace Muninn.Tests;

public sealed class ObsExactSelectorTests
{
    private static string? Encode(string title, string cls, string exe) =>
        (string?)Assembly.Load("Muninn.ObsHost").GetType("Muninn.ObsHost.ObsExactSelector", true)!
            .GetMethod("EncodeSelector", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [title, cls, exe]);

    [Theory]
    [InlineData("[game-capture: '%s'] attempting to hook process: %s", "attempt")]
    [InlineData("[game-capture: '%s'] shared texture capture successful", "shared-texture")]
    [InlineData("[game-capture: '%s'] hook_direct: inject failed: %d", "hook-attach-failed")]
    [InlineData("[game-capture: 'private title'] attempting to hook process: private.exe", null)]
    [InlineData("%s", null)]
    public void Hook_stage_classifies_only_known_format_strings(string format, string? expected)
    {
        var method = Assembly.Load("Muninn.ObsHost").GetType("Muninn.ObsHost.Program", true)!
            .GetMethod("GameHookStageFromFormat", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.Equal(expected, (string?)method.Invoke(null, [format]));
    }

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

    // Simulate the caption becoming longer between WM_GETTEXTLENGTH and
    // WM_GETTEXT. The full title has never been the game's exact selector.
    [Theory]
    [InlineData(18, 18, true)]
    [InlineData(18, 30, true)]
    [InlineData(2048, 2048, true)]
    [InlineData(2048, 2049, false)]
    [InlineData(2048, 3200, false)]
    public void Title_read_never_invents_a_match_from_a_stale_length(int reported, int actual, bool eligible)
    {
        string caption = new('g', actual);
        var hwnd = CreateWindowExW(0, "STATIC", caption, 0, 0, 0, 16, 16, 0, 0, 0, 0);
        Assert.NotEqual(0, hwnd);
        nint previous = 0;
        WindowProc proc = (h, message, w, l) => message == 0x000E
            ? reported : CallWindowProcW(previous, h, message, w, l);
        try
        {
            previous = SetWindowLongPtrW(hwnd, -4, Marshal.GetFunctionPointerForDelegate(proc));
            Assert.NotEqual(0, previous);
            var read = Assembly.Load("Muninn.ObsHost").GetType("Muninn.ObsHost.ObsExactSelector", true)!
                .GetMethod("Title", BindingFlags.NonPublic | BindingFlags.Static)!;
            Assert.Equal(eligible ? caption : "", (string?)read.Invoke(null, [hwnd]));
        }
        finally
        {
            if (previous != 0) SetWindowLongPtrW(hwnd, -4, previous);
            DestroyWindow(hwnd);
            GC.KeepAlive(proc);
        }
    }

    private delegate nint WindowProc(nint hwnd, uint message, nint w, nint l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(int exStyle, string cls, string text, int style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint SetWindowLongPtrW(nint hwnd, int index, nint value);
    [DllImport("user32.dll")] private static extern nint CallWindowProcW(nint proc, nint hwnd, uint msg, nint w, nint l);

}
