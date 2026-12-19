# Privacy

Muninn records and edits media locally. Recording requires explicit enablement. Game discovery and library access grant no recording permission. Whole-display recording includes other visible windows, which can contain sensitive information. Check the selected source, display and audio inputs before recording.

## Local files

The Windows Personal build uses these defaults unless you choose other media folders or a separate profile.

| Data | Default location |
| --- | --- |
| Settings | `%APPDATA%\Muninn` |
| Local application data | `%LOCALAPPDATA%\Muninn` |
| Clips and prepared shares | `Muninn` and `Muninn Shared` under your Windows Videos folder |
| Temporary files | `Muninn` under the Windows temporary directory |

An absolute `MUNINN_DATA_DIR` selects a separate profile with `settings`, `local`, `clips`, `shared` and `temp` subfolders. If only the legacy `QUICKCLIP_PERSONAL_DATA_DIR` is set, Muninn uses its `Muninn` subfolder. Existing settings can still point to other media locations.

## Diagnostics

Recording diagnostics default to off. The source preview launcher enables development diagnostics unless you pass `-NoDevelopmentDiagnostics`. The development log directory is `diagnostics` under local application data for the active profile. Inspect logs for paths, device information and other personal details before sharing. Keep personal recordings and unredacted diagnostics out of public bug reports.

## Updates and network requests

Automatic update checks are on by default for installed copies using the standard Muninn profile. About 20 seconds after startup (or an hour after the last successful check, if Muninn was restarted sooner) and about every 3 hours while Muninn is running, the app asks GitHub for public release information. If GitHub cannot be reached, it retries after 2 minutes, then less often, never more than every 6 hours. Muninn keeps GitHub's last answer in its local updates folder so it can show a known update while offline and avoid repeating unchanged requests. Checking never downloads or installs an update; installing always needs your approval. To stop these checks, turn off **Check automatically** under **Settings → General → Updates**. You can still choose **Check for updates** there.

GitHub receives your IP address and a request that identifies Muninn and its version. Update checks do not send your recordings, library, settings or diagnostic logs. See the [GitHub General Privacy Statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement).

A check can notify you about a newer stable version. Choosing **Download and install** requests the installer from GitHub. Muninn checks its size and SHA-256 against the release information before running it. The portable launcher and isolated data profiles disable the built-in updater. Update those copies manually from [GitHub Releases](https://github.com/Yosef13103/Muninn/releases). Building from source also downloads dependencies.

## Sharing

Preparing a share creates a local video. Copying it to the clipboard makes the file available to other apps. Choosing a social destination opens that service in your browser so you can attach the video yourself. If you enter optional text or a link for X, Muninn includes it in the URL sent to X.

**Send to phone** makes selected files available over unencrypted HTTP on your local network while the transfer is active. Use a trusted network. Treat the transfer link and QR code as private. Anyone who can reach the transfer and has the link may download the selected files.
