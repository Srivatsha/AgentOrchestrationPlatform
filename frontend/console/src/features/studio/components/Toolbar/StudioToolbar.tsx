// File: StudioToolbar.tsx
// Studio is for editing the draft, so the bar is: Undo/Redo, Connect, Layout, Test run, "Promote...",
// Save version and a More menu. Lifecycle work moved to the release console (Release > Environments):
// "Promote..." opens that workflow's release page on its Promotions tab, and Test run starts a run of
// the promoted version and lands on it in Runs. View config, Comments, Activity, Templates, restoring a
// recent draft version and the sample loader live in More. Test run opens a small dialog (TestRunDialog)
// with the JSON input and the unsaved-edits / nothing-promoted checks. "Save version" is disabled until
// IGraphValidator returns zero blocking issues, per component-technical-specification.md §2.
//
// Reworked 2026-11-01: the old "Publish" button never published anything - it saved a draft
// version - so it is now honestly called "Save version" (publishing to an environment is the
// separate Promote flow). Reworked again for build-release-console (the versions, promote, run and
// triggers drawers moved out); the bar is still a single non-wrapping line.
// Updated 2026-11-08 (build-console-design-system): the bar is the shared Toolbar with ToolbarGroups and the shared Button; the More menu sits beside it, not inside it.
// Updated 2026-11-18: the bar wraps onto a second row when the canvas is narrow, instead of widening the page.
// Updated 2026-11-11 (build-tenant-switcher): an optional `projectSelector` slot leads the bar (the project selector left the application header).
// Updated 2026-11-25 (build-canvas-connectors, pass C): one row: Undo, Redo | + Add node, Connect, direction | spacer, Focus, More. "+ Add node" is the former "Add disconnected node" (the tip and name line left the row); Focus is optional and hides the app chrome.
// Updated 2026-11-11 (build-user-docs): an optional `help` guide location adds a small "?" link at the end of the bar (Studio has no PageHeader to carry one).

import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import type { LayoutDirection } from '../Canvas/layout';
import { Button, Toolbar, ToolbarGroup } from '@/shared/ui';
import { ACTION_PERMISSIONS } from '@/features/auth/permissionMatrix';
import { IconPlay, IconPlus, IconSave, IconUpload } from '@/shared/ui/icons';

/** State of the explicit "Save version" action (the type name is kept from when it was called Publish). */
export type PublishUiState =
  | { readonly kind: 'idle' }
  | { readonly kind: 'publishing' }
  | { readonly kind: 'succeeded'; readonly workflowVersionId: string }
  | { readonly kind: 'failed'; readonly message: string };

