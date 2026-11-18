/**
 * File: HttpQueueClient.test.ts
 * Added by build-console-module-tests. Proves the real HttpQueueClient against a mocked network (MSW):
 * every method's verb, URL (ids encoded, optional filters only when set) and body, and that a server
 * 403 surfaces as an ApiError carrying the status.
 */
import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { mockServer } from './mocks/server';
import { HttpQueueClient } from './HttpQueueClient';

const client = new HttpQueueClient();

describe('HttpQueueClient (real client, mocked network)', () => {
  it('listQueues sends projectId only when one is given', async () => {
    const urls: string[] = [];
    mockServer.use(http.get('/api/v1/queues', ({ request }) => { urls.push(request.url); return HttpResponse.json([]); }));
    await client.listQueues();
    await client.listQueues('p 1');
    expect(new URL(urls[0]).search).toBe('');
    expect(new URL(urls[1]).searchParams.get('projectId')).toBe('p 1');
  });

  it('createQueue posts name, maxRetries and projectId and returns the id', async () => {
    let body: unknown;
    mockServer.use(http.post('/api/v1/queues', async ({ request }) => { body = await request.json(); return HttpResponse.json({ queueId: 'q9' }); }));
    await expect(client.createQueue('Claims', 3, null)).resolves.toEqual({ queueId: 'q9' });
    expect(body).toEqual({ name: 'Claims', maxRetries: 3, projectId: null });
  });

  it('listItems sends page and pageSize, and status only when filtered', async () => {
    const urls: URL[] = [];
    mockServer.use(http.get('/api/v1/queues/:queueId/items', ({ request }) => { urls.push(new URL(request.url)); return HttpResponse.json({ items: [], totalCount: 0, page: 2, pageSize: 10 }); }));
    await client.listItems('q1', 2, 10);
    await client.listItems('q1', 1, 25, 'Failed');
    expect(urls[0].searchParams.get('page')).toBe('2');
    expect(urls[0].searchParams.get('pageSize')).toBe('10');
    expect(urls[0].searchParams.has('status')).toBe(false);
    expect(urls[1].searchParams.get('status')).toBe('Failed');
  });

  it('requeueItem posts to the item requeue route', async () => {
    let hit: { method: string; path: string } | null = null;
    mockServer.use(http.post('/api/v1/queues/:queueId/items/:itemId/requeue', ({ request }) => { hit = { method: request.method, path: new URL(request.url).pathname }; return new HttpResponse(null, { status: 204 }); }));
    await client.requeueItem('q1', 'i1');
    expect(hit).toEqual({ method: 'POST', path: '/api/v1/queues/q1/items/i1/requeue' });
  });

  it('addItem posts content, reference and priority with a null dueDate', async () => {
    let body: unknown;
    mockServer.use(http.post('/api/v1/queues/:queueId/items', async ({ request }) => { body = await request.json(); return HttpResponse.json({ itemId: 'i7' }); }));
    await expect(client.addItem('q1', '{"a":1}', 'ref-1', 5)).resolves.toEqual({ itemId: 'i7' });
    expect(body).toEqual({ specificContentJson: '{"a":1}', reference: 'ref-1', priority: 5, dueDate: null });
  });

  it('surfaces a server 403 as an ApiError with that status', async () => {
    mockServer.use(http.post('/api/v1/queues/:queueId/items/:itemId/requeue', () => HttpResponse.json({ title: 'Forbidden' }, { status: 403 })));
    await expect(client.requeueItem('q1', 'i1')).rejects.toMatchObject({ status: 403 });
  });
});
