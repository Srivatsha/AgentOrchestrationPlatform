/**
 * File: ApprovalResolveDialog.tsx
 * The decision modal for one approval task: the context a person needs (workflow and version, step,
 * run link, the run's input, what the preceding step produced, with a notice when the Gateway shortened
 * either) above the approve/reject form. Run input and preceding output are shown only as the Gateway
 * returned them; this component never looks inside them, so it can never render an asset's value.
 * Submit controls lock for the rest of the task's resolution once a decision was sent, which together
 * with the per-tab idempotency key stops a double-click firing a second resolve.
 *
 * Updated (build-code-viewer): run input and preceding output are shown in the shared JsonView (whitespace-only formatting, invalid text shown as received).
 * Updated 2026-11-08 (build-console-design-system review): Submit is btn-danger when Reject is selected, btn-primary otherwise; Close is btn-ghost.
 */
import { useEffect, useId, useState } from 'react';
import { Link } from 'react-router-dom';
import { JsonView } from '@/shared/ui/JsonView';
import { WorkflowNameWithProject } from '@/shared/ui/WorkflowNameWithProject';
import { assigneeLabel, formatDueIn, workflowLabel } from './approvalFormat';
import { useApprovalTaskDetail } from './hooks/useApprovalTaskDetail';
import type { ApprovalDecision, ApprovalTask } from '@/shared/api/types';
import type { ResolveOutcome } from './hooks/useResolveApproval';

/** Props for the resolve dialog. */
export interface ApprovalResolveDialogProps {
  task: ApprovalTask;
  outcome: ResolveOutcome | undefined;
  onResolve(taskId: string, decision: ApprovalDecision, comment?: string): void;
  onClose(): void;
}

/**
 * One labelled, scrollable block of text the Gateway returned.
 * @param label What the block is.
 * @param value The text exactly as returned, or null when the Gateway has none.
 */
function ContextBlock({ label, value, testId }: { label: string; value: string | null; testId: string }) {
  return (
    <div className="mb-3">
      <h3 className="text-xs font-medium uppercase tracking-wide text-ink-soft mb-1">{label}</h3>
      {value ? (
        <JsonView value={value} label={label} testId={testId} lineNumbers={false} maxHeightClass="max-h-40" />
      ) : (
        <p className="text-xs text-ink-muted" data-testid={testId}>
          Not available.
        </p>
      )}
    </div>
  );
}

/**
 * A modal for reading one task's context and recording an approve or reject decision.
 * @param props The task, its latest resolve outcome, and the resolve and close callbacks.
 * @returns The dialog.
 * @remarks
 * Steps:
 * 1. Load the task's detail (`getTask`) and show loading, a 403 or 404 message, or the context.
 * 2. Require a comment for a rejection; lock the form once a decision was sent.
 * 3. Show the outcome in words: recorded, already handled by someone else, not allowed, or gone.
 * 4. Escape or the backdrop closes the dialog.
 */
