/**
 * File: HttpLlmSettingsClient.ts
 * The real `ILlmSettingsClient`, against `LlmSettingsController` and `ProjectLlmKeysController`.
 * Added 2026-11-12 (build-llm-provider-settings).
 * SECURITY: the key is only ever placed in the JSON body of a PUT; it is never put in a URL, logged,
 * stored, or copied into an error. A 409 (category `KeyStorageNotConfigured`) on a key PUT or DELETE becomes `KeyStorageNotConfiguredError`.
 */
import { apiFetch } from './httpClient';
import { ApiError } from './errors';
import {
  KeyStorageNotConfiguredError,
  type ILlmSettingsClient,
  type LlmRoute,
  type ProviderKeyList,
  type ProviderKeyMetadata,
  type RouteChainEntryInput,
  type RouteKind,
  type RouteList,
} from './ILlmSettingsClient';

/** Encodes one path segment. */
const seg = (value: string): string => encodeURIComponent(value);

/**
 * Sends a key PUT and maps the storage-refusal conflict to its own error.
 * @param path The PUT path.
 * @param apiKey The key, sent in the body only.
 * @returns The key's metadata.
 * @remarks
 * Steps:
 * 1. PUT `{ apiKey }`.
 * 2. A 409 whose `category` is `KeyStorageNotConfigured` becomes `KeyStorageNotConfiguredError` (fixed copy; no server text kept).
 * 3. Any other failure propagates unchanged.
 */
async function putKey(path: string, apiKey: string): Promise<ProviderKeyMetadata> {
  try {
    return await apiFetch<ProviderKeyMetadata>(path, { method: 'PUT', body: { apiKey } });
  } catch (e) {
    throw mapStorageRefusal(e);
  }
}

/**
 * Sends a key DELETE and maps the storage-refusal conflict to its own error.
 * @param path The DELETE path.
 * @remarks
 * Steps:
 * 1. DELETE the path.
 * 2. A 409 with category `KeyStorageNotConfigured` becomes `KeyStorageNotConfiguredError`; anything else propagates unchanged.
 */
async function deleteKey(path: string): Promise<void> {
  try {
    await apiFetch<void>(path, { method: 'DELETE' });
  } catch (e) {
    throw mapStorageRefusal(e);
  }
}

/**
 * Turns a 409 `KeyStorageNotConfigured` ApiError into the fixed-copy error; returns any other error as is.
 * @param e The caught value.
 * @returns The error to throw.
 */
function mapStorageRefusal(e: unknown): unknown {
  if (e instanceof ApiError && e.status === 409 && e.category === 'KeyStorageNotConfigured') return new KeyStorageNotConfiguredError();
  return e;
}

/** HTTP-backed `ILlmSettingsClient`. */
export class HttpLlmSettingsClient implements ILlmSettingsClient {
  /** @inheritdoc */
  listRoutes(): Promise<RouteList> {
    return apiFetch<RouteList>('/api/v1/llm/routes');
  }

  /** @inheritdoc */
  putRoute(kind: RouteKind, key: string, chain: RouteChainEntryInput[]): Promise<LlmRoute> {
    return apiFetch<LlmRoute>(`/api/v1/llm/routes/${seg(kind)}/${seg(key)}`, { method: 'PUT', body: { chain } });
  }

  /** @inheritdoc */
  createRoute(kind: RouteKind, key: string, chain: RouteChainEntryInput[]): Promise<LlmRoute> {
    return apiFetch<LlmRoute>('/api/v1/llm/routes', { method: 'POST', body: { routeKind: kind, routeKey: key, chain } });
  }

  /** @inheritdoc */
  deleteRoute(kind: RouteKind, key: string): Promise<void> {
    return apiFetch<void>(`/api/v1/llm/routes/${seg(kind)}/${seg(key)}`, { method: 'DELETE' });
  }

  /** @inheritdoc */
  getSettings(): Promise<{ requireProjectKeys: boolean }> {
    return apiFetch('/api/v1/llm/settings');
  }

  /** @inheritdoc */
  putSettings(requireProjectKeys: boolean): Promise<{ requireProjectKeys: boolean }> {
    return apiFetch('/api/v1/llm/settings', { method: 'PUT', body: { requireProjectKeys } });
  }

  /** @inheritdoc */
  listTenantKeys(): Promise<ProviderKeyList> {
    return apiFetch<ProviderKeyList>('/api/v1/llm/provider-keys');
  }

  /** @inheritdoc */
  setTenantKey(providerId: string, apiKey: string): Promise<ProviderKeyMetadata> {
    return putKey(`/api/v1/llm/provider-keys/${seg(providerId)}`, apiKey);
  }

  /** @inheritdoc */
  deleteTenantKey(providerId: string): Promise<void> {
    return deleteKey(`/api/v1/llm/provider-keys/${seg(providerId)}`);
  }

  /** @inheritdoc */
  listProjectKeys(projectId: string): Promise<ProviderKeyList> {
    return apiFetch<ProviderKeyList>(`/api/v1/projects/${seg(projectId)}/llm/provider-keys`);
  }

  /** @inheritdoc */
  setProjectKey(projectId: string, providerId: string, apiKey: string): Promise<ProviderKeyMetadata> {
    return putKey(`/api/v1/projects/${seg(projectId)}/llm/provider-keys/${seg(providerId)}`, apiKey);
  }

  /** @inheritdoc */
  deleteProjectKey(projectId: string, providerId: string): Promise<void> {
    return deleteKey(`/api/v1/projects/${seg(projectId)}/llm/provider-keys/${seg(providerId)}`);
  }
}
