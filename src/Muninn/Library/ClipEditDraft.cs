using System.Text.Json;
using System.Text.Json.Serialization;
using Muninn.Gallery;
using Muninn.Media;
using static Muninn.Library.LibraryDatabase;

namespace Muninn.Library;

internal sealed record DraftTrack(int Index, bool Include, double Volume, string Name);
internal sealed record DraftCrop(bool Enabled, double X, double Y, double Width, double Height, int Aspect);
/// <summary>Non-destructive editor state for one source file. <see cref="Start"/>/<see cref="End"/> are
/// the outer kept bounds (the only selection of a version-1 draft). A draft with several kept ranges
/// also stores <see cref="Ranges"/> and is written as <see cref="MultiRangeVersion"/>, so an older build
/// refuses it ("saved by a newer version") instead of silently keeping the excluded gaps.
/// Single-range drafts keep the exact version-1 payload.</summary>
internal sealed record ClipEditDraft(double Start, double End, double Position, bool Loop, DraftTrack[] Tracks, DraftCrop? Crop,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MediaRange[]? Ranges = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EditorParts? NativeParts = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EditorSound? Sound = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EditorSound[]? Sounds = null)
{
    public const int Version = 1;
    public const int MultiRangeVersion = 2;
    public const int NativePartsVersion = 3;
    public const int NativeSoundVersion = 4;
    public const int NativeSoundsVersion = 5;
    private const double BoundTolerance = 0.000001;

    internal static bool IsKnownVersion(int version) => version is Version or MultiRangeVersion or NativePartsVersion or NativeSoundVersion or NativeSoundsVersion;

    /// <summary>A draft for <paramref name="ranges"/>: one range keeps the version-1 shape.</summary>
    internal static ClipEditDraft ForRanges(IReadOnlyList<MediaRange> ranges, double position, bool loop, DraftTrack[] tracks, DraftCrop? crop) =>
        new(ranges[0].Start, ranges[^1].End, position, loop, tracks, crop, ranges.Count > 1 ? [.. ranges] : null);

    internal static ClipEditDraft ForParts(EditorParts parts,double position,bool loop,DraftTrack[] tracks)=>
        new(parts.Ranges.Min(r=>r.Start),parts.Ranges.Max(r=>r.End),position,loop,tracks,null,null,parts);

    [JsonIgnore]
    public int StorageVersion => Sounds!=null?NativeSoundsVersion:Sound!=null?NativeSoundVersion:NativeParts!=null?NativePartsVersion:Ranges is { Length: > 1 } ? MultiRangeVersion : Version;

    /// <summary>The kept ranges, chronological; a version-1 draft keeps Start..End.</summary>
    [JsonIgnore]
    public IReadOnlyList<MediaRange> KeptRanges => NativeParts!=null?NativeParts.Ranges:Ranges is { Length: > 0 } ranges ? ranges : [new(Start, End)];

    [JsonIgnore]
    public double KeptDuration => MediaRanges.TotalDuration(KeptRanges);

    [JsonIgnore]
    public bool IsValid =>
        double.IsFinite(Start) && double.IsFinite(End) && double.IsFinite(Position) &&
        Start >= 0 && End > Start && Position >= 0 &&
        (Sound==null||Sounds==null&&NativeParts!=null&&Sound.Valid()&&!Sound.Muted&&!EditorSound.IsVideoFile(Sound.Source.Path))&&
        (Sounds==null||Sound==null&&NativeParts!=null&&Sounds.Length>0&&EditorSound.ValidCollection(Sounds))&&
        (NativeParts==null||Ranges==null&&Crop==null&&NativeParts.Validate()==null&&
            Math.Abs(NativeParts.Ranges.Min(r=>r.Start)-Start)<=BoundTolerance&&
            Math.Abs(NativeParts.Ranges.Max(r=>r.End)-End)<=BoundTolerance)&&
        (Ranges == null || MediaRanges.IsValid(Ranges) &&
            Math.Abs(Ranges[0].Start - Start) <= BoundTolerance && Math.Abs(Ranges[^1].End - End) <= BoundTolerance) &&
        Tracks is { Length: <= 128 } && Tracks.All(track => track is { Index: >= 0, Volume: >= 0 and <= 2, Name.Length: <= 256 }) &&
        Tracks.Select(track => track.Index).Distinct().Count() == Tracks.Length &&
        (Crop == null || double.IsFinite(Crop.X) && double.IsFinite(Crop.Y) &&
            double.IsFinite(Crop.Width) && double.IsFinite(Crop.Height) &&
            Crop.X >= 0 && Crop.Y >= 0 && Crop.Width > 0 && Crop.Height > 0 && Crop.Aspect >= 0);

