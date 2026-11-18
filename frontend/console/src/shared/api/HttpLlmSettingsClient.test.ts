/**
 * File: HttpLlmSettingsClient.test.ts
 * Added 2026-11-12 (build-llm-provider-settings). The real HTTP client against MSW: the exact method, path and
 * body of each call; a PUT of a key carries the key only in the body (never the URL); a 409 becomes
 * `KeyStorageNotConfiguredError` and that error never contains the key. The key is an obvious fake.
 */
import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { mockServer } from './mocks/server';
import { HttpLlmSettingsClient } from './HttpLlmSettingsClient';
import { KeyStorageNotConfiguredError } from './ILlmSettingsClient';

const FAKE_KEY = 'sk-test-FAKE-0123456789abcdef';
const PROJECT = '22222222-2222-2222-2222-222222222222';
const client = new HttpLlmSettingsClient();

describe('HttpLlmSettingsClient', () => {
  it('PUTs a route chain to /llm/routes/{kind}/{key}', async () => {
    let seen = '';
    mockServer.use(
      http.put('/api/v1/llm/routes/:kind/:key', async ({ request, params }) => {
        seen = `${params.kind}/${params.key} ${JSON.stringify(await request.json())}`;
        return HttpResponse.json({ routeKind: 'Alias', routeKey: 'standard', updatedAt: '', updatedByUserId: null, chain: [] });
      }),
    );
    await client.putRoute('Alias', 'standard', [{ providerId: 'anthropic', modelId: 'm1', enabled: true }]);
    expect(seen).toBe('Alias/standard {"chain":[{"providerId":"anthropic","modelId":"m1","enabled":true}]}');
  });

  it('POSTs a new route and DELETEs one', async () => {
    const seen: string[] = [];
    mockServer.use(
      http.post('/api/v1/llm/routes', async ({ request }) => {
        seen.push(`POST ${JSON.stringify(await request.json())}`);
        return HttpResponse.json({ routeKind: 'Alias', routeKey: 'fast', updatedAt: '', updatedByUserId: null, chain: [] }, { status: 201 });
      }),
      http.delete('/api/v1/llm/routes/:kind/:key', ({ params }) => {
        seen.push(`DELETE ${params.kind}/${params.key}`);
        return new HttpResponse(null, { status: 204 });
      }),
    );
    await client.createRoute('Alias', 'fast', [{ providerId: 'openai', modelId: 'm2' }]);
    await client.deleteRoute('Alias', 'fast');
    expect(seen).toEqual(['POST {"routeKind":"Alias","routeKey":"fast","chain":[{"providerId":"openai","modelId":"m2"}]}', 'DELETE Alias/fast']);
  });

  it('PUTs a project key with the key only in the body', async () => {
    let url = '';
    let body: unknown;
    mockServer.use(
      http.put('/api/v1/projects/:projectId/llm/provider-keys/:providerId', async ({ request }) => {
        url = request.url;
        body = await request.json();
        return HttpResponse.json({ providerId: 'anthropic', isSet: true, last4: 'cdef', updatedAt: '2026-11-12T00:00:00Z', updatedByUserId: null, storageKind: 'Encrypted' });
      }),
    );
    const meta = await client.setProjectKey(PROJECT, 'anthropic', FAKE_KEY);
    expect(url).toContain(`/api/v1/projects/${PROJECT}/llm/provider-keys/anthropic`);
    expect(url).not.toContain(FAKE_KEY);
    expect(body).toEqual({ apiKey: FAKE_KEY });
    expect(JSON.stringify(meta)).not.toContain(FAKE_KEY);
  });

  it('turns a 409 on a tenant key PUT into KeyStorageNotConfiguredError without the key', async () => {
    mockServer.use(
      http.put('/api/v1/llm/provider-keys/:providerId', () =>
        HttpResponse.json({ title: 'Key storage is not configured', category: 'KeyStorageNotConfigured' }, { status: 409 }),
      ),
    );
    const err = await client.setTenantKey('openai', FAKE_KEY).catch((e: unknown) => e);
    expect(err).toBeInstanceOf(KeyStorageNotConfiguredError);
    expect(String((err as Error).message)).not.toContain(FAKE_KEY);
  });

  it('turns a 409 KeyStorageNotConfigured on a key DELETE into the fixed error, but leaves other 409s alone', async () => {
    mockServer.use(
      http.delete('/api/v1/llm/provider-keys/:providerId', ({ params }) =>
        params.providerId === 'openai'
          ? HttpResponse.json({ title: 'Other conflict', category: 'Something' }, { status: 409 })
          : HttpResponse.json({ title: 'x', detail: 'kv/data/secret', category: 'KeyStorageNotConfigured' }, { status: 409 }),
      ),
    );
    const err = await client.deleteTenantKey('anthropic').catch((e: unknown) => e);
    expect(err).toBeInstanceOf(KeyStorageNotConfiguredError);
    expect((err as Error).message).not.toContain('kv/data');
    expect(await client.deleteTenantKey('openai').catch((e: unknown) => e)).not.toBeInstanceOf(KeyStorageNotConfiguredError);
  });

  it('reads settings and writes requireProjectKeys', async () => {
    let body: unknown;
    mockServer.use(
      http.get('/api/v1/llm/settings', () => HttpResponse.json({ requireProjectKeys: false })),
      http.put('/api/v1/llm/settings', async ({ request }) => {
        body = await request.json();
        return HttpResponse.json({ requireProjectKeys: true });
      }),
    );
    expect(await client.getSettings()).toEqual({ requireProjectKeys: false });
    expect(await client.putSettings(true)).toEqual({ requireProjectKeys: true });
    expect(body).toEqual({ requireProjectKeys: true });
  });
});
