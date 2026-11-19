/**
 * File: HttpConnectionWizardClients.test.ts
 * Added 2026-11-19 (build-connection-wizard). Proves the two real HTTP clients of the wizard put the exact request on the
 * wire with `fetch` spied (no real network): every route, verb and body; the approval and the allowed-host approve and
 * remove send the row version as a quoted `If-Match`; the approval body carries the two hashes only; the latest
 * submission maps a 404 to null; ids are encoded; and no body ever carries a tenant, user or secret.
 */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { clearToken, setToken } from '@/features/auth/tokenStore';
import { ApiError } from './errors';
import { HttpConnectionWizardClient, HttpCredentialScopesClient } from './HttpConnectionWizardClients';

/** Replaces `fetch` with one that answers the given status and JSON body, and returns the spy. */
function stubFetch(status: number, body: unknown = undefined) {
  const spy = vi.fn().mockResolvedValue(new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }));
  vi.stubGlobal('fetch', spy);
  return spy;
}

const url = (spy: ReturnType<typeof vi.fn>): string => spy.mock.calls[0][0];
const init = (spy: ReturnType<typeof vi.fn>): RequestInit & { headers: Record<string, string> } => spy.mock.calls[0][1];
const bodyOf = (spy: ReturnType<typeof vi.fn>): unknown => JSON.parse(init(spy).body as string);

beforeEach(() => setToken('test-token'));
afterEach(() => {
  vi.unstubAllGlobals();
  clearToken();
});

describe('HttpConnectionWizardClient', () => {
  it('lists the connection types', async () => {
    const spy = stubFetch(200, []);
    await new HttpConnectionWizardClient().listTypes();
    expect(url(spy)).toBe('/api/v1/connection-types');
    expect(init(spy).method).toBe('GET');
    expect(init(spy).headers.Authorization).toBe('Bearer test-token');
  });

  it('creates and updates through the wizard routes', async () => {
    const input = { typeKey: 'rest-api', name: 'Orders', baseUrl: 'https://a.example.com', credentialScopeName: 'orders-read', operations: [] };
    let spy = stubFetch(201, {});
    await new HttpConnectionWizardClient().create(input);
    expect(url(spy)).toBe('/api/v1/connections/wizard');
    expect(init(spy).method).toBe('POST');
    expect(bodyOf(spy)).toEqual(input);
    spy = stubFetch(200, {});
    await new HttpConnectionWizardClient().update('c/1', input);
    expect(url(spy)).toBe('/api/v1/connections/c%2F1/wizard');
    expect(init(spy).method).toBe('PUT');
  });

  it('requests and reads tests', async () => {
    let spy = stubFetch(202, {});
    await new HttpConnectionWizardClient().requestTest('c1', { revisionId: 'r1', kind: 'sampleRequest', method: 'GET', url: 'https://a.example.com/v1/orders' });
    expect(url(spy)).toBe('/api/v1/connections/c1/tests');
    expect(bodyOf(spy)).toEqual({ revisionId: 'r1', kind: 'sampleRequest', method: 'GET', url: 'https://a.example.com/v1/orders' });
    spy = stubFetch(200, {});
    await new HttpConnectionWizardClient().getTest('c1', 't1');
    expect(url(spy)).toBe('/api/v1/connections/c1/tests/t1');
  });

  it('previews a file import on the preview route only, sending format and content', async () => {
    const spy = stubFetch(200, { manifestJson: '{}', hint: { baseUrl: null, authType: null }, skipped: [], warnings: [] });
    const preview = await new HttpConnectionWizardClient().previewImport('openapi', '{"openapi":"3.0.0"}');
    expect(url(spy)).toBe('/api/v1/connector-definitions/import/preview');
    expect(init(spy).method).toBe('POST');
    expect(bodyOf(spy)).toEqual({ format: 'openapi', content: '{"openapi":"3.0.0"}' });
    expect(preview.manifestJson).toBe('{}');
  });

  it('queues and reads an import by link', async () => {
    let spy = stubFetch(202, {});
    await new HttpConnectionWizardClient().importByUrl({ format: 'openapi', url: 'https://a.example.com/openapi.json', connectionId: 'c1' });
    expect(url(spy)).toBe('/api/v1/connector-definitions/import/url');
    expect(init(spy).method).toBe('POST');
    expect(bodyOf(spy)).toEqual({ format: 'openapi', url: 'https://a.example.com/openapi.json', connectionId: 'c1' });
    spy = stubFetch(200, {});
    await new HttpConnectionWizardClient().getImportJob('j1');
    expect(url(spy)).toBe('/api/v1/connector-definitions/import/url/j1');
  });

  it('submits, reads the review view, and maps no submission to null', async () => {
    let spy = stubFetch(201, {});
    await new HttpConnectionWizardClient().submit('c1');
    expect(url(spy)).toBe('/api/v1/connections/c1/submit');
    expect(init(spy).method).toBe('POST');
    spy = stubFetch(200, { submission: {} });
    expect(await new HttpConnectionWizardClient().getLatestSubmission('c1')).toEqual({ submission: {} });
    expect(url(spy)).toBe('/api/v1/connections/c1/submission');
    stubFetch(404, { title: 'Not found' });
    expect(await new HttpConnectionWizardClient().getLatestSubmission('c1')).toBeNull();
    stubFetch(500, { title: 'Server error' });
    await expect(new HttpConnectionWizardClient().getLatestSubmission('c1')).rejects.toBeInstanceOf(ApiError);
    spy = stubFetch(200, {});
    await new HttpConnectionWizardClient().getSubmission('s1');
    expect(url(spy)).toBe('/api/v1/connections/submissions/s1');
  });

  it('approves with a quoted If-Match and only the two hashes in the body', async () => {
    const spy = stubFetch(204);
    await new HttpConnectionWizardClient().approve('s1', { rowVersion: '00000000000000D2', manifestSha256: 'aa', revisionSha256: 'bb' });
    expect(url(spy)).toBe('/api/v1/connections/submissions/s1/approve');
    expect(init(spy).method).toBe('POST');
    expect(init(spy).headers['If-Match']).toBe('"00000000000000D2"');
    expect(bodyOf(spy)).toEqual({ manifestSha256: 'aa', revisionSha256: 'bb' });
  });

  it('withdraws and generates draft tools', async () => {
    let spy = stubFetch(204);
    await new HttpConnectionWizardClient().withdraw('s1');
    expect(url(spy)).toBe('/api/v1/connections/submissions/s1/withdraw');
    spy = stubFetch(201, []);
    await new HttpConnectionWizardClient().generateDraftTools('c1', { operationKeys: ['list_orders'] });
    expect(url(spy)).toBe('/api/v1/connections/c1/draft-tools');
    expect(bodyOf(spy)).toEqual({ operationKeys: ['list_orders'] });
  });

  it('surfaces a maker-checker refusal as a forbidden ApiError with its code', async () => {
    stubFetch(403, { title: 'Forbidden', code: 'MAKER_CHECKER' });
    const error = await new HttpConnectionWizardClient().approve('s1', { rowVersion: 'x', manifestSha256: 'a', revisionSha256: 'b' }).catch((e: unknown) => e);
    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).code).toBe('MAKER_CHECKER');
    expect((error as ApiError).kind).toBe('forbidden');
  });
});

