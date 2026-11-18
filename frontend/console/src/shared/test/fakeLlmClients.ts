/**
 * File: fakeLlmClients.ts
 * Added 2026-11-12 (build-llm-provider-settings). Hand-written fakes for `ILlmSettingsClient` and `IUsageClient`,
 * recording every call so tests can assert exactly what was sent. All keys here are obvious fakes (`sk-test-...`).
 */
import {
  type ILlmSettingsClient,
  type LlmRoute,
  type ProviderKeyList,
  type ProviderKeyMetadata,
  type RouteChainEntryInput,
  type RouteKind,
  type RouteList,
} from '@/shared/api/ILlmSettingsClient';
import type { IUsageClient, UsageQuery, UsageReport } from '@/shared/api/IUsageClient';

/** A recorded call: method name and arguments. */
export interface Call {
  method: string;
  args: unknown[];
}

/** A key slot that is not set. */
export const unsetKey = (providerId: string): ProviderKeyMetadata => ({ providerId, isSet: false, last4: null, updatedAt: null, updatedByUserId: null, storageKind: null });

/** A fake settings client; set `failOn` to make a method throw. */
export class FakeLlmSettingsClient implements ILlmSettingsClient {
  readonly calls: Call[] = [];
  readonly failOn: Record<string, Error> = {};
  routes: RouteList;
  requireProjectKeys = false;
  tenantKeys: ProviderKeyList;
  projectKeys: ProviderKeyList;

  /** Seeds the fake with one `standard` alias route and two provider slots. */
  constructor(options: { routes?: RouteList; tenantKeys?: ProviderKeyList; projectKeys?: ProviderKeyList } = {}) {
    this.routes = options.routes ?? {
      knownProviders: ['anthropic', 'openai'],
      routes: [
        {
          routeKind: 'Alias',
          routeKey: 'standard',
          updatedAt: '2026-11-12T00:00:00Z',
          updatedByUserId: null,
          chain: [
            { position: 1, providerId: 'anthropic', modelId: 'claude-model-a', contextWindowTokens: 200000, inputPricePer1KUsd: 0.003, outputPricePer1KUsd: 0.015, enabled: true },
            { position: 2, providerId: 'openai', modelId: 'gpt-model-b', contextWindowTokens: null, inputPricePer1KUsd: null, outputPricePer1KUsd: null, enabled: true },
          ],
        },
      ],
    };
    this.tenantKeys = options.tenantKeys ?? { storageConfigured: true, keys: [unsetKey('anthropic'), unsetKey('openai')] };
    this.projectKeys = options.projectKeys ?? {
      storageConfigured: true,
      keys: [
        { providerId: 'anthropic', isSet: true, last4: 'wxyz', updatedAt: '2026-11-10T09:30:00Z', updatedByUserId: 'u1', storageKind: 'Encrypted' },
        unsetKey('openai'),
      ],
    };
  }

  /** Records the call and throws the scripted error, if any. */
  private rec(method: string, ...args: unknown[]): void {
    this.calls.push({ method, args });
    const err = this.failOn[method];
    if (err) throw err;
  }

  /** The recorded calls of one method. */
  callsOf(method: string): Call[] {
    return this.calls.filter((c) => c.method === method);
  }

  /** @inheritdoc */
  async listRoutes() {
    this.rec('listRoutes');
    return this.routes;
  }
  /** @inheritdoc */
  async putRoute(kind: RouteKind, key: string, chain: RouteChainEntryInput[]): Promise<LlmRoute> {
    this.rec('putRoute', kind, key, chain);
    return { routeKind: kind, routeKey: key, updatedAt: '', updatedByUserId: null, chain: [] };
  }
  /** @inheritdoc */
  async createRoute(kind: RouteKind, key: string, chain: RouteChainEntryInput[]): Promise<LlmRoute> {
    this.rec('createRoute', kind, key, chain);
    return { routeKind: kind, routeKey: key, updatedAt: '', updatedByUserId: null, chain: [] };
  }
  /** @inheritdoc */
  async deleteRoute(kind: RouteKind, key: string) {
    this.rec('deleteRoute', kind, key);
  }
  /** @inheritdoc */
  async getSettings() {
    this.rec('getSettings');
    return { requireProjectKeys: this.requireProjectKeys };
  }
  /** @inheritdoc */
  async putSettings(requireProjectKeys: boolean) {
    this.rec('putSettings', requireProjectKeys);
    return { requireProjectKeys };
  }
  /** @inheritdoc */
  async listTenantKeys() {
    this.rec('listTenantKeys');
    return this.tenantKeys;
  }
  /** @inheritdoc */
  async setTenantKey(providerId: string, apiKey: string): Promise<ProviderKeyMetadata> {
    this.rec('setTenantKey', providerId, apiKey);
    return { providerId, isSet: true, last4: apiKey.slice(-4), updatedAt: '2026-11-12T10:00:00Z', updatedByUserId: 'u1', storageKind: 'Encrypted' };
  }
  /** @inheritdoc */
  async deleteTenantKey(providerId: string) {
    this.rec('deleteTenantKey', providerId);
  }
  /** @inheritdoc */
  async listProjectKeys(projectId: string) {
    this.rec('listProjectKeys', projectId);
    return this.projectKeys;
  }
  /** @inheritdoc */
  async setProjectKey(projectId: string, providerId: string, apiKey: string): Promise<ProviderKeyMetadata> {
    this.rec('setProjectKey', projectId, providerId, apiKey);
    return { providerId, isSet: true, last4: apiKey.slice(-4), updatedAt: '2026-11-12T10:00:00Z', updatedByUserId: 'u1', storageKind: 'Encrypted' };
  }
  /** @inheritdoc */
  async deleteProjectKey(projectId: string, providerId: string) {
    this.rec('deleteProjectKey', projectId, providerId);
  }
}

/** A fake usage client returning a fixed report. */
export class FakeUsageClient implements IUsageClient {
  readonly queries: UsageQuery[] = [];
  failWith: Error | null = null;
  report: UsageReport = {
    from: '2026-10-14',
    to: '2026-11-12',
    groupBy: ['model'],
    rows: [
      { projectId: null, projectName: null, userId: null, userDisplayName: null, provider: 'anthropic', model: 'claude-model-a', day: null, promptTokens: 1200, completionTokens: 300, costUsd: 0.0081, callCount: 4 },
      { projectId: null, projectName: null, userId: null, userDisplayName: null, provider: 'openai', model: 'gpt-model-b', day: null, promptTokens: 800, completionTokens: 200, costUsd: 0.002, callCount: 2 },
    ],
    totals: { promptTokens: 2000, completionTokens: 500, costUsd: 0.0101, callCount: 6 },
  };

  /** Records the query and returns the fixed report (or throws `failWith`). */
  async getUsage(query: UsageQuery): Promise<UsageReport> {
    this.queries.push(query);
    if (this.failWith) throw this.failWith;
    return this.report;
  }
}
