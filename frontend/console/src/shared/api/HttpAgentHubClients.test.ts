/**
 * File: HttpAgentHubClients.test.ts
 * Added 2026-11-13 (build-library-console). Proves the Agent Hub's real HTTP clients put the right request on
 * the wire with `fetch` spied (no real network): the publish routes send the row version as a quoted `If-Match`,
 * `includeArchived` is sent only when asked for, archive and unarchive hit their own routes, the draft body
 * carries content only, and a 409 or 428 surfaces as an `ApiError` carrying the status and ProblemDetails detail.
 * Updated 2026-11-18 (build-connector-framework, revision 1): the agent publish returns its non-blocking warnings (204 means
 * none, 200 carries them); the tool draft body carries the definition pin fields and the fixed parameters on the wire.
 */
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from './errors';
import { HttpAgentCatalogClient } from './HttpAgentCatalogClient';
import { HttpConnectorCatalogClient } from './HttpConnectorCatalogClient';
import { HttpToolCatalogClient } from './HttpToolCatalogClient';

/** Replaces `fetch` with one that answers the given status and JSON body, and returns the spy. */
function stubFetch(status: number, body: unknown = undefined) {
  const spy = vi.fn().mockResolvedValue(new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }));
  vi.stubGlobal('fetch', spy);
  return spy;
}

/** The request init of the first call. */
function init(spy: ReturnType<typeof vi.fn>): RequestInit & { headers: Record<string, string> } {
  return spy.mock.calls[0][1];
}

afterEach(() => vi.unstubAllGlobals());

