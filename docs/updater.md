# How Muninn checks for and installs updates

Checking never downloads or installs anything. Installing always needs the user's approval and a clean shutdown handoff.

## Automatic checks

| Situation | Behavior |
| --- | --- |
| Start | First check 20 seconds after startup. If the last successful check was under an hour ago (quick restarts), the check waits until an hour after it. |
| Running | About every 3 hours. Unchanged answers are conditional requests (`If-None-Match`, HTTP 304), which GitHub does not count against the unauthenticated limit. |
| Check fails (offline, timeout, GitHub 5xx, rate limit) | Retries after 2 min, 10 min, 30 min, 2 h, then every 6 h. A rate-limit reset or `Retry-After` is honored, up to 2 h. A known update is never hidden by a failed check. |
| Newer release without verifiable packages (still uploading) | Rechecked after 30 minutes, with no error shown. |
| Manual **Check for updates** | Runs immediately and resets the schedule. |
| **Check automatically** off | Nothing runs; the setting is read at every tick, so turning it on checks within a minute if due. |
| Not eligible | Isolated or preview profiles (`MUNINN_DATA_DIR`, settings saving disabled) never check. |
| Clock set backwards | A due time more than 6 h away is treated as due. |

The last GitHub answer (public release metadata only) is kept in `%LOCALAPPDATA%\Muninn\updates\feed-cache.json` with the first-seen time of the offered version and the version already announced. A restart offers the known update immediately and re-validates it against the running version. A damaged file is ignored.

A tray notification appears once per version, across restarts.

Diagnostics use fixed messages and numeric codes: `Update check started (startup|scheduled|retry|manual)`, `Update available` (code = `major*10000 + minor*100 + patch`, so 0.1.2 is 102), `No update available` (code = HTTP status), `Newer release is not verifiable yet`, and `Update check failed: offline|rate limited|server error|refused|invalid metadata` (code = HTTP status).

## Release contract

A release is offered only if all hold: stable tag `vMAJOR.MINOR.PATCH`, not a draft or prerelease, newer than the running version, `html_url` equal to the tag page, and assets named exactly `Muninn-<version>-setup.exe` / `Muninn-<version>-win-x64.zip` that are `uploaded`, with a numeric id, an API URL under `/releases/assets/<id>`, a `browser_download_url` under `releases/download/<tag>/`, a size, and a `sha256:` digest. The newest qualifying release wins, so every older version updates directly to it; there are no intermediate versions. The setup must carry the file description `Muninn setup (in-place update v1)` and a file version equal to the release. The app and the worker verify length and SHA-256 before Setup starts.

## Direct-upgrade matrix

| From | To | Detection | Install handoff (worker run) | Evidence |
| --- | --- | --- | --- | --- |
| 0.0.1 | 0.1.2 | direct (`Pick` returns 0.1.2) | worker embedded in 0.0.1 | unit test, identity-renamed e2e |
| 0.1.0 | 0.1.2 | direct | worker identical to 0.0.1's (same source) | unit test, source identity |
| 0.1.1 (`0.1.1+2227d03…`) | 0.1.2 | direct | worker embedded in 0.1.1 | unit test, identity-renamed e2e |
| 0.1.2 or newer | | none | | unit test |

User data lives outside the install folder (settings, library database, clips and custom clip folders) and is never in the setup's inventory, so Setup does not touch it. An install folder that contains files outside the installer inventory is refused ("Use the manual setup") before anything changes.

## Interrupted installations

On Windows 10 and on systems where the optional launcher cannot load, Setup installs only the standard files and their matching inventory. The Windows 11 launcher and helper files have a separate inventory. Certificate trust still requires explicit approval.

The original 0.5.2 installer listed optional files even when it skipped them. An older worker could reject that installation, restore its backup, then refuse to launch because the upgrade had added files. Repeating rollback cannot resolve that combination. Leave the backup and pending marker intact.

With the corrected installer, close Muninn and run Setup manually in the original folder from the same Windows account. Setup uses the worker bundled with the new installer to check the interrupted transaction, version, registration and inventory before allowing startup. It keeps the backup. A changed obsolete file, unexpected file or invalid installation stops verification.

For a pending update specifically targeting 0.5.2, the standalone support build in `installer/Repair052.iss` wraps the pinned GitHub installer. It reruns Setup, corrects the five omitted entries only on a standard installation with no add-on files and performs the same checks. It does not run scripts from the interrupted update folder.

## Constraints

- Installed copies update with the worker embedded in their own build. A fix to the worker or the schedule reaches a user only after they run a build that contains it.
- Builds 0.0.1 to 0.1.2 use the previous schedule (20 s, then every 24 h) and drop a known update when a check fails.
- Copies installed by the very first 0.0.1 installer, then reinstalled with the OTA-enabled 0.0.1, may hold leftover files that 0.0.1's worker refuses. Use the manual setup once.
- The setup and portable packages are not code-signed.
- Unauthenticated GitHub API limit is 60 requests per hour per IP address; conditional requests answered 304 are free.

## Interface for the UI

`Updater` (internal): `Available` (`ReleaseInfo`: `Version`, `Tag`, `PageUrl`, `Setup`, `Portable`), `Changed` (any thread), `IsChecking`, `LastChecked` (local time of the last attempt), `LastSuccessUtc`, `LastError`, `LastFailure`, `AvailableIsCached`, `FirstSeenUtc` (first detection of the offered version, persisted; use it for a notice's expiry), `CheckAsync(UpdateTrigger = Manual)`, `CanDownloadPersonal(release)` and `DownloadPersonalAsync(...)`. `Available` is populated from the cache at startup, before the first network check.
