// File: bundles.ts
// Bundling of lines that share a target. When several steps each send a line (for example "On error") to the same
// end node, drawing each one on its own produces a tangle of overlapping lanes. A bundle gives them ONE lane beside
// the main column: each line leaves its source, runs a short stub to the lane and stops on it, and one line (the
// trunk, from the first source along the flow) carries on down the lane into the target. The target therefore gets
// one entry line, and the lane carries one label.
//
// The host says which edges may bundle by giving them the same key (`FlowEdgeStyle.bundleKey`); this file never knows
// what the key means. Pure geometry: no React, no DOM.

import { NODE_HEIGHT, NODE_WIDTH, type LayoutDirection, type NodePosition } from './types';

/** How far past the furthest node a vertical-layout lane runs (to its right), in canvas units. */
export const BUNDLE_LANE_GAP_VERTICAL = 36;
/** How far below the lowest node a horizontal-layout lane runs, in canvas units (further than a loop line, so the two never share a lane). */
export const BUNDLE_LANE_GAP_HORIZONTAL = 68;
/** Distance between the lanes of two different bundles that would otherwise share one. */
export const BUNDLE_LANE_SPACING = 18;

/** One edge that may join a bundle. */
export interface BundleCandidate {
  readonly id: string;
  readonly from: string;
  readonly to: string;
  /** Edges with the same key and the same target bundle together; absent means never. */
  readonly key?: string;
  /** Loop-closing, bypass and explicit-route lines never bundle. */
  readonly excluded?: boolean;
}

/** Where one edge sits in its bundle. */
export interface BundleSlot {
  /** The lane: an x coordinate in vertical layout, a y coordinate in horizontal layout. */
  readonly lane: number;
  /** The trunk runs down the lane into the target; a stub stops on the lane. */
  readonly role: 'trunk' | 'stub';
  /** The trunk's edge id (the one line that shows the label and enters the target). */
  readonly trunkId: string;
  /** Every edge id of the bundle. */
  readonly memberIds: readonly string[];
}

/**
 * Plans the bundles of a canvas.
 * @param edges The edges that may bundle.
 * @param positions Top-left of every visible node.
 * @param direction Which way the flow reads.
 * @returns A slot per bundled edge id; an edge missing from the map is drawn on its own.
 * @remarks
 * Steps:
 * 1. Group candidates by key and target; a group needs two or more members whose source lies before the target along the flow.
 * 2. Order each group by source position along the flow; the first is the trunk.
 * 3. Put the lane beyond every node that sits in the band between the first source and the target (to the right in vertical layout, below in horizontal), so the lane never runs through a node; a second bundle that would land on the same lane is moved over by BUNDLE_LANE_SPACING.
 */
export function planBundles(edges: readonly BundleCandidate[], positions: ReadonlyMap<string, NodePosition>, direction: LayoutDirection): Map<string, BundleSlot> {
  const vertical = direction === 'vertical';
  const groups = new Map<string, BundleCandidate[]>();
  for (const edge of edges) {
    if (!edge.key || edge.excluded) continue;
    const from = positions.get(edge.from);
    const to = positions.get(edge.to);
    if (!from || !to) continue;
    if ((vertical ? from.y : from.x) >= (vertical ? to.y : to.x)) continue;
    const groupKey = `${edge.key}|${edge.to}`;
    const list = groups.get(groupKey);
    if (list) list.push(edge);
    else groups.set(groupKey, [edge]);
  }
  const result = new Map<string, BundleSlot>();
  const usedLanes: number[] = [];
  for (const members of groups.values()) {
    if (members.length < 2) continue;
    const ordered = [...members].sort((a, b) => {
      const pa = positions.get(a.from)!;
      const pb = positions.get(b.from)!;
      return vertical ? pa.y - pb.y || pa.x - pb.x : pa.x - pb.x || pa.y - pb.y;
    });
    const target = positions.get(ordered[0].to)!;
    const first = positions.get(ordered[0].from)!;
    const bandStart = vertical ? first.y : first.x;
    const bandEnd = vertical ? target.y + NODE_HEIGHT : target.x + NODE_WIDTH;
    let reach = -Infinity;
    for (const p of positions.values()) {
      const start = vertical ? p.y : p.x;
      const end = vertical ? p.y + NODE_HEIGHT : p.x + NODE_WIDTH;
      if (end < bandStart || start > bandEnd) continue;
      reach = Math.max(reach, vertical ? p.x + NODE_WIDTH : p.y + NODE_HEIGHT);
    }
    let lane = reach + (vertical ? BUNDLE_LANE_GAP_VERTICAL : BUNDLE_LANE_GAP_HORIZONTAL);
    while (usedLanes.some((l) => Math.abs(l - lane) < BUNDLE_LANE_SPACING - 1)) lane += BUNDLE_LANE_SPACING;
    usedLanes.push(lane);
    const memberIds = ordered.map((m) => m.id);
    ordered.forEach((member, index) => result.set(member.id, { lane, role: index === 0 ? 'trunk' : 'stub', trunkId: ordered[0].id, memberIds }));
  }
  return result;
}
