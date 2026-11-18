// File: useAgentVersionPins.test.ts
// Proves the pure pin computation: published, draft, missing version, missing agent, and "unknown"
// (agent not loaded) each map to the right validator input.

import { describe, expect, it } from 'vitest';
import type { AgentCatalogDetail } from '@/shared/api/IAgentCatalogClient';
import type { WorkflowGraph } from '../domain/types';
import { computeAgentVersionPins } from './useAgentVersionPins';

const A = '11111111-1111-1111-1111-111111111111';
const V1 = '22222222-2222-2222-2222-222222222221';
const V2 = '22222222-2222-2222-2222-222222222222';
const MISSING = '33333333-3333-3333-3333-333333333333';

const detail: AgentCatalogDetail = {
  agent: { agentId: A, projectId: null, name: 'Triage', description: null, latestPublishedVersionNumber: 1 },
  versions: [
    { agentVersionId: V1, agentId: A, agentName: 'Triage', versionNumber: 1, status: 'Published', toolVersionIds: [] },
    { agentVersionId: V2, agentId: A, agentName: 'Triage', versionNumber: 2, status: 'Draft', toolVersionIds: [] },
  ],
};

/** A graph with one agent node per given version id. */
function graphOf(...versionIds: string[]): WorkflowGraph {
  return {
    startNodeId: 'n0',
    nodes: versionIds.map((v, i) => ({ nodeId: `n${i}`, nodeType: 'agent.invoke', properties: { AgentId: A, AgentVersionId: v } })),
    edges: [],
  };
}

describe('computeAgentVersionPins', () => {
  it('maps Published, Draft and an absent version', () => {
    const pins = computeAgentVersionPins(graphOf(V1, V2, MISSING), new Map([[A, detail]]));
    expect(pins.get(V1)).toBe('published');
    expect(pins.get(V2)).toBe('draft');
    expect(pins.get(MISSING)).toBe('not-found');
  });

  it('treats an agent the catalog says is gone as not-found, and an unloaded agent as unknown', () => {
    expect(computeAgentVersionPins(graphOf(V1), new Map([[A, null]])).get(V1)).toBe('not-found');
    expect(computeAgentVersionPins(graphOf(V1), new Map()).size).toBe(0);
  });
});