/** State of the Test run action. */
export type TestRunUiState =
  | { readonly kind: 'idle' }
  | { readonly kind: 'starting' }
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
  /** Whether the user holds the workflow-author permission; without it Save version is disabled (UX only). */
  readonly canAuthor: boolean;
  /** Whether the user holds the run-start permission; without it Test run is disabled (UX only). */
  readonly canStartRun: boolean;
  readonly publishState: PublishUiState;
  /** Dev/sample action, shown only inside the More menu. */
  readonly onLoadSample: () => void;
  /** The canvas's flow reading direction and its toggle - a pure rendering preference, never
   * persisted on the graph document (see layout.ts's LayoutDirection). */
  readonly layoutDirection: LayoutDirection;
  readonly onToggleLayoutDirection: () => void;
  /** Toggles WorkflowConfigDrawer, showing the current graph's real JSON wire shape (More menu). */
  readonly configDrawerOpen: boolean;
  readonly onToggleConfigDrawer: () => void;
  /** The background autosave loop's own status. */
  readonly autosaveStatus: AutosaveStatus;
  /** True while a save conflict is unresolved; saving is blocked until the author chooses. */
  readonly conflictActive: boolean;
  /** True while the open workflow's draft is still loading. Save version is disabled until it has loaded, so an empty canvas is never saved over the real draft. */
  readonly draftLoading?: boolean;
  /** Whether a workflow is open; Test run and Promote... need one. */
  readonly hasWorkflow: boolean;
  /** Starts a run of the promoted version and lands on it in Runs. */
  readonly onTestRun: () => void;
  /** State of the Test run action: idle, starting, or why it failed. */
  readonly testRunState: TestRunUiState;
  /** Opens this workflow's release page on its Promotions tab. */
  readonly onPromote: () => void;
  /** Opens the small "restore a recent version of my draft" dialog (More menu). */
  readonly onOpenRecentVersions?: () => void;
  /** Opens the starter-template gallery (More menu). Optional so older call sites keep compiling. */
  readonly onOpenTemplates?: () => void;
  /** Which tab of the comments/activity drawer is open, or null when closed. */
  readonly collaborationTab?: 'comments' | 'activity' | null;
  /** Opens (or, if already on that tab, closes) the comments/activity drawer (More menu). */
  readonly onToggleCollaboration?: (tab: 'comments' | 'activity') => void;
  /** Number of open comment threads, shown on the Comments menu item. */
  readonly openCommentThreads?: number;
  /** Optional guide location for the "?" link at the end of the bar, e.g. `workflow-studio`. Omit for no link; a link needs a Router. */
  readonly help?: string;
  /** True when the canvas page header carries Test run, Save and Request promotion (StudioLifecycleActions), so this bar leaves them out. */
  readonly lifecycleInHeader?: boolean;
  /** Opens the node palette to add an intentionally disconnected node ("+ Add node"); omit to hide the button. */
  readonly onAddNode?: () => void;
  /** Focus mode on or off, and its toggle; omit `onToggleFocus` to hide the Focus button. */
  readonly focusMode?: boolean;
  readonly onToggleFocus?: () => void;
}

/** Extra classes for every bar button: never wrap the label, never shrink. The look itself comes from the shared `Button`. */
const BAR_BUTTON = 'whitespace-nowrap flex-shrink-0';

/** Shared class for every More-menu item. */
const MENU_ITEM = 'block w-full rounded-sm px-2 py-1.5 text-left text-sm text-ink hover:bg-surface-2';

/**
 * Decides whether Save version is disabled, and the title that says why (or what it does).
 * @param p The author permission, loading, conflict and validation state, and the save state.
 * @returns `disabled` and `title`.
 */
export function saveVersionState(p: {
  canAuthor: boolean;
  draftLoading: boolean;
  conflictActive: boolean;
  blockingIssueCount: number;
  publishState: PublishUiState;
}): { disabled: boolean; title: string } {
  const disabled = !p.canAuthor || p.draftLoading || p.blockingIssueCount > 0 || p.publishState.kind === 'publishing' || p.conflictActive;
  const title = !p.canAuthor
    ? `Your personas do not allow saving workflows (${ACTION_PERMISSIONS['workflow.author']}).`
    : p.draftLoading
    ? 'Loading the draft. Save version is available once it has loaded.'
    : p.conflictActive
    ? 'A newer version exists. Resolve the conflict above first.'
    : p.blockingIssueCount > 0
      ? `Save disabled: ${p.blockingIssueCount} blocking validation issue(s) remain.`
      : p.publishState.kind === 'publishing'
        ? 'Saving…'
        : 'Save the current graph as a new draft version in the Workflow Registry. Use Promote to make a version live.';
  return { disabled, title };
}

/** Props of {@link StudioLifecycleActions}: the subset of the toolbar's props these actions need. */
export type StudioLifecycleActionsProps = Pick<
  StudioToolbarProps,
  'canAuthor' | 'canStartRun' | 'blockingIssueCount' | 'draftLoading' | 'conflictActive' | 'publishState' | 'autosaveStatus' | 'hasWorkflow' | 'testRunState' | 'onSaveVersion' | 'onTestRun' | 'onPromote'
>;

