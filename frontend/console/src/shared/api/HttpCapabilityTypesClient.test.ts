/**
 * File: HttpCapabilityTypesClient.test.ts
 * Added 2026-12-02 (build-capabilities-17d). Proves the real capability list client reads `GET /api/v1/capability-types`, unwraps `items`,
 * treats an absent list as empty, and rejects with the shared `ApiError` (a 403 has kind `forbidden`). `fetch` is spied; no real network.
 */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { clearToken, setToken } from '@/features/auth/tokenStore';
import { ApiError } from './errors';
import { HttpCapabilityTypesClient } from './HttpCapabilityTypesClient';

/** Replaces `fetch` with one that answers the given status and JSON body, and returns the spy. */
function stubFetch(status: number, body: unknown) {
  const spy = vi.fn().mockResolvedValue(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }));
  vi.stubGlobal('fetch', spy);
  return spy;
}

beforeEach(() => setToken('test-token'));
afterEach(() => {
  vi.unstubAllGlobals();
  clearToken();
});

describe('HttpCapabilityTypesClient', () => {
  it('reads the route and unwraps items', async () => {
    const spy = stubFetch(200, { items: [{ key: 'k1', name: 'One', description: 'd', engine: null, requiresConnection: false, supportsSecureText: false, isAvailable: true, operations: [] }] });
    const types = await new HttpCapabilityTypesClient().listTypes();
    expect(spy.mock.calls[0][0]).toBe('/api/v1/capability-types');
    expect(types.map((t) => t.key)).toEqual(['k1']);
  });

  it('treats an absent list as empty', async () => {
    stubFetch(200, {});
    expect(await new HttpCapabilityTypesClient().listTypes()).toEqual([]);
  });

  it('rejects a 403 with a forbidden ApiError', async () => {
    stubFetch(403, { title: 'no' });
    const error = await new HttpCapabilityTypesClient().listTypes().catch((e: unknown) => e);
    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).kind).toBe('forbidden');
  });
});
