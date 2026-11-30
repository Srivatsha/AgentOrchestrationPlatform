/**
 * File: ApprovalInboxPage.tsx
 * The approval inbox: what is waiting on a person, and what was completed. The views are held in the URL
 * (no `?view=` means Inbox; `?view=team`, `?view=links`, `?view=completed`) so a refresh or a shared link lands on the same one.
 * Inbox shows the step, workflow and version, run link, real assignee and SLA, and a Review dialog
 * with the run's input and the preceding output. Completed shows decision, resolver, comment and time.
 * Every failure is shown honestly and by kind (no permission, already handled, gone, other); whether a
 * person may decide is the server's call, the page never guesses it.
 *
 * Updated 2026-11-25 (polish part 3): the tabs sit in the header band; the first is "Waiting for me" (was Pending). Updated 2026-11-25 (polish final): a "Team" tab (`?view=team`) lists the pending tasks of every workflow in projects the
 * caller can reach (`scope=team`). Rows the caller cannot decide are read-only with the note "Assigned to someone else".
 * Updated 2026-11-08 (build-console-design-system): uses PageHeader, Toolbar and the shared Tabs (still `?view=`).
 * Updated 2026-11-08 (build-console-design-system review): Tabs are controlled so the URL matches the old behaviour: Pending clears all params, Resolved sets only ?view=resolved.
 * Updated 2026-11-08 (build-user-docs): the page header has a "?" link to this area's guide section (`/help/approvals`).
 * Updated 2026-11-29 (approval summary, owner): four summary cards sit above the tabs (Inbox, Overdue (past SLA), Due in 24 h, Completed this week with the average decision time) and a
 * Project filter (`?projectId=`, absent = All projects) scopes the cards, the tab badges and the lists together; the left-menu badge stays All projects. A card opens its tab with a filter
 * (`?filter=overdue|due24h` on the Inbox, `?filter=week` on Completed) shown as a removable chip. A project the caller cannot reach answers 404 and is shown as "not found".
 * Updated 2026-11-29 (approval counts, owner): the tabs are Inbox (was "Waiting for me"), Team, Project links and Completed (was "Decided"); the URL keys follow
 * (`?view=completed`; the old `?view=resolved` and `?view=pending` still work and are rewritten to the new ones). Each tab except Completed shows the number of items
 * waiting that the signed-in user can act on (hidden at zero), from the shared `useApprovalCounts` (30 s refresh, and right after a decision here).
 * Updated 2026-11-26 (build-project-connections A8): a "Project links" tab (`?view=links`) lists project link requests waiting for a second person; it is offered only to people who hold `connectors.publish`, and `?view=links` without it falls back to Inbox.
 */
import { useCallback, useEffect, useMemo, useState } from 'react';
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
import { useApprovalCounts } from './counts/ApprovalCountsProvider';
import { ApprovalSummaryCards, type SummaryFilter } from './summary/ApprovalSummaryCards';
import { useApprovalSummary } from './summary/useApprovalSummary';
import { useProjectScope, PROJECT_SCOPE_PARAM } from '@/features/projects/useProjectScope';
import { useProjects } from '@/shared/hooks/useProjects';
import type { ApprovalListFilter } from '@/shared/api/types';
import type { ApiError } from '@/shared/api/errors';

/** The views the inbox offers. */
type InboxView = 'inbox' | 'team' | 'completed' | 'links';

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
 * 1. Read the active view from `?view=` (`completed`, `team`, `links`; anything else means Inbox). The old values `resolved` and `pending` are rewritten to `completed` and
 *    nothing (replacing the history entry). The shared `Tabs` is controlled by it, and choosing Inbox clears every parameter while the others set only `?view=<id>`.
 * 2. Load only the active view's list (Inbox on mount, Completed when its tab is opened).
 * 3. After a decision is recorded or found already recorded (in a task or a project link), reload the list and the shared counts.
 * 4. Show each tab's waiting count from the shared counts; Completed has none, and zero shows nothing.
 */
