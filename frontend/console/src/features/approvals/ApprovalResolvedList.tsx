/**
 * File: ApprovalResolvedList.tsx
 * The inbox's Resolved view: a dense table of closed approvals with what a person audits afterwards,
 * namely the decision, who decided, their comment, and when. A task closed because its run was
 * cancelled has no decision and says so ("Closed with the run").
 */
import { Link } from 'react-router-dom';
import { ApprovalStatusBadge } from '@/shared/ui/StatusBadge';
import { WorkflowNameWithProject } from '@/shared/ui/WorkflowNameWithProject';
import { outcomeLabel, workflowLabel } from './approvalFormat';
import type { ApprovalTask } from '@/shared/api/types';
import { Pager, type Paging } from '@/shared/ui/Pager';

/** Props for the resolved list. */
export interface ApprovalResolvedListProps {
  /** The rows of the current server page. */
  tasks: ApprovalTask[];
  /** The Pager state of the server-paged list (page, size and the server's total). */
  paging: Paging;
}

/**
 * Renders the resolved-approvals table.
 * @param props The closed tasks of the current page, newest first, and the Pager state.
 * @returns The table, or "No completed approvals yet." when there are none.
 */
export function ApprovalResolvedList({ tasks, paging }: ApprovalResolvedListProps) {
  if (tasks.length === 0) {
    return <p className="text-ink-soft text-sm p-4">No completed approvals yet.</p>;
  }

  return (
    <>
    <table className="data-table">
      <caption className="sr-only">Resolved approval tasks</caption>
      <thead>
        <tr>
          <th scope="col">Step</th>
          <th scope="col">Workflow</th>
          <th scope="col">Run</th>
          <th scope="col">Outcome</th>
          <th scope="col">Resolved by</th>
          <th scope="col">Comment</th>
          <th scope="col">Resolved at</th>
        </tr>
      </thead>
      <tbody>
        {tasks.map((task) => (
          <tr key={task.taskId} data-testid={`resolved-row-${task.taskId}`}>
            <td className="text-ink">{task.nodeName}</td>
            <td className="text-ink-soft">
              <WorkflowNameWithProject name={workflowLabel(task)} projectName={task.projectName} />
            </td>
            <td>
              <Link to={`/runs/${task.runId}`} className="font-mono text-xs text-accent hover:underline" aria-label={`Open run ${task.runId}`}>
                {task.runId.slice(0, 8)}
              </Link>
            </td>
            <td>
              <span className="mr-2 text-ink">{outcomeLabel(task)}</span>
              <ApprovalStatusBadge status={task.status} />
            </td>
            <td className="text-ink-soft">{task.resolvedByName ?? '—'}</td>
            <td className="max-w-xs truncate text-ink-soft" title={task.comment ?? undefined}>
              {task.comment ?? '—'}
            </td>
            <td className="text-ink-soft">{task.resolvedAt ? task.resolvedAt.toLocaleString() : '—'}</td>
          </tr>
        ))}
      </tbody>
    </table>
    <Pager paging={paging} label="Resolved approvals pages" />
    </>
  );
}
