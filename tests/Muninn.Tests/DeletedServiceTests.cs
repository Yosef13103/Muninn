using System.Text.Json;
using System.Text.Json.Nodes;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;

namespace Muninn.Tests;

/// <summary>
/// Deleted (Trash) backend on disposable synthetic retention fixtures only: exact one-item, selected-set and
/// all-in-scope permanent deletion with a truthful per-entry result, and separate forgetting of entries whose
/// retained bytes are definitely gone or replaced. Offline/changed bytes and active clips are never deleted.
/// </summary>
public sealed class DeletedServiceTests
{
    private sealed class Fixture : IDisposable
    {
        internal readonly string Root, Journal;
        internal readonly NativeTrashJournal Trash;
        internal Fixture()
        {
            Root = Directory.CreateTempSubdirectory("muninn-deleted-service-").FullName;
            Journal = Path.Combine(Root, "journal");
            Trash = new NativeTrashJournal(Journal, _ => Root);
        }
        internal NativeTrashJournal Reopen() => new(Journal, _ => Root);
        internal async Task<NativeTrashJournal.Receipt> TrashAsync(string name, string content = "retained bytes")
        {
            string path = Path.Combine(Root, "Game", name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content + " " + name);
            var details = new ClipDetails(DateTimeOffset.UtcNow, "Fixture", name) with { IndexId = Guid.NewGuid() };
            return await Trash.MoveAsync(Guid.NewGuid(), MediaSource.Capture(path), details, _ => true, (_, _, _, _) => Task.CompletedTask, default);
        }
        public void Dispose() { try { Directory.Delete(Root, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Exact_one_item_purge_deletes_only_that_retained_file_and_checks_the_identity_shown()
    {
        using var f = new Fixture();
        var keep = await f.TrashAsync("keep.mp4");
        var target = await f.TrashAsync("target.mp4");
        string bystander = Path.Combine(f.Root, "Game", "active.mp4");
        File.WriteAllText(bystander, "active clip");
        var shown = f.Trash.Inventory(_ => true, default).Single(e => e.Id == target.Id);
        Assert.Equal(RetainedState.Available, shown.State);
        Assert.True(shown.CanPurge);
        Assert.False(shown.CanForget);

        var stale = await f.Trash.PurgeAsync([new(target.Id, shown.RetainedStamp!.Value with { Bytes = 1 })], true, _ => true, default);
        Assert.Equal("refused", Assert.Single(stale.Items).Outcome);
        Assert.True(File.Exists(target.Retained));

        var report = await f.Trash.PurgeAsync([new(target.Id, shown.RetainedStamp)], true, _ => true, default);
        var item = Assert.Single(report.Items);
        Assert.Equal(("purged", shown.RetainedBytes), (item.Outcome, item.ReclaimedBytes));
        Assert.False(File.Exists(target.Retained));
        Assert.True(File.Exists(keep.Retained));
        Assert.Equal("active clip", File.ReadAllText(bystander));
        Assert.Equal(keep.Id, Assert.Single(f.Reopen().Inventory(_ => true, default)).Id);
    }

    [Fact]
    public async Task Selected_purge_reports_each_entry_and_missing_rows_are_forgotten_separately()
    {
        using var f = new Fixture();
        var a = await f.TrashAsync("a.mp4");
        var b = await f.TrashAsync("b.mp4");
        var gone = await f.TrashAsync("gone.mp4");
        File.Delete(gone.Retained); // removed outside Muninn
        var missing = f.Trash.Inventory(_ => true, default).Single(e => e.Id == gone.Id);
        Assert.Equal(RetainedState.Missing, missing.State);
        Assert.False(missing.CanPurge);
        Assert.True(missing.CanForget);
        Assert.Contains("removed outside Muninn", missing.PurgeBlockReason);

        var report = await f.Trash.PurgeAsync([new(a.Id), new(gone.Id), new(b.Id)], true, _ => true, default);
        Assert.Equal(new[] { "purged", "refused", "purged" }, report.Items.Select(i => i.Outcome));
        Assert.Equal(2, report.Completed);
        Assert.Contains("removed outside Muninn", report.Items[1].Reason);

        var forgotten = await f.Trash.ForgetAsync([gone.Id], _ => true, default);
        Assert.Equal("forgotten", Assert.Single(forgotten.Items).Outcome);
        Assert.Empty(f.Reopen().Inventory(_ => true, default));
    }

    [Fact]
    public async Task Forget_never_applies_to_available_bytes_and_never_deletes_a_foreign_occupant()
    {
        using var f = new Fixture();
        var live = await f.TrashAsync("live.mp4");
        var replaced = await f.TrashAsync("replaced.mp4");
        File.Delete(replaced.Retained);
        File.WriteAllText(replaced.Retained, "foreign occupant");

        var result = await f.Trash.ForgetAsync([live.Id, replaced.Id], _ => true, default);
        Assert.Equal(new[] { "refused", "forgotten" }, result.Items.Select(i => i.Outcome));
        Assert.True(File.Exists(live.Retained));
        Assert.Equal("foreign occupant", File.ReadAllText(replaced.Retained));
        var purge = await f.Trash.PurgeAsync([new(replaced.Id)], true, _ => true, default);
        Assert.Equal("refused", Assert.Single(purge.Items).Outcome);
        Assert.Equal("foreign occupant", File.ReadAllText(replaced.Retained));
    }

    [Fact]
    public async Task Purge_refuses_bytes_that_are_an_active_clip_again()
    {
        using var f = new Fixture();
        var r = await f.TrashAsync("relinked.mp4");
        // Simulate an outside restore that kept a second link to the retained bytes.
        Assert.True(CreateHardLink(r.Original, r.Retained, IntPtr.Zero));
        var report = await f.Trash.PurgeAsync([new(r.Id)], true, _ => true, default);
        Assert.Equal("refused", Assert.Single(report.Items).Outcome);
        Assert.True(File.Exists(r.Retained));
        Assert.True(File.Exists(r.Original));
    }

    [Fact]
    public async Task All_in_scope_purge_has_no_selection_cap_and_refuses_unsafe_entries()
    {
        using var f = new Fixture();
        var all = new List<NativeTrashJournal.Receipt>();
        for (int i = 0; i < 260; i++) all.Add(await f.TrashAsync($"bulk-{i:000}.mp4"));
        var changed = all[5];
        File.Delete(changed.Retained);
        File.WriteAllText(changed.Retained, "not ours");
        var outOfScope = all[7];

        var report = await f.Trash.PurgeAllAsync(true, p => !p.EndsWith("bulk-007.mp4", StringComparison.Ordinal), default);
        Assert.False(report.Cancelled);
        Assert.Equal(258, report.Items.Count(i => i.Outcome == "purged"));
        Assert.Equal(2, report.Items.Count(i => i.Outcome == "refused"));
        Assert.Equal("not ours", File.ReadAllText(changed.Retained));
        Assert.True(File.Exists(outOfScope.Retained));
        Assert.Equal(new[] { changed.Id, outOfScope.Id }.OrderBy(x => x), f.Reopen().Inventory(_ => true, default).Select(e => e.Id).OrderBy(x => x));
    }

    [Fact]
    public async Task Offline_or_foreign_volume_rows_are_neither_deleted_nor_forgettable()
    {
        using var f = new Fixture();
        var r = await f.TrashAsync("offline.mp4");
        // Same path letters, but the receipt says the bytes lived on a different volume (another disk now mounted).
        string receipt = Path.Combine(f.Journal, r.Id.ToString("N") + ".json");
        var json = JsonNode.Parse(File.ReadAllText(receipt))!;
        string identity = (string)json["Before"]!["Identity"]!;
        json["Before"]!["Identity"] = "00000000DEADBEEF" + identity[identity.IndexOf(':')..];
        File.WriteAllText(receipt, json.ToJsonString());

        var entry = Assert.Single(f.Reopen().Inventory(_ => true, default));
        Assert.Equal(RetainedState.Offline, entry.State);
        Assert.False(entry.CanPurge);
        Assert.False(entry.CanForget);
        Assert.Contains("unavailable", entry.PurgeBlockReason);
        Assert.Equal("refused", Assert.Single((await f.Reopen().ForgetAsync([r.Id], _ => true, default)).Items).Outcome);
        Assert.Equal("refused", Assert.Single((await f.Reopen().PurgeAsync([new(r.Id)], true, _ => true, default)).Items).Outcome);
        Assert.True(File.Exists(r.Retained));
    }

    [Fact]
    public async Task Cancellation_reports_unattempted_entries_as_skipped()
    {
        using var f = new Fixture();
        var a = await f.TrashAsync("c1.mp4");
        var b = await f.TrashAsync("c2.mp4");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var report = await f.Trash.PurgeAsync([new(a.Id), new(b.Id)], true, _ => true, cts.Token);
        Assert.True(report.Cancelled);
        Assert.All(report.Items, i => Assert.Equal("skipped", i.Outcome));
        Assert.True(File.Exists(a.Retained) && File.Exists(b.Retained));
        // The legacy batch contract still reports through the same engine.
        var legacy = await f.Trash.PurgeBatchAsync([a.Id, b.Id], true, _ => true, default);
        Assert.Equal(2, legacy.Completed);
        Assert.Empty(legacy.Errors);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string fileName, string existingFileName, IntPtr securityAttributes);
}
