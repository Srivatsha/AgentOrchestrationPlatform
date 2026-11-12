/**
 * File: HttpProjectMembersClient.test.ts
 * Added by build-console-module-tests. Completes the HttpProjectClient coverage that
 * `HttpProjectClient.test.ts` (updateProject only) left open, against a mocked network (MSW): list,
 * create, archive, member add and remove, and a server 403 reaching the caller as an ApiError.
 */
import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { mockServer } from './mocks/server';
import { HttpProjectClient } from './HttpProjectClient';

const client = new HttpProjectClient();

describe('HttpProjectClient other methods (real client, mocked network)', () => {
  it('listProjects and listMembers read their routes', async () => {
    mockServer.use(
      http.get('/api/v1/projects', () => HttpResponse.json([{ projectId: 'p1' }])),
      http.get('/api/v1/projects/:projectId/members', ({ params }) => HttpResponse.json([{ projectId: params.projectId, userId: 'u1' }])),
    );
    await expect(client.listProjects()).resolves.toEqual([{ projectId: 'p1' }]);
    await expect(client.listMembers('p1')).resolves.toEqual([{ projectId: 'p1', userId: 'u1' }]);
  });

  it('createProject posts name and description and returns the id', async () => {
    let body: unknown;
    mockServer.use(
      http.post('/api/v1/projects', async ({ request }) => {
        body = await request.json();
        return HttpResponse.json({ projectId: 'p9' });
      }),
    );
    await expect(client.createProject('Claims', null)).resolves.toEqual({ projectId: 'p9' });
    expect(body).toEqual({ name: 'Claims', description: null });
  });

  it('archiveProject posts to the archive route', async () => {
    let path = '';
    mockServer.use(
      http.post('/api/v1/projects/:projectId/archive', ({ request }) => {
        path = new URL(request.url).pathname;
        return new HttpResponse(null, { status: 204 });
      }),
    );
    await client.archiveProject('p1');
    expect(path).toBe('/api/v1/projects/p1/archive');
  });

  it('addMember posts userId and personaRoleId; removeMember sends DELETE with both ids in the path', async () => {
    let body: unknown;
    let removed = '';
    mockServer.use(
      http.post('/api/v1/projects/:projectId/members', async ({ request }) => {
        body = await request.json();
        return new HttpResponse(null, { status: 204 });
      }),
      http.delete('/api/v1/projects/:projectId/members/:userId', ({ request }) => {
        removed = `${request.method} ${new URL(request.url).pathname}`;
        return new HttpResponse(null, { status: 204 });
      }),
    );
    await client.addMember('p1', 'u1', 'r1');
    await client.removeMember('p1', 'u1');
    expect(body).toEqual({ userId: 'u1', personaRoleId: 'r1' });
    expect(removed).toBe('DELETE /api/v1/projects/p1/members/u1');
  });

  it('surfaces a server 403 on archive as an ApiError with that status', async () => {
    mockServer.use(http.post('/api/v1/projects/:projectId/archive', () => HttpResponse.json({ title: 'Forbidden' }, { status: 403 })));
    await expect(client.archiveProject('p1')).rejects.toMatchObject({ status: 403 });
  });
});
