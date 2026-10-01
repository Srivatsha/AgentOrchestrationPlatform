/**
 * File: ApprovalResolveDialog.tsx
 * The decision modal for one approval task. Disables its submit controls for the remainder of
 * the task's resolution lifecycle once a decision has been submitted (not just "while this one
 * request is in flight") -- that, combined with the idempotency key `HttpApprovalClient` derives
 * from the task id alone, is what stops a double-click or a stray re-render from firing a second
 * resolve request for the same task.
 */
import { useEffect, useId, useState } from 'react';
import type { ApprovalDecision, ApprovalTask } from '../api/types';
import type { ResolveOutcome } from '../hooks/useResolveApproval';

/** Props for the resolve dialog. */
export interface ApprovalResolveDialogProps {
  task: ApprovalTask;
  outcome: ResolveOutcome | undefined;
  onResolve(taskId: string, decision: ApprovalDecision, comment?: string): void;
  onClose(): void;
}

/** A focus-trapped-by-browser-default modal (rendered as a native `<dialog>`-like overlay) for
 * recording an approve/reject decision on one task. */
export function ApprovalResolveDialog({ task, outcome, onResolve, onClose }: ApprovalResolveDialogProps) {
  const [decision, setDecision] = useState<ApprovalDecision>('approved');
  const [comment, setComment] = useState('');
  const commentId = useId();
  const titleId = useId();

  const isLocked = outcome?.status === 'in-flight' || outcome?.status === 'resolved' || outcome?.status === 'already-handled';
  const commentRequired = decision === 'rejected';
  const canSubmit = !isLocked && (!commentRequired || comment.trim().length > 0);

  // Keyboard parity with the mouse "click outside to close" affordance -- an enterprise ops
  // tool is used by people who drive it entirely from the keyboard.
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
        className="w-full max-w-md rounded-lg bg-surface-raised border border-line p-5 shadow-lg"
        onClick={(e) => e.stopPropagation()}
      >
        <h2 id={titleId} className="text-lg font-semibold text-ink mb-1">
          Resolve approval
        </h2>
        <p className="text-sm text-ink-soft mb-4">{task.reason}</p>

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
        {outcome?.status === 'failed' && (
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
            className="rounded-sm px-3 py-1.5 text-sm text-ink-soft hover:bg-surface-2"
            onClick={onClose}
          >
            Close
          </button>
          <button
            type="button"
            className="rounded-sm bg-accent px-3 py-1.5 text-sm font-medium text-accent-ink disabled:opacity-50"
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
