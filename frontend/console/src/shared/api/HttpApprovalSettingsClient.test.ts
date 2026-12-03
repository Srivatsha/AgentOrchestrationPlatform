/**
 * File: HttpApprovalSettingsClient.test.ts
 * Added 2026-12-02 (build-simple-approvals, revision 1). Proves the real approval-rule client reads with GET and changes with PUT on `/api/v1/tenant/approval-settings`,
 * sends only `{ requireSecondPerson }` as the body, and rejects a 403 with the shared `ApiError`. `fetch` is spied; no real network.
 */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { clearToken, setToken } from '@/features/auth/tokenStore';
import { ApiError } from './errors';
import { HttpApprovalSettingsClient } from './HttpApprovalSettingsClient';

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

describe('HttpApprovalSettingsClient', () => {
  it('reads the rule with GET on the route', async () => {
    const spy = stubFetch(200, { requireSecondPerson: true, canChange: false, updatedAt: null, updatedByUserId: null });
    const settings = await new HttpApprovalSettingsClient().get();
    expect(spy.mock.calls[0][0]).toBe('/api/v1/tenant/approval-settings');
    expect((spy.mock.calls[0][1]?.method ?? 'GET').toUpperCase()).toBe('GET');
    expect(settings.requireSecondPerson).toBe(true);
  });

  it('changes the rule with PUT and a body holding only requireSecondPerson', async () => {
    const spy = stubFetch(200, { requireSecondPerson: false, canChange: true, updatedAt: '2026-12-02T00:00:00Z', updatedByUserId: 'u1' });
    const settings = await new HttpApprovalSettingsClient().put(false);
    expect(spy.mock.calls[0][0]).toBe('/api/v1/tenant/approval-settings');
    expect(spy.mock.calls[0][1]?.method).toBe('PUT');
    expect(JSON.parse(String(spy.mock.calls[0][1]?.body))).toEqual({ requireSecondPerson: false });
    expect(settings.requireSecondPerson).toBe(false);
  });

  it('rejects a 403 with an ApiError', async () => {
    stubFetch(403, { title: 'no' });
    const error = await new HttpApprovalSettingsClient().put(false).catch((e: unknown) => e);
    expect(error).toBeInstanceOf(ApiError);
  });
});
