/**
 * File: HttpDashboardClient.test.ts
 * Added by build-console-module-tests. Proves the real HttpDashboardClient against a mocked network
 * (MSW): the summary window and optional (encoded) project filter, the per-project metrics route, and
 * that a 404 for an unknown project reaches the caller as an ApiError.
 */
import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { mockServer } from './mocks/server';
import { HttpDashboardClient } from './HttpDashboardClient';

const client = new HttpDashboardClient();

describe('HttpDashboardClient (real client, mocked network)', () => {
  it('getSummary sends windowDays and adds projectId only when one is given', async () => {
    const urls: URL[] = [];
    mockServer.use(
      http.get('/api/v1/dashboard/summary', ({ request }) => {
        urls.push(new URL(request.url));
        return HttpResponse.json({ runs: {} });
      }),
    );
    await client.getSummary(7);
    await client.getSummary(30, 'p 1');
    expect(urls[0].searchParams.get('windowDays')).toBe('7');
    expect(urls[0].searchParams.has('projectId')).toBe(false);
    expect(urls[1].searchParams.get('windowDays')).toBe('30');
    expect(urls[1].searchParams.get('projectId')).toBe('p 1');
  });

  it('getDaily sends days and adds projectId only when one is given', async () => {
    const urls: URL[] = [];
    mockServer.use(
      http.get('/api/v1/dashboard/daily', ({ request }) => {
        urls.push(new URL(request.url));
        return HttpResponse.json({ days: [] });
      }),
    );
    await client.getDaily(7);
    await client.getDaily(30, 'p 1');
    expect(urls[0].searchParams.get('days')).toBe('7');
    expect(urls[0].searchParams.has('projectId')).toBe(false);
    expect(urls[1].searchParams.get('days')).toBe('30');
    expect(urls[1].searchParams.get('projectId')).toBe('p 1');
  });

  it('getProjectMetrics reads the project metrics route with the id encoded', async () => {
    let path = '';
    mockServer.use(
      http.get('/api/v1/projects/:projectId/metrics', ({ request }) => {
        path = new URL(request.url).pathname;
        return HttpResponse.json({ workflowCount: 2 });
      }),
    );
    await expect(client.getProjectMetrics('a/b')).resolves.toEqual({ workflowCount: 2 });
    expect(path).toBe('/api/v1/projects/a%2Fb/metrics');
  });

  it('surfaces a 404 as an ApiError with that status', async () => {
    mockServer.use(http.get('/api/v1/dashboard/summary', () => HttpResponse.json({ title: 'Project not found.' }, { status: 404 })));
    await expect(client.getSummary(7, 'gone')).rejects.toMatchObject({ status: 404 });
  });
});
