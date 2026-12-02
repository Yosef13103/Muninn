using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using QuickClip.Discovery;
using QuickClip.Library;

namespace QuickClip.Updates;

/// <summary>
/// Explicit inputs for an offline copy of an earlier QuickClip Personal profile. Nothing is resolved from the running
/// profile, environment variables, registry or known folders: every location is supplied by the caller.
/// </summary>
internal sealed record PersonalProfileMigrationRequest
{
    /// <summary>The legacy roaming settings folder (holds settings.json).</summary>
    public required string SourceSettingsDirectory { get; init; }
    /// <summary>The legacy local folder (holds library\clips.sqlite3, clip-details, journals).</summary>
    public required string SourceLocalDirectory { get; init; }
    /// <summary>The legacy build's default clip folder, written into settings only when ClipsFolder was never saved.</summary>
    public required string LegacyDefaultClipsDirectory { get; init; }
    /// <summary>The legacy build's default shared-copies folder. Only inspected; never copied.</summary>
    public required string LegacySharedDirectory { get; init; }
    /// <summary>An existing, disposable folder. A new, absent stage folder is created directly inside it.</summary>
    public required string StagingRoot { get; init; }
    /// <summary>Where a future activation would place settings. Only inspected, never written.</summary>
    public string? TargetSettingsDirectory { get; init; }
    /// <summary>Where a future activation would place local data. Only inspected, never written.</summary>
    public string? TargetLocalDirectory { get; init; }
    /// <summary>The caller has verified that the legacy app, its update worker and Setup are not running.</summary>
    public bool SourceQuiescenceConfirmed { get; init; }
    /// <summary>The caller has resolved legacy Windows startup, Explorer and installer registrations. Not inspected here.</summary>
    public bool LegacyRegistrationsConfirmedResolved { get; init; }
}

internal sealed record PersonalProfileMigrationFile(string Path, long Bytes, string Sha256);
internal sealed record PersonalProfileMigrationItem(string Area, string Name, string Disposition, string? Note);
internal sealed record PersonalProfileMigrationLibrary(bool Present, int SchemaVersion, bool IncludedWriteAheadLog,
    int RootCount, Dictionary<string, long> TableRows);

internal sealed record PersonalProfileMigrationManifest(
    int FormatVersion, string StageId, DateTimeOffset CreatedUtc, string Scope,
    bool SourceQuiescenceConfirmed, bool SourceUnchanged, bool ActivationBlocked,
    string[] Blockers, string[] Warnings, bool ClipsFolderMaterialized, string[] UnsupportedSettings,
    PersonalProfileMigrationLibrary Library, PersonalProfileMigrationItem[] Items, PersonalProfileMigrationFile[] Files);

internal sealed record PersonalProfileMigrationStage(string StageDirectory, PersonalProfileMigrationManifest Manifest);

internal sealed class PersonalProfileMigrationException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Stages a verified, offline copy of a legacy Personal profile into a new folder under a caller-supplied disposable
/// root, using Muninn's portable layout (settings\, local\). This is staging only: nothing is activated, no media is
/// moved, no OS state is read or written, and the source is opened read-only and must not change. Known files whose
/// format Muninn reads unchanged are copied after validation; every other entry, unresolved journal or unsupported
/// setting is recorded as an activation blocker.
/// </summary>
internal static class PersonalProfileMigration
{
    internal const int FormatVersion = 1;
    internal const string StagePrefix = "muninn-profile-stage-";
    internal const string MarkerName = ".muninn-migration-stage";
    internal const string ManifestName = "migration-manifest.json";
    internal const string Scope = "Offline staged copy only. Not activated; media, OS registrations, installer and " +
        "update state are not migrated.";

    private const int LibraryApplicationId = 0x51434C49; // Must equal LibraryDatabase's private ApplicationId (QCLI).
    private const long MaxSettingsBytes = 4 * 1024 * 1024;
    private const long MaxGameProfileBytes = 1024 * 1024;   // GameProfileStore.MaxFileBytes
    private const long MaxDetailBytes = 1024 * 1024;
    private const long MaxRecoveryBytes = 256 * 1024;       // EditorRecovery.MaxBytes
    private const long MaxManifestBytes = 16 * 1024 * 1024;

    private static readonly Regex HashedJson = new("^[0-9A-F]{64}\\.json$", RegexOptions.CultureInvariant);
    private static readonly Regex HashedJsonLeftover = new("^[0-9A-F]{64}\\.json\\.[0-9a-f]{32}\\.tmp$", RegexOptions.CultureInvariant);
    private static readonly Regex SettingsLeftover = new("^(settings\\.json\\.[0-9a-f]{32}|\\.game-profiles-[0-9a-f]{32})\\.tmp$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly JsonDocumentOptions StrictJson = new() { MaxDepth = 64 };
    private static readonly JsonSerializerOptions ManifestJson = new() { WriteIndented = true };

    // Keys that AppSettings.Parse reads from older files even though they are no longer properties.
    private static readonly string[] LegacyHandledSettings = ["AuthorizedGameDisplay", "AllowGameDisplayFollowing", "MinimizeToTray"];

    private static readonly ImmutableHashSet<string> KnownSettings = typeof(AppSettings)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.GetMethod?.IsPublic == true && p.SetMethod?.IsPublic == true &&
            p.GetCustomAttribute<JsonIgnoreAttribute>() is not { Condition: JsonIgnoreCondition.Always })
        .Select(p => p.Name).Concat(LegacyHandledSettings).ToImmutableHashSet(StringComparer.Ordinal);

    // In-flight transactions owned by the legacy app. They must be resolved by it, never replayed by Muninn.
    private static readonly string[] Journals =
        ["media-staging", "editor-replacements", "native-trash", "share-retention", "replay-timeline"];
    private static readonly string[] Regenerable = ["thumbs", "diagnostics", "native-qualification", "quickclip-errors.log"];

