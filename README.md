<div align="center">

<img src="docs/assets/muninn.png" width="112" height="112" alt="Muninn raven">

# Muninn

**Clip the play. Keep the aftermath.**

Press <kbd>Alt</kbd> + <kbd>F10</kbd> to save what just happened. Combine overlapping saves, cut your own replays and remix the audio right on your PC. Free and open source for Windows.

[![Release](https://img.shields.io/github/v/release/Yosef13103/Muninn?color=8868dc&label=download)](https://github.com/Yosef13103/Muninn/releases/latest)
![Windows 10 22H2 and 11 x64](https://img.shields.io/badge/Windows-10%2022H2%20%7C%2011%20x64-247cc9)
[![License](https://img.shields.io/badge/license-GPL--3.0-526073)](LICENSE)

**[Download installer](https://github.com/Yosef13103/Muninn/releases/download/v0.0.1/Muninn-0.0.1-setup.exe)** &nbsp; / &nbsp; **[Portable ZIP](https://github.com/Yosef13103/Muninn/releases/download/v0.0.1/Muninn-0.0.1-win-x64.zip)** &nbsp; / &nbsp; [Release notes](https://github.com/Yosef13103/Muninn/releases/tag/v0.0.1)

[Features](#features) &nbsp; / &nbsp; [Installation](#installation) &nbsp; / &nbsp; [First replay](#save-your-first-replay) &nbsp; / &nbsp; [Compatibility](#compatibility) &nbsp; / &nbsp; [Build](#build-from-source)

</div>

## You clipped the kill. Then you got the ace.

**Hit Save again.** Even if you hit it ten seconds ago.

Say your replay is set to 30 seconds. You save the opening pick, win the round ten seconds later and save again. Play those clips back to back and everyone has to watch the same 20 seconds twice.

Muninn can turn both saves into **one continuous 40-second replay**. The opening pick, the clutch, the absolute chaos in voice chat. All in order. No hunting for the exact frame where the clips line up.

![Two 30-second saves share 20 seconds. Muninn keeps that stretch once for a 40-second replay.](docs/assets/replay.svg)

After the session, open **Gallery > Combine overlapping clips**. Muninn checks that both saves really share the same footage from the same recording buffer. Preview the overlap, name the clip and combine. Your tags, favorites and bookmarks come along. Keep the originals to preserve their edits and undo the combination later.

Prefer a prompt? Set **Saved clips > Overlapping saves** to **After session**. Saves stay separate by default.

## Now play that bit twice.

Your friend swears he flashed the enemy. The footage suggests otherwise.

With **Parts**, you can tell the whole story from one recording.

| Part | What goes in the edit | Framing |
| :---: | --- | --- |
| **01** | The push, right up to the instant your entire team goes blind. | Full frame |
| **02** | The same two seconds again. Watch the grenade bounce off the doorframe. | Tight crop on the door |
| **03** | Skip straight to the dead silence after "Who threw that?" | Back to full frame |

Add up to **10 color-coded Parts** in Quick Edit or Advanced. Set the edges with <kbd>I</kbd> and <kbd>O</kbd>, snap them together or type exact times. Move the punchline to the front. Give each Part its own crop or copy one across the edit.

**Export one cut in the order you chose, or save every Part as a separate file.** Overlap here is intentional. You get the replay, sound and all.

## Ultrawide players, you can stop cropping by hand.

A 2560 &times; 1440 game centered on a 3440 &times; 1440 recording leaves **440 pixels of black on each side**. Nobody needs those in the group chat.

- **Just watching?** Auto-fit hides the bars during playback. Toggle it with <kbd>Shift</kbd> + <kbd>C</kbd>.
- **Sending the clip?** Choose **Crop > Auto crop**. Muninn watches for stable black bars as the video plays. Check the result, adjust it or undo it. Enable **Auto crop new recordings** under **Settings > General > Opening clips** to do this every time.
- **Got a voice overlay in the margins?** Turn on **Preserve overlays during auto-fit and auto crop** to help keep it in frame.

Keep the full 21:9 view for the match, make a 16:9 highlight or frame a 9:16 cut around the action. Check the transition out of a cutscene before exporting if the bars disappear mid-clip.

## Your friend screamed over the footsteps. Solo the game audio.

Record game, chat and mic on separate devices and you can still change the mix **after the match**. Solo the game to settle the "there were no footsteps" argument. Mute your mic for the public cut. Keep everyone laughing in the version you send your friends.

A regular player gets the full mix. Muninn gives you the individual tracks. Layer in up to eight extra sounds, trim them, place them and adjust their volume. Export a mixed copy and keep the original tracks for the next edit.

## Make it fit the group chat

Save your usual upload limits as presets, pick a one-off file size or keep the original quality. Queue the MP4 in **Media Jobs** and get back in the game. You choose where the file goes and who gets it.

## Features

| | What you can do |
| --- | --- |
| **Sources** | Discover installed games, add an executable manually, exclude titles and choose a capture method per game. |
| **Replay** | Set duration, resolution, frame rate and bitrate. Use hardware encoding on supported systems. Start a manual desktop session on a display you allow. |
| **Audio** | Choose playback and microphone endpoints, check microphone levels and mix separate recorded tracks. |
| **Gallery** | Preview clips on hover, search by game, browse by date, tag favorites, organize collections and select multiple clips at once. |
| **Editing** | Mark in and out points, keep multiple ranges, step through frames, add bookmarks, crop and adjust levels. |
| **Sharing** | Save named size limits, choose a one-off target or keep original quality. Track exports in Media Jobs and cancel queued work. |
| **Storage** | Optional SSD staging can hold replays while they transfer to a slower recording drive. |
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

The 0.0.1 installer is unsigned. [Check the SHA-256 hashes and known issues](docs/releases/v0.0.1.md) before installing.

[Transfer your existing library](https://github.com/Yosef13103/QuickClip/releases/tag/personal-v1.3.3) through the previous recorder's 1.3.3 update. It creates a separate portable profile and keeps your media in place. Keep the original files.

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
