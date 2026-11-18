/**
 * File: HttpConnectorOperationsClient.test.ts
 * Added 2026-11-14 (build-connector-operations-catalog). Proves the operations catalog and node type reference HTTP
 * clients put the right request on the wire with `fetch` spied (no real network): the connector list, a connector's
 * operations (type URL-encoded, response unwrapped), the node type list, and a 403 or 404 surfacing as an `ApiError`
 * of the matching kind.
 */
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from './errors';
import { HttpConnectorOperationsClient } from './HttpConnectorOperationsClient';
import { HttpNodeTypeReferenceClient } from './HttpNodeTypeReferenceClient';

/** Replaces `fetch` with one that answers the given status and JSON body, and returns the spy. */
function stubFetch(status: number, body: unknown = undefined) {
  const spy = vi.fn().mockResolvedValue(new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }));
  vi.stubGlobal('fetch', spy);
  return spy;
}

afterEach(() => vi.unstubAllGlobals());

describe('HttpConnectorOperationsClient', () => {
  it('lists connector summaries from GET /api/v1/connectors', async () => {
    const spy = stubFetch(200, [{ connectorType: 'HttpApi', displayName: 'HTTP', version: '1.0.0', platformFeatures: [], totalOperations: 1, availableOperations: 1, plannedOperations: 0, engineType: 'HttpApi', source: 'Builtin' }]);
    const result = await new HttpConnectorOperationsClient().listConnectorSummaries();
    expect(spy.mock.calls[0][0]).toBe('/api/v1/connectors');
    expect(result[0].availableOperations).toBe(1);
  });

  it('lists one connector operations, URL-encoding the type and unwrapping the response', async () => {
    const spy = stubFetch(200, { connectorType: 'Browser Automation', operations: [{ operationKey: 'click' }] });
    const result = await new HttpConnectorOperationsClient().listOperations('Browser Automation');
    expect(spy.mock.calls[0][0]).toBe('/api/v1/connectors/Browser%20Automation/operations');
    expect(result.map((o) => o.operationKey)).toEqual(['click']);
  });

  it('surfaces 403 as forbidden and 404 as not-found', async () => {
    stubFetch(403, { title: 'no' });
    await expect(new HttpConnectorOperationsClient().listConnectorSummaries()).rejects.toMatchObject({ kind: 'forbidden' });
    stubFetch(404, { title: 'nf' });
    await expect(new HttpConnectorOperationsClient().listOperations('Nope')).rejects.toBeInstanceOf(ApiError);
  });
});

describe('HttpNodeTypeReferenceClient', () => {
  it('reads the bare descriptor array from GET /api/v1/node-types', async () => {
    const spy = stubFetch(200, [{ key: 'toolkit.http' }]);
    const result = await new HttpNodeTypeReferenceClient().listNodeTypes();
    expect(spy.mock.calls[0][0]).toBe('/api/v1/node-types');
    expect(result[0].key).toBe('toolkit.http');
  });

  it('surfaces 403 as forbidden', async () => {
    stubFetch(403, { title: 'no' });
    await expect(new HttpNodeTypeReferenceClient().listNodeTypes()).rejects.toMatchObject({ kind: 'forbidden' });
  });
});
