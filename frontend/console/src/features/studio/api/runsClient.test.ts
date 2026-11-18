// File: runsClient.test.ts
// Proves the real HttpRunsClient's write calls (cancel, rerun) send the documented request shape
// through the real apiFetch, and that a 409 surfaces as ApiError, against a stubbed fetch.

import { afterEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/shared/api/errors';
import { HttpRunsClient } from './runsClient';

afterEach(() => vi.unstubAllGlobals());

/** Reads a header from a recorded fetch init, whatever header container apiFetch used. */
function header(init: RequestInit, name: string): string | null {
  return new Headers(init.headers).get(name);
}

describe('HttpRunsClient', () => {
  it('cancelRun POSTs to the cancel route with an Idempotency-Key and the reason', async () => {
    const fetchMock = vi.fn().mockResolvedValue(new Response(JSON.stringify({ runId: 'run-1', cancellationRequested: true }), { status: 202 }));
    vi.stubGlobal('fetch', fetchMock);
    await new HttpRunsClient().cancelRun('run 1', 'no longer needed');
    const [url, init] = fetchMock.mock.calls[0];
    expect(url).toBe('/api/v1/runs/run%201/cancel');
    expect(init.method).toBe('POST');
    expect(header(init, 'Idempotency-Key')).toMatch(/^console-cancel-/);
    expect(JSON.parse(init.body)).toEqual({ reason: 'no longer needed' });
  });

  it('cancelRun sends an empty body when no reason is given', async () => {
    const fetchMock = vi.fn().mockResolvedValue(new Response(JSON.stringify({ runId: 'run-1', cancellationRequested: true }), { status: 202 }));
    vi.stubGlobal('fetch', fetchMock);
    await new HttpRunsClient().cancelRun('run-1');
    expect(JSON.parse(fetchMock.mock.calls[0][1].body)).toEqual({});
  });

  it('rerun POSTs to the rerun route with an Idempotency-Key and returns the new run id', async () => {
    const fetchMock = vi.fn().mockResolvedValue(new Response(JSON.stringify({ runId: 'run-2' }), { status: 202 }));
    vi.stubGlobal('fetch', fetchMock);
    const result = await new HttpRunsClient().rerun('run-1');
    const [url, init] = fetchMock.mock.calls[0];
    expect(url).toBe('/api/v1/runs/run-1/rerun');
    expect(init.method).toBe('POST');
    expect(header(init, 'Idempotency-Key')).toMatch(/^console-rerun-/);
    expect(result).toEqual({ runId: 'run-2' });
  });

  it('uses a fresh Idempotency-Key for each call', async () => {
    const fetchMock = vi.fn().mockImplementation(() => Promise.resolve(new Response(JSON.stringify({ runId: 'x' }), { status: 202 })));
    vi.stubGlobal('fetch', fetchMock);
    const client = new HttpRunsClient();
    await client.rerun('run-1');
    await client.rerun('run-1');
    expect(header(fetchMock.mock.calls[0][1], 'Idempotency-Key')).not.toBe(header(fetchMock.mock.calls[1][1], 'Idempotency-Key'));
  });

  it('surfaces a 409 from rerun and from cancelRun as ApiError with status 409', async () => {
    const conflict = () => Promise.resolve(new Response(JSON.stringify({ title: 'conflict' }), { status: 409, headers: { 'Content-Type': 'application/problem+json' } }));
    vi.stubGlobal('fetch', vi.fn().mockImplementation(conflict));
    const client = new HttpRunsClient();
    await expect(client.rerun('run-1')).rejects.toMatchObject({ status: 409 });
    await expect(client.rerun('run-1')).rejects.toBeInstanceOf(ApiError);
    await expect(client.cancelRun('run-1')).rejects.toMatchObject({ status: 409 });
  });
});