export function ApprovalInboxPage() {
  const { session } = useAuth();
  const [params, setParams] = useSearchParams();
  const viewParam = params.get('view');
  const canSeeLinks = useHasPermission(PERMISSIONS.connectorsPublish);
  const [linksRefresh, setLinksRefresh] = useState(0);
  const { refresh: refreshNavCounts } = useApprovalCounts();
  const { projectId, setProjectId } = useProjectScope();
  const { projects } = useProjects();
  const canResolveApprovals = useHasPermission(PERMISSIONS.approvalsResolve);
  const { summary, notFound, weekStart, refresh: refreshSummary } = useApprovalSummary(projectId, canResolveApprovals);
  /** Reads the summary (cards and tab badges) and the left-menu count again. */
  const refreshCounts = useCallback(() => {
    refreshSummary();
    refreshNavCounts();
  }, [refreshSummary, refreshNavCounts]);
  const view: InboxView = viewParam === 'completed' || viewParam === 'resolved' ? 'completed' : viewParam === 'team' ? 'team' : viewParam === 'links' && canSeeLinks ? 'links' : 'inbox';

  // Old links keep working: ?view=resolved becomes ?view=completed and ?view=pending drops to the plain Inbox address.
  useEffect(() => {
    if (viewParam === 'resolved' || viewParam === 'pending' || viewParam === 'inbox') {
      const next = new URLSearchParams(params);
      if (viewParam === 'resolved') next.set('view', 'completed');
      else next.delete('view');
      setParams(next, { replace: true });
    }
  }, [viewParam, params, setParams]);

  // The card filter held in the URL: sla on the Inbox, "this week" on Completed; anything else is ignored.
  const filterParam = params.get('filter');
  const slaFilter = view === 'inbox' && (filterParam === 'overdue' || filterParam === 'due24h') ? filterParam : undefined;
  const weekFilter = view === 'completed' && filterParam === 'week';
  const weekSince = weekStart.toISOString();
  const inboxFilter = useMemo<ApprovalListFilter | undefined>(() => (projectId || slaFilter ? { projectId, sla: slaFilter } : undefined), [projectId, slaFilter]);
  const teamFilter = useMemo<ApprovalListFilter | undefined>(() => (projectId ? { projectId } : undefined), [projectId]);
  const completedFilter = useMemo<ApprovalListFilter | undefined>(() => (projectId || weekFilter ? { projectId, since: weekFilter ? weekSince : undefined } : undefined), [projectId, weekFilter, weekSince]);

  // The Gateway scopes the pending list to the caller; the id is only the spec's call shape.
  const pending = useApprovalTasks(session && view === 'inbox' ? session.userId : null, inboxFilter);
  const resolved = useResolvedApprovals(Boolean(session) && view === 'completed', completedFilter);
  const team = useTeamApprovals(Boolean(session) && view === 'team', teamFilter);
  const { resolve: resolveTask, outcomes } = useResolveApproval(pending.setTasks);

  /** Records a decision, then reads the counts again so every badge drops at once. */
  const resolve = useCallback(
    async (...args: Parameters<typeof resolveTask>) => {
      await resolveTask(...args);
      refreshCounts();
    },
    [resolveTask, refreshCounts],
  );
  /** Reloads the Inbox list and the counts after the dialog closes on a decision. */
  function inboxDecided() {
    pending.refresh();
    refreshCounts();
  }
  /** Reloads the Team list and the counts after the dialog closes on a decision. */
  function teamDecided() {
    team.refresh();
    refreshCounts();
  }

  const active = view === 'inbox' || view === 'links' ? pending : view === 'team' ? team : resolved;
  const badge = (n: number | undefined, noun: string) => (n && n > 0 ? { count: n, countLabel: `${n} ${noun}` } : {});

  /** Switches view by rewriting `?view=` (keeping only the project scope), replacing the history entry so Back leaves the inbox. */
  function selectView(next: InboxView) {
    const kept = new URLSearchParams();
    if (projectId) kept.set(PROJECT_SCOPE_PARAM, projectId);
    if (next !== 'inbox') kept.set('view', next);
    setParams(kept, { replace: true });
  }

  /** Opens the tab a summary card belongs to, with the card's filter (the project scope is kept). */
  function chooseCard(choice: SummaryFilter | 'inbox') {
    const kept = new URLSearchParams();
    if (projectId) kept.set(PROJECT_SCOPE_PARAM, projectId);
    if (choice === 'week') kept.set('view', 'completed');
    if (choice !== 'inbox') kept.set('filter', choice);
    setParams(kept, { replace: true });
  }

  /** Removes the card filter chip, leaving the same tab unfiltered. */
  function clearFilter() {
    const next = new URLSearchParams(params);
    next.delete('filter');
    setParams(next, { replace: true });
  }

  const chipText = slaFilter === 'overdue' ? 'Overdue (past SLA)' : slaFilter === 'due24h' ? 'Due in 24 h' : weekFilter ? 'Completed this week' : null;
  const activeCard: SummaryFilter | 'inbox' | null = view === 'inbox' ? (slaFilter ?? 'inbox') : weekFilter ? 'week' : null;

  return (
    <div className="flex flex-col">
      <PageHeader
        help="approvals"
        title="Approvals"
        subtitle="Decisions waiting for a person, with the deadline for each. Open one to approve or reject it."
        actions={
          <Toolbar label="Inbox actions">
            <label className="flex items-center gap-2 text-sm text-ink-soft">
              Project
              <select
                aria-label="Project"
                className="field-input py-1 text-sm"
                value={projectId && projects.some((p) => p.projectId === projectId) ? projectId : projectId && notFound ? '' : projectId ?? ''}
                onChange={(e) => setProjectId(e.target.value || null)}
              >
                <option value="">All projects</option>
                {projects.map((p) => (
                  <option key={p.projectId} value={p.projectId}>
                    {p.name}
                  </option>
                ))}
              </select>
            </label>
            <Button
              onClick={() => {
                refreshCounts();
                if (view === 'links') setLinksRefresh((n) => n + 1);
                else active.refresh();
              }}
            >
              Refresh
            </Button>
          </Toolbar>
        }
        tabs={
          <>
          <ApprovalSummaryCards summary={summary} active={activeCard} onChoose={chooseCard} />
          <Tabs
            label="Approval views"
            value={view}
            onChange={(id) => selectView(id as InboxView)}
            tabs={[
              { id: 'inbox', label: 'Inbox', ...badge(summary?.inbox, 'waiting') },
              { id: 'team', label: 'Team', ...badge(summary?.team, 'waiting') },
              ...(canSeeLinks ? [{ id: 'links', label: 'Project links', ...badge(summary?.links, 'waiting') }] : []),
              { id: 'completed', label: 'Completed' },
            ]}
          />
          </>
        }
      />

      {(notFound || (projectId && active.error?.kind === 'not-found')) && (
        <p className="mb-3 text-sm text-danger" role="alert" data-testid="project-not-found">
          That project was not found, or you cannot reach it.{' '}
          <button type="button" className="underline" onClick={() => setProjectId(null)}>
            Show all projects
          </button>
        </p>
      )}
      {chipText && (
        <p className="mb-3 flex items-center gap-2 text-sm text-ink-soft">
          Showing:
          <span data-testid="filter-chip" className="inline-flex items-center gap-1 rounded-full bg-surface-2 px-2 py-0.5 font-medium text-ink">
            {chipText}
            <button type="button" aria-label={`Remove filter: ${chipText}`} className="rounded-full px-1 text-ink-soft hover:text-ink" onClick={clearFilter}>
              ×
            </button>
          </span>
        </p>
      )}
      {view === 'links' && <ProjectLinksApprovalsTab refreshToken={linksRefresh} onDecided={refreshCounts} projectId={projectId} />}
      {view !== 'links' && active.isLoading && <p className="text-ink-soft text-sm">Loading approvals…</p>}
      {view !== 'links' && active.error && !(projectId && active.error.kind === 'not-found') && (
        <p className="text-danger text-sm" role="alert">
          {listErrorText(active.error)}
        </p>
      )}
      {view !== 'links' && !active.error && (!active.isLoading || active.tasks.length > 0) && (
        <div className="table-card">
          {view === 'inbox' ? (
            <ApprovalTaskList tasks={pending.tasks} paging={pending.paging} outcomes={outcomes} onResolve={resolve} onDecided={inboxDecided} />
          ) : view === 'team' ? (
            <ApprovalTaskList tasks={team.tasks} paging={team.paging} outcomes={outcomes} onResolve={resolve} onDecided={teamDecided} teamMode={{ mineIds: team.mineIds }} />
          ) : (
            <ApprovalResolvedList tasks={resolved.tasks} paging={resolved.paging} />
          )}
        </div>
      )}
    </div>
  );
}