    public string Serialize() => JsonSerializer.Serialize(this);
}

/// <summary>Gallery summary of a draft: outer bounds plus, for several ranges, the summed kept duration.</summary>
internal readonly record struct ClipDraftRange(FileStamp Source, double Start, double End, double? KeptDuration = null)
{
    public double SelectedDuration => KeptDuration ?? End - Start;
}
internal sealed record StoredClipDraft(string Payload, ClipEditDraft? State);

internal static class PendingReplayDrafts
{
    // The archive worker has verified the copy and sealed the pending source to new readers.
    internal static void Migrate(ReplayArchiveJob job, MediaSource published, CancellationToken token) =>
        PersonalLibrary.Current.RebindPendingDraft(job.Original, published, token);
}

internal sealed partial class LibraryIndex
{
    private const string MatchDraft = "file_id=$id AND created_ticks=$created AND modified_ticks=$modified AND bytes=$bytes";

    private static (string, object?)[] DraftKey(FileStamp stamp) =>
        [("$id", stamp.Identity), ("$created", stamp.Created), ("$modified", stamp.Modified), ("$bytes", stamp.Bytes)];

    internal Task<StoredClipDraft?> ReadEditDraftAsync(string path, FileStamp expected) =>
        Run<StoredClipDraft?>(default, _ =>
        {
            using var source = OpenDraftSource(path, expected);
            using var connection = _database.Open();
            using var query = Command(connection, null,
                $"SELECT version,payload FROM edit_drafts WHERE {MatchDraft};", DraftKey(expected));
            using var reader = query.ExecuteReader();
            if (!reader.Read()) return null;
            if (!ClipEditDraft.IsKnownVersion(reader.GetInt32(0)))
                throw new InvalidDataException($"This edit draft was saved by a newer version of {AppProfile.Name}.");
            string payload = reader.GetString(1);
            ClipEditDraft? state = null;
            try
            {
                if (payload.Length <= 128 * 1024 && JsonSerializer.Deserialize<ClipEditDraft>(payload) is { IsValid: true } parsed &&
                    parsed.StorageVersion==reader.GetInt32(0))
                    state = parsed;
            }
            catch (JsonException) { }
            return new(payload, state);
        });

