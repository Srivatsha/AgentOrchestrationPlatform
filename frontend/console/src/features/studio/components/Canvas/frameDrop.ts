// File: frameDrop.ts
// Decides what a finished node drag means for the For Each frames: a loose step released inside a frame joins that
// loop, a body step released outside its frame leaves it. Pure geometry over the frames the canvas draws; the graph
// edits themselves are in state/loopFrameOps.ts and the page applies them as one undo step.

import { NODE_HEIGHT, NODE_WIDTH, computeFrameBounds, type FlowFrameData, type LayoutDirection, type NodePosition, type Rect } from '@flow-canvas';

/** What dropping a node means. */
export type FrameDrop = { readonly kind: 'into'; readonly loopNodeId: string } | { readonly kind: 'out'; readonly loopNodeId: string };

/** True when a point lies inside a rectangle. */
function contains(rect: Rect, x: number, y: number): boolean {
  return x >= rect.x && x <= rect.x + rect.width && y >= rect.y && y <= rect.y + rect.height;
}

/**
 * Works out whether a dragged node joined or left a frame.
 * @param frames The frames on the canvas (owner = the For Each node).
 * @param positions Where every node is now, after the drag.
 * @param direction Which way the flow reads.
 * @param nodeId The node that was dragged.
 * @returns `into` the smallest open frame that holds the node's centre when the node belongs to no frame's body; `out` of the smallest frame it belongs to but no longer sits inside; null when nothing changes (including when the node is itself a For Each, whose frame moves with it).
 * @remarks
 * Steps:
 * 1. A For Each (an owner of a frame) never joins or leaves a frame by dragging.
 * 2. For each frame the node is a member of, smallest first, recompute that frame's bounds WITHOUT the node (the live frame has stretched to follow it). If the node's centre is outside, it left that frame: report `out`. Collapsed frames and frames with no other members use the empty-frame area.
 * 3. A node that is a member of some frame and still inside all of them stays put.
 * 4. A node that belongs to no frame and whose centre lies inside an open frame's bounds (smallest first) joined it: report `into`. The frame it would join must not be one it owns.
 */
export function decideFrameDrop(frames: readonly FlowFrameData[], positions: ReadonlyMap<string, NodePosition>, direction: LayoutDirection, nodeId: string): FrameDrop | null {
  if (frames.some((f) => f.ownerNodeId === nodeId)) return null;
  const position = positions.get(nodeId);
  if (!position) return null;
  const cx = position.x + NODE_WIDTH / 2;
  const cy = position.y + NODE_HEIGHT / 2;
  const open = frames.filter((f) => !f.collapsed);
  const bySize = [...open].sort((a, b) => a.memberNodeIds.length - b.memberNodeIds.length);

  const memberOf = bySize.filter((f) => f.memberNodeIds.includes(nodeId));
  for (const frame of memberOf) {
    const without = open.map((f) => (f.id === frame.id ? { ...f, memberNodeIds: f.memberNodeIds.filter((m) => m !== nodeId) } : f));
    const bounds = computeFrameBounds(without, positions, direction).get(frame.id);
    if (bounds && !contains(bounds, cx, cy)) return { kind: 'out', loopNodeId: frame.ownerNodeId };
  }
  if (memberOf.length > 0) return null;

  const bounds = computeFrameBounds(open, positions, direction);
  for (const frame of bySize) {
    const rect = bounds.get(frame.id);
    if (rect && contains(rect, cx, cy)) return { kind: 'into', loopNodeId: frame.ownerNodeId };
  }
  return null;
}
