/**
 * File: ApprovalTaskList.tsx
 * The task inbox's dense table, with the SLA deadline always visible in its own column (never
 * buried behind a click) per this chunk's AX requirement for paused/waiting work. Opens
 * `ApprovalResolveDialog` for the row being acted on; the table itself owns no resolve logic.
 */
import { useState } from 'react';
import { ApprovalStatusBadge } from './StatusBadge';
import { ApprovalResolveDialog } from './ApprovalResolveDialog';
import type { ApprovalDecision, ApprovalTask } from '../api/types';
import type { ResolveOutcome } from '../hooks/useResolveApproval';

/** Minutes remaining until a deadline; negative means overdue. */
function minutesUntil(date: Date): number {
  return Math.round((date.getTime() - Date.now()) / 60_000);
}

/** Renders an SLA cell, calling out overdue tasks in the danger color rather than leaving them
 * looking identical to a comfortably-on-time one. */
function SlaCell({ slaDueAt }: { slaDueAt: Date | null }) {
  if (!slaDueAt) {
    return <span className="text-ink-muted">{'—'}</span>;
  }
  const minutes = minutesUntil(slaDueAt);
  const overdue = minutes < 0;
  const abs = Math.abs(minutes);
  const label = overdue
    ? `overdue by ${Math.floor(abs / 60)}h ${abs % 60}m`
    : `due in ${Math.floor(abs / 60)}h ${abs % 60}m`;
  return <span className={overdue ? 'text-danger font-medium' : 'text-ink-soft'}>{label}</span>;
}

/** Props for the task list. */
export interface ApprovalTaskListProps {
  tasks: ApprovalTask[];
  outcomes: Record<string, ResolveOutcome>;
  onResolve(taskId: string, decision: ApprovalDecision, comment?: string): void;
}

/** Renders the pending-approvals table with per-row resolve actions. */
export function ApprovalTaskList({ tasks, outcomes, onResolve }: ApprovalTaskListProps) {
  const [openTaskId, setOpenTaskId] = useState<string | null>(null);
  const openTask = tasks.find((t) => t.taskId === openTaskId) ?? null;

  if (tasks.length === 0) {
    return <p className="text-ink-soft text-sm p-4">No pending approvals.</p>;
  }

  return (
    <>
      <table className="data-table">
        <caption className="sr-only">Pending approval tasks</caption>
        <thead>
          <tr>
            <th scope="col">Reason</th>
            <th scope="col">Run</th>
            <th scope="col">Status</th>
            <th scope="col">SLA</th>
            <th scope="col">
              <span className="sr-only">Actions</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {tasks.map((task) => (
            <tr key={task.taskId}>
              <td className="text-ink">{task.reason}</td>
              <td className="font-mono text-xs text-ink-soft">{task.runId}</td>
              <td>
                <ApprovalStatusBadge status={task.status} />
              </td>
              <td>
                <SlaCell slaDueAt={task.slaDueAt} />
              </td>
              <td>
                <button
                  type="button"
                  aria-label={`Resolve approval: ${task.reason}`}
                  className="rounded-sm border border-accent px-2 py-1 text-xs font-medium text-accent hover:bg-accent-tint disabled:opacity-50"
                  disabled={task.status === 'Resolved'}
                  onClick={() => setOpenTaskId(task.taskId)}
                >
                  Resolve
                </button>
              </td>
            </tr>
          ))}
        </tbody>
      </table>

      {openTask && (
        <ApprovalResolveDialog
          task={openTask}
          outcome={outcomes[openTask.taskId]}
          onResolve={onResolve}
          onClose={() => setOpenTaskId(null)}
        />
      )}
    </>
  );
}
