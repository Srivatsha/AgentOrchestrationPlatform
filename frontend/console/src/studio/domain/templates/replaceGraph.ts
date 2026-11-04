// File: replaceGraph.ts
// Replacing the whole canvas as ONE undo step. LOAD_GRAPH resets history (it is for swapping in a
// different workflow), so applying a template or an import instead expresses "replace" as an
// APPLY_BATCH of existing primitive actions - remove every current node, add the new nodes and edges,
// set the start node - which the reducer records as a single history entry. No reducer change needed.

import type { GraphAction } from '../../state/graphHistoryReducer';
import type { WorkflowGraph } from '../types';

type BatchAction = Exclude<GraphAction, { type: 'LOAD_GRAPH' | 'UNDO' | 'REDO' | 'APPLY_BATCH' }>;

/** True when the graph holds nothing an author built: no edges and at most the single placeholder node a new workflow starts with. */
export function isEmptyGraph(graph: WorkflowGraph): boolean {
  if (graph.edges.length > 0 || graph.nodes.length > 1) return false;
  if (graph.nodes.length === 0) return true;
  const only = graph.nodes[0];
  return only.nodeType === 'terminal' && Object.keys(only.properties).length === 0;
}

/** Builds the batch of primitive actions that turns `current` into `next`. REMOVE_NODE also drops that node's edges, so no edge removals are needed. */
export function buildReplaceGraphActions(current: WorkflowGraph, next: WorkflowGraph): BatchAction[] {
  return [
    ...current.nodes.map((n): BatchAction => ({ type: 'REMOVE_NODE', nodeId: n.nodeId })),
    ...next.nodes.map((n): BatchAction => ({ type: 'ADD_NODE', node: { ...n, properties: { ...n.properties } } })),
    ...next.edges.map((e): BatchAction => ({ type: 'ADD_EDGE', edge: { ...e } })),
    { type: 'SET_START_NODE', nodeId: next.startNodeId },
  ];
}
