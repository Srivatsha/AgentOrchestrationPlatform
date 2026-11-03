/**
 * File: versionLifecycleClients.test.ts
 * Proves the real HTTP clients behind the Versions / Promote / conflict features against a mocked
 * network (MSW), following workflowDefinitionClient.test.ts: URLs, methods and bodies are right,
 * the approver/author identity is never sent as a decision input, and the Registry's refusals
 * (409 conflict, 409 maker-checker, 404, 422) map to the typed results the UI branches on.
 */
import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { mockServer } from '../../api/mocks/server';
import { HttpPromotionClient } from './promotionClient';
import { HttpWorkflowPublishClient } from './publishClient';
import { HttpVersionsClient } from './versionsClient';
import { WORKFLOW_REGISTRY_BASE_URL } from './config';
import type { WorkflowGraph } from '../domain/types';

const B = WORKFLOW_REGISTRY_BASE_URL;
const graph: WorkflowGraph = {
  startNodeId: 'a',
  nodes: [{ nodeId: 'a', nodeType: 'terminal', displayName: 'A', properties: { k: 'v' } }],
  edges: [],
};
const graphJson = {
  startNodeId: 'a',
  nodes: [{ nodeId: 'a', nodeType: 'terminal', displayName: 'A', properties: { k: 'v' } }],
  edges: [],
};
const versionJson = {
  versionId: 'v-2',
  versionNumber: 2,
  status: 'Draft',
  authorId: 'u-1',
  authorDisplayName: 'Dev User',
  createdAtUtc: '2026-11-01T10:00:00Z',
  environments: ['Dev'],
  isHead: true,
};

describe('HttpVersionsClient', () => {
  const client = new HttpVersionsClient();

  it('lists versions from the versions endpoint', async () => {
    mockServer.use(http.get(`${B}/api/v1/workflows/:id/versions`, () => HttpResponse.json([versionJson])));
    const versions = await client.listVersions('wf-1');
    expect(versions).toHaveLength(1);
    expect(versions[0]).toMatchObject({ versionNumber: 2, authorDisplayName: 'Dev User', environments: ['Dev'], isHead: true });
  });

  it('gets one version and parses its graph into Studio model', async () => {
    mockServer.use(http.get(`${B}/api/v1/workflows/wf-1/versions/v-2`, () => HttpResponse.json({ version: versionJson, graph: graphJson })));
    const detail = await client.getVersion('wf-1', 'v-2');
    expect(detail.version.versionId).toBe('v-2');
    expect(detail.graph).toEqual(graph);
  });

  it('returns null from getHead on 204 (nothing saved yet) and the detail otherwise', async () => {
    mockServer.use(http.get(`${B}/api/v1/workflows/wf-empty/versions/head`, () => new HttpResponse(null, { status: 204 })));
    expect(await client.getHead('wf-empty')).toBeNull();

    mockServer.use(http.get(`${B}/api/v1/workflows/wf-1/versions/head`, () => HttpResponse.json({ version: versionJson, graph: graphJson })));
    expect((await client.getHead('wf-1'))?.version.versionNumber).toBe(2);
  });

  it('restores with a POST and no identity in the body', async () => {
    let method = '';
    let bodyText = 'unset';
    mockServer.use(
      http.post(`${B}/api/v1/workflows/wf-1/versions/v-1/restore`, async ({ request }) => {
        method = request.method;
        bodyText = await request.text();
        return HttpResponse.json({ version: versionJson, graph: graphJson });
      }),
    );
    const detail = await client.restoreVersion('wf-1', 'v-1');
    expect(method).toBe('POST');
    expect(bodyText).toBe('');
    expect(detail.version.versionNumber).toBe(2);
  });

  it('reads the promotion overview', async () => {
    const overview = {
      makerCheckerRequired: true,
      environments: [{ environment: 'Dev', versionId: 'v-2', versionNumber: 2, promotedAtUtc: '2026-11-01T10:00:00Z' }],
      history: [],
    };
    mockServer.use(http.get(`${B}/api/v1/workflows/wf-1/promotions`, () => HttpResponse.json(overview)));
    expect(await client.getPromotionOverview('wf-1')).toEqual(overview);
  });
});