/**
 * The canvas page header's actions: Test run, Save, Request promotion, with the autosave, save and test-run status text.
 * Same handlers, test ids, permissions and disabled reasons as the toolbar's own buttons (it is the same behaviour in a new place).
 * @param props See {@link StudioLifecycleActionsProps}.
 * @returns A fragment of status text and three buttons, to sit inside the header's action group.
 * @remarks
 * Steps:
 * 1. Show the autosave, save and test-run status text (role=status).
 * 2. Test run needs an open workflow, the run-start permission and no run starting.
 * 3. Save is disabled for the reasons `saveVersionState` gives; Request promotion needs an open workflow.
 */
export function StudioLifecycleActions(props: StudioLifecycleActionsProps) {
  const { canAuthor, canStartRun, blockingIssueCount, draftLoading = false, conflictActive, publishState, autosaveStatus, hasWorkflow, testRunState, onSaveVersion, onTestRun, onPromote } = props;
  const save = saveVersionState({ canAuthor, draftLoading, conflictActive, blockingIssueCount, publishState });
  return (
    <>
      <span role="status" className="max-w-[10rem] min-w-0 truncate text-xs text-ink-muted">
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
      <span role="status" className="max-w-[12rem] min-w-0 truncate text-xs text-ink-soft" title={publishState.kind === 'failed' ? publishState.message : undefined}>
        {publishState.kind === 'succeeded' && 'Version saved.'}
        {publishState.kind === 'failed' && `Save failed: ${publishState.message}`}
      </span>
      <span role="status" className="max-w-[16rem] min-w-0 truncate text-xs text-danger" title={testRunState.kind === 'failed' ? testRunState.message : undefined} data-testid="test-run-error">
        {testRunState.kind === 'failed' && `Test run failed: ${testRunState.message}`}
      </span>
      <Button
        onClick={onTestRun}
        disabled={!hasWorkflow || !canStartRun || testRunState.kind === 'starting'}
        title={!canStartRun ? `Your personas do not allow starting runs (${ACTION_PERMISSIONS['run.start']}).` : hasWorkflow ? 'Choose an input and run the version promoted to Dev (not this draft), then open it in Runs' : 'Open a workflow first'}
        className={BAR_BUTTON}
        data-testid="test-run-button"
      >
        <IconPlay size={14} />
        {testRunState.kind === 'starting' ? 'Starting…' : 'Test run'}
      </Button>
      <Button onClick={onSaveVersion} disabled={save.disabled} title={save.title} className={BAR_BUTTON} data-testid="publish-button">
        <IconSave size={14} />
        {publishState.kind === 'publishing' ? 'Saving…' : 'Save'}
      </Button>
      <Button
        variant="primary"
        onClick={onPromote}
        disabled={!hasWorkflow}
        title={hasWorkflow ? "Open this workflow's release page to promote a version, roll back, or see what is live" : 'Open a workflow first'}
        className={BAR_BUTTON}
        data-testid="promote-button"
      >
        <IconUpload size={14} />
        Request promotion
      </Button>
    </>
  );
}

