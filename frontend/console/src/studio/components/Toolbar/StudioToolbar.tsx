// File: StudioToolbar.tsx
// Undo/redo, connect-mode toggle, layout direction, the config-JSON drawer toggle, the Versions and
// Promote entry points, the Save version action, and a "More" overflow menu for dev/sample actions.
// "Save version" is disabled until IGraphValidator returns zero blocking issues, per
// component-technical-specification.md §2's Design & build checklist.
//
// Reworked 2026-11-01: the old "Publish" button never published anything - it saved a draft
// version - so it is now honestly called "Save version" (publishing to an environment is the
// separate Promote flow). The sample-graph loader moved into the More menu, and the bar is a
// single non-wrapping line (it used to wrap to 2-3 lines).

import { useEffect, useRef, useState } from 'react';
import { IconCode } from '../../../components/icons';
import type { LayoutDirection } from '../Canvas/layout';

/** State of the explicit "Save version" action (the type name is kept from when it was called Publish). */
export type PublishUiState =
  | { readonly kind: 'idle' }
  | { readonly kind: 'publishing' }
  | { readonly kind: 'succeeded'; readonly workflowVersionId: string }
  | { readonly kind: 'failed'; readonly message: string };

/**
 * Autosave's own status, separate from {@link PublishUiState}: an explicit Save version click and
 * the page's background autosave loop both call the same IWorkflowPublishClient.saveDraft, but they
 * are reported separately so a background autosave's "Draft saved" never gets confused with - or
 * overwrites the visibility of - feedback from an action the author just took.
 */
export type AutosaveStatus =
  | { readonly kind: 'idle' }
  | { readonly kind: 'pending' }
  | { readonly kind: 'saving' }
  | { readonly kind: 'saved' }
  | { readonly kind: 'failed'; readonly message: string }
  /** The graph currently has a structural issue (e.g. a disconnected node) the real Workflow
   * Registry would reject even as a draft - autosave is paused, not failing, until it's fixed. See
   * WorkflowStudioPage.tsx's STRUCTURAL_VALIDATION_CODES for exactly which issues trigger this. */
  | { readonly kind: 'blocked' }
  /** Someone else saved a newer version; autosave is paused until the author resolves it in the
   * conflict banner. */
  | { readonly kind: 'conflict' };

/** Props for the toolbar. */
export interface StudioToolbarProps {
  readonly canUndo: boolean;
  readonly canRedo: boolean;
  readonly onUndo: () => void;
  readonly onRedo: () => void;
  readonly connectMode: boolean;
  readonly onToggleConnectMode: () => void;
  readonly blockingIssueCount: number;
  /** Saves the current graph as a new draft version. */
  readonly onSaveVersion: () => void;
  readonly publishState: PublishUiState;
  /** Dev/sample action, shown only inside the More menu. */
  readonly onLoadSample: () => void;
  /** The canvas's flow reading direction and its toggle - a pure rendering preference, never
   * persisted on the graph document (see layout.ts's LayoutDirection). */
  readonly layoutDirection: LayoutDirection;
  readonly onToggleLayoutDirection: () => void;
  /** Toggles WorkflowConfigDrawer, showing the current graph's real JSON wire shape. */
  readonly configDrawerOpen: boolean;
  readonly onToggleConfigDrawer: () => void;
  /** The background autosave loop's own status. */
  readonly autosaveStatus: AutosaveStatus;
  /** Which tab of the versions drawer is open ('versions' / 'promote'), or null when closed. */
  readonly versionsDrawerTab: 'versions' | 'promote' | null;
  /** Opens (or, if already on that tab, closes) the versions drawer on the given tab. */
  readonly onToggleVersionsDrawer: (tab: 'versions' | 'promote') => void;
  /** True while a save conflict is unresolved; saving is blocked until the author chooses. */
  readonly conflictActive: boolean;
  /** Opens the starter-template gallery (More menu). Optional so older call sites keep compiling. */
  readonly onOpenTemplates?: () => void;
  /** Which tab of the comments/activity drawer is open, or null when closed. */
  readonly collaborationTab?: 'comments' | 'activity' | null;
  /** Opens (or, if already on that tab, closes) the comments/activity drawer. */
  readonly onToggleCollaboration?: (tab: 'comments' | 'activity') => void;
  /** Number of open comment threads, shown on the Comments button. */
  readonly openCommentThreads?: number;
  /** Run feature ("run from Studio"): toggles the run drawer. Absent hides the button. */
  readonly onToggleRunPanel?: () => void;
  readonly runPanelOpen?: boolean;
  /** True while a run is being watched, so the Run button can show it. */
  readonly runActive?: boolean;
  /** Toggles the triggers drawer (schedules + webhooks). Absent hides the button. */
  readonly onToggleTriggers?: () => void;
  readonly triggersOpen?: boolean;
}

