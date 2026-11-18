/**
 * File: HttpWorkflowRunReadClient.test.ts
 * The one place this chunk tests the real HTTP client against mocked network responses (MSW
 * node server, not a fake interface) -- everywhere else, component tests mock the client
 * interfaces per this chunk's Definition of Done. This file exists specifically to prove
 * `apiFetch`/`mapping.ts`/`ApiError.fromResponse` behave correctly end to end, which a fake
 * interface implementation can't exercise at all.
 */
import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { mockServer } from './mocks/server';
import { HttpWorkflowRunReadClient } from './HttpWorkflowRunReadClient';
import { ApiError } from './errors';

const client = new HttpWorkflowRunReadClient();

describe('HttpWorkflowRunReadClient (real client, mocked network)', () => {
  it('getRunDetail maps a real-shaped 200 response into a RunDetail', async () => {
    mockServer.use(
      http.get('/api/v1/runs/:runId', ({ params }) =>
        HttpResponse.json({
          runId: params.runId,
          status: 'Completed',
          workflowVersionId: 'wf-9',
          startedAt: '2026-01-01T00:00:00Z',
          completedAt: '2026-01-01T00:10:00Z',
          outputPayloadJson: '{"ok":true}',
        }),
      ),
    );

    const detail = await client.getRunDetail('run-9');
    expect(detail.status).toBe('Completed');
    expect(detail.completedAt).toBeInstanceOf(Date);
    expect(detail.outputPayloadJson).toBe('{"ok":true}');
  });

  it('throws a not-found ApiError on a real 404 ProblemDetails response', async () => {
    mockServer.use(
      http.get('/api/v1/runs/:runId', () =>
        HttpResponse.json({ title: "Run 'missing' was not found." }, { status: 404 }),
      ),
    );

    await expect(client.getRunDetail('missing')).rejects.toMatchObject({
      kind: 'not-found',
      message: "Run 'missing' was not found.",
    } satisfies Partial<ApiError>);
  });

  it('listRuns maps a paged response, parsing dates on every item', async () => {
    mockServer.use(
      http.get('/api/v1/runs', () =>
        HttpResponse.json({
          items: [
            {
              runId: 'r1',
              status: 'Running',
              workflowVersionId: 'wf-1',
              startedAt: '2026-01-01T00:00:00Z',
              completedAt: null,
              outputPayloadJson: null,
            },
          ],
          nextCursor: 'cursor-2',
        }),
      ),
    );

    const page = await client.listRuns(null, 10);
    expect(page.nextCursor).toBe('cursor-2');
    expect(page.items[0].startedAt).toBeInstanceOf(Date);
  });

  it('listRuns sends every filter and the cursor to the server, and omits the ones not set', async () => {
    let seen: URL | null = null;
    mockServer.use(
      http.get('/api/v1/runs', ({ request }) => {
        seen = new URL(request.url);
        return HttpResponse.json({ items: [], nextCursor: null });
      }),
    );

    await client.listRuns('c1', 25, { projectId: 'p1', status: 'Failed', workflowId: 'w1', from: '2026-01-01', to: '2026-01-31' });
    expect(Object.fromEntries(seen!.searchParams)).toEqual({ cursor: 'c1', pageSize: '25', projectId: 'p1', status: 'Failed', workflowId: 'w1', from: '2026-01-01', to: '2026-01-31' });

    await client.listRuns(null, 25, { projectId: null, status: null });
    expect(Object.fromEntries(seen!.searchParams)).toEqual({ pageSize: '25' });
  });
});
