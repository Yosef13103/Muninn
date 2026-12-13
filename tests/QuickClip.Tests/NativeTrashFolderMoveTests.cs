using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.Tests;

[Collection("Exclusive routing settings file")]
public sealed class NativeTrashFolderMoveTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unmoved_receipt_allows_folder_move_and_undo_after_restart(bool cancel)
    {
        var scratch = Directory.CreateTempSubdirectory("trash-tag-");
        try
        {
            string root = scratch.CreateSubdirectory("clips").FullName;
            string path = Path.Combine(root, "clip.mp4");
            File.WriteAllText(path, "fixture");
            var source = MediaSource.Capture(path);
            var settings = new AppSettings { ClipsFolder = root, EnableLibraryIndex = true };
            var index = new LibraryIndex(Path.Combine(scratch.FullName, "index.db"), null, _ => new ClipHeader(4, null),
                new ReplaySegmentCatalog(Path.Combine(scratch.FullName, "catalog.db")));
            var rootId = await index.RegisterRootAsync(root);
            await index.ReconcileAsync(rootId);
            var row = Assert.Single(await index.ReadGalleryAsync(rootId, null));
            var id = row.Details.IndexId!.Value;
            string directory = Directory.CreateDirectory(Path.Combine(AppProfile.LocalDirectory, "native-trash")).FullName;
            var before = Directory.GetFiles(directory, "*.json");
            var journal = new NativeTrashJournal(directory, _ => root);
            using var cancellation = new CancellationTokenSource();
            int checks = 0;
            bool RetentionEnabled()
            {
                // Cancel after the final token check in admission. The next check follows the flush.
                if (cancel && ++checks == 2) cancellation.Cancel();
                return true;
            }
            Task Move() => journal.MoveAsync(Guid.NewGuid(), source, row.Details, p => p == path,
                index.ValidateTrashAsync, cancellation.Token, RetentionEnabled);
            if (cancel)
                await Assert.ThrowsAnyAsync<OperationCanceledException>(Move);
            else
            {
                using var held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var error = await Assert.ThrowsAsync<ExportException>(Move);
                Assert.Contains("locked", error.Message);
            }

            string receipt = Assert.Single(Directory.GetFiles(directory, "*.json").Except(before));
            Assert.Equal(source, MediaSource.Capture(path));
            var reopened = new NativeTrashJournal(directory, _ => root);
            Assert.DoesNotContain(reopened.Inventory(p => p == path, default), e => e.Original == path);
            string destination = Path.Combine(root, "Review", "clip.mp4");
            bool Blocked() => reopened.HasFolderMoveDependency(id, path, destination);
            // A writer still holding the flushed receipt must block a different journal instance.
            using (File.Open(receipt, FileMode.Open, FileAccess.Write, FileShare.Read))
                Assert.True(Blocked());
            Assert.True(reopened.HasFolderMoveDependency(Guid.NewGuid(), path, destination));
            Assert.True(reopened.HasFolderMoveDependency(id, destination, path));
            Assert.True(new NativeTrashJournal(directory, _ => null).HasFolderMoveDependency(id, path, destination));
            Assert.False(Blocked());
            File.SetCreationTimeUtc(path, new DateTime(source.Stamp.Created, DateTimeKind.Utc).AddMinutes(-1));
            Assert.True(Blocked());
            File.SetCreationTimeUtc(path, new DateTime(source.Stamp.Created, DateTimeKind.Utc));

            var target = new ClipAnnotationTarget(path, row.Stamp, row.Details) { Source = source.Stamp };
            var plan = await index.PlanPhysicalFolderTagsAsync([target], "Review", settings, default);
            Assert.Equal(destination, Assert.Single(plan).Destination);
            Assert.False(File.Exists(Path.ChangeExtension(receipt, "done")));
            // A new occupant between preview and apply invalidates the absence proof.
            var area = ManagedLibraryArea.Find(root)!;
            string retained = Path.Combine(area.DirectoryPath, ManagedLibraryArea.DeletedFolder,
                Path.GetFileNameWithoutExtension(receipt) + ".bak");
            File.WriteAllText(retained, "foreign");
            await Assert.ThrowsAsync<LibraryConflictException>(() =>
                index.ApplyPhysicalFolderTagsAsync([target], "Review", plan, () => settings, default));
            Assert.False(File.Exists(Path.ChangeExtension(receipt, "done")));
            Assert.Equal("foreign", File.ReadAllText(retained));
            Assert.Equal(source, MediaSource.Capture(path));
            File.Move(retained, Path.Combine(scratch.FullName, "parked"));
            Assert.Equal(1, await index.ApplyPhysicalFolderTagsAsync([target], "Review", plan, () => settings, default));
            Assert.True(File.Exists(Path.ChangeExtension(receipt, "done")));
            var moved = Assert.Single(await index.ReadGalleryAsync(rootId, null));
            Assert.Equal(id, moved.Details.IndexId);
            Assert.Equal(destination, moved.Path);
            var current = new ClipAnnotationTarget(destination, moved.Stamp, moved.Details) { Source = source.Stamp };
            var undo = await index.PlanPhysicalFolderTagsAsync([current], null, settings, default, undo: true);
            Assert.Equal(1, await index.ApplyPhysicalFolderTagsAsync([current], null, undo, () => settings, default, undo: true));
            Assert.Equal(source, MediaSource.Capture(path));
            Assert.Equal(id, Assert.Single(await index.ReadGalleryAsync(rootId, null)).Details.IndexId);
            Assert.True(File.Exists(receipt));
        }
        finally { scratch.Delete(true); }
    }

    [Fact]
    public async Task Retained_media_even_without_marker_and_pending_restore_still_block_folder_moves()
    {
        var scratch = Directory.CreateTempSubdirectory("trash-retained-");
        try
        {
            string path = Path.Combine(scratch.FullName, "original.mp4");
            File.WriteAllText(path, "retained");
            var details = new ClipDetails(DateTimeOffset.UtcNow, "Fixture") { IndexId = Guid.NewGuid() };
            string directory = Path.Combine(scratch.FullName, "journal");
            var journal = new NativeTrashJournal(directory, _ => scratch.FullName);
            var r = await journal.MoveAsync(Guid.NewGuid(), MediaSource.Capture(path), details, p => p == path,
                (_, _, _, _) => Task.CompletedTask, default);
            bool Blocked() => journal.HasFolderMoveDependency(r.IndexId, path, Path.Combine(scratch.FullName, "other.mp4"));
            Assert.True(Blocked());
            File.Move(Path.Combine(directory, r.Id.ToString("N") + ".trashed"), Path.Combine(directory, "parked"));
            Assert.True(Blocked());
            Assert.True(Assert.Single(journal.Inventory(p => p == path, default)).CanRestore);
            Assert.Equal("retained", File.ReadAllText(r.Retained));
            await Assert.ThrowsAsync<IOException>(() => journal.RestoreAsync(r.Id, p => p == path,
                (_, _, _, _, _) => throw new IOException("Simulated index interruption"), default));
            Assert.True(Assert.Single(journal.Inventory(p => p == path, default)).IndexRepairPending);
            Assert.True(Blocked());
            await journal.RestoreAsync(r.Id, p => p == path, (_, _, _, _, _) => Task.CompletedTask, default);
            Assert.False(Blocked());
            Assert.Equal("retained", File.ReadAllText(path));
        }
        finally { scratch.Delete(true); }
    }
}