    internal Task SaveEditDraftAsync(string path, FileStamp expected, string? previous, ClipEditDraft? draft, CancellationToken token = default) =>
        Run(token, cancellation =>
        {
            // Hold a read lease during the transaction, fencing a concurrent source replacement.
            using var source = OpenDraftSource(path, expected);
            cancellation.ThrowIfCancellationRequested();
            if (draft is { IsValid: false }) throw new ArgumentException("The edit draft is invalid.");
            using var connection = _database.Open();
            using var transaction = connection.BeginTransaction();
            var key = DraftKey(expected);
            using (var query = Command(connection, transaction,
                $"SELECT version,payload FROM edit_drafts WHERE {MatchDraft};", key))
            using (var reader = query.ExecuteReader())
            {
                bool exists = reader.Read();
                if ((exists ? reader.GetString(1) : null) != previous ||
                    (exists && (!ClipEditDraft.IsKnownVersion(reader.GetInt32(0))||
                        (reader.GetInt32(0) is ClipEditDraft.NativePartsVersion or ClipEditDraft.NativeSoundVersion or ClipEditDraft.NativeSoundsVersion)&&draft?.NativeParts==null)))
                    throw new LibraryConflictException("The saved edits changed. Reopen the clip to load them.");
            }

            if (draft == null)
                Execute(connection, transaction, $"DELETE FROM edit_drafts WHERE {MatchDraft};", key);
            else
                Execute(connection, transaction, """
                    INSERT INTO edit_drafts(file_id,created_ticks,modified_ticks,bytes,version,start,end,payload)
                    VALUES($id,$created,$modified,$bytes,$version,$start,$end,$payload)
                    ON CONFLICT DO UPDATE SET version=excluded.version,start=excluded.start,end=excluded.end,payload=excluded.payload;
                    """, [.. key, ("$version", draft.StorageVersion), ("$start", draft.Start), ("$end", draft.End), ("$payload", draft.Serialize())]);
            cancellation.ThrowIfCancellationRequested();
            transaction.Commit();
            return true;
        });

    internal void RebindPendingDraft(MediaSource original, MediaSource published, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (original.Stamp == published.Stamp) return;
        using var connection = _database.Open();
        var key = DraftKey(original.Stamp);
        // No write lock on the normal (unedited) save path. A retry after a successful
        // rebind also finds nothing here, even if the original was already retired.
        using (var query = Command(connection, null, $"SELECT 1 FROM edit_drafts WHERE {MatchDraft};", key))
            if (query.ExecuteScalar() == null) return;

        using var source = OpenDraftSource(original.Path, original.Stamp);
        using var destination = OpenDraftSource(published.Path, published.Stamp);
        using var transaction = connection.BeginTransaction();
        // Move the exact draft, including native Parts and sound data, atomically.
        // A competing destination draft must block retirement, never be overwritten.
        Execute(connection, transaction, $"""
            UPDATE OR ABORT edit_drafts SET file_id=$newId,created_ticks=$newCreated,
                modified_ticks=$newModified,bytes=$newBytes WHERE {MatchDraft};
            """, [.. key, ("$newId", published.Stamp.Identity), ("$newCreated", published.Stamp.Created),
                ("$newModified", published.Stamp.Modified), ("$newBytes", published.Stamp.Bytes)]);
        token.ThrowIfCancellationRequested();
        transaction.Commit();
    }

    // NTFS may tunnel creation time on a verified rename. Preserve the old draft,
    // and never overwrite a draft already saved against the restored exact stamp.
    internal Task RebindRestoredDraftAsync(string path, FileStamp original, FileStamp restored, CancellationToken token) =>
        Run(token, cancellation =>
        {
            if (!original.MatchesPublishedRename(restored)) throw new IOException("Restored source identity changed.");
            using var source = OpenDraftSource(path,restored);
            if (original == restored) return true;
            using var connection = _database.Open();
            using var transaction = connection.BeginTransaction();
            Execute(connection,transaction,$"""
                INSERT INTO edit_drafts(file_id,created_ticks,modified_ticks,bytes,version,start,end,payload)
                SELECT $id,$newCreated,$modified,$bytes,version,start,end,payload FROM edit_drafts
                WHERE {MatchDraft} AND version IN ($v1,$v2,$v3,$v4,$v5)
                ON CONFLICT DO NOTHING;
                """,[.. DraftKey(original),("$newCreated",restored.Created),("$v1",ClipEditDraft.Version),("$v2",ClipEditDraft.MultiRangeVersion),("$v3",ClipEditDraft.NativePartsVersion),("$v4",ClipEditDraft.NativeSoundVersion),("$v5",ClipEditDraft.NativeSoundsVersion)]);
            cancellation.ThrowIfCancellationRequested();
            transaction.Commit();
            return true;
        });

