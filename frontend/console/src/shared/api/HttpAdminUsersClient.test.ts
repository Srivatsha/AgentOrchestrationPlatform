/**
 * File: HttpAdminUsersClient.test.ts
 * Added 2026-11-13 (build-admin-users). The real HttpAdminUsersClient and the new project client routes against a
 * mocked network (MSW): the search term is sent encoded, an empty search sends none, the holders and directory
 * routes are read, restore and archived listing hit the right routes, and a 403 and the LastAdmin 409
 * reach the caller as ApiErrors (the 409 carrying its machine-readable code).
 */
import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { mockServer } from './mocks/server';
import { HttpAdminUsersClient } from './HttpAdminUsersClient';
import { HttpPersonaClient } from './HttpPersonaClient';
import { HttpProjectClient } from './HttpProjectClient';
import { ApiError } from './errors';

describe('HttpAdminUsersClient (real client, mocked network)', () => {
  it('listUsers sends the encoded search, and none when empty', async () => {
    const urls: string[] = [];
    mockServer.use(
      http.get('/api/v1/admin/users', ({ request }) => {
        urls.push(new URL(request.url).search);
        return HttpResponse.json({ items: [], totalCount: 0, page: 1, pageSize: 100 });
      }),
    );
    const client = new HttpAdminUsersClient();
    await client.listUsers('a&b c');
    await client.listUsers('  ');
    await client.listUsers();
    expect(urls).toEqual(['?search=a%26b%20c&page=1&pageSize=100', '?page=1&pageSize=100', '?page=1&pageSize=100']);
  });

  it('listUsers follows the pages until every user is read, and still accepts a bare array', async () => {
    const row = (n: number) => ({ userId: `u${n}`, displayName: `U${n}`, email: '', personas: [], status: 'Active' });
    mockServer.use(
      http.get('/api/v1/admin/users', ({ request }) => {
        const page = Number(new URL(request.url).searchParams.get('page'));
        return HttpResponse.json({ items: page === 1 ? [row(1), row(2)] : [row(3)], totalCount: 3, page, pageSize: 100 });
      }),
    );
    const all = await new HttpAdminUsersClient().listUsers();
    expect(all.map((u) => u.userId)).toEqual(['u1', 'u2', 'u3']);
    mockServer.use(http.get('/api/v1/admin/users', () => HttpResponse.json([row(9)])));
    await expect(new HttpAdminUsersClient().listUsers()).resolves.toHaveLength(1);
  });

  it('reads the holders and the name-only directory', async () => {
    mockServer.use(
      http.get('/api/v1/admin/personas/holders', () => HttpResponse.json([{ personaRoleId: 'r', personaName: 'Admin', holders: [] }])),
      http.get('/api/v1/workflow-studio/directory/members', () => HttpResponse.json([{ userId: 'u', displayName: 'Ada' }])),
    );
    const client = new HttpAdminUsersClient();
    await expect(client.listPersonaHolders()).resolves.toHaveLength(1);
    await expect(client.listDirectory()).resolves.toEqual([{ userId: 'u', displayName: 'Ada' }]);
  });

  it('a 403 on the user list is a forbidden ApiError', async () => {
    mockServer.use(http.get('/api/v1/admin/users', () => HttpResponse.json({ title: 'Nope' }, { status: 403 })));
    await expect(new HttpAdminUsersClient().listUsers()).rejects.toMatchObject({ status: 403, kind: 'forbidden' });
  });

  it('the LastAdmin 409 on revoke carries its code', async () => {
    mockServer.use(http.post('/api/v1/personas/revoke', () => HttpResponse.json({ title: 'Last admin', code: 'LastAdmin' }, { status: 409 })));
    const err = await new HttpPersonaClient().revoke('u', 'r').catch((e: unknown) => e);
    expect(err).toBeInstanceOf(ApiError);
    expect(err).toMatchObject({ status: 409, code: 'LastAdmin' });
  });
});

describe('HttpProjectClient archived and restore', () => {
  it('lists archived projects with the status filter and restores by id', async () => {
    let listSearch = '';
    let restorePath = '';
    mockServer.use(
      http.get('/api/v1/projects', ({ request }) => {
        listSearch = new URL(request.url).search;
        return HttpResponse.json([]);
      }),
      http.post('/api/v1/projects/:id/restore', ({ request }) => {
        restorePath = new URL(request.url).pathname;
        return new HttpResponse(null, { status: 204 });
      }),
    );
    const client = new HttpProjectClient();
    await client.listArchivedProjects();
    await client.restoreProject('p 1');
    expect(listSearch).toBe('?status=archived');
    expect(restorePath).toBe('/api/v1/projects/p%201/restore');
  });

  it('a 403 on restore is a forbidden ApiError', async () => {
    mockServer.use(http.post('/api/v1/projects/:id/restore', () => HttpResponse.json({ title: 'No' }, { status: 403 })));
    await expect(new HttpProjectClient().restoreProject('p')).rejects.toMatchObject({ status: 403 });
  });
});
