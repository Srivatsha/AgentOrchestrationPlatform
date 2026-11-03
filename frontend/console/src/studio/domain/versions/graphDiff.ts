// File: graphDiff.ts
// Pure structural diff of two workflow graphs, behind the "Compare" action in the version history
// panel. No React, no network: a version is an immutable JSON document, so comparing two is just
// comparing two values, and keeping it pure makes it trivially testable (graphDiff.test.ts) and
// reusable. Nodes and edges are matched by their ids because that is what the Registry and Runner
// treat as identity - a renamed id is, to the platform, a removal plus an addition, and the diff
// reports it that way rather than guessing at intent.

import type { GraphEdge, GraphNode, WorkflowGraph } from '../types';

/** One changed attribute of a node that exists in both versions. */
export interface NodeFieldChange {
  /** Which attribute changed: the node's type, its display name, or one entry of its properties bag. */
  readonly field: 'nodeType' | 'displayName' | 'property';
  /** The property key, when {@link field} is 'property'. */
  readonly key?: string;
  /** The value in the older graph, or undefined if it did not exist there. */
  readonly before: string | undefined;
  /** The value in the newer graph, or undefined if it no longer exists. */
  readonly after: string | undefined;
}

/** How one node differs between two versions. */
export type NodeDiff =
  | { readonly kind: 'added'; readonly nodeId: string; readonly node: GraphNode }
  | { readonly kind: 'removed'; readonly nodeId: string; readonly node: GraphNode }
  | { readonly kind: 'changed'; readonly nodeId: string; readonly changes: readonly NodeFieldChange[] };

/** How one edge differs between two versions. */
export type EdgeDiff =
  | { readonly kind: 'added'; readonly edgeId: string; readonly edge: GraphEdge }
  | { readonly kind: 'removed'; readonly edgeId: string; readonly edge: GraphEdge }
  | { readonly kind: 'changed'; readonly edgeId: string; readonly before: GraphEdge; readonly after: GraphEdge };

/** The full structured difference between an older and a newer graph. */
export interface GraphDiff {
  /** Set when the start node differs; null when it is the same. */
  readonly startNode: { readonly before: string; readonly after: string } | null;
  readonly nodes: readonly NodeDiff[];
  readonly edges: readonly EdgeDiff[];
  /** True when the two graphs are structurally identical. */
  readonly isEmpty: boolean;
}

/**
 * Diffs two graphs.
 *
 * Steps:
 * 1. Index both graphs' nodes and edges by id.
 * 2. Ids only in the newer graph are 'added'; ids only in the older graph are 'removed'.
 * 3. Ids in both are compared field by field (type, display name, every property key in either
 *    side); any difference yields a single 'changed' entry listing exactly what changed.
 * 4. Output order is deterministic (the newer graph's order for added/changed, then the older
 *    graph's order for removed) so the UI and tests are stable.
 *
 * @param older The graph being compared from.
 * @param newer The graph being compared to.
 */
export function diffGraphs(older: WorkflowGraph, newer: WorkflowGraph): GraphDiff {
  const olderNodes = new Map(older.nodes.map((n) => [n.nodeId, n]));
  const newerNodes = new Map(newer.nodes.map((n) => [n.nodeId, n]));

  const nodes: NodeDiff[] = [];
  for (const node of newer.nodes) {
    const before = olderNodes.get(node.nodeId);
    if (!before) {
      nodes.push({ kind: 'added', nodeId: node.nodeId, node });
      continue;
    }
    const changes = diffNode(before, node);
    if (changes.length > 0) {
      nodes.push({ kind: 'changed', nodeId: node.nodeId, changes });
    }
  }
  for (const node of older.nodes) {
    if (!newerNodes.has(node.nodeId)) {
      nodes.push({ kind: 'removed', nodeId: node.nodeId, node });
    }
  }

  const olderEdges = new Map(older.edges.map((e) => [e.edgeId, e]));
  const newerEdges = new Map(newer.edges.map((e) => [e.edgeId, e]));

  const edges: EdgeDiff[] = [];
  for (const edge of newer.edges) {
    const before = olderEdges.get(edge.edgeId);
    if (!before) {
      edges.push({ kind: 'added', edgeId: edge.edgeId, edge });
    } else if (
      before.fromNodeId !== edge.fromNodeId ||
      before.toNodeId !== edge.toNodeId ||
      before.conditionType !== edge.conditionType
    ) {
      edges.push({ kind: 'changed', edgeId: edge.edgeId, before, after: edge });
    }
  }
  for (const edge of older.edges) {
    if (!newerEdges.has(edge.edgeId)) {
      edges.push({ kind: 'removed', edgeId: edge.edgeId, edge });
    }
  }

  const startNode = older.startNodeId === newer.startNodeId ? null : { before: older.startNodeId, after: newer.startNodeId };

  return { startNode, nodes, edges, isEmpty: startNode === null && nodes.length === 0 && edges.length === 0 };
}

/** Lists what differs between two versions of the same node (empty when identical). */
function diffNode(before: GraphNode, after: GraphNode): NodeFieldChange[] {
  const changes: NodeFieldChange[] = [];

  if (before.nodeType !== after.nodeType) {
    changes.push({ field: 'nodeType', before: before.nodeType, after: after.nodeType });
  }
  // A missing display name and an empty one are the same thing to the author, so don't report noise.
  if ((before.displayName ?? '') !== (after.displayName ?? '')) {
    changes.push({ field: 'displayName', before: before.displayName, after: after.displayName });
  }

  const keys = new Set([...Object.keys(before.properties), ...Object.keys(after.properties)]);
  for (const key of [...keys].sort()) {
    const b = Object.prototype.hasOwnProperty.call(before.properties, key) ? before.properties[key] : undefined;
    const a = Object.prototype.hasOwnProperty.call(after.properties, key) ? after.properties[key] : undefined;
    if (b !== a) {
      changes.push({ field: 'property', key, before: b, after: a });
    }
  }
  return changes;
}
