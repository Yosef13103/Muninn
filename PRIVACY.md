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

## Diagnostics and updates

Recording diagnostics default to off. The source preview launcher enables development diagnostics unless you pass `-NoDevelopmentDiagnostics`. The development log directory is `diagnostics` under local application data for the active profile. Inspect logs for paths, device information and other personal details before sharing. Keep personal recordings and unredacted diagnostics out of public bug reports.

Migration should preserve permissions and original media. Sharing prepares local files for you to send. The current Muninn Personal build disables the built-in release checker and downloader even when the saved update preference is on. Building from source downloads dependencies. Network behavior, diagnostics and storage locations require another check against the actual distribution before public release.
