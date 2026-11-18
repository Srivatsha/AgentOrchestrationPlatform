/**
 * File: useAssets.ts
 * One hook, one concern (SRP): lists assets for the ambient tenant. Mirrors
 * `useWorkflowRuns.ts`'s `refreshToken`-driven shape.
 */
import { useCallback, useEffect, useState } from 'react';
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { AssetSummary } from '@/shared/api/IAssetClient';

export interface UseAssetsResult {
  assets: AssetSummary[];
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
}

/** Added 2026-10-30 (flat project scoping): `projectId` optionally narrows the list, the same
 * `refreshToken`-driven shape as every other list hook in this app. */
export function useAssets(projectId?: string | null): UseAssetsResult {
  const { assetClient } = useClients();
  const [assets, setAssets] = useState<AssetSummary[]>([]);
  const [isLoading, setIsLoading] = useState(true);
  const [error, setError] = useState<ApiError | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);

  useEffect(() => {
    let cancelled = false;
    setIsLoading(true);
    setError(null);

    assetClient
      .listAssets(projectId)
      .then((result) => {
        if (!cancelled) setAssets(result);
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(err instanceof ApiError ? err : new ApiError('Failed to load assets.', null, 'unknown'));
      })
      .finally(() => {
        if (!cancelled) setIsLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [assetClient, projectId, refreshToken]);

  const refresh = useCallback(() => setRefreshToken((t) => t + 1), []);

  return { assets, isLoading, error, refresh };
}
