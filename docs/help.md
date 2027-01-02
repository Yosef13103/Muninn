# Save your first clip

1. On the first launch, select **Set up Muninn**. Your clip shortcut and save folder are already filled in. Change either if you want.
2. Open a supported game. Muninn keeps the most recent gameplay ready to save.
3. When Muninn says **Ready**, press the clip shortcut shown in the guide after something happens. Wait for the saved notification.
4. Select **Open clip folder** to see the video file, or **View clips** to see it in Muninn.

Optional Discord window capture is off unless you turn it on. Microphone and playback devices are separate choices in **More settings**.

When you enable Discord capture, Muninn normally records hidden copies of your selected Discord windows and combines the main window and selected pop-outs into one clip. This usually keeps the Windows capture outline off the original Discord windows. Turn off **Mirror Discord windows** in **Discord clips** to capture the original windows directly.

## Add your own music or sound

In the editor, choose **+** beside **Audio Tracks**. Drag either edge to trim and the middle to move. Press **S** or the scissors button to split at the playhead, and **Del** to remove a piece. The strip under the track shows the whole file: drag the highlighted window to choose which part plays.

## MP4 conversion

Muninn converts saved MKV clips to MP4 in the background. A replay converts once no later save can combine with it, without waiting for the session to end. If the clip is open when conversion starts, Muninn keeps your edits and closes it until the conversion finishes. The rest of the app stays usable.

## Use a clip while it transfers

When Muninn saves a replay to an SSD first, open **Clips** and choose **Watch** or **Edit** on the transfer card. You can export or prepare a share while the clip moves to your library drive. Keep working in the same editor. Your draft follows the clip.

The transfer card disappears when the clip reaches the library. If a transfer is interrupted, leave the SSD and library drive connected so Muninn can verify and resume the copy.

## Compress new clips when idle

In **Settings → Library**, turn on **Compress new clips when idle**. Muninn queues new replay clips as it finishes converting them to MP4. It leaves your existing library alone. Work starts after five minutes without input while plugged in, with recording stopped and no competing media jobs. Using the PC interrupts the job. Muninn can try again later.

Compression re-encodes the picture, which can lose detail, and copies the audio. Muninn checks frame timing, picture similarity and decoded audio before accepting a file at least 20% smaller. It considers SDR H.264 and HEVC clips from 20 MiB up to 20 minutes. It skips edited, overlapping and combined clips.

**Disk usage increases while Muninn keeps both versions.** Use **Jobs → Retained originals** to undo compression. After reviewing the results, choose **Remove kept originals** in Library settings to free space. Removing an original permanently gives up Undo for that clip.

## Estimate a clip's size

In Settings, the recorded area example shows the estimated total MB for your selected replay length. Mbps is the video rate per second. The size includes planned audio at the target bitrate. More motion, a different encoder or a per-game override can change the result.

## Group app audio

On Windows build 20348 or later, open **Settings → Audio** and choose **App audio**. **Record every app** is on, which includes new apps and background apps unless you untick them. Turn it off and use **List running apps** if you only want specific apps. Microphone capture is a separate choice.

1. New apps start in **Game**. Drag Chrome and Spotify to **Media** and Discord to **Chat**, or open each app's menu. Use **Aux** for another group. Empty optional groups add no tracks.
2. Choose **Own track** to edit an app separately later. Up to three apps can have their own tracks. Choose **Don't record** to exclude an app. Search or show background apps to find hidden helpers.
3. Set app and group levels. A 75% app in an 80% group records at 60%. Levels apply to new audio on existing tracks. They do not change Windows playback. Once apps share a track, the editor can adjust only their combined sound.
4. Changes save automatically. Removing an input silences it immediately. Compatible changes keep the current replay. **Save any replay you want to keep before switching track layouts.** If the new tracks do not fit, Muninn restarts replay automatically after any clip saves and manual recordings finish. Some or all inputs may be silent while waiting.

On older Windows builds, choose **Simple** for all playback or **Exact endpoints** for selected devices. If a saved profile requires unsupported app audio, Muninn pauses capture until you choose an available route. Click the title bar warning to read the full reason and open Audio settings.

