using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using QuickClip.Library;
using QuickClip.Updates;

namespace QuickClip.Tests;

/// <summary>Offline staging only, against generated scratch fixtures. No real profile, media, registry or network.</summary>
public sealed class PersonalProfileMigrationTests
{
    [Fact]
    public void Stages_explicit_clip_root_and_unknown_settings_verbatim_without_changing_source()
    {
        using var f = new Fixture();
        string custom = Path.Combine(f.Root, "custom clips");
        f.WriteSettings(new JsonObject
        {
            ["RecordingEnabled"] = false,
            ["ClipsFolder"] = custom,
            ["BufferSeconds"] = 90,
            ["LegacyOnlyFeature"] = new JsonObject { ["Nested"] = 1 },
        });
        byte[] raw = File.ReadAllBytes(f.SettingsFile);
        var before = f.SourceHashes();

        var stage = PersonalProfileMigration.Stage(f.Request());

        Assert.Equal(f.Stage, Path.GetDirectoryName(stage.StageDirectory));
        Assert.StartsWith(PersonalProfileMigration.StagePrefix, Path.GetFileName(stage.StageDirectory));
        Assert.Equal(raw, File.ReadAllBytes(Path.Combine(stage.StageDirectory, "settings", "settings.json")));
        Assert.False(stage.Manifest.ClipsFolderMaterialized);
        Assert.Equal(new[] { "LegacyOnlyFeature" }, stage.Manifest.UnsupportedSettings);
        Assert.True(stage.Manifest.ActivationBlocked);
        Assert.Contains(stage.Manifest.Blockers, b => b.Contains("LegacyOnlyFeature", StringComparison.Ordinal));
        Assert.True(stage.Manifest.SourceUnchanged);
        Assert.Equal(PersonalProfileMigration.Scope, stage.Manifest.Scope);
        Assert.Equal(before, f.SourceHashes());
        Assert.False(Directory.Exists(f.TargetSettings));
        Assert.False(Directory.Exists(f.TargetLocal));
        Assert.False(Directory.Exists(custom)); // media folders are never created or touched
        Assert.Equal(stage.Manifest, PersonalProfileMigration.Verify(stage.StageDirectory), ManifestComparer.Instance);
    }

    [Fact]
    public void Materializes_missing_legacy_default_clip_folder_without_inventing_permissions()
    {
        using var f = new Fixture();
        var original = new JsonObject
        {
            ["RecordingEnabled"] = false,
            ["PreferGameWindow"] = false,
            ["AuthorizedGameDisplay"] = "fixture-display",
            ["BufferSeconds"] = 45,
        };
        f.WriteSettings(original);
        File.WriteAllText(Path.Combine(f.Settings, "game-recording-profiles.json"), """{"schemaVersion":2,"profiles":{}}""");

        var stage = PersonalProfileMigration.Stage(f.Request());

        Assert.True(stage.Manifest.ClipsFolderMaterialized);
        Assert.False(stage.Manifest.ActivationBlocked, string.Join(Environment.NewLine, stage.Manifest.Blockers));
        string staged = File.ReadAllText(Path.Combine(stage.StageDirectory, "settings", "settings.json"));
        var json = JsonNode.Parse(staged)!.AsObject();
        Assert.Equal(f.LegacyClips, (string?)json["ClipsFolder"]);
        foreach (var (name, value) in original)
            Assert.True(JsonNode.DeepEquals(value, json[name]), name);
        Assert.Equal(original.Count + 1, json.Count);
        Assert.False(json.ContainsKey("AllowedRecordingDisplays"));
        Assert.False(json.ContainsKey("AllowRecordingDisplaysByDefault"));
        var parsed = AppSettings.Parse(staged);
        Assert.Equal(f.LegacyClips, parsed.ClipsFolder);
        Assert.Empty(parsed.AllowedRecordingDisplays); // PreferGameWindow off: the legacy display is not granted
        Assert.False(parsed.RecordingEnabled);
        Assert.Equal(File.ReadAllBytes(Path.Combine(f.Settings, "game-recording-profiles.json")),
            File.ReadAllBytes(Path.Combine(stage.StageDirectory, "settings", "game-recording-profiles.json")));
        PersonalProfileMigration.Verify(stage.StageDirectory);
    }

