# Save your first clip

1. Select **Set up Muninn**. You can keep the suggested shortcut and clips folder.
2. Open a supported game and wait for **Ready**.
3. Press your clip shortcut, **Alt+F10** by default, and wait for the saved notification.
4. Select **Open clip folder** on the setup screen or find the clip in **Clips**.

## Troubleshooting

### The save shortcut did nothing

Check the recording indicator inside Muninn. Standby means replay is enabled but no eligible source is recording yet. Open the game, check the executable selected in Sources and review exclusions. A launcher and the actual game may be different programs. Check your shortcut if you changed the default **Alt+F10**.

In 0.0.1 a pinned taskbar icon may stay unchanged. Use the in-app indicator to confirm capture.

### My clip contains other windows

Check the capture method and allowed fallbacks. Display capture records the visible screen, including windows over the game. Disable display fallback for a game if you only want its own image. Capture may stop if the game cannot be captured directly.

### Chat and game sounds are on the same track

Setup starts with video only. To add sound, choose playback or microphone devices in Settings > Audio. If chat and game sound share a device, they can appear on the same track. Make a short test clip. In the editor, mute one track and play the other. Changing device settings cannot separate audio already recorded together.

### The clip is too large to send

Trim unused time first. Choose an export size under the receiving service's limit. A shorter clip leaves more room for image quality at the same file size. Check the exported file before sending.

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
