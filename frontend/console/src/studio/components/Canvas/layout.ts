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

/** Which way the graph's main flow reads - added 2026-11-01 per the user's own request ("is it
 * possible to [have] vertical flows"). A pure rendering preference, never stored on WorkflowGraph
 * itself (no x/y is - see this file's own header), so switching it is always non-destructive. */
export type LayoutDirection = 'horizontal' | 'vertical';

/**
 * Computes a simple layered (BFS-depth) layout: the start node's depth is 0, every other
 * reachable node's depth is one more than its shallowest predecessor, and unreachable nodes are
 * placed in one trailing column/row so they are still visible (and visually obviously disconnected)
 * rather than silently overlapping another node at the origin.
 *
 * Steps:
 * 1. BFS from startNodeId, recording each node's depth (its "layer") the first time it is reached.
 * 2. Within a layer, place nodes in the order they were first discovered, evenly spaced along the
 *    cross axis. In "horizontal" direction (the original, default behavior), layer -> column (x)
 *    and sibling order -> row (y) - the flow reads left to right. In "vertical", layer -> row (y)
 *    and sibling order -> column (x) - the flow reads top to bottom instead. Only which axis each
 *    number maps to changes; the BFS/grouping logic itself is identical either way.
 * 3. Any node never reached by the BFS (the validator's own UNREACHABLE_NODE case) goes into one
 *    extra trailing layer, so an invalid graph still renders every node somewhere.
 */
export function computeLayout(graph: WorkflowGraph, direction: LayoutDirection = 'horizontal'): ReadonlyMap<string, NodePosition> {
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
    const layer = depthByNode.get(node.nodeId) ?? unreachableColumn;
    const siblingIndex = rowCountByColumn.get(layer) ?? 0;
    rowCountByColumn.set(layer, siblingIndex + 1);
    positions.set(
      node.nodeId,
      direction === 'horizontal'
        ? { x: LEFT_MARGIN + layer * COLUMN_WIDTH, y: TOP_MARGIN + siblingIndex * ROW_HEIGHT }
        : { x: LEFT_MARGIN + siblingIndex * COLUMN_WIDTH, y: TOP_MARGIN + layer * ROW_HEIGHT },
    );
  }

  return positions;
}

export const NODE_WIDTH = 200;
export const NODE_HEIGHT = 64;
