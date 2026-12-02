// Watches the placeholder element and reports where, if anywhere, native video may show.
import type { PlaybackLayout } from '../bridge/types';
import { computeLayout, hiddenLayout } from './geometry';
import type { Box, Viewport } from './geometry';

/** Catches moves and overlays that raise no event; the controller drops duplicates. */
const RECHECK_MS = 250;
const SCROLL_SETTLE_MS = 150;
const SAMPLES = [0, 0.25, 0.5, 0.75, 1];
const SAMPLE_INSET = 2;

export function bindSurface(
  element: HTMLElement,
  send: (layout: PlaybackLayout) => void,
  blocked: boolean,
  view: Window & typeof globalThis = window,
): () => void {
  const doc = view.document;
  let frame: number | null = null;
  let settle: number | null = null;
  let scrolling = false;
  let menuOpen = false;

  const viewport = (): Viewport => {
    const visual = view.visualViewport;
    return {
      width: view.innerWidth,
      height: view.innerHeight,
      offsetLeft: visual?.offsetLeft ?? 0,
      offsetTop: visual?.offsetTop ?? 0,
      scale: visual?.scale ?? 1,
    };
  };

  const clippingAncestors = (): Box[] => {
    const boxes: Box[] = [];
    for (let node = element.parentElement; node && node !== doc.body; node = node.parentElement) {
      const style = view.getComputedStyle(node);
      if (style.overflowX !== 'visible' || style.overflowY !== 'visible') boxes.push(node.getBoundingClientRect());
    }
    return boxes;
  };

  /** True when anything other than the surface or its ancestors is on top of it. */
  const covered = (box: DOMRect): boolean =>
    SAMPLES.some((fx) =>
      SAMPLES.some((fy) => {
        const hit = doc.elementFromPoint(
          box.left + SAMPLE_INSET + fx * (box.width - 2 * SAMPLE_INSET),
          box.top + SAMPLE_INSET + fy * (box.height - 2 * SAMPLE_INSET),
        );
        return !hit || (!element.contains(hit) && !hit.contains(element));
      }),
    );

  const cancelFrame = (): void => {
    if (frame !== null) view.cancelAnimationFrame(frame);
    frame = null;
  };

  const hide = (): void => {
    cancelFrame();
    send(hiddenLayout(viewport()));
  };

  const measure = (): void => {
    if (blocked || scrolling || menuOpen || doc.visibilityState !== 'visible' || !element.isConnected) {
      send(hiddenLayout(viewport()));
      return;
    }
    const box = element.getBoundingClientRect();
    const layout = computeLayout(box, viewport(), clippingAncestors());
    send(!layout.hidden && covered(box) ? hiddenLayout(viewport()) : layout);
  };

  /** Coalesces any burst of notifications into one measurement per frame. */
  const schedule = (): void => {
    if (frame !== null) return;
    frame = view.requestAnimationFrame(() => {
      frame = null;
      measure();
    });
  };

  const onScroll = (event: Event): void => {
    const target = event.target as Node | null;
    // Scrolling elsewhere (a side list) cannot move the surface.
    if (target && target !== doc && !target.contains(element)) return;
    scrolling = true;
    hide();
    if (settle !== null) view.clearTimeout(settle);
    settle = view.setTimeout(() => {
      settle = null;
      scrolling = false;
      schedule();
    }, SCROLL_SETTLE_MS);
  };

  const onVisibility = (): void => {
    // Animation frames do not run while hidden, so hiding is sent directly.
    if (doc.visibilityState !== 'visible') hide();
    else schedule();
  };

  const onContextMenu = (): void => {
    menuOpen = true;
    hide();
  };

  // The page is not told when a native menu closes; the next interaction implies it.
  const onInteraction = (): void => {
    menuOpen = false;
    schedule();
  };

  const documentListeners: [string, (event: Event) => void][] = [
    ['scroll', onScroll],
    ['visibilitychange', onVisibility],
    ['contextmenu', onContextMenu],
    ['pointerdown', onInteraction],
    ['keydown', onInteraction],
    ['pointerup', schedule],
    ['keyup', schedule],
  ];
  const viewListeners: [string, () => void][] = [
    ['resize', schedule],
    ['focus', onInteraction],
    ['pagehide', hide],
  ];
  for (const [type, listener] of documentListeners) doc.addEventListener(type, listener, true);
  for (const [type, listener] of viewListeners) view.addEventListener(type, listener);
  view.visualViewport?.addEventListener('resize', schedule);
  view.visualViewport?.addEventListener('scroll', schedule);
  const observer = typeof view.ResizeObserver === 'function' ? new view.ResizeObserver(schedule) : null;
  observer?.observe(element);
  observer?.observe(doc.documentElement);
  const interval = view.setInterval(schedule, RECHECK_MS);
  schedule();

  return () => {
    for (const [type, listener] of documentListeners) doc.removeEventListener(type, listener, true);
    for (const [type, listener] of viewListeners) view.removeEventListener(type, listener);
    view.visualViewport?.removeEventListener('resize', schedule);
    view.visualViewport?.removeEventListener('scroll', schedule);
    observer?.disconnect();
    view.clearInterval(interval);
    if (settle !== null) view.clearTimeout(settle);
    hide();
  };
}
