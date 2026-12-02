using System.ComponentModel;
using System.Diagnostics;
using QuickClip.NativeUi;
using QuickClip.Shell;

namespace QuickClip.Tests;

public sealed class ExternalPlayerTests
{
    [Fact]
    public void Preference_defaults_to_windows_and_round_trips_custom_path()
    {
        var settings = AppSettings.Parse("{}");
        Assert.Null(settings.ExternalPlayerPath);
        settings.ExternalPlayerPath = @"C:\Video Apps\player.exe";
        Assert.Equal(settings.ExternalPlayerPath, AppSettings.Parse(settings.ToJson()).ExternalPlayerPath);
    }

    [Fact]
    public void Custom_player_uses_exact_executable_and_one_media_argument_without_shell()
    {
        var temp = Directory.CreateTempSubdirectory("quickclip-player-");
        try
        {
            string video = Path.Combine(temp.FullName, "clip & test.mp4");
            string player = Path.Combine(temp.FullName, "custom player.exe");
            File.WriteAllText(video, "fixture");
            File.WriteAllText(player, "not executed");
            var system = ExternalPlayer.BuildStartInfo(video, null);
            Assert.True(system.UseShellExecute);
            Assert.Equal(video, system.FileName);
            var custom = ExternalPlayer.BuildStartInfo(video, player);
            Assert.False(custom.UseShellExecute);
            Assert.Equal(player, custom.FileName);
            Assert.Equal(video, Assert.Single(custom.ArgumentList));
            Assert.Equal("Unavailable player", ExternalPlayer.Label(" "));
            foreach (string invalid in new[] { "", " ", "player.exe", "\"" + player + "\"", player + " --flag",
                player + ":alternate.exe" })
            {
                Assert.False(ExternalPlayer.IsExecutablePath(invalid));
                Assert.Equal(ExternalPlayer.PlayerUnavailable,
                    Assert.Throws<IOException>(() => ExternalPlayer.BuildStartInfo(video, invalid)).Message);
            }
            if (Environment.ProcessPath is { } currentProcess)
                Assert.False(ExternalPlayer.IsExecutablePath(currentProcess));
            Assert.Throws<IOException>(() => ExternalPlayer.BuildStartInfo(video, video));
            Assert.Throws<IOException>(() => ExternalPlayer.BuildStartInfo(video, Path.Combine(temp.FullName, "missing.exe")));
            Assert.Throws<IOException>(() => ExternalPlayer.BuildStartInfo(Path.Combine(temp.FullName, "missing.mp4"), player));
        }
        finally { temp.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_handoff_launches_once_and_reports_launcher_failure_without_fallback(bool useDefault)
    {
        var start = new ProcessStartInfo { UseShellExecute = useDefault };
        var launches = new List<ProcessStartInfo>();
        Task Open(Action<ProcessStartInfo> ready)
        {
            ready(start);
            return Task.CompletedTask;
        }

        Assert.Null(await NativeWindow.RunExternalPlayerHandoffAsync(Open, () => true, default, launches.Add));
        Assert.Same(start, Assert.Single(launches));

        var failure = await NativeWindow.RunExternalPlayerHandoffAsync(Open, () => true, default, request =>
        {
            launches.Add(request);
            throw new Win32Exception(useDefault ? 1155 : 193);
        });
        Assert.Contains(useDefault ? "no default app" : "selected player", failure!);
        Assert.Equal(2, launches.Count);
        Assert.Same(start, launches[1]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Native_handoff_rejects_stale_or_cancelled_actions(bool initiallyCurrent, bool cancel)
    {
        using var lifetime = new CancellationTokenSource();
        bool current = initiallyCurrent;
        int resolutions = 0;
        async Task Open(Action<ProcessStartInfo> ready)
        {
            resolutions++;
            await Task.Yield();
            if (cancel) lifetime.Cancel();
            else current = false;
            ready(new ProcessStartInfo());
        }

        var failure = await NativeWindow.RunExternalPlayerHandoffAsync(Open, () => current, lifetime.Token,
            _ => Assert.Fail("Stale or cancelled actions must not launch."));
        Assert.Null(failure);
        Assert.Equal(initiallyCurrent ? 1 : 0, resolutions);
    }

    [Fact]
    public async Task Native_handoff_preserves_unavailable_preference_message()
    {
        var failure = await NativeWindow.RunExternalPlayerHandoffAsync(
            _ => Task.FromException(new IOException(ExternalPlayer.PlayerUnavailable)), () => true, default,
            _ => Assert.Fail("An unavailable explicit player must not fall back."));
        Assert.Equal(ExternalPlayer.PlayerUnavailable, failure);
    }
}
