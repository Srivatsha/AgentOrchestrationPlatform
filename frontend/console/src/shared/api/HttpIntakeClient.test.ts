/**
 * File: HttpIntakeClient.test.ts
 * Added 2026-11-20 (build-email-intake). Exercises the REAL `HttpIntakeClient` against mocked network responses (MSW): the route
 * of every call, the bodies (no tenant, user or project in a body), the message filter query, and the reading of the Gateway's
 * validation problem (`errors: { field: [code] }`) into `ApiError.errors` and of a 409's code into `detail`.
 */
import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { ApiError } from './errors';
import { HttpIntakeClient } from './HttpIntakeClient';
import { mockServer } from './mocks/server';

const client = new HttpIntakeClient();
const P = '11111111-0000-0000-0000-000000000001';
const I = '22222222-0000-0000-0000-000000000002';
const C = '33333333-0000-0000-0000-000000000003';

describe('HttpIntakeClient (real client, mocked network)', () => {
  it('lists, creates, updates, starts, stops and deletes on the project routes', async () => {
    const seen: string[] = [];
    let created: unknown = null;
    mockServer.use(
      http.get(`/api/v1/projects/${P}/intakes`, () => HttpResponse.json([])),
      http.post(`/api/v1/projects/${P}/intakes`, async ({ request }) => {
        created = await request.json();
        return HttpResponse.json({ intakeId: I }, { status: 201 });
      }),
      http.put(`/api/v1/projects/${P}/intakes/${I}`, () => HttpResponse.json({ intakeId: I })),
      http.post(`/api/v1/projects/${P}/intakes/${I}/start`, () => {
        seen.push('start');
        return HttpResponse.json({ intakeId: I, status: 'Running' });
      }),
      http.post(`/api/v1/projects/${P}/intakes/${I}/stop`, () => {
        seen.push('stop');
        return HttpResponse.json({ intakeId: I, status: 'Stopped' });
      }),
      http.delete(`/api/v1/projects/${P}/intakes/${I}`, () => {
        seen.push('delete');
        return new HttpResponse(null, { status: 204 });
      }),
    );
    expect(await client.listIntakes(P)).toEqual([]);
    await client.createIntake(P, { name: 'n', connectionId: C, folder: 'INBOX', processedAction: 'Keyword', targetKind: 'Queue', targetQueueId: I });
    expect(created).toEqual({ name: 'n', connectionId: C, folder: 'INBOX', processedAction: 'Keyword', targetKind: 'Queue', targetQueueId: I });
    expect(JSON.stringify(created)).not.toMatch(/tenant|userId|projectId/i);
    await client.updateIntake(P, I, { name: 'n', connectionId: C, folder: 'INBOX', processedAction: 'Keyword', targetKind: 'Queue', targetQueueId: I });
    expect((await client.startIntake(P, I)).status).toBe('Running');
    expect((await client.stopIntake(P, I)).status).toBe('Stopped');
    await client.deleteIntake(P, I);
    expect(seen).toEqual(['start', 'stop', 'delete']);
  });

  it('sends the message filter and size as a query, and none when there is none', async () => {
    const urls: string[] = [];
    mockServer.use(
      http.get(`/api/v1/projects/${P}/intakes/${I}/messages`, ({ request }) => {
        urls.push(new URL(request.url).search);
        return HttpResponse.json([]);
      }),
    );
    await client.listMessages(P, I);
    await client.listMessages(P, I, { state: 'Refused', take: 20 });
    expect(urls).toEqual(['', '?state=Refused&take=20']);
  });

  it('reads and saves mailbox details and requests and polls mailbox jobs', async () => {
    let jobBody: unknown = null;
    mockServer.use(
      http.get(`/api/v1/connections/${C}/revisions/${I}/mailbox-details`, () => HttpResponse.json({ protocol: 'imap', server: 's', port: 993, security: 'implicitTls', mailboxAddress: null })),
      http.put(`/api/v1/connections/${C}/draft/mailbox-details`, async ({ request }) => HttpResponse.json(await request.json())),
      http.post(`/api/v1/connections/${C}/mailbox-jobs`, async ({ request }) => {
        jobBody = await request.json();
        return HttpResponse.json({ jobId: 'j1', kind: 'Test', status: 'Pending' }, { status: 202 });
      }),
      http.get(`/api/v1/connections/${C}/mailbox-jobs/j1`, () => HttpResponse.json({ jobId: 'j1', kind: 'Test', status: 'Completed', resultCode: 'OK' })),
    );
    expect((await client.getMailboxDetails(C, I)).server).toBe('s');
    expect((await client.putMailboxDetails(C, { protocol: 'imap', server: 'x', port: 143, security: 'startTls', mailboxAddress: null })).port).toBe(143);
    expect((await client.requestMailboxJob(C, 'discover')).status).toBe('Pending');
    expect(jobBody).toEqual({ kind: 'discover' });
    expect((await client.getMailboxJob(C, 'j1')).resultCode).toBe('OK');
  });

  it('reads a validation problem into field codes and a conflict code into detail', async () => {
    mockServer.use(
      http.post(`/api/v1/projects/${P}/intakes`, () => HttpResponse.json({ title: 'The request is not valid.', status: 400, errors: { pollIntervalSeconds: ['POLL_INTERVAL_INVALID'], targetId: ['TARGET_NOT_IN_PROJECT'] } }, { status: 400 })),
      http.post(`/api/v1/projects/${P}/intakes/${I}/start`, () => HttpResponse.json({ title: 'Conflict.', status: 409, detail: 'CONNECTION_NOT_ACTIVE' }, { status: 409 })),
    );
    const bad = await client.createIntake(P, { name: 'n', connectionId: C, folder: 'INBOX', processedAction: 'Keyword', targetKind: 'Queue' }).catch((e: unknown) => e);
    expect(bad).toBeInstanceOf(ApiError);
    expect((bad as ApiError).errors).toEqual([
      { code: 'POLL_INTERVAL_INVALID', path: 'pollIntervalSeconds', message: 'POLL_INTERVAL_INVALID' },
      { code: 'TARGET_NOT_IN_PROJECT', path: 'targetId', message: 'TARGET_NOT_IN_PROJECT' },
    ]);
    const conflict = await client.startIntake(P, I).catch((e: unknown) => e);
    expect((conflict as ApiError).status).toBe(409);
    expect((conflict as ApiError).detail).toBe('CONNECTION_NOT_ACTIVE');
  });
});