describe('HttpCredentialScopesClient', () => {
  it('lists scopes, with the target type filter only when given', async () => {
    let spy = stubFetch(200, []);
    await new HttpCredentialScopesClient().list();
    expect(url(spy)).toBe('/api/v1/credential-scopes');
    spy = stubFetch(200, []);
    await new HttpCredentialScopesClient().list('HttpApi');
    expect(url(spy)).toBe('/api/v1/credential-scopes?targetType=HttpApi');
  });

  it('adds a host with or without a port', async () => {
    let spy = stubFetch(201, {});
    await new HttpCredentialScopesClient().addHost('HttpApi', 'orders-read', 'api.example.com', 8443);
    expect(url(spy)).toBe('/api/v1/credential-scopes/HttpApi/orders-read/allowed-hosts');
    expect(bodyOf(spy)).toEqual({ host: 'api.example.com', port: 8443 });
    spy = stubFetch(201, {});
    await new HttpCredentialScopesClient().addHost('HttpApi', 'orders-read', 'api.example.com');
    expect(bodyOf(spy)).toEqual({ host: 'api.example.com' });
  });

  it('approves and removes with a quoted If-Match', async () => {
    let spy = stubFetch(200, {});
    await new HttpCredentialScopesClient().approveHost('e1', '00000000000000E1');
    expect(url(spy)).toBe('/api/v1/credential-scopes/allowed-hosts/e1/approve');
    expect(init(spy).method).toBe('POST');
    expect(init(spy).headers['If-Match']).toBe('"00000000000000E1"');
    spy = stubFetch(204);
    await new HttpCredentialScopesClient().removeHost('e1', '00000000000000E1');
    expect(url(spy)).toBe('/api/v1/credential-scopes/allowed-hosts/e1');
    expect(init(spy).method).toBe('DELETE');
    expect(init(spy).headers['If-Match']).toBe('"00000000000000E1"');
  });
});
