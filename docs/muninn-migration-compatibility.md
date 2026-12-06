# Muninn migration from QuickClip Personal — compatibility notes

Status: partial Group G implementation. Offline staging, portable activation, rollback and generated-PE installed-switch fixtures exist. Production installation/migration remains gated. No owner installation or release has been authorized.

## Why there is no in-place upgrade
The legacy QuickClip Personal updater accepts only a stable `personal-v<semver>` tag, the exact legacy asset URL/name,
a SHA-256 digest, the old setup PE protocol description, and its registered `QuickClip.exe` product/version. Muninn
deliberately uses a separate Inno AppId, profile, mutex/pipe identity and a disabled update feed
(`Updater.IsEnabled` is false for Personal), and its setup refuses folders containing `QuickClip.exe`. Do not weaken
legacy checks or publish a Muninn release on the legacy feed; a direct new installer is not compatible with the legacy
updater.

## What `PersonalProfileMigration.Stage` does
`src/QuickClip/Updates/PersonalProfileMigration.cs`. Every location is explicit and caller-supplied; there is no default
profile, environment, registry or known-folder resolution.

- Preconditions: caller confirms quiescence (legacy app, update worker and Setup closed); all folders are absolute,
  on a local drive letter, not drive roots, mutually non-overlapping and free of reparse points. Source files are held
  open with `FileShare.Read` during staging (an open SQLite writer is rejected) and the source tree metadata fingerprint must be
  identical before and after.
- Creates a new `muninn-profile-stage-<guid>` folder under the staging root with an ownership marker, in Muninn's
  portable layout (`settings\`, `local\`). All writes use `CreateNew`; nothing outside the stage is written. Failure
  removes only the owned stage. `Verify` re-hashes every staged file against `migration-manifest.json`; `Discard`
  requires the explicit staging root, matching marker and a verified manifest; altered stages are retained.
- `settings.json`: strict UTF-8 JSON object without repeated keys. An explicit `ClipsFolder` keeps the file byte for
  byte; a missing one is written explicitly as the supplied legacy default clip folder (Muninn's own default would point
  elsewhere). Unknown properties are preserved verbatim. The staged text must pass `AppSettings.Parse`. No permission
  keys are added. String values pointing into the legacy profile or shared folders are blockers.
- `game-recording-profiles.json`: copied raw, then validated with `GameProfileStore` (schema 1 or 2).
- `local\library\clips.sqlite3` (+ `-wal`): the locked files are copied into the stage, SQLite opens only that copy,
  and the backup API writes the staged database. Application id, schema version (1–current), `quick_check`, per-table
  row counts, `foreign_key_check` and root/combined-replay references are verified. IDs and absolute paths are
  unchanged; no schema upgrade is performed. A rollback journal is rejected.
- `clip-details\` and `editor-recovery\`: only hash-named JSON entries that validate (recovery names must equal the key
  derived from their own source stamp) are copied. Media paths do not change, so their keys remain valid.

## Activation blockers recorded, never resolved here
Unknown settings/local entries; unrecognized settings properties; unresolved journals (`media-staging`,
`editor-replacements`, `native-trash`, `share-retention`, `replay-timeline`); an interrupted legacy update
(`updates\pending`); copies remaining in the legacy shared folder; references into legacy profile/shared folders;
foreign-key violations; an unrelated existing Muninn profile at the target (never overwritten); unsupplied targets; legacy
startup/Explorer/installer registrations not confirmed resolved by the caller. Caches and diagnostics (`thumbs`,
`diagnostics`, `native-qualification`, error log) and legacy update staging are skipped.

## Portable activation and recovery

PersonalProfileMigration.ActivatePortable requires an explicitly supplied portable target on the same volume, confirmed quiescence and resolved registrations. It retains a verified backup, creates a new candidate, upgrades the SQLite schema in that candidate, verifies library identity/content and media references, and publishes by identity-bound directory rename. Recording is disabled and onboarding/review reset for the migrated profile; other settings are retained. Authority and receipt bind the operation to its source, candidate and backup. An identical repeat does not overwrite subsequent target-only progress. Rollback quarantines the activated directory rather than deleting it, retains the source and backup, and refuses changed authority or backup evidence. Retained prepublication state blocks automatic retry; this is not automatic crash resume.

PersonalInstaller.TryMigrateInstalledFixtureAsync is a fixture-only adapter: legacy registration and PE/package identity checks, explicit approval, lifecycle serialization and injected install/switch/restore callbacks. Generated PE tests exercise successful switching, refusal, cancellation and restoration. They do not register or uninstall a real Windows application.

## Remaining production work

Real historical installer bridge and registration/association switch, isolated actual installed lifecycle/restart and interrupted-operation recovery, authenticated production update feed, storage preflight, and release/legal qualification remain open. Unresolved legacy journals, unknown nested settings and unsupported local entries need explicit disposition; do not silently drop them. The portable import preserves paths rather than relocating recording media. Do not infer migration acceptance from staging or fixture tests.

ActivationBlocked reports discovered offline preflight blockers only; false never authorizes activation. Final exact-candidate acceptance, actual installed lifecycle and release authorization are separate gates.