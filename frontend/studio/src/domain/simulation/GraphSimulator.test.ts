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