The board lists running apps when opened or refreshed. The recorder checks for new playback sessions separately every one to two seconds, so it can miss the start of a new sound. Rules follow the executable name across updates, including unrelated apps with the same executable name. A renamed executable starts in Game.

Windows captures process trees. Muninn skips conflicting parent sessions when it detects a separately routed child. A newly launched child may still be audible through its parent before detection. Some protected sessions and Windows system sounds may be missing. Do not rely on Off to keep sensitive audio private.

## Export without black bars

Open **Quick Edit**, select a Part, open its crop menu and choose **Auto-fit for export**. Muninn checks the selected range before cropping. Preview the result, then export a copy. Use Undo to remove the crop. In Advanced, the same action lives under **Auto Frame**.

Player Auto-fit adjusts the view while you watch. To include that framing in an export, apply the editor action to each Part you want to crop. **Keep overlays visible** protects details such as chat in the bars and can limit how far Muninn zooms.

## Organize a library

- **Game folders** give selected clips a destination. Use **New folder** to create another folder. Choose **Where new clips go** separately to change future saves.
- **Tags** let a clip appear in several searches. Select clips, choose a tag and check the count on the Add or Remove button. A tag never grants recording permission.
- **Montage projects** let you assemble clips in a chosen order. Create or open a project, add clips, arrange them and preview any music before exporting.

## Try display recording in Labs

Turn on recording and approve the displays in **Capture & displays**. Open **Settings → Labs** and check one or two screens. Use **Show allowed displays** to refresh the list. Everything visible on the selected screens can appear in the recording. Desktop replay can stay off.

Choose a single canvas or separate files. Pointer mode gives you three seconds to move to a checked display. It locks onto that display for the recording. Click **Start recording**, keep Labs open and click **Stop recording** when finished.

This experimental recorder targets 30 fps, video only, on unrotated SDR displays. It can use significant CPU and memory. Look in **Recordings** under your clips folder for MKV files. A display or permission change can interrupt recording. Files ending in `.part` are unfinished.

## Record the primary display

When Muninn is waiting for a source, **Record** starts a recording of the entire primary display using your configured audio. Allow that display in **Capture & displays** first. **Stop** ends the temporary capture. Your desktop replay setting stays unchanged. During a ready game or window session, **Record** uses that session instead.

## Clip by voice in Labs

