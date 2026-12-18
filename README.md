<div align="center">

<img src="docs/assets/muninn.png" width="112" height="112" alt="Muninn raven">

# Muninn

**Never lose a memory.**

Instant replay, a searchable clip library and a multitrack video editor for Windows.

[![Release](https://img.shields.io/github/v/release/Yosef13103/Muninn?color=8868dc&label=download)](https://github.com/Yosef13103/Muninn/releases/latest)
![Windows 10 22H2 and 11 x64](https://img.shields.io/badge/Windows-10%2022H2%20%7C%2011%20x64-247cc9)
[![License](https://img.shields.io/badge/license-GPL--3.0-526073)](LICENSE)

**[Download installer](https://github.com/Yosef13103/Muninn/releases/download/v0.0.1/Muninn-0.0.1-setup.exe)** &nbsp; / &nbsp; **[Portable ZIP](https://github.com/Yosef13103/Muninn/releases/download/v0.0.1/Muninn-0.0.1-win-x64.zip)** &nbsp; / &nbsp; [Release notes](https://github.com/Yosef13103/Muninn/releases/tag/v0.0.1)

[Features](#features) &nbsp; / &nbsp; [Installation](#installation) &nbsp; / &nbsp; [First replay](#save-your-first-replay) &nbsp; / &nbsp; [Compatibility](#compatibility) &nbsp; / &nbsp; [Build](#build-from-source)

</div>

## Why Muninn?

You hit the shot. Your friend screams into the mic. The clip is three times too big to send.

With Muninn, press <kbd>Alt</kbd> + <kbd>F10</kbd> **after** the play. Open the replay, turn down chat without losing the game audio, trim the wait and export an MP4 that fits your upload limit. Your original recording stays available when you export a copy.

### Keep the moment you just missed

Instant Replay keeps a rolling buffer while an eligible source is active. Choose how far back to save and tune recording quality per game. You can also start a desktop session on a display you explicitly allow.

### Fix the mix after the match

Record game, chat and microphone on separate audio devices. A default mix lets regular players play the clip immediately. Muninn opens the individual tracks for editing, so you can mute a conversation or rescue a quiet microphone without doubling the mix. Export combines your adjustments into a single soundtrack.

### Go from ultrawide to a clean crop

Open **Crop > Auto crop** in Quick Edit or Advanced. Muninn looks for stable black bars during playback and suggests a frame you can adjust or undo. Check a later scene before exporting if a cutscene switches back to full-screen gameplay.

## Features

| | What you can do |
| --- | --- |
| **Sources** | Discover installed games, add an executable manually, exclude titles and choose a capture method per game. |
| **Replay** | Set duration, resolution, frame rate and bitrate. Use hardware encoding on supported systems, or switch to manual desktop recording. |
| **Audio** | Choose playback and microphone endpoints, check microphone levels and mix separate recorded tracks. |
| **Gallery** | Preview clips on hover, search by game, browse by date, tag favorites, organize collections and select multiple clips at once. |
| **Editing** | Mark in and out points, keep multiple ranges, step through frames, add bookmarks, crop and adjust levels. |
| **Sharing** | Save named size limits, choose a one-off target or keep original quality. Track exports in Media Jobs and cancel queued work. |
| **Feedback** | Customize shortcuts, recording indicators, notification sounds, themes and colors. |
| **Privacy** | Choose allowed displays and keep recordings on your own drives. Sharing creates a local file for you to send. |

<details>
<summary><strong>Game libraries and launchers</strong></summary>

Muninn includes discovery providers for Steam, Epic Games, GOG, Xbox, EA, Riot, Battle.net, Ubisoft, Rockstar, Heroic, Origin, Amazon Games and itch.io. Availability depends on how a game was installed. If a launcher starts a separate process, select the actual game executable.

</details>

## Installation

**Windows 10 22H2 (build 19045) or Windows 11, x64.** The downloads include the .NET runtime.

| [Installer](https://github.com/Yosef13103/Muninn/releases/download/v0.0.1/Muninn-0.0.1-setup.exe) | [Portable ZIP](https://github.com/Yosef13103/Muninn/releases/download/v0.0.1/Muninn-0.0.1-win-x64.zip) |
| --- | --- |
| Run setup for your Windows account. Launch **Muninn** from Start. | Extract the entire ZIP to a writable folder. Run **Launch-Muninn-Portable.cmd**. |
| Installs to `%LOCALAPPDATA%\Programs\Muninn` by default. | Settings, cache and default recordings live under `Data` beside the app. Back it up before replacing the folder. |

The 0.0.1 installer is unsigned. [Check the SHA-256 hashes and known issues](docs/releases/v0.0.1.md) before installing. Existing users of the previous recorder should keep their installation and data until the separate migration update is available.

## Save your first replay

1. In **Guided Setup**, choose a clip folder, recording quality and audio devices. Review display permissions.
2. Turn on **Instant Replay** and start an allowed game. Confirm the recording indicator is active.
3. Press <kbd>Alt</kbd> + <kbd>F10</kbd> or your custom save shortcut.
4. Open **Gallery**, play the clip and check the sound. Trim it and export a copy.

[Recording and troubleshooting guide](docs/help.md) &nbsp; / &nbsp; [Local data and privacy](PRIVACY.md)

## Compatibility

| Capture method | What to expect |
| --- | --- |
| **Automatic game capture** | Tries OBS Game Capture first for authorized games. Game support varies. When fallback is allowed, Windows 11 can try window capture. Windows 10 skips that automatic step. |
| **Window capture** | Captures the selected window. Windows 10 shows the system capture border when this method is selected explicitly. |
| **Display capture** | Requires permission for that display. Other windows, overlays and notifications visible there can appear in the clip. |

Audio follows the selected devices. Apps sharing one output can end up on the same track. Hardware encoding depends on your GPU and driver. Windows 11 behavior still needs independent verification for 0.0.1.

## Build from source

Use Windows x64, the .NET 10 SDK, Visual Studio C++ Build Tools and the Windows SDK. On Windows 10, install 7-Zip for dependency extraction.

```powershell
git clone https://github.com/Yosef13103/Muninn.git
cd Muninn
```

Follow the [SDK setup and dependency checks](BUILD.md) in the same PowerShell session. The build guide covers the full **Muninn.slnx** test run and the isolated development profile.

```powershell
.\scripts\dev.ps1 -BuildOnly
.\scripts\dev.ps1 -NoDevelopmentDiagnostics
```

[Report a bug](https://github.com/Yosef13103/Muninn/issues/new) &nbsp; / &nbsp; [Contribute](CONTRIBUTING.md) &nbsp; / &nbsp; [Security](SECURITY.md)

## Credits and license

Muninn is free and open source under the [GNU General Public License v3.0](LICENSE).

Thanks to [OBS Studio](https://obsproject.com/) for game capture, [FFmpeg](https://ffmpeg.org/) for media processing, [mpv](https://mpv.io/) for playback, [SQLite](https://sqlite.org/) for library storage and [Inno Setup](https://jrsoftware.org/isinfo.php) for Windows installation.

[Third-party licenses and attribution](THIRD-PARTY-NOTICES.md) &nbsp; / &nbsp; [Store artwork and trademarks](licenses/store-logo-notices.md)
