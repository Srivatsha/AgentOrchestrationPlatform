// File: graphSelectionOps.ts
// Pure planners for the multi-node edits the keyboard shortcuts perform - copy, paste/duplicate with
// id remapping, and delete. Each returns GraphActions (never dispatches), so a caller can wrap them
// in ONE APPLY_BATCH and the whole edit is a single undo step. Pure so the id-collision rules - the
// part that corrupts a document if wrong - are unit-tested (graphSelectionOps.test.ts) instead of
// verified by eye.
//
// Positions are deliberately not part of the graph (see layout.ts), so paste plans return the new
// nodes' positions separately; the caller hands those to the layout store, which is NOT in the
// undo history. Undoing a paste therefore removes the nodes (their orphaned position overrides are
// pruned by the layout hook) without a second step.

import type { GraphEdge, GraphNode, WorkflowGraph } from '../domain/types';
import type { NodePosition } from '../components/Canvas/layout';
import type { GraphAction } from './graphHistoryReducer';

/** An action legal inside APPLY_BATCH (the reducer forbids nesting load/undo/redo/batch). */
export type BatchableAction = Exclude<GraphAction, { type: 'LOAD_GRAPH' | 'UNDO' | 'REDO' | 'APPLY_BATCH' }>;

/** A snapshot of copied nodes, the edges strictly between them, and where they were on the canvas. */
export interface GraphClipboard {
  readonly nodes: readonly GraphNode[];
  readonly edges: readonly GraphEdge[];
  readonly positions: ReadonlyMap<string, NodePosition>;
}

/** What pasting would do: the actions to batch, plus the new ids and positions for selection/layout. */
export interface PastePlan {
  readonly actions: readonly BatchableAction[];
  readonly newNodeIds: readonly string[];
  readonly positions: ReadonlyMap<string, NodePosition>;
}

/**
 * Captures the selected nodes for copy.
 *
 * Steps: keep selected nodes that exist (in graph order, so paste order is stable); keep only edges
 * whose BOTH endpoints are in the selection - an edge to an uncopied node would dangle after paste,
 * and the registry rejects dangling edges; remember each node's current position. Returns null when
 * nothing copyable is selected so the caller can leave the existing clipboard untouched.
 */
export function copySelection(
  graph: WorkflowGraph,
  selectedNodeIds: ReadonlySet<string>,
  positions: ReadonlyMap<string, NodePosition>,
): GraphClipboard | null {
  const nodes = graph.nodes.filter((n) => selectedNodeIds.has(n.nodeId));
  if (nodes.length === 0) return null;
  const copiedIds = new Set(nodes.map((n) => n.nodeId));
  const edges = graph.edges.filter((e) => copiedIds.has(e.fromNodeId) && copiedIds.has(e.toNodeId));
  const copiedPositions = new Map<string, NodePosition>();
  for (const n of nodes) {
    const p = positions.get(n.nodeId);
    if (p) copiedPositions.set(n.nodeId, p);
  }
  return { nodes, edges, positions: copiedPositions };
}

/** Allocates `<sanitized-type>_<n>`, the same naming scheme the page's "add node" uses, skipping every id in `taken` and recording the choice in it. */
function allocateNodeId(taken: Set<string>, nodeType: string): string {
  const base = nodeType.replace(/[^a-zA-Z0-9]/g, '_');
  let n = 1;
  while (taken.has(`${base}_${n}`)) n += 1;
  const id = `${base}_${n}`;
  taken.add(id);
  return id;
}

/** Allocates `e-<from>-<to>-<n>` (the page's existing edge-id scheme) skipping every taken id. */
function allocateEdgeId(taken: Set<string>, from: string, to: string): string {
  let n = 1;
  while (taken.has(`e-${from}-${to}-${n}`)) n += 1;
  const id = `e-${from}-${to}-${n}`;
  taken.add(id);
  return id;
}

/**
 * Plans a paste (also used by duplicate).
 *
 * Steps:
 * 1. Allocate a fresh node id per clipboard node that collides with neither the live graph nor an
 *    id already allocated in this same paste (two copied nodes of one type must not both become
 *    `agent_2`).
 * 2. Re-create edges between the copies with remapped endpoints and fresh edge ids, preserving each
 *    edge's condition. Edges to nodes outside the clipboard were never captured.
 * 3. Offset positions by `offset` so the copies do not sit exactly on the originals.
 * 4. A pasted node is never the start node: startNodeId is not touched, so pasting cannot silently
 *    re-route where a run begins.
 * The actions are ADD_NODE per node then ADD_EDGE per edge, intended for one APPLY_BATCH.
 */