    public static PersonalProfileMigrationStage Stage(PersonalProfileMigrationRequest request, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.SourceQuiescenceConfirmed)
            throw new PersonalProfileMigrationException(
                "Confirm that the legacy application, its update worker and Setup are closed before staging.");
        var paths = Locations.From(request);
        token.ThrowIfCancellationRequested();
        string before = Fingerprint(paths);
        var (directory, id) = CreateStage(paths.StagingRoot);
        var work = new Work(paths, directory, id, request);
        try
        {
            work.Run(token);
            if (Fingerprint(paths) != before)
                throw new PersonalProfileMigrationException("The legacy profile changed during staging. Close the legacy application and retry.");
            work.ReleaseLocks();
            var manifest = work.WriteManifest();
            return new(directory, manifest);
        }
        catch (Exception ex)
        {
            work.ReleaseLocks();
            string? cleanup = TryRemoveOwned(directory, id);
            if (cleanup == null && ex is PersonalProfileMigrationException or OperationCanceledException) throw;
            throw new PersonalProfileMigrationException(
                (ex is PersonalProfileMigrationException ? ex.Message : "Staging failed: " + ex.Message) + (cleanup ?? ""), ex);
        }
    }

    /// <summary>Checks that an owned stage still matches its manifest exactly.</summary>
    public static PersonalProfileMigrationManifest Verify(string stageDirectory)
    {
        string directory = Normalize(stageDirectory, "stage folder");
        string id = RequireOwned(directory);
        string manifestPath = Path.Combine(directory, ManifestName);
        RequireOrdinary(manifestPath);
        PersonalProfileMigrationManifest manifest;
        try
        {
            using var stream = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxManifestBytes) throw new InvalidDataException();
            manifest = JsonSerializer.Deserialize<PersonalProfileMigrationManifest>(stream, ManifestJson) ?? throw new InvalidDataException();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NotSupportedException)
        {
            throw new PersonalProfileMigrationException("The stage manifest is missing or damaged.", ex);
        }
        if (manifest.FormatVersion != FormatVersion || manifest.StageId != id || manifest.Files == null)
            throw new PersonalProfileMigrationException("The stage manifest does not belong to this stage.");
        var expected = new Dictionary<string, PersonalProfileMigrationFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
            if (file?.Path == null || !expected.TryAdd(file.Path, file))
                throw new PersonalProfileMigrationException("The stage manifest lists a file twice.");
        foreach (var file in Entries(directory, recursive: true).OfType<FileInfo>())
        {
            string relative = Path.GetRelativePath(directory, file.FullName);
            if (relative is MarkerName or ManifestName) continue;
            if (!expected.Remove(relative, out var entry) || entry.Bytes != file.Length || entry.Sha256 != Hash(file.FullName))
                throw new PersonalProfileMigrationException("A staged file differs from the stage manifest.");
        }
        if (expected.Count != 0) throw new PersonalProfileMigrationException("A staged file listed in the manifest is missing.");
        return manifest;
    }

    /// <summary>Discards only a verified, completed stage directly under the explicitly supplied staging root.
    /// Retains altered or foreign content for inspection rather than recursively deleting it.</summary>
    public static void Discard(string stagingRoot, string stageDirectory)
    {
        string root = Normalize(stagingRoot, "staging root");
        string directory = Normalize(stageDirectory, "stage folder");
        RequireOrdinary(root);
        if (!Directory.Exists(root) || !string.Equals(Path.GetDirectoryName(directory), root, StringComparison.OrdinalIgnoreCase))
            throw new PersonalProfileMigrationException("The stage is not directly inside the supplied staging root.");
        var manifest = Verify(directory);
        // A candidate or activation authority retains the backup even after rollback. Cleanup of
        // such transactions requires a separate, explicitly authorized retention policy.
        string authority = AuthorityPath(root, manifest.StageId);
        string candidate = Path.Combine(root, "muninn-activation-" + manifest.StageId);
        RequireOrdinary(authority);
        RequireOrdinary(candidate);
        if (Path.Exists(authority) || Path.Exists(candidate))
            throw new PersonalProfileMigrationException("This stage belongs to a retained activation transaction.");
        if (TryRemoveOwned(directory, manifest.StageId) is string failure) throw new PersonalProfileMigrationException(failure.Trim());
    }

    // A portable profile has one publication point: an atomic same-volume directory rename.
    // Default roaming/local installs require a separate cross-directory activation protocol.
    internal sealed record PortableActivation(string TargetRoot, string BackupStage, string Candidate,
        string StageId, string BackupManifestHash, string DirectoryIdentity,
        string? SourceBinding = null, string? SourceFingerprint = null);
    private const string ActivationReceipt = ".muninn-migration-activation.json";

    private static string AuthorityPath(string root, string stageId) =>
        Path.Combine(root, ".muninn-activation-authority-" + stageId + ".json");

    // Bind a receipt to the real directory, not merely its name or copied contents. The
    // underlying filesystem must supply a stable volume/file identifier or we fail closed.
    private static string ReadDirectoryIdentity(string path)
    {
        try
        {
            using var handle = LibraryFiles.OpenSafeDirectory(path);
            return DirectoryIdentity(handle);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PersonalProfileMigrationException("The activation directory identity could not be verified.", ex);
        }
    }

    private static string DirectoryIdentity(SafeFileHandle handle)
    {
        if (!LibraryFiles.TryReadFileId(handle, out ulong volume, out ulong low, out ulong high))
            throw new PersonalProfileMigrationException("The activation directory has no stable filesystem identity.");
        return FormattableString.Invariant($"{volume:X16}:{high:X16}{low:X16}");
    }

    // Publish or quarantine the exact directory whose identity is verified under its rename
    // handle. Never fall back to a pathname move or a cross-volume copy. Hold the checked
    // destination parent open and use its physical volume path, not a mutable drive mapping.
    internal static void MoveVerifiedDirectory(string source, string destination, string expectedIdentity)
    {
        source = Normalize(source, "activation source");
        destination = Normalize(destination, "activation destination");
        RequireOrdinary(source);
        RequireOrdinary(destination);
        if (Within(source, destination) || Within(destination, source) || Path.Exists(destination))
            throw new PersonalProfileMigrationException("The activation rename destination is occupied or overlaps its source.");
        try
        {
            const uint DeleteAndReadAttributes = 0x00010080;
            const uint ListAndReadAttributes = 0x81;
            const uint OpenReparsePointAndBackup = 0x02200000;
            // Attribute-only access does not participate in ordinary file sharing checks.
            // Request directory listing access to deny concurrent rename of this parent.
            using var parent = LibraryFiles.CreateFileW(Path.GetDirectoryName(destination)!,
                ListAndReadAttributes, 3, IntPtr.Zero, 3, OpenReparsePointAndBackup, IntPtr.Zero);
            if (parent.IsInvalid)
                throw new PersonalProfileMigrationException("Unable to acquire the activation destination parent handle.");
            var parentAttributes = File.GetAttributes(parent);
            if ((parentAttributes & FileAttributes.Directory) == 0 || LibraryFiles.IsUnavailable(parentAttributes) ||
                (parentAttributes & FileAttributes.ReparsePoint) != 0)
                throw new PersonalProfileMigrationException("The activation destination parent changed.");
            // Do not share DELETE or WRITE: another process cannot exchange the opened directory
            // between the identity check and the rename syscall.
            using var handle = LibraryFiles.CreateFileW(source, DeleteAndReadAttributes, 1, IntPtr.Zero,
                3, OpenReparsePointAndBackup, IntPtr.Zero);
            if (handle.IsInvalid)
                throw new PersonalProfileMigrationException("Unable to acquire the activation directory rename handle.");
            var attributes = File.GetAttributes(handle);
            if ((attributes & FileAttributes.Directory) == 0 || LibraryFiles.IsUnavailable(attributes) ||
                (attributes & FileAttributes.ReparsePoint) != 0 || DirectoryIdentity(handle) != expectedIdentity)
                throw new PersonalProfileMigrationException("The activation directory identity changed.");
            string parentPath = LibraryFiles.StablePath(parent);
            string sourcePath = LibraryFiles.StablePath(handle);
            if (!parentPath.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) ||
                !sourcePath.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetPathRoot(parentPath), Path.GetPathRoot(sourcePath), StringComparison.OrdinalIgnoreCase))
                throw new PersonalProfileMigrationException("The activation rename requires the same verified physical volume.");
            string physicalDestination = Path.Combine(parentPath, Path.GetFileName(destination));
            byte[] name = Encoding.Unicode.GetBytes(physicalDestination);
            int lengthOffset = Marshal.OffsetOf<DirectoryRenameInfo>(nameof(DirectoryRenameInfo.FileNameLength)).ToInt32();
            int nameOffset = Marshal.OffsetOf<DirectoryRenameInfo>(nameof(DirectoryRenameInfo.FileName)).ToInt32();
            byte[] information = new byte[Math.Max(Marshal.SizeOf<DirectoryRenameInfo>(), nameOffset + name.Length + sizeof(char))];
            // Zeroed flags (no replacement) and RootDirectory, byte-counted UTF-16 name.
            BitConverter.GetBytes(name.Length).CopyTo(information, lengthOffset);
            name.CopyTo(information, nameOffset);
            if (!SetFileInformationByHandle(handle, 3, information, (uint)information.Length))
                throw new PersonalProfileMigrationException($"Verified activation directory rename failed (Windows error {Marshal.GetLastWin32Error()}).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PersonalProfileMigrationException("Unable to verify or rename the activation directory.", ex);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DirectoryRenameInfo
    {
        public uint Flags;
        public IntPtr RootDirectory;
        public uint FileNameLength;
        public ushort FileName;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass,
        [In] byte[] information, uint size);

    public static PortableActivation ActivatePortable(PersonalProfileMigrationRequest request,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var paths = Locations.From(request);
        if (paths.TargetSettings == null || paths.TargetLocal == null)
            throw new PersonalProfileMigrationException("Explicit portable activation targets are required.");
        string target = Path.GetDirectoryName(paths.TargetSettings)!;
        if (!paths.TargetSettings.Equals(Path.Combine(target, "settings"), StringComparison.OrdinalIgnoreCase) ||
            !paths.TargetLocal.Equals(Path.Combine(target, "local"), StringComparison.OrdinalIgnoreCase))
            throw new PersonalProfileMigrationException("Activation requires one portable profile root.");
        target = Normalize(target, "portable target");
        foreach (string other in new[] { paths.Settings, paths.Local, paths.Clips, paths.Shared, paths.StagingRoot })
            if (Within(target, other) || Within(other, target))
                throw new PersonalProfileMigrationException("The portable target overlaps another migration location.");
        RequireOrdinary(target);
        if (!Directory.Exists(Path.GetDirectoryName(target)) ||
            !string.Equals(Path.GetPathRoot(target), Path.GetPathRoot(paths.StagingRoot), StringComparison.OrdinalIgnoreCase))
            throw new PersonalProfileMigrationException("Activation requires an absent target, existing parent and same local volume.");

        if (!request.SourceQuiescenceConfirmed || !request.LegacyRegistrationsConfirmedResolved)
            throw new PersonalProfileMigrationException("Migration requires confirmed quiescence and resolved legacy registrations.");
        token.ThrowIfCancellationRequested();
        string binding = SourceBinding(paths);
        string before = Fingerprint(paths);
        if (Path.Exists(target))
        {
            // A verified repeat returns the existing transaction without
            // touching the activated profile, its guide progress or its library.
            var existing = ReadPortableActivation(paths.StagingRoot, target);
            if (existing.SourceBinding != binding || existing.SourceFingerprint != before)
                throw new PersonalProfileMigrationException("The existing activation belongs to a different or changed legacy snapshot.");
            return existing;
        }
        RefuseRetainedAuthority(paths.StagingRoot, target);
        var backup = Stage(request, token);
        var manifest = Verify(backup.StageDirectory);
        if (manifest.ActivationBlocked || !manifest.SourceUnchanged || !manifest.SourceQuiescenceConfirmed)
            throw new PersonalProfileMigrationException("Profile activation blocked. Verified stage retained: " +
                string.Join("; ", manifest.Blockers));
        string candidate = Path.Combine(paths.StagingRoot, "muninn-activation-" + manifest.StageId);
        if (Path.Exists(candidate)) throw new PersonalProfileMigrationException("Activation candidate already exists.");
        Directory.CreateDirectory(candidate);
        var result = new PortableActivation(target, backup.StageDirectory, candidate, manifest.StageId,
            Hash(Path.Combine(backup.StageDirectory, ManifestName)), ReadDirectoryIdentity(candidate), binding, before);
        // Retain the candidate on any failure: never delete unknown data or partially publish.
        try
        {
            RequireOrdinary(candidate);
            if (Entries(candidate, recursive: false).Count != 0)
                throw new PersonalProfileMigrationException("Activation candidate is not empty.");
            Directory.CreateDirectory(Path.Combine(candidate, "settings"));
            Directory.CreateDirectory(Path.Combine(candidate, "local"));
            foreach (var file in manifest.Files)
            {
                token.ThrowIfCancellationRequested();
                string source = Path.Combine(backup.StageDirectory, file.Path);
                string destination = Path.GetFullPath(Path.Combine(candidate, file.Path));
                if (!Within(destination, Path.Combine(candidate, "settings")) &&
                    !Within(destination, Path.Combine(candidate, "local")))
                    throw new PersonalProfileMigrationException("Unexpected staged activation path.");
                RequireOrdinary(source);
                RequireOrdinary(destination);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    input.CopyTo(output);
                    output.Flush(flushToDisk: true);
                }
                if (new FileInfo(destination).Length != file.Bytes || Hash(destination) != file.Sha256)
                    throw new PersonalProfileMigrationException("Activation copy differs from the backup.");
            }
            // Only the published copy is transformed; the backup remains the
            // exact staged legacy settings (including the old recording choice).
            PrepareGuidedActivation(Path.Combine(candidate, "settings", "settings.json"));
            // Run the real library schema upgrader on the isolated candidate, never the source or backup.
            if (manifest.Library.Present)
            {
                string database = Path.Combine(candidate, "local", "library", "clips.sqlite3");
                Dictionary<string, LibraryContentProof.Table> original;
                using (var preUpgrade = OpenDatabase(database))
                    original = LibraryContentProof.Read(preUpgrade, token);
                using var connection = new LibraryDatabase(database).Open();
                if (ReadLibraryVersion(connection) != LibraryDatabase.SchemaVersion ||
                    !Equals(Scalar(connection, "PRAGMA quick_check;"), "ok") ||
                    HasRows(connection, "PRAGMA foreign_key_check;"))
                    throw new PersonalProfileMigrationException("Activated library failed integrity checks.");
                var rows = TableRows(connection);
                if (manifest.Library.TableRows.Any(pair => !rows.TryGetValue(pair.Key, out long count) || count != pair.Value))
                    throw new PersonalProfileMigrationException("Activation changed legacy library row counts.");
                LibraryContentProof.Verify(connection, original, token);
                Execute(connection, "PRAGMA wal_checkpoint(TRUNCATE);");
            }
            // The receipt travels with the candidate. A crash before rename leaves the target absent;
            // after rename the receipt and complete profile appear together.
            byte[] receiptBytes = JsonSerializer.SerializeToUtf8Bytes(result, ManifestJson);
            WriteNew(Path.Combine(candidate, ActivationReceipt), receiptBytes);
            Verify(backup.StageDirectory);
            if (Hash(Path.Combine(backup.StageDirectory, ManifestName)) != result.BackupManifestHash ||
                Fingerprint(paths) != before)
                throw new PersonalProfileMigrationException("The source or backup changed during activation.");
            token.ThrowIfCancellationRequested();
            RequireOrdinary(target);
            Entries(candidate, recursive: true);
            if (ReadDirectoryIdentity(candidate) != result.DirectoryIdentity)
                throw new PersonalProfileMigrationException("The activation candidate identity changed.");
            // Persist an independent, non-overwriting authority before publication. An interrupted
            // rename retains the intent, backup and candidate for explicit recovery.
            WriteNew(AuthorityPath(paths.StagingRoot, manifest.StageId), receiptBytes);
            MoveVerifiedDirectory(candidate, target, result.DirectoryIdentity);
            if (ReadDirectoryIdentity(target) != result.DirectoryIdentity)
                throw new PersonalProfileMigrationException("The published activation directory identity changed.");
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not PersonalProfileMigrationException)
        {
            throw new PersonalProfileMigrationException("Portable activation failed; backup and candidate retained.", ex);
        }
    }

    private static string SourceBinding(Locations paths)
    {
        // Bind idempotence to the actual source directories, not merely a
        // caller-selected name or an identical-looking settings file.
        var values = new[] { paths.Settings, ReadDirectoryIdentity(paths.Settings),
            paths.Local, ReadDirectoryIdentity(paths.Local), paths.Clips, paths.Shared,
            paths.StagingRoot, ReadDirectoryIdentity(paths.StagingRoot) };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(values)));
    }

    private static void RefuseRetainedAuthority(string root, string target)
    {
        int count = 0;
        foreach (string authority in Directory.EnumerateFiles(root, ".muninn-activation-authority-*.json"))
        {
            if (++count > 4096)
                throw new PersonalProfileMigrationException("Too many retained migration transactions; review before activating.");
            var prior = ReadActivationReceipt(authority);
            if (string.Equals(prior.TargetRoot, target, StringComparison.OrdinalIgnoreCase))
                throw new PersonalProfileMigrationException("A retained migration transaction exists for this target. Review recovery or rollback; no automatic reactivation.");
        }
    }

    private static void PrepareGuidedActivation(string settingsFile)
    {
        RequireOrdinary(settingsFile);
        var json = JsonNode.Parse(File.ReadAllText(settingsFile), documentOptions: StrictJson)?.AsObject()
            ?? throw new PersonalProfileMigrationException("The staged settings are missing.");
        json[nameof(AppSettings.RecordingEnabled)] = false;
        json[nameof(AppSettings.ReplayOnboardingCompleted)] = false;
        json[nameof(AppSettings.GuidedSetupStep)] = 0;
        json[nameof(AppSettings.LegacyMigrationReview)] = true;
        // Preserve every other JSON property, including startup preference,
        // explicit grants, hotkeys, paths and game/encoder choices.
        var text = json.ToJsonString(ManifestJson);
        var parsed = AppSettings.Parse(text);
        if (parsed.RecordingEnabled || parsed.ReplayOnboardingCompleted ||
            parsed.GuidedSetupStep != 0 || !parsed.LegacyMigrationReview)
            throw new PersonalProfileMigrationException("The migrated first-run recording gate could not be verified.");
        string staged = settingsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        WriteNew(staged, Encoding.UTF8.GetBytes(text));
        File.Move(staged, settingsFile, overwrite: true);
    }

    // A fresh process can recover the transaction without the original in-memory result.
    // Both locations are explicit caller inputs, not inferred from an untrusted receipt.
    public static PortableActivation ReadPortableActivation(string stagingRoot, string targetRoot)
    {
        string root = Normalize(stagingRoot, "staging root");
        string target = Normalize(targetRoot, "portable target");
        RequireOrdinary(root);
        RequireOrdinary(target);
        if (!Directory.Exists(root) || !Directory.Exists(target) ||
            Within(target, root) || Within(root, target))
            throw new PersonalProfileMigrationException("The staging or activated profile location is invalid.");
        var activation = ReadActivationReceipt(Path.Combine(target, ActivationReceipt));
        if (!Guid.TryParseExact(activation.StageId, "N", out var id) || id.ToString("N") != activation.StageId ||
            activation.TargetRoot != target ||
            activation.BackupStage != Path.Combine(root, StagePrefix + activation.StageId) ||
            activation.Candidate != Path.Combine(root, "muninn-activation-" + activation.StageId))
            throw new PersonalProfileMigrationException("Activation receipt does not match the requested locations.");
        var authority = ReadActivationReceipt(AuthorityPath(root, activation.StageId));
        if (authority != activation || string.IsNullOrEmpty(activation.DirectoryIdentity) ||
            ReadDirectoryIdentity(target) != activation.DirectoryIdentity)
            throw new PersonalProfileMigrationException("Activation authority or directory identity does not match.");
        var manifest = Verify(activation.BackupStage);
        if (manifest.StageId != activation.StageId || manifest.ActivationBlocked ||
            Hash(Path.Combine(activation.BackupStage, ManifestName)) != activation.BackupManifestHash)
            throw new PersonalProfileMigrationException("Activation receipt does not match the verified backup.");
        RequireOrdinary(activation.Candidate);
        if (Path.Exists(activation.Candidate))
            throw new PersonalProfileMigrationException("Activation quarantine already exists.");
        return activation;
    }

    private static PortableActivation ReadActivationReceipt(string receipt)
    {
        RequireOrdinary(receipt);
        try
        {
            using var input = File.Open(receipt, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length > 32 * 1024) throw new InvalidDataException("Oversized activation receipt.");
            return JsonSerializer.Deserialize<PortableActivation>(input, ManifestJson) ??
                throw new InvalidDataException("Empty activation receipt.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            throw new PersonalProfileMigrationException("The activation receipt cannot be read.", ex);
        }
    }

    // Rollback is a quarantine rename, not deletion. Even changed activated files are retained.
    // Caller must hold the profile lifecycle lease and verify both applications are stopped.
    public static void RollbackPortable(string stagingRoot, PortableActivation activation, bool quiescenceConfirmed)
    {
        ArgumentNullException.ThrowIfNull(activation);
        if (!quiescenceConfirmed)
            throw new PersonalProfileMigrationException("Close both applications before rollback.");
        var verified = ReadPortableActivation(stagingRoot, activation.TargetRoot);
        if (verified != activation)
            throw new PersonalProfileMigrationException("Rollback target does not match the activation receipt.");
        Entries(verified.TargetRoot, recursive: true);
        MoveVerifiedDirectory(verified.TargetRoot, verified.Candidate, verified.DirectoryIdentity);
        if (ReadDirectoryIdentity(verified.Candidate) != verified.DirectoryIdentity)
            throw new PersonalProfileMigrationException("The quarantined activation directory identity changed.");
    }

    private sealed class Work(Locations paths, string stage, string id, PersonalProfileMigrationRequest request)
    {
        private readonly List<FileStream> _locks = [];
        private readonly List<string> _blockers = [];
        private readonly List<string> _warnings = [];
        private readonly List<PersonalProfileMigrationItem> _items = [];
        private readonly List<string> _unsupported = [];
        private bool _materialized;
        private PersonalProfileMigrationLibrary _library = new(false, 0, false, 0, new Dictionary<string, long>());
        private string StageSettings => Path.Combine(stage, "settings");
        private string StageLocal => Path.Combine(stage, "local");

        public void Run(CancellationToken token)
        {
            Directory.CreateDirectory(StageSettings);
            Directory.CreateDirectory(StageLocal);
            StageSettingsFile();
            token.ThrowIfCancellationRequested();
            ScanSettingsDirectory();
            token.ThrowIfCancellationRequested();
            ScanLocalDirectory(token);
            token.ThrowIfCancellationRequested();
            StageLibrary(token);
            ScanShared();
            EvaluateActivation();
        }

        private void Block(string area, string name, string message)
        {
            _items.Add(new(area, name, "blocked", message));
            _blockers.Add($"{area}/{name}: {message}");
        }

        private void Skip(string area, string name, string note) => _items.Add(new(area, name, "skipped", note));

        // Held until staging finishes: writers (including SQLite) cannot open these files meanwhile.
        private FileStream OpenLocked(string path, long maxBytes)
        {
            RequireOrdinary(path);
            FileStream stream;
            try { stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new PersonalProfileMigrationException(
                    "A legacy profile file is in use or unreadable. Close the legacy application and retry.", ex);
            }
            _locks.Add(stream);
            if (stream.Length > maxBytes)
                throw new PersonalProfileMigrationException("A legacy profile file is larger than any valid file of its kind.");
            return stream;
        }

        private byte[] ReadLocked(string path, long maxBytes)
        {
            var stream = OpenLocked(path, maxBytes);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new PersonalProfileMigrationException("A legacy profile file changed while it was read.");
            return bytes;
        }

        public void ReleaseLocks()
        {
            foreach (var stream in _locks) stream.Dispose();
            _locks.Clear();
        }

        private void StageSettingsFile()
        {
            string source = Path.Combine(paths.Settings, "settings.json");
            if (!File.Exists(source))
                throw new PersonalProfileMigrationException("The legacy settings file is missing, so there is no verifiable profile to stage.");
            byte[] raw = ReadLocked(source, MaxSettingsBytes);
            string text;
            try { text = new UTF8Encoding(false, true).GetString(raw).TrimStart('﻿'); }
            catch (DecoderFallbackException ex) { throw new PersonalProfileMigrationException("The legacy settings file is not valid UTF-8.", ex); }

            byte[] staged = raw;
            string clipsFolder;
            try
            {
                using var document = JsonDocument.Parse(text, StrictJson);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) throw new PersonalProfileMigrationException("The legacy settings file is not a JSON object.");
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in root.EnumerateObject())
                    if (!names.Add(property.Name)) throw new PersonalProfileMigrationException("The legacy settings file repeats a property.");

                if (root.TryGetProperty(nameof(AppSettings.ClipsFolder), out var clips))
                {
                    // An explicit choice, including one equal to the old default, is preserved byte for byte.
                    if (clips.ValueKind != JsonValueKind.String || TryFull(clips.GetString()) == null)
                        throw new PersonalProfileMigrationException("The legacy ClipsFolder is not an absolute folder path.");
                    clipsFolder = clips.GetString()!;
                }
                else
                {
                    // Muninn's own default would silently point at a different folder. Pin the legacy default instead.
                    var node = JsonNode.Parse(text, documentOptions: StrictJson)!.AsObject();
                    node.Add(nameof(AppSettings.ClipsFolder), paths.Clips);
                    staged = Encoding.UTF8.GetBytes(node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                    clipsFolder = paths.Clips;
                    _materialized = true;
                }

                foreach (string name in names.Where(n => !KnownSettings.Contains(n)).Order(StringComparer.Ordinal))
                {
                    _unsupported.Add(name);
                    Block("settings", "settings.json", $"Property '{name}' is not recognized by Muninn. It is preserved verbatim but not interpreted.");
                }
                if (names.Contains(nameof(AppSettings.UpdateChannel)) || names.Contains(nameof(AppSettings.CheckForUpdates)))
                    _warnings.Add("Legacy update preferences are preserved but have no effect: Muninn's update feed is disabled.");
                ScanPathReferences(root, "$");
            }
            catch (JsonException ex) { throw new PersonalProfileMigrationException("The legacy settings file is not valid JSON.", ex); }

            // Typed parse of the exact staged text; the current profile's settings are never touched.
            AppSettings parsed;
            try { parsed = AppSettings.Parse(new UTF8Encoding(false, true).GetString(staged).TrimStart('﻿')); }
            catch (Exception ex) when (ex is not OperationCanceledException and not PersonalProfileMigrationException)
            {
                throw new PersonalProfileMigrationException("The legacy settings do not parse as Muninn settings.", ex);
            }
            if (!string.Equals(parsed.ClipsFolder, clipsFolder, StringComparison.Ordinal))
                throw new PersonalProfileMigrationException("The staged clip folder did not survive a typed parse.");
            ValidateClipsFolder(clipsFolder);
            foreach (string? extra in parsed.AdditionalClipSources ?? [])
            {
                if (TryFull(extra) is not string full)
                {
                    Block("settings", "settings.json", "An additional clip source is not an absolute folder path.");
                    continue;
                }
                foreach (var (label, other) in paths.Protected())
                    if (Within(full, other) || Within(other, full))
                        Block("settings", "AdditionalClipSources", $"An additional clip source overlaps the {label} folder.");
                if (Within(full, paths.StagingRoot) || Within(paths.StagingRoot, full))
                    Block("settings", "AdditionalClipSources", "An additional clip source overlaps the staging root.");
            }

            WriteNew(Path.Combine(StageSettings, "settings.json"), staged);
            _items.Add(new("settings", "settings.json", _materialized ? "materialized" : "copied",
                _materialized ? "ClipsFolder was absent; the legacy default clip folder was written explicitly." : "Copied byte for byte."));
        }

        private void ValidateClipsFolder(string value)
        {
            string full = TryFull(value)!;
            if (Within(full, paths.StagingRoot) || Within(paths.StagingRoot, full))
                throw new PersonalProfileMigrationException("The clip folder overlaps the staging root.");
            if (!IsLocalDrive(full))
                Block("settings", "ClipsFolder", "The clip folder is not on a local drive letter and needs manual verification.");
            foreach (var (label, other) in paths.Protected())
                if (Within(full, other) || Within(other, full))
                    Block("settings", "ClipsFolder", $"The clip folder overlaps the {label} folder.");
            if (!Directory.Exists(full))
                _warnings.Add("The configured clip folder is currently unavailable. Media was not inspected or moved.");
        }

        private void ScanPathReferences(JsonElement element, string pointer)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject()) ScanPathReferences(property.Value, pointer + "." + property.Name);
                    break;
                case JsonValueKind.Array:
                    int index = 0;
                    foreach (var item in element.EnumerateArray()) ScanPathReferences(item, $"{pointer}[{index++}]");
                    break;
                case JsonValueKind.String when TryFull(element.GetString()) is string full:
                    if (Within(full, paths.Settings) || Within(full, paths.Local))
                        Block("settings", pointer, "References a file inside the legacy profile folders, which are not moved.");
                    else if (Within(full, paths.Shared))
                        Block("settings", pointer, "References the legacy shared folder, which Muninn does not manage.");
                    else if (Within(full, paths.StagingRoot))
                        Block("settings", pointer, "References the staging root.");
                    else if (paths.Targets().Any(target => Within(full, target.Path)))
                        Block("settings", pointer, "References a file inside the target profile.");
                    break;
            }
        }

        private void ScanSettingsDirectory()
        {
            foreach (var entry in Entries(paths.Settings, recursive: false))
            {
                string name = entry.Name;
                if (entry is FileInfo && name.Equals("settings.json", StringComparison.OrdinalIgnoreCase)) continue;
                if (entry is FileInfo && name.Equals("game-recording-profiles.json", StringComparison.OrdinalIgnoreCase))
                    StageGameProfiles(entry.FullName);
                else if (entry is FileInfo && SettingsLeftover.IsMatch(name))
                {
                    Skip("settings", name, "Leftover from an interrupted save; not migrated.");
                    _warnings.Add("Interrupted-save leftovers in the legacy settings folder were not migrated.");
                }
                else Block("settings", name, "Unrecognized legacy settings entry; not migrated.");
            }
        }

        private void StageGameProfiles(string source)
        {
            byte[] raw = ReadLocked(source, MaxGameProfileBytes);
            WriteNew(Path.Combine(StageSettings, "game-recording-profiles.json"), raw);
            var loaded = new GameProfileStore(StageSettings).Load();
            if (loaded.Status is not (GameProfileLoadStatus.Loaded or GameProfileLoadStatus.Migrated))
                throw new PersonalProfileMigrationException("The legacy game recording profiles could not be validated.");
            if (loaded.Status == GameProfileLoadStatus.Migrated)
                _warnings.Add("Game recording profiles use schema 1; they are staged verbatim and upgraded by Muninn when loaded.");
            _items.Add(new("settings", "game-recording-profiles.json", "copied", "Validated with GameProfileStore."));
        }

        private void ScanLocalDirectory(CancellationToken token)
        {
            foreach (var entry in Entries(paths.Local, recursive: false))
            {
                token.ThrowIfCancellationRequested();
                string name = entry.Name;
                bool directory = entry is DirectoryInfo;
                if (name.Equals("library", StringComparison.OrdinalIgnoreCase) && directory) continue; // StageLibrary
                if (name.Equals("clip-details", StringComparison.OrdinalIgnoreCase) && directory)
                    StageHashedFolder(entry.FullName, "clip-details", MaxDetailBytes, IsClipDetails);
                else if (name.Equals("editor-recovery", StringComparison.OrdinalIgnoreCase) && directory)
                {
                    if (StageHashedFolder(entry.FullName, "editor-recovery", MaxRecoveryBytes, IsEditorRecovery) > 0)
                        _warnings.Add("Unsaved editor recovery drafts were staged; open them in Muninn to resolve them.");
                }
                else if (Regenerable.Contains(name, StringComparer.OrdinalIgnoreCase))
                    Skip("local", name, "Regenerable cache or diagnostics; not migrated.");
                else if (name.Equals("updates", StringComparison.OrdinalIgnoreCase) && directory)
                {
                    if (File.Exists(Path.Combine(entry.FullName, "pending")))
                        Block("local", name, "An interrupted legacy update needs recovery by the legacy installation first.");
                    else
                    {
                        Skip("local", name, "Legacy update staging; not migrated.");
                        _warnings.Add("Legacy update staging and leases were not migrated.");
                    }
                }
                else if (Journals.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    // Every journal records its transactions as files. A completed remux leaves its empty
                    // media-staging\remux folder behind and nothing removes it, so it isn't pending work.
                    if (directory && !Entries(entry.FullName, recursive: true).Any(item => item is FileInfo))
                        Skip("local", name, "Empty journal.");
                    else Block("local", name, "Unresolved legacy journal or catalog; the legacy application must finish it first.");
                }
                else Block("local", name, "Unrecognized legacy local entry; not migrated.");
            }
        }

        private int StageHashedFolder(string source, string area, long maxBytes, Func<string, byte[], bool> verify)
        {
            int copied = 0;
            string target = Path.Combine(StageLocal, area);
            Directory.CreateDirectory(target);
            foreach (var entry in Entries(source, recursive: false))
            {
                string name = entry.Name;
                if (entry is FileInfo && HashedJsonLeftover.IsMatch(name))
                {
                    Skip(area, name, "Leftover from an interrupted save; not migrated.");
                    continue;
                }
                if (entry is not FileInfo file || !HashedJson.IsMatch(name))
                {
                    Block(area, name, "Unrecognized entry; not migrated.");
                    continue;
                }
                if (file.Length > maxBytes)
                {
                    Block(area, name, "Larger than any valid entry; not migrated.");
                    continue;
                }
                byte[] bytes = ReadLocked(file.FullName, maxBytes);
                if (!verify(name, bytes))
                {
                    Block(area, name, "Could not be validated; not migrated.");
                    continue;
                }
                WriteNew(Path.Combine(target, name), bytes);
                copied++;
            }
            _items.Add(new("local", area, "copied", $"{copied} validated entries."));
            return copied;
        }

        private void StageLibrary(CancellationToken token)
        {
            string folder = Path.Combine(paths.Local, "library");
            string database = Path.Combine(folder, "clips.sqlite3");
            if (File.Exists(folder)) { Block("local", "library", "Expected a folder."); return; }
            if (!Directory.Exists(folder))
            {
                _warnings.Add("No legacy library database was found.");
                return;
            }
            bool hasDatabase = false, hasWal = false;
            foreach (var entry in Entries(folder, recursive: false))
            {
                string name = entry.Name;
                if (entry is FileInfo && name.Equals("clips.sqlite3", StringComparison.OrdinalIgnoreCase)) hasDatabase = true;
                else if (entry is FileInfo && name.Equals("clips.sqlite3-wal", StringComparison.OrdinalIgnoreCase)) hasWal = true;
                else if (entry is FileInfo && name.Equals("clips.sqlite3-shm", StringComparison.OrdinalIgnoreCase))
                    Skip("library", name, "Shared-memory index; rebuilt from the write-ahead log, not copied.");
                else if (name.StartsWith("clips.sqlite3-journal", StringComparison.OrdinalIgnoreCase))
                    throw new PersonalProfileMigrationException(
                        "The legacy library has an interrupted rollback journal. Open the legacy application once to recover it.");
                else Block("library", name, "Unrecognized library entry; not migrated.");
            }
            if (!hasDatabase)
            {
                if (hasWal) throw new PersonalProfileMigrationException("The legacy library has a write-ahead log without its database.");
                _warnings.Add("No legacy library database was found.");
                return;
            }

            // Copy the locked database and its log into the owned stage, so SQLite never opens (or creates files beside)
            // the source. A consistent snapshot is then written to the staged profile with the backup API.
            string snapshot = Path.Combine(stage, ".snapshot");
            Directory.CreateDirectory(snapshot);
            string snapshotDatabase = Path.Combine(snapshot, "clips.sqlite3");
            CopyLocked(database, snapshotDatabase, token);
            if (hasWal) CopyLocked(database + "-wal", snapshotDatabase + "-wal", token);
            token.ThrowIfCancellationRequested();

            string stagedFolder = Directory.CreateDirectory(Path.Combine(StageLocal, "library")).FullName;
            string staged = Path.Combine(stagedFolder, "clips.sqlite3");
            int version;
            Dictionary<string, long> rows;
            using (var source = OpenDatabase(snapshotDatabase))
            {
                version = ReadLibraryVersion(source);
                if (!string.Equals(Scalar(source, "PRAGMA quick_check;") as string, "ok", StringComparison.Ordinal))
                    throw new PersonalProfileMigrationException("The legacy library failed SQLite quick_check.");
                rows = TableRows(source);
                using (new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
                using var target = OpenDatabase(staged);
                source.BackupDatabase(target);
            }
            int roots;
            using (var target = OpenDatabase(staged))
            {
                if (ReadLibraryVersion(target) != version ||
                    !string.Equals(Scalar(target, "PRAGMA quick_check;") as string, "ok", StringComparison.Ordinal))
                    throw new PersonalProfileMigrationException("The staged library failed verification.");
                var copied = TableRows(target);
                if (copied.Count != rows.Count || rows.Any(pair => !copied.TryGetValue(pair.Key, out long count) || count != pair.Value))
                    throw new PersonalProfileMigrationException("The staged library row counts differ from the legacy snapshot.");
                if (HasRows(target, "PRAGMA foreign_key_check;"))
                    Block("library", "clips.sqlite3", "The library has foreign key violations.");
                if (version == 4 && (Convert.ToInt64(Scalar(target, "SELECT count(*) FROM pragma_table_info('tags') WHERE name='color';")) != 1 ||
                        Convert.ToInt64(Scalar(target, "SELECT count(*) FROM pragma_table_info('clips') WHERE name='hidden';")) != 1))
                    Block("library", "clips.sqlite3", "Schema 4 is not the layout Muninn can upgrade.");
                if (version < LibraryDatabase.SchemaVersion)
                    _warnings.Add($"The library uses schema {version}; Muninn upgrades it to {LibraryDatabase.SchemaVersion} when an activated profile is first opened.");
                roots = CheckReferences(target);
                Execute(target, "PRAGMA wal_checkpoint(TRUNCATE);");
            }
            RemoveOwnedFolder(snapshot);
            _library = new(true, version, hasWal, roots, rows);
            _items.Add(new("local", "library", "snapshot", "SQLite backup of the legacy database and write-ahead log; quick_check passed."));
        }

        private int CheckReferences(SqliteConnection connection)
        {
            int roots = 0;
            using (var command = Command(connection, "SELECT path FROM roots;"))
            using (var reader = command.ExecuteReader())
                while (reader.Read())
                {
                    roots++;
                    string? full = TryFull(reader.IsDBNull(0) ? null : reader.GetString(0));
                    if (full == null) Block("library", "roots", "A library root is not an absolute path.");
                    else
                    {
                        foreach (var (label, other) in paths.Protected())
                            if (Within(full, other) || Within(other, full))
                                Block("library", "roots", $"A library root overlaps the {label} folder.");
                        if (Within(full, paths.StagingRoot) || Within(paths.StagingRoot, full))
                            Block("library", "roots", "A library root overlaps the staging root.");
                    }
                }
            // Indexed paths can be outside their declared roots (e.g. stale or moved entries).
            // Do not allow them to point into the directory tree activation/rollback will rename.
            CheckMediaReferences(connection, "clips", "SELECT path FROM clips;");
            if (Convert.ToInt64(Scalar(connection, "SELECT count(*) FROM sqlite_schema WHERE type='table' AND name='replay_unions';")) == 1)
                CheckMediaReferences(connection, "replay_unions", "SELECT result_path,media_path FROM replay_unions;");
            return roots;
        }

        private void CheckMediaReferences(SqliteConnection connection, string table, string sql)
        {
            var protectedFolders = paths.Protected().Append(("staging root", paths.StagingRoot)).ToArray();
            var reported = new HashSet<string>(StringComparer.Ordinal);
            using var command = Command(connection, sql);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                for (int i = 0; i < reader.FieldCount; i++)
                    if (TryFull(reader.IsDBNull(i) ? null : reader.GetString(i)) is string full)
                        foreach (var (label, other) in protectedFolders)
                            if (Within(full, other) && reported.Add(label))
                                Block("library", table, $"An indexed media path references the {label} folder.");
        }

        private void CopyLocked(string source, string destination, CancellationToken token)
        {
            var input = OpenLocked(source, long.MaxValue);
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[128 * 1024];
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int read = input.Read(buffer, 0, buffer.Length);
                if (read == 0) break;
                output.Write(buffer, 0, read);
            }
            output.Flush(flushToDisk: true);
            if (output.Length != input.Length) throw new PersonalProfileMigrationException("A legacy library file changed while it was copied.");
        }

        private void ScanShared()
        {
            if (File.Exists(paths.Shared)) { Block("shared", "folder", "The legacy shared path is a file."); return; }
            if (!Directory.Exists(paths.Shared)) return;
            int count = Entries(paths.Shared, recursive: false).Count;
            if (count == 0) Skip("shared", "folder", "Empty; nothing remains.");
            else Block("shared", "folder", $"{count} item(s) remain in the legacy shared folder. Muninn uses its own shared folder and will not manage or expire them.");
        }

        private void EvaluateActivation()
        {
            if (!request.LegacyRegistrationsConfirmedResolved)
                Block("activation", "registrations", "Legacy Windows startup, Explorer and installer registrations were not confirmed resolved.");
            if (paths.TargetSettings == null || paths.TargetLocal == null)
            {
                Block("activation", "target", "Activation target folders were not supplied, so overwrite safety was not evaluated.");
                return;
            }
            foreach (string target in new[] { paths.TargetSettings, paths.TargetLocal })
                if (File.Exists(target) || Directory.Exists(target) && Entries(target, recursive: false).Count > 0)
                    Block("activation", "target", "A Muninn profile already exists at the activation target. It is never overwritten.");
        }

        public PersonalProfileMigrationManifest WriteManifest()
        {
            var files = Entries(stage, recursive: true).OfType<FileInfo>()
                .Select(file => (file, relative: Path.GetRelativePath(stage, file.FullName)))
                .Where(entry => entry.relative is not (MarkerName or ManifestName))
                .Select(entry => new PersonalProfileMigrationFile(entry.relative, entry.file.Length, Hash(entry.file.FullName)))
                .ToArray();
            var manifest = new PersonalProfileMigrationManifest(FormatVersion, id, DateTimeOffset.UtcNow, Scope,
                request.SourceQuiescenceConfirmed, SourceUnchanged: true, ActivationBlocked: _blockers.Count > 0,
                [.. _blockers], [.. _warnings.Distinct(StringComparer.Ordinal)], _materialized, [.. _unsupported],
                _library, [.. _items], files);
            WriteNew(Path.Combine(stage, ManifestName), JsonSerializer.SerializeToUtf8Bytes(manifest, ManifestJson));
            return manifest;
        }
    }

    private static bool IsClipDetails(string name, byte[] bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes, StrictJson);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("CreatedTicks", out var created) && created.TryGetInt64(out _) &&
                root.TryGetProperty("ModifiedTicks", out var modified) && modified.TryGetInt64(out _) &&
                root.TryGetProperty("Length", out var length) && length.TryGetInt64(out long bytesLength) && bytesLength >= 0 &&
                root.TryGetProperty("Details", out var details) && details.ValueKind == JsonValueKind.Object;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return false; }
    }

    // The file name must equal the key EditorRecovery derives from the draft's own source stamp.
    private static bool IsEditorRecovery(string name, byte[] bytes)
    {
        try
        {
            if (JsonSerializer.Deserialize<EditorRecovery>(bytes) is not { } recovery || recovery.Source.Identity == null ||
                recovery.Edit is { IsValid: false }) return false;
            var source = recovery.Source;
            string key = FormattableString.Invariant($"{source.Identity}:{source.Created}:{source.Modified}:{source.Bytes}");
            return name == Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".json";
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    private sealed record Locations(string Settings, string Local, string Clips, string Shared, string StagingRoot,
        string? TargetSettings, string? TargetLocal)
    {
        public IEnumerable<(string Label, string Path)> Targets()
        {
            // Portable activation and rollback rename the entire root, not just settings/local.
            // Treat its other children as protected too, including clips, shared and temp.
            if (TargetSettings != null && TargetLocal != null &&
                Path.GetDirectoryName(TargetSettings) is string parent &&
                TargetSettings.Equals(Path.Combine(parent, "settings"), StringComparison.OrdinalIgnoreCase) &&
                TargetLocal.Equals(Path.Combine(parent, "local"), StringComparison.OrdinalIgnoreCase))
            {
                yield return ("portable target", parent);
                yield break;
            }
            if (TargetSettings != null) yield return ("target settings", TargetSettings);
            if (TargetLocal != null) yield return ("target local", TargetLocal);
        }

        public IEnumerable<(string Label, string Path)> Protected()
        {
            foreach (var target in Targets()) yield return target;
            yield return ("legacy settings", Settings);
            yield return ("legacy local", Local);
            yield return ("legacy shared", Shared);
        }

        public static Locations From(PersonalProfileMigrationRequest request)
        {
            var paths = new Locations(
                Normalize(request.SourceSettingsDirectory, "legacy settings folder"),
                Normalize(request.SourceLocalDirectory, "legacy local folder"),
                Normalize(request.LegacyDefaultClipsDirectory, "legacy default clip folder"),
                Normalize(request.LegacySharedDirectory, "legacy shared folder"),
                Normalize(request.StagingRoot, "staging root"),
                request.TargetSettingsDirectory == null ? null : Normalize(request.TargetSettingsDirectory, "target settings folder"),
                request.TargetLocalDirectory == null ? null : Normalize(request.TargetLocalDirectory, "target local folder"));
            var named = new List<(string Label, string Path)>
            {
                ("legacy settings", paths.Settings), ("legacy local", paths.Local), ("legacy default clip", paths.Clips),
                ("legacy shared", paths.Shared), ("staging root", paths.StagingRoot),
            };
            if (paths.TargetSettings != null) named.Add(("target settings", paths.TargetSettings));
            if (paths.TargetLocal != null) named.Add(("target local", paths.TargetLocal));
            for (int i = 0; i < named.Count; i++)
                for (int j = i + 1; j < named.Count; j++)
                    if (Within(named[i].Path, named[j].Path) || Within(named[j].Path, named[i].Path))
                        throw new PersonalProfileMigrationException($"The {named[i].Label} and {named[j].Label} folders overlap.");
            foreach (var (label, path) in new[] { ("legacy settings", paths.Settings), ("legacy local", paths.Local), ("staging root", paths.StagingRoot) })
            {
                RequireOrdinary(path);
                if (!Directory.Exists(path)) throw new PersonalProfileMigrationException($"The {label} folder does not exist.");
            }
            // Inspected only; the clip folder itself is never opened.
            RequireOrdinary(paths.Shared);
            if (paths.TargetSettings != null) RequireOrdinary(paths.TargetSettings);
            if (paths.TargetLocal != null) RequireOrdinary(paths.TargetLocal);
            return paths;
        }
    }

    private static (string Directory, string Id) CreateStage(string root)
    {
        string id = Guid.NewGuid().ToString("N");
        string directory = Path.Combine(root, StagePrefix + id);
        if (Path.Exists(directory)) throw new PersonalProfileMigrationException("The stage destination already exists.");
        Directory.CreateDirectory(directory);
        try
        {
            RequireOrdinary(directory);
            if (Directory.EnumerateFileSystemEntries(directory).Any())
                throw new PersonalProfileMigrationException("The stage destination already exists.");
            WriteNew(Path.Combine(directory, MarkerName), Encoding.ASCII.GetBytes(id));
        }
        catch
        {
            try { Directory.Delete(directory, recursive: false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
        return (directory, id);
    }

    private static string RequireOwned(string directory)
    {
        string name = Path.GetFileName(directory);
        if (!name.StartsWith(StagePrefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(name[StagePrefix.Length..], "N", out var parsed) || parsed.ToString("N") != name[StagePrefix.Length..])
            throw new PersonalProfileMigrationException("The folder is not a migration stage.");
        string id = name[StagePrefix.Length..];
        string marker = Path.Combine(directory, MarkerName);
        RequireOrdinary(marker);
        try
        {
            if (!File.Exists(marker) || new FileInfo(marker).Length != id.Length || File.ReadAllText(marker, Encoding.ASCII) != id)
                throw new PersonalProfileMigrationException("The folder is not owned by a migration stage.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PersonalProfileMigrationException("The stage ownership marker could not be read.", ex);
        }
        return id;
    }

    private static string? TryRemoveOwned(string directory, string id)
    {
        try
        {
            if (!Directory.Exists(directory)) return null;
            if (RequireOwned(directory) != id) return " The stage was kept: its ownership marker changed.";
            Entries(directory, recursive: true); // refuses to delete through a redirected entry
            RemoveOwnedFolder(directory);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PersonalProfileMigrationException)
        {
            return " The partial stage could not be removed and was kept for inspection.";
        }
    }

    private static void RemoveOwnedFolder(string directory)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    RequireOrdinary(directory);
                    Entries(directory, recursive: true);
                    Directory.Delete(directory, recursive: true);
                }
                return;
            }
            catch (IOException) when (attempt < 5) { Thread.Sleep(50 * attempt); }
        }
    }

    private static SqliteConnection OpenDatabase(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 5
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static int ReadLibraryVersion(SqliteConnection connection)
    {
        using var command = Command(connection, "SELECT application_id,user_version FROM pragma_application_id(),pragma_user_version();");
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new PersonalProfileMigrationException("The legacy library header could not be read.");
        long applicationId = reader.GetInt64(0);
        int version = reader.GetInt32(1);
        if (applicationId != LibraryApplicationId || version < 1 || version > LibraryDatabase.SchemaVersion)
            throw new PersonalProfileMigrationException("The legacy library is not a supported QuickClip library database.");
        return version;
    }

    private static Dictionary<string, long> TableRows(SqliteConnection connection)
    {
        var names = new List<string>();
        using (var command = Command(connection, "SELECT name FROM sqlite_schema WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name;"))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) names.Add(reader.GetString(0));
        var rows = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (string name in names)
            rows[name] = Convert.ToInt64(Scalar(connection, $"SELECT count(*) FROM \"{name.Replace("\"", "\"\"")}\";"));
        return rows;
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        return command;
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = Command(connection, sql);
        return command.ExecuteScalar();
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = Command(connection, sql);
        using var reader = command.ExecuteReader();
        while (reader.Read()) { }
    }

    private static bool HasRows(SqliteConnection connection, string sql)
    {
        using var command = Command(connection, sql);
        using var reader = command.ExecuteReader();
        return reader.Read();
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    private static string Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string Fingerprint(Locations paths)
    {
        var text = new StringBuilder();
        foreach (var (label, directory, recursive) in new[] { ("settings", paths.Settings, true), ("local", paths.Local, true), ("shared", paths.Shared, false) })
        {
            if (!Directory.Exists(directory)) { text.Append(label).Append("|absent\n"); continue; }
            foreach (var entry in Entries(directory, recursive))
            {
                text.Append(label).Append('|').Append(Path.GetRelativePath(directory, entry.FullName)).Append('|');
                text.Append(entry is FileInfo file ? FormattableString.Invariant($"{file.Length}|{file.LastWriteTimeUtc.Ticks}") : "dir").Append('\n');
            }
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    // Never follows or copies through a junction, symbolic link or other reparse point.
    private static List<FileSystemInfo> Entries(string directory, bool recursive)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false, AttributesToSkip = 0, IgnoreInaccessible = false, ReturnSpecialDirectories = false
        };
        var result = new List<FileSystemInfo>();
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(directory));
        while (pending.TryPop(out var current))
            foreach (var entry in current.EnumerateFileSystemInfos("*", options))
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new PersonalProfileMigrationException("A redirected file or folder (reparse point) was found. Migration requires ordinary local folders.");
                result.Add(entry);
                if (recursive && entry is DirectoryInfo child) pending.Push(child);
            }
        result.Sort((a, b) => StringComparer.Ordinal.Compare(a.FullName, b.FullName));
        return result;
    }

    private static void RequireOrdinary(string path)
    {
        for (string? entry = path; entry != null; entry = Path.GetDirectoryName(entry))
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(entry); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { continue; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new PersonalProfileMigrationException("A migration path could not be inspected.", ex);
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new PersonalProfileMigrationException("A migration path is redirected (reparse point). Use ordinary local folders.");
        }
    }

    private static string Normalize(string? path, string label)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0') || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
            !Path.IsPathFullyQualified(path))
            throw new PersonalProfileMigrationException($"The {label} must be an absolute folder path.");
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new PersonalProfileMigrationException($"The {label} is not a valid path.", ex);
        }
        if (!IsLocalDrive(full) || full.Length <= 3)
            throw new PersonalProfileMigrationException($"The {label} must be a folder on a local drive letter, not a drive root, device or network path.");
        return full;
    }

    private static bool IsLocalDrive(string full) =>
        Path.GetPathRoot(full) is { Length: 3 } root && char.IsAsciiLetter(root[0]) && root[1] == ':' && root[2] == '\\' &&
        full.IndexOf(':', 2) < 0;

    private static string? TryFull(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Contains('\0') || !Path.IsPathFullyQualified(value)) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    private static bool Within(string child, string parent) =>
        child.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
        child.StartsWith(parent.EndsWith('\\') ? parent : parent + "\\", StringComparison.OrdinalIgnoreCase);
}
