// File: layout.ts
// Deterministic, presentation-only auto-layout for the canvas - computed fresh from the graph
// document on every render (never stored as separate, independently-mutable state), so there is no
// second source of truth to desync from the graph document undo/redo already governs. Node
// positions are NOT part of WorkflowGraph (the real wire shape carries no x/y - GraphNodeHttpDto
// has no such field), so this is purely a rendering concern, kept out of domain/ entirely.

import type { WorkflowGraph } from '../../domain/types';

/** One node's computed canvas position (top-left corner, in SVG user units). */
export interface NodePosition {
  readonly x: number;
  readonly y: number;
}

const COLUMN_WIDTH = 240;
const ROW_HEIGHT = 110;
const LEFT_MARGIN = 40;
const TOP_MARGIN = 40;

/**
 * Computes a simple layered (BFS-depth) layout: the start node's depth is 0, every other
 * reachable node's depth is one more than its shallowest predecessor, and unreachable nodes are
 * placed in one trailing column so they are still visible (and visually obviously disconnected)
 * rather than silently overlapping another node at the origin.
 *
 * Steps:
 * 1. BFS from startNodeId, recording each node's depth (its column) the first time it is reached.
 * 2. Within a column, place nodes in the order they were first discovered, evenly spaced by row.
 * 3. Any node never reached by the BFS (the validator's own UNREACHABLE_NODE case) goes into one
 *    extra trailing column, so an invalid graph still renders every node somewhere.
 */
export function computeLayout(graph: WorkflowGraph): ReadonlyMap<string, NodePosition> {
  const adjacency = new Map<string, string[]>();
  for (const node of graph.nodes) {
    adjacency.set(node.nodeId, []);
  }
  for (const edge of graph.edges) {
    adjacency.get(edge.fromNodeId)?.push(edge.toNodeId);
  }

  const depthByNode = new Map<string, number>();
  if (graph.nodes.some((n) => n.nodeId === graph.startNodeId)) {
    const queue: string[] = [graph.startNodeId];
    depthByNode.set(graph.startNodeId, 0);
    while (queue.length > 0) {
      const current = queue.shift()!;
      const depth = depthByNode.get(current)!;
      for (const next of adjacency.get(current) ?? []) {
        if (!depthByNode.has(next)) {
          depthByNode.set(next, depth + 1);
          queue.push(next);
        }
      }
    }
  }

  const maxDepth = Math.max(0, ...Array.from(depthByNode.values()));
  const unreachableColumn = maxDepth + 1;

  const rowCountByColumn = new Map<number, number>();
  const positions = new Map<string, NodePosition>();

  for (const node of graph.nodes) {
    const column = depthByNode.get(node.nodeId) ?? unreachableColumn;
    const row = rowCountByColumn.get(column) ?? 0;
    rowCountByColumn.set(column, row + 1);
    positions.set(node.nodeId, { x: LEFT_MARGIN + column * COLUMN_WIDTH, y: TOP_MARGIN + row * ROW_HEIGHT });
  }

  return positions;
}

export const NODE_WIDTH = 200;
export const NODE_HEIGHT = 64;
