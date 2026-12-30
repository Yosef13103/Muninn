using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;
using Muninn.NativeUi;
using Muninn.Recording;
using Muninn.Web;

namespace Muninn.Tests;

[Collection("media")]
public sealed class NativePendingReplayEditorTests(MediaFixture media)
{
    private (MediaSource Source, MediaSource Destination, string Database) Pair()
    {
        var root = Directory.CreateDirectory(media.Out(Guid.NewGuid().ToString("N"))).FullName;
        string staged = Path.Combine(root, "pending.mkv");
        string archived = Path.Combine(root, "archived.mkv");
        File.Copy(media.ThreeTracks, staged);
        File.Copy(staged, archived);
        return (MediaSource.Capture(staged), MediaSource.Capture(archived), Path.Combine(root, "clips.sqlite3"));
    }

    [Fact]
    public async Task Unregistered_pending_clip_preserves_parts_but_cannot_publish_or_launch_external_apps()
    {
        var (source, destination, database) = Pair();
        var index = new LibraryIndex(database);
        var details = new ClipDetails(DateTimeOffset.UtcNow, "Fixture");
        string root = Path.GetDirectoryName(destination.Path)!;
        var duration = TimeSpan.FromSeconds(4);
        var receipt = new ReplaySaveReceipt(source.Path, details.Game, Guid.NewGuid(), 4, duration, duration,
            TimeSpan.Zero, duration, 1, 100, details.CapturedAt, []);
        var item = new PendingReplay(Guid.NewGuid(), source, details, "Fresh clip", root, root, receipt);
        var placement = new TaskCompletionSource<MediaSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int releases = 0;
        using var lease = new PendingReplayLease(item, placement.Task, source.OpenVerified(), () => releases++);
        var context = NativeLibrarySession.OpenPendingMedia(lease);
        Assert.Equal("Fresh clip", context.Clip.Title);
        string id = context.Clip.Id;
        var playback = await context.Library.OpenPlaybackAsync(id, default);
        using (playback.Reads)
        {
            Assert.Null(playback.Error);
            Assert.NotNull(playback.Input);
            Assert.NotNull(playback.Audio);
            Assert.False(context.Library.CanEditPath(destination.Path));
            var probe = context.Editor.PendingReplayProbe!;
            var metadata = await probe(playback.Input!, default);
            await Assert.ThrowsAsync<BridgeException>(() => probe(destination.Path, default));
            var info = await context.Editor.InspectAsync(id, default);
            Assert.Equal(3, info.Tracks.Length);
            var crop = new EditCrop(80, 40, 160, 160);
            var parts = EditorParts.FromLegacy([new(.5, 2), new(1, 2.5)], null).Select(1).WithCrop(crop).Select(0);
            var selection = parts.Project(new EditSelection(parts.Ranges, null, [new(info.Tracks.First().Index, .8)], "mp4", "high", null));
            var drafts = new WebEditDraftService(context.Library, context.Editor,
                s => index.ReadEditDraftAsync(s.Path, s.Stamp),
                (s, previous, draft, ct) => index.SaveEditDraftAsync(s.Path, s.Stamp, previous, draft, ct));
            var first = await drafts.SaveAsync(id, selection, null, 1.5, default);
            placement.SetResult(destination);
            var last = await drafts.SaveAsync(id, selection, first.Revision, 1.75, default);
            Assert.Equal(last.Revision, (await drafts.ReadAsync(id, default, native: true)).Revision);
            Assert.Same(metadata, await probe(playback.Input!, default));
            await Assert.ThrowsAsync<ExportException>(() => context.Editor.SubmitAsync(id, selection, default));
            await Assert.ThrowsAsync<ExportException>(() => context.Editor.OpenSavedExternalAsync(id, null, default, _ => Assert.Fail()));
        }
        lease.Dispose();
        Assert.Equal(1, releases);
        await Assert.ThrowsAsync<BridgeException>(() => context.Editor.PendingReplayProbe!(playback.Input!, default));
        await Assert.ThrowsAsync<BridgeException>(() => context.Library.OpenPlaybackAsync(id, default));
        var original = await index.ReadEditDraftAsync(source.Path, source.Stamp);
        index.RebindPendingDraft(source, destination, default);
        Assert.Null(await index.ReadEditDraftAsync(source.Path, source.Stamp));
        File.Delete(source.Path);
        var reopened = new LibraryIndex(database);
        reopened.RebindPendingDraft(source, destination, default);
        var draft = Assert.IsType<StoredClipDraft>(await reopened.ReadEditDraftAsync(destination.Path, destination.Stamp));
        Assert.Equal(original!.Payload, draft.Payload);
        Assert.Equal(1.75, draft.State!.Position);
        Assert.Equal(2, draft.State.NativeParts!.Parts.Length);
    }

    [Fact]
    public async Task Changed_destination_or_conflicting_edits_do_not_destroy_either_draft()
    {
        var (source, destination, database) = Pair();
        var index = new LibraryIndex(database);
        var first = new ClipEditDraft(1, 3, 2, true, [new(1, true, 1, "Game")], null);
        var second = first with { End = 4 };
        await index.SaveEditDraftAsync(source.Path, source.Stamp, null, first);
        await index.SaveEditDraftAsync(destination.Path, destination.Stamp, null, second);
        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => index.RebindPendingDraft(source, destination, default));
        Assert.Equal(second.Serialize(), (await index.ReadEditDraftAsync(destination.Path, destination.Stamp))!.Payload);
        File.AppendAllText(destination.Path, "changed");
        Assert.ThrowsAny<IOException>(() => index.RebindPendingDraft(source, destination, default));
        Assert.Equal(first.Serialize(), (await index.ReadEditDraftAsync(source.Path, source.Stamp))!.Payload);
    }
}
