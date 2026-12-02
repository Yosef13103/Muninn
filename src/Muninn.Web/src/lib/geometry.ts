// Pure placement math for the native video window.
import type { PlaybackLayout } from '../bridge/types';

export interface Box {
  left: number;
  top: number;
  right: number;
  bottom: number;
}

export interface Viewport {
  width: number;
  height: number;
  /** Visual viewport offset and pinch-zoom scale; 0, 0 and 1 when not zoomed. */
  offsetLeft: number;
  offsetTop: number;
  scale: number;
}

/** Subpixel layout noise tolerated before a surface counts as cut off. */
const VIEWPORT_SLACK = 0.5;
const CLIP_SLACK = 1;

const dimension = (value: number): number => (Number.isFinite(value) ? Math.max(1, Math.floor(value)) : 1);

export function hiddenLayout(viewport: Viewport): PlaybackLayout {
  return {
    x: 0,
    y: 0,
    width: 0,
    height: 0,
    viewportWidth: dimension(viewport.width),
    viewportHeight: dimension(viewport.height),
    hidden: true,
  };
}

/**
 * A native window cannot be clipped by the page, so a surface that is even partly
 * outside the viewport or a clipping ancestor is hidden rather than resized.
 * Visible rectangles are rounded inward and never overlap surrounding HTML.
 */
export function computeLayout(box: Box, viewport: Viewport, clips: readonly Box[] = []): PlaybackLayout {
  const hidden = hiddenLayout(viewport);
  const values = [box.left, box.top, box.right, box.bottom, viewport.offsetLeft, viewport.offsetTop, viewport.scale];
  if (!values.every(Number.isFinite) || viewport.scale <= 0 || !(viewport.width >= 1) || !(viewport.height >= 1)) {
    return hidden;
  }
  const cut = clips.some(
    (clip) =>
      box.left < clip.left - CLIP_SLACK ||
      box.top < clip.top - CLIP_SLACK ||
      box.right > clip.right + CLIP_SLACK ||
      box.bottom > clip.bottom + CLIP_SLACK,
  );
  if (cut) return hidden;

  const left = (box.left - viewport.offsetLeft) * viewport.scale;
  const top = (box.top - viewport.offsetTop) * viewport.scale;
  const right = (box.right - viewport.offsetLeft) * viewport.scale;
  const bottom = (box.bottom - viewport.offsetTop) * viewport.scale;
  const { viewportWidth, viewportHeight } = hidden;
  if (
    left < -VIEWPORT_SLACK ||
    top < -VIEWPORT_SLACK ||
    right > viewportWidth + VIEWPORT_SLACK ||
    bottom > viewportHeight + VIEWPORT_SLACK
  ) {
    return hidden;
  }

  // The 0.01 allowance keeps floating point noise from costing a whole pixel.
  const x = Math.max(0, Math.ceil(left - 0.01));
  const y = Math.max(0, Math.ceil(top - 0.01));
  const width = Math.min(viewportWidth, Math.floor(right + 0.01)) - x;
  const height = Math.min(viewportHeight, Math.floor(bottom + 0.01)) - y;
  if (width < 1 || height < 1) return hidden;
  return { x, y, width, height, viewportWidth, viewportHeight, hidden: false };
}
