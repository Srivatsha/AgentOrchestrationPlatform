/**
 * File: HttpConnectorFrameworkClients.test.ts
 * Added 2026-11-18 (build-connector-framework, revision 1). Proves the three real HTTP clients of the connector framework
 * (definitions, connections, artifacts) put the exact request on the wire with `fetch` spied (no real network): every
 * method's route, verb and body; the publish and activate calls send the row version as a quoted `If-Match`; the query
 * strings of the two lists; a test request with and without a revision; the import and export routes; and the artifact
 * download, which sends the bearer token, returns a Blob on 200 and maps 404 to `not-found` and a rejected fetch to
 * `network`. No fixture holds a secret.
 */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { clearToken, setToken } from '@/features/auth/tokenStore';
import { ApiError } from './errors';
import { HttpArtifactClient, HttpConnectionsClient, HttpConnectorDefinitionsClient } from './HttpConnectorFrameworkClients';

/** Replaces `fetch` with one that answers the given status and JSON body, and returns the spy. */
function stubFetch(status: number, body: unknown = undefined) {
  const spy = vi.fn().mockResolvedValue(new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }));
  vi.stubGlobal('fetch', spy);
  return spy;
}

/** The URL of the first call. */
const url = (spy: ReturnType<typeof vi.fn>): string => spy.mock.calls[0][0];

/** The request init of the first call. */
function init(spy: ReturnType<typeof vi.fn>): RequestInit & { headers: Record<string, string> } {
  return spy.mock.calls[0][1];
}

/** The parsed JSON body of the first call. */
const bodyOf = (spy: ReturnType<typeof vi.fn>): unknown => JSON.parse(init(spy).body as string);

beforeEach(() => setToken('test-token'));
afterEach(() => {
  vi.unstubAllGlobals();
  clearToken();
});