describe('HttpAgentCatalogClient (Agent Hub)', () => {
  it('publishes with the row version as a quoted If-Match header', async () => {
    const spy = stubFetch(204);
    await new HttpAgentCatalogClient().publishAgentVersion('v-1', '00000000000000A2');
    expect(spy.mock.calls[0][0]).toBe('/api/v1/agents/versions/v-1/publish');
    expect(init(spy).method).toBe('POST');
    expect(init(spy).headers['If-Match']).toBe('"00000000000000A2"');
  });

  it('answers no warnings for a 204 publish', async () => {
    stubFetch(204);
    expect(await new HttpAgentCatalogClient().publishAgentVersion('v-1', 'AB')).toEqual({ warnings: [] });
  });

  it('returns the warnings of a 200 publish (the version is published either way)', async () => {
    const warning = { code: 'READ_AND_WRITE_TOOLS_COMBINED', message: 'A definition-backed tool is pinned together with a Write tool.' };
    stubFetch(200, { warnings: [warning] });
    expect(await new HttpAgentCatalogClient().publishAgentVersion('v-1', 'AB')).toEqual({ warnings: [warning] });
  });

  it('treats a 200 publish without a warnings array as no warnings', async () => {
    stubFetch(200, {});
    expect(await new HttpAgentCatalogClient().publishAgentVersion('v-1', 'AB')).toEqual({ warnings: [] });
  });

  it('saves a draft with a PUT whose body is content only (no owner, tenant or author)', async () => {
    const spy = stubFetch(200, { agentVersionId: 'x' });
    await new HttpAgentCatalogClient().saveAgentDraft('a-1', { systemInstructions: 'hi', modelAlias: null, maxIterations: 1, maxContextTokens: 2, toolVersionIds: [], maxToolCallsPerResponse: 3, maxToolCallsPerNode: 4 });
    expect(spy.mock.calls[0][0]).toBe('/api/v1/agents/a-1/draft');
    expect(init(spy).method).toBe('PUT');
    expect(Object.keys(JSON.parse(init(spy).body as string)).sort()).toEqual(['maxContextTokens', 'maxIterations', 'maxToolCallsPerNode', 'maxToolCallsPerResponse', 'modelAlias', 'systemInstructions', 'toolVersionIds']);
  });

  it('renames with a PATCH whose body is exactly name and description, and surfaces 400, 404 and 409 as ApiErrors', async () => {
    let spy = stubFetch(200, { agent: { agentId: 'a-1', name: 'New' }, versions: [] });
    const detail = await new HttpAgentCatalogClient().renameAgent('a-1', { name: 'New', description: '' });
    expect(spy.mock.calls[0][0]).toBe('/api/v1/agents/a-1');
    expect(init(spy).method).toBe('PATCH');
    expect(JSON.parse(init(spy).body as string)).toEqual({ name: 'New', description: '' });
    expect(detail.agent.name).toBe('New');
    for (const status of [400, 404, 409]) {
      stubFetch(status, { title: 'refused' });
      await expect(new HttpAgentCatalogClient().renameAgent('a-1', { name: 'x', description: '' })).rejects.toMatchObject({ status });
    }
  });

  it('creates, archives and reads usage on the right routes', async () => {
    let spy = stubFetch(201, { agentId: 'a' });
    await new HttpAgentCatalogClient().createAgent({ projectId: null, name: 'n', description: null });
    expect(spy.mock.calls[0][0]).toBe('/api/v1/agents');
    spy = stubFetch(204);
    await new HttpAgentCatalogClient().archiveAgent('a-1');
    expect(spy.mock.calls[0][0]).toBe('/api/v1/agents/a-1/archive');
    spy = stubFetch(200, { agentId: 'a-1', workflows: [{ workflowId: 'w' }] });
    expect(await new HttpAgentCatalogClient().getAgentUsage('a-1')).toEqual([{ workflowId: 'w' }]);
    expect(spy.mock.calls[0][0]).toBe('/api/v1/agents/a-1/usage');
  });

  it('carries the usage truncated flag only when the server reports true', async () => {
    stubFetch(200, { agentId: 'a-1', workflows: [], truncated: true });
    expect((await new HttpAgentCatalogClient().getAgentUsage('a-1')).truncated).toBe(true);
    stubFetch(200, { agentId: 'a-1', workflows: [], truncated: false });
    expect((await new HttpAgentCatalogClient().getAgentUsage('a-1')).truncated).toBeUndefined();
  });

  it('surfaces a stale-version 409 and a missing-token 428 as ApiErrors with their status and message', async () => {
    stubFetch(409, { title: 'The version changed after it was reviewed; reload it' });
    await expect(new HttpAgentCatalogClient().publishAgentVersion('v', 'r')).rejects.toMatchObject({ status: 409, message: expect.stringContaining('reload') });
    stubFetch(428, { title: 'Publishing requires an If-Match header' });
    await expect(new HttpAgentCatalogClient().publishAgentVersion('v', 'r')).rejects.toBeInstanceOf(ApiError);
  });

  it('keeps the ProblemDetails detail of a 400', async () => {
    stubFetch(400, { title: 'The request is invalid.', detail: 'MaxIterations must be between 1 and 50.' });
    await expect(new HttpAgentCatalogClient().saveAgentDraft('a', { systemInstructions: 'x', modelAlias: null, maxIterations: 0, maxContextTokens: 1, toolVersionIds: [], maxToolCallsPerResponse: null, maxToolCallsPerNode: null })).rejects.toMatchObject({ status: 400, detail: 'MaxIterations must be between 1 and 50.' });
  });
});

