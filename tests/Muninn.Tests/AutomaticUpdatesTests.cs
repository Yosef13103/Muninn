using System.Windows;
using System.Windows.Controls.Primitives;
using Muninn.NativeUi;
using Muninn.Updates;

namespace Muninn.Tests;

public sealed class AutomaticUpdatesTests
{
    private static ReleaseInfo Offer(int patch = 1)
    {
        var version = new AppVersion(9, 0, patch, null);
        string tag = "v" + version;
        ReleaseAsset File(bool setup) => new(
            $"https://github.com/{MuninnReleaseFeed.Repository}/releases/download/{tag}/{MuninnReleaseFeed.Name(version, setup)}",
            123, new string('A',64)) { ApiUrl = MuninnReleaseFeed.Api + "/releases/assets/12" };
        return new(version, tag, "Stable", MuninnReleaseFeed.Page(tag), File(true), File(false));
    }

    [Fact]
    public void Automatic_delivery_is_opt_in_and_requires_a_current_offer_and_matching_install()
    {
        var settings = AppSettings.Parse("{}");
        Assert.False(settings.AutoDownloadUpdates);
        Assert.False(settings.AutoInstallUpdates);
        Assert.False(settings.AutoCompressClips);
        Assert.False(AutomaticUpdates.CanFetch(settings, false, null));
        settings.AutoDownloadUpdates = true;
        var release = Offer();
        var ready = new AutomaticUpdates.Download(release, true, "setup");
        bool Apply() => AutomaticUpdates.CanApply(settings, ready, release, true, false, null, false);
        Assert.False(Apply());
        settings.AutoInstallUpdates = true;
        settings.CheckForUpdates = true;
        settings = AppSettings.Parse(settings.ToJson());
        Assert.True(Apply());
        Assert.False(AutomaticUpdates.CanApply(settings, ready, Offer(2), true, false, null, false));
        Assert.False(AutomaticUpdates.CanApply(settings, ready, release, false, false, null, false));
        Assert.False(AutomaticUpdates.CanApply(settings, ready, release, true, false, null, true));
        Assert.False(AutomaticUpdates.CanApply(settings, ready, release, true, true, null, false));
        Assert.False(AutomaticUpdates.CanApply(settings, ready, release, true, false, "offline", false));
        settings.CheckForUpdates = false;
        Assert.False(Apply());
        Assert.False(AutomaticUpdates.CanFetch(settings, false, null));
    }

    [Fact]
    public async Task Replaced_and_cancelled_downloads_cannot_win_or_start_twice()
    {
        int calls = 0;
        var first = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var updates = new AutomaticUpdates((release, setup, ct) =>
        {
            Interlocked.Increment(ref calls);
            started.TrySetResult();
            return release.Version.Patch == 1 ? first.Task : Task.FromResult("new");
        }, () => {});
        updates.Refresh(Offer(), true, DateTime.UtcNow);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var stale = updates.Completion;
        updates.Refresh(Offer(), true, DateTime.UtcNow);
        Assert.Same(stale, updates.Completion);
        updates.Refresh(Offer(2), true, DateTime.UtcNow);
        await updates.Completion;
        first.SetResult("obsolete");
        await stale;
        Assert.Equal("new", updates.Ready?.Path);
        updates.Refresh(null, false, DateTime.UtcNow);
        Assert.Null(updates.Ready);
        updates.Stop();
        updates.Refresh(Offer(), true, DateTime.UtcNow);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Only_verified_offers_are_fetched_and_transient_failure_backs_off()
    {
        int calls = 0;
        var updates = new AutomaticUpdates((_, _, _) =>
            ++calls == 1 ? throw new IOException("Offline") : Task.FromResult("cached"), () => {});
        var release = Offer();
        updates.Refresh(release with { Setup = null }, true, DateTime.UtcNow);
        Assert.Equal(0, calls);
        updates.Refresh(release, true, DateTime.UtcNow);
        await updates.Completion;
        Assert.True(updates.RetryPending);
        updates.Refresh(release, true, DateTime.UtcNow, retry: true);
        Assert.Equal(1, calls);
        updates.Refresh(release, true, DateTime.UtcNow.AddHours(3), retry: true);
        await updates.Completion;
        Assert.False(updates.RetryPending);
        Assert.Equal("cached", updates.Ready?.Path);
    }
}

public sealed partial class NativeSettingsPresentationTests
{
    [Fact]
    public Task Update_delivery_controls_require_explicit_opt_in_and_support_manual_only() => Sta(() =>
    {
        var settings = new AppSettings { CheckForUpdates = true };
        var access = new NativeUpdateSettingsAccess(() => true, () => true,
            () => new(false, null, null, null), () => Task.CompletedTask,
            check => { settings.CheckForUpdates = check; return true; }, _ => {}, _ => {},
            SaveDelivery: (download, install) =>
            {
                settings.AutoDownloadUpdates = download;
                settings.AutoInstallUpdates = download && install;
                return true;
            }, SupportsExitInstall: () => true);
        var panel = View("Dark").CreateUpdateSettingsPanel(settings, access);
        var download = Find<ToggleButton>(panel, "AutoDownloadUpdates");
        var install = Find<ToggleButton>(panel, "AutoInstallUpdates");
        static void Flip(ToggleButton button)
        {
            button.IsChecked = button.IsChecked != true;
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }
        Assert.False(install.IsEnabled);
        Flip(download);
        Assert.True(install.IsEnabled);
        Flip(install);
        Assert.True(settings.AutoInstallUpdates);
        Flip(Find<ToggleButton>(panel, "Checkforupdatesautomatically"));
        Assert.False(download.IsEnabled);
        Assert.False(install.IsEnabled);
        Assert.True(Find<System.Windows.Controls.Button>(panel, "CheckForUpdatesNow").IsEnabled);
    });
}
