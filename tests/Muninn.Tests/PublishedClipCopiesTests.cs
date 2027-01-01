using System.Windows;
using System.Windows.Controls;
using Muninn.NativeUi;
using Muninn.Media;
using Muninn.Recording;
using Muninn.Shell;

namespace Muninn.Tests;

public sealed class PublishedClipCopiesTests
{
    private static ReplaySaveReceipt Receipt(string path) =>
        new(path, "Game", Guid.NewGuid(), 30, TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(8),
            TimeSpan.Zero, TimeSpan.FromSeconds(8), 1, 1, null, []);

    private static MediaSource Media(string path) => new(path, new(1, 2, 100, Guid.NewGuid().ToString()));

    [Fact]
    public void Late_transfer_and_remux_update_only_the_original_row()
    {
        var copies = new PublishedClipCopies();
        var a = Receipt("private.mkv") with { ArchiveJobId = Guid.NewGuid(), ArchivePending = true };
        var b = Receipt("next.mkv") with { SessionId = a.SessionId };
        copies.Publish(1, a);
        copies.Publish(2, b);
        var next = Media(b.Path);
        copies.Verify(b with { PublishedMedia = next });
        var placed = Media("renamed.mkv");
        var final = a with { Path = placed.Path, PublishedMedia = placed, ArchivePending = false };
        copies.Verify(final with { ArchiveJobId = Guid.NewGuid() });
        copies.Verify(a with { PublishedMedia = Media(a.Path) });
        Assert.Null(copies.Find(1)!.Source);
        copies.Verify(final);
        var clicked = copies.Find(1)!.Source;
        Assert.Equal(placed, clicked);
        var mp4 = Media("renamed.mp4");
        copies.Remux(Media(placed.Path), mp4);
        Assert.Equal(placed, copies.Find(1)!.Source);
        copies.Remux(placed, mp4);
        copies.Verify(final);
        Assert.Equal(mp4, copies.Find(1)!.Source);
        Assert.Equal(placed, clicked);
        Assert.Equal(next, copies.Latest);
    }

    [Fact]
    public void Unverified_latest_never_falls_back_to_previous_clip()
    {
        var copies = new PublishedClipCopies();
        var a = Receipt("a.mkv");
        copies.Publish(1, a);
        copies.Verify(a with { PublishedMedia = Media(a.Path) });
        Assert.NotNull(copies.Latest);
        var b = Receipt("b.mkv");
        copies.Publish(2, b);
        copies.Verify(b with { PublishedMedia = Media(a.Path) });
        copies.Verify(b with { PublishedMedia = new(b.Path, new(1, 2, 100, null)) });
        Assert.Null(copies.Latest);
    }

    [Fact]
    public void Export_copy_preserves_newer_clipboard_intent_and_multipart_order()
    {
        uint sequence = 42;
        var requests = new ClipSharing.ClipboardRequests(() => sequence);
        var earlier = requests.Begin();
        var current = requests.Begin();
        string[] files = ["a.mp4", "b.mp4"];
        var writes = new List<string>();
        void Write(System.Collections.Specialized.StringCollection paths) => writes.AddRange(paths.Cast<string>());
        Assert.False(ClipSharing.TryCopyExport(files, earlier, Write));
        Assert.True(ClipSharing.TryCopyExport(files, current, Write));
        sequence++;
        Assert.False(ClipSharing.TryCopyExport(files, current, Write));
        Assert.False(ClipSharing.TryCopyExport(files, null, Write));
        Assert.Equal(files, writes);
    }

    [Fact]
    public async Task Older_failure_and_success_cannot_override_newer_or_external_copy()
    {
        uint sequence = 1;
        var requests = new ClipSharing.ClipboardRequests(() => sequence);
        var writes = new List<string>();
        var notices = new List<string>();
        Task Finish(string name, Func<bool> current, MediaJobState state = MediaJobState.Completed)
        {
            var job = new MediaJobView(Guid.NewGuid(), name, true, state, null, TimeSpan.Zero, null,
                name, null, false) { CanReveal = true };
            return PublishedClipCopies.CompleteAsync(job.Id, Task.FromResult(job), current,
                (path, check) => { Assert.True(check()); writes.Add(path); return Task.FromResult(true); },
                (title, _, _) => notices.Add(title));
        }
        var old = requests.Begin();
        var newer = requests.Begin();
        await Finish("a", old, MediaJobState.Failed);
        await Finish("b", newer);
        await Finish("a", old);
        var external = requests.Begin();
        sequence++;
        await Finish("c", external);
        Assert.Equal(["b"], writes);
        Assert.Single(notices);
    }

