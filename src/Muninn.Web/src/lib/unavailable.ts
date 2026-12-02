/**
 * Reasons shown on visible controls that have no backing service yet.
 * Wiring a feature means replacing the matching UnavailableButton with a real control.
 */
export const UNAVAILABLE = {
  save: 'Saving clips from this window is not available yet.',
  startReplay: 'Turning replay on or off from this window is not available yet.',
  jobs: 'Media jobs are not available yet.',
  keys: 'The shortcut list is not available yet. Ctrl+K searches; Ctrl+1–5 switches screens.',
  import: 'Importing clips and creating folders or projects is not available yet.',
  libraryFilter: 'This library filter is not available yet.',
  select: 'Selecting multiple clips is not available yet.',
  favorite: 'Changing favorites is not available yet.',
  more: 'Clip actions are not available yet.',
  rename: 'Renaming clips is not available yet.',
  playback: 'Playback is not available yet.',
  playbackControls: 'This host does not offer playback controls.',
  neighbors: 'Jumping between clips from the player is not available yet.',
  fullscreen: 'Full screen is not available yet.',
  edit: 'Editing is not available yet.',
  exportClip: 'Exporting is not available yet.',
  share: 'Sharing is not available yet.',
  replace: 'Replacing the original is not available yet. Your file is unchanged.',
  games: 'Changing games is not available yet.',
  scan: 'Scanning for games from this window is not available yet.',
  settings: 'Changing this setting from this window is not available yet.',
} as const;
