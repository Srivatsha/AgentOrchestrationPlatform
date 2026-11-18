/**
 * File: useAdminUsers.ts
 * One hook, one concern (SRP): loads the Admin-only tenant user list (with email and personas), optionally
 * filtered by a search term. Mirrors `useProjects.ts`'s `refreshToken` shape. A 403 arrives as an `ApiError`
 * the page shows as an error state; nothing is assumed allowed.
 */
import { useCallback, useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { AdminUser } from '@/shared/api/IAdminUsersClient';

/** What `useAdminUsers` returns. */
export interface UseAdminUsersResult {
  users: AdminUser[];
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
}

/**
 * Loads the tenant's users.
 * @param search The search text (name or email); empty lists everyone.
 * @param enabled When false nothing is requested (for callers that may not be allowed to see users).
 * @returns The users, loading flag, error and a `refresh` function.
 * @remarks
 * Steps:
 * 1. When disabled, do nothing and report not loading.
 * 2. Otherwise mark loading, clear the error and call `listUsers(search)`.
 * 3. Store the result, or an ApiError (a generic one for any other failure).
 * 4. Ignore a response that arrives after a newer search, a refresh or unmount.
 */
export function useAdminUsers(search: string, enabled = true): UseAdminUsersResult {
  const { adminUsersClient } = useClients();
  const [users, setUsers] = useState<AdminUser[]>([]);
  const [isLoading, setIsLoading] = useState(enabled);
  const [error, setError] = useState<ApiError | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);

  useEffect(() => {
    if (!enabled) {
      setIsLoading(false);
      return;
    }
    let cancelled = false;
    setIsLoading(true);
    setError(null);
    adminUsersClient
      .listUsers(search)
      .then((result) => {
        if (!cancelled) setUsers(result);
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(err instanceof ApiError ? err : new ApiError('Failed to load users.', null, 'unknown'));
      })
      .finally(() => {
        if (!cancelled) setIsLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, [adminUsersClient, search, enabled, refreshToken]);

  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);
  return { users, isLoading, error, refresh };
}
