// File: projectContextLoader.test.ts
// Added 2026-11-29 (review cycle 1 of build-capability-catalog-and-assistant, 17e). Dedicated tests of loadProjectContextData over fake
// clients typed against the real DTOs: archived agents and tools are dropped; tenant-wide (null project) agents, tools and assets are kept;
// another project's items are dropped; an item with no project field at all is dropped (only an explicit null is tenant-wide); queues must be
// the project's own; only Approved connection links are kept; an agent's published version id reaches the resolver; and one list that fails or
// hangs is given up on after the settle timeout while the others still arrive.

import { afterEach, describe, expect, it, vi } from 'vitest';
import type { AgentSummary } from '@/shared/api/IAgentCatalogClient';
import type { AssetSummary } from '@/shared/api/IAssetClient';
import type { ProjectSideLinkRow } from '@/shared/api/IProjectLinksClient';
import type { WorkQueueSummary } from '@/shared/api/IQueueClient';
import type { ToolSummary } from '@/shared/api/IToolCatalogClient';
import { resolveNamedReferences } from '../../domain/aiEditing/projectContext';
import type { WorkflowGraph } from '../../domain/types';
import { loadProjectContextData, type ProjectContextClients } from './projectContextLoader';

const PROJECT = '55555555-5555-4555-8555-555555555555';
const OTHER_PROJECT = '66666666-6666-4666-8666-666666666666';
const AGENT_VERSION = 'dddddddd-1111-4111-8111-dddddddddddd';

afterEach(() => vi.useRealTimers());

/** A queue row. */
function queue(name: string, projectId: string | null, queueId = `q-${name}`): WorkQueueSummary {
  return { queueId, name, projectId, maxRetries: 3, createdAt: '2026-01-01T00:00:00Z', newCount: 0, inProgressCount: 0, successfulCount: 0, failedCount: 0, abandonedCount: 0 };
}

/** An agent row (the full Gateway summary, a superset of the picker's). */
function agent(name: string, projectId: string | null, overrides: Partial<AgentSummary> = {}): AgentSummary {
  return {
    agentId: `a-${name}`, projectId, name, description: null, latestPublishedVersionNumber: 2,
    ownerUserId: 'u', ownerDisplayName: null, projectName: null, createdAt: '2026-01-01T00:00:00Z', latestVersionNumber: 2, draftVersionId: null,
    latestPublishedVersionId: AGENT_VERSION, archivedAt: null, isArchived: false, ...overrides,
  };
}

/** A tool row. */
function tool(name: string, projectId: string | null, overrides: Partial<ToolSummary> = {}): ToolSummary {
  return {
    toolId: `t-${name}`, projectId, name, description: '', createdAt: '2026-01-01T00:00:00Z', latestVersionNumber: 1, draftVersionId: null,
    latestPublishedVersionId: `tv-${name}`, latestPublishedVersionNumber: 1, projectName: null, archivedAt: null, isArchived: false, ...overrides,
  };
}

/** An asset row. */
function asset(name: string, projectId: string | null): AssetSummary {
  return { name, projectId, assetTypeName: 'Integer', valuePreview: 'secret-looking-value', credentialTargetType: null, credentialScopeName: null, updatedAt: '2026-01-01T00:00:00Z' };
}

/** A project connection link row in the given status. */
function link(name: string, status: string): ProjectSideLinkRow {
  return {
    linkId: `l-${name}`, project: { id: PROJECT, name: 'P' }, origin: 'Requested', status, login: null, dataScope: 'all', operationCount: 0, operations: [],
    approvedRevisionId: null, pendingRevisionId: null, canChange: false, canWithdraw: false, canRemove: false,
    connection: { id: `c-${name}`, name, typeKey: 'sql-server' }, usedBy: { workflows: 0, intakes: 0 },
  };
}

/** Clients that answer with the given rows; any list can be replaced by a custom loader. */
function clients(rows: {
  queues?: () => Promise<WorkQueueSummary[]>;
  agents?: AgentSummary[];
  tools?: ToolSummary[];
  links?: ProjectSideLinkRow[];
  assets?: AssetSummary[];
} = {}): ProjectContextClients {
  return {
    queues: { listQueues: rows.queues ?? (async () => []) },
    agents: { listAgents: async () => rows.agents ?? [] },
    tools: { listTools: async () => rows.tools ?? [] },
    links: { listForProject: async () => rows.links ?? [] },
    assets: { listAssets: async () => rows.assets ?? [] },
  };
}

