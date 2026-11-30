/**
 * File: ApprovalTaskList.tsx
 * The inbox's dense table of pending approvals: the step waiting, its workflow and version, a link to
 * the run, the real assignee, and the SLA deadline in its own column (never behind a click). "Review"
 * opens `ApprovalResolveDialog` for one row; the table owns no resolve logic.
 *
 * Updated 2026-11-25 (polish final): `teamMode` makes the same table the Team view: a row the caller cannot decide shows the note
 * "Assigned to someone else" in place of Review (the server answers 404 for such a task's detail), so it is read-only.
 *
 * Updated 2026-11-08 (build-console-design-system review): Review uses the shared small button.
 */
import { useState } from 'react';
import { useCanDo } from '@/features/auth/permissionMatrix';
import { Link } from 'react-router-dom';
import { ApprovalStatusBadge } from '@/shared/ui/StatusBadge';
import { ApprovalResolveDialog } from './ApprovalResolveDialog';
import { WorkflowNameWithProject } from '@/shared/ui/WorkflowNameWithProject';
import { assigneeLabel, formatDueIn, workflowLabel } from './approvalFormat';
import type { ApprovalDecision, ApprovalTask } from '@/shared/api/types';
import type { ResolveOutcome } from './hooks/useResolveApproval';
import { Pager, type Paging } from '@/shared/ui/Pager';

/**
 * Renders an SLA cell, calling out overdue tasks in the danger colour rather than leaving them
 * looking identical to a comfortably on-time one.
 * @param slaDueAt The deadline.
 * @param breached The Gateway's own breach flag; either it or the clock marks the task overdue.
 */
function SlaCell({ slaDueAt, breached }: { slaDueAt: Date; breached: boolean }) {
  const due = formatDueIn(slaDueAt);
  const overdue = breached || due.overdue;
  return (
    <span className={overdue ? 'text-danger font-medium' : 'text-ink-soft'} title={slaDueAt.toLocaleString()}>
      {overdue && !due.overdue ? 'overdue' : due.text}
    </span>
  );
}

/** Props for the task list. */
export interface ApprovalTaskListProps {
  /** The rows of the current server page. */
  tasks: ApprovalTask[];
  /** The Pager state of the server-paged list (page, size and the server's total). */
  paging: Paging;
  outcomes: Record<string, ResolveOutcome>;
  onResolve(taskId: string, decision: ApprovalDecision, comment?: string): void;
  /** Called when the dialog closes after a decision was recorded (or found already recorded), so the page can reload. */
  onDecided?(): void;
  /** Team view: only rows whose id is in `mineIds` may be reviewed; others are read-only. A null set (not loaded) makes every row read-only. */
  teamMode?: { mineIds: ReadonlySet<string> | null };
}

/**
 * Renders the pending-approvals table with a Review action per row.
 * @param props The page's tasks, the Pager state, their per-task outcomes, and the resolve and decided callbacks.
 * @returns The table (or the empty state) plus the open decision dialog, if any.
 * @remarks
 * Steps:
 * 1. Show "Your inbox is empty. Nothing is waiting for you." (or the team wording) when the list is empty.
 * 2. One row per task; the Review button is disabled once the task is no longer pending.
 * 3. On dialog close, tell the page when the task was decided so it can reload the list.
 */
export function ApprovalTaskList({ tasks, paging, outcomes, onResolve, onDecided, teamMode }: ApprovalTaskListProps) {
  // Review opens the resolve dialog, so it needs the approval-resolve permission (UX only; the server re-checks).
  const canResolve = useCanDo('approval.resolve');
  const [openTaskId, setOpenTaskId] = useState<string | null>(null);
  const openTask = tasks.find((t) => t.taskId === openTaskId) ?? null;

  if (tasks.length === 0) {
    return <p className="text-ink-soft text-sm p-4">{teamMode ? 'No pending approvals for your team.' : 'Your inbox is empty. Nothing is waiting for you.'}</p>;
  }

  /** Closes the dialog, reloading the list first when the open task was decided or already handled. */
  function closeDialog() {
    const status = openTaskId ? outcomes[openTaskId]?.status : undefined;
    setOpenTaskId(null);
    if (status === 'resolved' || status === 'already-handled') {
      onDecided?.();
    }
  }

  return (
    <>
      <table className="data-table">
        <caption className="sr-only">Pending approval tasks</caption>
        <thead>
          <tr>
            <th scope="col">Step</th>
            <th scope="col">Workflow</th>
            <th scope="col">Run</th>
            <th scope="col">Assignee</th>
            <th scope="col">Status</th>
            <th scope="col">SLA</th>
            <th scope="col">
              <span className="sr-only">Actions</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {tasks.map((task) => {
            const readOnly = teamMode ? !teamMode.mineIds?.has(task.taskId) : false;
            return (
            <tr key={task.taskId} data-testid={`approval-row-${task.taskId}`}>
              <td className="text-ink">{task.nodeName}</td>
              <td className="text-ink-soft">
                <WorkflowNameWithProject name={workflowLabel(task)} projectName={task.projectName} />
              </td>
              <td>
                <Link to={`/runs/${task.runId}`} className="font-mono text-xs text-accent hover:underline" aria-label={`Open run ${task.runId}`}>
                  {task.runId.slice(0, 8)}
                </Link>
              </td>
              <td className="text-ink-soft">{assigneeLabel(task)}</td>
              <td>
                <ApprovalStatusBadge status={task.status} />
              </td>
              <td>
                <SlaCell slaDueAt={task.slaDueAt} breached={task.slaBreached} />
              </td>
              <td>
                {readOnly ? (
                  teamMode?.mineIds ? <span className="text-xs text-ink-muted" data-testid={`someone-else-${task.taskId}`}>Assigned to someone else</span> : null
                ) : (
                <button
                  type="button"
                  aria-label={`Review approval: ${task.nodeName}`}
                  className="btn-secondary btn-sm"
                  disabled={task.status !== 'Pending' || !canResolve}
                  onClick={() => setOpenTaskId(task.taskId)}
                >
                  Review
                </button>
                )}
              </td>
            </tr>
            );
          })}
        </tbody>
      </table>
      <Pager paging={paging} label={teamMode ? 'Team approvals pages' : 'Pending approvals pages'} />

      {openTask && (
        <ApprovalResolveDialog
          task={openTask}
          outcome={outcomes[openTask.taskId]}
          onResolve={onResolve}
          onClose={closeDialog}
        />
      )}
    </>
  );
}
