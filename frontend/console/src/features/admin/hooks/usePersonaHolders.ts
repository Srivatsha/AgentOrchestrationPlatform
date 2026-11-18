/**
 * File: usePersonaHolders.ts
 * One hook, one concern (SRP): loads who holds each persona (Admin-only, names without email) for the
 * Personas page. A failure is returned as an error so the page can say the holders are unavailable instead
 * of showing an empty list that looks like "nobody".
 */
import { useCallback, useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { PersonaHolders } from '@/shared/api/IAdminUsersClient';

/** What `usePersonaHolders` returns. */
export interface UsePersonaHoldersResult {
  holders: PersonaHolders[];
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
}

/**
 * Loads the persona holders.
 * @param enabled When false nothing is requested (the caller lacks the persona-management permission).
 * @returns The holders per persona, loading flag, error and a `refresh` function.
 * @remarks
 * Steps:
 * 1. When disabled, do nothing and report not loading.
 * 2. Otherwise call `listPersonaHolders`, storing the result or an ApiError.
 * 3. Ignore a response that arrives after unmount or a refresh.
 */
export function usePersonaHolders(enabled: boolean): UsePersonaHoldersResult {
  const { adminUsersClient } = useClients();
  const [holders, setHolders] = useState<PersonaHolders[]>([]);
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
      .listPersonaHolders()
      .then((result) => {
        if (!cancelled) setHolders(result);
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(err instanceof ApiError ? err : new ApiError('Failed to load persona holders.', null, 'unknown'));
      })
      .finally(() => {
        if (!cancelled) setIsLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, [adminUsersClient, enabled, refreshToken]);

  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);
  return { holders, isLoading, error, refresh };
}
