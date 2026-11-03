// File: graphSelectionOps.test.ts
// Proves copy/paste id remapping (the part that corrupts a document if wrong), delete planning, and
// the drag-to-connect / reconnect guards - all by folding the planned actions through the real
// reducer, so the assertions are about the resulting WorkflowGraph, not about the plan's shape.

import { describe, expect, it } from 'vitest';
import type { WorkflowGraph } from '../domain/types';
import { graphHistoryReducer, createInitialHistory } from './graphHistoryReducer';
import { copySelection, planConnect, planDelete, planPaste, planReconnect } from './graphSelectionOps';

const graph: WorkflowGraph = {
  startNodeId: 'start',
  nodes: [
    { nodeId: 'start', nodeType: 'terminal', displayName: 'Start', properties: {} },
    { nodeId: 'agent_1', nodeType: 'agent.run', displayName: 'Agent 1', properties: { Prompt: 'hi' } },
    { nodeId: 'agent_2', nodeType: 'agent.run', displayName: 'Agent 2', properties: {} },
    { nodeId: 'end', nodeType: 'terminal', properties: {} },
  ],
  edges: [
    { edgeId: 'e-start-agent_1-1', fromNodeId: 'start', toNodeId: 'agent_1', conditionType: 'Always' },
    { edgeId: 'e-agent_1-agent_2-1', fromNodeId: 'agent_1', toNodeId: 'agent_2', conditionType: 'OnSuccess' },
    { edgeId: 'e-agent_2-end-1', fromNodeId: 'agent_2', toNodeId: 'end', conditionType: 'Always' },
  ],
};

const positions = new Map([
  ['start', { x: 40, y: 40 }],
  ['agent_1', { x: 280, y: 40 }],
  ['agent_2', { x: 520, y: 40 }],
  ['end', { x: 760, y: 40 }],
]);

function apply(g: WorkflowGraph, actions: Parameters<typeof graphHistoryReducer>[1][]): WorkflowGraph {
  return graphHistoryReducer(createInitialHistory(g), { type: 'APPLY_BATCH', actions: actions as never }).present;
}

describe('copySelection', () => {
  it('keeps only edges strictly between copied nodes', () => {
    const clip = copySelection(graph, new Set(['agent_1', 'agent_2']), positions)!;
    expect(clip.nodes.map((n) => n.nodeId)).toEqual(['agent_1', 'agent_2']);
    expect(clip.edges.map((e) => e.edgeId)).toEqual(['e-agent_1-agent_2-1']);
    expect(clip.positions.get('agent_1')).toEqual({ x: 280, y: 40 });
  });

  it('returns null when nothing copyable is selected', () => {
    expect(copySelection(graph, new Set(), positions)).toBeNull();
    expect(copySelection(graph, new Set(['ghost']), positions)).toBeNull();
  });
});

describe('planPaste', () => {
  it('assigns fresh collision-free ids, remaps the internal edge, and preserves its condition', () => {
    const clip = copySelection(graph, new Set(['agent_1', 'agent_2']), positions)!;
    const plan = planPaste(clip, graph, { x: 30, y: 30 });
    const result = apply(graph, [...plan.actions]);

    // Two copies of agent.run must not both become the same id, nor collide with agent_1/agent_2.
    expect(plan.newNodeIds).toEqual(['agent_run_1', 'agent_run_2']);
    expect(new Set(result.nodes.map((n) => n.nodeId)).size).toBe(result.nodes.length);
    expect(result.nodes).toHaveLength(6);

    const newEdge = result.edges.find((e) => e.fromNodeId === 'agent_run_1')!;
    expect(newEdge.toNodeId).toBe('agent_run_2');
    expect(newEdge.conditionType).toBe('OnSuccess');
    expect(new Set(result.edges.map((e) => e.edgeId)).size).toBe(result.edges.length);
    // The original document is untouched and the start node never moves.
    expect(result.startNodeId).toBe('start');
    expect(result.edges.find((e) => e.edgeId === 'e-agent_1-agent_2-1')).toBeDefined();
  });

  it('offsets positions and copies properties by value', () => {
    const clip = copySelection(graph, new Set(['agent_1']), positions)!;
    const plan = planPaste(clip, graph, { x: 30, y: 30 });
    expect(plan.positions.get('agent_run_1')).toEqual({ x: 310, y: 70 });
    const added = apply(graph, [...plan.actions]).nodes.find((n) => n.nodeId === 'agent_run_1')!;
    expect(added.properties).toEqual({ Prompt: 'hi' });
    expect(added.properties).not.toBe(graph.nodes[1].properties);
  });

  it('pasting twice yields distinct ids each time', () => {
    const clip = copySelection(graph, new Set(['agent_1']), positions)!;
    const once = apply(graph, [...planPaste(clip, graph, { x: 30, y: 30 }).actions]);
    const twice = apply(once, [...planPaste(clip, once, { x: 60, y: 60 }).actions]);
    expect(twice.nodes.map((n) => n.nodeId)).toContain('agent_run_1');
    expect(twice.nodes.map((n) => n.nodeId)).toContain('agent_run_2');
    expect(new Set(twice.nodes.map((n) => n.nodeId)).size).toBe(twice.nodes.length);
  });

  it('is a single undo step when batched', () => {
    const clip = copySelection(graph, new Set(['agent_1', 'agent_2']), positions)!;
    const plan = planPaste(clip, graph, { x: 30, y: 30 });
    const pasted = graphHistoryReducer(createInitialHistory(graph), { type: 'APPLY_BATCH', actions: plan.actions as never });
    const undone = graphHistoryReducer(pasted, { type: 'UNDO' });
    expect(undone.present).toBe(graph);
  });
});

