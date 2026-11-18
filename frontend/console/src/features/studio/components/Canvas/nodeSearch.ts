// File: nodeSearch.ts
// Pure matching behind the canvas "find node" box (Ctrl+F). On a 40-node workflow nobody can scan
// the canvas for "Validate Invoice"; this ranks nodes by how well a typed query matches their
// display name, id, or type so the best hit is first. Kept pure for unit tests.

import type { GraphNode } from '../../domain/types';

/** One search hit. */
export interface NodeSearchResult {
  readonly nodeId: string;
  /** What to show for the node: its display name, falling back to its id. */
  readonly label: string;
  readonly nodeType: string;
}

/**
 * Finds nodes matching `query` (case-insensitive substring over display name, node id, and type id).
 *
 * Ranking: label starts-with (best) < label contains < id/type contains; ties keep graph order so
 * results are stable while typing. An empty or whitespace-only query returns nothing (the box is
 * a search, not a node list). At most `limit` hits are returned.
 */
export function searchNodes(nodes: readonly GraphNode[], query: string, limit = 8): NodeSearchResult[] {
  const q = query.trim().toLowerCase();
  if (!q) return [];

  const scored: Array<{ rank: number; index: number; result: NodeSearchResult }> = [];
  nodes.forEach((node, index) => {
    const label = node.displayName ?? node.nodeId;
    const labelLower = label.toLowerCase();
    let rank: number | null = null;
    if (labelLower.startsWith(q)) rank = 0;
    else if (labelLower.includes(q)) rank = 1;
    else if (node.nodeId.toLowerCase().includes(q) || node.nodeType.toLowerCase().includes(q)) rank = 2;
    if (rank !== null) scored.push({ rank, index, result: { nodeId: node.nodeId, label, nodeType: node.nodeType } });
  });

  return scored
    .sort((a, b) => a.rank - b.rank || a.index - b.index)
    .slice(0, limit)
    .map((s) => s.result);
}
