/**
 * File: HttpProjectLinksClient.test.ts
 * Added 2026-11-26 (build-project-connections A8). Proves the real project link client and the new login calls put the exact request on the wire
 * with `fetch` spied (no real network): every route, verb and body, ids encoded, the choices query leaving out the project for "outside a project",
 * a project id on Add a login, the usage route, the asset kind sent only when given, and no body ever carrying a tenant or user.
 */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { clearToken, setToken } from '@/features/auth/tokenStore';
import { ApiError } from './errors';
import { HttpAssetClient } from './HttpAssetClient';
import { HttpCredentialLoginsClient } from './HttpCredentialLoginsClient';
import { HttpProjectLinksClient } from './HttpProjectLinksClient';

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

describe('HttpProjectLinksClient', () => {
  it('reads the lists', async () => {
    let spy = stubFetch(200, []);
    await new HttpProjectLinksClient().listForConnection('c/1');
    expect(url(spy)).toBe('/api/v1/connections/c%2F1/project-links');
    spy = stubFetch(200, []);
    await new HttpProjectLinksClient().listForProject('p1');
    expect(url(spy)).toBe('/api/v1/projects/p1/connection-links');
    spy = stubFetch(200, []);
    await new HttpProjectLinksClient().listLinkable('p1');
    expect(url(spy)).toBe('/api/v1/projects/p1/linkable-connections');
    spy = stubFetch(200, []);
    await new HttpProjectLinksClient().listPending();
    expect(url(spy)).toBe('/api/v1/connection-links/pending');
  });

  it('asks for choices with the project, or without it for workflows outside a project', async () => {
    let spy = stubFetch(200, {});
    await new HttpProjectLinksClient().getChoices('c1', 'p1');
    expect(url(spy)).toBe('/api/v1/connection-links/choices?connectionId=c1&projectId=p1');
    spy = stubFetch(200, {});
    await new HttpProjectLinksClient().getChoices('c1', null);
    expect(url(spy)).toBe('/api/v1/connection-links/choices?connectionId=c1');
  });

  it('requests and changes with ids and the data scope only', async () => {
    let spy = stubFetch(201, { linkId: 'l', revisionId: 'r', status: 'WaitingForApproval' });
    await new HttpProjectLinksClient().request({ connectionId: 'c1', projectId: null, credentialAssetId: 'a1', dataScope: 'selected', operations: ['k1'] });
    expect(url(spy)).toBe('/api/v1/connection-links');
    expect(init(spy).method).toBe('POST');
    expect(bodyOf(spy)).toEqual({ connectionId: 'c1', projectId: null, credentialAssetId: 'a1', dataScope: 'selected', operations: ['k1'] });
    spy = stubFetch(200, {});
    await new HttpProjectLinksClient().change('l1', { credentialAssetId: 'a2', dataScope: 'all', operations: [] });
    expect(url(spy)).toBe('/api/v1/connection-links/l1');
    expect(init(spy).method).toBe('PUT');
    expect(bodyOf(spy)).toEqual({ credentialAssetId: 'a2', dataScope: 'all', operations: [] });
  });

  it('reads, decides, withdraws and removes', async () => {
    let spy = stubFetch(200, {});
    await new HttpProjectLinksClient().getRevision('r1');
    expect(url(spy)).toBe('/api/v1/connection-links/revisions/r1');
    spy = stubFetch(204);
    await new HttpProjectLinksClient().approve('r1', 'ok');
    expect(url(spy)).toBe('/api/v1/connection-links/revisions/r1/approve');
    expect(bodyOf(spy)).toEqual({ comment: 'ok' });
    spy = stubFetch(204);
    await new HttpProjectLinksClient().reject('r1');
    expect(url(spy)).toBe('/api/v1/connection-links/revisions/r1/reject');
    expect(bodyOf(spy)).toEqual({ comment: null });
    spy = stubFetch(204);
    await new HttpProjectLinksClient().withdraw('r1');
    expect(url(spy)).toBe('/api/v1/connection-links/revisions/r1/withdraw');
    expect(init(spy).method).toBe('POST');
    spy = stubFetch(204);
    await new HttpProjectLinksClient().remove('l1');
    expect(url(spy)).toBe('/api/v1/connection-links/l1');
    expect(init(spy).method).toBe('DELETE');
  });

  it('keeps the server\'s plain detail and code on a refusal', async () => {
    stubFetch(409, { title: 'Conflict', detail: 'A change is already waiting for approval.', code: 'CHANGE_PENDING' });
    const error = await new HttpProjectLinksClient().change('l1', { credentialAssetId: null, dataScope: 'all', operations: [] }).catch((e: unknown) => e);
    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).code).toBe('CHANGE_PENDING');
    expect((error as ApiError).detail).toBe('A change is already waiting for approval.');
  });
});

