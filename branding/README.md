# Muninn branding

Never lose a memory.

Approved direction: calm watchful raven integrated with a circular replay motif. Keep geometric, friendly, legible in monochrome and recognizable at 16 px. No generated bitmap artwork is used as a master.

## Sources
- `svg/raven-replay.svg`: original approved master paths; `raven-replay-alt.svg` is an alternate.
- `svg/wordmark-dark.svg`: original Inter Display ExtraBold outlined lockup, preserved unchanged.
- `svg/wordmark-jakarta-dark.svg`: Plus Jakarta Sans ExtraBold candidate, outlined from actual font data; regular tagline and tightened tracking. Prefer this candidate for final review, retain Inter alternative.
- `svg/typography-comparison.svg`: compare both lockups.
- `svg/preview.svg`: original concept board; `states-preview.svg`: current state variants and small-size previews.
- `svg/app.svg`, `app-dark.svg`, `app-light.svg`, `mark-black.svg`, `mark-white.svg`: icon and monochrome masters.
- `svg/app-ready.svg`, `app-recording.svg`: original green/red concept indicators; illustrative only, not the recorder's existing state machine.
- `svg/state-*.svg`: static app icon with approved upper-right dot placement. `svg/overlay-*.svg`: standalone status overlay for runtime placement. All are vector paths and shapes.
- `raster/`: regenerated transparent PNGs and multi-resolution ICOs (16, 20, 24, 32, 40, 48, 64, 128, 256 px). No font binaries.

## Palette
| Role | Hex |
| --- | --- |
| Raven violet | #9B72F5 |
| Icon purple | #7951D0 |
| Obsidian | #171420 |
| Moonlight | #F8F7FC |

Purple is brand identity, not a restriction on existing theme customization.

## Status mapping
Verified from QuickClip `src/QuickClip/Shell/RecordingStatusIcon.cs` at d3afc97:
| State | Existing color |
| --- | --- |
| Off | No overlay |
| Standby (enabled, waiting) | #FAC246 |
| Game recording | #EF4855 |
| Desktop recording | #43A9FF |
| Companion / Discord recording | #8773FF |

Keep runtime theme brush semantics, tooltip/state accessibility and existing tray lifecycle. Existing runtime tray uses lower-right badge and taskbar uses independent overlay; static concept variants reserve upper-right space. Decide placement during Windows integration; do not double-overlay an already badged asset. `overlay-off` is transparent for preview; actual runtime returns null. Green-ready concept #46CF99 is not a new runtime state unless explicitly approved. Original concept recording red #FF5368 differs from verified game state red.

## Regeneration
Run `generate-variants.py <PlusJakartaSans-variable.ttf> <source-blob-sha>` with fontTools, then `powershell.exe -STA -File branding/render-icons.ps1` and `python branding/pack-icons.py` with Pillow. Renderer uses WPF and the limited icon SVG vocabulary. Original SVG files stay unchanged; raster exports are regenerated, not byte-identical to the original concept ZIP. ICO frame sizes and nonempty alpha verified. Actual application integration, DPI/taskbar/tray visual testing and accessibility acceptance remain pending.

Font provenance: [Inter](https://rsms.me/inter/) and [Plus Jakarta Sans by Tokotype](https://github.com/tokotype/PlusJakartaSans), SIL OFL 1.1. Exact candidate font input hash and source blob recorded in `font-source.json`. Only outlined wordmark artwork is committed; no font binaries included. Verify required notices before distributing bundled fonts. Preserve upstream code attribution and licensing separately when source migrates.