/**
 * Renders the toolbar.
 *
 * Steps:
 * 1. Undo/Redo, disabled per the graph store's own canUndo/canRedo.
 * 2. Connect-nodes and layout-direction toggles, reflected via aria-pressed.
 * 3. Test run (opens the input dialog, then starts a run and navigates to it) and "Promote..." (navigates to the release page);
 *    both need an open workflow.
 * 4. Status text (including why a Test run failed), then Save version: disabled while blocking
 *    issues remain, the draft is loading, a save is in flight, or a conflict is unresolved - its title always says why.
 * 5. When `help` is given, a "Help for this page" link to `/help/<help>` ends the bar (hidden in print).
 * 6. A More menu holding View config, Restore a recent version, Templates, Comments, Activity and the
 *    sample loader, positioned with `fixed` so the bar itself can stay a single non-wrapping,
 *    non-clipping row.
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
  canAuthor,
  canStartRun,
  publishState,
  onLoadSample,
  configDrawerOpen,
  onToggleConfigDrawer,
  autosaveStatus,
  layoutDirection,
  onToggleLayoutDirection,
  conflictActive,
  draftLoading = false,
  hasWorkflow,
  onTestRun,
  testRunState,
  onPromote,
  onOpenRecentVersions,
  onOpenTemplates,
  collaborationTab = null,
  onToggleCollaboration,
  openCommentThreads = 0,
  help,
  lifecycleInHeader = false,
  onAddNode,
  focusMode = false,
  onToggleFocus,
}: StudioToolbarProps) {
  const saveDisabled = !canAuthor || draftLoading || blockingIssueCount > 0 || publishState.kind === 'publishing' || conflictActive;
  const saveTitle = !canAuthor
    ? `Your personas do not allow saving workflows (${ACTION_PERMISSIONS['workflow.author']}).`
    : draftLoading
    ? 'Loading the draft. Save version is available once it has loaded.'
    : conflictActive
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

  /** Wraps a menu item's action so choosing it closes the menu first. */
  function pick(action: () => void): () => void {
    return () => {
      setMoreOpen(false);
      action();
    };
  }

  /** Variant for a two-state toolbar button (Connect, layout direction, More): the accent fill while the mode is on. Pair with aria-pressed. */
  const toggleVariant = (active: boolean) => (active ? 'primary' : 'secondary');

  return (
    <>
    <Toolbar label="Studio toolbar" className="flex-wrap gap-1.5 p-2 border-b border-line bg-surface min-w-0">
      <ToolbarGroup label="History">
        <Button size="sm" onClick={onUndo} disabled={!canUndo} className={BAR_BUTTON}>
          Undo
        </Button>
        <Button size="sm" onClick={onRedo} disabled={!canRedo} className={BAR_BUTTON}>
          Redo
        </Button>
      </ToolbarGroup>

      <ToolbarGroup label="Canvas">
        {onAddNode && (
          <Button size="sm" onClick={onAddNode} title="Add a node that is not connected yet; wire it up afterwards" className={BAR_BUTTON} data-testid="add-node-button">
            <IconPlus size={14} /> Add node
          </Button>
        )}
        <Button
          size="sm"
          onClick={onToggleConnectMode}
          aria-pressed={connectMode}
          title={connectMode ? 'Click two nodes to connect them' : 'Connect two nodes with an edge'}
          variant={toggleVariant(connectMode)}
          className={BAR_BUTTON}
        >
          {connectMode ? 'Connecting…' : 'Connect'}
        </Button>
        <Button
          size="sm"
          onClick={onToggleLayoutDirection}
          aria-pressed={layoutDirection === 'vertical'}
          title={`Flow reads ${layoutDirection === 'horizontal' ? 'left to right' : 'top to bottom'} - click to switch.`}
          variant={toggleVariant(layoutDirection === 'vertical')}
          className={BAR_BUTTON}
        >
          {layoutDirection === 'horizontal' ? '→ Horizontal' : '↓ Vertical'}
        </Button>
      </ToolbarGroup>

      {!lifecycleInHeader && (
      <ToolbarGroup label="Run and release">
      <Button
        size="sm"
        onClick={onTestRun}
        disabled={!hasWorkflow || !canStartRun || testRunState.kind === 'starting'}
        title={!canStartRun ? `Your personas do not allow starting runs (${ACTION_PERMISSIONS['run.start']}).` : hasWorkflow ? 'Choose an input and run the version promoted to Dev (not this draft), then open it in Runs' : 'Open a workflow first'}
        className={BAR_BUTTON}
        data-testid="test-run-button"
      >
        {testRunState.kind === 'starting' ? 'Starting…' : 'Test run'}
      </Button>
      <Button
        size="sm"
        onClick={onPromote}
        disabled={!hasWorkflow}
        title={hasWorkflow ? "Open this workflow's release page to promote a version, roll back, or see what is live" : 'Open a workflow first'}
        className={BAR_BUTTON}
        data-testid="promote-button"
      >
        Promote…
      </Button>
      </ToolbarGroup>
      )}

      <div className="flex-1 min-w-0" />

      {!lifecycleInHeader && (<>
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

      <span role="status" className="text-xs text-danger truncate max-w-[16rem] flex-shrink min-w-0" title={testRunState.kind === 'failed' ? testRunState.message : undefined} data-testid="test-run-error">
        {testRunState.kind === 'failed' && `Test run failed: ${testRunState.message}`}
      </span>

      <Button
        variant="primary"
        size="sm"
        onClick={onSaveVersion}
        disabled={saveDisabled}
        title={saveTitle}
        className={BAR_BUTTON}
        data-testid="publish-button"
      >
        {publishState.kind === 'publishing' ? 'Saving…' : 'Save version'}
      </Button>
      </>)}

      {onToggleFocus && (
        <Button size="sm" onClick={onToggleFocus} aria-pressed={focusMode} title="Hide the navigation and page header to give the canvas the whole window (Esc exits)" variant={toggleVariant(focusMode)} className={BAR_BUTTON} data-testid="focus-button">
          Focus
        </Button>
      )}

      <Button
        ref={moreButtonRef}
        size="sm"
        onClick={toggleMore}
        aria-haspopup="menu"
        aria-expanded={moreOpen}
        title="More actions"
        variant={toggleVariant(moreOpen)}
        className={BAR_BUTTON}
        data-testid="more-button"
      >
        More ▾
      </Button>

      {help && (
        <Link
          to={`/help/${help}`}
          className="help-badge"
          aria-label="Help for this page"
          title="Help for this page"
        >
          ?
        </Link>
      )}
    </Toolbar>
      {moreOpen && (
        <div
          ref={menuRef}
          role="menu"
          style={{ top: menuPos.top, right: menuPos.right }}
          className="fixed z-50 w-64 rounded-md border border-line bg-surface-raised p-1 shadow-lg"
        >
          <button type="button" role="menuitem" onClick={pick(onToggleConfigDrawer)} className={MENU_ITEM} data-testid="config-menuitem">
            {configDrawerOpen ? 'Hide config' : 'View config'}
            <span className="block text-xs text-ink-muted">The current graph&apos;s real JSON configuration.</span>
          </button>
          {onOpenRecentVersions && (
            <button type="button" role="menuitem" onClick={pick(onOpenRecentVersions)} className={MENU_ITEM} data-testid="versions-menuitem">
              Restore a recent version…
              <span className="block text-xs text-ink-muted">Bring back an earlier save of this draft. Full history is on the release page.</span>
            </button>
          )}
          {onOpenTemplates && (
            <button type="button" role="menuitem" onClick={pick(onOpenTemplates)} className={MENU_ITEM} data-testid="templates-menuitem">
              Templates…
              <span className="block text-xs text-ink-muted">Start from a ready-made workflow.</span>
            </button>
          )}
          {onToggleCollaboration && (
            <button type="button" role="menuitem" onClick={pick(() => onToggleCollaboration('comments'))} className={MENU_ITEM} data-testid="comments-menuitem">
              {collaborationTab === 'comments' ? 'Hide comments' : 'Comments'}
              {openCommentThreads > 0 ? ` (${openCommentThreads})` : ''}
              <span className="block text-xs text-ink-muted">Comments on this workflow and its nodes.</span>
            </button>
          )}
          {onToggleCollaboration && (
            <button type="button" role="menuitem" onClick={pick(() => onToggleCollaboration('activity'))} className={MENU_ITEM} data-testid="activity-menuitem">
              Activity log
              <span className="block text-xs text-ink-muted">Who saved, promoted or rolled back this workflow.</span>
            </button>
          )}
          <p className="px-2 py-1 text-[11px] uppercase tracking-wide text-ink-muted">Sample / dev actions</p>
          <button type="button" role="menuitem" onClick={pick(onLoadSample)} className={MENU_ITEM}>
            Load atlas §02 sample graph
            <span className="block text-xs text-ink-muted">Replaces the canvas with a demo workflow, and autosave saves it. You can undo this.</span>
          </button>
        </div>
      )}
    </>
  );
}
