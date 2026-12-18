<div align="center">

<img src="docs/assets/muninn.png" width="112" height="112" alt="Muninn raven">

# Muninn

**Clip the play. Keep the aftermath.**

An open-source game recorder, replay library and clip editor for Windows. Press <kbd>Alt</kbd> + <kbd>F10</kbd> to save what just happened. Combine overlapping saves, cut your own replays and remix the audio right on your PC.

[![Release](https://img.shields.io/github/v/release/Yosef13103/Muninn?color=8868dc&label=download)](https://github.com/Yosef13103/Muninn/releases/latest)
![Windows 10 22H2 and 11 x64](https://img.shields.io/badge/Windows-10%2022H2%20%7C%2011%20x64-247cc9)
[![License](https://img.shields.io/badge/license-GPL--3.0-526073)](LICENSE)
[![Support Muninn on Ko-fi](https://img.shields.io/badge/Ko--fi-Support-8868dc?logo=ko-fi&logoColor=white)](https://ko-fi.com/yosef13103)

**[Download installer](https://github.com/Yosef13103/Muninn/releases/download/v0.1.0/Muninn-0.1.0-setup.exe)** &nbsp; / &nbsp; **[Portable ZIP](https://github.com/Yosef13103/Muninn/releases/download/v0.1.0/Muninn-0.1.0-win-x64.zip)** &nbsp; / &nbsp; [Release notes](https://github.com/Yosef13103/Muninn/releases/tag/v0.1.0) &nbsp; / &nbsp; [Code signing policy](#code-signing-policy)

[Features](#features) &nbsp; / &nbsp; [Installation](#installation) &nbsp; / &nbsp; [First replay](#save-your-first-replay) &nbsp; / &nbsp; [Compatibility](#compatibility) &nbsp; / &nbsp; [Under the hood](#make-muninn-yours) &nbsp; / &nbsp; [Why Muninn?](#why-muninn)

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

With **Parts**, you can turn a single clip into a little highlight reel. Keep the push, rewind two seconds to let everyone appreciate the grenade bouncing off the doorframe, then jump straight to the dead silence after "Who threw that?"

![One 30-second recording, edited into a 19-second cut with an intentional replay and a different crop.](docs/assets/parts.svg)

Add up to **10 color-coded Parts** in Quick Edit or Advanced. Set the edges with <kbd>I</kbd> and <kbd>O</kbd>, snap them together or type exact times. Move the punchline to the front. Give each Part its own crop or copy one across the edit.

**Export one cut in the order you chose, or save every Part as a separate file.** Overlap here is intentional. You get the replay, sound and all.

## Ultrawide players, you can stop cropping by hand.

A 2560 &times; 1440 game centered on a 3440 &times; 1440 recording leaves **440 pixels of black on each side**. Nobody needs those in the group chat.

![Automatic crop removes the 440-pixel side bars from a 3440 by 1440 recording, keeping the 2560 by 1440 image.](docs/assets/ultrawide.svg)

- **Just watching?** Auto-fit hides the bars during playback. Toggle it with <kbd>Shift</kbd> + <kbd>C</kbd>.
- **Sending the clip?** Choose **Crop > Auto crop**. Muninn watches for stable black bars as the video plays. Check the result, adjust it or undo it. Enable **Auto crop new recordings** under **Settings > General > Opening clips** to do this every time.
- **Got a voice overlay in the margins?** Turn on **Preserve overlays during auto-fit and auto crop** to help keep it in frame.

Keep the full 21:9 view for the match, make a 16:9 highlight or frame a 9:16 cut around the action. Check the transition out of a cutscene before exporting if the bars disappear mid-clip.

## Give the clip its own soundtrack.

Sometimes the play deserves a soundtrack. Sometimes it deserves the most obnoxious sound effect you own.

Add up to **eight extra audio layers** on top of the original clip. Drop in a song, line up the beat with the shot, add a sound effect and control where each sound starts, stops and how loud it is. Trim and mix them right in the editor.

![An example audio timeline with a combined game and chat output, a separate microphone, added music and a sound effect. All feed the export mix.](docs/assets/audio.svg)

Muninn can also record multiple audio tracks from Windows audio devices, including a separate microphone. Some headsets expose individual Game and Chat playback devices, and virtual audio routing can provide separate outputs too. With those routes set up, you can adjust those tracks individually after recording.

**If game and voice chat use the same playback device, they are recorded together.** Independent per-app audio capture is something we want to add in a future version.

Play the full mix in a regular media player, or open the individual recorded tracks in Muninn. Export a new mix as a copy while keeping your original recording.

## Make it fit the group chat

Save your usual upload limits as presets, pick a one-off file size or keep the original quality. Queue the MP4 in **Media Jobs** and get back in the game. You choose where the file goes and who gets it.

## Features

| | What you can do |
| --- | --- |
| **Sources** | Discover installed games, add an executable manually, exclude titles and choose a capture method per game. |
| **Replay** | Set duration, resolution, frame rate and bitrate. Use hardware encoding on supported systems. Start a manual desktop session on a display you allow. |
| **Audio** | Record selected playback and microphone devices as tracks, check mic levels, and layer up to eight extra sounds in the editor. |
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

| [Installer](https://github.com/Yosef13103/Muninn/releases/download/v0.1.0/Muninn-0.1.0-setup.exe) | [Portable ZIP](https://github.com/Yosef13103/Muninn/releases/download/v0.1.0/Muninn-0.1.0-win-x64.zip) |
| --- | --- |
| Run setup for your Windows account. Launch **Muninn** from Start. | Extract the entire ZIP to a writable folder. Run **Launch-Muninn-Portable.cmd**. |
| Installs to `%LOCALAPPDATA%\Programs\Muninn` by default. | Settings, cache and default recordings live under `Data` beside the app. Back it up before replacing the folder. |

Installed copies can check for and install updates in **Settings → General → Updates**. Portable copies are updated manually.

### Code signing policy

**Muninn 0.1.0 is unsigned.** We are applying to the [SignPath Foundation](https://signpath.org/apply) for free code signing through [SignPath.io](https://signpath.io/). The current installer and portable Muninn executable have no digital signature.

Download Muninn from [official GitHub Releases](https://github.com/Yosef13103/Muninn/releases). Compare your download with the [published SHA-256 hashes](docs/releases/v0.1.0.md). A matching hash verifies the file against the published download. It does not establish the publisher’s identity.

The repository owner, [Yosef13103](https://github.com/Yosef13103), maintains the project and reviews contributions. Under the proposed signing process, the owner would manually approve each signing request for an official build from reviewed source. Any future signed release will identify the signed files and signer in its release notes.

Read the [privacy policy](PRIVACY.md) for details on local data, sharing and update checks.

### Moving from QuickClip

Already using the previous recorder? Its [final 1.3.3 update](https://github.com/Yosef13103/QuickClip/releases/tag/personal-v1.3.3) automatically installs and opens Muninn, transfers settings and the library, and removes the old application once Muninn starts successfully. Existing videos and shared exports stay in place. A recovery copy of the original profile is preserved.

## Save your first replay

1. Choose your clip folder, recording quality, audio devices and display permissions in Settings. **Guided Setup** is optional.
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

Audio follows the selected devices. Apps sharing one output can end up on the same track. Hardware encoding depends on your GPU and driver. Windows 11 behavior still needs independent verification for 0.1.0.

## Make Muninn yours

Ever wanted to see what happens between pressing Save and getting a video file? Or build the exact recorder you've always wanted? The whole thing is here, from the native capture engine down to the timeline controls. Fork it, explore it, make something ridiculous with it.

![Muninn's high-level architecture. Native capture, C# recording and library logic, and WPF, libmpv and FFmpeg playback and editing.](docs/assets/under-the-hood.svg)

| Interested in... | Start here |
| --- | --- |
| Capturing games, GPU frames, audio and replays | [Native capture (C++)](src/Muninn.Capture) &middot; [OBS host](src/Muninn.ObsHost) |
| Recording rules, game detection and audio routing | [Recording (C#)](src/Muninn/Recording) |
| Automatic cropping, Parts, sound layers and export | [Media](src/Muninn/Media) &middot; [Playback](src/Muninn/Mpv) |
| The gallery, clip metadata and local storage | [Gallery](src/Muninn/Gallery) &middot; [Library](src/Muninn/Library) |
| UI, themes and interaction | [Native UI (WPF)](src/Muninn/NativeUi) &middot; [Themes](src/Muninn/Themes) |
| Reproducing bugs and adding regression coverage | [Tests](tests) |

Want to help shape what comes next? Per-app audio capture is on the wishlist. Imagine recording game audio and voice chat independently even with a single headset output. That is a future goal, and contributions and ideas are welcome.

**[Fork Muninn](https://github.com/Yosef13103/Muninn/fork)** &nbsp; / &nbsp; [Open an issue](https://github.com/Yosef13103/Muninn/issues/new) &nbsp; / &nbsp; [Contribution guide](CONTRIBUTING.md)

### Build from source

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

## Why Muninn?

In Norse mythology, Odin sent two ravens out into the world every day. Huginn, meaning thought, and [Muninn, meaning memory](https://myndir.uvic.ca/Nks1867-094r.html). They returned to tell him what they had seen.

That's the idea behind the little raven on your taskbar. You go out, play, laugh with your friends and do something you'll probably never pull off again. Muninn remembers it for you.

**Some moments are worth keeping.**

## Credits and license

Muninn is free and open source under the [GNU General Public License v3.0](LICENSE).

Thanks to [OBS Studio](https://obsproject.com/) for game capture, [FFmpeg](https://ffmpeg.org/) for media processing, [mpv](https://mpv.io/) for playback, [SQLite](https://sqlite.org/) for library storage and [Inno Setup](https://jrsoftware.org/isinfo.php) for Windows installation.

[Third-party licenses and attribution](THIRD-PARTY-NOTICES.md) &nbsp; / &nbsp; [Store artwork and trademarks](licenses/store-logo-notices.md)
