/**
 * File: ApprovalInboxPage.tsx
 * The approval inbox: what is waiting on a person, and what was decided. Two views held in the URL
 * (`?view=pending` default, `?view=resolved`) so a refresh or a shared link lands on the same one.
 * Pending shows the step, workflow and version, run link, real assignee and SLA, and a Review dialog
 * with the run's input and the preceding output. Resolved shows decision, resolver, comment and time.
 * Every failure is shown honestly and by kind (no permission, already handled, gone, other); whether a
 * person may decide is the server's call, the page never guesses it.
 *
 * Updated 2026-11-25 (polish part 3): the tabs sit in the header band; the first is "Waiting for me" (was Pending). A "Team" tab is not offered: the
 * Gateway has no assignee scope on GET /api/v1/approvals (only state=pending|resolved).
 * Updated 2026-11-08 (build-console-design-system): uses PageHeader, Toolbar and the shared Tabs (still `?view=`).
 * Updated 2026-11-08 (build-console-design-system review): Tabs are controlled so the URL matches the old behaviour: Pending clears all params, Resolved sets only ?view=resolved.
 * Updated 2026-11-08 (build-user-docs): the page header has a "?" link to this area's guide section (`/help/approvals`).
 */
import { useSearchParams } from 'react-router-dom';
import { Button, PageHeader, Tabs, Toolbar } from '@/shared/ui';
import { ApprovalTaskList } from './ApprovalTaskList';
import { ApprovalResolvedList } from './ApprovalResolvedList';
import { useApprovalTasks } from './hooks/useApprovalTasks';
import { useResolvedApprovals } from './hooks/useResolvedApprovals';
import { useResolveApproval } from './hooks/useResolveApproval';
import { useAuth } from '@/features/auth/AuthContext';
import type { ApiError } from '@/shared/api/errors';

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
 * 1. Read the active view from `?view=`; anything other than "resolved" means pending. The shared `Tabs` is controlled by it, and
 *    choosing Pending clears every parameter while Resolved sets only `?view=resolved` (replacing history entries).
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
    <div className="flex flex-col">
      <PageHeader
        help="approvals"
        title="Approvals"
        subtitle="Decisions waiting for a person, with the deadline for each. Open one to approve or reject it."
        actions={
          <Toolbar label="Inbox actions">
            <Button onClick={active.refresh}>Refresh</Button>
          </Toolbar>
        }
        tabs={
          <Tabs
            label="Approval views"
            value={view}
            onChange={(id) => selectView(id as InboxView)}
            tabs={[
              { id: 'pending', label: 'Waiting for me' },
              { id: 'resolved', label: 'Decided' },
            ]}
          />
        }
      />

      {active.isLoading && <p className="text-ink-soft text-sm">Loading approvals…</p>}
      {active.error && (
        <p className="text-danger text-sm" role="alert">
          {listErrorText(active.error)}
        </p>
      )}
      {!active.error && (!active.isLoading || active.tasks.length > 0) && (
        <div className="table-card">
          {view === 'pending' ? (
            <ApprovalTaskList tasks={pending.tasks} paging={pending.paging} outcomes={outcomes} onResolve={resolve} onDecided={pending.refresh} />
          ) : (
            <ApprovalResolvedList tasks={resolved.tasks} paging={resolved.paging} />
          )}
        </div>
      )}
    </div>
  );
}
