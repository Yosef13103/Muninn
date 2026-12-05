using System.Buffers.Binary;
using System.Globalization;
using System.Diagnostics;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;

namespace QuickClip.Recording;

internal static class StandardReplayPublication
{
    internal enum Stage { NativeSave, Permission, StagingFlush, Rename, ProofValidation, ProofRegistration }

    // Per-save, opt-in timing; no path strings and no per-packet instrumentation.
    internal sealed class Timing
    {
        private readonly Func<long> _timestamp;
        private long _last;
        internal Timing(Func<long>? timestamp = null)
        {
            _timestamp = timestamp ?? Stopwatch.GetTimestamp;
            _last = _timestamp();
        }
        // Capture the durable media boundary, before optional proof registration.
        internal long? DurableRenameAtTick { get; private set; }
        internal double ProofValidationMs { get; private set; }
        internal double StagingFlushMs { get; private set; }
        internal double RenameMs { get; private set; }
        internal double ProofRegistrationMs { get; private set; }
        private double Lap()
        {
            long now = _timestamp();
            double elapsed = Stopwatch.GetElapsedTime(_last, now).TotalMilliseconds;
            _last = now;
            return elapsed;
        }
        internal void ProofValidated() => ProofValidationMs = Lap();
        internal void Flushed() => StagingFlushMs = Lap();
        internal void Renamed()
        {
            RenameMs = Lap();
            DurableRenameAtTick = _last;
        }
        internal void Finished() => ProofRegistrationMs = Lap();
    }

    // Mirrors the native ReplayUnion header (see ReplayUnion.cpp ReadProof).
    // This is a bounded structural check only; the native reader stays authoritative.
    private const ulong LegacyProofMagic = 0x32304e554c504351UL;
    private const ulong ProofMagic = 0x33304e554c504351UL;
    private const int ProofHeaderBytes = 40;
    private const int MaxProofStreams = 1 + 17;
    private const long MaxTimelineUs = 604_800_000_000;
    private const long MaxProofHistoryBytes = sizeof(int) + 2L * (MaxProofStreams - 1) * (64 + sizeof(int) + 4096);
    private const int CorEIo = unchecked((int)0x80131620);

    // Path-free, bounded diagnostic text: stage, exception type and HRESULT only.
    // Exception messages can carry private paths and are never included.
    internal static string Describe(Stage stage, Exception? ex)
    {
        string name = stage switch
        {
            Stage.NativeSave => "native-save",
            Stage.Permission => "permission",
            Stage.StagingFlush => "staging-flush",
            Stage.Rename => "rename",
            Stage.ProofValidation => "proof-validation",
            Stage.ProofRegistration => "proof-registration",
            _ => "unknown",
        };
        string reason = ex == null ? "refused"
            : ex.GetType().Name + " 0x" + ex.HResult.ToString("X8", CultureInfo.InvariantCulture);
        return "Replay publish stage " + name + ": " + reason;
    }

    internal static bool IsPermissionRefusal(Exception ex) =>
        ex.GetType() == typeof(IOException) && ex.HResult == CorEIo;

