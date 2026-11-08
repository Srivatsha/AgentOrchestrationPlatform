/**
 * File: HttpAssetClient.test.ts
 * Added 2026-11-07 (build-console-module-fixes, G11/G12/G14). Proves the real HttpAssetClient against a
 * mocked network (MSW): create-only is carried in the request body; an invalid Integer is rejected before
 * any request goes out (never a silent null/0); Bool sends the parsed boolean; delete puts the row's
 * projectId in the query string and omits it for a tenant row.
 */
import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { mockServer } from './mocks/server';
import { HttpAssetClient, parseIntegerValue } from './HttpAssetClient';

const client = new HttpAssetClient();

/** Captures PUT bodies sent to /api/v1/assets. */
function capturePut(): { bodies: unknown[] } {
  const captured = { bodies: [] as unknown[] };
  mockServer.use(
    http.put('/api/v1/assets', async ({ request }) => {
      captured.bodies.push(await request.json());
      return new HttpResponse(null, { status: 204 });
    }),
  );
  return captured;
}

describe('HttpAssetClient writes', () => {
  it('sends createOnly true for a create and false for an edit', async () => {
    const c = capturePut();
    await client.upsertValue('a', null, 'Text', 'v', true);
    await client.upsertValue('a', null, 'Text', 'v');
    expect(c.bodies).toMatchObject([{ createOnly: true, textValue: 'v' }, { createOnly: false, textValue: 'v' }]);
  });

  it('rejects a non-integer Integer before sending anything', async () => {
    const c = capturePut();
    await expect(client.upsertValue('n', null, 'Integer', 'abc')).rejects.toMatchObject({ kind: 'validation' });
    await expect(client.upsertValue('n', null, 'Integer', '')).rejects.toMatchObject({ kind: 'validation' });
    expect(c.bodies).toHaveLength(0);
  });

  it('sends the parsed Integer and Bool', async () => {
    const c = capturePut();
    await client.upsertValue('n', null, 'Integer', ' 42 ');
    await client.upsertValue('b', null, 'Bool', 'false');
    expect(c.bodies).toMatchObject([{ integerValue: 42 }, { boolValue: false }]);
  });

  it('parseIntegerValue accepts whole numbers only', () => {
    expect(parseIntegerValue('-3')).toBe(-3);
    expect(() => parseIntegerValue('1.5')).toThrow();
    expect(() => parseIntegerValue('1e3')).toThrow();
  });

  it('sends the credential pointer with createOnly and no value field', async () => {
    const c = capturePut();
    await client.upsertCredentialPointer('c', 'p1', 'Salesforce', 'read', true);
    expect(c.bodies[0]).toEqual({ name: 'c', projectId: 'p1', assetTypeName: 'Credential', credentialTargetType: 'Salesforce', credentialScopeName: 'read', createOnly: true });
  });
});

describe('HttpAssetClient.deleteAsset', () => {
  it('puts the row projectId in the query, and omits it for a tenant row', async () => {
    const urls: string[] = [];
    mockServer.use(
      http.delete('/api/v1/assets/:name', ({ request }) => {
        urls.push(new URL(request.url).search);
        return new HttpResponse(null, { status: 204 });
      }),
    );
    await client.deleteAsset('greeting', 'p1');
    await client.deleteAsset('greeting', null);
    expect(urls).toEqual(['?projectId=p1', '']);
  });
});
