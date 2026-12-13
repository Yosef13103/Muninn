using QuickClip.Recording.Obs;

namespace QuickClip.Tests;

public sealed class ObsDiagnosticLinesTests
{
    [Fact]
    public void Buffer_preserves_startup_and_recent_failure_after_noise()
    {
        var buffer = new ObsHostProcess.DiagnosticLines();
        string[] startup = Enumerable.Range(0, 200).Select(i => $"synthetic {i}").ToArray();
        foreach (string line in startup) buffer.Add(line);
        string[] earlier = buffer.Snapshot();
        Assert.Equal(startup, earlier);

        for (int i = 200; i < 850; ++i) buffer.Add($"synthetic {i}");
        string[] tail = [
            ObsHostProcess.Prefix + "game-hook-busy",
            ObsHostProcess.Prefix + "game-frame-stage no-callback",
            ObsHostProcess.Prefix + "failed timeout",
        ];
        foreach (string line in tail) buffer.Add(line);
        string[] retained = buffer.Snapshot();
        Assert.Equal(200, retained.Length);
        Assert.Equal(startup.Take(48), retained.Take(48));
        Assert.Equal(tail, retained.TakeLast(tail.Length));
        Assert.DoesNotContain(startup[48], retained);
        Assert.Equal(startup, earlier);
    }

    [Fact]
    public void Host_line_length_keeps_normal_protocol_and_caps_long_input()
    {
        Assert.Equal("ready", ObsHostProcess.DiagnosticLines.Bound("ready"));
        Assert.Equal(new string('z', 400), ObsHostProcess.DiagnosticLines.Bound(new string('z', 401)));
    }
}
