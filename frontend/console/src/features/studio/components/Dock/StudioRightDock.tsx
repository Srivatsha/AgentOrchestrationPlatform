/**
 * File: StudioRightDock.tsx
 * Workflow Studio's right dock (build-console-nav-consolidation, owner decision 2026-11-15, Visual Studio style): ONE full-height pane
 * on the right holding the Properties and Assistant panels, replacing the old pair stacked at half height each.
 *  - Tabs "Properties | Assistant" (the shared `Tabs`), each using the whole height.
 *  - A split toggle shows both at once with a draggable horizontal divider (arrow keys move it too).
 *  - The left edge drags to resize the width between 320 and 720 px (arrow keys too); a collapse button folds the dock to a thin icon
 *    strip, and clicking a strip icon reopens that tab.
 *  - Selecting a node or edge brings Properties forward; an AI prompt request (Fix with AI) brings the Assistant forward; neither
 *    changes a split view.
 *  - Tab, split, divider, width and collapsed state are remembered per user (see dockState.ts).
 *  - On narrow screens the dock is a slide-over drawer opened from the strip, closed with its button or Escape.
 * The dock is fixed to the right edge: there are no floating or undockable windows. Both panels stay mounted while hidden, so the
 * assistant's conversation and the property editor's state survive switching tabs or collapsing.
 */
import { useEffect, useRef, useState, type KeyboardEvent as ReactKeyboardEvent, type MouseEvent as ReactMouseEvent, type ReactNode } from 'react';
import { Tabs } from '../../../components/ui';
import { IconChevronRight, IconChevronsLeft, IconProperties, IconSparkles, IconSplit, IconX } from '../../../components/icons';
import { observeAiPromptRequests } from '../../domain/aiEditing/aiPromptBus';
import { DOCK_MAX_WIDTH, DOCK_MIN_WIDTH, SPLIT_MAX_RATIO, SPLIT_MIN_RATIO, type DockTab } from './dockState';
import { useStudioDock } from './useStudioDock';

/** Screens at or below this width get the slide-over drawer instead of the docked pane. */
const NARROW_QUERY = '(max-width: 1023px)';
/** Pixels one arrow-key press moves the width. */
const WIDTH_KEY_STEP = 16;
/** Share of the height one arrow-key press moves the divider. */
const RATIO_KEY_STEP = 0.05;

/**
 * Tracks whether the screen is narrow.
 * @returns True at or below 1023px wide; false where `matchMedia` is unavailable.
 * @remarks
 * Steps:
 * 1. Read the media query once, guarding for environments without `matchMedia`.
 * 2. Subscribe to its changes (modern `addEventListener` form) and update on each; unsubscribe on unmount.
 */
function useNarrowScreen(): boolean {
  const [narrow, setNarrow] = useState(() => typeof window.matchMedia === 'function' && window.matchMedia(NARROW_QUERY).matches);
  useEffect(() => {
    if (typeof window.matchMedia !== 'function') return;
    const query = window.matchMedia(NARROW_QUERY);
    const onChange = (e: MediaQueryListEvent) => setNarrow(e.matches);
    setNarrow(query.matches);
    query.addEventListener?.('change', onChange);
    return () => query.removeEventListener?.('change', onChange);
  }, []);
  return narrow;
}

/** Props for {@link StudioRightDock}. */
export interface StudioRightDockProps {
  /** The signed-in user's id; the layout is remembered under it. Key this component by it so a different user loads their own. */
  userId: string | null | undefined;
  /** The currently selected node or edge id (or null). A change to a non-null value brings Properties forward. */
  selectionKey: string | null;
  /** Whether the user may use the assistant; when false the Assistant tab, its icon and the split toggle are not offered. */
  hasAssistant: boolean;
  /** The Properties panel's content (inspectors, validation, simulation). */
  properties: ReactNode;
  /** The Assistant panel's content (the AI chat). */
  assistant: ReactNode;
}

/**
 * Renders the Studio right dock.
 * @param props See {@link StudioRightDockProps}.
 * @returns The dock (or its icon strip), plus a backdrop while the narrow drawer is open.
 * @remarks
 * Steps:
 * 1. Load the layout (`useStudioDock`) and decide wide or narrow.
 * 2. Selection change: reveal Properties. AI prompt request: reveal the Assistant. Escape closes the narrow drawer.
 * 3. Show the icon strip when collapsed (wide) or the drawer is closed (narrow); otherwise show the dock.
 * 4. Inside the dock: header (tabs or, when split, two titles; split and collapse buttons), then both panes. Hidden panes stay mounted.
 * 5. Dragging the left edge resizes; dragging the divider (split) re-balances the panes; both clamp to their limits.
 */
