// File: loopFrameOps.test.ts
// Proves the For Each authoring edits as pure graph operations: "+" after the last body step stays inside the frame,
// "+" on an empty For Each starts the body, a loose step dropped into a frame is wired in, a step dragged out is
// reconnected after the loop with the loop-back repaired, a Source change fills Max items, and each gesture is ONE
// undo step through the existing history reducer.

import { describe, expect, it } from 'vitest';
import { deriveLoopMemberships } from '../domain/loops/loopMembership';
import { edge, emptyLoopGraph, node, rowsLoopGraph } from '../domain/loops/loopFixtures';
import type { WorkflowGraph } from '../domain/types';
import { createInitialHistory, graphHistoryReducer } from './graphHistoryReducer';
import { planAddNext, planDragOutOfLoop, planDropIntoLoop, planPropertyChange } from './loopFrameOps';

/** Applies a gesture's actions as ONE batch through the reducer and returns the history. */
function applyBatch(graph: WorkflowGraph, actions: NonNullable<ReturnType<typeof planDropIntoLoop>>) {
  return graphHistoryReducer(createInitialHistory(graph), { type: 'APPLY_BATCH', actions });
}

/** The sorted `from>to:condition` lines of a graph, for readable comparisons. */
function lines(graph: WorkflowGraph): string[] {
  return graph.edges.map((e) => `${e.fromNodeId}>${e.toNodeId}:${e.conditionType}`).sort();
}

describe('planAddNext', () => {
  it('keeps a step added after the last body step inside the frame', () => {
    const graph = rowsLoopGraph();
    const history = applyBatch(graph, planAddNext(graph, 'b', node('c')));
    const next = history.present;
    expect(lines(next)).toContain('b>c:OnSuccess');
    expect(lines(next)).toContain('c>loop:OnSuccess');
    expect(lines(next)).not.toContain('b>loop:OnSuccess');
    const [m] = deriveLoopMemberships(next);
    expect([...m.memberIds].sort()).toEqual(['a', 'b', 'c']);
  });

  it('starts the body when "+" is used on an empty For Each, and adds the loop-back', () => {
    const graph = emptyLoopGraph();
    const next = applyBatch(graph, planAddNext(graph, 'loop', node('c'))).present;
    expect(lines(next)).toContain('loop>c:OnSuccess');
    expect(lines(next)).toContain('c>loop:OnSuccess');
    expect(deriveLoopMemberships(next)[0].memberIds).toEqual(['c']);
  });

  it('adds an ordinary Always edge after a step that is not in a loop, or after a For Each that already has a body', () => {
    const graph = rowsLoopGraph();
    expect(lines(applyBatch(graph, planAddNext(graph, 'read', node('c'))).present)).toContain('read>c:Always');
    expect(lines(applyBatch(graph, planAddNext(graph, 'loop', node('c'))).present)).toContain('loop>c:Always');
  });

  it('gives a new For Each after a Read table its Max items from the table', () => {
    const graph = { ...rowsLoopGraph({ readProps: { MaxRows: '120' } }), edges: [] as WorkflowGraph['edges'] };
    const next = applyBatch(graph, planAddNext(graph, 'read', node('newLoop', 'loop.foreach'))).present;
    expect(next.nodes.find((n) => n.nodeId === 'newLoop')?.properties.MaxItems).toBe('120');
  });

  it('is one undo step', () => {
    const graph = rowsLoopGraph();
    const undone = graphHistoryReducer(applyBatch(graph, planAddNext(graph, 'b', node('c'))), { type: 'UNDO' });
    expect(undone.present).toBe(graph);
  });
});

