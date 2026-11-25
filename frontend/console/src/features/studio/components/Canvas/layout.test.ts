// File: layout.test.ts
// Proves computeLayout's own documented contract for both flow directions - added 2026-11-01 per
// the user's own request ("is it possible to [have] vertical flows"). The "horizontal" cases also
// guard the pre-existing default behavior: direction is an optional parameter, so every caller that
// predates this feature keeps working unchanged.

import { describe, expect, it } from 'vitest';
import type { WorkflowGraph } from '../../domain/types';
import { computeLayout, mergeWithPositionOverrides, prunePositionOverrides, type NodePosition } from './layout';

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

  it('"vertical" leaves room on the left for loop lines and their label (owner, 2026-11-25)', () => {
    const positions = computeLayout(linearGraph, 'vertical');
    expect(Math.min(...Array.from(positions.values()).map((p) => p.x))).toBeGreaterThanOrEqual(140);
    expect(computeLayout(linearGraph, 'horizontal').get('A')!.x).toBe(40);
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

// Added 2026-11-01 - GraphCanvas.tsx's own manual drag-position override map (per the user's own
// request to add free-form dragging) is purely a session-local Map layered on top of this file's
// auto layout; these two pure functions are the whole of its reset/merge contract, so they're
// tested here directly rather than only proven indirectly via a live browser drag.
describe('prunePositionOverrides', () => {
  it('drops an override whose node id no longer exists in the current graph (the REMOVE_NODE/undo-past-an-ADD case)', () => {
    const overrides = new Map<string, NodePosition>([
      ['A', { x: 10, y: 10 }],
      ['B', { x: 20, y: 20 }],
    ]);
    const result = prunePositionOverrides(overrides, new Set(['A']));

    expect(Array.from(result.keys())).toEqual(['A']);
  });

  it('returns the SAME Map reference when nothing needed pruning (referential-equality bail-out for the caller)', () => {
    const overrides = new Map<string, NodePosition>([['A', { x: 10, y: 10 }]]);
    const result = prunePositionOverrides(overrides, new Set(['A', 'B']));

    expect(result).toBe(overrides);
  });

  it('an empty override map prunes to itself', () => {
    const overrides = new Map<string, NodePosition>();
    expect(prunePositionOverrides(overrides, new Set(['A']))).toBe(overrides);
  });
});

describe('mergeWithPositionOverrides', () => {
  it('an override wins over the auto-computed layout for the same node id', () => {
    const layout = new Map<string, NodePosition>([
      ['A', { x: 0, y: 0 }],
      ['B', { x: 240, y: 0 }],
    ]);
    const overrides = new Map<string, NodePosition>([['B', { x: 999, y: 123 }]]);

    const merged = mergeWithPositionOverrides(layout, overrides);

    expect(merged.get('A')).toEqual({ x: 0, y: 0 }); // untouched node keeps the auto layout position
    expect(merged.get('B')).toEqual({ x: 999, y: 123 }); // dragged node keeps the author's own position
  });

  it('an override for a node id absent from the layout is silently ignored, not inserted as a new entry', () => {
    const layout = new Map<string, NodePosition>([['A', { x: 0, y: 0 }]]);
    const overrides = new Map<string, NodePosition>([['GONE', { x: 999, y: 999 }]]);

    const merged = mergeWithPositionOverrides(layout, overrides);

    expect(merged.has('GONE')).toBe(false);
    expect(Array.from(merged.keys())).toEqual(['A']);
  });

  it('returns the layout itself (no copy) when there are zero overrides', () => {
    const layout = new Map<string, NodePosition>([['A', { x: 0, y: 0 }]]);
    expect(mergeWithPositionOverrides(layout, new Map())).toBe(layout);
  });
});
