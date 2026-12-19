using System.Security.Cryptography;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.Media;

namespace Muninn.Tests;

/// <summary>
/// Editor replacement keeps every retained original, parked edit and export stage in the configured
/// Muninn folder, never beside the clip, on the same volume (renames) and across volumes (verified copies).
/// Every simulated power loss recovers to exactly the original or exactly the edit, and a retained
/// original is never deleted. Cross-volume cases run when MUNINN_TEST_CROSS_VOLUME_DIR names an isolated,
/// empty-or-owned directory on a different volume from the test temp folder.
/// </summary>
public sealed class ManagedReplacementTests
{
    private static readonly string? CrossVolume = Environment.GetEnvironmentVariable("MUNINN_TEST_CROSS_VOLUME_DIR");

    private sealed class Fixture : IDisposable
    {
        internal readonly string Base, Clips, ClipFolder, Journal, Clip;
        internal readonly byte[] OriginalBytes = RandomNumberGenerator.GetBytes(2_500_000 + 17);
        internal readonly byte[] EditedBytes = RandomNumberGenerator.GetBytes(2_200_000 + 31);
        private readonly string? _remote;
        internal Fixture(bool cross)
        {
            string id = Guid.NewGuid().ToString("N");
            Base = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "muninn-managed-replace-" + id)).FullName;
            if (cross)
            {
                _remote = Directory.CreateDirectory(Path.Combine(CrossVolume!, "managed-replace-" + id)).FullName;
                Clips = Directory.CreateDirectory(Path.Combine(_remote, "Clips")).FullName;
            }
            else Clips = Directory.CreateDirectory(Path.Combine(Base, "Clips")).FullName;
            // The clip lives outside the clips folder (like a Desktop clip) or in its own game folder.
            ClipFolder = Directory.CreateDirectory(cross ? Path.Combine(Base, "Desktop") : Path.Combine(Clips, "Desktop")).FullName;
            Journal = Path.Combine(Base, "journal");
            Clip = Path.Combine(ClipFolder, "Desktop__2026-12-19-00-29-03.mp4");
            File.WriteAllBytes(Clip, OriginalBytes);
        }
        internal string Storage => EditorReplacement.PrepareStorage(Clips);
        internal EditorReplacement Create(Func<string, bool>? halt = null) =>
            new(Journal, _ => EditorReplacement.PrepareStorage(Clips)) { Halt = halt };
        internal MediaSource Stage(EditorReplacement replacement)
        {
            string stage = Path.Combine(replacement.StagingDirectory(Clip), ".quickclip-tmp-" + Guid.NewGuid().ToString("N") + ".mp4");
            File.WriteAllBytes(stage, EditedBytes);
            return MediaSource.Capture(stage);
        }
        internal static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        internal string OriginalHash => Convert.ToHexString(SHA256.HashData(OriginalBytes));
        internal string EditedHash => Convert.ToHexString(SHA256.HashData(EditedBytes));
        public void Dispose()
        {
            try { Directory.Delete(Base, true); } catch (IOException) { }
            if (_remote != null) try { Directory.Delete(_remote, true); } catch (IOException) { }
        }
    }

    private static readonly ClipDetails Details = new(DateTimeOffset.UtcNow, "Desktop", "Original");

    private static void AssertNothingBesideMedia(Fixture f) =>
        Assert.Equal([Path.GetFileName(f.Clip)], Directory.GetFiles(f.ClipFolder).Select(Path.GetFileName));

    // Every file Muninn keeps in storage is a complete original or a complete edit (never a partial).
    private static void AssertStorageComplete(Fixture f)
    {
        foreach (string file in Directory.GetFiles(f.Storage))
            Assert.Contains(Fixture.Hash(file), new[] { f.OriginalHash, f.EditedHash });
    }

    public static TheoryData<bool> Volumes() => CrossVolume == null ? new() { false } : new() { false, true };

    [Theory]
    [MemberData(nameof(Volumes))]
    public void Replace_and_undo_keep_every_artifact_in_Muninn_storage(bool cross)
    {
        using var f = new Fixture(cross);
        var replacement = f.Create();
        var stage = f.Stage(replacement);
        var receipt = replacement.Commit(MediaSource.Capture(f.Clip), f.Clip, stage.Path, Details, Details with { Title = "Edited" }, default);

        Assert.True(receipt.Managed);
        Assert.Equal(cross, receipt.CrossVolume);
        Assert.Equal(f.EditedHash, Fixture.Hash(f.Clip));
        Assert.Equal(f.OriginalHash, Fixture.Hash(receipt.Backup));
        Assert.StartsWith(f.Storage, receipt.Backup, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(stage.Path)); // renamed (same volume) or retired after its verified copy
        AssertNothingBesideMedia(f);
        Assert.Contains(replacement.Inventory(_ => true), r => r.CanUndo);

        replacement.Undo(Assert.Single(replacement.Available(_ => true)), default);
        Assert.Equal(f.OriginalHash, Fixture.Hash(f.Clip));
        Assert.Equal(f.EditedHash, Fixture.Hash(receipt.Parked));
        // A cross-volume restore is a copy: the retained original stays in storage.
        Assert.Equal(cross, File.Exists(receipt.Backup));
        AssertNothingBesideMedia(f);
        AssertStorageComplete(f);
        Assert.Equal("indexPending", Assert.Single(replacement.Inventory(_ => true)).State);
    }

    [Fact]
    public void Sibling_staging_is_refused_when_storage_is_configured()
    {
        using var f = new Fixture(false);
        var replacement = f.Create();
        string sibling = Path.Combine(f.ClipFolder, ".quickclip-tmp-" + Guid.NewGuid().ToString("N") + ".mp4");
        File.WriteAllBytes(sibling, f.EditedBytes);
        Assert.Throws<ExportException>(() => replacement.Commit(MediaSource.Capture(f.Clip), f.Clip, sibling, Details, Details, default));
        Assert.Equal(f.OriginalHash, Fixture.Hash(f.Clip));
        Assert.Empty(Directory.GetFiles(f.Storage));
    }

    public static TheoryData<bool, string> CommitPhases()
    {
        var data = new TheoryData<bool, string>();
        foreach (bool cross in CrossVolume == null ? new[] { false } : new[] { false, true })
            foreach (string phase in cross
                ? new[] { "receipt", "backup-partial", "backup-copied", "original-retired", "output-partial", "output-copied", "output-published" }
                : new[] { "receipt", "original-retired", "output-published" })
                data.Add(cross, phase);
        return data;
    }

    [Theory]
    [MemberData(nameof(CommitPhases))]
    public void Power_loss_during_replace_recovers_exact_original_or_exact_edit(bool cross, string phase)
    {
        using var f = new Fixture(cross);
        var replacement = f.Create(p => p == phase);
        var stage = f.Stage(replacement);
        Assert.Throws<EditorReplacement.HaltedException>(() =>
            replacement.Commit(MediaSource.Capture(f.Clip), f.Clip, stage.Path, Details, Details with { Title = "Edited" }, default));

        var restarted = f.Create();
        restarted.RecoverAll(_ => true);
        restarted.RecoverAll(_ => true);
        string clip = Fixture.Hash(f.Clip);
        Assert.Contains(clip, new[] { f.OriginalHash, f.EditedHash });
        // Once the original left its path the replacement is finished, never left half-done.
        bool forward = phase is "original-retired" or "output-partial" or "output-copied" or "output-published";
        Assert.Equal(forward ? f.EditedHash : f.OriginalHash, clip);
        AssertNothingBesideMedia(f);
        AssertStorageComplete(f);
        var item = Assert.Single(restarted.Inventory(_ => true).Where(r => r.RetainedBytes > 0 || r.State != "indexPending").DefaultIfEmpty(
            new EditorReplacement.Retained("", "", "closed", 0, false)));
        Assert.NotEqual("needsAttention", item.State);
        if (forward) Assert.True(item.CanUndo);
        // A retained original that was ever completed is still in storage.
        if (forward || cross && phase == "backup-copied")
            Assert.Contains(Directory.GetFiles(f.Storage), file => Fixture.Hash(file) == f.OriginalHash);
    }

    public static TheoryData<bool, string> UndoPhases()
    {
        var data = new TheoryData<bool, string>();
        foreach (bool cross in CrossVolume == null ? new[] { false } : new[] { false, true })
            foreach (string phase in cross
                ? new[] { "parked-partial", "parked-copied", "undo-marked", "edit-retired", "restore-partial", "restore-copied", "original-restored" }
                : new[] { "undo-marked", "edit-retired", "original-restored" })
                data.Add(cross, phase);
        return data;
    }

    [Theory]
    [MemberData(nameof(UndoPhases))]
    public void Power_loss_during_undo_never_loses_either_version(bool cross, string phase)
    {
        using var f = new Fixture(cross);
        var replacement = f.Create(p => p == phase);
        var stage = f.Stage(replacement);
        var receipt = replacement.Commit(MediaSource.Capture(f.Clip), f.Clip, stage.Path, Details, Details with { Title = "Edited" }, default);
        Assert.Throws<EditorReplacement.HaltedException>(() => replacement.Undo(receipt, default));

        var restarted = f.Create();
        restarted.RecoverAll(_ => true);
        restarted.RecoverAll(_ => true);
        // Until the undo is durable (parked copy verified) the edit stays; afterwards the original returns.
        bool restored = phase != "parked-partial";
        Assert.Equal(restored ? f.OriginalHash : f.EditedHash, Fixture.Hash(f.Clip));
        AssertNothingBesideMedia(f);
        AssertStorageComplete(f);
        var hashes = Directory.GetFiles(f.Storage).Select(Fixture.Hash).ToArray();
        Assert.Contains(restored ? f.EditedHash : f.OriginalHash, hashes);
        Assert.DoesNotContain(restarted.Inventory(_ => true), r => r.State == "needsAttention");
    }
}
