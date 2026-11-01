// File: StudioToolbar.tsx
// Undo/redo, connect-mode toggle, the sample-graph loader, the config-JSON drawer toggle, and the
// Publish action - Publish is disabled until IGraphValidator returns zero blocking issues, per
// component-technical-specification.md §2's own Design & build checklist ("Publish button
// disabled until IGraphValidator returns zero blocking issues") and this chunk's Scope.

import { IconCode } from '../../../components/icons';
import type { LayoutDirection } from '../Canvas/layout';

export type PublishUiState =
  | { readonly kind: 'idle' }
  | { readonly kind: 'publishing' }
  | { readonly kind: 'succeeded'; readonly workflowVersionId: string }
  | { readonly kind: 'failed'; readonly message: string };

/**
 * Autosave's own status, separate from {@link PublishUiState}: an explicit Publish click and the
 * page's background autosave loop both call the same IWorkflowPublishClient.saveDraft, but they
 * are reported to the author separately so a background autosave's "Draft saved" never gets
 * confused with - or overwrites the visibility of - feedback from an action the author just took.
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
  | { readonly kind: 'blocked' };

/** Props for the toolbar. */
export interface StudioToolbarProps {
  readonly canUndo: boolean;
  readonly canRedo: boolean;
  readonly onUndo: () => void;
  readonly onRedo: () => void;
  readonly connectMode: boolean;
  readonly onToggleConnectMode: () => void;
  readonly blockingIssueCount: number;
  readonly onPublish: () => void;
  readonly publishState: PublishUiState;
  readonly onLoadSample: () => void;
  /** Added 2026-11-01, per the user's own request ("is it possible to [have] vertical flows"):
   * the canvas's current flow reading direction, and the toggle to flip it. A pure rendering
   * preference - see layout.ts's own LayoutDirection doc comment for why it's never persisted on
   * the graph document itself. */
  readonly layoutDirection: LayoutDirection;
  readonly onToggleLayoutDirection: () => void;
  /** Added 2026-10-30 (Workflow Studio UX pass): toggles WorkflowConfigDrawer, showing the
   * current graph's real JSON wire shape. */
  readonly configDrawerOpen: boolean;
  readonly onToggleConfigDrawer: () => void;
  /** Added 2026-11-01, per the user's own feedback that a workflow should autosave as a draft
   * rather than requiring an explicit click every time: the background autosave loop's own status,
   * rendered separately from publishState so the two never read as the same event. */
  readonly autosaveStatus: AutosaveStatus;
}

/**
 * Renders the toolbar.
 *
 * Steps:
 * 1. Undo/Redo buttons, disabled per the graph store's own canUndo/canRedo (so a disabled button
 *    is never clickable rather than clickable-but-a-no-op - real keyboard/AT users rely on the
 *    disabled state itself, not just visual dimming).
 * 2. A "Connect nodes" toggle button reflecting connect-mode state via aria-pressed.
 * 3. The Publish button: disabled whenever blockingIssueCount > 0 OR a publish is already in
 *    flight; its own label/title always states WHY it's disabled, never just greyed out silently.
 * 4. A "Horizontal/Vertical" toggle flips GraphCanvas's flow direction (layoutDirection), reflected
 *    via aria-pressed exactly like the Connect-nodes toggle.
 */
export function StudioToolbar({
  canUndo,
  canRedo,
  onUndo,
  onRedo,
  connectMode,
  onToggleConnectMode,
  blockingIssueCount,
  onPublish,
  publishState,
  onLoadSample,
  configDrawerOpen,
  onToggleConfigDrawer,
  autosaveStatus,
  layoutDirection,
  onToggleLayoutDirection,
}: StudioToolbarProps) {
  const publishDisabled = blockingIssueCount > 0 || publishState.kind === 'publishing';
  const publishTitle =
    blockingIssueCount > 0
      ? `Publish disabled: ${blockingIssueCount} blocking validation issue(s) remain.`
      : publishState.kind === 'publishing'
        ? 'Publishing…'
        : 'Save a new draft version to the Workflow Registry.';

  return (
    <div className="flex items-center gap-2 p-2 border-b border-line bg-surface" role="toolbar" aria-label="Studio toolbar">
      <button type="button" onClick={onUndo} disabled={!canUndo} className="text-sm px-2 py-1 rounded-sm border border-border bg-surface text-ink disabled:opacity-50">
        Undo
      </button>
      <button type="button" onClick={onRedo} disabled={!canRedo} className="text-sm px-2 py-1 rounded-sm border border-border bg-surface text-ink disabled:opacity-50">
        Redo
      </button>

      <button
        type="button"
        onClick={onToggleConnectMode}
        aria-pressed={connectMode}
        className={`text-sm px-2 py-1 rounded-sm border ${connectMode ? 'border-accent text-accent' : 'border-border text-ink'} bg-surface`}
      >
        {connectMode ? 'Connecting… (click two nodes)' : 'Connect nodes'}
      </button>

      <button type="button" onClick={onLoadSample} className="text-sm px-2 py-1 rounded-sm border border-border bg-surface text-ink">
        Load atlas §02 sample
      </button>

      <button
        type="button"
        onClick={onToggleLayoutDirection}
        aria-pressed={layoutDirection === 'vertical'}
        title={`Flow reads ${layoutDirection === 'horizontal' ? 'left to right' : 'top to bottom'} - click to switch.`}
        className={`text-sm px-2 py-1 rounded-sm border ${layoutDirection === 'vertical' ? 'border-accent text-accent' : 'border-border text-ink'} bg-surface`}
      >
        {layoutDirection === 'horizontal' ? '→ Horizontal' : '↓ Vertical'}
      </button>

      <button
        type="button"
        onClick={onToggleConfigDrawer}
        aria-pressed={configDrawerOpen}
        title="Show the current graph's real JSON configuration"
        className={`flex items-center gap-1.5 text-sm px-2 py-1 rounded-sm border ${configDrawerOpen ? 'border-accent text-accent' : 'border-border text-ink'} bg-surface`}
      >
        <IconCode size={14} />
        View config
      </button>

      <div className="flex-1" />

      <span role="status" className="text-xs text-ink-muted min-w-[6rem] flex items-center gap-1">
        {autosaveStatus.kind === 'pending' && 'Draft edited…'}
        {autosaveStatus.kind === 'saving' && 'Saving draft…'}
        {autosaveStatus.kind === 'saved' && '✓ Draft saved'}
        {autosaveStatus.kind === 'blocked' && (
          <span className="text-warning" title="Fix the connectivity issue below to resume autosaving.">
            Not autosaved - fix errors
          </span>
        )}
        {autosaveStatus.kind === 'failed' && (
          <span className="text-danger" title={autosaveStatus.message}>
            Autosave failed
          </span>
        )}
      </span>

      <button
        type="button"
        onClick={onPublish}
        disabled={publishDisabled}
        title={publishTitle}
        className="text-sm px-3 py-1 rounded-md bg-accent text-accent-ink disabled:opacity-50"
        data-testid="publish-button"
      >
        {publishState.kind === 'publishing' ? 'Publishing…' : 'Publish'}
      </button>

      <span role="status" className="text-xs text-ink-soft min-w-[12rem]">
        {publishState.kind === 'succeeded' && `Saved as version ${publishState.workflowVersionId}.`}
        {publishState.kind === 'failed' && `Publish failed: ${publishState.message}`}
      </span>
    </div>
  );
}
