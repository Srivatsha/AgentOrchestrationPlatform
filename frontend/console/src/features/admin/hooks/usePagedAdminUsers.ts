/**
 * File: usePagedAdminUsers.ts
 * One hook, one concern (SRP): loads ONE server page of the Admin-only tenant user list for the Users grid
 * (build-console-pagination). The search text is sent to the server so the total and the pages stay correct; the page and page
 * size live in the URL; a search change returns to page 1. Pickers that need the whole list keep using `useAdminUsers`.
 */
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { AdminUser } from '@/shared/api/IAdminUsersClient';
import type { Paging } from '@/shared/ui/Pager';
import { usePagedQuery } from '@/shared/hooks/usePagedQuery';

/** What `usePagedAdminUsers` returns. */
export interface UsePagedAdminUsersResult {
  /** The users of the current page. */
  users: AdminUser[];
  /** Users across all pages matching the search, as the server counted them. */
  totalCount: number;
  /** The state the shared Pager renders and controls. */
  paging: Paging;
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
}

/**
 * Loads one page of the tenant's users.
 * @param search The search text (name or email); empty lists everyone. Sent to the server.
 * @returns The page's users, the total, the Pager state, loading and error state, and a refresh function.
 * @remarks Steps: delegate to `usePagedQuery` with `listUsersPage(search, page, pageSize)`; a new search is the reset key (back to page 1).
 */
export function usePagedAdminUsers(search: string): UsePagedAdminUsersResult {
  const { adminUsersClient } = useClients();
  const query = usePagedQuery<AdminUser>((page, pageSize) => adminUsersClient.listUsersPage(search, page, pageSize), [adminUsersClient, search], {
    resetKey: search,
    failureMessage: 'Failed to load users.',
  });
  return { users: query.items, totalCount: query.totalCount, paging: query.paging, isLoading: query.isLoading, error: query.error, refresh: query.refresh };
}