In **Settings → Labs → Clip with voice**, select **Download models (4.2 MB)**. Muninn verifies all three files and keeps them locally across restarts. This does not activate your microphone. For offline setup, use **Choose model folder** each session with `melspectrogram.onnx`, `embedding_model.onnx` and `silero_vad.onnx` from [openWakeWord v0.5.1](https://github.com/dscripka/openWakeWord/releases/tag/v0.5.1).

Choose a microphone for recording, give the separate voice permission, and repeat a short phrase three times. Test it before arming. Testing never saves clips. Once armed, a match requests a clip through the usual replay checks.

Muninn stores a local phrase template. Stop listening to disarm, or forget the phrase to remove the template. You must arm voice clipping again after restarting Muninn.

## Optional Hrimthur add-on for Windows 11

Hrimthur lets the installed copy of Muninn ask Windows to hide the capture border for Window only (WGC). Leave it unchecked to use Automatic capture with OBS and Desktop Duplication. The portable edition cannot install Hrimthur.

1. Download Setup from [Muninn releases](https://github.com/Yosef13103/Muninn/releases) and verify its SHA-256. Choose **Hrimthur** during setup or **Install Hrimthur** in **Settings > Capture & displays**.
2. Review the trust prompt. Administrator approval adds a self-signed certificate to **Trusted People** for every user on this PC. Windows can trust other code signed with that key. The add-on registers for your account and sets up a sign-in check for removal if you delete Muninn. Decline if you are unsure.
3. After Muninn restarts, open **Capture & displays** and request Windows permission separately. Installing the add-on alone does not hide the border.

To undo this, use **Uninstall Hrimthur** from the same Windows account. Approve removal of its certificate and registration. Uninstalling Muninn also requests cleanup. If you delete Muninn manually, the sign-in check requests cleanup at your next sign-in.

## Choose when to update

In **Settings → General → Updates**, leave **Check automatically** on to hear about new stable releases. Turn it off to stop automatic downloads and installs too. **Check for updates** still works.

Enable **Download automatically** to prepare the package in the background. If Muninn has the matching previous package and a smaller patch is available, it rebuilds and verifies the new package locally. Otherwise it downloads the full package.

While an update installs, a small window shows its progress. If it does not finish, your current version stays and you can choose **Try again**, **Open Muninn** or **Show log**. Updates applied when you quit from the tray stay hidden unless they fail.

Enable **Install when I quit** to apply a verified update after your saves finish. Closing to the tray keeps Muninn running. Choose **Quit** from the tray to exit. The next launch uses the new version. If the download is unfinished, installation waits for a later quit.

## Troubleshooting

### The save shortcut did nothing

Check the recording indicator inside Muninn. Standby means replay is enabled but no eligible source is recording yet. Open the game, check the executable selected in Sources and review exclusions. A launcher and the actual game may be different programs. Check your shortcut if you changed the default **Alt+F10**.


### My clip contains other windows

Check the capture method and allowed fallbacks. Display capture records the visible screen, including windows over the game. Disable display fallback for a game if you only want its own image. Capture may stop if the game cannot be captured directly.

### Chat and game sounds are on the same track

Setup starts with video only. To add sound, choose playback or microphone devices in Settings > Audio. If chat and game sound share a device, they can appear on the same track. Make a short test clip. In the editor, mute one track and play the other. Changing device settings cannot separate audio already recorded together.

### The clip is too large to send

Trim unused time first. Choose an export size under the receiving service's limit. A shorter clip leaves more room for image quality at the same file size. Check the exported file before sending.

### Troubleshoot a missed game or Discord clip

To collect history at each launch, check **Start a diagnostic session when Muninn opens** in Settings. This setting is off by default and applies only to the current profile. Automatic sessions use a 64 MiB payload budget with resource sampling off. Clear the checkbox to disable future automatic sessions. Choose **Stop sampling** to end the current one. History stays in memory until exit unless you export it.

1. In Settings, find **Start diagnostic session**. Leave **Include CPU, GPU, memory and I/O samples** unchecked for ordinary capture troubleshooting. Check it before starting if you are investigating stutter or high resource use. These extra counters take time to initialize.
2. Start the diagnostic session, reproduce the problem, then choose **Stop sampling**. Starting diagnostics does not start recording or change display permissions. You can close Settings during the test.
3. Use **Export full bundle** before exiting Muninn or starting a new session. The history is local, bounded and stored in memory. Keep the exported ZIP private.

The recording history shows frame drops between comparable samples, whether a recent picture was available, and the last Discord window eligibility decision. A minimized game may hold its last picture. A fresh replay marker can also refer to an unchanged image. Check OBS picture changes alongside the marker when available.

For missing audio, look for muted inputs, a pending track layout, and packet activity on the mapped game, chat and microphone lanes. A quiet input can stop sending packets. Some routes do not expose individual meters. Neither packet counts nor Discord window eligibility can establish that a particular voice made it into a clip.

## Where are my files?

| Installed edition | Default location |
| --- | --- |
| Program | `%LOCALAPPDATA%\Programs\Muninn` |
| Settings | `%APPDATA%\Muninn` |
| Library and cache | `%LOCALAPPDATA%\Muninn` |
| Recordings | The Muninn folder under Videos, unless you chose another location |

The portable launcher uses the adjacent **Data** directory. If your library looks empty after double-clicking the executable, close the app and open **Launch-Muninn-Portable.cmd**. Check the configured recording folders before moving or deleting anything.

## How do I create a desktop shortcut?

In 0.0.1, find Muninn in Start, right-click and choose **More > Open file location**. Right-click the shortcut and select **Send to > Desktop (create shortcut)**. On Windows 11 you may need **Show more options**.

[Release notes](releases/v0.0.1.md) | [Report a problem](https://github.com/Yosef13103/Muninn/issues/new)