export function StudioRightDock({ userId, selectionKey, hasAssistant, properties, assistant }: StudioRightDockProps) {
  const narrow = useNarrowScreen();
  const dock = useStudioDock(userId, narrow);
  const { state } = dock;
  const bodyRef = useRef<HTMLDivElement>(null);

  const open = narrow ? dock.drawerOpen : !state.collapsed;
  const split = state.split && hasAssistant;
  const tab: DockTab = hasAssistant ? state.tab : 'properties';
  const showProperties = split || tab === 'properties';
  const showAssistant = hasAssistant && (split || tab === 'assistant');

  const { revealProperties, revealAssistant, collapse } = dock;
  useEffect(() => {
    if (selectionKey) revealProperties();
  }, [selectionKey, revealProperties]);
  useEffect(() => (hasAssistant ? observeAiPromptRequests(revealAssistant) : undefined), [hasAssistant, revealAssistant]);
  useEffect(() => {
    if (!narrow || !dock.drawerOpen) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') collapse();
    };
    document.addEventListener('keydown', onKey);
    return () => document.removeEventListener('keydown', onKey);
  }, [narrow, dock.drawerOpen, collapse]);

  /**
   * Starts a width drag from the dock's left edge.
   * @param e The mouse-down on the edge handle.
   * @remarks
   * Steps:
   * 1. Remember the pointer's start x and the starting width.
   * 2. On every mouse move, the new width is the start width plus how far the pointer moved left (the dock grows leftwards); the hook clamps it.
   * 3. On mouse up, stop listening.
   */
  function startWidthDrag(e: ReactMouseEvent) {
    e.preventDefault();
    const startX = e.clientX;
    const startWidth = state.width;
    const onMove = (m: MouseEvent) => dock.setWidth(startWidth + (startX - m.clientX));
    const onUp = () => {
      document.removeEventListener('mousemove', onMove);
      document.removeEventListener('mouseup', onUp);
    };
    document.addEventListener('mousemove', onMove);
    document.addEventListener('mouseup', onUp);
  }

  /**
   * Keyboard resize for the width handle.
   * @param e The key event on the handle.
   * @remarks
   * Steps:
   * 1. ArrowLeft widens the dock, ArrowRight narrows it, Home and End jump to the limits; the hook clamps.
   */
  function onWidthKey(e: ReactKeyboardEvent) {
    if (e.key === 'ArrowLeft') dock.setWidth(state.width + WIDTH_KEY_STEP);
    else if (e.key === 'ArrowRight') dock.setWidth(state.width - WIDTH_KEY_STEP);
    else if (e.key === 'Home') dock.setWidth(DOCK_MAX_WIDTH);
    else if (e.key === 'End') dock.setWidth(DOCK_MIN_WIDTH);
    else return;
    e.preventDefault();
  }

  /**
   * Starts a divider drag between the stacked panes.
   * @param e The mouse-down on the divider.
   * @remarks
   * Steps:
   * 1. Measure the panes' container once.
   * 2. On every mouse move, the Properties share is the pointer's distance from the container's top over its height; the hook clamps it to 0.2..0.8.
   * 3. On mouse up, stop listening.
   */
  function startSplitDrag(e: ReactMouseEvent) {
    e.preventDefault();
    const rect = bodyRef.current?.getBoundingClientRect();
    if (!rect || rect.height <= 0) return;
    const onMove = (m: MouseEvent) => dock.setSplitRatio((m.clientY - rect.top) / rect.height);
    const onUp = () => {
      document.removeEventListener('mousemove', onMove);
      document.removeEventListener('mouseup', onUp);
    };
    document.addEventListener('mousemove', onMove);
    document.addEventListener('mouseup', onUp);
  }

  /**
   * Keyboard resize for the divider.
   * @param e The key event on the divider.
   * @remarks
   * Steps:
   * 1. ArrowUp gives the Properties pane less height, ArrowDown more; the hook clamps.
   */
  function onSplitKey(e: ReactKeyboardEvent) {
    if (e.key === 'ArrowUp') dock.setSplitRatio(state.splitRatio - RATIO_KEY_STEP);
    else if (e.key === 'ArrowDown') dock.setSplitRatio(state.splitRatio + RATIO_KEY_STEP);
    else return;
    e.preventDefault();
  }

  const tabs = hasAssistant
    ? [
        { id: 'properties', label: 'Properties' },
        { id: 'assistant', label: 'Assistant' },
      ]
    : [{ id: 'properties', label: 'Properties' }];

  const asideClass = narrow
    ? 'fixed inset-y-0 right-0 z-[60] flex w-[min(100vw,24rem)] flex-col border-l border-line bg-surface shadow-lg'
    : 'relative flex flex-shrink-0 flex-col border-l border-line bg-surface';

  return (
    <>
      {!open && (
        <aside aria-label="Side dock (collapsed)" className="flex w-10 flex-shrink-0 flex-col items-center gap-1 border-l border-line bg-surface py-2">
          <button type="button" className="btn-ghost btn-icon" aria-label="Expand side dock" onClick={dock.expand}>
            <IconChevronsLeft size={16} />
          </button>
          <button type="button" className="btn-ghost btn-icon" aria-label="Open Properties" title="Properties" onClick={() => dock.openTab('properties')}>
            <IconProperties size={16} />
          </button>
          {hasAssistant && (
            <button type="button" className="btn-ghost btn-icon" aria-label="Open Assistant" title="Assistant" onClick={() => dock.openTab('assistant')}>
              <IconSparkles size={16} />
            </button>
          )}
        </aside>
      )}

      {narrow && open && <div className="fixed inset-0 z-[55] bg-ink/40" aria-hidden="true" data-testid="dock-backdrop" onClick={dock.collapse} />}

      <aside
        aria-label="Side dock"
        hidden={!open}
        className={open ? asideClass : undefined}
        style={open && !narrow ? { width: state.width } : undefined}
        data-testid="studio-dock"
      >
        {!narrow && (
          <div
            role="separator"
            aria-orientation="vertical"
            aria-label="Resize side dock"
            aria-valuemin={DOCK_MIN_WIDTH}
            aria-valuemax={DOCK_MAX_WIDTH}
            aria-valuenow={state.width}
            tabIndex={0}
            className="absolute inset-y-0 -left-1 z-10 w-2 cursor-col-resize hover:bg-accent-wash focus-visible:bg-accent-wash"
            onMouseDown={startWidthDrag}
            onKeyDown={onWidthKey}
          />
        )}

        <div className="flex items-center justify-between gap-2 border-b border-line px-2">
          {split ? (
            <span className="px-2 py-2 text-sm font-medium text-ink">Properties and Assistant</span>
          ) : (
            <Tabs label="Side dock panels" tabs={tabs} value={tab} onChange={(id) => dock.setTab(id as DockTab)} className="min-w-0" />
          )}
          <div className="flex flex-shrink-0 items-center gap-1">
            {hasAssistant && (
              <button
                type="button"
                className={`btn-ghost btn-icon btn-sm ${split ? 'bg-accent-wash text-accent-text' : ''}`}
                aria-label="Split view"
                aria-pressed={split}
                title="Show Properties and Assistant together"
                onClick={dock.toggleSplit}
              >
                <IconSplit size={16} />
              </button>
            )}
            <button
              type="button"
              className="btn-ghost btn-icon btn-sm"
              aria-label={narrow ? 'Close side dock' : 'Collapse side dock'}
              title={narrow ? 'Close' : 'Collapse to icon strip'}
              onClick={dock.collapse}
            >
              {narrow ? <IconX size={16} /> : <IconChevronRight size={16} />}
            </button>
          </div>
        </div>

        <div ref={bodyRef} className="flex min-h-0 flex-1 flex-col">
          <section
            aria-label="Properties"
            hidden={!showProperties}
            className="min-h-0 overflow-y-auto bg-surface-2"
            style={split ? { flex: `0 0 ${state.splitRatio * 100}%` } : { flex: '1 1 0%' }}
          >
            {properties}
          </section>
          {split && (
            <div
              role="separator"
              aria-orientation="horizontal"
              aria-label="Resize Properties and Assistant"
              aria-valuemin={Math.round(SPLIT_MIN_RATIO * 100)}
              aria-valuemax={Math.round(SPLIT_MAX_RATIO * 100)}
              aria-valuenow={Math.round(state.splitRatio * 100)}
              tabIndex={0}
              className="h-1.5 flex-shrink-0 cursor-row-resize border-y border-line bg-surface-2 hover:bg-accent-wash focus-visible:bg-accent-wash"
              onMouseDown={startSplitDrag}
              onKeyDown={onSplitKey}
            />
          )}
          {hasAssistant && (
            <section aria-label="Assistant" hidden={!showAssistant} className="min-h-0 flex-1">
              {assistant}
            </section>
          )}
        </div>
      </aside>
    </>
  );
}
