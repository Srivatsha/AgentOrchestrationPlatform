/**
 * File: useApprovalTasks.ts
 * One hook, one concern: lists ONE server page of the pending approval tasks the caller may resolve
 * (build-console-pagination). The page and page size live in the URL (`pending-page`, `pending-pageSize`); every change asks the
 * Gateway for exactly that page and the returned `totalCount` feeds the shared Pager. Resolution itself is
 * `useResolveApproval`'s job (kept separate so a read-only inbox view never has to import resolve's optimistic-update machinery).
 */
import type { Dispatch, SetStateAction } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { ApprovalListFilter, ApprovalTask } from '@/shared/api/types';
import type { Paging } from '@/shared/ui/Pager';
import { usePagedQuery } from '@/shared/hooks/usePagedQuery';

/** The state `useApprovalTasks` exposes to the task-inbox view. */
export interface UseApprovalTasksResult {
  /** The tasks of the current page. */
  tasks: ApprovalTask[];
  /** Pending tasks across all pages, as the server counted them for this caller. */
  totalCount: number;
  /** The state the shared Pager renders and controls. */
  paging: Paging;
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
  /** Lets `useResolveApproval` update the list in place after an optimistic resolve, without a
   * full refetch. Exposed here (rather than each view reaching into state itself) so there is
   * exactly one place that mutates this list's shape. */
  setTasks: Dispatch<SetStateAction<ApprovalTask[]>>;
}

/**
 * Loads one page of pending approval tasks.
 * @param assignee The signed-in user id, or null to load nothing (the Gateway scopes the list to the caller; the id only enables the load).
 * @param filter Optional project and SLA narrowing; changing it returns the list to page 1.
 * @returns The page's tasks, the total, the Pager state, loading and error state, and refresh and setTasks.
 * @remarks Steps: delegate to `usePagedQuery` with `listPendingTasksPage(page, pageSize)` and the `pending-` URL parameter prefix.
 */
export function useApprovalTasks(assignee: string | null, filter?: ApprovalListFilter): UseApprovalTasksResult {
  const { approvalClient } = useClients();
  const query = usePagedQuery<ApprovalTask>((page, pageSize) => approvalClient.listPendingTasksPage(page, pageSize, 'mine', filter), [approvalClient, JSON.stringify(filter ?? null)], {
    enabled: Boolean(assignee),
    resetKey: JSON.stringify(filter ?? null),
    paramPrefix: 'pending-',
    failureMessage: 'Failed to load approval tasks.',
  });
  return { tasks: query.items, totalCount: query.totalCount, paging: query.paging, isLoading: query.isLoading, error: query.error, refresh: query.refresh, setTasks: query.setItems };
}
