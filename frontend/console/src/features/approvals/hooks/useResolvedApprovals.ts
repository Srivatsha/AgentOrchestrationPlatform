/**
 * File: useResolvedApprovals.ts
 * Lists ONE server page of the approval history (tasks already decided, or closed with a cancelled run) for the inbox's
 * Resolved view (build-console-pagination). The page and page size live in the URL (`resolved-page`, `resolved-pageSize`); each
 * change asks the Gateway for exactly that page. Read-only and separate from `useApprovalTasks` so a pending-only screen never loads it.
 */
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { ApprovalListFilter, ApprovalTask } from '@/shared/api/types';
import type { Paging } from '@/shared/ui/Pager';
import { usePagedQuery } from '@/shared/hooks/usePagedQuery';

/** What `useResolvedApprovals` exposes to the Resolved view. */
export interface UseResolvedApprovalsResult {
  /** The tasks of the current page, newest first. */
  tasks: ApprovalTask[];
  /** Closed tasks across all pages, as the server counted them for this caller. */
  totalCount: number;
  /** The state the shared Pager renders and controls. */
  paging: Paging;
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
}

/**
 * Loads one page of the resolved approval tasks, newest first.
 * @param enabled When false nothing is fetched (the Resolved tab is not open), so the Gateway is
 * only asked for history when a person looks at it.
 * @param filter Optional project and decided-since narrowing ("completed this week"); changing it returns the list to page 1.
 * @returns The page's tasks, the total, the Pager state, loading and error state, and a manual refresh.
 * @remarks
 * Steps:
 * 1. When enabled, call `listResolvedTasksPage(page, pageSize)` through `usePagedQuery` (`resolved-` URL prefix).
 * 2. Any failure becomes an `ApiError` so the view can tell 403 from a generic error.
 * 3. A response that arrives after the view changed or unmounted is ignored.
 */
export function useResolvedApprovals(enabled: boolean, filter?: ApprovalListFilter): UseResolvedApprovalsResult {
  const { approvalClient } = useClients();
  const query = usePagedQuery<ApprovalTask>((page, pageSize) => approvalClient.listResolvedTasksPage(page, pageSize, filter), [approvalClient, JSON.stringify(filter ?? null)], {
    enabled,
    resetKey: JSON.stringify(filter ?? null),
    paramPrefix: 'resolved-',
    failureMessage: 'Failed to load resolved approvals.',
  });
  return { tasks: query.items, totalCount: query.totalCount, paging: query.paging, isLoading: query.isLoading, error: query.error, refresh: query.refresh };
}
