/**
 * File: releaseOverviewClient.test.ts
 * Proves the REAL HttpReleaseOverviewClient's request shape against a mocked network (MSW): the
 * route, that only set filters reach the query string, that the bearer token is sent, and that a
 * 400 (bad cursor) and a 403 surface as ApiError with their status. Component tests elsewhere use a
 * fake of the interface; this is the test that the real implementation talks to the real route.
 */
import { afterEach, describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { mockServer } from '../../api/mocks/server';
import { ApiError } from '../../api/errors';
import { clearToken, setToken } from '../../auth/tokenStore';
import { WORKFLOW_REGISTRY_BASE_URL } from '../../studio/api/config';
import { HttpReleaseOverviewClient } from './releaseOverviewClient';

const ROUTE = `${WORKFLOW_REGISTRY_BASE_URL}/api/v1/workflows/release-overview`;
const page = { environments: ['Dev', 'Staging', 'Prod'], items: [], nextCursor: 'c2' };

afterEach(() => clearToken());

describe('HttpReleaseOverviewClient', () => {
  it('GETs the release-overview route with projectId, pageSize and cursor, and the bearer token', async () => {
    let seen: Request | null = null;
    mockServer.use(
      http.get(ROUTE, ({ request }) => {
        seen = request;
        return HttpResponse.json(page);
      }),
    );
    setToken('tok-1');
    const result = await new HttpReleaseOverviewClient().getOverview({ projectId: 'p 1', pageSize: 25, cursor: 'abc' });
    const url = new URL(seen!.url);
    expect(seen!.method).toBe('GET');
    expect(url.searchParams.get('projectId')).toBe('p 1');
    expect(url.searchParams.get('pageSize')).toBe('25');
    expect(url.searchParams.get('cursor')).toBe('abc');
    expect(seen!.headers.get('Authorization')).toBe('Bearer tok-1');
    expect(result).toEqual(page);
  });

  it('sends no query string for the all-projects first page without a page size', async () => {
    let search = 'unset';
    mockServer.use(
      http.get(ROUTE, ({ request }) => {
        search = new URL(request.url).search;
        return HttpResponse.json(page);
      }),
    );
    await new HttpReleaseOverviewClient().getOverview({ projectId: null, cursor: null });
    expect(search).toBe('');
  });

  it('surfaces a bad cursor (400) and a permission denial (403) as ApiError with the status', async () => {
    const client = new HttpReleaseOverviewClient();
    mockServer.use(http.get(ROUTE, () => HttpResponse.json({ title: 'Invalid cursor.' }, { status: 400 })));
    await expect(client.getOverview({ cursor: 'bad' })).rejects.toMatchObject({ status: 400 });
    mockServer.use(http.get(ROUTE, () => HttpResponse.json({ title: 'Forbidden' }, { status: 403 })));
    const err = await client.getOverview().catch((e: unknown) => e);
    expect(err).toBeInstanceOf(ApiError);
    expect((err as ApiError).status).toBe(403);
  });
});
