/**
 * File: ApprovalInboxPage.tsx
 * MOCK-BACKED list, REAL resolve: `listPendingTasks` is intercepted by MSW (the gateway has no
 * list-pending-approvals endpoint at all -- see `.claude/build-status.md`'s `build-console-ui`
 * row and its 2026-10-01 Escalation log entry), but `resolve`
 * always calls the real `POST /api/v1/approvals/{taskId}/resolve`, which is wired to
 * `UnavailableApprovalTaskService` and genuinely returns 503 today. That 503 surfaces here as an
 * honest error on the task row, never as a faked success -- per this chunk's instruction that a
 * failed real call must never silently fall back to mock data.
 */
import { ApprovalTaskList } from '../components/ApprovalTaskList';
import { useApprovalTasks } from '../hooks/useApprovalTasks';
import { useResolveApproval } from '../hooks/useResolveApproval';
import { useAuth } from '../auth/AuthContext';

/**
 * Renders the approval inbox page: the pending-task list plus per-task resolve controls and
 * their outcomes.
 * @returns The page element. Guarantees the caller a self-contained view -- task fetching lives
 * in `useApprovalTasks`, and resolve/outcome state lives in `useResolveApproval`, so the router
 * never needs to thread approval state through.
 */
export function ApprovalInboxPage() {
  const { session } = useAuth();
  // See RunDetailPage's own header for why this is fixed to "dev-approver" rather than the
  // signed-in user id in this dev/mock environment.
  const { tasks, isLoading, error, refresh, setTasks } = useApprovalTasks(session ? 'dev-approver' : null);
  const { resolve, outcomes } = useResolveApproval(setTasks);

  return (
    <div className="flex flex-col gap-4">
      <div className="flex items-center justify-between">
        <h1 className="text-xl font-display font-semibold text-ink">Approval inbox</h1>
        <button
          type="button"
          onClick={refresh}
          className="rounded-sm border border-border px-3 py-1.5 text-sm text-ink-soft hover:bg-surface-2"
        >
          Refresh
        </button>
      </div>

      <p className="text-xs text-ink-muted" role="note">
        This list is backed by a mock -- the gateway has no pending-approvals endpoint yet. Resolving a task DOES
        call the real gateway, which currently returns 503 (its approvals backing service isn't wired up) -- that
        error, when it happens, is shown below, never silently hidden.
      </p>

      {isLoading && <p className="text-ink-soft text-sm">Loading approvals…</p>}
      {error && (
        <p className="text-danger text-sm" role="alert">
          {error.message}
        </p>
      )}
      {!isLoading && !error && (
        <div className="rounded-md border border-line bg-surface overflow-hidden">
          <ApprovalTaskList tasks={tasks} outcomes={outcomes} onResolve={resolve} />
        </div>
      )}
    </div>
  );
}
