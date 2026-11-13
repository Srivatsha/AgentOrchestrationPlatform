/**
 * File: HttpLlmSettingsClient.ts
 * The real `ILlmSettingsClient`, against `LlmSettingsController` and `ProjectLlmKeysController`.
 * Added 2026-11-12 (build-llm-provider-settings).
 * SECURITY: the key is only ever placed in the JSON body of a PUT; it is never put in a URL, logged,
 * stored, or copied into an error. A 409 on a key PUT becomes `KeyStorageNotConfiguredError`.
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
 * 2. A 409 (the only conflict this endpoint returns is KeyStorageNotConfigured) becomes `KeyStorageNotConfiguredError`.
 * 3. Any other failure propagates unchanged.
 */
async function putKey(path: string, apiKey: string): Promise<ProviderKeyMetadata> {
  try {
    return await apiFetch<ProviderKeyMetadata>(path, { method: 'PUT', body: { apiKey } });
  } catch (e) {
    if (e instanceof ApiError && e.status === 409) throw new KeyStorageNotConfiguredError();
    throw e;
  }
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
    return apiFetch<void>(`/api/v1/llm/provider-keys/${seg(providerId)}`, { method: 'DELETE' });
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
    return apiFetch<void>(`/api/v1/projects/${seg(projectId)}/llm/provider-keys/${seg(providerId)}`, { method: 'DELETE' });
  }
}