describe('loadProjectContextData', () => {
  it('drops archived agents and tools', async () => {
    const data = await loadProjectContextData(
      clients({ agents: [agent('Live', PROJECT), agent('Old', PROJECT, { isArchived: true })], tools: [tool('Live', PROJECT), tool('Old', PROJECT, { isArchived: true })] }),
      PROJECT,
    );
    expect(data.agents.map((a) => a.name)).toEqual(['Live']);
    expect(data.tools.map((t) => t.name)).toEqual(['Live']);
  });

  it('keeps tenant-wide (null project) agents, tools and assets and drops another project\'s', async () => {
    const data = await loadProjectContextData(
      clients({
        agents: [agent('Mine', PROJECT), agent('Shared', null), agent('Theirs', OTHER_PROJECT)],
        tools: [tool('Mine', PROJECT), tool('Shared', null), tool('Theirs', OTHER_PROJECT)],
        assets: [asset('Mine', PROJECT), asset('Shared', null), asset('Theirs', OTHER_PROJECT)],
      }),
      PROJECT,
    );
    expect(data.agents.map((a) => a.name)).toEqual(['Mine', 'Shared']);
    expect(data.tools.map((t) => t.name)).toEqual(['Mine', 'Shared']);
    expect(data.assets.map((a) => a.name)).toEqual(['Mine', 'Shared']);
  });

  it('drops an item with no project field at all: only an explicit null is tenant-wide', async () => {
    const noProject = { projectId: undefined };
    const data = await loadProjectContextData(
      clients({
        agents: [Object.assign(agent('NoField', null), noProject)],
        tools: [Object.assign(tool('NoField', null), noProject)],
        assets: [Object.assign(asset('NoField', null), noProject)],
      }),
      PROJECT,
    );
    expect(data.agents).toEqual([]);
    expect(data.tools).toEqual([]);
    expect(data.assets).toEqual([]);
  });

  it('keeps only this project\'s own queues (a tenant-wide queue is not offered)', async () => {
    const data = await loadProjectContextData(clients({ queues: async () => [queue('Mine', PROJECT), queue('Shared', null), queue('Theirs', OTHER_PROJECT)] }), PROJECT);
    expect(data.queues).toEqual([{ id: 'q-Mine', name: 'Mine' }]);
  });

  it('keeps only Approved connection links, as name and type', async () => {
    const data = await loadProjectContextData(
      clients({ links: [link('Ok', 'Approved'), link('Waiting', 'WaitingForApproval'), link('Changing', 'ChangeWaitingForApproval')] }),
      PROJECT,
    );
    expect(data.connections).toEqual([{ name: 'Ok', typeKey: 'sql-server' }]);
  });

  it('carries an agent\'s published version id, so the resolver can set exactly that version', async () => {
    const data = await loadProjectContextData(clients({ agents: [agent('Extractor', PROJECT), agent('Unpublished', PROJECT, { latestPublishedVersionId: null, latestPublishedVersionNumber: null })] }), PROJECT);
    expect(data.agents[0]).toEqual({ id: 'a-Extractor', name: 'Extractor', publishedVersionId: AGENT_VERSION, publishedVersionNumber: 2 });
    expect(data.agents[1].publishedVersionId).toBeNull();

    const graph: WorkflowGraph = { startNodeId: 's', nodes: [], edges: [] };
    const result = resolveNamedReferences(
      [{ op: 'add_node', nodeId: 'n', nodeType: 'agent.invoke', properties: { AgentId: 'Extractor', AgentVersionId: 'latest published' } }],
      data,
      graph,
    );
    expect((result.operations[0] as { properties: Record<string, string> }).properties).toEqual({ AgentId: 'a-Extractor', AgentVersionId: AGENT_VERSION });
  });

  it('gives up on a list that fails, and on one that hangs after 5 seconds, while the others still arrive', async () => {
    vi.useFakeTimers();
    let settled = false;
    const pending = loadProjectContextData(
      {
        ...clients({ agents: [agent('Mine', PROJECT)], assets: [asset('Mine', PROJECT)] }),
        queues: { listQueues: () => new Promise<WorkQueueSummary[]>(() => undefined) },
        tools: { listTools: async () => { throw new Error('boom'); } },
      },
      PROJECT,
    ).then((d) => { settled = true; return d; });

    await vi.advanceTimersByTimeAsync(4999);
    expect(settled).toBe(false);
    await vi.advanceTimersByTimeAsync(1);
    const data = await pending;
    expect(settled).toBe(true);
    expect(data.queues).toEqual([]);
    expect(data.tools).toEqual([]);
    expect(data.agents.map((a) => a.name)).toEqual(['Mine']);
    expect(data.assets.map((a) => a.name)).toEqual(['Mine']);
  });
});
