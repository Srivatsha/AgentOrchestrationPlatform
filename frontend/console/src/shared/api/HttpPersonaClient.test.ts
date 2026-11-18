/**
 * File: HttpPersonaClient.test.ts
 * Added by build-console-module-tests. Proves the real HttpPersonaClient against a mocked network
 * (MSW): list routes, assign/revoke bodies, the user id encoded into the assigned route, and that a
 * server 403 and the last-Admin 409 reach the caller as ApiErrors with their status.
 */
import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { mockServer } from './mocks/server';
import { HttpPersonaClient } from './HttpPersonaClient';

const client = new HttpPersonaClient();
const persona = { roleId: 'r1', name: 'Admin', permissionCodes: ['runs.view'] };

describe('HttpPersonaClient (real client, mocked network)', () => {
  it('listPersonas reads /api/v1/personas', async () => {
    mockServer.use(http.get('/api/v1/personas', () => HttpResponse.json([persona])));
    await expect(client.listPersonas()).resolves.toEqual([persona]);
  });

  it('listAssigned encodes the user id into the path', async () => {
    let path = '';
    mockServer.use(http.get('/api/v1/personas/assigned/:userId', ({ request }) => { path = new URL(request.url).pathname; return HttpResponse.json([persona]); }));
    await client.listAssigned('a b');
    expect(path).toBe('/api/v1/personas/assigned/a%20b');
  });

  it('assign and revoke post userId and personaRoleId to their own routes', async () => {
    const seen: { path: string; body: unknown }[] = [];
    mockServer.use(
      http.post('/api/v1/personas/assign', async ({ request }) => { seen.push({ path: 'assign', body: await request.json() }); return new HttpResponse(null, { status: 204 }); }),
      http.post('/api/v1/personas/revoke', async ({ request }) => { seen.push({ path: 'revoke', body: await request.json() }); return new HttpResponse(null, { status: 204 }); }),
    );
    await client.assign('u1', 'r1');
    await client.revoke('u1', 'r1');
    expect(seen).toEqual([
      { path: 'assign', body: { userId: 'u1', personaRoleId: 'r1' } },
      { path: 'revoke', body: { userId: 'u1', personaRoleId: 'r1' } },
    ]);
  });

  it('surfaces a server 403 on assign and a 409 on revoke with their status', async () => {
    mockServer.use(
      http.post('/api/v1/personas/assign', () => HttpResponse.json({ title: 'Forbidden' }, { status: 403 })),
      http.post('/api/v1/personas/revoke', () => HttpResponse.json({ title: 'Last admin' }, { status: 409 })),
    );
    await expect(client.assign('u1', 'r1')).rejects.toMatchObject({ status: 403 });
    await expect(client.revoke('u1', 'r1')).rejects.toMatchObject({ status: 409 });
  });
});
