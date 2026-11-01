// File: GraphSimulator.test.ts
// Proves the dry-run simulator (a) actually walks the real atlas §02 loop more than once before
// exiting it, (b) reaches a real terminal, and (c) never touches a real connector/network call -
// this chunk's own Scope/Do-not boundary ("Simulation/dry-run mode executing against the
// Toolkit's simulation-mode fakes only - never a real connector, never a real credential").

import { describe, expect, it, vi } from 'vitest';
import { ATLAS_SAMPLE_CATALOG_CONNECTOR_TYPES, ATLAS_SAMPLE_GRAPH } from '../__fixtures__/atlasSampleGraph';
import { buildNodeTypeRegistry } from '../nodeTypes/registry';
import type { WorkflowGraph } from '../types';
import { GraphSimulator } from './GraphSimulator';

const registry = buildNodeTypeRegistry(ATLAS_SAMPLE_CATALOG_CONNECTOR_TYPES);
const simulator = new GraphSimulator(registry);

describe('GraphSimulator', () => {
  it('never issues a real network call (no global fetch is ever invoked during a dry run)', () => {
    const fetchMock = vi.fn(() => {
      throw new Error('GraphSimulator must never call fetch - it is a dry run against mocked node outcomes only.');
    });
    vi.stubGlobal('fetch', fetchMock);

    expect(() => simulator.run(ATLAS_SAMPLE_GRAPH)).not.toThrow();
    expect(fetchMock).not.toHaveBeenCalled();
    vi.unstubAllGlobals();
  });

  it('walks the real Validate -> DataValidDecision -> FixTransform loop-back edge more than once before escaping to Human Approval', () => {
    const result = simulator.run(ATLAS_SAMPLE_GRAPH);

    const validateVisits = result.steps.filter((s) => s.nodeId === 'Validate');
    expect(validateVisits.length).toBeGreaterThan(1);

    const fixTransformVisits = result.steps.filter((s) => s.nodeId === 'FixTransform');
    expect(fixTransformVisits.length).toBeGreaterThanOrEqual(1);

    expect(result.steps.some((s) => s.nodeId === 'HumanApproval')).toBe(true);
  });

  it('reaches a real terminal node and halts with "reached-terminal"', () => {
    const result = simulator.run(ATLAS_SAMPLE_GRAPH);

    expect(result.haltedReason).toBe('reached-terminal');
    expect(['Completed', 'Rejected']).toContain(result.finalNodeId);
  });

  it('does NOT immediately halt at a "terminal"-typed start node that has a real outgoing edge - the real reported bug: Studio\'s own default "Start / End" placeholder is nodeType terminal, so simulation must still continue past it once the author wires something after it', () => {
    const graphWithTerminalStart: WorkflowGraph = {
      startNodeId: 'start',
      nodes: [
        { nodeId: 'start', nodeType: 'terminal', properties: {} }, // Studio's own EMPTY_GRAPH shape, exactly
        { nodeId: 'do_work', nodeType: 'harness.turn', properties: { SystemInstructions: 'go' } },
        { nodeId: 'done', nodeType: 'terminal', properties: {} },
      ],
      edges: [
        { edgeId: 'e1', fromNodeId: 'start', toNodeId: 'do_work', conditionType: 'Always' },
        { edgeId: 'e2', fromNodeId: 'do_work', toNodeId: 'done', conditionType: 'Always' },
      ],
    };

    const result = simulator.run(graphWithTerminalStart);

    expect(result.steps.map((s) => s.nodeId)).toEqual(['start', 'do_work', 'done']);
    expect(result.haltedReason).toBe('reached-terminal');
    expect(result.finalNodeId).toBe('done');
  });

  it('still halts immediately as "reached-terminal" for the untouched default graph (terminal-typed start node, zero outgoing edges) - the exemption above must not change this trivial, intentional case', () => {
    const untouchedDefaultGraph: WorkflowGraph = {
      startNodeId: 'start',
      nodes: [{ nodeId: 'start', nodeType: 'terminal', properties: {} }],
      edges: [],
    };

    const result = simulator.run(untouchedDefaultGraph);

    expect(result.steps).toEqual([{ nodeId: 'start', nodeType: 'terminal', visitNumber: 1, outcome: 'succeeded', summary: expect.any(String) }]);
    expect(result.haltedReason).toBe('reached-terminal');
    expect(result.finalNodeId).toBe('start');
  });

  it('a cycle with no declared cap and no non-Always escape still halts via the safety ceiling, never hanging', () => {
    const unboundedLoop: WorkflowGraph = {
      startNodeId: 'A',
      nodes: [
        { nodeId: 'A', nodeType: 'harness.turn', properties: { SystemInstructions: 'go' } },
        { nodeId: 'B', nodeType: 'harness.turn', properties: { SystemInstructions: 'go' } },
      ],
      edges: [
        { edgeId: 'e1', fromNodeId: 'A', toNodeId: 'B', conditionType: 'Always' },
        { edgeId: 'e2', fromNodeId: 'B', toNodeId: 'A', conditionType: 'Always' },
      ],
    };

    const result = simulator.run(unboundedLoop);

    expect(result.haltedReason).toBe('safety-ceiling-exceeded');
    expect(result.steps.length).toBeGreaterThan(0);
  });
});