describe('HttpConnectorDefinitionsClient', () => {
  it('lists definitions, sending includeArchived only when true', async () => {
    let spy = stubFetch(200, []);
    await new HttpConnectorDefinitionsClient().listDefinitions();
    expect(url(spy)).toBe('/api/v1/connector-definitions');
    spy = stubFetch(200, []);
    await new HttpConnectorDefinitionsClient().listDefinitions({ includeArchived: false });
    expect(url(spy)).toBe('/api/v1/connector-definitions');
    spy = stubFetch(200, []);
    await new HttpConnectorDefinitionsClient().listDefinitions({ includeArchived: true });
    expect(url(spy)).toBe('/api/v1/connector-definitions?includeArchived=true');
    expect(init(spy).method).toBe('GET');
    expect(init(spy).headers.Authorization).toBe('Bearer test-token');
  });

  it('reads a definition and a version on their routes, encoding the id', async () => {
    let spy = stubFetch(200, { definition: {}, versions: [] });
    await new HttpConnectorDefinitionsClient().getDefinition('d-1');
    expect(url(spy)).toBe('/api/v1/connector-definitions/d-1');
    spy = stubFetch(200, {});
    await new HttpConnectorDefinitionsClient().getVersion('v-1');
    expect(url(spy)).toBe('/api/v1/connector-definitions/versions/v-1');
    spy = stubFetch(200, {});
    await new HttpConnectorDefinitionsClient().getDefinition('a/b');
    expect(url(spy)).toBe('/api/v1/connector-definitions/a%2Fb');
  });

  it('creates a definition with a POST whose body is the input only (no tenant, user or author)', async () => {
    const spy = stubFetch(201, { definitionId: 'd', definitionVersionId: 'v' });
    const input = { key: 'orders', engine: 'http', provider: 'generic', displayName: 'Orders', description: 'Order data', iconKey: 'box', manifest: { manifestVersion: 1 } };
    expect(await new HttpConnectorDefinitionsClient().createDefinition(input)).toEqual({ definitionId: 'd', definitionVersionId: 'v' });
    expect(url(spy)).toBe('/api/v1/connector-definitions');
    expect(init(spy).method).toBe('POST');
    expect(bodyOf(spy)).toEqual(input);
  });

  it('saves the draft manifest with a PUT whose body wraps the manifest', async () => {
    const spy = stubFetch(200, { definitionVersionId: 'v' });
    await new HttpConnectorDefinitionsClient().saveDraft('d-1', { manifestVersion: 1 });
    expect(url(spy)).toBe('/api/v1/connector-definitions/d-1/draft');
    expect(init(spy).method).toBe('PUT');
    expect(bodyOf(spy)).toEqual({ manifest: { manifestVersion: 1 } });
  });

  it('publishes with the row version as a quoted If-Match header', async () => {
    const spy = stubFetch(204);
    await new HttpConnectorDefinitionsClient().publishVersion('v', 'AB');
    expect(url(spy)).toBe('/api/v1/connector-definitions/versions/v/publish');
    expect(init(spy).method).toBe('POST');
    expect(init(spy).headers['If-Match']).toBe('"AB"');
    expect(init(spy).body).toBeUndefined();
  });

  it('surfaces a stale 409 and a missing-token 428 on publish as ApiErrors', async () => {
    stubFetch(409, { title: 'The version changed after it was reviewed; reload it' });
    await expect(new HttpConnectorDefinitionsClient().publishVersion('v', 'AB')).rejects.toMatchObject({ status: 409 });
    stubFetch(428, { title: 'Publishing requires an If-Match header' });
    await expect(new HttpConnectorDefinitionsClient().publishVersion('v', 'AB')).rejects.toBeInstanceOf(ApiError);
  });

  it('archives and deprecates on their own routes with a POST', async () => {
    let spy = stubFetch(204);
    await new HttpConnectorDefinitionsClient().archiveDefinition('d-1');
    expect(url(spy)).toBe('/api/v1/connector-definitions/d-1/archive');
    expect(init(spy).method).toBe('POST');
    spy = stubFetch(204);
    await new HttpConnectorDefinitionsClient().deprecateVersion('v-1');
    expect(url(spy)).toBe('/api/v1/connector-definitions/versions/v-1/deprecate');
    expect(init(spy).method).toBe('POST');
    spy = stubFetch(204);
    await new HttpConnectorDefinitionsClient().archiveVersion('v-1');
    expect(url(spy)).toBe('/api/v1/connector-definitions/versions/v-1/archive');
    expect(init(spy).method).toBe('POST');
  });

  it('exports a version as two-space indented JSON text', async () => {
    const spy = stubFetch(200, { manifestVersion: 1 });
    expect(await new HttpConnectorDefinitionsClient().exportVersion('v-1')).toBe('{\n  "manifestVersion": 1\n}');
    expect(url(spy)).toBe('/api/v1/connector-definitions/versions/v-1/export');
    expect(init(spy).method).toBe('GET');
  });

  it('imports a file by posting the content and the target to the kind route', async () => {
    let spy = stubFetch(200, { definitionId: 'd', definitionVersionId: 'v', rowVersion: 'AB', hint: { baseUrl: null, authType: null }, skipped: [], warnings: [] });
    const result = await new HttpConnectorDefinitionsClient().importFile('openapi', '{"openapi":"3.0.0"}', { key: 'orders', displayName: 'Orders' });
    expect(result.definitionVersionId).toBe('v');
    expect(url(spy)).toBe('/api/v1/connector-definitions/import/openapi');
    expect(init(spy).method).toBe('POST');
    expect(bodyOf(spy)).toEqual({ content: '{"openapi":"3.0.0"}', key: 'orders', displayName: 'Orders' });
    spy = stubFetch(200, {});
    await new HttpConnectorDefinitionsClient().importFile('postman', 'x', { definitionId: 'd-1' });
    expect(url(spy)).toBe('/api/v1/connector-definitions/import/postman');
    expect(bodyOf(spy)).toEqual({ content: 'x', definitionId: 'd-1' });
    spy = stubFetch(200, {});
    await new HttpConnectorDefinitionsClient().importFile('manifest', 'y', {});
    expect(url(spy)).toBe('/api/v1/connector-definitions/import/manifest');
    expect(bodyOf(spy)).toEqual({ content: 'y' });
  });

  it('keeps the code and the per-path errors of an import refusal', async () => {
    stubFetch(400, { title: 'The file is too complex.', code: 'IMPORT_TOO_COMPLEX' });
    await expect(new HttpConnectorDefinitionsClient().importFile('openapi', 'x', {})).rejects.toMatchObject({ status: 400, code: 'IMPORT_TOO_COMPLEX' });
  });
});