    internal static bool ProofShapeValid(string path, long expectedBytes)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return ProofShapeValid(file, expectedBytes);
    }

    private static bool ProofShapeValid(Stream file, long expectedBytes)
    {
        if (file.Length != expectedBytes || file.Length < ProofHeaderBytes) return false;
        Span<byte> h = stackalloc byte[ProofHeaderBytes];
        file.ReadExactly(h);
        ulong magic = BinaryPrimitives.ReadUInt64LittleEndian(h);
        long session = BinaryPrimitives.ReadInt64LittleEndian(h[8..]);
        long epoch = BinaryPrimitives.ReadInt64LittleEndian(h[16..]);
        long startUs = BinaryPrimitives.ReadInt64LittleEndian(h[24..]);
        int streams = BinaryPrimitives.ReadInt32LittleEndian(h[32..]);
        int packets = BinaryPrimitives.ReadInt32LittleEndian(h[36..]);
        if ((magic != ProofMagic && magic != LegacyProofMagic) || session <= 0 || epoch <= 0 ||
            startUs < 0 || startUs > MaxTimelineUs || streams <= 0 || streams > MaxProofStreams ||
            packets <= 0 || packets > 1_000_000)
            return false;
        long regular = ProofHeaderBytes + streams * 8L + packets * 64L;
        long extra = expectedBytes - regular;
        if (magic == LegacyProofMagic) return extra == 0;
        if (extra < sizeof(int) || extra > MaxProofHistoryBytes) return false;
        // V3 always has a history count; native validation owns packet semantics.
        file.Position = regular;
        Span<byte> field = stackalloc byte[sizeof(int)];
        file.ReadExactly(field);
        int count = BinaryPrimitives.ReadInt32LittleEndian(field);
        if (count < 0 || count > 2 * (streams - 1) || count > 1_000_000 - packets) return false;
        for (int i = 0; i < count; i++)
        {
            if (file.Length - file.Position < 64 + sizeof(int)) return false;
            file.Position += 64;
            file.ReadExactly(field);
            int size = BinaryPrimitives.ReadInt32LittleEndian(field);
            if (size <= 0 || size > 4096 || size > file.Length - file.Position) return false;
            file.Position += size;
        }
        return file.Position == file.Length;
    }

    /// <summary>Legacy form for fixtures whose proof was staged beside the media.</summary>
    internal static string Publish(ReplaySaveReceipt staged, string directory, string stem,
        Func<bool> authorized, object gate, ReplaySegmentCatalog catalog,
        CaptureEngine.ProofOwnership proofOwnership = default) =>
        Publish(staged, directory, stem, authorized, gate, catalog, proofOwnership,
            SharedReplayStore.ProofPath(staged.Path));

    /// <summary>Publish a staged standard MKV. Proof ownership is the native creation identity
    /// (<paramref name="proofOwnership"/>), never the existence of a file at the proof path: an
    /// absent, refused or mismatched identity publishes the media alone and never reads, moves or
    /// deletes the path occupant. Proof failure never fails or removes the media.
    /// <paramref name="stagedProofPath"/> is the path given to native: a private proof of
    /// <paramref name="catalog"/> is registered in place, the exact adjacent scratch proof is renamed
    /// beside the media, and any other path is never read or registered. An owned proof that is not
    /// registered is removed by identity only.</summary>
    internal static string Publish(ReplaySaveReceipt staged, string directory, string stem,
        Func<bool> authorized, object gate, ReplaySegmentCatalog? catalog,
        CaptureEngine.ProofOwnership proofOwnership, string? stagedProofPath, Timing? timing = null)
    {
        // Where the file this save created currently is; changes only after a verified rename.
        string? ownedProofPath = stagedProofPath;
        bool privateProof = false;
        bool proofValid = false;
        bool registered = false;
        FileStamp? mediaStamp = null;
        try
        {
            try
            {
                mediaStamp = MediaSource.Capture(staged.Path).Stamp;
            }
            catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExportException)
            {
                // Packet evidence is optional for an independent original; the media path decides below.
                mediaStamp = null;
            }
            privateProof = stagedProofPath != null && catalog?.IsPrivateProof(stagedProofPath) == true;
            bool recognized = privateProof || string.Equals(stagedProofPath,
                SharedReplayStore.ProofPath(staged.Path), StringComparison.Ordinal);
            if (proofOwnership.Created && recognized)
            {
                try
                {
                    // Validate the exact created file through a handle bound to its native identity.
                    using var owned = OpenOwnedProof(stagedProofPath!, proofOwnership, requireComplete: true);
                    proofValid = owned != null && ProofShapeValid(owned, proofOwnership.Bytes);
                }
                catch (Exception ex) when (LibraryFiles.IsAccessError(ex) ||
                    ex is ArgumentException or NotSupportedException or InvalidOperationException)
                {
                    proofValid = false;
                }
                if (!proofValid) Log.Essential(DiagnosticCategory.Library, Describe(Stage.ProofValidation, null));
            }
            else if (proofOwnership.Created ||
                proofOwnership.Kind is CaptureEngine.ProofOwnershipStatus.Refused or CaptureEngine.ProofOwnershipStatus.Orphaned)
            {
                // A refused collision is a foreign occupant: never captured, moved or deleted.
                Log.Essential(DiagnosticCategory.Library, Describe(Stage.ProofValidation, null));
            }

            timing?.ProofValidated();
            try
            {
                using var file = new FileStream(staged.Path, FileMode.Open, FileAccess.Write, FileShare.None);
                file.Flush(flushToDisk: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Essential(DiagnosticCategory.Library, Describe(Stage.StagingFlush, ex));
                throw;
            }
            timing?.Flushed();
            string path;
            try
            {
                // A superseded original keeps its catalog path for proof and Undo,
                // even while its media lives in storage. Avoid reusing a proof name.
                path = ClipNaming.Publish(staged.Path, directory, stem, ".mkv", authorized, gate,
                    reservedName: proofValid && catalog != null ? catalog.HasRegisteredStandardPath : null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Log.Essential(DiagnosticCategory.Library,
                    Describe(IsPermissionRefusal(ex) ? Stage.Permission : Stage.Rename, ex));
                throw;
            }
            timing?.Renamed();
            if (!proofValid || catalog == null || stagedProofPath == null ||
                mediaStamp is not { Identity: not null })
                return path;

            // From here on the media is published; no optional proof failure may fail it.
            try
            {
                FileStamp createdStamp;
                using (var owned = OpenOwnedProof(stagedProofPath, proofOwnership, requireComplete: true))
                {
                    if (owned == null || !ProofShapeValid(owned, proofOwnership.Bytes))
                        throw new IOException("The exact staged proof could not be validated.");
                    // Bind the stronger library identity to the already verified native handle.
                    createdStamp = LibraryFiles.ReadStamp(owned);
                }
                string proofPath = stagedProofPath;
                if (!privateProof)
                {
                    // Shared exact-stamp sibling rename reopens and verifies under an exclusive handle.
                    // Its physical-volume destination avoids a mutable drive mapping.
                    string finalProof = SharedReplayStore.ProofPath(path);
                    if (!LibraryFiles.TryRenameVerifiedSibling(proofPath, createdStamp, finalProof))
                        throw new IOException("The exact staged proof could not be published.");
                    ownedProofPath = proofPath = finalProof;
                }
                var publishedProof = MediaSource.Capture(proofPath);
                var publishedMedia = MediaSource.Capture(path);
                // A private proof never moves, so its stamp must be unchanged.
                bool proofUnchanged = privateProof
                    ? publishedProof.Stamp == createdStamp
                    : createdStamp.MatchesPublishedRename(publishedProof.Stamp);
                if (proofUnchanged && mediaStamp.Value.MatchesPublishedRename(publishedMedia.Stamp))
                {
                    using var reads = MediaSource.HoldVerifiedReads([publishedMedia, publishedProof]);
                    registered = catalog.Register(staged with { Path = path }, publishedProof, publishedMedia.Stamp, standard: true) != null;
                }
                if (!registered)
                    Log.Essential(DiagnosticCategory.Library, Describe(Stage.ProofRegistration, null));
            }
            catch (Exception ex) when (LibraryFiles.IsAccessError(ex) || ex is ExportException or
                Microsoft.Data.Sqlite.SqliteException or InvalidDataException or ArgumentException or
                OverflowException or InvalidOperationException or FormatException or NotSupportedException)
            {
                Log.Essential(DiagnosticCategory.Library, Describe(Stage.ProofRegistration, ex));
            }
            return path;
        }
        finally
        {
            try
            {
                // An unregistered proof is never read. Remove only the exact file this save
                // created; a foreign or replaced occupant never matches. The media is kept.
                if (!registered && ownedProofPath != null && proofOwnership.Owned)
                    TryDeleteOwnedProof(ownedProofPath, proofOwnership);
            }
            catch (Exception ex) when (LibraryFiles.IsAccessError(ex) ||
                ex is ArgumentException or NotSupportedException)
            {
                Log.Essential(DiagnosticCategory.Library, Describe(Stage.ProofRegistration, ex));
            }
            finally { timing?.Finished(); }
        }
    }

    // ---- Exact proof ownership primitives (handle identity, never pathname). ----

    private const uint GenericRead = 0x80000000, DeleteAccess = 0x00010000, ReadAttributes = 0x0080;
    private const uint ShareRead = 0x1, OpenExisting = 3, OpenReparsePoint = 0x00200000;
    private const int FileDispositionInfoClass = 4;

    [global::System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = global::System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path, uint access, uint share,
        IntPtr security, uint disposition, uint flags, IntPtr template);
    [global::System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, int infoClass, byte[] info, uint size);

    /// <summary>Describe the exact file behind a handle as a native-style created ownership.
    /// Used by fixtures that model native creation; production ownership comes from native.</summary>
    internal static bool TryDescribeCreatedProof(Microsoft.Win32.SafeHandles.SafeFileHandle file, out CaptureEngine.ProofOwnership owned)
    {
        owned = default;
        if (!TryReadProofFile(file, out var current)) return false;
        owned = current;
        return true;
    }

    private static bool MatchesOwned(Microsoft.Win32.SafeHandles.SafeFileHandle file, in CaptureEngine.ProofOwnership owned) =>
        TryReadProofFile(file, out var current) && current.VolumeSerial == owned.VolumeSerial &&
        current.FileIdLow == owned.FileIdLow && current.FileIdHigh == owned.FileIdHigh && current.Bytes == owned.Bytes;

    /// <summary>Full identity and exact size of a plain file behind a handle. False for a directory,
    /// a reparse point or anything whose identity, attributes or length cannot be read.</summary>
    private static bool TryReadProofFile(Microsoft.Win32.SafeHandles.SafeFileHandle file, out CaptureEngine.ProofOwnership current)
    {
        current = default;
        if (file.IsInvalid || !LibraryFiles.TryReadFileId(file, out var volume, out var low, out var high)) return false;
        try
        {
            if ((File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return false;
            current = new CaptureEngine.ProofOwnership
            {
                Status = (int)CaptureEngine.ProofOwnershipStatus.Created,
                VolumeSerial = volume,
                FileIdLow = low,
                FileIdHigh = high,
                Bytes = RandomAccess.GetLength(file),
            };
            return true;
        }
        catch (Exception ex) when (LibraryFiles.IsAccessError(ex)) { return false; }
    }

    /// <summary>Open the exact created proof. No write/delete sharing: while held, the file can be
    /// neither modified, renamed nor replaced. Null when the path occupant is not that file.</summary>
    internal static Microsoft.Win32.SafeHandles.SafeFileHandle? OpenOwnedProof(string path,
        in CaptureEngine.ProofOwnership owned, bool requireComplete)
    {
        if (requireComplete ? !owned.Created : !owned.Owned) return null;
        if (requireComplete && owned.Bytes is <= ProofHeaderBytes or > 64_001_000) return null;
        if (ClipLibrary.IsMomentsPath(path) || LibraryFiles.InspectPath(path, directory: false) != ClipAvailability.Available)
            return null;
        var file = CreateFileW(path, GenericRead | DeleteAccess | ReadAttributes, ShareRead, IntPtr.Zero,
            OpenExisting, OpenReparsePoint, IntPtr.Zero);
        if (file.IsInvalid || !MatchesOwned(file, owned))
        {
            file.Dispose();
            return null;
        }
        return file;
    }

/// <summary>Validate the proof shape through a held exact handle without transferring it.</summary>
    internal static bool ProofShapeValid(Microsoft.Win32.SafeHandles.SafeFileHandle owned, long expectedBytes)
    {
        using var alias = new Microsoft.Win32.SafeHandles.SafeFileHandle(owned.DangerousGetHandle(), ownsHandle: false);
        using var input = new FileStream(alias, FileAccess.Read, bufferSize: 4096);
        try { return ProofShapeValid(input, expectedBytes); }
        catch (EndOfStreamException) { return false; }
    }

/// <summary>Delete only the exact file this save created (complete or orphaned).
    /// A foreign, replaced, truncated or extended occupant is never deleted.</summary>
    internal static bool TryDeleteOwnedProof(string path, in CaptureEngine.ProofOwnership owned)
    {
        using var file = OpenOwnedProof(path, owned, requireComplete: false);
        return file != null && SetFileInformationByHandle(file, FileDispositionInfoClass, [1, 0, 0, 0], 4);
    }
}
