/**
 * File: useStudioDock.ts
 * The Studio right dock's behaviour as a hook (build-console-nav-consolidation): the remembered layout (tab, split, divider, width,
 * collapsed), the slide-over drawer's open flag for narrow screens, and the actions that change them, including the two automatic
 * switches (a selection brings Properties forward; an AI prompt brings the Assistant forward). The layout is loaded and saved per user
 * through `dockState.ts`. The drawer flag is not remembered: a narrow screen always starts with the drawer closed.
 */
import { useCallback, useEffect, useState } from 'react';
import {
  clampDockWidth,
  clampSplitRatio,
  loadDockState,
  saveDockState,
  type DockState,
  type DockTab,
} from './dockState';

/** What the hook returns: the state and every action the dock and the page need. */
export interface StudioDock {
  /** The remembered layout. */
  state: DockState;
  /** Whether the narrow-screen drawer is open. */
  drawerOpen: boolean;
  /** Shows one panel and makes sure the dock is open (expanded on wide screens, drawer open on narrow ones). */
  openTab(tab: DockTab): void;
  /** Switches the visible panel without changing whether the dock is open. */
  setTab(tab: DockTab): void;
  /** Turns the split view on or off. */
  toggleSplit(): void;
  /** Sets the Properties share of the height when split (clamped to 0.2..0.8). */
  setSplitRatio(ratio: number): void;
  /** Sets the dock width in pixels (clamped to 320..720). */
  setWidth(width: number): void;
  /** Folds the dock to the icon strip (wide screens) or closes the drawer (narrow). */
  collapse(): void;
  /** Opens the dock (wide) or the drawer (narrow) without changing the tab. */
  expand(): void;
  /** Automatic: a node or edge was selected. Shows Properties unless split is on; never opens a collapsed dock. */
  revealProperties(): void;
  /** Automatic: the Assistant was asked to do something. Shows it (unless split is on) and opens the dock. */
  revealAssistant(): void;
}

/**
 * Holds the dock's layout and actions for one signed-in user.
 * @param userId The signed-in user's id, used to key the stored layout.
 * @param narrow True on narrow screens, where "collapsed" means the drawer is closed instead of the layout's `collapsed` flag.
 * @returns The dock state and actions.
 * @remarks
 * Steps:
 * 1. Start from the user's stored layout (defaults when none or unreadable). The caller keys the component by user, so a different user remounts and loads their own.
 * 2. Save the layout whenever it changes (not the drawer flag).
 * 3. Each action is a small state update; sizes are clamped, so no caller can exceed the limits.
 * 4. The automatic reveals leave a split view alone (both panels are already visible).
 */
export function useStudioDock(userId: string | null | undefined, narrow: boolean): StudioDock {
  const [state, setState] = useState<DockState>(() => loadDockState(userId));
  const [drawerOpen, setDrawerOpen] = useState(false);

  useEffect(() => {
    saveDockState(userId, state);
  }, [userId, state]);

  const expand = useCallback(() => {
    if (narrow) setDrawerOpen(true);
    else setState((s) => (s.collapsed ? { ...s, collapsed: false } : s));
  }, [narrow]);

  const collapse = useCallback(() => {
    if (narrow) setDrawerOpen(false);
    else setState((s) => (s.collapsed ? s : { ...s, collapsed: true }));
  }, [narrow]);

  const setTab = useCallback((tab: DockTab) => setState((s) => (s.tab === tab ? s : { ...s, tab })), []);

  const openTab = useCallback(
    (tab: DockTab) => {
      setTab(tab);
      expand();
    },
    [expand, setTab],
  );

  const toggleSplit = useCallback(() => setState((s) => ({ ...s, split: !s.split })), []);
  const setSplitRatio = useCallback((ratio: number) => setState((s) => ({ ...s, splitRatio: clampSplitRatio(ratio) })), []);
  const setWidth = useCallback((width: number) => setState((s) => ({ ...s, width: clampDockWidth(width) })), []);

  const revealProperties = useCallback(() => {
    setState((s) => (s.split || s.tab === 'properties' ? s : { ...s, tab: 'properties' }));
  }, []);

  const revealAssistant = useCallback(() => {
    setState((s) => (s.split || s.tab === 'assistant' ? s : { ...s, tab: 'assistant' }));
    expand();
  }, [expand]);

  return { state, drawerOpen, openTab, setTab, toggleSplit, setSplitRatio, setWidth, collapse, expand, revealProperties, revealAssistant };
}
