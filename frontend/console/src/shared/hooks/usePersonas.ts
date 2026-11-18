/**
 * File: usePersonas.ts
 * One hook, one concern (SRP): lists every persona and what it grants. Mirrors
 * `useWorkflowRuns.ts`'s `refreshToken`-driven shape.
 */
import { useCallback, useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { Persona } from '@/shared/api/IPersonaClient';

/** What `usePersonas` returns: the personas, loading and error state, and a refresh trigger. */
export interface UsePersonasResult {
  personas: Persona[];
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
}

/**
 * Loads every persona and the permission codes it grants.
 * @returns The personas, loading flag, error and a `refresh` function.
 * @remarks
 * Steps:
 * 1. Mark loading, clear the error and call `listPersonas`.
 * 2. Store the result, or an ApiError (a generic one for any other failure).
 * 3. Ignore a response that arrives after unmount or a refresh.
 * 4. `refresh` bumps a token that re-runs the effect.
 */
export function usePersonas(): UsePersonasResult {
  const { personaClient } = useClients();
  const [personas, setPersonas] = useState<Persona[]>([]);
  const [isLoading, setIsLoading] = useState(true);
  const [error, setError] = useState<ApiError | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);

  useEffect(() => {
    let cancelled = false;
    setIsLoading(true);
    setError(null);

    personaClient
      .listPersonas()
      .then((result) => {
        if (!cancelled) setPersonas(result);
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(err instanceof ApiError ? err : new ApiError('Failed to load personas.', null, 'unknown'));
      })
      .finally(() => {
        if (!cancelled) setIsLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [personaClient, refreshToken]);

  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);

  return { personas, isLoading, error, refresh };
}
