/**
 * File: ApprovalInboxPage.tsx
 * The approval inbox: what is waiting on a person, and what was decided. Two views held in the URL
 * (`?view=pending` default, `?view=resolved`) so a refresh or a shared link lands on the same one.
 * Pending shows the step, workflow and version, run link, real assignee and SLA, and a Review dialog
 * with the run's input and the preceding output. Resolved shows decision, resolver, comment and time.
 * Every failure is shown honestly and by kind (no permission, already handled, gone, other); whether a
 * person may decide is the server's call, the page never guesses it.
 */
import { useSearchParams } from 'react-router-dom';
import { ApprovalTaskList } from '../components/ApprovalTaskList';
import { ApprovalResolvedList } from '../components/ApprovalResolvedList';
import { useApprovalTasks } from '../hooks/useApprovalTasks';
import { useResolvedApprovals } from '../hooks/useResolvedApprovals';
import { useResolveApproval } from '../hooks/useResolveApproval';
import { useAuth } from '../auth/AuthContext';
import type { ApiError } from '../api/errors';

/** The two views the inbox offers. */
type InboxView = 'pending' | 'resolved';

/**
 * Words a failed list load.
 * @param error The failure.
 * @returns A plain message; 403 says the role cannot use approvals rather than showing a raw code.
 */
function listErrorText(error: ApiError): string {
  return error.kind === 'forbidden' ? 'You do not have permission to view approvals.' : error.message;
}

/**
 * Renders the approval inbox page.
 * @returns The page element with explicit loading, empty, error and permission-denied states.
 * @remarks
 * Steps:
 * 1. Read the active view from `?view=`; anything other than "resolved" means pending.
 * 2. Load only the active view's list (pending on mount, resolved when its tab is opened).
 * 3. After a decision is recorded or found already recorded, reload the pending list.
 */
export function ApprovalInboxPage() {
  const { session } = useAuth();
  const [params, setParams] = useSearchParams();
  const view: InboxView = params.get('view') === 'resolved' ? 'resolved' : 'pending';

  // The Gateway scopes the pending list to the caller; the id is only the spec's call shape.
  const pending = useApprovalTasks(session && view === 'pending' ? session.userId : null);
  const resolved = useResolvedApprovals(Boolean(session) && view === 'resolved');
  const { resolve, outcomes } = useResolveApproval(pending.setTasks);

  const active = view === 'pending' ? pending : resolved;

  /** Switches view by rewriting `?view=`, replacing the history entry so Back leaves the inbox. */
  function selectView(next: InboxView) {
    setParams(next === 'pending' ? {} : { view: next }, { replace: true });
  }

  return (
    <div className="flex flex-col gap-4">
      <div className="flex items-center justify-between">
        <h1 className="text-xl font-display font-semibold text-ink">Approval inbox</h1>
        <button
          type="button"
          onClick={active.refresh}
          className="rounded-sm border border-border px-3 py-1.5 text-sm text-ink-soft hover:bg-surface-2"
        >
          Refresh
        </button>
      </div>

      <div role="tablist" aria-label="Approval views" className="flex gap-1 border-b border-line">
        {(['pending', 'resolved'] as const).map((v) => (
          <button
            key={v}
            type="button"
            role="tab"
            aria-selected={view === v}
            className={`-mb-px border-b-2 px-3 py-1.5 text-sm font-medium ${
              view === v ? 'border-accent text-accent' : 'border-transparent text-ink-soft hover:text-ink'
            }`}
            onClick={() => selectView(v)}
          >
            {v === 'pending' ? 'Pending' : 'Resolved'}
          </button>
        ))}
      </div>

      {active.isLoading && <p className="text-ink-soft text-sm">Loading approvals…</p>}
      {active.error && (
        <p className="text-danger text-sm" role="alert">
          {listErrorText(active.error)}
        </p>
      )}
      {!active.isLoading && !active.error && (
        <div className="rounded-md border border-line bg-surface overflow-hidden">
          {view === 'pending' ? (
            <ApprovalTaskList tasks={pending.tasks} outcomes={outcomes} onResolve={resolve} onDecided={pending.refresh} />
          ) : (
            <ApprovalResolvedList tasks={resolved.tasks} />
          )}
        </div>
      )}
    </div>
  );
}