export function planPaste(clipboard: GraphClipboard, graph: WorkflowGraph, offset: NodePosition): PastePlan {
  const takenNodeIds = new Set(graph.nodes.map((n) => n.nodeId));
  const takenEdgeIds = new Set(graph.edges.map((e) => e.edgeId));
  const idMap = new Map<string, string>();
  const actions: BatchableAction[] = [];
  const positions = new Map<string, NodePosition>();

  for (const node of clipboard.nodes) {
    const newId = allocateNodeId(takenNodeIds, node.nodeType);
    idMap.set(node.nodeId, newId);
    actions.push({ type: 'ADD_NODE', node: { ...node, nodeId: newId, properties: { ...node.properties } } });
    const original = clipboard.positions.get(node.nodeId);
    if (original) positions.set(newId, { x: original.x + offset.x, y: original.y + offset.y });
  }

  for (const edge of clipboard.edges) {
    const from = idMap.get(edge.fromNodeId);
    const to = idMap.get(edge.toNodeId);
    if (!from || !to) continue;
    actions.push({ type: 'ADD_EDGE', edge: { edgeId: allocateEdgeId(takenEdgeIds, from, to), fromNodeId: from, toNodeId: to, conditionType: edge.conditionType } });
  }

  return { actions, newNodeIds: clipboard.nodes.map((n) => idMap.get(n.nodeId)!), positions };
}

/**
 * Plans deleting the current selection: the selected edge (if any) and every selected node
 * (REMOVE_NODE already drops that node's incident edges). Ids not in the graph are skipped, so a
 * stale selection never produces a no-op history entry.
 */
export function planDelete(graph: WorkflowGraph, selectedNodeIds: ReadonlySet<string>, selectedEdgeId: string | null): BatchableAction[] {
  const actions: BatchableAction[] = [];
  if (selectedEdgeId && graph.edges.some((e) => e.edgeId === selectedEdgeId)) {
    actions.push({ type: 'REMOVE_EDGE', edgeId: selectedEdgeId });
  }
  for (const node of graph.nodes) {
    if (selectedNodeIds.has(node.nodeId)) actions.push({ type: 'REMOVE_NODE', nodeId: node.nodeId });
  }
  return actions;
}

/**
 * Plans a drag-to-connect edge: null for a self-edge or an exact duplicate (same from, to AND
 * condition Always is the only thing drag creates, so any existing from->to edge counts as a
 * duplicate - two parallel edges between the same pair are never what a drag means).
 */
export function planConnect(graph: WorkflowGraph, fromNodeId: string, toNodeId: string): BatchableAction | null {
  if (fromNodeId === toNodeId) return null;
  const known = new Set(graph.nodes.map((n) => n.nodeId));
  if (!known.has(fromNodeId) || !known.has(toNodeId)) return null;
  if (graph.edges.some((e) => e.fromNodeId === fromNodeId && e.toNodeId === toNodeId)) return null;
  const edgeId = allocateEdgeId(new Set(graph.edges.map((e) => e.edgeId)), fromNodeId, toNodeId);
  return { type: 'ADD_EDGE', edge: { edgeId, fromNodeId, toNodeId, conditionType: 'Always' } };
}

/**
 * Plans moving one end of an existing edge to another node, as the actions for ONE APPLY_BATCH:
 * REMOVE_EDGE then ADD_EDGE under the same edge id and condition. Returns null when the move is a
 * no-op (same node), a self-edge, or would duplicate another existing edge.
 */
export function planReconnect(
  graph: WorkflowGraph,
  edgeId: string,
  end: 'from' | 'to',
  newNodeId: string,
): BatchableAction[] | null {
  const edge = graph.edges.find((e) => e.edgeId === edgeId);
  if (!edge) return null;
  if (!graph.nodes.some((n) => n.nodeId === newNodeId)) return null;
  const next: GraphEdge = end === 'from' ? { ...edge, fromNodeId: newNodeId } : { ...edge, toNodeId: newNodeId };
  if (next.fromNodeId === edge.fromNodeId && next.toNodeId === edge.toNodeId) return null;
  if (next.fromNodeId === next.toNodeId) return null;
  if (graph.edges.some((e) => e.edgeId !== edgeId && e.fromNodeId === next.fromNodeId && e.toNodeId === next.toNodeId)) return null;
  return [
    { type: 'REMOVE_EDGE', edgeId },
    { type: 'ADD_EDGE', edge: next },
  ];
}
