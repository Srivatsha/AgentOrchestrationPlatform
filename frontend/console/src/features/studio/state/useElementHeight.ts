// File: useElementHeight.ts
// Tracks the rendered height of an element via ResizeObserver. Used by the Studio page to decide
// how much floating chrome the visible canvas can afford: with the Versions / Run / Triggers drawer
// open the canvas viewport gets short, and the minimap plus tools strip would cover most of it.

import { useEffect, useState, type RefObject } from 'react';

/** Canvas viewport heights (px) below which floating chrome is dropped. */
export const MINIMAP_MIN_CANVAS_HEIGHT = 420;
export const TOOLS_MIN_CANVAS_HEIGHT = 220;

/** What floating canvas overlays fit in a viewport of `heightPx` (null = not measured yet, show everything). */
export function overlayVisibility(heightPx: number | null): { minimap: boolean; tools: boolean } {
  if (heightPx === null) return { minimap: true, tools: true };
  return { minimap: heightPx >= MINIMAP_MIN_CANVAS_HEIGHT, tools: heightPx >= TOOLS_MIN_CANVAS_HEIGHT };
}

/** The element's current height in px, or null before the first measurement / without ResizeObserver. */
export function useElementHeight(ref: RefObject<HTMLElement | null>): number | null {
  const [height, setHeight] = useState<number | null>(null);
  useEffect(() => {
    const el = ref.current;
    if (!el || typeof ResizeObserver === 'undefined') return;
    setHeight(el.getBoundingClientRect().height);
    const observer = new ResizeObserver((entries) => {
      const entry = entries[0];
      if (entry) setHeight(entry.contentRect.height);
    });
    observer.observe(el);
    return () => observer.disconnect();
  }, [ref]);
  return height;
}