describe('HttpPromotionClient', () => {
  const client = new HttpPromotionClient();

  it('promotes by posting only the environment (never an approver id)', async () => {
    let body: unknown;
    mockServer.use(
      http.post(`${B}/api/v1/workflows/versions/v-2/promote`, async ({ request }) => {
        body = await request.json();
        return new HttpResponse(null, { status: 204 });
      }),
    );
    expect(await client.promote('v-2', 'Prod')).toEqual({ kind: 'done' });
    expect(body).toEqual({ environment: 'Prod' });
  });

  it('surfaces a maker-checker rejection with the Registry message, not a generic failure', async () => {
    mockServer.use(
      http.post(`${B}/api/v1/workflows/versions/v-2/promote`, () =>
        HttpResponse.json({ title: 'Maker-checker: approver must differ from author.', status: 409 }, { status: 409 }),
      ),
    );
    expect(await client.promote('v-2', 'Prod')).toEqual({
      kind: 'maker-checker-rejected',
      message: 'Maker-checker: approver must differ from author.',
    });
  });

  it('rolls back and maps "nothing to roll back to" to not-found', async () => {
    mockServer.use(
      http.post(`${B}/api/v1/workflows/wf-1/rollback`, () =>
        HttpResponse.json({ title: 'No previous version to roll back to.', status: 404 }, { status: 404 }),
      ),
    );
    expect(await client.rollback('wf-1', 'Dev')).toEqual({ kind: 'not-found', message: 'No previous version to roll back to.' });
  });

  it('maps other refusals (400) to rejected, and rethrows network failures', async () => {
    mockServer.use(
      http.post(`${B}/api/v1/workflows/versions/v-2/promote`, () =>
        HttpResponse.json({ title: 'bad environment', status: 400 }, { status: 400 }),
      ),
    );
    expect(await client.promote('v-2', 'Prod')).toEqual({ kind: 'rejected', message: 'bad environment' });

    mockServer.use(http.post(`${B}/api/v1/workflows/wf-1/rollback`, () => HttpResponse.error()));
    await expect(client.rollback('wf-1', 'Dev')).rejects.toMatchObject({ kind: 'network' });
  });
});

describe('HttpWorkflowPublishClient optimistic concurrency', () => {
  const client = new HttpWorkflowPublishClient();

  it('sends baseVersionId when given and omits it when not', async () => {
    const bodies: Array<Record<string, unknown>> = [];
    mockServer.use(
      http.post(`${B}/api/v1/workflows/wf-1/versions/draft`, async ({ request }) => {
        bodies.push((await request.json()) as Record<string, unknown>);
        return HttpResponse.json({ workflowVersionId: 'v-3' });
      }),
    );
    expect(await client.saveDraft('wf-1', graph, 'u-1', 'v-2')).toEqual({ kind: 'saved', workflowVersionId: 'v-3' });
    await client.saveDraft('wf-1', graph, 'u-1');
    expect(bodies[0].baseVersionId).toBe('v-2');
    expect('baseVersionId' in bodies[1]).toBe(false);
  });

  it('maps HTTP 409 to a conflict result and does not throw', async () => {
    mockServer.use(
      http.post(`${B}/api/v1/workflows/wf-1/versions/draft`, () =>
        HttpResponse.json({ title: 'Workflow has a newer version (v4).', status: 409, code: 'VERSION_CONFLICT' }, { status: 409 }),
      ),
    );
    expect(await client.saveDraft('wf-1', graph, 'u-1', 'v-2')).toEqual({ kind: 'conflict', message: 'Workflow has a newer version (v4).' });
  });

  it('still maps 422 and 404', async () => {
    mockServer.use(
      http.post(`${B}/api/v1/workflows/wf-1/versions/draft`, () => HttpResponse.json({ title: 'invalid graph', status: 422 }, { status: 422 })),
    );
    expect(await client.saveDraft('wf-1', graph, 'u-1')).toEqual({ kind: 'validation-rejected', error: 'invalid graph' });

    mockServer.use(http.post(`${B}/api/v1/workflows/wf-1/versions/draft`, () => new HttpResponse(null, { status: 404 })));
    expect(await client.saveDraft('wf-1', graph, 'u-1')).toEqual({ kind: 'workflow-not-found' });
  });
});