describe('HttpConnectionsClient', () => {
  const revision = { baseUrl: 'https://api.example.com/v1', parameters: { region: 'eu' }, credentialTargetType: 'ApiKey', credentialScopeName: 'orders-read', maxRecordsPerCall: 100 };

  it('lists connections with the exact query string', async () => {
    let spy = stubFetch(200, []);
    await new HttpConnectionsClient().listConnections();
    expect(url(spy)).toBe('/api/v1/connections');
    spy = stubFetch(200, []);
    await new HttpConnectionsClient().listConnections({ definitionId: 'd-1' });
    expect(url(spy)).toBe('/api/v1/connections?definitionId=d-1');
    spy = stubFetch(200, []);
    await new HttpConnectionsClient().listConnections({ includeArchived: true });
    expect(url(spy)).toBe('/api/v1/connections?includeArchived=true');
    spy = stubFetch(200, []);
    await new HttpConnectionsClient().listConnections({ definitionId: 'd-1', includeArchived: true });
    expect(url(spy)).toBe('/api/v1/connections?definitionId=d-1&includeArchived=true');
    spy = stubFetch(200, []);
    await new HttpConnectionsClient().listConnections({ definitionId: null, includeArchived: false });
    expect(url(spy)).toBe('/api/v1/connections');
  });

  it('reads a connection and a revision on their routes', async () => {
    let spy = stubFetch(200, { connection: {}, revisions: [] });
    await new HttpConnectionsClient().getConnection('c-1');
    expect(url(spy)).toBe('/api/v1/connections/c-1');
    spy = stubFetch(200, {});
    await new HttpConnectionsClient().getRevision('r-1');
    expect(url(spy)).toBe('/api/v1/connections/revisions/r-1');
  });

  it('creates a connection with a POST whose body is the binding and the revision content (credential names only)', async () => {
    const spy = stubFetch(201, { connectionId: 'c', revisionId: 'r' });
    await new HttpConnectionsClient().createConnection({ definitionId: 'd-1', name: 'Orders prod', description: 'x', ...revision });
    expect(url(spy)).toBe('/api/v1/connections');
    expect(init(spy).method).toBe('POST');
    expect(bodyOf(spy)).toEqual({ definitionId: 'd-1', name: 'Orders prod', description: 'x', ...revision });
  });

  it('renames with a PUT and saves the draft revision with a PUT', async () => {
    let spy = stubFetch(204);
    await new HttpConnectionsClient().updateConnection('c-1', { name: 'N', description: 'D' });
    expect(url(spy)).toBe('/api/v1/connections/c-1');
    expect(init(spy).method).toBe('PUT');
    expect(bodyOf(spy)).toEqual({ name: 'N', description: 'D' });
    spy = stubFetch(200, { revisionId: 'r' });
    await new HttpConnectionsClient().saveDraft('c-1', revision);
    expect(url(spy)).toBe('/api/v1/connections/c-1/draft');
    expect(init(spy).method).toBe('PUT');
    expect(bodyOf(spy)).toEqual(revision);
  });

  it('activates a revision with the row version as a quoted If-Match header', async () => {
    const spy = stubFetch(204);
    await new HttpConnectionsClient().activateRevision('r-1', 'AB');
    expect(url(spy)).toBe('/api/v1/connections/revisions/r-1/activate');
    expect(init(spy).method).toBe('POST');
    expect(init(spy).headers['If-Match']).toBe('"AB"');
  });

  it('discards the draft and archives on their own routes with a POST', async () => {
    let spy = stubFetch(204);
    await new HttpConnectionsClient().discardDraft('c-1');
    expect(url(spy)).toBe('/api/v1/connections/c-1/discard-draft');
    expect(init(spy).method).toBe('POST');
    spy = stubFetch(204);
    await new HttpConnectionsClient().archiveConnection('c-1');
    expect(url(spy)).toBe('/api/v1/connections/c-1/archive');
    expect(init(spy).method).toBe('POST');
  });

  it('requests a test with an empty body for the Active revision, and with the revision id when given', async () => {
    let spy = stubFetch(202, { testId: 't', status: 'Pending' });
    await new HttpConnectionsClient().requestTest('c-1');
    expect(url(spy)).toBe('/api/v1/connections/c-1/tests');
    expect(init(spy).method).toBe('POST');
    expect(bodyOf(spy)).toEqual({});
    spy = stubFetch(202, { testId: 't', status: 'Pending' });
    await new HttpConnectionsClient().requestTest('c-1', 'r-1');
    expect(bodyOf(spy)).toEqual({ revisionId: 'r-1' });
  });

  it('reads a test on its own route', async () => {
    const spy = stubFetch(200, { testId: 't-1', status: 'Running' });
    expect((await new HttpConnectionsClient().getTest('c-1', 't-1')).status).toBe('Running');
    expect(url(spy)).toBe('/api/v1/connections/c-1/tests/t-1');
    expect(init(spy).method).toBe('GET');
  });

  it('words a test already open (409) and a rate limit (429) as ApiErrors with their status', async () => {
    stubFetch(409, { title: 'A test is already open' });
    await expect(new HttpConnectionsClient().requestTest('c-1')).rejects.toMatchObject({ status: 409 });
    stubFetch(429, { title: 'Too many tests' });
    await expect(new HttpConnectionsClient().requestTest('c-1')).rejects.toMatchObject({ status: 429 });
  });
});