    [Fact]
    public void Clipboard_uses_selected_limit_without_opening_social_destination()
    {
        var preset = new SharingProfile(Guid.NewGuid(), "Selected", 25, ShareDestination.YouTube);
        var settings = new AppSettings { ShareProfiles = [preset], DefaultShareProfile = preset.Id.ToString() };
        var profile = PublishedClipCopies.Profile(settings);
        Assert.Equal(25, profile.LimitMB);
        Assert.Equal(ShareDestination.Clipboard, profile.Destination);
        Assert.Equal(preset, SharingProfiles.Default(settings));
    }

    [Fact]
    public Task Activity_and_tray_bind_the_displayed_publication() => Sta(() =>
    {
        var copies = new PublishedClipCopies();
        var first = Receipt("first.mkv");
        var source = Media(first.Path);
        var profile = PublishedClipCopies.Profile(new AppSettings());
        var clicked = new List<MediaSource>();
        copies.Publish(1, first);
        Assert.False(NativeActivityPanel.CopyButton(copies.Find(1)!, clicked.Add).IsEnabled);
        Assert.False(AppHost.CopyLastItem(copies.Latest, profile, clicked.Add).IsEnabled);
        copies.Verify(first with { PublishedMedia = source });
        var button = NativeActivityPanel.CopyButton(copies.Find(1)!, clicked.Add);
        var item = AppHost.CopyLastItem(copies.Latest, profile, clicked.Add);
        Assert.True(button.IsEnabled && item.IsEnabled);
        var second = Receipt("second.mkv");
        copies.Publish(2, second);
        copies.Verify(second with { PublishedMedia = Media(second.Path) });
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal([source, source], clicked);
    });

    [Fact]
    public Task Hidden_title_keeps_partial_and_pending_warnings_in_both_banner_styles() => Sta(() =>
    {
        var receipt = Receipt("private.mkv") with { ArchivePending = true };
        var details = new ClipNotificationDetails(null, receipt.Path, null, null)
            { Partial = ClipNotificationDetails.PartialWarning(receipt), Pending = true, StorageWarning = "Low space" };
        foreach (var style in new[] { OverlayStyle.Compact, OverlayStyle.Detailed })
        {
            var options = new ClipOverlayOptions { ShowTitle = false, ShowDuration = false, Style = style };
            var banner = new NotificationBanner(BannerKind.Saved, options, "Clip Saved", details, null);
            var lines = Text(banner).ToArray();
            Assert.Contains("Partial clip · 8 s of 30 s saved", lines);
            Assert.Contains("Saved on SSD · Gallery transfer pending", lines);
            Assert.Contains("Low space", lines);
            Assert.DoesNotContain(receipt.Path, lines);
        }
    });

    private static async Task Sta(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                action();
                done.SetResult();
            }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    private static IEnumerable<string> Text(DependencyObject node)
    {
        if (node is TextBlock block) yield return block.Text;
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach (var line in Text(child)) yield return line;
    }
}

[Collection("media")]
public sealed class PublishedClipCopiesMediaTests(MediaFixture media)
{
    [Fact]
    public async Task Job_rejects_replaced_source_and_prepares_verified_MP4_without_touching_clipboard()
    {
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        try
        {
            var source = MediaSource.Capture(media.TwoTracks);
            var profile = PublishedClipCopies.Profile(new AppSettings { ShareSizeMB = 8 });
            var stale = source with { Stamp = source.Stamp with { Identity = "other" } };
            Assert.Throws<ExportException>(() => PublishedClipCopies.Submit(stale, profile, jobs));
            var job = PublishedClipCopies.Submit(source, profile, jobs);
            var result = await job.Completion;
            Assert.True(result.State == MediaJobState.Completed, result.Message);
            Assert.True(result.CanReveal);
            Assert.Equal(result.VerifiedOutput, MediaSource.Capture(result.Output!));
            string? copied = null;
            await PublishedClipCopies.CompleteAsync(job.Id, job.Completion, () => true,
                (path, _) => { copied = path; return Task.FromResult(true); }, (_, _, _) => { });
            Assert.Equal(result.Output, copied);
            Assert.Equal(".mp4", Path.GetExtension(copied));
            Assert.NotNull((await MediaInfo.ProbeAsync(copied!, localOnly: true)).Video);
            source.Verify();
        }
        finally { await jobs.StopAsync(); }
    }
}
