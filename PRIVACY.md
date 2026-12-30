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

## Optional clip compression

Idle compression is off by default. If enabled, Muninn stores a local queue of new clip paths, file identities and retry times. It checks idle time, power and full-screen status to decide when to process files locally. It does not record keystrokes or upload clips. Turning the option off clears pending work. Originals of compressed clips stay available for undo until you explicitly remove them.

## Updates and network requests

**Clip with voice** contacts GitHub for three openWakeWord model files only when you select **Download models**. Muninn verifies their sizes and SHA-256 hashes before installing them in the local profile. No audio or phrase data is sent. You can also select a local model folder.

Automatic update checks are on by default for installed copies using the standard Muninn profile. About 20 seconds after startup (or an hour after the last successful check, if Muninn was restarted sooner) and about every 3 hours while Muninn is running, the app asks GitHub for public release information. If GitHub cannot be reached, it retries after 2 minutes, then less often, up to a 6-hour delay. Muninn keeps GitHub's last answer in its local updates folder so it can show a known update while offline. Turn off **Check automatically** under **Settings → General → Updates** to disable automatic checking, downloads and installation. You can still choose **Check for updates**.

GitHub receives your IP address and a request that identifies Muninn and its version. Update checks do not send your recordings, library, settings or diagnostic logs. See the [GitHub General Privacy Statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement).

**Download automatically** and **Install when I quit** are separate opt-ins, both off by default. Downloads use GitHub release assets. Muninn may request a version-specific patch and reuse a cached package. It verifies the size and SHA-256 of the final installer against release information from GitHub, including after patching. A patch failure can require a full download. The local package cache can hold the running version and the next update. Opting into installation lets Muninn apply a verified update at normal quit without asking again. The portable launcher and isolated data profiles disable the built-in updater. Update those copies manually from [GitHub Releases](https://github.com/Yosef13103/Muninn/releases). Building from source also downloads dependencies.

## Sharing

Preparing a share creates a local video. Copying it to the clipboard makes the file available to other apps. Choosing a social destination opens that service in your browser so you can attach the video yourself. If you enter optional text or a link for X, Muninn includes it in the URL sent to X.

**Send to phone** makes selected files available over unencrypted HTTP on your local network while the transfer is active. Use a trusted network. Treat the transfer link and QR code as private. Anyone who can reach the transfer and has the link may download the selected files.
