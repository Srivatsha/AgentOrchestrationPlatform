/**
 * File: useDashboardLists.ts
 * Loads the three short lists the Dashboard cards show, from clients the Console already has: the latest runs,
 * the latest failed runs (both follow the selected project and the period, through the run list's own `from`
 * filter), and the first page of pending approvals (tenant-wide: the approvals list has no project or period filter).
 * Each list fails on its own, so one 403 or outage leaves the other cards working.
 */
import { useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import type { ApprovalTask, RunSummary } from '@/shared/api/types';

/** How many rows each card shows. */
export const DASHBOARD_LIST_SIZE = 5;

/** One list's state: items when loaded, `failed` when its call was refused or broke. */
export interface ListState<T> {
  items: T[];
  isLoading: boolean;
  failed: boolean;
}

/** What the Dashboard cards read. */
export interface DashboardLists {
  recentRuns: ListState<RunSummary>;
  failedRuns: ListState<RunSummary>;
  pendingApprovals: ListState<ApprovalTask> & { total: number };
}

const empty = <T,>(): ListState<T> => ({ items: [], isLoading: true, failed: false });

/**
 * Loads the card lists.
 * @param windowDays The period in days; runs started before now minus this are left out.
 * @param projectId The selected project for the two run lists, or null for all.
 * @param refreshToken Changing it reloads (the page's Refresh button).
 * @returns The three lists.
 * @remarks
 * Steps:
 * 1. Work out the window start (now minus the period) as an ISO time.
 * 2. Ask for page one of recent runs and of Failed runs in that window and project, and the first approvals page.
 * 3. Settle each independently; ignore results that arrive after the inputs changed.
 */
export function useDashboardLists(windowDays: number, projectId: string | null, refreshToken: number): DashboardLists {
  const { workflowRunReadClient, approvalClient } = useClients();
  const [recentRuns, setRecent] = useState<ListState<RunSummary>>(empty);
  const [failedRuns, setFailed] = useState<ListState<RunSummary>>(empty);
  const [pendingApprovals, setApprovals] = useState<ListState<ApprovalTask> & { total: number }>({ ...empty<ApprovalTask>(), total: 0 });

  useEffect(() => {
    let cancelled = false;
    const from = new Date(Date.now() - windowDays * 24 * 60 * 60 * 1000).toISOString();
    setRecent(empty());
    setFailed(empty());
    setApprovals({ ...empty<ApprovalTask>(), total: 0 });

    workflowRunReadClient
      .listRuns(null, DASHBOARD_LIST_SIZE, { projectId, from })
      .then((page) => !cancelled && setRecent({ items: page.items, isLoading: false, failed: false }))
      .catch(() => !cancelled && setRecent({ items: [], isLoading: false, failed: true }));
    workflowRunReadClient
      .listRuns(null, DASHBOARD_LIST_SIZE, { projectId, from, status: 'Failed' })
      .then((page) => !cancelled && setFailed({ items: page.items, isLoading: false, failed: false }))
      .catch(() => !cancelled && setFailed({ items: [], isLoading: false, failed: true }));
    approvalClient
      .listPendingTasksPage(1, DASHBOARD_LIST_SIZE)
      .then((page) => !cancelled && setApprovals({ items: page.items, total: page.totalCount, isLoading: false, failed: false }))
      .catch(() => !cancelled && setApprovals({ items: [], total: 0, isLoading: false, failed: true }));

    return () => {
      cancelled = true;
    };
  }, [workflowRunReadClient, approvalClient, windowDays, projectId, refreshToken]);

  return { recentRuns, failedRuns, pendingApprovals };
}
