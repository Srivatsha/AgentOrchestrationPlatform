/**
 * File: sessionClient.test.ts
 * Tests the real `getSessionProfile` against mocked network responses (MSW), mirroring
 * `HttpWorkflowRunReadClient.test.ts`'s own "real client, mocked network" style -- this is the one
 * place this chunk proves `apiFetch`/`ApiError.fromResponse` behave correctly end to end for
 * `GET /api/v1/session/me`, which `AppShell.test.tsx` otherwise only exercises indirectly.
 */
import { PERMISSIONS } from '@/features/auth/permissions';
import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { mockServer } from './mocks/server';
import { getSessionProfile } from './sessionClient';
import { ApiError } from './errors';

describe('getSessionProfile (real client, mocked network)', () => {
  it('maps a real-shaped 200 response into { tenantName, userDisplayName, permissionCodes }', async () => {
    mockServer.use(
      http.get('/api/v1/session/me', () =>
        HttpResponse.json({ tenantName: 'Acme Corp', userDisplayName: 'Jane Operator', permissionCodes: [PERMISSIONS.runsView, PERMISSIONS.runsStart] }),
      ),
    );

    const profile = await getSessionProfile();
    expect(profile).toEqual({ tenantName: 'Acme Corp', userDisplayName: 'Jane Operator', permissionCodes: [PERMISSIONS.runsView, PERMISSIONS.runsStart] });
  });

  it('passes through a null userDisplayName as-is (the honest partial-resolution shape SessionController.Me can return)', async () => {
    mockServer.use(
      http.get('/api/v1/session/me', () => HttpResponse.json({ tenantName: 'Acme Corp', userDisplayName: null })),
    );

    const profile = await getSessionProfile();
    expect(profile.tenantName).toBe('Acme Corp');
    expect(profile.userDisplayName).toBeNull();
  });

  it('fails closed to an empty permission list when the response omits permissionCodes', async () => {
    mockServer.use(http.get('/api/v1/session/me', () => HttpResponse.json({ tenantName: 'Acme Corp', userDisplayName: null })));

    expect((await getSessionProfile()).permissionCodes).toEqual([]);
  });

  it('throws an unauthenticated ApiError on a real 401 response', async () => {
    mockServer.use(http.get('/api/v1/session/me', () => new HttpResponse(null, { status: 401 })));

    await expect(getSessionProfile()).rejects.toMatchObject({
      kind: 'unauthenticated',
    } satisfies Partial<ApiError>);
  });
});
