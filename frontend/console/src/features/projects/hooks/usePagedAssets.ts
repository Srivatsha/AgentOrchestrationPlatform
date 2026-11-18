/**
 * File: usePagedAssets.ts
 * One hook, one concern (SRP): loads ONE server page of assets for the Assets grid (build-console-pagination). The project
 * scope and the Shared (project-less only) view are sent to the server so the total and the pages stay correct; the page and
 * page size live in the URL; a scope change returns to page 1. The Studio panels that need every asset keep using `useAssets`.
 */
import { useClients } from '@/shared/api/ClientProvider';
import { ApiError } from '@/shared/api/errors';
import type { AssetSummary } from '@/shared/api/IAssetClient';
import type { Paging } from '@/shared/ui/Pager';
import { usePagedQuery } from '@/shared/hooks/usePagedQuery';

/** What `usePagedAssets` returns. */
export interface UsePagedAssetsResult {
  /** The assets of the current page. */
  assets: AssetSummary[];
  /** Assets across all pages, as the server counted them after its access filter. */
  totalCount: number;
  /** The state the shared Pager renders and controls. */
  paging: Paging;
  isLoading: boolean;
  error: ApiError | null;
  refresh(): void;
}

/**
 * Loads one page of assets.
 * @param projectId The project to narrow to, or null/undefined for all projects.
 * @param sharedOnly True for the Shared view: only tenant-wide assets (no project).
 * @returns The page's assets, the total, the Pager state, loading and error state, and a refresh function.
 * @remarks Steps: delegate to `usePagedQuery` with `listAssetsPage(projectId, sharedOnly, page, pageSize)`; the scope is the reset key.
 */
export function usePagedAssets(projectId: string | null | undefined, sharedOnly: boolean): UsePagedAssetsResult {
  const { assetClient } = useClients();
  const query = usePagedQuery<AssetSummary>((page, pageSize) => assetClient.listAssetsPage(projectId, sharedOnly, page, pageSize), [assetClient, projectId, sharedOnly], {
    resetKey: `${projectId ?? ''}|${sharedOnly}`,
    failureMessage: 'Failed to load assets.',
  });
  return { assets: query.items, totalCount: query.totalCount, paging: query.paging, isLoading: query.isLoading, error: query.error, refresh: query.refresh };
}
