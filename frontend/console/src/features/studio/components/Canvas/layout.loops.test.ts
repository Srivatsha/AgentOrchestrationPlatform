// File: layout.loops.test.ts
// Proves the auto layout keeps a For Each frame clear of the steps that are not in it: the after-loop step starts a
// layer beyond the body (or beyond the reserved empty-body column), and nothing else lands inside a frame's area.

import { describe, expect, it } from 'vitest';
import { NODE_HEIGHT, NODE_WIDTH, computeFrameBounds, rectsIntersect, type FlowFrameData } from '@flow-canvas';
import { deriveLoopMemberships } from '../../domain/loops/loopMembership';
import { emptyLoopGraph, rowsLoopGraph } from '../../domain/loops/loopFixtures';
import type { WorkflowGraph } from '../../domain/types';
import { computeLayout } from './layout';

/** True when no non-member node box overlaps any frame drawn for the graph. */
function frameIsClear(graph: WorkflowGraph, direction: 'horizontal' | 'vertical'): boolean {
  const positions = computeLayout(graph, direction);
  const memberships = deriveLoopMemberships(graph);
  const frames: FlowFrameData[] = memberships.map((m) => ({ id: m.loopNodeId, variant: 'loop', ownerNodeId: m.loopNodeId, memberNodeIds: m.memberIds, collapsed: false, header: { title: '' } }));
  const bounds = computeFrameBounds(frames, positions, direction);
  return memberships.every((m) => {
    const rect = bounds.get(m.loopNodeId)!;
    return graph.nodes
      .filter((n) => n.nodeId !== m.loopNodeId && !m.memberIds.includes(n.nodeId))
      .every((n) => !rectsIntersect(rect, { x: positions.get(n.nodeId)!.x, y: positions.get(n.nodeId)!.y, width: NODE_WIDTH, height: NODE_HEIGHT }));
  });
}

describe('layout around For Each frames', () => {
  it('puts the after-loop step beyond the body, in both directions', () => {
    const graph = rowsLoopGraph();
    const h = computeLayout(graph, 'horizontal');
    expect(h.get('end')!.x).toBeGreaterThan(h.get('b')!.x);
    const v = computeLayout(graph, 'vertical');
    expect(v.get('end')!.y).toBeGreaterThan(v.get('b')!.y);
  });

  it('keeps every non-member clear of the frame', () => {
    expect(frameIsClear(rowsLoopGraph(), 'horizontal')).toBe(true);
    expect(frameIsClear(rowsLoopGraph(), 'vertical')).toBe(true);
  });

  it('reserves a column for an empty frame so the after-loop step does not sit on it', () => {
    expect(frameIsClear(emptyLoopGraph(), 'horizontal')).toBe(true);
    const h = computeLayout(emptyLoopGraph(), 'horizontal');
    expect(h.get('end')!.x).toBeGreaterThan(h.get('loop')!.x + NODE_WIDTH);
  });
});
