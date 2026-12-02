# Muninn migration from QuickClip Personal — compatibility notes

Status: first offline slice (Group G). Staging only. Nothing is activated, released or installed.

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
foreign-key violations; an existing Muninn profile at the target (never overwritten); unsupplied targets; legacy
startup/Explorer/installer registrations not confirmed resolved by the caller. Caches and diagnostics (`thumbs`,
`diagnostics`, `native-qualification`, error log) and legacy update staging are skipped.

## Not implemented (do not claim full migration)
Activation/commit into a live profile, media moves, registry or Explorer/startup inspection or cleanup, installer or
update handoff, legacy mutex detection, validation of nested unknown settings, `native-game-artwork-v1.json` and the
replay-source catalog. Exercised only against generated scratch fixtures; no real profile or hardware acceptance.

ActivationBlocked reports discovered offline preflight blockers only; false never authorizes activation. Final schema upgrade, media references, free space, startup/registration and installer handoff must pass independently.