describe('HttpArtifactClient', () => {
  it('reads artifact metadata', async () => {
    const spy = stubFetch(200, { artifactId: 'a-1' });
    expect((await new HttpArtifactClient().getMetadata('a-1')).artifactId).toBe('a-1');
    expect(url(spy)).toBe('/api/v1/artifacts/a-1');
  });

  it('downloads with the bearer token and returns the body as a Blob on 200', async () => {
    const spy = vi.fn().mockResolvedValue(new Response('col1,col2\n1,2\n', { status: 200, headers: { 'Content-Type': 'text/csv' } }));
    vi.stubGlobal('fetch', spy);
    const blob = await new HttpArtifactClient().download('a-1');
    expect(spy.mock.calls[0][0]).toBe('/api/v1/artifacts/a-1/content');
    expect(spy.mock.calls[0][1].headers.Authorization).toBe('Bearer test-token');
    expect(blob).toBeInstanceOf(Blob);
    expect(await blob.text()).toBe('col1,col2\n1,2\n');
  });

  it('sends no Authorization header when there is no token', async () => {
    clearToken();
    const spy = vi.fn().mockResolvedValue(new Response('x', { status: 200 }));
    vi.stubGlobal('fetch', spy);
    await new HttpArtifactClient().download('a-1');
    expect(spy.mock.calls[0][1].headers.Authorization).toBeUndefined();
  });

  it('throws a not-found ApiError on 404 and a network ApiError when fetch rejects', async () => {
    stubFetch(404, { title: 'Not found' });
    await expect(new HttpArtifactClient().download('a-1')).rejects.toMatchObject({ kind: 'not-found', status: 404 });
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('Failed to fetch')));
    const failure = await new HttpArtifactClient().download('a-1').catch((e: unknown) => e);
    expect(failure).toBeInstanceOf(ApiError);
    expect(failure).toMatchObject({ kind: 'network', status: null });
  });

  it('reads the retention setting as a number and sets it with a PUT body of retentionDays', async () => {
    let spy = stubFetch(200, { retentionDays: 30 });
    expect(await new HttpArtifactClient().getRetentionDays()).toBe(30);
    expect(url(spy)).toBe('/api/v1/artifacts/settings');
    expect(init(spy).method).toBe('GET');
    spy = stubFetch(204);
    await new HttpArtifactClient().setRetentionDays(7);
    expect(url(spy)).toBe('/api/v1/artifacts/settings');
    expect(init(spy).method).toBe('PUT');
    expect(bodyOf(spy)).toEqual({ retentionDays: 7 });
  });
});
