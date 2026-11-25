// File: dots.tsx
// The dot grid behind a canvas, and the remembered "show dots" choice. The dots are an SVG pattern
// defined in canvas units, so they pan and zoom with the content (they are never a CSS background on
// the scroller). Their colour comes from a CSS variable with a faint default, or from a prop.

import { useCallback, useId, useState } from 'react';

/** Distance between dots, in canvas units. */
export const DOT_SPACING = 20;
/** Radius of each dot, in canvas units. */
const DOT_RADIUS = 1;

/** Props for {@link DotGrid}. */
export interface DotGridProps {
  readonly width: number;
  readonly height: number;
  /** Any CSS colour; defaults to the `--flow-dot-color` variable, then a faint grey. */
  readonly color?: string;
}

/**
 * Draws the dots as one pattern-filled rectangle covering the whole canvas.
 *
 * Steps:
 * 1. Define a `DOT_SPACING` square tile with one small circle in it, under an id unique to this instance (so two canvases on a page never share one).
 * 2. Fill a rectangle of the canvas size with the tile, behind everything, ignoring the pointer.
 */
export function DotGrid({ width, height, color }: DotGridProps) {
  const patternId = `flow-dots-${useId().replace(/[^a-zA-Z0-9_-]/g, '')}`;
  return (
    <g aria-hidden="true" pointerEvents="none" data-testid="flow-dot-grid">
      <defs>
        <pattern id={patternId} width={DOT_SPACING} height={DOT_SPACING} patternUnits="userSpaceOnUse">
          <circle cx={DOT_SPACING / 2} cy={DOT_SPACING / 2} r={DOT_RADIUS} fill={color ?? 'var(--flow-dot-color, #94a3b8)'} fillOpacity={0.45} />
        </pattern>
      </defs>
      <rect x={0} y={0} width={width} height={height} fill={`url(#${patternId})`} />
    </g>
  );
}

/**
 * Reads the stored choice, treating anything unreadable (no storage, blocked storage, junk) as the default.
 *
 * Steps:
 * 1. Read the key inside try/catch (storage can throw in private modes or when blocked).
 * 2. "0" means hidden; anything else, including nothing stored, means shown.
 */
export function readDotsPreference(storageKey: string): boolean {
  try {
    return window.localStorage.getItem(storageKey) !== '0';
  } catch {
    return true;
  }
}

/**
 * Stores the choice; a storage failure is ignored (the choice still holds for this visit).
 *
 * Steps:
 * 1. Write "1" or "0" under the key inside try/catch.
 */
export function writeDotsPreference(storageKey: string, show: boolean): void {
  try {
    window.localStorage.setItem(storageKey, show ? '1' : '0');
  } catch {
    // Not persisted; nothing else to do.
  }
}

/**
 * The "show dots" state, on by default and remembered in localStorage under `storageKey`.
 *
 * Steps:
 * 1. Start from the stored value (shown when nothing is stored).
 * 2. `setShow` updates the state and writes the new value through, guarded against storage errors.
 */
export function useDotsPreference(storageKey: string): readonly [boolean, (show: boolean) => void] {
  const [show, setShowState] = useState(() => readDotsPreference(storageKey));
  const setShow = useCallback(
    (next: boolean) => {
      setShowState(next);
      writeDotsPreference(storageKey, next);
    },
    [storageKey],
  );
  return [show, setShow] as const;
}
