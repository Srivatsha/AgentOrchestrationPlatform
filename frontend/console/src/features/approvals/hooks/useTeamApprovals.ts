/**
 * File: useTeamApprovals.ts
 * One hook, one concern: the inbox's Team view. It lists ONE server page of the team's pending approvals (`scope=team`: every
 * workflow in projects the caller can reach, plus the caller's own; the page and size live in the URL as `team-page` and
 * `team-pageSize`) and, separately, the ids of the tasks the caller may decide (the ordinary "mine" list). A team row whose id
 * is not in that set is shown read-only: the server answers 404 for its detail to anyone who is not an assignee, so offering
 * Review would only lead to a dead end. Nothing about assignment is guessed on the client.
 */
import { useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { ApiError } from '@/shared/api/errors';
import type { ApprovalListFilter, ApprovalTask } from '@/shared/api/types';
import type { Paging } from '@/shared/ui/Pager';
import { usePagedQuery } from '@/shared/hooks/usePagedQuery';

/** What {@link useTeamApprovals} returns. */
export interface UseTeamApprovalsResult {
  /** The team tasks of the current page. */
  tasks: ApprovalTask[];
  /** The state the shared Pager renders and controls. */
  paging: Paging;
  /** Ids of the pending tasks the caller can decide; null until that list has loaded (or when it failed). */
  mineIds: ReadonlySet<string> | null;
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
}

/**
 * Loads the team page and the caller's own task ids.
 * @param enabled True only while the Team view is open (nothing is requested otherwise).
 * @param filter Optional project narrowing for the team page; changing it returns the list to page 1.
 * @returns The page rows, Pager state, the resolvable id set, loading and error state, and refresh.
 * @remarks
 * Steps:
 * 1. Page the team list with `listPendingTasksPage(page, size, 'team')` under the `team-` URL prefix.
 * 2. Load the caller's own pending tasks once per open (and per refresh) and keep their ids; a failure leaves the set null,
 *    so every row stays read-only rather than offering an action that may 404.
 */
export function useTeamApprovals(enabled: boolean, filter?: ApprovalListFilter): UseTeamApprovalsResult {
  const { approvalClient } = useClients();
  const query = usePagedQuery<ApprovalTask>((page, pageSize) => approvalClient.listPendingTasksPage(page, pageSize, 'team', filter), [approvalClient, JSON.stringify(filter ?? null)], {
    enabled,
    resetKey: JSON.stringify(filter ?? null),
    paramPrefix: 'team-',
    failureMessage: 'Failed to load team approvals.',
  });
  const [mineIds, setMineIds] = useState<ReadonlySet<string> | null>(null);
  const [mineTick, setMineTick] = useState(0);

  useEffect(() => {
    if (!enabled) return undefined;
    let cancelled = false;
    approvalClient
      .listPendingTasks('')
      .then((rows) => {
        if (!cancelled) setMineIds(new Set(rows.map((t) => t.taskId)));
      })
      .catch(() => {
        if (!cancelled) setMineIds(null);
      });
    return () => {
      cancelled = true;
    };
  }, [approvalClient, enabled, mineTick]);

  /** Reloads both the team page and the caller's own ids. */
  function refresh(): void {
    query.refresh();
    setMineTick((n) => n + 1);
  }

  return { tasks: query.items, paging: query.paging, mineIds, isLoading: query.isLoading, error: query.error, refresh };
}
