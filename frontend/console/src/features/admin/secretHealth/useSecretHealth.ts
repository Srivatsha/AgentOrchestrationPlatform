/**
 * File: useSecretHealth.ts
 * Added 2026-11-18 (owner: make the rotation badge stand out). One Admin-only read of `GET /api/v1/admin/secret-health`
 * shared by the Models page badge and the left-nav dot on Configure > Models, so the two never disagree and the page
 * makes one request, not two. Results are cached per client for a minute. Non-Admins (no `personas.manage`) never
 * make the request; any error yields an empty list, so nothing is shown.
 */
import { useEffect, useState } from 'react';
import { PERMISSIONS, useHasPermission } from '@/features/auth/permissions';
import { useClients } from '@/shared/api/ClientProvider';
import type { ISecretHealthClient, SecretHealthItem } from '@/shared/api/ISecretHealthClient';

/** How long one fetched result is reused before the next mount fetches again. */
const CACHE_MS = 60_000;

/** One cached read per client instance (a new client, as in tests, always fetches). */
const cache = new WeakMap<ISecretHealthClient, { at: number; promise: Promise<SecretHealthItem[]> }>();

/** The summary both surfaces render from. */
export interface SecretHealthSummary {
  /** The secrets that are not Ok (empty when there is nothing to show). */
  readonly affected: readonly SecretHealthItem[];
  /** True when any refreshed key set was refused (takes precedence over rotation needed). */
  readonly refused: boolean;
}

/**
 * Reads the secret-health list through a short per-client cache.
 * @param client The secret-health client.
 * @returns The items, or an empty list on any failure.
 * @remarks
 * Steps:
 * 1. Reuse a cached promise younger than CACHE_MS.
 * 2. Otherwise fetch, turning any failure into an empty list, and cache the promise.
 */
function readSecretHealth(client: ISecretHealthClient): Promise<SecretHealthItem[]> {
  const hit = cache.get(client);
  if (hit && Date.now() - hit.at < CACHE_MS) return hit.promise;
  const promise = client.getSecretHealth().catch(() => [] as SecretHealthItem[]);
  cache.set(client, { at: Date.now(), promise });
  return promise;
}

/**
 * The Admin-only secret-health summary.
 * @returns The affected secrets and whether any refresh was refused; empty for non-Admins, on error, or when all is Ok.
 * @remarks
 * Steps:
 * 1. Skip entirely for a non-Admin.
 * 2. Read through the shared cache; keep only the items that are not Ok.
 */
export function useSecretHealth(): SecretHealthSummary {
  const isAdmin = useHasPermission(PERMISSIONS.personasManage);
  const { secretHealthClient } = useClients();
  const [items, setItems] = useState<SecretHealthItem[]>([]);

  useEffect(() => {
    if (!isAdmin) return;
    let live = true;
    readSecretHealth(secretHealthClient).then((r) => live && setItems(r));
    return () => {
      live = false;
    };
  }, [isAdmin, secretHealthClient]);

  const affected = isAdmin ? items.filter((i) => i.state !== 'Ok') : [];
  return { affected, refused: affected.some((i) => i.state === 'RefusedRefresh') };
}
