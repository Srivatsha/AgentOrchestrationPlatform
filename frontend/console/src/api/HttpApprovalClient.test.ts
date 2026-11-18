/**
 * File: HttpApprovalClient.test.ts
 * Exercises the REAL `HttpApprovalClient` against mocked network responses (MSW), not a fake
 * interface: request URLs and bodies, the Idempotency-Key header, and the mapping of the Gateway's
 * real ApprovalTaskHttpResponse and detail shapes, plus the 403, 404 and 409 error kinds. The wire
 * JSON follows the Gateway contract in src/WebApiGateway/AgentPlatform.WebApiGateway.Api/Contracts/ApprovalContracts.cs.
 */
import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { mockServer } from './mocks/server';
import { HttpApprovalClient } from './HttpApprovalClient';

const client = new HttpApprovalClient();

const PENDING_WIRE = {
  taskId: '7d1f0c2e-0000-0000-0000-000000000001',
  runId: '0f420654-ddab-4ae9-b7af-233099a94048',
  nodeId: 'gate',
  nodeName: 'Manager sign-off',
  assigneeKind: 'role',
  assignee: 'Approver',
  status: 'Pending',
  createdAt: '2026-11-07T10:00:00Z',
  slaDueAt: '2026-11-07T12:00:00Z',
  slaBreached: false,
  workflowId: 'a1b2c3d4-0000-0000-0000-000000000009',
  workflowName: 'Claims intake',
  workflowVersionNumber: 3,
  resolvedBy: null,
  resolvedByName: null,
  decision: null,
  comment: null,
  resolvedAt: null,
};

describe('HttpApprovalClient (real client, mocked network)', () => {
  it('listPendingTasks calls state=pending, sends no assignee, and maps the real shape', async () => {
    let requestedUrl = '';
    mockServer.use(
      http.get('/api/v1/approvals', ({ request }) => {
        requestedUrl = request.url;
        return HttpResponse.json([PENDING_WIRE]);
      }),
    );

    const tasks = await client.listPendingTasks('ignored-user');

    const url = new URL(requestedUrl);
    expect(url.searchParams.get('state')).toBe('pending');
    expect(url.searchParams.has('assignee')).toBe(false);
    expect(tasks).toHaveLength(1);
    expect(tasks[0]).toMatchObject({
      taskId: PENDING_WIRE.taskId,
      nodeName: 'Manager sign-off',
      assigneeKind: 'role',
      assignee: 'Approver',
      workflowName: 'Claims intake',
      workflowVersionNumber: 3,
      slaBreached: false,
      resolvedAt: null,
    });
    expect(tasks[0].createdAt).toBeInstanceOf(Date);
    expect(tasks[0].slaDueAt.toISOString()).toBe('2026-11-07T12:00:00.000Z');
  });

  it('listResolvedTasks calls state=resolved (one bounded read) and maps decision, resolver, comment and time', async () => {
    let requestedUrl = '';
    mockServer.use(
      http.get('/api/v1/approvals', ({ request }) => {
        requestedUrl = request.url;
        return HttpResponse.json([
          {
            ...PENDING_WIRE,
            status: 'Resolved',
            resolvedBy: 'u-1',
            resolvedByName: 'Jordan Lee',
            decision: 'Rejected',
            comment: 'Amount is wrong',
            resolvedAt: '2026-11-07T10:30:00Z',
          },
        ]);
      }),
    );

    const tasks = await client.listResolvedTasks(25);

    const url = new URL(requestedUrl);
    expect(url.searchParams.get('state')).toBe('resolved');
    expect(url.searchParams.get('pageSize')).toBe('100');
    expect(tasks[0]).toMatchObject({ status: 'Resolved', resolvedByName: 'Jordan Lee', decision: 'Rejected', comment: 'Amount is wrong' });
    expect(tasks[0].resolvedAt?.toISOString()).toBe('2026-11-07T10:30:00.000Z');
  });

  it('getTask maps the task and passes run input, preceding output and truncated through unchanged', async () => {
    mockServer.use(
      http.get('/api/v1/approvals/:taskId', () =>
        HttpResponse.json({ task: PENDING_WIRE, runInputJson: '{"a":1}', precedingOutputJson: null, truncated: true }),
      ),
    );

    const detail = await client.getTask(PENDING_WIRE.taskId);

    expect(detail.task.nodeName).toBe('Manager sign-off');
    expect(detail.runInputJson).toBe('{"a":1}');
    expect(detail.precedingOutputJson).toBeNull();
    expect(detail.truncated).toBe(true);
  });

  it('getTask turns a 404 into a not-found ApiError', async () => {
    mockServer.use(http.get('/api/v1/approvals/:taskId', () => HttpResponse.json({ title: 'not here' }, { status: 404 })));
    await expect(client.getTask('x')).rejects.toMatchObject({ kind: 'not-found', status: 404 });
  });

  it('a list 403 is a forbidden ApiError', async () => {
    mockServer.use(http.get('/api/v1/approvals', () => new HttpResponse(null, { status: 403 })));
    await expect(client.listPendingTasks('u')).rejects.toMatchObject({ kind: 'forbidden', status: 403 });
  });

  it('resolve POSTs the decision and comment with a task-scoped Idempotency-Key', async () => {
    let body: unknown;
    let key: string | null = null;
    mockServer.use(
      http.post('/api/v1/approvals/:taskId/resolve', async ({ request }) => {
        body = await request.json();
        key = request.headers.get('Idempotency-Key');
        return new HttpResponse(null, { status: 204 });
      }),
    );

    await client.resolve('task-9', 'approved', 'looks right');

    expect(body).toEqual({ decision: 'approved', comment: 'looks right' });
    expect(key).toMatch(/^resolve-task-9-.+/);
  });

  it('resolve maps 409 to already-resolved, 403 to forbidden and 404 to not-found', async () => {
    for (const [status, kind] of [
      [409, 'already-resolved'],
      [403, 'forbidden'],
      [404, 'not-found'],
    ] as const) {
      mockServer.use(http.post('/api/v1/approvals/:taskId/resolve', () => HttpResponse.json({ title: 't' }, { status })));
      await expect(client.resolve('t', 'approved')).rejects.toMatchObject({ kind, status });
    }
  });

  it('resolve refuses a rejection without a comment before any request is made', async () => {
    let called = false;
    mockServer.use(
      http.post('/api/v1/approvals/:taskId/resolve', () => {
        called = true;
        return new HttpResponse(null, { status: 204 });
      }),
    );
    await expect(client.resolve('t', 'rejected', '  ')).rejects.toMatchObject({ kind: 'validation' });
    expect(called).toBe(false);
  });
});