    internal static double? MultiRangeKeptDuration(string payload)
    {
        try
        {
            return payload.Length <= 128 * 1024 && JsonSerializer.Deserialize<ClipEditDraft>(payload) is { IsValid: true } draft
                ? draft.KeptDuration : null;
        }
        catch (JsonException) { return null; }
    }

    private static Microsoft.Win32.SafeHandles.SafeFileHandle OpenDraftSource(string path, FileStamp expected)
    {
        if (expected.Identity == null || ClipLibrary.IsMomentsPath(path) ||
            LibraryFiles.InspectPath(path, directory: false) != ClipAvailability.Available)
            throw new IOException("A stable source identity is unavailable for this clip.");
        var handle = LibraryFiles.OpenMedia(path);
        try
        {
            if (LibraryFiles.ReadStamp(handle) != expected)
                throw new IOException("The source file changed. Reopen the clip before saving its edits.");
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    // The Gallery already has the cheap file facts. Resolve native identities only for
    // cards that might have a draft, with one bounded SQL query per page of candidates.
    internal Task<Dictionary<string, ClipDraftRange>> ReadDraftRangesAsync(IReadOnlyList<ClipItem> clips, CancellationToken token) =>
        Run(token, cancellation =>
        {
            var ranges = new Dictionary<string, ClipDraftRange>(StringComparer.OrdinalIgnoreCase);
            if (clips.Count == 0 || !File.Exists(_database.PathName)) return ranges;
            using var connection = _database.Open();
            foreach (var batch in clips.Chunk(256))
            {
                cancellation.ThrowIfCancellationRequested();
                string stamps = JsonSerializer.Serialize(batch.Select(clip =>
                    new[] { clip.File.CreationTimeUtc.Ticks, clip.File.LastWriteTimeUtc.Ticks, clip.Size }));
                using var candidates = Command(connection, null, """
                    SELECT DISTINCT stamp.key FROM json_each($stamps) stamp JOIN edit_drafts draft
                    ON draft.created_ticks=stamp.value ->> 0 AND draft.modified_ticks=stamp.value ->> 1 AND draft.bytes=stamp.value ->> 2
                    WHERE draft.version IN ($version,$multi,$parts,$sound,$sounds);
                    """, ("$stamps", stamps), ("$version", ClipEditDraft.Version), ("$multi", ClipEditDraft.MultiRangeVersion),("$parts",ClipEditDraft.NativePartsVersion),("$sound",ClipEditDraft.NativeSoundVersion),("$sounds",ClipEditDraft.NativeSoundsVersion));
                using var rows = candidates.ExecuteReader();
                while (rows.Read())
                {
                    cancellation.ThrowIfCancellationRequested();
                    var clip = batch[rows.GetInt32(0)];
                    if (ClipLibrary.IsMomentsPath(clip.Path)) continue;
                    try
                    {
                        using var file = LibraryFiles.OpenMedia(clip.Path);
                        var stamp = LibraryFiles.ReadStamp(file);
                        using var query = Command(connection, null,
                            $"SELECT start,end,version,payload FROM edit_drafts WHERE {MatchDraft} AND version IN ({ClipEditDraft.Version},{ClipEditDraft.MultiRangeVersion},{ClipEditDraft.NativePartsVersion},{ClipEditDraft.NativeSoundVersion},{ClipEditDraft.NativeSoundsVersion});", DraftKey(stamp));
                        using var range = query.ExecuteReader();
                        if (!range.Read()) continue;
                        double start = range.GetDouble(0), end = range.GetDouble(1);
                        if (!double.IsFinite(start) || !double.IsFinite(end) || start < 0 || end <= start) continue;
                        // Only multi-range drafts need the payload, for the summed kept duration.
                        double? kept = range.GetInt32(2) != ClipEditDraft.Version
                            ? MultiRangeKeptDuration(range.GetString(3)) : null;
                        ranges[clip.Path] = new(stamp, start, end, kept);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
            return ranges;
        });
}
