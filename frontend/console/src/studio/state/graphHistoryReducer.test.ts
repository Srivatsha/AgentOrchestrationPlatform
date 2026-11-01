// File: graphHistoryReducer.test.ts
// Proves undo/redo operates on the graph DOCUMENT model - this chunk's own Definition of Done -
// entirely without React or the DOM: every assertion here is on the WorkflowGraph value itself.

import { describe, expect, it } from 'vitest';
import type { WorkflowGraph } from '../domain/types';
import { createInitialHistory, graphHistoryReducer } from './graphHistoryReducer';

const emptyGraph: WorkflowGraph = { startNodeId: 'A', nodes: [{ nodeId: 'A', nodeType: 'terminal', properties: {} }], edges: [] };

describe('graphHistoryReducer', () => {
  it('ADD_NODE then UNDO restores the exact prior graph document, not just a visual state', () => {
    const initial = createInitialHistory(emptyGraph);
    const afterAdd = graphHistoryReducer(initial, { type: 'ADD_NODE', node: { nodeId: 'B', nodeType: 'terminal', properties: {} } });

    expect(afterAdd.present.nodes.map((n) => n.nodeId)).toEqual(['A', 'B']);

    const afterUndo = graphHistoryReducer(afterAdd, { type: 'UNDO' });
    expect(afterUndo.present).toEqual(emptyGraph);
    expect(afterUndo.present.nodes.map((n) => n.nodeId)).toEqual(['A']);
  });

  it('UNDO then REDO restores the redone state exactly', () => {
    const initial = createInitialHistory(emptyGraph);
    const afterAdd = graphHistoryReducer(initial, { type: 'ADD_NODE', node: { nodeId: 'B', nodeType: 'terminal', properties: {} } });
    const afterUndo = graphHistoryReducer(afterAdd, { type: 'UNDO' });
    const afterRedo = graphHistoryReducer(afterUndo, { type: 'REDO' });

    expect(afterRedo.present).toEqual(afterAdd.present);
  });

  it('a fresh edit after an undo discards the redo branch (standard undo/redo semantics)', () => {
    const initial = createInitialHistory(emptyGraph);
    const afterAddB = graphHistoryReducer(initial, { type: 'ADD_NODE', node: { nodeId: 'B', nodeType: 'terminal', properties: {} } });
    const afterUndo = graphHistoryReducer(afterAddB, { type: 'UNDO' });
    const afterAddC = graphHistoryReducer(afterUndo, { type: 'ADD_NODE', node: { nodeId: 'C', nodeType: 'terminal', properties: {} } });

    expect(afterAddC.present.nodes.map((n) => n.nodeId)).toEqual(['A', 'C']);
    expect(afterAddC.future).toEqual([]);

    // Redoing now does nothing - the "add B" branch is gone.
    const afterRedoNoOp = graphHistoryReducer(afterAddC, { type: 'REDO' });
    expect(afterRedoNoOp).toBe(afterAddC);
  });

  it('ADD_NODE_WITH_EDGE adds both the node and its edge as one atomic history step', () => {
    const initial = createInitialHistory(emptyGraph);
    const afterAdd = graphHistoryReducer(initial, {
      type: 'ADD_NODE_WITH_EDGE',
      node: { nodeId: 'B', nodeType: 'terminal', properties: {} },
      edge: { edgeId: 'e1', fromNodeId: 'A', toNodeId: 'B', conditionType: 'Always' },
    });

    expect(afterAdd.present.nodes.map((n) => n.nodeId)).toEqual(['A', 'B']);
    expect(afterAdd.present.edges).toEqual([{ edgeId: 'e1', fromNodeId: 'A', toNodeId: 'B', conditionType: 'Always' }]);

    // One UNDO removes BOTH the node and its edge - a single logical action, not two.
    const afterUndo = graphHistoryReducer(afterAdd, { type: 'UNDO' });
    expect(afterUndo.present).toEqual(emptyGraph);
  });

  it('APPLY_BATCH applies every sub-action and undoes as ONE atomic step (not one per sub-action)', () => {
    const initial = createInitialHistory(emptyGraph);

    const afterBatch = graphHistoryReducer(initial, {
      type: 'APPLY_BATCH',
      actions: [
        { type: 'ADD_NODE', node: { nodeId: 'B', nodeType: 'terminal', properties: {} } },
        { type: 'ADD_NODE', node: { nodeId: 'C', nodeType: 'terminal', properties: {} } },
        { type: 'ADD_EDGE', edge: { edgeId: 'e1', fromNodeId: 'A', toNodeId: 'B', conditionType: 'Always' } },
      ],
    });

    expect(afterBatch.present.nodes.map((n) => n.nodeId)).toEqual(['A', 'B', 'C']);
    expect(afterBatch.present.edges).toEqual([{ edgeId: 'e1', fromNodeId: 'A', toNodeId: 'B', conditionType: 'Always' }]);
    // The whole batch is exactly one past entry - not three.
    expect(afterBatch.past).toEqual([emptyGraph]);

    const afterUndo = graphHistoryReducer(afterBatch, { type: 'UNDO' });
    expect(afterUndo.present).toEqual(emptyGraph);
  });

  it('REMOVE_NODE also removes every edge touching that node (no dangling edges left behind)', () => {
    const graphWithEdge: WorkflowGraph = {
      startNodeId: 'A',
      nodes: [
        { nodeId: 'A', nodeType: 'harness.turn', properties: { SystemInstructions: 'x' } },
        { nodeId: 'B', nodeType: 'terminal', properties: {} },
      ],
      edges: [{ edgeId: 'e1', fromNodeId: 'A', toNodeId: 'B', conditionType: 'Always' }],
    };
    const initial = createInitialHistory(graphWithEdge);

    const afterRemove = graphHistoryReducer(initial, { type: 'REMOVE_NODE', nodeId: 'B' });

    expect(afterRemove.present.nodes.map((n) => n.nodeId)).toEqual(['A']);
    expect(afterRemove.present.edges).toEqual([]);
  });

  it('UPDATE_NODE_PROPERTIES merges properties without dropping untouched keys', () => {
    const graph: WorkflowGraph = {
      startNodeId: 'A',
      nodes: [{ nodeId: 'A', nodeType: 'toolkit.http', properties: { Url: 'https://x', Method: 'GET' } }],
      edges: [],
    };
    const initial = createInitialHistory(graph);

    const updated = graphHistoryReducer(initial, { type: 'UPDATE_NODE_PROPERTIES', nodeId: 'A', properties: { Url: 'https://y' } });

    expect(updated.present.nodes[0].properties).toEqual({ Url: 'https://y', Method: 'GET' });
  });
});
