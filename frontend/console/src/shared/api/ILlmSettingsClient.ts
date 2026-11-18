/**
 * File: ILlmSettingsClient.ts
 * Added 2026-11-12 (build-llm-provider-settings). The Console's view of the LLM Gateway settings the
 * Gateway API exposes: the tenant routing table (alias or complexity hint to an ordered model chain),
 * the "require project keys" setting, and provider API key slots (tenant default and per project).
 * SECURITY: a provider key travels only as the argument of `setTenantKey` / `setProjectKey` and is never
 * returned; every read type here carries display-safe metadata only (set, last 4, date, storage kind).
 */

/** What a route is keyed by. */
export type RouteKind = 'Alias' | 'ComplexityHint';

/** One model in a route's fallback chain, as returned by the server. */
export interface RouteChainEntry {
  position: number;
  providerId: string;
  modelId: string;
  contextWindowTokens: number | null;
  inputPricePer1KUsd: number | null;
  outputPricePer1KUsd: number | null;
  enabled: boolean;
}

/** One chain entry as sent on a save (no position: the array order is the order). */
export interface RouteChainEntryInput {
  providerId: string;
  modelId: string;
  contextWindowTokens?: number | null;
  inputPricePer1KUsd?: number | null;
  outputPricePer1KUsd?: number | null;
  enabled?: boolean;
}

/** One route with its ordered fallback chain. */
export interface LlmRoute {
  routeKind: RouteKind;
  routeKey: string;
  updatedAt: string;
  updatedByUserId: string | null;
  chain: RouteChainEntry[];
}

/** The tenant's routing table plus the provider ids a chain entry may name. */
export interface RouteList {
  routes: LlmRoute[];
  knownProviders: string[];
}

/** Display-safe facts about one provider key slot; never the key itself. */
export interface ProviderKeyMetadata {
  providerId: string;
  isSet: boolean;
  last4: string | null;
  updatedAt: string | null;
  updatedByUserId: string | null;
  storageKind: 'Vault' | 'Encrypted' | null;
}

/** The key slots of one scope, and whether the server can store a key at all. */
export interface ProviderKeyList {
  keys: ProviderKeyMetadata[];
  storageConfigured: boolean;
}

/** Thrown when the server refuses to store a key because it has neither Vault nor a key-encryption key. */
export class KeyStorageNotConfiguredError extends Error {
  /** Builds the error with a fixed, key-free message. */
  constructor() {
    super('Key storage is not configured on this server.');
    this.name = 'KeyStorageNotConfiguredError';
  }
}

/** Reads and changes LLM settings. Implementations throw `ApiError` on a non-2xx response. */
export interface ILlmSettingsClient {
  /** Lists the tenant's routes and known providers. */
  listRoutes(): Promise<RouteList>;
  /** Replaces one route's whole chain. */
  putRoute(kind: RouteKind, key: string, chain: RouteChainEntryInput[]): Promise<LlmRoute>;
  /** Creates a route. */
  createRoute(kind: RouteKind, key: string, chain: RouteChainEntryInput[]): Promise<LlmRoute>;
  /** Deletes a route. */
  deleteRoute(kind: RouteKind, key: string): Promise<void>;
  /** Reads the tenant "require project keys" setting. */
  getSettings(): Promise<{ requireProjectKeys: boolean }>;
  /** Changes the tenant "require project keys" setting. */
  putSettings(requireProjectKeys: boolean): Promise<{ requireProjectKeys: boolean }>;
  /** Lists the tenant default key slots (metadata only). */
  listTenantKeys(): Promise<ProviderKeyList>;
  /** Sets or replaces a tenant default key. Throws `KeyStorageNotConfiguredError` when storage is missing. */
  setTenantKey(providerId: string, apiKey: string): Promise<ProviderKeyMetadata>;
  /** Deletes a tenant default key. */
  deleteTenantKey(providerId: string): Promise<void>;
  /** Lists a project's key slots (metadata only). */
  listProjectKeys(projectId: string): Promise<ProviderKeyList>;
  /** Sets or replaces a project's key. Throws `KeyStorageNotConfiguredError` when storage is missing. */
  setProjectKey(projectId: string, providerId: string, apiKey: string): Promise<ProviderKeyMetadata>;
  /** Deletes a project's key. */
  deleteProjectKey(projectId: string, providerId: string): Promise<void>;
}