describe('planDropIntoLoop', () => {
  it('wires a loose step into an empty frame: body entry from the For Each and the line back', () => {
    const graph = { ...emptyLoopGraph(), nodes: [...emptyLoopGraph().nodes, node('c')] };
    const next = applyBatch(graph, planDropIntoLoop(graph, 'loop', 'c')!).present;
    expect(lines(next)).toEqual(expect.arrayContaining(['loop>c:OnSuccess', 'c>loop:OnSuccess']));
    expect(deriveLoopMemberships(next)[0].memberIds).toEqual(['c']);
  });

  it('appends a loose step to a frame that already has a body: the loop-back moves to the new last step', () => {
    const graph = { ...rowsLoopGraph(), nodes: [...rowsLoopGraph().nodes, node('c')] };
    const next = applyBatch(graph, planDropIntoLoop(graph, 'loop', 'c')!).present;
    expect(lines(next)).toEqual(expect.arrayContaining(['b>c:OnSuccess', 'c>loop:OnSuccess']));
    expect(lines(next)).not.toContain('b>loop:OnSuccess');
    expect([...deriveLoopMemberships(next)[0].memberIds].sort()).toEqual(['a', 'b', 'c']);
  });

  it('refuses a step that already has edges, one already inside, the loop itself, and a node that is not a For Each', () => {
    const graph = rowsLoopGraph();
    expect(planDropIntoLoop(graph, 'loop', 'end')).toBeNull();
    expect(planDropIntoLoop(graph, 'loop', 'a')).toBeNull();
    expect(planDropIntoLoop(graph, 'loop', 'loop')).toBeNull();
    const loose = { ...graph, nodes: [...graph.nodes, node('c')] };
    expect(planDropIntoLoop(loose, 'a', 'c')).toBeNull();
    expect(planDropIntoLoop(loose, 'ghost', 'c')).toBeNull();
  });

  it('is one undo step', () => {
    const graph = { ...emptyLoopGraph(), nodes: [...emptyLoopGraph().nodes, node('c')] };
    const undone = graphHistoryReducer(applyBatch(graph, planDropIntoLoop(graph, 'loop', 'c')!), { type: 'UNDO' });
    expect(undone.present).toBe(graph);
  });
});

describe('planDragOutOfLoop', () => {
  it('takes the last step out, repairs the loop-back and reconnects the step after the loop', () => {
    const graph = rowsLoopGraph();
    const next = applyBatch(graph, planDragOutOfLoop(graph, 'loop', 'b')!).present;
    expect(lines(next)).toContain('a>loop:OnSuccess');
    expect(lines(next)).toContain('loop>b:Always');
    expect(lines(next)).toContain('b>end:Always');
    expect(lines(next)).not.toContain('loop>end:Always');
    expect(deriveLoopMemberships(next)[0].memberIds).toEqual(['a']);
  });

  it('takes the first step out, making the next step the body entry', () => {
    const graph = rowsLoopGraph();
    const next = applyBatch(graph, planDragOutOfLoop(graph, 'loop', 'a')!).present;
    expect(lines(next)).toContain('loop>b:OnSuccess');
    expect(deriveLoopMemberships(next)[0].memberIds).toEqual(['b']);
  });

  it('leaves an empty body when the only step is dragged out, and puts the step straight after the loop when nothing followed', () => {
    const graph: WorkflowGraph = {
      startNodeId: 'read',
      nodes: [node('read', 'file.read_table'), node('loop', 'loop.foreach'), node('a')],
      edges: [edge('read', 'loop'), edge('loop', 'a', 'OnSuccess'), edge('a', 'loop', 'OnSuccess')],
    };
    const next = applyBatch(graph, planDragOutOfLoop(graph, 'loop', 'a')!).present;
    expect(lines(next)).toEqual(['loop>a:Always', 'read>loop:Always']);
    expect(deriveLoopMemberships(next)[0].memberIds).toEqual([]);
  });

  it('refuses a step that is not inside the loop', () => {
    expect(planDragOutOfLoop(rowsLoopGraph(), 'loop', 'end')).toBeNull();
  });

  it('is one undo step', () => {
    const graph = rowsLoopGraph();
    const undone = graphHistoryReducer(applyBatch(graph, planDragOutOfLoop(graph, 'loop', 'b')!), { type: 'UNDO' });
    expect(undone.present).toBe(graph);
  });
});

describe('planPropertyChange', () => {
  it('fills Max items when a For Each Source is set to the previous step', () => {
    const graph = rowsLoopGraph({ readProps: { MaxRows: '90' }, loopProps: { Source: 'input' } });
    const next = applyBatch(graph, planPropertyChange(graph, 'loop', 'Source', 'previous')).present;
    const loop = next.nodes.find((n) => n.nodeId === 'loop')!;
    expect(loop.properties).toMatchObject({ Source: 'previous', MaxItems: '90' });
  });

  it('never overwrites an author-set Max items', () => {
    const graph = rowsLoopGraph({ readProps: { MaxRows: '90' }, loopProps: { Source: 'input', MaxItems: '10' } });
    expect(planPropertyChange(graph, 'loop', 'Source', 'previous')).toHaveLength(1);
  });

  it('is a plain single update for any other property or node', () => {
    const graph = rowsLoopGraph();
    expect(planPropertyChange(graph, 'loop', 'Path', 'rows')).toHaveLength(1);
    expect(planPropertyChange(graph, 'a', 'Source', 'previous')).toHaveLength(1);
  });
});