describe('login and asset calls added for project links', () => {
  it('sends the project id and the kind (never a value) with New login, reads the usage and the vault check', async () => {
    let spy = stubFetch(201, { assetId: 'a', loginName: 'n', targetType: 't', scopeName: 's', kind: 'UsernamePassword', vaultEntryName: 'credentials/t/t/s', fields: ['username', 'password'] });
    await new HttpCredentialLoginsClient().add({ connectionId: 'c1', loginName: 'L', kind: 'UsernamePassword', projectId: 'p1' });
    expect(url(spy)).toBe('/api/v1/credential-logins');
    expect(bodyOf(spy)).toEqual({ connectionId: 'c1', loginName: 'L', kind: 'UsernamePassword', projectId: 'p1' });
    spy = stubFetch(200, { name: 'n', kindLabel: 'SQL login', scope: 'project', lastChangedAt: null, lastChangedByName: null, connections: [] });
    await new HttpCredentialLoginsClient().getUsage('a/1');
    expect(url(spy)).toBe('/api/v1/credential-logins/a%2F1/usage');
    expect(init(spy).method).toBe('GET');
    spy = stubFetch(202, { checkId: 'k' });
    await new HttpCredentialLoginsClient().requestVaultCheck('a/1');
    expect(url(spy)).toBe('/api/v1/credential-logins/a%2F1/vault-check');
    expect(init(spy).method).toBe('POST');
    spy = stubFetch(200, { status: 'notChecked', result: null, checkedAt: null, checkId: null });
    await new HttpCredentialLoginsClient().getVaultCheck('a/1');
    expect(url(spy)).toBe('/api/v1/credential-logins/a%2F1/vault-check');
    expect(init(spy).method).toBe('GET');
  });

  it('lists saved logins with the mailbox protocol only for a mailbox, and returns kind, label and vault state as sent', async () => {
    const item = { assetId: 'a', name: 'n', projectId: null, targetType: 'Mailbox', scopeName: 's', connectionCount: 0, kind: 'Microsoft365App', kindLabel: 'Microsoft 365 app', vault: { status: 'Done', result: 'Present', checkedAt: 't' } };
    let spy = stubFetch(200, [item]);
    const result = await new HttpCredentialLoginsClient().list('mailbox', 'graph');
    expect(url(spy)).toBe('/api/v1/credential-logins?connectionType=mailbox&mailboxProtocol=graph');
    expect(result[0]).toMatchObject({ kind: 'Microsoft365App', kindLabel: 'Microsoft 365 app', vault: { status: 'Done', result: 'Present' } });
    spy = stubFetch(200, []);
    await new HttpCredentialLoginsClient().list('browser', 'imap');
    expect(url(spy)).toBe('/api/v1/credential-logins?connectionType=browser');
    spy = stubFetch(200, []);
    await new HttpCredentialLoginsClient().list('sql-server');
    expect(url(spy)).toBe('/api/v1/credential-logins?connectionType=sql-server');
  });

  it('sends the credential kind only when given', async () => {
    let spy = stubFetch(200, {});
    await new HttpAssetClient().upsertCredentialPointer('n', null, 'Relational', 's', false);
    expect(bodyOf(spy)).not.toHaveProperty('credentialKind');
    spy = stubFetch(200, {});
    await new HttpAssetClient().upsertCredentialPointer('n', null, 'Relational', 's', false, 'ApiCredential');
    expect(bodyOf(spy)).toMatchObject({ credentialKind: 'ApiCredential' });
    spy = stubFetch(200, {});
    await new HttpAssetClient().upsertCredentialPointer('n', null, 'Relational', 's', false, '');
    expect(bodyOf(spy)).toMatchObject({ credentialKind: '' });
  });
});