    [Fact]
    public void Library_snapshot_includes_uncheckpointed_wal_and_preserves_ids()
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips });
        string database = f.CreateLibraryWithPendingWal("clip-in-database", "clip-only-in-wal");
        Assert.True(File.Exists(database + "-wal"));
        Assert.False(File.Exists(database + "-shm"));
        var before = f.SourceHashes();

        var stage = PersonalProfileMigration.Stage(f.Request());

        Assert.Equal(before, f.SourceHashes());
        Assert.False(File.Exists(database + "-shm")); // SQLite never opened the source
        Assert.True(stage.Manifest.Library.Present);
        Assert.True(stage.Manifest.Library.IncludedWriteAheadLog);
        Assert.Equal(LibraryDatabase.SchemaVersion, stage.Manifest.Library.SchemaVersion);
        Assert.Equal(1, stage.Manifest.Library.RootCount);
        Assert.Equal(2, stage.Manifest.Library.TableRows["clips"]);
        Assert.False(Directory.Exists(Path.Combine(stage.StageDirectory, ".snapshot")));
        PersonalProfileMigration.Verify(stage.StageDirectory); // before this test opens the staged database itself

        string staged = Path.Combine(stage.StageDirectory, "local", "library", "clips.sqlite3");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
               { DataSource = staged, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString()))
        {
            connection.Open();
            Assert.Equal("ok", LibraryDatabase.Scalar(connection, null, "PRAGMA quick_check;"));
            Assert.Equal((long)LibraryDatabase.SchemaVersion, LibraryDatabase.Scalar(connection, null, "PRAGMA user_version;"));
            using var command = LibraryDatabase.Command(connection, null, "SELECT id,path FROM clips ORDER BY id;");
            using var reader = command.ExecuteReader();
            var clips = new List<(string, string)>();
            while (reader.Read()) clips.Add((reader.GetString(0), reader.GetString(1)));
            Assert.Equal(new[] { ("clip-in-database", f.MediaPath("clip-in-database")), ("clip-only-in-wal", f.MediaPath("clip-only-in-wal")) },
                clips);
            Assert.Equal(f.LegacyClips, LibraryDatabase.Scalar(connection, null, "SELECT path FROM roots;"));
        }
    }

    [Fact]
    public void Open_library_writer_is_rejected_and_owned_stage_is_rolled_back()
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips });
        string database = f.CreateLibrary();
        using var writer = new LibraryDatabase(database).Open();

        var error = Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Stage(f.Request()));

        Assert.Contains("in use", error.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Stage));
    }

    [Fact]
    public void Requires_explicit_quiescence_and_absolute_separate_folders()
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips });
        var request = f.Request();

        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Stage(request with { SourceQuiescenceConfirmed = false }));
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Stage(request with { StagingRoot = "relative\\stage" }));
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Stage(request with { StagingRoot = Path.GetPathRoot(f.Root)! }));
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Stage(request with { StagingRoot = @"\\server\share\stage" }));
        string inside = Directory.CreateDirectory(Path.Combine(f.Local, "stage")).FullName;
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Stage(request with { StagingRoot = inside }));
        Directory.Delete(inside);
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Stage(request with { StagingRoot = f.Settings }));
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Stage(request with { TargetLocalDirectory = f.Local }));
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Stage(request with { LegacySharedDirectory = f.LegacyClips }));
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Stage(request with { StagingRoot = Path.Combine(f.Root, "missing") }));
        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Stage));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("""{"BufferSeconds":30,"BufferSeconds":60}""")]
    [InlineData("""{"ClipsFolder":"relative\\clips"}""")]
    [InlineData("""{"ClipsFolder":null}""")]
    [InlineData("""{"BufferSeconds":"many"}""")]
    public void Malformed_or_unvalidated_settings_are_rejected_without_a_stage(string json)
    {
        using var f = new Fixture();
        File.WriteAllText(f.SettingsFile, json);

        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Stage(f.Request()));

        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Stage));
        Assert.Equal(json, File.ReadAllText(f.SettingsFile));
    }

    [Fact]
    public void Missing_settings_and_invalid_game_profiles_are_rejected()
    {
        using var f = new Fixture();
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Stage(f.Request()));
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips });
        File.WriteAllText(Path.Combine(f.Settings, "game-recording-profiles.json"), """{"schemaVersion":99,"profiles":{}}""");
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Stage(f.Request()));
        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Stage));
    }

    [Fact]
    public void Unresolved_journals_shared_copies_legacy_paths_and_unknown_entries_block_activation_and_are_not_copied()
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject
        {
            ["ClipsFolder"] = f.LegacyClips,
            ["ClipSoundFilePath"] = Path.Combine(f.Local, "chime.wav"),
        });
        f.Write(Path.Combine(f.Local, "media-staging", "job.json"), "{}");
        f.Write(Path.Combine(f.Local, "updates", "pending"), "0123456789abcdef0123456789abcdef");
        f.Write(Path.Combine(f.Local, "mystery.bin"), "x");
        f.Write(Path.Combine(f.Local, "thumbs", "a.jpg"), "thumb");
        f.Write(Path.Combine(f.Settings, "unknown.json"), "{}");
        f.Write(Path.Combine(f.LegacyShared, "shared.mp4"), "shared fixture");
        Directory.CreateDirectory(Path.Combine(f.Local, "native-trash")); // empty journal: not a blocker
        var before = f.SourceHashes();

        var stage = PersonalProfileMigration.Stage(f.Request());

        var blockers = stage.Manifest.Blockers;
        Assert.True(stage.Manifest.ActivationBlocked);
        Assert.Contains(blockers, b => b.StartsWith("local/media-staging:", StringComparison.Ordinal));
        Assert.Contains(blockers, b => b.StartsWith("local/updates:", StringComparison.Ordinal));
        Assert.Contains(blockers, b => b.StartsWith("local/mystery.bin:", StringComparison.Ordinal));
        Assert.Contains(blockers, b => b.StartsWith("settings/unknown.json:", StringComparison.Ordinal));
        Assert.Contains(blockers, b => b.StartsWith("shared/folder:", StringComparison.Ordinal));
        Assert.Contains(blockers, b => b.StartsWith("settings/$.ClipSoundFilePath:", StringComparison.Ordinal));
        Assert.DoesNotContain(blockers, b => b.Contains("thumbs", StringComparison.Ordinal) || b.Contains("native-trash", StringComparison.Ordinal));
        Assert.Equal(before, f.SourceHashes());
        var staged = Directory.EnumerateFileSystemEntries(stage.StageDirectory, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(stage.StageDirectory, p)).ToArray();
        foreach (string excluded in new[] { "media-staging", "updates", "mystery.bin", "thumbs", "unknown.json", "shared.mp4", "native-trash" })
            Assert.DoesNotContain(staged, p => p.Contains(excluded, StringComparison.OrdinalIgnoreCase));
    }

    // A verified remux creates media-staging\remux and leaves the empty folder behind permanently.
    [Fact]
    public void Portable_activation_accepts_empty_remux_staging_folder_and_preserves_profile_choices()
    {
        using var f = new Fixture();
        string extra = Path.Combine(f.Root, "extra clips");
        f.WriteSettings(new JsonObject
        {
            ["ClipsFolder"] = f.LegacyClips,
            ["AdditionalClipSources"] = new JsonArray(JsonValue.Create(extra)),
            ["RecordingEnabled"] = false,
            ["DesktopCaptureEnabled"] = false,
            ["AllowRecordingDisplaysByDefault"] = false,
            ["AllowedRecordingDisplays"] = new JsonArray(JsonValue.Create("fixture-display")),
            ["HotkeyModifiers"] = 6,
            ["HotkeyKey"] = 0x78,
            ["RecordMic"] = false,
            ["MicDeviceIds"] = new JsonArray(JsonValue.Create("fixture-microphone")),
        });
        f.Write(Path.Combine(f.Settings, "game-recording-profiles.json"),
            """{"schemaVersion":3,"profiles":{"fixture-game":{"replaySeconds":45}},"names":{"fixture-game":"Fixture"}}""");
        string detail = new string('A', 64) + ".json";
        f.Write(Path.Combine(f.Local, "clip-details", detail),
            """{"CreatedTicks":1,"ModifiedTicks":2,"Length":3,"Details":{"Game":"Fixture"}}""");
        f.CreateLibrary();
        string remux = Directory.CreateDirectory(Path.Combine(f.Local, "media-staging", "remux")).FullName;
        var before = f.SourceHashes();

        var activation = PersonalProfileMigration.ActivatePortable(f.Request());

        Assert.Equal(before, f.SourceHashes());
        Assert.True(Directory.Exists(remux)); // the source is never tidied
        Assert.False(Directory.Exists(Path.Combine(f.TargetLocal, "media-staging")));
        foreach (string relative in new[] { "settings\\game-recording-profiles.json", "local\\clip-details\\" + detail })
            Assert.Equal(File.ReadAllBytes(Path.Combine(f.Root, "legacy", relative)),
                File.ReadAllBytes(Path.Combine(activation.TargetRoot, relative)));
        Assert.Equal(File.ReadAllBytes(f.SettingsFile),
            File.ReadAllBytes(Path.Combine(activation.BackupStage, "settings", "settings.json")));
        var settings = AppSettings.Parse(File.ReadAllText(Path.Combine(f.TargetSettings, "settings.json")));
        Assert.Equal(f.LegacyClips, settings.ClipsFolder);
        Assert.Equal(new[] { extra }, settings.AdditionalClipSources);
        Assert.False(settings.RecordingEnabled);
        Assert.False(settings.DesktopCaptureEnabled);
        Assert.False(settings.AllowRecordingDisplaysByDefault);
        Assert.Equal(new[] { "fixture-display" }, settings.AllowedRecordingDisplays);
        Assert.Equal(6, settings.HotkeyModifiers);
        Assert.Equal(0x78, settings.HotkeyKey);
        Assert.False(settings.RecordMic);
        Assert.Equal(new[] { "fixture-microphone" }, settings.MicDeviceIds);
        PersonalProfileMigration.RollbackPortable(f.Stage, activation, true);
        Assert.False(Directory.Exists(activation.TargetRoot));
        Assert.Equal(before, f.SourceHashes());
    }

    [Theory]
    [InlineData("media-staging\\remux\\.quickclip-tmp-0123456789abcdef0123456789abcdef.mp4")]
    [InlineData("media-staging\\.quickclip-tmp-0123456789abcdef0123456789abcdef.json")]
    [InlineData("replay-timeline\\sources.proofs\\fixture.proof")]
    public void Portable_activation_still_refuses_any_file_in_a_journal_folder(string relative)
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips });
        f.Write(Path.Combine(f.Local, relative), "");
        var before = f.SourceHashes();

        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.ActivatePortable(f.Request()));

        Assert.False(Directory.Exists(Path.GetDirectoryName(f.TargetSettings)));
        var manifest = PersonalProfileMigration.Verify(Assert.Single(Directory.EnumerateDirectories(f.Stage)));
        string journal = relative[..relative.IndexOf('\\')];
        Assert.StartsWith($"local/{journal}:", Assert.Single(manifest.Blockers), StringComparison.Ordinal);
        Assert.Equal(before, f.SourceHashes());
    }

    [Fact]
    public void Existing_or_unevaluated_target_and_unresolved_registrations_block_activation()
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips });
        f.Write(Path.Combine(f.TargetSettings, "settings.json"), "{\"existing\":true}");

        var existing = PersonalProfileMigration.Stage(f.Request());
        Assert.Contains(existing.Manifest.Blockers, b => b.StartsWith("activation/target:", StringComparison.Ordinal));
        Assert.Equal("{\"existing\":true}", File.ReadAllText(Path.Combine(f.TargetSettings, "settings.json")));
        Assert.Single(Directory.EnumerateFileSystemEntries(f.TargetSettings));

        var unevaluated = PersonalProfileMigration.Stage(f.Request() with { TargetSettingsDirectory = null, TargetLocalDirectory = null });
        Assert.Contains(unevaluated.Manifest.Blockers, b => b.StartsWith("activation/target:", StringComparison.Ordinal));

        Directory.Delete(f.TargetSettings, recursive: true);
        var registrations = PersonalProfileMigration.Stage(f.Request() with { LegacyRegistrationsConfirmedResolved = false });
        Assert.Equal(new[] { "activation/registrations: Legacy Windows startup, Explorer and installer registrations were not confirmed resolved." },
            registrations.Manifest.Blockers);
        Assert.NotEqual(existing.StageDirectory, unevaluated.StageDirectory);
    }

    [Fact]
    public void Recovery_drafts_and_clip_details_are_copied_only_when_verified()
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips });
        var stamp = new FileStamp(10, 20, 30, "volume:file");
        byte[] recovery = JsonSerializer.SerializeToUtf8Bytes(new EditorRecovery(stamp, null, null, null));
        string recoveryName = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("volume:file:10:20:30"))) + ".json";
        string wrongName = new string('B', 64) + ".json";
        f.Write(Path.Combine(f.Local, "editor-recovery", recoveryName), recovery);
        f.Write(Path.Combine(f.Local, "editor-recovery", wrongName), recovery);
        string detailName = new string('A', 64) + ".json";
        string badDetailName = new string('C', 64) + ".json";
        f.Write(Path.Combine(f.Local, "clip-details", detailName),
            """{"CreatedTicks":1,"ModifiedTicks":2,"Length":3,"Details":{"Game":"Fixture"}}""");
        f.Write(Path.Combine(f.Local, "clip-details", badDetailName), """{"CreatedTicks":"soon"}""");
        f.Write(Path.Combine(f.Local, "clip-details", detailName + "." + Guid.NewGuid().ToString("N") + ".tmp"), "partial");

        var stage = PersonalProfileMigration.Stage(f.Request());

        string local = Path.Combine(stage.StageDirectory, "local");
        Assert.Equal(recovery, File.ReadAllBytes(Path.Combine(local, "editor-recovery", recoveryName)));
        Assert.False(File.Exists(Path.Combine(local, "editor-recovery", wrongName)));
        Assert.True(File.Exists(Path.Combine(local, "clip-details", detailName)));
        Assert.False(File.Exists(Path.Combine(local, "clip-details", badDetailName)));
        Assert.Single(Directory.EnumerateFiles(Path.Combine(local, "clip-details")));
        Assert.Contains(stage.Manifest.Blockers, b => b == $"editor-recovery/{wrongName}: Could not be validated; not migrated.");
        Assert.Contains(stage.Manifest.Blockers, b => b == $"clip-details/{badDetailName}: Could not be validated; not migrated.");
        Assert.Equal(2, stage.Manifest.Blockers.Length);
        Assert.Contains(stage.Manifest.Warnings, w => w.Contains("recovery", StringComparison.Ordinal));
    }

    [Fact]
    public void Verify_detects_tampering_and_discard_removes_only_owned_stages()
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips });
        var stage = PersonalProfileMigration.Stage(f.Request());
        string settings = Path.Combine(stage.StageDirectory, "settings", "settings.json");

        File.AppendAllText(settings, " ");
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Verify(stage.StageDirectory));
        var second = PersonalProfileMigration.Stage(f.Request());
        File.WriteAllText(Path.Combine(second.StageDirectory, "local", "extra.txt"), "extra");
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Verify(second.StageDirectory));

        string unowned = Directory.CreateDirectory(Path.Combine(f.Stage, PersonalProfileMigration.StagePrefix + Guid.NewGuid().ToString("N"))).FullName;
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Discard(f.Stage, unowned));
        File.WriteAllText(Path.Combine(unowned, PersonalProfileMigration.MarkerName), Guid.NewGuid().ToString("N"));
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Discard(f.Stage, unowned));
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Discard(f.Stage, f.Settings));
        Assert.True(Directory.Exists(unowned));
        Assert.True(File.Exists(f.SettingsFile));

        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Discard(f.Stage, stage.StageDirectory));
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Discard(f.Stage, second.StageDirectory));
        Assert.True(File.Exists(settings));
        Assert.True(File.Exists(Path.Combine(second.StageDirectory, "local", "extra.txt")));
        var clean = PersonalProfileMigration.Stage(f.Request());
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Discard(f.Root, clean.StageDirectory));
        PersonalProfileMigration.Discard(f.Stage, clean.StageDirectory);
        Assert.False(Directory.Exists(clean.StageDirectory));
        Assert.True(Directory.Exists(unowned));
    }

    [Fact]
    public void Redirected_source_entries_are_rejected()
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips });
        string elsewhere = Directory.CreateDirectory(Path.Combine(f.Root, "elsewhere")).FullName;
        try { Directory.CreateSymbolicLink(Path.Combine(f.Local, "clip-details"), elsewhere); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // Symbolic links need Developer Mode or the create-symlink privilege on this machine.
        }

        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.Stage(f.Request()));
        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Stage));
    }

    [Fact]
    public void Portable_activation_upgrades_schema_preserves_identity_and_rolls_back_without_deletion()
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips, ["RecordingEnabled"] = false, ["BufferSeconds"] = 47 });
        string sourceDb = f.CreateLibrary();
        f.Write(f.MediaPath("clip-in-database"), "synthetic immutable recording");
        using (var connection = new LibraryDatabase(sourceDb).Open())
            LibraryDatabase.Execute(connection, null, "DROP TABLE physical_folder_tags; DROP TABLE remux_restores; DROP TABLE remux_proof_bindings; DROP TABLE remux_retained_media; DROP TABLE replay_retained_media; ALTER TABLE replay_unions DROP COLUMN cleanup_complete; ALTER TABLE replay_unions DROP COLUMN cleanup_started; ALTER TABLE replay_unions DROP COLUMN cleanup_eligible; DROP TABLE clip_reference_collections; DROP TABLE reference_collections; PRAGMA user_version=10;");
        var before = f.SourceHashes();

        var activation = PersonalProfileMigration.ActivatePortable(f.Request());

        Assert.Equal(before, f.SourceHashes());
        Assert.False(Directory.Exists(activation.Candidate));
        Assert.Equal(10, PersonalProfileMigration.Verify(activation.BackupStage).Library.SchemaVersion);
        var settings = AppSettings.Parse(File.ReadAllText(Path.Combine(f.TargetSettings, "settings.json")));
        Assert.Equal(f.LegacyClips, settings.ClipsFolder);
        Assert.False(settings.RecordingEnabled);
        Assert.Equal(47, settings.BufferSeconds);
        string db = Path.Combine(f.TargetLocal, "library", "clips.sqlite3");
        using (var connection = new LibraryDatabase(db).Open())
        {
            Assert.Equal((long)LibraryDatabase.SchemaVersion, LibraryDatabase.Scalar(connection, null, "PRAGMA user_version;"));
            Assert.Equal("ok", LibraryDatabase.Scalar(connection, null, "PRAGMA quick_check;"));
            Assert.Equal("clip-in-database", LibraryDatabase.Scalar(connection, null, "SELECT id FROM clips;"));
            Assert.Equal(f.MediaPath("clip-in-database"), LibraryDatabase.Scalar(connection, null, "SELECT path FROM clips;"));
            Assert.Equal(f.LegacyClips, LibraryDatabase.Scalar(connection, null, "SELECT path FROM roots;"));
        }

        // New target-only data is quarantined, never discarded during rollback.
        string added = Path.Combine(f.TargetLocal, "post-activation.txt");
        File.WriteAllText(added, "retain this too");
        var recovered = PersonalProfileMigration.ReadPortableActivation(f.Stage, activation.TargetRoot);
        Assert.Equal(activation, recovered);
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.RollbackPortable(f.Stage, recovered, false));
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.RollbackPortable(f.Stage,
            recovered with { BackupManifestHash = new string('0', 64) }, true));
        Assert.True(Directory.Exists(activation.TargetRoot));
        PersonalProfileMigration.RollbackPortable(f.Stage, recovered, true);
        Assert.False(Directory.Exists(activation.TargetRoot));
        Assert.Equal("retain this too", File.ReadAllText(Path.Combine(activation.Candidate, "local", "post-activation.txt")));
        Assert.Equal(before, f.SourceHashes());
        PersonalProfileMigration.Verify(activation.BackupStage);
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.RollbackPortable(f.Stage, activation, true));
    }

    [Fact]
    public void Portable_activation_refuses_existing_target_and_blocked_profile()
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips });
        f.Write(Path.Combine(f.TargetSettings, "existing.txt"), "keep");
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.ActivatePortable(f.Request()));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(f.TargetSettings, "existing.txt")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Stage));
        // Remove only the test-owned existing target.
        Directory.Delete(Path.GetDirectoryName(f.TargetSettings)!, true);
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips, ["UnknownLegacySetting"] = 1 });
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.ActivatePortable(f.Request()));
        Assert.False(Directory.Exists(Path.GetDirectoryName(f.TargetSettings)));
        Assert.Single(Directory.EnumerateDirectories(f.Stage));
    }

    [Fact]
    public void Portable_activation_cancelled_before_publication_leaves_target_absent()
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips });
        Assert.Throws<OperationCanceledException>(() =>
            PersonalProfileMigration.ActivatePortable(f.Request(), new CancellationToken(true)));
        Assert.False(Directory.Exists(Path.GetDirectoryName(f.TargetSettings)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Stage));
    }

    [Theory]
    [InlineData("primary")]
    [InlineData("additional")]
    [InlineData("additional-ancestor")]
    [InlineData("indexed-root")]
    [InlineData("indexed-root-ancestor")]
    [InlineData("indexed-clip")]
    [InlineData("settings-file")]
    public void Portable_activation_refuses_media_and_file_references_overlapping_whole_target(string kind)
    {
        using var f = new Fixture();
        string target = Path.GetDirectoryName(f.TargetSettings)!;
        string futureClips = Path.Combine(target, "clips");
        var settings = new JsonObject { ["ClipsFolder"] = f.LegacyClips, ["RecordingEnabled"] = false };
        if (kind == "primary") settings["ClipsFolder"] = futureClips;
        if (kind == "additional") settings["AdditionalClipSources"] = new JsonArray(JsonValue.Create(futureClips));
        if (kind == "additional-ancestor") settings["AdditionalClipSources"] = new JsonArray(JsonValue.Create(f.Root));
        if (kind == "settings-file") settings["ClipSoundFilePath"] = Path.Combine(target, "sounds", "chime.wav");
        f.WriteSettings(settings);
        if (kind.StartsWith("indexed-", StringComparison.Ordinal))
        {
            string database = f.CreateLibrary();
            using var connection = new LibraryDatabase(database).Open();
            if (kind == "indexed-clip")
                LibraryDatabase.Execute(connection, null, "UPDATE clips SET path=$path, path_key=$key;",
                    ("$path", Path.Combine(futureClips, "clip.mp4")), ("$key", Path.Combine(futureClips, "clip.mp4").ToUpperInvariant()));
            else
            {
                string root = kind == "indexed-root" ? futureClips : f.Root;
                LibraryDatabase.Execute(connection, null, "UPDATE roots SET path=$path,path_key=$key;",
                    ("$path", root), ("$key", root.ToUpperInvariant()));
            }
        }
        var before = f.SourceHashes();

        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.ActivatePortable(f.Request()));

        Assert.False(Directory.Exists(target));
        var stage = Assert.Single(Directory.EnumerateDirectories(f.Stage));
        var manifest = PersonalProfileMigration.Verify(stage);
        Assert.True(manifest.ActivationBlocked);
        Assert.Contains(manifest.Blockers, b => b.Contains("target", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(before, f.SourceHashes());
    }

    [Fact]
    public void Portable_rollback_refuses_replacement_directory_with_copied_receipt()
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips });
        var activation = PersonalProfileMigration.ActivatePortable(f.Request());
        var before = f.SourceHashes();
        string saved = Path.Combine(f.Root, "original-activated-profile");
        Directory.Move(activation.TargetRoot, saved);
        Directory.CreateDirectory(activation.TargetRoot);
        File.Copy(Path.Combine(saved, ".muninn-migration-activation.json"),
            Path.Combine(activation.TargetRoot, ".muninn-migration-activation.json"));
        string unrelated = Path.Combine(activation.TargetRoot, "unrelated.txt");
        File.WriteAllText(unrelated, "must not move");

        Assert.Throws<PersonalProfileMigrationException>(() =>
            PersonalProfileMigration.RollbackPortable(f.Stage, activation, true));
        Assert.Equal("must not move", File.ReadAllText(unrelated));
        Assert.True(Directory.Exists(saved));
        Assert.False(Directory.Exists(activation.Candidate));
        Assert.Equal(before, f.SourceHashes());
    }

    [Fact]
    public void Portable_rollback_refuses_receipt_retargeted_to_another_directory()
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips });
        var activation = PersonalProfileMigration.ActivatePortable(f.Request());
        string foreign = Path.Combine(f.Root, "unrelated");
        Directory.CreateDirectory(foreign);
        var forged = activation with { TargetRoot = foreign };
        File.WriteAllBytes(Path.Combine(foreign, ".muninn-migration-activation.json"),
            JsonSerializer.SerializeToUtf8Bytes(forged));
        string unrelated = Path.Combine(foreign, "unrelated.txt");
        File.WriteAllText(unrelated, "must not move");

        Assert.Throws<PersonalProfileMigrationException>(() =>
            PersonalProfileMigration.RollbackPortable(f.Stage, forged, true));
        Assert.Equal("must not move", File.ReadAllText(unrelated));
        Assert.True(Directory.Exists(activation.TargetRoot));
        Assert.False(Directory.Exists(activation.Candidate));
    }

    [Fact]
    public void Portable_activation_backup_cannot_be_discarded_by_staging_cleanup()
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips });
        var activation = PersonalProfileMigration.ActivatePortable(f.Request());

        Assert.Throws<PersonalProfileMigrationException>(() =>
            PersonalProfileMigration.Discard(f.Stage, activation.BackupStage));
        Assert.True(Directory.Exists(activation.BackupStage));
        PersonalProfileMigration.RollbackPortable(f.Stage, activation, true);
        PersonalProfileMigration.Verify(activation.BackupStage);
        Assert.Throws<PersonalProfileMigrationException>(() =>
            PersonalProfileMigration.Discard(f.Stage, activation.BackupStage));
    }

    [Fact]
    public void Verified_directory_rename_rejects_wrong_identity_and_occupied_destination()
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips });
        var activation = PersonalProfileMigration.ActivatePortable(f.Request());
        var before = f.SourceHashes();
        string unrelated = Path.Combine(f.Root, "unrelated-directory");
        Directory.CreateDirectory(unrelated);
        File.WriteAllText(Path.Combine(unrelated, "sentinel.txt"), "unrelated");
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.MoveVerifiedDirectory(
            unrelated, activation.Candidate, activation.DirectoryIdentity));
        Assert.Equal("unrelated", File.ReadAllText(Path.Combine(unrelated, "sentinel.txt")));
        Assert.False(Directory.Exists(activation.Candidate));
        Directory.CreateDirectory(activation.Candidate);
        File.WriteAllText(Path.Combine(activation.Candidate, "sentinel.txt"), "occupied");
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.MoveVerifiedDirectory(
            activation.TargetRoot, activation.Candidate, activation.DirectoryIdentity));
        Assert.Equal("occupied", File.ReadAllText(Path.Combine(activation.Candidate, "sentinel.txt")));
        static string ActualIdentity(string directory)
        {
            using var handle = LibraryFiles.OpenSafeDirectory(directory);
            Assert.True(LibraryFiles.TryReadFileId(handle, out ulong volume, out ulong low, out ulong high));
            return FormattableString.Invariant($"{volume:X16}:{high:X16}{low:X16}");
        }
        Assert.Equal(activation.DirectoryIdentity, ActualIdentity(activation.TargetRoot));
        string conflictIdentity = ActualIdentity(activation.Candidate);
        string unrelatedIdentity = ActualIdentity(unrelated);
        Assert.NotEqual(activation.DirectoryIdentity, conflictIdentity);
        Assert.NotEqual(activation.DirectoryIdentity, unrelatedIdentity);
        Assert.True(File.Exists(Path.Combine(activation.TargetRoot, "settings", "settings.json")));
        Assert.Equal(before, f.SourceHashes());
        // Remove only the fixture-owned conflict, then verify the real rollback still succeeds.
        Directory.Move(activation.Candidate, Path.Combine(f.Root, "saved-conflict"));
        PersonalProfileMigration.RollbackPortable(f.Stage, activation, true);
        Assert.False(Directory.Exists(activation.TargetRoot));
        Assert.True(File.Exists(Path.Combine(activation.Candidate, "settings", "settings.json")));
        Assert.Equal(activation.DirectoryIdentity, ActualIdentity(activation.Candidate));
        Assert.Equal(conflictIdentity, ActualIdentity(Path.Combine(f.Root, "saved-conflict")));
        Assert.Equal(unrelatedIdentity, ActualIdentity(unrelated));
        Assert.Equal("occupied", File.ReadAllText(Path.Combine(f.Root, "saved-conflict", "sentinel.txt")));
        Assert.Equal(before, f.SourceHashes());
    }

    [Fact]
    public void Verified_directory_rename_refuses_a_directory_held_by_another_handle()
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips });
        var activation = PersonalProfileMigration.ActivatePortable(f.Request());
        var before = f.SourceHashes();
        // Attribute-only handles are exempt from ordinary sharing checks. Open with
        // actual directory listing access and without FILE_SHARE_DELETE.
        using (var held = LibraryFiles.CreateFileW(activation.TargetRoot, 0x81, 1,
            IntPtr.Zero, 3, 0x02200000, IntPtr.Zero))
        {
            Assert.False(held.IsInvalid);
            Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.MoveVerifiedDirectory(
                activation.TargetRoot, activation.Candidate, activation.DirectoryIdentity));
            Assert.True(Directory.Exists(activation.TargetRoot));
            Assert.False(Directory.Exists(activation.Candidate));
        }
        PersonalProfileMigration.RollbackPortable(f.Stage, activation, true);
        Assert.False(Directory.Exists(activation.TargetRoot));
        Assert.True(Directory.Exists(activation.Candidate));
        Assert.Equal(before, f.SourceHashes());
    }

    [Fact]
    public void Activation_preserves_legacy_preferences_but_requires_new_explicit_recording_consent()
    {
        using var f = new Fixture();
        var original = new JsonObject
        {
            ["ClipsFolder"] = f.LegacyClips,
            ["RecordingEnabled"] = true,
            ["ReplayOnboardingCompleted"] = true,
            ["GuidedSetupStep"] = null,
            ["EnableReplayOnStartup"] = true,
            ["StartInTray"] = true,
            ["BufferSeconds"] = 47,
            ["HotkeyKey"] = 0x78,
            ["AllowedRecordingDisplays"] = new JsonArray(JsonValue.Create("fixture-monitor")),
            ["MicDeviceIds"] = new JsonArray(JsonValue.Create("fixture-mic"))
        };
        f.WriteSettings(original);
        f.CreateLibrary();
        f.Write(f.MediaPath("clip-in-database"), "synthetic recording");
        var before = f.SourceHashes();
        var activated = PersonalProfileMigration.ActivatePortable(f.Request());
        string file = Path.Combine(f.TargetSettings, "settings.json");
        var text = File.ReadAllText(file);
        var saved = JsonNode.Parse(text)!.AsObject();
        foreach (var (name, value) in original)
            if (name is not ("RecordingEnabled" or "ReplayOnboardingCompleted" or "GuidedSetupStep"))
                Assert.True(JsonNode.DeepEquals(value, saved[name]), name);
        Assert.Equal(File.ReadAllBytes(f.SettingsFile),
            File.ReadAllBytes(Path.Combine(activated.BackupStage, "settings", "settings.json")));
        var settings = AppSettings.Parse(text);
        Assert.True(settings.RequiresLegacyMigrationReview);
        Assert.True(QuickClip.NativeUi.NativeSettingsView.ShouldOfferSetup(settings));
        Assert.Equal(0, settings.GuidedSetupStep);
        Assert.False(settings.RecordingEnabled);
        Assert.True(settings.EnableReplayOnStartup);
        settings.ApplyReplayStartupPreference(true);
        Assert.False(settings.RecordingEnabled);
        Assert.False(QuickClip.Shell.RecordingHotkeys.CanDispatch(QuickClip.Shell.RecordingCommand.ToggleMaster, settings, true, false));
        Assert.False(QuickClip.Recording.Recorder.TryChangeMaster(settings, true,
            _ => throw new InvalidOperationException("Must not persist an ordinary master enable"),
            () => throw new InvalidOperationException("Must not start recording")));

        // A restart after an interrupted guide transaction is still paused.
        settings.GuidedSetupStep = 8;
        settings.RecordingEnabled = true;
        var interrupted = AppSettings.Parse(settings.ToJson());
        Assert.False(interrupted.RecordingEnabled);
        Assert.True(interrupted.RequiresLegacyMigrationReview);
        Assert.Equal(8, interrupted.GuidedSetupStep);
        Assert.True(QuickClip.NativeUi.NativeSettingsView.ShouldOfferSetup(interrupted));

        // Existing explicit completion transaction, entirely synthetic callbacks.
        int applies = 0;
        Assert.Null(QuickClip.Recording.Recorder.CompleteSetupTransaction(interrupted,
            enabled => { interrupted.RecordingEnabled = enabled; return true; },
            () => { applies++; return null; }, _ => true,
            () => throw new InvalidOperationException("Unexpected rollback")));
        Assert.Equal(1, applies);
        var completed = AppSettings.Parse(interrupted.ToJson());
        Assert.True(completed.ReplayOnboardingCompleted);
        Assert.False(completed.RequiresLegacyMigrationReview);
        Assert.True(completed.RecordingEnabled);
        Assert.False(QuickClip.NativeUi.NativeSettingsView.ShouldOfferSetup(completed));
        File.WriteAllText(file, completed.ToJson());
        Assert.Equal(before, f.SourceHashes());
        PersonalProfileMigration.RollbackPortable(f.Stage, activated, true);
        Assert.True(AppSettings.Parse(File.ReadAllText(Path.Combine(activated.Candidate, "settings", "settings.json"))).ReplayOnboardingCompleted);
        Assert.Equal(before, f.SourceHashes());
    }

    [Fact]
    public void Verified_repeat_preserves_target_progress_and_rollback_never_reactivates_it()
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips, ["RecordingEnabled"] = true });
        f.CreateLibrary();
        var original = f.SourceHashes();
        var first = PersonalProfileMigration.ActivatePortable(f.Request());
        string settings = Path.Combine(f.TargetSettings, "settings.json");
        var progressed = AppSettings.Parse(File.ReadAllText(settings));
        progressed.GuidedSetupStep = 4;
        File.WriteAllText(settings, progressed.ToJson());
        f.Write(Path.Combine(f.TargetLocal, "new-local-data.txt"), "preserve");
        var targetBefore = File.ReadAllBytes(settings);
        var stageBefore = Directory.EnumerateFileSystemEntries(f.Stage).Order().ToArray();
        var repeated = PersonalProfileMigration.ActivatePortable(f.Request());
        Assert.Equal(first, repeated);
        Assert.Equal(targetBefore, File.ReadAllBytes(settings));
        Assert.Equal(stageBefore, Directory.EnumerateFileSystemEntries(f.Stage).Order().ToArray());
        Assert.Equal("preserve", File.ReadAllText(Path.Combine(f.TargetLocal, "new-local-data.txt")));
        Assert.Equal(original, f.SourceHashes());

        PersonalProfileMigration.RollbackPortable(f.Stage, first, true);
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.ActivatePortable(f.Request()));
        Assert.False(Directory.Exists(first.TargetRoot));
        Assert.Equal("preserve", File.ReadAllText(Path.Combine(first.Candidate, "local", "new-local-data.txt")));
        Assert.Equal(original, f.SourceHashes());
    }

    [Fact]
    public void Repeat_refuses_changed_legacy_snapshot_without_touching_published_profile()
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips, ["BufferSeconds"] = 47 });
        var first = PersonalProfileMigration.ActivatePortable(f.Request());
        string targetFile = Path.Combine(f.TargetSettings, "settings.json");
        byte[] targetBefore = File.ReadAllBytes(targetFile);
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips, ["BufferSeconds"] = 120 });
        var changed = f.SourceHashes();
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.ActivatePortable(f.Request()));
        Assert.Equal(targetBefore, File.ReadAllBytes(targetFile));
        Assert.Equal(changed, f.SourceHashes());
        PersonalProfileMigration.RollbackPortable(f.Stage, first, true);
    }

    [Fact]
    public void Library_content_proof_accepts_added_columns_but_refuses_same_count_mutations()
    {
        using var f = new Fixture();
        string db = f.CreateLibrary();
        using var c = new LibraryDatabase(db).Open();
        LibraryDatabase.Execute(c, null, "CREATE TABLE fixture_values(id TEXT PRIMARY KEY, value BLOB, optional TEXT, number REAL); INSERT INTO fixture_values VALUES('one', X'0102', NULL, 1.25);");
        var original = LibraryContentProof.Read(c, default);
        LibraryDatabase.Execute(c, null, "ALTER TABLE fixture_values ADD COLUMN added INTEGER NOT NULL DEFAULT 0;");
        LibraryContentProof.Verify(c, original, default);
        LibraryDatabase.Execute(c, null, "UPDATE clips SET title='Changed' WHERE id='clip-in-database';");
        Assert.Throws<PersonalProfileMigrationException>(() => LibraryContentProof.Verify(c, original, default));
        LibraryDatabase.Execute(c, null, "UPDATE clips SET title='Title' WHERE id='clip-in-database'; UPDATE fixture_values SET value=X'0103';");
        Assert.Throws<PersonalProfileMigrationException>(() => LibraryContentProof.Verify(c, original, default));
    }

    [Fact]
    public void Published_profile_preserves_media_identity_annotations_and_target_only_progress()
    {
        using var f = new Fixture();
        string extra = Directory.CreateDirectory(Path.Combine(f.Root, "additional media")).FullName;
        f.WriteSettings(new JsonObject
        {
            ["ClipsFolder"] = f.LegacyClips,
            ["AdditionalClipSources"] = new JsonArray(JsonValue.Create(extra)),
            ["BufferSeconds"] = 47,
            ["RecordingEnabled"] = true,
            ["ReplayOnboardingCompleted"] = true
        });
        string media = f.MediaPath("clip-in-database");
        f.Write(media, Enumerable.Range(0, 256).Select(i => (byte)i).ToArray());
        FileStamp ReadMedia()
        {
            using var h = File.OpenHandle(media, FileMode.Open, FileAccess.Read, FileShare.Read);
            return LibraryFiles.ReadStamp(h);
        }
        var stamp = ReadMedia();
        Assert.False(string.IsNullOrWhiteSpace(stamp.Identity));
        string database = f.CreateLibrary();
        using (var c = new LibraryDatabase(database).Open())
        {
            LibraryDatabase.Execute(c, null, """
                UPDATE clips SET file_id=$identity,created_ticks=$created,modified_ticks=$modified,bytes=$bytes,
                    favorite=1,title='Original title',title_key='original title',title_edited=1 WHERE id='clip-in-database';
                INSERT INTO tags(id,name,name_key,game_id,color) VALUES(42,'Multiplayer','multiplayer','game-fixture','#00aaff');
                INSERT INTO clip_tags(clip_id,tag_id) VALUES('clip-in-database',42);
                INSERT INTO collections(id,name,name_key,game_id,folder_leaf,folder_key)
                    VALUES('legacy-group','Campaign','campaign','game-fixture','Campaign','campaign');
                INSERT INTO clip_collections(clip_id,collection_id) VALUES('clip-in-database','legacy-group');
                INSERT INTO bookmarks(id,clip_id,offset_ticks,label,origin)
                    VALUES('bookmark-fixture','clip-in-database',2,'Checkpoint',0);
                """, ("$identity", stamp.Identity!), ("$created", stamp.Created),
                ("$modified", stamp.Modified), ("$bytes", stamp.Bytes));
        }
        var before = f.SourceHashes();
        var activation = PersonalProfileMigration.ActivatePortable(f.Request());
        Assert.Equal(activation, PersonalProfileMigration.ReadPortableActivation(f.Stage, activation.TargetRoot));
        var saved = AppSettings.Parse(File.ReadAllText(Path.Combine(f.TargetSettings, "settings.json")));
        Assert.Equal(f.LegacyClips, saved.ClipsFolder);
        Assert.Equal(new[] { extra }, saved.AdditionalClipSources);
        Assert.Equal(47, saved.BufferSeconds);
        Assert.False(saved.RecordingEnabled);
        Assert.True(saved.RequiresLegacyMigrationReview);

        string targetDb = Path.Combine(f.TargetLocal, "library", "clips.sqlite3");
        using (var c = new LibraryDatabase(targetDb).Open())
        {
            Assert.Equal("ok", LibraryDatabase.Scalar(c, null, "PRAGMA quick_check;"));
            Assert.Equal(media, LibraryDatabase.Scalar(c, null, "SELECT path FROM clips WHERE id='clip-in-database';"));
            Assert.Equal(stamp.Identity, LibraryDatabase.Scalar(c, null, "SELECT file_id FROM clips WHERE id='clip-in-database';"));
            Assert.Equal(stamp.Created, LibraryDatabase.Scalar(c, null, "SELECT created_ticks FROM clips;"));
            Assert.Equal(stamp.Modified, LibraryDatabase.Scalar(c, null, "SELECT modified_ticks FROM clips;"));
            Assert.Equal(stamp.Bytes, LibraryDatabase.Scalar(c, null, "SELECT bytes FROM clips;"));
            Assert.Equal(1L, LibraryDatabase.Scalar(c, null, "SELECT favorite FROM clips;"));
            Assert.Equal("Original title", LibraryDatabase.Scalar(c, null, "SELECT title FROM clips;"));
            Assert.Equal("Multiplayer", LibraryDatabase.Scalar(c, null, "SELECT t.name FROM tags t JOIN clip_tags ct ON t.id=ct.tag_id WHERE ct.clip_id='clip-in-database' AND t.id=42;"));
            Assert.Equal("Campaign", LibraryDatabase.Scalar(c, null, "SELECT c.folder_leaf FROM collections c JOIN clip_collections cc ON c.id=cc.collection_id WHERE cc.clip_id='clip-in-database' AND c.id='legacy-group';"));
            Assert.Equal("Checkpoint", LibraryDatabase.Scalar(c, null, "SELECT label FROM bookmarks WHERE id='bookmark-fixture' AND clip_id='clip-in-database' AND offset_ticks=2;"));
            LibraryDatabase.Execute(c, null, "UPDATE clips SET title='Changed only in Muninn',title_key='changed only in muninn' WHERE id='clip-in-database';");
        }
        using (var c = new LibraryDatabase(targetDb).Open())
            Assert.Equal("Changed only in Muninn", LibraryDatabase.Scalar(c, null, "SELECT title FROM clips;"));
        Assert.Equal(activation, PersonalProfileMigration.ActivatePortable(f.Request()));
        Assert.Equal(stamp, ReadMedia());
        Assert.Equal(before, f.SourceHashes());
        PersonalProfileMigration.RollbackPortable(f.Stage, PersonalProfileMigration.ReadPortableActivation(f.Stage, activation.TargetRoot), true);
        Assert.False(Directory.Exists(activation.TargetRoot));
        using (var c = new LibraryDatabase(Path.Combine(activation.Candidate, "local", "library", "clips.sqlite3")).Open())
            Assert.Equal("Changed only in Muninn", LibraryDatabase.Scalar(c, null, "SELECT title FROM clips;"));
        Assert.Equal(before, f.SourceHashes());
        Assert.Equal(stamp, ReadMedia());
        PersonalProfileMigration.Verify(activation.BackupStage);
    }

    [Fact]
    public void Retained_prepublication_state_refuses_automatic_reactivation_and_preserves_candidate()
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips });
        var before = f.SourceHashes();
        var activation = PersonalProfileMigration.ActivatePortable(f.Request());
        // Reconstruct the durable state before publication (authority and
        // receipt written, candidate present, target absent); not a crash injection.
        PersonalProfileMigration.MoveVerifiedDirectory(activation.TargetRoot, activation.Candidate, activation.DirectoryIdentity);
        string settings = Path.Combine(activation.Candidate, "settings", "settings.json");
        byte[] staged = File.ReadAllBytes(settings);
        string[] entries = Directory.GetFileSystemEntries(f.Stage).Order(StringComparer.Ordinal).ToArray();
        var failure = Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.ActivatePortable(f.Request()));
        Assert.Contains("retained migration transaction", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(activation.TargetRoot));
        Assert.Equal(staged, File.ReadAllBytes(settings));
        Assert.Equal(entries, Directory.GetFileSystemEntries(f.Stage).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(before, f.SourceHashes());
        PersonalProfileMigration.Verify(activation.BackupStage);
    }

    [Theory]
    [InlineData("authority")]
    [InlineData("backup")]
    public void Reopen_and_rollback_fail_closed_when_durable_migration_evidence_changes(string tamper)
    {
        using var f = new Fixture();
        f.WriteSettings(new JsonObject { ["ClipsFolder"] = f.LegacyClips });
        var activation = PersonalProfileMigration.ActivatePortable(f.Request());
        var before = f.SourceHashes();
        string settings = Path.Combine(f.TargetSettings, "settings.json");
        byte[] published = File.ReadAllBytes(settings);
        string evidence = tamper == "authority"
            ? Path.Combine(f.Stage, ".muninn-activation-authority-" + activation.StageId + ".json")
            : Path.Combine(activation.BackupStage, "settings", "settings.json");
        byte[] good = File.ReadAllBytes(evidence);
        File.WriteAllText(evidence, "{}");
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.ReadPortableActivation(f.Stage, activation.TargetRoot));
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.ActivatePortable(f.Request()));
        Assert.Throws<PersonalProfileMigrationException>(() => PersonalProfileMigration.RollbackPortable(f.Stage, activation, true));
        Assert.Equal(published, File.ReadAllBytes(settings));
        Assert.False(Directory.Exists(activation.Candidate));
        Assert.Equal(before, f.SourceHashes());
        File.WriteAllBytes(evidence, good);
        PersonalProfileMigration.RollbackPortable(f.Stage, activation, true);
        Assert.False(Directory.Exists(activation.TargetRoot));
        Assert.Equal(published, File.ReadAllBytes(Path.Combine(activation.Candidate, "settings", "settings.json")));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("muninn-profile-migration-");
        public string Root => _root.FullName;
        public string Settings => Path.Combine(Root, "legacy", "settings");
        public string Local => Path.Combine(Root, "legacy", "local");
        public string LegacyClips => Path.Combine(Root, "legacy", "clips");
        public string LegacyShared => Path.Combine(Root, "legacy", "shared");
        public string Stage => Path.Combine(Root, "stage");
        public string TargetSettings => Path.Combine(Root, "target", "settings");
        public string TargetLocal => Path.Combine(Root, "target", "local");
        public string SettingsFile => Path.Combine(Settings, "settings.json");

        public Fixture()
        {
            Directory.CreateDirectory(Settings);
            Directory.CreateDirectory(Local);
            Directory.CreateDirectory(Stage);
        }

        public PersonalProfileMigrationRequest Request() => new()
        {
            SourceSettingsDirectory = Settings, SourceLocalDirectory = Local, LegacyDefaultClipsDirectory = LegacyClips,
            LegacySharedDirectory = LegacyShared, StagingRoot = Stage, TargetSettingsDirectory = TargetSettings,
            TargetLocalDirectory = TargetLocal, SourceQuiescenceConfirmed = true, LegacyRegistrationsConfirmedResolved = true,
        };

        public void WriteSettings(JsonObject settings) =>
            File.WriteAllText(SettingsFile, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        public void Write(string path, string text) => Write(path, Encoding.UTF8.GetBytes(text));

        public void Write(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }

        public string MediaPath(string id) => Path.Combine(LegacyClips, "Fixture", id + ".mp4");

        public string CreateLibrary()
        {
            string database = Path.Combine(Directory.CreateDirectory(Path.Combine(Local, "library")).FullName, "clips.sqlite3");
            using var connection = new LibraryDatabase(database).Open();
            InsertRoot(connection);
            InsertClip(connection, "clip-in-database");
            return database;
        }

        /// <summary>Copies a database and its uncheckpointed write-ahead log while the builder connection is still open.</summary>
        public string CreateLibraryWithPendingWal(string checkpointed, string pending)
        {
            string built = Path.Combine(Directory.CreateDirectory(Path.Combine(Root, "wal-build")).FullName, "clips.sqlite3");
            string database = Path.Combine(Directory.CreateDirectory(Path.Combine(Local, "library")).FullName, "clips.sqlite3");
            using (var connection = new LibraryDatabase(built).Open())
            {
                InsertRoot(connection);
                InsertClip(connection, checkpointed);
                LibraryDatabase.Scalar(connection, null, "PRAGMA wal_checkpoint(TRUNCATE);");
                LibraryDatabase.Scalar(connection, null, "PRAGMA wal_autocheckpoint=0;");
                InsertClip(connection, pending);
                CopyShared(built, database);
                CopyShared(built + "-wal", database + "-wal");
            }
            return database;
        }

        private static void CopyShared(string source, string destination)
        {
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
            input.CopyTo(output);
        }

        private void InsertRoot(SqliteConnection connection) => LibraryDatabase.Execute(connection, null,
            "INSERT INTO roots(id,path,path_key,category,exclusions) VALUES('root-1',$path,$key,0,'[]');",
            ("$path", LegacyClips), ("$key", LegacyClips.ToUpperInvariant()));

        private void InsertClip(SqliteConnection connection, string id) => LibraryDatabase.Execute(connection, null, """
            INSERT INTO clips(id,root_id,path,path_key,file_id,created_ticks,modified_ticks,bytes,captured_ticks,captured_offset,
                date_source,duration_ticks,availability,legacy_metadata,title,title_key,game,game_key)
            VALUES($id,'root-1',$path,$key,$id,1,2,3,4,0,0,5,0,0,'Title','title','Fixture','fixture');
            """, ("$id", id), ("$path", MediaPath(id)), ("$key", MediaPath(id).ToUpperInvariant()));

        /// <summary>Every file below the legacy fixture, with its SHA-256.</summary>
        public SortedDictionary<string, string> SourceHashes()
        {
            var result = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string legacy = Path.Combine(Root, "legacy");
            foreach (string file in Directory.EnumerateFiles(legacy, "*", SearchOption.AllDirectories))
                result[Path.GetRelativePath(legacy, file)] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
            return result;
        }

        public void Dispose()
        {
            try { _root.Delete(recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Records holding arrays and dictionaries compare by reference; compare their serialized form.</summary>
    private sealed class ManifestComparer : IEqualityComparer<PersonalProfileMigrationManifest>
    {
        public static readonly ManifestComparer Instance = new();
        public bool Equals(PersonalProfileMigrationManifest? x, PersonalProfileMigrationManifest? y) =>
            JsonSerializer.Serialize(x) == JsonSerializer.Serialize(y);
        public int GetHashCode(PersonalProfileMigrationManifest obj) => 0;
    }
}