describe('planDelete', () => {
  it('removes every selected node and their incident edges', () => {
    const result = apply(graph, planDelete(graph, new Set(['agent_1', 'agent_2']), null));
    expect(result.nodes.map((n) => n.nodeId)).toEqual(['start', 'end']);
    expect(result.edges).toHaveLength(0);
  });

  it('removes a selected edge, and ignores stale ids', () => {
    expect(planDelete(graph, new Set(), 'e-agent_2-end-1')).toEqual([{ type: 'REMOVE_EDGE', edgeId: 'e-agent_2-end-1' }]);
    expect(planDelete(graph, new Set(['ghost']), 'ghost-edge')).toEqual([]);
  });
});

describe('planConnect', () => {
  it('creates an Always edge with a fresh id', () => {
    const action = planConnect(graph, 'start', 'end');
    expect(action).toEqual({ type: 'ADD_EDGE', edge: { edgeId: 'e-start-end-1', fromNodeId: 'start', toNodeId: 'end', conditionType: 'Always' } });
  });

  it('refuses self-edges, duplicates, and unknown nodes', () => {
    expect(planConnect(graph, 'start', 'start')).toBeNull();
    expect(planConnect(graph, 'start', 'agent_1')).toBeNull();
    expect(planConnect(graph, 'start', 'ghost')).toBeNull();
  });
});

describe('planReconnect', () => {
  it('moves the target end as REMOVE_EDGE + ADD_EDGE keeping id and condition, in one undo step', () => {
    const actions = planReconnect(graph, 'e-agent_1-agent_2-1', 'to', 'end')!;
    expect(actions).toHaveLength(2);
    const reduced = graphHistoryReducer(createInitialHistory(graph), { type: 'APPLY_BATCH', actions: actions as never });
    const edge = reduced.present.edges.find((e) => e.edgeId === 'e-agent_1-agent_2-1')!;
    expect(edge).toMatchObject({ fromNodeId: 'agent_1', toNodeId: 'end', conditionType: 'OnSuccess' });
    expect(graphHistoryReducer(reduced, { type: 'UNDO' }).present).toBe(graph);
  });

  it('moves the source end', () => {
    const actions = planReconnect(graph, 'e-agent_1-agent_2-1', 'from', 'start')!;
    const edge = apply(graph, actions).edges.find((e) => e.edgeId === 'e-agent_1-agent_2-1')!;
    expect(edge).toMatchObject({ fromNodeId: 'start', toNodeId: 'agent_2' });
  });

  it('refuses no-ops, self-edges, duplicates and unknown ids', () => {
    expect(planReconnect(graph, 'e-agent_1-agent_2-1', 'to', 'agent_2')).toBeNull(); // unchanged
    expect(planReconnect(graph, 'e-agent_1-agent_2-1', 'to', 'agent_1')).toBeNull(); // self
    expect(planReconnect(graph, 'ghost', 'to', 'end')).toBeNull();
    expect(planReconnect(graph, 'e-agent_1-agent_2-1', 'to', 'ghost')).toBeNull();
  });

  it('refuses a move that would duplicate an existing edge', () => {
    const withExtra: WorkflowGraph = {
      ...graph,
      edges: [...graph.edges, { edgeId: 'x', fromNodeId: 'agent_1', toNodeId: 'end', conditionType: 'Always' }],
    };
    expect(planReconnect(withExtra, 'e-agent_1-agent_2-1', 'to', 'end')).toBeNull();
  });
});
