/**
 * File: dockState.ts
 * The Studio right dock's remembered layout and its persistence (build-console-nav-consolidation). Pure data and functions, no React:
 * the state shape, the size limits, clamping, and load/save to browser storage per user. Storage is always wrapped in try/catch, and a
 * missing, malformed or out-of-range value falls back to a safe default, so a blocked or corrupted store can never break the Studio.
 */

/** The dock's two panels. */
export type DockTab = 'properties' | 'assistant';

/** Everything about the dock that is remembered between visits. */
export interface DockState {
  /** The panel shown when the dock is not split. */
  tab: DockTab;
  /** Both panels at once, one above the other, with a draggable divider. */
  split: boolean;
  /** The Properties pane's share of the dock's height when split (0.2 to 0.8). */
  splitRatio: number;
  /** The dock's width in pixels (320 to 720). */
  width: number;
  /** Folded to the thin icon strip. */
  collapsed: boolean;
}

/** Narrowest the dock may be dragged, in pixels. */
export const DOCK_MIN_WIDTH = 320;
/** Widest the dock may be dragged, in pixels. */
export const DOCK_MAX_WIDTH = 720;
/** Width a new user starts with, in pixels (the old fixed right column, 24rem). */
export const DOCK_DEFAULT_WIDTH = 384;
/** Smallest Properties share when split. */
export const SPLIT_MIN_RATIO = 0.2;
/** Largest Properties share when split. */
export const SPLIT_MAX_RATIO = 0.8;

/** What a user with nothing stored (or unreadable storage) gets. */
export const DEFAULT_DOCK_STATE: DockState = {
  tab: 'properties',
  split: false,
  splitRatio: 0.5,
  width: DOCK_DEFAULT_WIDTH,
  collapsed: false,
};

/**
 * Keeps a width inside the allowed range.
 * @param width A requested width in pixels.
 * @returns The width, rounded and clamped to 320..720; the default when it is not a finite number.
 */
export function clampDockWidth(width: number): number {
  if (!Number.isFinite(width)) return DOCK_DEFAULT_WIDTH;
  return Math.min(DOCK_MAX_WIDTH, Math.max(DOCK_MIN_WIDTH, Math.round(width)));
}

/**
 * Keeps the split ratio inside the allowed range.
 * @param ratio A requested Properties share of the height.
 * @returns The ratio clamped to 0.2..0.8; 0.5 when it is not a finite number.
 */
export function clampSplitRatio(ratio: number): number {
  if (!Number.isFinite(ratio)) return DEFAULT_DOCK_STATE.splitRatio;
  return Math.min(SPLIT_MAX_RATIO, Math.max(SPLIT_MIN_RATIO, ratio));
}

/**
 * The storage key for one user's dock layout.
 * @param userId The signed-in user's id, or null/undefined when unknown.
 * @returns A key unique to that user (`anonymous` when there is no id).
 */
export function dockStorageKey(userId: string | null | undefined): string {
  return `studio.dock.v1.${userId || 'anonymous'}`;
}

/**
 * Reads a user's remembered dock layout.
 * @param userId The signed-in user's id.
 * @returns The stored layout with every field validated and clamped; the defaults when nothing usable is stored or storage is unavailable.
 * @remarks
 * Steps:
 * 1. Read and JSON-parse the user's key inside try/catch; any failure returns the defaults.
 * 2. Keep each field only when it has the right type (tab must be a known tab); otherwise use that field's default.
 * 3. Clamp the width and the split ratio into their limits.
 */
export function loadDockState(userId: string | null | undefined): DockState {
  try {
    const raw = localStorage.getItem(dockStorageKey(userId));
    if (!raw) return DEFAULT_DOCK_STATE;
    const parsed = JSON.parse(raw) as Partial<Record<keyof DockState, unknown>> | null;
    if (!parsed || typeof parsed !== 'object') return DEFAULT_DOCK_STATE;
    return {
      tab: parsed.tab === 'assistant' || parsed.tab === 'properties' ? parsed.tab : DEFAULT_DOCK_STATE.tab,
      split: typeof parsed.split === 'boolean' ? parsed.split : DEFAULT_DOCK_STATE.split,
      splitRatio: typeof parsed.splitRatio === 'number' ? clampSplitRatio(parsed.splitRatio) : DEFAULT_DOCK_STATE.splitRatio,
      width: typeof parsed.width === 'number' ? clampDockWidth(parsed.width) : DEFAULT_DOCK_STATE.width,
      collapsed: typeof parsed.collapsed === 'boolean' ? parsed.collapsed : DEFAULT_DOCK_STATE.collapsed,
    };
  } catch {
    return DEFAULT_DOCK_STATE;
  }
}

/**
 * Remembers a user's dock layout.
 * @param userId The signed-in user's id.
 * @param state The layout to store.
 * @remarks
 * Steps:
 * 1. Write the JSON under the user's key inside try/catch; a blocked or full store is ignored (the layout just is not remembered).
 */
export function saveDockState(userId: string | null | undefined, state: DockState): void {
  try {
    localStorage.setItem(dockStorageKey(userId), JSON.stringify(state));
  } catch {
    // Storage unavailable (private mode, quota): the dock still works, it just forgets next time.
  }
}
