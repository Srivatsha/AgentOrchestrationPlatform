/**
 * File: ApprovalInboxPage.tsx
 * The approval inbox: what is waiting on a person, and what was decided. Two views held in the URL
 * (`?view=pending` default, `?view=resolved`) so a refresh or a shared link lands on the same one.
 * Pending shows the step, workflow and version, run link, real assignee and SLA, and a Review dialog
 * with the run's input and the preceding output. Resolved shows decision, resolver, comment and time.
 * Every failure is shown honestly and by kind (no permission, already handled, gone, other); whether a
 * person may decide is the server's call, the page never guesses it.
 *
 * Updated 2026-11-25 (polish part 3): the tabs sit in the header band; the first is "Waiting for me" (was Pending). Updated 2026-11-25 (polish final): a "Team" tab (`?view=team`) lists the pending tasks of every workflow in projects the
 * caller can reach (`scope=team`). Rows the caller cannot decide are read-only with the note "Assigned to someone else".
 * Updated 2026-11-08 (build-console-design-system): uses PageHeader, Toolbar and the shared Tabs (still `?view=`).
 * Updated 2026-11-08 (build-console-design-system review): Tabs are controlled so the URL matches the old behaviour: Pending clears all params, Resolved sets only ?view=resolved.
 * Updated 2026-11-08 (build-user-docs): the page header has a "?" link to this area's guide section (`/help/approvals`).
 * Updated 2026-11-26 (build-project-connections A8): a "Project links" tab (`?view=links`) lists project link requests waiting for a second person; it is offered only to people who hold `connectors.publish`, and `?view=links` without it falls back to Waiting for me.
 */
import { useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { Button, PageHeader, Tabs, Toolbar } from '@/shared/ui';
import { ApprovalTaskList } from './ApprovalTaskList';
import { ApprovalResolvedList } from './ApprovalResolvedList';
import { useApprovalTasks } from './hooks/useApprovalTasks';
import { useTeamApprovals } from './hooks/useTeamApprovals';
import { useResolvedApprovals } from './hooks/useResolvedApprovals';
import { useResolveApproval } from './hooks/useResolveApproval';
import { useAuth } from '@/features/auth/AuthContext';
import { PERMISSIONS, useHasPermission } from '@/features/auth/permissions';
import { ProjectLinksApprovalsTab } from './ProjectLinksApprovalsTab';
import type { ApiError } from '@/shared/api/errors';

/** The views the inbox offers. */
type InboxView = 'pending' | 'team' | 'resolved' | 'links';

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
 * 1. Read the active view from `?view=` (`resolved`, `team`; anything else means pending). The shared `Tabs` is controlled by it, and
 *    choosing Pending clears every parameter while Resolved and Team set only `?view=resolved` / `?view=team` (replacing history entries).
 * 2. Load only the active view's list (pending on mount, resolved when its tab is opened).
 * 3. After a decision is recorded or found already recorded, reload the pending list.
 */
export function ApprovalInboxPage() {
  const { session } = useAuth();
  const [params, setParams] = useSearchParams();
  const viewParam = params.get('view');
  const canSeeLinks = useHasPermission(PERMISSIONS.connectorsPublish);
  const [linksRefresh, setLinksRefresh] = useState(0);
  const view: InboxView = viewParam === 'resolved' ? 'resolved' : viewParam === 'team' ? 'team' : viewParam === 'links' && canSeeLinks ? 'links' : 'pending';

  // The Gateway scopes the pending list to the caller; the id is only the spec's call shape.
  const pending = useApprovalTasks(session && view === 'pending' ? session.userId : null);
  const resolved = useResolvedApprovals(Boolean(session) && view === 'resolved');
  const team = useTeamApprovals(Boolean(session) && view === 'team');
  const { resolve, outcomes } = useResolveApproval(pending.setTasks);

  const active = view === 'pending' || view === 'links' ? pending : view === 'team' ? team : resolved;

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
            <Button onClick={view === 'links' ? () => setLinksRefresh((n) => n + 1) : active.refresh}>Refresh</Button>
          </Toolbar>
        }
        tabs={
          <Tabs
            label="Approval views"
            value={view}
            onChange={(id) => selectView(id as InboxView)}
            tabs={[
              { id: 'pending', label: 'Waiting for me' },
              { id: 'team', label: 'Team' },
              { id: 'resolved', label: 'Decided' },
              ...(canSeeLinks ? [{ id: 'links', label: 'Project links' }] : []),
            ]}
          />
        }
      />

      {view === 'links' && <ProjectLinksApprovalsTab refreshToken={linksRefresh} />}
      {view !== 'links' && active.isLoading && <p className="text-ink-soft text-sm">Loading approvals…</p>}
      {view !== 'links' && active.error && (
        <p className="text-danger text-sm" role="alert">
          {listErrorText(active.error)}
        </p>
      )}
      {view !== 'links' && !active.error && (!active.isLoading || active.tasks.length > 0) && (
        <div className="table-card">
          {view === 'pending' ? (
            <ApprovalTaskList tasks={pending.tasks} paging={pending.paging} outcomes={outcomes} onResolve={resolve} onDecided={pending.refresh} />
          ) : view === 'team' ? (
            <ApprovalTaskList tasks={team.tasks} paging={team.paging} outcomes={outcomes} onResolve={resolve} onDecided={team.refresh} teamMode={{ mineIds: team.mineIds }} />
          ) : (
            <ApprovalResolvedList tasks={resolved.tasks} paging={resolved.paging} />
          )}
        </div>
      )}
    </div>
  );
}
