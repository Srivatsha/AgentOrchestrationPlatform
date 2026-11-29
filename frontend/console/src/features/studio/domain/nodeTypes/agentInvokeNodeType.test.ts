// File: agentInvokeNodeType.test.ts
// Proves the agent.invoke node type is registered like any other (no switch), keeps the property key
// convention the Agent Runner reads, survives the wire round trip, shows in the palette search, and is
// simulated with a labelled, deterministic mock that never touches the network.

import { describe, expect, it, vi } from 'vitest';
import { nodeTypeBadgeClass } from '@/features/release/components/nodeTypeStyle';
import { searchNodes } from '../../components/Canvas/nodeSearch';
import { GraphSimulator } from '../simulation/GraphSimulator';
import { fromSaveDraftHttpRequest, toSaveDraftHttpRequest } from '../serialization/graphDocumentMapper';
import type { WorkflowGraph } from '../types';
import { matchesQuery } from './paletteGrouping';
import { buildNodeTypeRegistry } from './registry';
import { AGENT_INVOKE_TYPE_ID } from './agentInvokeNodeType';

const registry = buildNodeTypeRegistry(['HttpApi']);
const AGENT = '11111111-1111-1111-1111-111111111111';
const VERSION = '22222222-2222-2222-2222-222222222222';

const graph: WorkflowGraph = {
  startNodeId: 'ask',
  nodes: [
    { nodeId: 'ask', nodeType: 'agent.invoke', displayName: 'Ask the agent', properties: { AgentId: AGENT, AgentVersionId: VERSION, TaskInput: '{{input.question}}' } },
    { nodeId: 'end', nodeType: 'terminal', properties: {} },
  ],
  edges: [{ edgeId: 'e1', fromNodeId: 'ask', toNodeId: 'end', conditionType: 'Always' }],
};

describe('agent.invoke node type', () => {
  it('is registered with config AgentId/AgentVersionId (required, not bindable) and a bindable TaskInput', () => {
    const schema = registry.get(AGENT_INVOKE_TYPE_ID)!.getPropertySchema();
    expect(schema.AgentId).toMatchObject({ required: true, role: 'config' });
    expect(schema.AgentVersionId).toMatchObject({ required: true, role: 'config' });
    expect(schema.AgentId.bindable).toBeUndefined();
    expect(schema.AgentVersionId.bindable).toBeUndefined();
    expect(schema.TaskInput).toMatchObject({ role: 'input', bindable: true });
  });

  it('offers the RetryAfterBrowserCrash checkbox exactly as the server descriptor declares it (enum true/false, default false, config, not bindable)', () => {
    const schema = registry.get(AGENT_INVOKE_TYPE_ID)!.getPropertySchema();
    expect(schema.RetryAfterBrowserCrash).toMatchObject({ type: 'enum', role: 'config', default: 'false', enumValues: ['true', 'false'], format: 'checkbox' });
    expect(schema.RetryAfterBrowserCrash.required).toBeUndefined();
    expect(schema.RetryAfterBrowserCrash.bindable).toBeUndefined();
    expect(schema.RetryAfterBrowserCrash.description).toMatch(/sign-in clicks count as submitting/i);
  });

  it('survives the SaveDraft wire round trip unchanged', () => {
    const wire = JSON.parse(JSON.stringify(toSaveDraftHttpRequest(graph, '00000000-0000-0000-0000-000000000001')));
    expect(fromSaveDraftHttpRequest(wire)).toEqual(graph);
  });

  it('is found by palette and node search, and gets a badge token', () => {
    expect(matchesQuery(registry.get(AGENT_INVOKE_TYPE_ID)!, 'agent')).toBe(true);
    expect(searchNodes(graph.nodes, 'agent', 5).map((n) => n.nodeId)).toContain('ask');
    expect(nodeTypeBadgeClass('agent.invoke')).toBe(nodeTypeBadgeClass('harness.turn'));
  });

  it('is simulated deterministically with a labelled mock, zero real tool calls and no network', () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    const simulator = new GraphSimulator(registry);
    const first = simulator.run(graph);
    const second = simulator.run(graph);
    vi.unstubAllGlobals();

    expect(fetchMock).not.toHaveBeenCalled();
    expect(second).toEqual(first);
    expect(first.haltedReason).toBe('reached-terminal');
    const step = first.steps.find((s) => s.nodeId === 'ask')!;
    expect(step.outcome).toBe('succeeded');
    expect(step.summary).toContain('simulated');
    expect(step.summary).toContain('0 real tool calls');
    expect(step.summary).toContain(VERSION);
  });
});
