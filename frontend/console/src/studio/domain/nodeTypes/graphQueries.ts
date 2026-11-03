// File: graphQueries.ts
// Small read-only graph queries the flow-control node types share (fork/join pairing, for-each
// loop-back). Kept out of the individual node type files so each rule reads as policy, not as
// traversal code, and so there is exactly one definition of "can X reach Y".

import type { GraphEdge, WorkflowGraph } from '../types';

/** Outgoing edges of one node, in declaration order. */
export function outgoingEdges(graph: WorkflowGraph, nodeId: string): GraphEdge[] {
  return graph.edges.filter((e) => e.fromNodeId === nodeId);
}

/** Incoming edges of one node, in declaration order. */
export function incomingEdges(graph: WorkflowGraph, nodeId: string): GraphEdge[] {
  return graph.edges.filter((e) => e.toNodeId === nodeId);
}

/**
 * True when `toId` is reachable from `fromId` by following edges forward (a node reaches itself
 * only via a real cycle, never trivially).
 *
 * @param skipEdge optional predicate; an edge for which it returns true is not followed.
 */
export function canReach(graph: WorkflowGraph, fromId: string, toId: string, skipEdge?: (edge: GraphEdge) => boolean): boolean {
  const visited = new Set<string>();
  const stack: string[] = [];
  for (const edge of outgoingEdges(graph, fromId)) {
    if (!skipEdge?.(edge)) stack.push(edge.toNodeId);
  }
  while (stack.length > 0) {
    const current = stack.pop()!;
    if (current === toId) return true;
    if (visited.has(current)) continue;
    visited.add(current);
    for (const edge of outgoingEdges(graph, current)) {
      if (!skipEdge?.(edge)) stack.push(edge.toNodeId);
    }
  }
  return false;
}

/** The edges of a fork that are parallel BRANCHES: everything except OnFailure (which is the fork-level failure route, mirroring the runner). */
export function forkBranchEdges(graph: WorkflowGraph, forkNodeId: string): GraphEdge[] {
  return outgoingEdges(graph, forkNodeId).filter((e) => e.conditionType !== 'OnFailure');
}
