/**
 * File: usePersonas.ts
 * One hook, one concern (SRP): lists every persona and what it grants. Mirrors
 * `useWorkflowRuns.ts`'s `refreshToken`-driven shape.
 */
import { useCallback, useEffect, useState } from 'react';
import { useClients } from '../clients/ClientProvider';
import { ApiError } from '../api/errors';
import type { Persona } from '../api/IPersonaClient';

export interface UsePersonasResult {
  personas: Persona[];
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
}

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
