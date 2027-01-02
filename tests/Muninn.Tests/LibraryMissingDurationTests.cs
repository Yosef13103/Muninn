using Muninn.Library;

namespace Muninn.Tests;

/// <summary>A clip saved over in the editor has no recorded length in its details, and a later
/// MP4 conversion keeps that gap. The index must read the length itself, including for rows an
/// earlier build stored without one.</summary>
[Collection("media")]
public sealed class LibraryMissingDurationTests(MediaFixture fixture)
{
    [Theory]
    [InlineData(".mkv")]
    [InlineData(".mp4")]
    public async Task Missing_length_is_read_on_ingest_and_repaired_for_an_unchanged_file(string extension)
    {
        string directory = Path.Combine(fixture.Dir, "length-" + Guid.NewGuid().ToString("N")[..8]);
        string media = Path.Combine(directory, "media");
        Directory.CreateDirectory(media);
        try
        {
            File.Copy(extension == ".mkv" ? fixture.ThreeTracks : fixture.TwoTracks, Path.Combine(media, "clip" + extension));

            var fresh = new LibraryIndex(Path.Combine(directory, "fresh.sqlite3"));
            await fresh.ReconcileAsync(await fresh.RegisterRootAsync(media));
            var read = Assert.Single(await fresh.QueryClipsAsync(new())).Duration;
            Assert.InRange(read!.Value.TotalSeconds, 1, 30);

            string database = Path.Combine(directory, "earlier.sqlite3");
            var earlier = new LibraryIndex(database, readHeader: _ => default);
            Guid root = await earlier.RegisterRootAsync(media);
            await earlier.ReconcileAsync(root);
            var stored = Assert.Single(await earlier.QueryClipsAsync(new()));
            Assert.Null(stored.Duration);

            var updated = new LibraryIndex(database);
            await updated.ReconcileAsync(root);
            var repaired = Assert.Single(await updated.QueryClipsAsync(new()));
            Assert.Equal((stored.Id, read), (repaired.Id, repaired.Duration));
        }
        finally { Directory.Delete(directory, true); }
    }
}
