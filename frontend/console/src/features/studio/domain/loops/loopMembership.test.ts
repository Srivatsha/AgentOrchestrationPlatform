// File: loopMembership.test.ts
// Proves frame membership is derived from the edges: the body is what the OnSuccess edge reaches before the line back
// to the For Each, the after-loop step is never a member, and the odd shapes (empty body, nesting, a step that leaves,
// other cycles, missing edges) are handled without throwing.

import { describe, expect, it } from 'vitest';
import { deriveLoopMemberships, loopsContaining } from './loopMembership';
import { edge, emptyLoopGraph, nestedLoopGraph, node, rowsLoopGraph } from './loopFixtures';

describe('deriveLoopMemberships', () => {
  it('finds the body, the loop-back and the exit of a plain loop', () => {
    const [m] = deriveLoopMemberships(rowsLoopGraph());
    expect(m.loopNodeId).toBe('loop');
    expect(m.bodyEntryId).toBe('a');
    expect([...m.memberIds].sort()).toEqual(['a', 'b']);
    expect(m.loopBackSourceIds).toEqual(['b']);
    expect(m.exitEdges.map((e) => e.toNodeId)).toEqual(['end']);
    expect(m.leavingEdges).toEqual([]);
  });

  it('never counts the step before or after the loop as a member', () => {
    const [m] = deriveLoopMemberships(rowsLoopGraph());
    expect(m.memberIds).not.toContain('read');
    expect(m.memberIds).not.toContain('end');
  });

  it('gives an empty body no members', () => {
    const [m] = deriveLoopMemberships(emptyLoopGraph());
    expect(m.bodyEntryId).toBeNull();
    expect(m.memberIds).toEqual([]);
  });

  it('treats a body edge that points back at the loop as an empty body', () => {
    const graph = emptyLoopGraph();
    const [m] = deriveLoopMemberships({ ...graph, edges: [...graph.edges, edge('loop', 'loop', 'OnSuccess')] });
    expect(m.memberIds).toEqual([]);
  });

  it('puts the inner loop body inside the outer frame too (nesting)', () => {
    const memberships = deriveLoopMemberships(nestedLoopGraph());
    const outer = memberships.find((m) => m.loopNodeId === 'outer')!;
    const inner = memberships.find((m) => m.loopNodeId === 'inner')!;
    expect([...outer.memberIds].sort()).toEqual(['inner', 'x', 'y']);
    expect([...inner.memberIds]).toEqual(['x']);
    expect(loopsContaining(memberships, 'x')).toEqual(['inner', 'outer']);
    expect(loopsContaining(memberships, 'y')).toEqual(['outer']);
  });

  it('reports a body step that goes to the after-loop step as leaving, and leaves that step out', () => {
    const graph = rowsLoopGraph();
    const [m] = deriveLoopMemberships({ ...graph, edges: [...graph.edges, edge('a', 'end', 'OnFailure', 'e-a-end-fail')] });
    expect(m.memberIds).not.toContain('end');
    expect(m.leavingEdges.map((e) => e.edgeId)).toEqual(['e-a-end-fail']);
  });

  it('reports a body step that leads to a dead-end step as leaving', () => {
    const graph = rowsLoopGraph();
    const [m] = deriveLoopMemberships({ ...graph, nodes: [...graph.nodes, node('stop', 'terminal.end')], edges: [...graph.edges, edge('a', 'stop', 'OnFailure', 'e-a-stop')] });
    expect(m.memberIds).not.toContain('stop');
    expect(m.leavingEdges.map((e) => e.edgeId)).toEqual(['e-a-stop']);
  });

  it('survives a cycle inside the body other than the loop-back', () => {
    const graph = rowsLoopGraph();
    const [m] = deriveLoopMemberships({ ...graph, edges: [...graph.edges, edge('b', 'a', 'OnFailure', 'e-b-a-retry')] });
    expect([...m.memberIds].sort()).toEqual(['a', 'b']);
  });

  it('shows a body with no loop-back as just its entry step, never the whole rest of the graph', () => {
    const graph = rowsLoopGraph();
    const [m] = deriveLoopMemberships({ ...graph, edges: graph.edges.filter((e) => e.edgeId !== 'e-b-loop') });
    expect(m.memberIds).toEqual(['a']);
    expect(m.loopBackEdges).toEqual([]);
  });

  it('skips edges whose ends are missing instead of throwing', () => {
    const graph = rowsLoopGraph();
    const [m] = deriveLoopMemberships({ ...graph, edges: [...graph.edges, edge('b', 'ghost'), edge('ghost', 'a')] });
    expect([...m.memberIds].sort()).toEqual(['a', 'b']);
  });

  it('returns nothing for a graph without a For Each', () => {
    expect(deriveLoopMemberships({ startNodeId: 'a', nodes: [node('a')], edges: [] })).toEqual([]);
  });
});
