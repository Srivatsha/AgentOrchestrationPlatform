// File: layout.test.ts
// Proves computeLayout's own documented contract for both flow directions - added 2026-11-01 per
// the user's own request ("is it possible to [have] vertical flows"). The "horizontal" cases also
// guard the pre-existing default behavior: direction is an optional parameter, so every caller that
// predates this feature keeps working unchanged.

import { describe, expect, it } from 'vitest';
import type { WorkflowGraph } from '../../domain/types';
import { computeLayout } from './layout';

const linearGraph: WorkflowGraph = {
  startNodeId: 'A',
  nodes: [
    { nodeId: 'A', nodeType: 'terminal', properties: {} },
    { nodeId: 'B', nodeType: 'harness.turn', properties: {} },
    { nodeId: 'C', nodeType: 'terminal', properties: {} },
  ],
  edges: [
    { edgeId: 'e1', fromNodeId: 'A', toNodeId: 'B', conditionType: 'Always' },
    { edgeId: 'e2', fromNodeId: 'B', toNodeId: 'C', conditionType: 'Always' },
  ],
};

describe('computeLayout', () => {
  it('defaults to "horizontal" when direction is omitted - layer increases x, same-layer siblings increase y', () => {
    const positions = computeLayout(linearGraph);
    const a = positions.get('A')!;
    const b = positions.get('B')!;
    const c = positions.get('C')!;

    expect(a.y).toBe(b.y);
    expect(b.y).toBe(c.y);
    expect(a.x).toBeLessThan(b.x);
    expect(b.x).toBeLessThan(c.x);
  });

  it('"horizontal" explicitly produces the identical layout to the omitted-argument default', () => {
    expect(computeLayout(linearGraph, 'horizontal')).toEqual(computeLayout(linearGraph));
  });

  it('"vertical" swaps the axes: layer increases y, same-layer siblings increase x', () => {
    const positions = computeLayout(linearGraph, 'vertical');
    const a = positions.get('A')!;
    const b = positions.get('B')!;
    const c = positions.get('C')!;

    expect(a.x).toBe(b.x);
    expect(b.x).toBe(c.x);
    expect(a.y).toBeLessThan(b.y);
    expect(b.y).toBeLessThan(c.y);
  });

  it('"vertical" still places two siblings in the same layer side by side (on x), not stacked', () => {
    const branchingGraph: WorkflowGraph = {
      startNodeId: 'A',
      nodes: [
        { nodeId: 'A', nodeType: 'decision', properties: {} },
        { nodeId: 'B', nodeType: 'terminal', properties: {} },
        { nodeId: 'C', nodeType: 'terminal', properties: {} },
      ],
      edges: [
        { edgeId: 'e1', fromNodeId: 'A', toNodeId: 'B', conditionType: 'OnSuccess' },
        { edgeId: 'e2', fromNodeId: 'A', toNodeId: 'C', conditionType: 'OnFailure' },
      ],
    };

    const positions = computeLayout(branchingGraph, 'vertical');
    const b = positions.get('B')!;
    const c = positions.get('C')!;

    expect(b.y).toBe(c.y); // same layer -> same row
    expect(b.x).not.toBe(c.x); // but distinct columns, side by side
  });
});