describe('HttpToolCatalogClient', () => {
  it('sends includeArchived only when asked, and the project filter when set', async () => {
    let spy = stubFetch(200, []);
    await new HttpToolCatalogClient().listTools();
    expect(spy.mock.calls[0][0]).toBe('/api/v1/tools?page=1&pageSize=100');
    spy = stubFetch(200, []);
    await new HttpToolCatalogClient().listTools({ projectId: 'p1', includeArchived: true });
    expect(spy.mock.calls[0][0]).toBe('/api/v1/tools?projectId=p1&includeArchived=true&page=1&pageSize=100');
  });

  it('publishes with a quoted If-Match, and archives and unarchives on their own routes', async () => {
    let spy = stubFetch(204);
    await new HttpToolCatalogClient().publishToolVersion('tv-1', 'B2');
    expect(spy.mock.calls[0][0]).toBe('/api/v1/tools/versions/tv-1/publish');
    expect(init(spy).headers['If-Match']).toBe('"B2"');
    spy = stubFetch(204);
    await new HttpToolCatalogClient().archiveTool('t-1');
    expect(spy.mock.calls[0][0]).toBe('/api/v1/tools/t-1/archive');
    spy = stubFetch(204);
    await new HttpToolCatalogClient().unarchiveTool('t-1');
    expect(spy.mock.calls[0][0]).toBe('/api/v1/tools/t-1/unarchive');
  });

  it('saves a definition-backed tool draft with the pin fields and the fixed parameters on the wire', async () => {
    const spy = stubFetch(200, { toolVersionId: 'tv' });
    await new HttpToolCatalogClient().saveToolDraft('t-1', {
      connectorType: 'HttpApi',
      operationConfigJson: '{}',
      inputSchemaJson: '{"type":"object"}',
      sideEffect: 'ReadOnly',
      credentialTargetType: 'ApiKey',
      credentialScopeName: 'orders-read',
      connectorDefinitionVersionId: 'dv-1',
      connectionId: 'c-1',
      definitionOperationKey: 'list_orders',
      maxRecordsPerCall: 50,
      fixedParameters: { status: 'open', page_size: 25, include_totals: true },
    });
    expect(spy.mock.calls[0][0]).toBe('/api/v1/tools/t-1/draft');
    expect(init(spy).method).toBe('PUT');
    const body = JSON.parse(init(spy).body as string);
    expect(body.connectorDefinitionVersionId).toBe('dv-1');
    expect(body.connectionId).toBe('c-1');
    expect(body.definitionOperationKey).toBe('list_orders');
    expect(body.maxRecordsPerCall).toBe(50);
    expect(body.fixedParameters).toEqual({ status: 'open', page_size: 25, include_totals: true });
  });

  it('a built-in tool draft carries none of the pin fields', async () => {
    const spy = stubFetch(200, { toolVersionId: 'tv' });
    await new HttpToolCatalogClient().saveToolDraft('t-1', { connectorType: 'HttpApi', operationConfigJson: '{}', inputSchemaJson: '{}', sideEffect: 'ReadOnly', credentialTargetType: null, credentialScopeName: null });
    const body = JSON.parse(init(spy).body as string);
    for (const key of ['connectorDefinitionVersionId', 'connectionId', 'definitionOperationKey', 'maxRecordsPerCall', 'fixedParameters']) expect(body).not.toHaveProperty(key);
  });

  it('keeps the code and detail of a FIXED_PARAMETERS_INVALID 400', async () => {
    stubFetch(400, { title: 'The request is invalid.', code: 'FIXED_PARAMETERS_INVALID', detail: "fixedParameters names a parameter the operation does not declare." });
    await expect(new HttpToolCatalogClient().saveToolDraft('t', { connectorType: 'HttpApi', operationConfigJson: '{}', inputSchemaJson: '{}', sideEffect: 'ReadOnly', credentialTargetType: null, credentialScopeName: null })).rejects.toMatchObject({ status: 400, code: 'FIXED_PARAMETERS_INVALID', detail: expect.stringContaining('does not declare') });
  });

  it('a 403 on archive is a forbidden ApiError', async () => {
    stubFetch(403, { title: 'forbidden' });
    await expect(new HttpToolCatalogClient().archiveTool('t')).rejects.toMatchObject({ kind: 'forbidden' });
  });

  it('reads tool usage and unwraps the agents array', async () => {
    stubFetch(200, { toolId: 't', agents: [{ agentId: 'a' }] });
    expect(await new HttpToolCatalogClient().getToolUsage('t')).toEqual([{ agentId: 'a' }]);
  });
});

describe('HttpConnectorCatalogClient', () => {
  it('unwraps the connectors array', async () => {
    const spy = stubFetch(200, { connectors: [{ connectorType: 'HttpApi', displayName: 'HTTP', version: '1', capabilities: [] }] });
    expect(await new HttpConnectorCatalogClient().listConnectors()).toHaveLength(1);
    expect(spy.mock.calls[0][0]).toBe('/api/v1/connector-catalog');
  });
});