/** Shared class for the bar's secondary buttons: compact, never wraps its own label. */
const SECONDARY_BUTTON = 'text-sm px-2 py-1 rounded-sm border bg-surface whitespace-nowrap flex-shrink-0';

/**
 * Renders the toolbar.
 *
 * Steps:
 * 1. Undo/Redo, disabled per the graph store's own canUndo/canRedo.
 * 2. Connect-nodes and layout-direction toggles, reflected via aria-pressed.
 * 3. View config, Versions and Promote toggles (the last two open the versions drawer).
 * 4. Status text, then Save version: disabled while blocking issues remain, a save is in flight, or
 *    a conflict is unresolved - its title always says why.
 * 5. A More menu holding the sample loader, positioned with `fixed` so the bar itself can stay a
 *    single non-wrapping, non-clipping row.
 */
export function StudioToolbar({
  canUndo,
  canRedo,
  onUndo,
  onRedo,
  connectMode,
  onToggleConnectMode,
  blockingIssueCount,
  onSaveVersion,
  publishState,
  onLoadSample,
  configDrawerOpen,
  onToggleConfigDrawer,
  autosaveStatus,
  layoutDirection,
  onToggleLayoutDirection,
  versionsDrawerTab,
  onToggleVersionsDrawer,
  conflictActive,
  onOpenTemplates,
  collaborationTab = null,
  onToggleCollaboration,
  openCommentThreads = 0,
  onToggleRunPanel,
  runPanelOpen = false,
  runActive = false,
  onToggleTriggers,
  triggersOpen = false,
}: StudioToolbarProps) {
  const saveDisabled = blockingIssueCount > 0 || publishState.kind === 'publishing' || conflictActive;
  const saveTitle = conflictActive
    ? 'A newer version exists. Resolve the conflict above first.'
    : blockingIssueCount > 0
      ? `Save disabled: ${blockingIssueCount} blocking validation issue(s) remain.`
      : publishState.kind === 'publishing'
        ? 'Saving…'
        : 'Save the current graph as a new draft version in the Workflow Registry. Use Promote to make a version live.';

  const [moreOpen, setMoreOpen] = useState(false);
  const [menuPos, setMenuPos] = useState<{ top: number; right: number }>({ top: 0, right: 0 });
  const moreButtonRef = useRef<HTMLButtonElement | null>(null);
  const menuRef = useRef<HTMLDivElement | null>(null);

  // Close the menu on outside click or Escape, as any popover should.
  useEffect(() => {
    if (!moreOpen) return;
    /** Closes the More menu on a press outside it. */
    const onDown = (e: MouseEvent) => {
      const target = e.target as Node;
      if (!menuRef.current?.contains(target) && !moreButtonRef.current?.contains(target)) setMoreOpen(false);
    };
    /** Closes the More menu on Escape. */
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') setMoreOpen(false);
    };
    document.addEventListener('mousedown', onDown);
    document.addEventListener('keydown', onKey);
    return () => {
      document.removeEventListener('mousedown', onDown);
      document.removeEventListener('keydown', onKey);
    };
  }, [moreOpen]);

  /** Opens or closes the More menu. */
  function toggleMore(): void {
    const rect = moreButtonRef.current?.getBoundingClientRect();
    if (rect) setMenuPos({ top: rect.bottom + 4, right: Math.max(8, window.innerWidth - rect.right) });
    setMoreOpen((v) => !v);
  }

  const toggleClass = (active: boolean) => `${SECONDARY_BUTTON} ${active ? 'border-accent text-accent' : 'border-border text-ink'}`;

  return (
    <div className="flex flex-nowrap items-center gap-1.5 p-2 border-b border-line bg-surface min-w-0" role="toolbar" aria-label="Studio toolbar">
      <button type="button" onClick={onUndo} disabled={!canUndo} className={`${SECONDARY_BUTTON} border-border text-ink disabled:opacity-50`}>
        Undo
      </button>
      <button type="button" onClick={onRedo} disabled={!canRedo} className={`${SECONDARY_BUTTON} border-border text-ink disabled:opacity-50`}>
        Redo
      </button>

      <button
        type="button"
        onClick={onToggleConnectMode}
        aria-pressed={connectMode}
        title={connectMode ? 'Click two nodes to connect them' : 'Connect two nodes with an edge'}
        className={toggleClass(connectMode)}
      >
        {connectMode ? 'Connecting…' : 'Connect'}
      </button>

      <button
        type="button"
        onClick={onToggleLayoutDirection}
        aria-pressed={layoutDirection === 'vertical'}
        title={`Flow reads ${layoutDirection === 'horizontal' ? 'left to right' : 'top to bottom'} - click to switch.`}
        className={toggleClass(layoutDirection === 'vertical')}
      >
        {layoutDirection === 'horizontal' ? '→ Horizontal' : '↓ Vertical'}
      </button>

      <button
        type="button"
        onClick={onToggleConfigDrawer}
        aria-pressed={configDrawerOpen}
        title="Show the current graph's real JSON configuration"
        className={`${toggleClass(configDrawerOpen)} flex items-center gap-1.5`}
      >
        <IconCode size={14} />
        Config
      </button>

      <button
        type="button"
        onClick={() => onToggleVersionsDrawer('versions')}
        aria-pressed={versionsDrawerTab === 'versions'}
        title="Version history: view, compare and restore saved versions"
        className={toggleClass(versionsDrawerTab === 'versions')}
        data-testid="versions-button"
      >
        Versions
      </button>
      <button
        type="button"
        onClick={() => onToggleVersionsDrawer('promote')}
        aria-pressed={versionsDrawerTab === 'promote'}
        title="Promote a version to Dev, Staging or Prod, or roll back"
        className={toggleClass(versionsDrawerTab === 'promote')}
        data-testid="promote-button"
      >
        Promote
      </button>
      {onToggleRunPanel && (
        <button
          type="button"
          onClick={onToggleRunPanel}
          aria-pressed={runPanelOpen}
          title="Run the version promoted to Dev and watch it live"
          className={toggleClass(runPanelOpen || runActive)}
          data-testid="run-button"
        >
          {runActive ? 'Run ●' : 'Run'}
        </button>
      )}
      {onToggleTriggers && (
        <button
          type="button"
          onClick={onToggleTriggers}
          aria-pressed={triggersOpen}
          title="Schedules and webhooks that start this workflow"
          className={toggleClass(triggersOpen)}
          data-testid="triggers-button"
        >
          Triggers
        </button>
      )}
      {onToggleCollaboration && (
        <button
          type="button"
          onClick={() => onToggleCollaboration('comments')}
          aria-pressed={collaborationTab === 'comments'}
          title="Comments on this workflow and its nodes"
          className={toggleClass(collaborationTab === 'comments')}
          data-testid="comments-button"
        >
          Comments{openCommentThreads > 0 ? ` (${openCommentThreads})` : ''}
        </button>
      )}

      <div className="flex-1 min-w-0" />

      <span role="status" className="text-xs text-ink-muted truncate max-w-[9rem] flex-shrink min-w-0">
        {autosaveStatus.kind === 'pending' && 'Draft edited…'}
        {autosaveStatus.kind === 'saving' && 'Saving draft…'}
        {autosaveStatus.kind === 'saved' && '✓ Draft saved'}
        {autosaveStatus.kind === 'blocked' && (
          <span className="text-warning" title="Fix the connectivity issue below to resume autosaving.">
            Not autosaved - fix errors
          </span>
        )}
        {autosaveStatus.kind === 'conflict' && (
          <span className="text-warning" title="Resolve the conflict to resume autosaving.">
            Autosave paused
          </span>
        )}
        {autosaveStatus.kind === 'failed' && (
          <span className="text-danger" title={autosaveStatus.message}>
            Autosave failed
          </span>
        )}
      </span>

      <span role="status" className="text-xs text-ink-soft truncate max-w-[12rem] flex-shrink min-w-0" title={publishState.kind === 'failed' ? publishState.message : undefined}>
        {publishState.kind === 'succeeded' && 'Version saved.'}
        {publishState.kind === 'failed' && `Save failed: ${publishState.message}`}
      </span>

      <button
        type="button"
        onClick={onSaveVersion}
        disabled={saveDisabled}
        title={saveTitle}
        className="text-sm px-3 py-1 rounded-md bg-accent text-accent-ink disabled:opacity-50 whitespace-nowrap flex-shrink-0"
        data-testid="publish-button"
      >
        {publishState.kind === 'publishing' ? 'Saving…' : 'Save version'}
      </button>

      <button
        ref={moreButtonRef}
        type="button"
        onClick={toggleMore}
        aria-haspopup="menu"
        aria-expanded={moreOpen}
        title="More actions"
        className={`${toggleClass(moreOpen)}`}
        data-testid="more-button"
      >
        More ▾
      </button>
      {moreOpen && (
        <div
          ref={menuRef}
          role="menu"
          style={{ top: menuPos.top, right: menuPos.right }}
          className="fixed z-50 w-64 rounded-md border border-line bg-surface-raised p-1 shadow-lg"
        >
          {onOpenTemplates && (
            <button
              type="button"
              role="menuitem"
              onClick={() => {
                setMoreOpen(false);
                onOpenTemplates();
              }}
              className="block w-full rounded-sm px-2 py-1.5 text-left text-sm text-ink hover:bg-surface-2"
              data-testid="templates-menuitem"
            >
              Templates…
              <span className="block text-xs text-ink-muted">Start from a ready-made workflow.</span>
            </button>
          )}
          {onToggleCollaboration && (
            <button
              type="button"
              role="menuitem"
              onClick={() => {
                setMoreOpen(false);
                onToggleCollaboration('activity');
              }}
              className="block w-full rounded-sm px-2 py-1.5 text-left text-sm text-ink hover:bg-surface-2"
              data-testid="activity-menuitem"
            >
              Activity log
              <span className="block text-xs text-ink-muted">Who saved, promoted or rolled back this workflow.</span>
            </button>
          )}
          <p className="px-2 py-1 text-[11px] uppercase tracking-wide text-ink-muted">Sample / dev actions</p>
          <button
            type="button"
            role="menuitem"
            onClick={() => {
              setMoreOpen(false);
              onLoadSample();
            }}
            className="block w-full rounded-sm px-2 py-1.5 text-left text-sm text-ink hover:bg-surface-2"
          >
            Load atlas §02 sample graph
            <span className="block text-xs text-ink-muted">Replaces the canvas with a demo workflow, and autosave saves it. You can undo this.</span>
          </button>
        </div>
      )}
    </div>
  );
}
