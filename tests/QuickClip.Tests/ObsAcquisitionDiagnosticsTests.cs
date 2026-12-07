using System.Reflection;

namespace QuickClip.Tests;

public sealed class ObsAcquisitionDiagnosticsTests
{
    private static readonly MethodInfo Classify=Assembly.Load("Muninn.ObsHost")
        .GetType("QuickClip.ObsHost.Program",true)!
        .GetMethod("GameHookStageFromFormat",BindingFlags.NonPublic|BindingFlags.Static)!;

    [Theory]
    [InlineData("[game-capture: '%s'] existing hook found, signaling process: %s","existing-hook")]
    [InlineData("[game-capture: '%s'] using direct hook","direct-hook")]
    [InlineData("[game-capture: '%s'] using helper (%s hook)","helper-hook")]
    [InlineData("[game-capture: '%s'] failed to open texture mutexes: %lu","texture-mutex-failed")]
    [InlineData("load_graphics_offsets: Failed to start '%s'","offset-helper-start-failed")]
    [InlineData("load_graphics_offsets: Failed to read from '%s'","offset-helper-read-failed")]
    [InlineData("load_graphics_offsets: Failed to load string","offset-parse-failed")]
    [InlineData("[game-capture: '%s'] %s",null)]
    [InlineData("[game-capture: 'fixture-private-title'] existing hook found, signaling process: fixture.exe",null)]
    [InlineData("load_graphics_offsets: Failed to start 'F:/private/fixture.exe'",null)]
    public void Pinned_acquisition_formats_emit_only_fixed_codes(string format,string? expected)
        => Assert.Equal(expected,(string?)Classify.Invoke(null,[format]));
}
