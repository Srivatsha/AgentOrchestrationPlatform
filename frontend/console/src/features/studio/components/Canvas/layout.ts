// File: layout.ts
// Deterministic, presentation-only auto-layout for the canvas - computed fresh from the graph
// document on every render (never stored as separate, independently-mutable state), so there is no
// second source of truth to desync from the graph document undo/redo already governs. Node
// positions are NOT part of WorkflowGraph (the real wire shape carries no x/y - GraphNodeHttpDto
// has no such field), so this is purely a rendering concern, kept out of domain/ entirely.

import { NODE_HEIGHT, NODE_WIDTH, type LayoutDirection, type NodePosition } from '@flow-canvas';
import type { WorkflowGraph } from '../../domain/types';

// The node box, a node's position and the flow direction are generic canvas vocabulary and live in the
// flow-canvas package; they are re-exported here so the many Studio files that already import them from
// this module keep working.
export { NODE_HEIGHT, NODE_WIDTH };
export type { LayoutDirection, NodePosition };

const COLUMN_WIDTH = 240;
const ROW_HEIGHT = 110;
const LEFT_MARGIN = 40;
/** Vertical layout leaves room on the left for loop-closing lines, which run down the left side, and their "retry loop" label (owner, 2026-11-25). */
const VERTICAL_LEFT_MARGIN = 140;
const TOP_MARGIN = 40;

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
        : { x: VERTICAL_LEFT_MARGIN + siblingIndex * COLUMN_WIDTH, y: TOP_MARGIN + layer * ROW_HEIGHT },
    );
  }

  return positions;
}

/**
 * Removes any override entry whose node id no longer exists in the current graph - the minimum
 * reset rule GraphCanvas.tsx's own manual drag-position override map (a `Map<nodeId, NodePosition>`
 * of session-local overrides this file's own auto layout above never knows about) must apply on
 * every graph change: a REMOVE_NODE, or an UNDO that un-does the ADD_NODE which created a node,
 * both leave a stale override pointing at an id that no longer exists, and that id could later be
 * reused by an unrelated new node that should NOT inherit a position some other, long-gone node was
 * dragged to.
 *
 * Returns the SAME Map reference when nothing actually needed removing (common case: most graph
 * edits don't remove a dragged node), so a caller can pass the result straight into useState's
 * updater and get React's own referential-equality re-render bail-out for free.
 */
export function prunePositionOverrides(
  overrides: ReadonlyMap<string, NodePosition>,
  currentNodeIds: ReadonlySet<string>,
): ReadonlyMap<string, NodePosition> {
  let next: Map<string, NodePosition> | null = null;
  for (const nodeId of overrides.keys()) {
    if (!currentNodeIds.has(nodeId)) {
      if (!next) {
        next = new Map(overrides);
      }
      next.delete(nodeId);
    }
  }
  return next ?? overrides;
}

/**
 * Merges the auto-computed layout with the author's own manual drag overrides, overrides winning
 * for any node id present in both - this is the single place that resolves "where does this node
 * actually render," so the pure auto layout above and GraphCanvas.tsx's override map can never
 * drift into two different answers for the same node (EdgeLine.tsx and AddNextNodeMenu.tsx both
 * anchor to whatever this function returns, never to the raw `computeLayout` result directly).
 *
 * An override for a node id absent from `layout` (e.g. a node removed in the same render the
 * override map hasn't been pruned for yet via {@link prunePositionOverrides}) is silently ignored
 * rather than inventing a new entry - `layout`'s own key set is always authoritative for "which
 * nodes exist right now."
 */
export function mergeWithPositionOverrides(
  layout: ReadonlyMap<string, NodePosition>,
  overrides: ReadonlyMap<string, NodePosition>,
): ReadonlyMap<string, NodePosition> {
  if (overrides.size === 0) {
    return layout;
  }
  const merged = new Map(layout);
  for (const [nodeId, position] of overrides) {
    if (merged.has(nodeId)) {
      merged.set(nodeId, position);
    }
  }
  return merged;
}
