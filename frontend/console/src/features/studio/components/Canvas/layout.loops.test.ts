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

  it.each(['horizontal', 'vertical'] as const)('keeps the For Each off its frame header and leaves room for the words, %s layout', (direction) => {
    const graph = rowsLoopGraph();
    const positions = computeLayout(graph, direction);
    const m = deriveLoopMemberships(graph)[0];
    // The frame as the run page draws it (with progress) and as Studio draws it (without): the same bounds.
    const base: FlowFrameData = { id: 'loop', variant: 'loop', ownerNodeId: 'loop', memberNodeIds: m.memberIds, collapsed: false, header: { title: 'For each row' } };
    const watched = { ...base, progress: { value: 8, max: 8, text: 'Row 8 of 8, 8 done, 0 failed' } };
    const rect = computeFrameBounds([base], positions, direction).get('loop')!;
    expect(computeFrameBounds([watched], positions, direction).get('loop')).toEqual(rect);
    // The For Each box overlaps neither the header band nor any other part of the frame.
    const owner = positions.get('loop')!;
    expect(rectsIntersect(rect, { x: owner.x, y: owner.y, width: NODE_WIDTH, height: NODE_HEIGHT })).toBe(false);
    // The gap between the For Each and the frame holds the "each row" word (at least 24 units clear).
    const clear = direction === 'vertical' ? rect.y - (owner.y + NODE_HEIGHT) : rect.x - (owner.x + NODE_WIDTH);
    expect(clear).toBeGreaterThanOrEqual(24);
    // The header, the exit line lane (above or right of the frame) and the loop-back line (below or left) stay on the canvas.
    expect(rect.y).toBeGreaterThanOrEqual(direction === 'horizontal' ? 56 : 0);
    const leftmostBody = Math.min(...m.memberIds.map((id) => positions.get(id)!.x));
    if (direction === 'vertical') expect(leftmostBody).toBeGreaterThanOrEqual(120);
  });

  it('is deterministic, so Studio and the run page start from the same layout', () => {
    const a = computeLayout(rowsLoopGraph(), 'vertical');
    const b = computeLayout(rowsLoopGraph(), 'vertical');
    expect([...a]).toEqual([...b]);
  });

  it('reserves a column for an empty frame so the after-loop step does not sit on it', () => {
    expect(frameIsClear(emptyLoopGraph(), 'horizontal')).toBe(true);
    const h = computeLayout(emptyLoopGraph(), 'horizontal');
    expect(h.get('end')!.x).toBeGreaterThan(h.get('loop')!.x + NODE_WIDTH);
  });
});
