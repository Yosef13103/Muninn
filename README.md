<div align="center">

<img src="src/QuickClip/Assets/Brand/app-64.png" alt="" width="64" height="64">

# Muninn

**Never lose a memory.**

Save the last few moments of a game, find the clip in your library, and cut it down to the part worth sharing.

[Download the installer](https://github.com/Yosef13103/Muninn/releases/download/v0.0.1/Muninn-0.0.1-setup.exe) | [Portable ZIP](https://github.com/Yosef13103/Muninn/releases/download/v0.0.1/Muninn-0.0.1-win-x64.zip) | [0.0.1 release notes](https://github.com/Yosef13103/Muninn/releases/tag/v0.0.1)

</div>

## Get Muninn for Windows

Version **0.0.1** requires **64-bit Windows 10 22H2 (build 19045) or newer**. Both downloads contain the same app.

| Choose | How to start |
| --- | --- |
| [Installer](https://github.com/Yosef13103/Muninn/releases/download/v0.0.1/Muninn-0.0.1-setup.exe) | Run the setup file to install Muninn for your Windows account. The installer is unsigned. |
| [Portable ZIP](https://github.com/Yosef13103/Muninn/releases/download/v0.0.1/Muninn-0.0.1-win-x64.zip) | Extract everything to a writable folder. Run `Launch-Muninn-Portable.cmd` to keep settings, cache and recordings alongside the app. |

Keep the portable folder if you want to keep your clips. Before replacing or deleting it, back up your recordings and settings. See the [release notes](docs/releases/v0.0.1.md) for checksums and test coverage.

**Coming from QuickClip Personal?** Keep your existing installation and data. Version 0.0.1 installs separately. Automatic transfer is still in development.

## Save your first replay

1. In **Guided Setup**, choose a clip folder, recording quality and audio sources. Review which games and displays Muninn may capture.
2. Enable **Instant Replay** and start an allowed game. Check the capture status before the moment you want to save.
3. After it happens, press **Alt+F10**. That's the default on a new profile. If you've changed it, use your configured save shortcut.
4. Open **Gallery**, play the clip and check the sound. Trim the lead-in, adjust the mix and export a copy.

## From a long session to a short clip

- **Find the moment.** Browse by game or date, search the library, or keep a collection of favorites. Use tags to group clips across sessions.
- **Frame the action.** Trim the timeline and add bookmarks. For letterboxed footage, open **Crop > Auto crop** in Quick Edit or Advanced. Check a later scene before exporting, especially if the game switches aspect ratios.
- **Balance the sound.** Adjust the recorded game, chat and microphone tracks independently when available. Export mixes the selected audio into one track.
- **Fit a sharing limit.** Choose an export size target and follow the job's progress. Sharing does not automatically upload your recordings.

## What gets recorded?

Recording is opt-in. Automatic game capture tries OBS Game Capture first for authorized games. With fallback allowed, Windows 11 can try the game window. Windows 10 skips that automatic window step. Explicit window capture on Windows 10 shows the system capture border.

**Display capture can include anything visible on the permitted screen**, including notifications and other windows. Grant access only to the displays you want recorded. Check your audio routing too. A game audio track can include other apps using the same device.

[Privacy](PRIVACY.md) | [Report a security issue](SECURITY.md)

## Building and contributing

Muninn is a Windows desktop application built with C# and .NET 10 WPF, native C++, FFmpeg, libmpv and SQLite. You'll see `QuickClip` in the solution and source paths because Muninn grew out of QuickClip Personal.

Start with the [Windows build guide](BUILD.md) and [contribution guide](CONTRIBUTING.md). For a capture bug, include your Muninn version, Windows build, GPU, capture method and steps to reproduce. Keep private footage and raw diagnostic logs out of reports.

## License

[GPL-3.0](LICENSE) | [Third-party notices and credits](THIRD-PARTY-NOTICES.md)