export function ApprovalResolveDialog({ task, outcome, onResolve, onClose }: ApprovalResolveDialogProps) {
  const [decision, setDecision] = useState<ApprovalDecision>('approved');
  const [comment, setComment] = useState('');
  const commentId = useId();
  const titleId = useId();
  const { detail, isLoading, error } = useApprovalTaskDetail(task.taskId);

  const isLocked = outcome?.status === 'in-flight' || outcome?.status === 'resolved' || outcome?.status === 'already-handled';
  const commentRequired = decision === 'rejected';
  const canSubmit = !isLocked && (!commentRequired || comment.trim().length > 0);
  const due = formatDueIn(task.slaDueAt);

  // Keyboard parity with the mouse "click outside to close" affordance.
  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        onClose();
      }
    };
    document.addEventListener('keydown', onKeyDown);
    return () => document.removeEventListener('keydown', onKeyDown);
  }, [onClose]);

  return (
    <div
      className="fixed inset-0 z-50 flex items-center justify-center bg-ink/40 p-4"
      role="presentation"
      onClick={onClose}
    >
      <div
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        className="max-h-full w-full max-w-lg overflow-y-auto rounded-lg bg-surface-raised border border-line p-5 shadow-lg"
        onClick={(e) => e.stopPropagation()}
      >
        <h2 id={titleId} className="text-lg font-semibold text-ink mb-1">
          Resolve approval: {task.nodeName}
        </h2>
        <dl className="mb-4 grid grid-cols-[auto_1fr] gap-x-3 gap-y-0.5 text-sm">
          <dt className="text-ink-muted">Workflow</dt>
          <dd className="text-ink">
            <WorkflowNameWithProject name={workflowLabel(task)} projectName={task.projectName} />
          </dd>
          <dt className="text-ink-muted">Waiting on</dt>
          <dd className="text-ink">{assigneeLabel(task)}</dd>
          <dt className="text-ink-muted">SLA</dt>
          <dd className={due.overdue || task.slaBreached ? 'text-danger font-medium' : 'text-ink'}>
            {due.text} ({task.slaDueAt.toLocaleString()})
          </dd>
          <dt className="text-ink-muted">Run</dt>
          <dd>
            <Link to={`/runs/${task.runId}`} className="font-mono text-xs text-accent hover:underline">
              {task.runId}
            </Link>
          </dd>
        </dl>

        {isLoading && <p className="mb-3 text-sm text-ink-soft">Loading the run's context…</p>}
        {error && (
          <p className="mb-3 text-sm text-danger" role="alert" data-testid="approval-detail-error">
            {error.kind === 'forbidden'
              ? 'You do not have permission to read this approval.'
              : error.kind === 'not-found'
                ? 'This approval no longer exists.'
                : error.message}
          </p>
        )}
        {detail && (
          <>
            <ContextBlock label="Run input" value={detail.runInputJson} testId="approval-run-input" />
            <ContextBlock label="Preceding step output" value={detail.precedingOutputJson} testId="approval-preceding-output" />
            {detail.truncated && (
              <p className="mb-3 text-xs text-warning" role="note" data-testid="approval-truncated">
                Shortened: the run input or output is longer than the display limit. Open the run for the full record.
              </p>
            )}
          </>
        )}

        <fieldset className="mb-4" disabled={isLocked}>
          <legend className="text-xs font-medium uppercase tracking-wide text-ink-soft mb-2">Decision</legend>
          <div className="flex gap-4">
            <label className="flex items-center gap-2 text-sm text-ink">
              <input
                type="radio"
                name={`decision-${task.taskId}`}
                checked={decision === 'approved'}
                onChange={() => setDecision('approved')}
              />
              Approve
            </label>
            <label className="flex items-center gap-2 text-sm text-ink">
              <input
                type="radio"
                name={`decision-${task.taskId}`}
                checked={decision === 'rejected'}
                onChange={() => setDecision('rejected')}
              />
              Reject
            </label>
          </div>
          {decision === 'rejected' && (
            <p className="mt-2 text-xs text-ink-soft">Rejecting ends the run as Cancelled.</p>
          )}
        </fieldset>

        <label htmlFor={commentId} className="block text-xs font-medium uppercase tracking-wide text-ink-soft mb-1">
          Comment {commentRequired && <span className="text-danger">(required)</span>}
        </label>
        <textarea
          id={commentId}
          className="w-full rounded-sm border border-border bg-surface px-2 py-1.5 text-sm text-ink mb-4"
          rows={3}
          value={comment}
          disabled={isLocked}
          onChange={(e) => setComment(e.target.value)}
        />

        {outcome?.status === 'already-handled' && (
          <p className="text-sm text-warning mb-3" role="alert">
            {outcome.message}
          </p>
        )}
        {(outcome?.status === 'failed' || outcome?.status === 'forbidden' || outcome?.status === 'not-found') && (
          <p className="text-sm text-danger mb-3" role="alert">
            {outcome.message}
          </p>
        )}
        {outcome?.status === 'resolved' && (
          <p className="text-sm text-success mb-3" role="status">
            Decision recorded.
          </p>
        )}

        <div className="flex justify-end gap-2">
          <button
            type="button"
            className="btn-ghost"
            onClick={onClose}
          >
            Close
          </button>
          <button
            type="button"
            className={decision === 'rejected' ? 'btn-danger' : 'btn-primary'}
            disabled={!canSubmit}
            onClick={() => onResolve(task.taskId, decision, comment.trim() || undefined)}
          >
            {outcome?.status === 'in-flight' ? 'Submitting…' : 'Submit decision'}
          </button>
        </div>
      </div>
    </div>
  );
}
