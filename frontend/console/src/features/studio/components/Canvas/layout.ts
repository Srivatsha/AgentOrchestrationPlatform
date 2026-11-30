// File: layout.ts
// Deterministic, presentation-only auto-layout for the canvas - computed fresh from the graph
// document on every render (never stored as separate, independently-mutable state), so there is no
// second source of truth to desync from the graph document undo/redo already governs. Node
// positions are NOT part of WorkflowGraph (the real wire shape carries no x/y - GraphNodeHttpDto
// has no such field), so this is purely a rendering concern, kept out of domain/ entirely.

import { NODE_HEIGHT, NODE_WIDTH, computeFrameBounds, rectsIntersect, type FlowFrameData, type LayoutDirection, type NodePosition, type Rect } from '@flow-canvas';
import { terminalCaptionLayout } from './nodeText';
import { TERMINAL_TYPE_ID } from '../../domain/nodeTypes/terminalNodeType';
import { deriveLoopMemberships } from '../../domain/loops/loopMembership';
import type { WorkflowGraph } from '../../domain/types';

// The node box, a node's position and the flow direction are generic canvas vocabulary and live in the
// flow-canvas package; they are re-exported here so the many Studio files that already import them from
// this module keep working.
export { NODE_HEIGHT, NODE_WIDTH };
export type { LayoutDirection, NodePosition };

/** Across (vertical layout) or along (horizontal layout) the flow, between neighbouring nodes: 100 clear of the 200-wide box, room for a word such as "Approved" on the line between them (owner request, 2026-11-29; was 240). */
const COLUMN_WIDTH = 300;
/** Down (vertical layout) or across (horizontal layout) between rows: a 64-high box, a two-line end caption under or over it, and room for a line to turn (owner request, 2026-11-29; was 110). */
const ROW_HEIGHT = 130;
const LEFT_MARGIN = 40;
/** Vertical layout leaves room on the left for loop-closing lines, which run down the left side, and their "retry loop" label (owner, 2026-11-25). */
const VERTICAL_LEFT_MARGIN = 140;
const TOP_MARGIN = 40;
/** Gap kept between a frame and a step moved out of its area. */
const FRAME_CLEARANCE = 24;
/** Smallest gap, down the page, from a For Each to its first body step: the frame's padding and header band (88) plus 62 for the "Each row" pill and the turn of the line into the frame (vertical layout). */
const LOOP_GAP_VERTICAL = 150;
/** Smallest gap, across the page, from a For Each to its first body step: the frame's padding plus room for the "Each row" pill on the level line (horizontal layout). */
const LOOP_GAP_HORIZONTAL = 140;
/** Room kept above the topmost frame in horizontal layout, for the exit line and its word. */
const LOOP_TOP_ROOM = 64;
/** Room kept left of the leftmost body step in vertical layout, for the loop-back line (36) and its word. */
const LOOP_LEFT_ROOM = 140;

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
 * 4. For Each frames (build-studio-loop-frame): the steps after a loop start one layer beyond its body (or beyond the
 *    reserved empty-body column), so the frame drawn around the body never sits on top of them, and everything
 *    downstream of those steps shifts with them.
 * 5. Any non-member that still lands inside a frame (a branch beside the body) is moved just below the frame, along the
 *    cross axis. Hand-placed positions are applied afterwards and are never moved: a step the author drags over a frame
 *    simply stays where it was put.
 * 6. (2026-11-29, run page loop frame fix) Before step 5, each For Each gets the gap its frame header and words need between it and
 *    its first body step (`reserveLoopSpace`), and afterwards the layout is shifted so the frame header, the exit line and the
 *    loop-back line stay on the canvas (`keepLoopLinesOnCanvas`). Studio and the run page both start from this layout, so they agree.
 */
export function computeLayout(graph: WorkflowGraph, direction: LayoutDirection = 'horizontal', legacyOrdering = false): ReadonlyMap<string, NodePosition> {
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

  // Forward placement (2026-11-29): a step sits after its LATEST feeder, so a forward line never climbs; only loop-backs go up.
  if (!legacyOrdering) for (const [id, depth] of forwardDepths(graph)) depthByNode.set(id, depth);
  pushAfterLoopLayers(graph, adjacency, depthByNode);
  deepenTerminals(graph, depthByNode);

  const maxDepth = Math.max(0, ...Array.from(depthByNode.values()));
  const unreachableColumn = maxDepth + 1;

  const orderInLayer = legacyOrdering ? new Map<string, number>() : orderLayers(graph, depthByNode, unreachableColumn);
  const rowCountByColumn = new Map<number, number>();
  const positions = new Map<string, NodePosition>();

  for (const node of graph.nodes) {
    const layer = depthByNode.get(node.nodeId) ?? unreachableColumn;
    const siblingIndex = orderInLayer.get(node.nodeId) ?? rowCountByColumn.get(layer) ?? 0;
    rowCountByColumn.set(layer, (rowCountByColumn.get(layer) ?? 0) + 1);
    positions.set(
      node.nodeId,
      direction === 'horizontal'
        ? { x: LEFT_MARGIN + layer * COLUMN_WIDTH, y: TOP_MARGIN + siblingIndex * ROW_HEIGHT }
        : { x: VERTICAL_LEFT_MARGIN + siblingIndex * COLUMN_WIDTH, y: TOP_MARGIN + layer * ROW_HEIGHT },
    );
  }

  reserveLoopSpace(graph, positions, direction);
  keepAfterLoopBeyondFrames(graph, positions, direction);
  avoidFrames(graph, positions, direction);
  separateBoxes(graph, positions, direction);
  return keepLoopLinesOnCanvas(graph, positions, direction);
}

/**
 * Layers by the longest forward path from the start, ignoring the edges that close a cycle (a loop-back).
 * @param graph The workflow graph.
 * @returns The layer of every step reachable from the start.
 * @remarks
 * Steps:
 * 1. Walk depth-first from the start; an edge to a step still on the walk's stack closes a cycle and is set aside.
 * 2. Take the steps in reverse finishing order (a topological order of the remaining edges).
 * 3. A step's layer is one more than its deepest feeder over the remaining edges, so every forward line runs from an earlier layer to a later one.
 */
function forwardDepths(graph: WorkflowGraph): Map<string, number> {
  const depth = new Map<string, number>();
  const ids = new Set(graph.nodes.map((n) => n.nodeId));
  if (!ids.has(graph.startNodeId)) return depth;
  const outgoing = new Map<string, string[]>();
  for (const e of graph.edges) if (ids.has(e.fromNodeId) && ids.has(e.toNodeId)) outgoing.set(e.fromNodeId, [...(outgoing.get(e.fromNodeId) ?? []), e.toNodeId]);
  const state = new Map<string, 'open' | 'done'>();
  const back = new Set<string>();
  const finished: string[] = [];
  const stack: { id: string; next: number }[] = [{ id: graph.startNodeId, next: 0 }];
  state.set(graph.startNodeId, 'open');
  while (stack.length > 0) {
    const top = stack[stack.length - 1];
    const targets = outgoing.get(top.id) ?? [];
    if (top.next >= targets.length) {
      state.set(top.id, 'done');
      finished.push(top.id);
      stack.pop();
      continue;
    }
    const to = targets[top.next];
    top.next += 1;
    const seen = state.get(to);
    if (seen === 'open') back.add(`${top.id}>${to}`);
    else if (seen === undefined) {
      state.set(to, 'open');
      stack.push({ id: to, next: 0 });
    }
  }
  depth.set(graph.startNodeId, 0);
  for (const id of [...finished].reverse()) {
    const d = depth.get(id) ?? 0;
    depth.set(id, d);
    for (const to of outgoing.get(id) ?? []) {
      if (back.has(`${id}>${to}`)) continue;
      depth.set(to, Math.max(depth.get(to) ?? 0, d + 1));
    }
  }
  return depth;
}

/**
 * Orders the steps inside each layer to cut line crossings (barycenter sweeps), keeping each For Each's body together.
 * @param graph The workflow graph.
 * @param depthByNode The layer of each step.
 * @param unreachableLayer The layer that holds steps with none.
 * @returns The place (0, 1, 2 ...) of every step within its layer.
 * @remarks
 * Steps:
 * 1. Start from the graph's own order, so a graph with nothing to untangle keeps its familiar look.
 * 2. Sweep down (each layer ordered by the mean place of the steps feeding it) and up (by the mean place of the steps it feeds), four rounds, stable on ties.
 * 3. The body steps of one For Each that share a layer move as one block, at the mean of their members, so a frame is never split by a step that is not in it.
 * 4. Lines that close a cycle (a loop-back, from a later layer to an earlier or the same one) are not counted.
 */
function orderLayers(graph: WorkflowGraph, depthByNode: ReadonlyMap<string, number>, unreachableLayer: number): Map<string, number> {
  const layerOf = (id: string) => depthByNode.get(id) ?? unreachableLayer;
  const layers = new Map<number, string[]>();
  for (const n of graph.nodes) layers.set(layerOf(n.nodeId), [...(layers.get(layerOf(n.nodeId)) ?? []), n.nodeId]);
  const feeders = new Map<string, string[]>();
  const followers = new Map<string, string[]>();
  const byId = new Map(graph.nodes.map((n) => [n.nodeId, n]));
  const link = (from: string, to: string) => {
    feeders.set(to, [...(feeders.get(to) ?? []), from]);
    followers.set(from, [...(followers.get(from) ?? []), to]);
  };
  for (const e of graph.edges) {
    if (!depthByNode.has(e.fromNodeId) || !depthByNode.has(e.toNodeId) || layerOf(e.fromNodeId) >= layerOf(e.toNodeId)) continue;
    const span = layerOf(e.toNodeId) - layerOf(e.fromNodeId);
    // A line that skips layers keeps a slot free in each layer it passes (a "dummy" step), so no step is put on its path. Error lines into an end
    // bundle on a lane beside the column, and a For Each's exit runs round its frame, so neither reserves slots.
    const bundled = e.conditionType === 'OnFailure' && byId.get(e.toNodeId)?.nodeType === TERMINAL_TYPE_ID;
    const exit = byId.get(e.fromNodeId)?.nodeType === 'loop.foreach' && e.conditionType === 'Always';
    if (span <= 1 || bundled || exit) {
      link(e.fromNodeId, e.toNodeId);
      continue;
    }
    let previous = e.fromNodeId;
    for (let layer = layerOf(e.fromNodeId) + 1; layer < layerOf(e.toNodeId); layer += 1) {
      const dummy = `~${e.edgeId}~${layer}`;
      layers.set(layer, [...(layers.get(layer) ?? []), dummy]);
      link(previous, dummy);
      previous = dummy;
    }
    link(previous, e.toNodeId);
  }
  const groupOf = new Map<string, string>();
  for (const m of deriveLoopMemberships(graph).sort((a, b) => b.memberIds.length - a.memberIds.length)) for (const id of m.memberIds) groupOf.set(id, m.loopNodeId);
  const place = new Map<string, number>();
  const refresh = () => {
    for (const ids of layers.values()) ids.forEach((id, i) => place.set(id, i));
  };
  refresh();
  const sweep = (layerNo: number, neighbours: ReadonlyMap<string, string[]>) => {
    const ids = layers.get(layerNo);
    if (!ids || ids.length < 2) return;
    const value = (id: string) => {
      const ns = neighbours.get(id) ?? [];
      return ns.length === 0 ? place.get(id)! : ns.reduce((sum, n) => sum + place.get(n)!, 0) / ns.length;
    };
    const items: { ids: string[]; value: number; first: number }[] = [];
    const grouped = new Map<string, string[]>();
    for (const id of ids) {
      const g = groupOf.get(id);
      if (g === undefined) items.push({ ids: [id], value: value(id), first: place.get(id)! });
      else grouped.set(g, [...(grouped.get(g) ?? []), id]);
    }
    for (const members of grouped.values()) {
      const sorted = [...members].sort((a, b) => value(a) - value(b) || place.get(a)! - place.get(b)!);
      items.push({ ids: sorted, value: members.reduce((s, id) => s + value(id), 0) / members.length, first: Math.min(...members.map((id) => place.get(id)!)) });
    }
    items.sort((a, b) => a.value - b.value || a.first - b.first);
    layers.set(layerNo, items.flatMap((i) => i.ids));
    refresh();
  };
  const layerNumbers = [...layers.keys()].sort((a, b) => a - b);
  for (let round = 0; round < 4; round += 1) {
    for (const l of layerNumbers) sweep(l, feeders);
    for (const l of [...layerNumbers].reverse()) sweep(l, followers);
  }
  for (const key of [...place.keys()]) if (key.startsWith('~')) place.delete(key);
  return place;
}

/** Room kept between a frame's far edge and the steps after its loop: the exit line's turn above the target (24) and its arrowhead, down the page. */
const AFTER_LOOP_GAP_VERTICAL = 72;
/** Room kept between a frame's far edge and the steps after its loop, across the page (horizontal layout). */
const AFTER_LOOP_GAP_HORIZONTAL = 56;
/** Space kept between two boxes (a node, or an end node with its caption) by the overlap rule. */
const BOX_GAP = 10;

/**
 * Puts every step that runs after a For Each beyond the whole frame, treating the frame as one block (owner request, 2026-11-29).
 * @param graph The workflow graph.
 * @param positions Positions to adjust in place.
 * @param direction Which way the flow reads.
 * @remarks
 * Steps:
 * 1. For each loop that has a framed body, smallest first, collect the steps after it: everything reachable from its exit (Always) targets without entering the loop or its body.
 * 2. Take the frame's bounds from the current positions; the steps after the loop must start at least AFTER_LOOP_GAP beyond its far edge along the flow (below it in vertical layout, right of it in horizontal layout).
 * 3. When the nearest of them starts closer, move all of them together along the flow by the shortfall, so their layout relative to each other is kept.
 */
function keepAfterLoopBeyondFrames(graph: WorkflowGraph, positions: Map<string, NodePosition>, direction: LayoutDirection): void {
  const vertical = direction === 'vertical';
  const outgoing = new Map<string, string[]>();
  for (const e of graph.edges) outgoing.set(e.fromNodeId, [...(outgoing.get(e.fromNodeId) ?? []), e.toNodeId]);
  for (const m of deriveLoopMemberships(graph).sort((a, b) => a.memberIds.length - b.memberIds.length)) {
    if (m.memberIds.length === 0 || !positions.has(m.loopNodeId)) continue;
    const inside = new Set([m.loopNodeId, ...m.memberIds]);
    const after = new Set<string>();
    const stack = m.exitEdges.map((e) => e.toNodeId);
    while (stack.length > 0) {
      const id = stack.pop()!;
      if (after.has(id) || inside.has(id)) continue;
      after.add(id);
      for (const next of outgoing.get(id) ?? []) stack.push(next);
    }
    const placed = [...after].filter((id) => positions.has(id));
    if (placed.length === 0) continue;
    const frame: FlowFrameData = { id: m.loopNodeId, variant: 'loop', ownerNodeId: m.loopNodeId, memberNodeIds: m.memberIds, collapsed: false, header: { title: '' } };
    const rect = computeFrameBounds([frame], positions, direction).get(m.loopNodeId);
    if (!rect) continue;
    const need = vertical ? rect.y + rect.height + AFTER_LOOP_GAP_VERTICAL : rect.x + rect.width + AFTER_LOOP_GAP_HORIZONTAL;
    const nearest = Math.min(...placed.map((id) => (vertical ? positions.get(id)!.y : positions.get(id)!.x)));
    const shortfall = need - nearest;
    if (shortfall <= 0) continue;
    for (const id of placed) {
      const p = positions.get(id)!;
      positions.set(id, vertical ? { x: p.x, y: p.y + shortfall } : { x: p.x + shortfall, y: p.y });
    }
  }
}

/**
 * The overlap rule: no node box, end circle or end caption overlaps another box or a frame it is not part of.
 * @param graph The workflow graph.
 * @param positions Positions to adjust in place.
 * @param direction Which way the flow reads.
 * @remarks
 * Steps:
 * 1. Visit nodes along the flow (then across it), so earlier rows keep their places.
 * 2. A node's boxes are its own box and, for an end node, its caption box (below it in vertical layout, above it in horizontal layout).
 * 3. While any of them touches a box already placed (BOX_GAP apart) or a frame that does not hold the node, slide the node across the flow by 20 units (right, or down), up to a limit.
 * Auto layout never produces an overlap on its own in ordinary graphs, so this only acts on the odd case (a side column of ends, a hand-drawn long chain).
 */
function separateBoxes(graph: WorkflowGraph, positions: Map<string, NodePosition>, direction: LayoutDirection): void {
  const vertical = direction === 'vertical';
  const memberships = deriveLoopMemberships(graph).filter((m) => m.memberIds.length > 0);
  const frameRects = new Map<string, Rect>();
  for (const m of memberships) {
    const frame: FlowFrameData = { id: m.loopNodeId, variant: 'loop', ownerNodeId: m.loopNodeId, memberNodeIds: m.memberIds, collapsed: false, header: { title: '' } };
    const rect = computeFrameBounds([frame], positions, direction).get(m.loopNodeId);
    if (rect) frameRects.set(m.loopNodeId, rect);
  }
  const heldBy = (id: string): Set<string> => new Set(memberships.filter((m) => m.memberIds.includes(id) || m.loopNodeId === id).map((m) => m.loopNodeId));
  const byId = new Map(graph.nodes.map((n) => [n.nodeId, n]));
  const boxesAt = (id: string, p: NodePosition): Rect[] => {
    const node = byId.get(id);
    const boxes: Rect[] = [{ x: p.x, y: p.y, width: NODE_WIDTH, height: NODE_HEIGHT }];
    if (node?.nodeType === TERMINAL_TYPE_ID) {
      const c = terminalCaptionLayout(node.displayName ?? node.nodeId, direction).box;
      boxes.push({ x: p.x + c.x, y: p.y + c.y, width: c.width, height: c.height });
    }
    return boxes;
  };
  const grow = (r: Rect): Rect => ({ x: r.x - BOX_GAP, y: r.y - BOX_GAP, width: r.width + 2 * BOX_GAP, height: r.height + 2 * BOX_GAP });
  const order = graph.nodes.map((n) => n.nodeId).filter((id) => positions.has(id)).sort((a, b) => {
    const pa = positions.get(a)!;
    const pb = positions.get(b)!;
    return vertical ? pa.y - pb.y || pa.x - pb.x : pa.x - pb.x || pa.y - pb.y;
  });
  const placed: Rect[] = [];
  for (const id of order) {
    let p = positions.get(id)!;
    const mine = heldBy(id);
    for (let tries = 0; tries < 120; tries += 1) {
      const boxes = boxesAt(id, p);
      const hitsPlaced = boxes.some((b) => placed.some((o) => rectsIntersect(grow(b), o)));
      const hitsFrame = [...frameRects].some(([loopId, r]) => !mine.has(loopId) && boxes.some((b) => rectsIntersect(b, r)));
      if (!hitsPlaced && !hitsFrame) break;
      p = vertical ? { x: p.x + 20, y: p.y } : { x: p.x, y: p.y + 20 };
    }
    positions.set(id, p);
    placed.push(...boxesAt(id, p));
  }
}

/**
 * Opens up the space a For Each frame needs between the For Each and its first body step.
 * @param graph The workflow graph.
 * @param positions Positions to adjust in place (the BFS layout).
 * @param direction Which way the flow reads.
 * @remarks
 * Steps:
 * 1. For each loop that has a body, smallest body first, find the gap along the flow between the For Each and the nearest body step. The frame's padding and header band reach back beyond that step toward the For Each, and the "each row" and "after all rows" words sit in the gap, so the gap must be at least LOOP_GAP_VERTICAL (or LOOP_GAP_HORIZONTAL).
 * 2. When it is smaller, move every step at or beyond the body entry along the flow by the shortfall. The For Each and everything before it stay, so the For Each never sits on the frame's header.
 * 3. A loop whose body is not after the For Each along the flow (a hand-placed oddity) is left alone; hand-placed positions are applied afterwards and are never moved.
 */
function reserveLoopSpace(graph: WorkflowGraph, positions: Map<string, NodePosition>, direction: LayoutDirection): void {
  const vertical = direction === 'vertical';
  const memberships = deriveLoopMemberships(graph).sort((a, b) => a.memberIds.length - b.memberIds.length);
  for (const m of memberships) {
    const owner = positions.get(m.loopNodeId);
    const bodyAt = m.memberIds.flatMap((id) => (positions.has(id) ? [positions.get(id)!] : []));
    if (!owner || bodyAt.length === 0) continue;
    const front = Math.min(...bodyAt.map((p) => (vertical ? p.y : p.x)));
    const ownerStart = vertical ? owner.y : owner.x;
    if (front < ownerStart) continue;
    const gap = front - (ownerStart + (vertical ? NODE_HEIGHT : NODE_WIDTH));
    const shortfall = (vertical ? LOOP_GAP_VERTICAL : LOOP_GAP_HORIZONTAL) - gap;
    if (shortfall <= 0) continue;
    for (const [id, p] of positions) {
      if ((vertical ? p.y : p.x) >= front - 0.01) positions.set(id, vertical ? { x: p.x, y: p.y + shortfall } : { x: p.x + shortfall, y: p.y });
    }
  }
}

/**
 * Moves the whole layout so a For Each's frame header, exit line and loop-back line (with their words) are inside the canvas.
 * @param graph The workflow graph.
 * @param positions Positions after the frames have been kept clear.
 * @param direction Which way the flow reads.
 * @returns The same positions, or a copy translated by the smallest amount that brings them in.
 * @remarks
 * Steps:
 * 1. Horizontal layout: the exit line runs above the topmost frame with its word above that, so the topmost frame needs LOOP_TOP_ROOM above it.
 * 2. Vertical layout: the loop-back line runs left of the body with its word to its left, so the leftmost body step needs LOOP_LEFT_ROOM to its left; the topmost frame needs a small margin.
 * 3. Shift every node by the shortfall (never negative), so relative positions, and so the frames, do not change.
 */
function keepLoopLinesOnCanvas(graph: WorkflowGraph, positions: Map<string, NodePosition>, direction: LayoutDirection): Map<string, NodePosition> {
  const memberships = deriveLoopMemberships(graph).filter((m) => m.memberIds.some((id) => positions.has(id)));
  if (memberships.length === 0) return positions;
  const frames: FlowFrameData[] = memberships.map((m) => ({ id: m.loopNodeId, variant: 'loop', ownerNodeId: m.loopNodeId, memberNodeIds: m.memberIds, collapsed: false, header: { title: '' } }));
  const bounds = [...computeFrameBounds(frames, positions, direction).values()];
  const topmost = Math.min(...bounds.map((b) => b.y));
  const leftmostBody = Math.min(...memberships.flatMap((m) => m.memberIds.flatMap((id) => (positions.has(id) ? [positions.get(id)!.x] : []))));
  const dy = Math.max(0, (direction === 'horizontal' ? LOOP_TOP_ROOM : TOP_MARGIN / 2) - topmost);
  const dx = direction === 'vertical' ? Math.max(0, LOOP_LEFT_ROOM - leftmostBody) : 0;
  if (dx === 0 && dy === 0) return positions;
  return new Map([...positions].map(([id, p]) => [id, { x: p.x + dx, y: p.y + dy }]));
}

/**
 * Moves an end node that several steps feed to one layer past the last of them (owner request, 2026-11-29), so every line into it
 * runs forward and several On error lines into one failed end can share one lane instead of some of them climbing back up.
 * Steps: for every terminal node with a layer, take the deepest layer among the steps that have an edge into it and move the terminal one beyond that when it is not already. Terminals have no outgoing edges, so nothing else moves.
 */
function deepenTerminals(graph: WorkflowGraph, depthByNode: Map<string, number>): void {
  const terminals = new Set(graph.nodes.filter((n) => n.nodeType === TERMINAL_TYPE_ID).map((n) => n.nodeId));
  for (const id of terminals) {
    const own = depthByNode.get(id);
    if (own === undefined) continue;
    const feeders = graph.edges.filter((e) => e.toNodeId === id && e.fromNodeId !== id && !terminals.has(e.fromNodeId)).map((e) => depthByNode.get(e.fromNodeId));
    const deepest = Math.max(own - 1, ...feeders.filter((d): d is number => d !== undefined));
    if (deepest + 1 > own) depthByNode.set(id, deepest + 1);
  }
}

/**
 * Moves the steps that follow a For Each one layer beyond its body, with everything downstream of them.
 * Steps: for each loop with the smallest body first, find the deepest layer used by its body (an empty body reserves the layer right after the loop); every step reached by an Always edge of the loop that sits at or above that layer, and everything reachable from it without entering the loop or its body, moves down by the difference.
 */
function pushAfterLoopLayers(graph: WorkflowGraph, adjacency: ReadonlyMap<string, string[]>, depthByNode: Map<string, number>): void {
  const memberships = deriveLoopMemberships(graph).sort((a, b) => a.memberIds.length - b.memberIds.length);
  for (const m of memberships) {
    const loopDepth = depthByNode.get(m.loopNodeId);
    if (loopDepth === undefined) continue;
    const body = new Set(m.memberIds);
    const deepest = m.memberIds.length === 0 ? loopDepth + 1 : Math.max(...m.memberIds.map((id) => depthByNode.get(id) ?? loopDepth + 1));
    for (const edge of m.exitEdges) {
      const start = edge.toNodeId;
      const startDepth = depthByNode.get(start);
      if (startDepth === undefined || body.has(start) || startDepth > deepest) continue;
      const delta = deepest + 1 - startDepth;
      const seen = new Set<string>();
      const stack = [start];
      while (stack.length > 0) {
        const id = stack.pop()!;
        if (seen.has(id) || body.has(id) || id === m.loopNodeId) continue;
        seen.add(id);
        depthByNode.set(id, (depthByNode.get(id) ?? 0) + delta);
        for (const next of adjacency.get(id) ?? []) stack.push(next);
      }
    }
  }
}

/**
 * Moves any step that is not in a frame out of that frame's area, just below it along the cross axis.
 * Steps: build each frame from the graph (owner and members), smallest first; for every other node whose box overlaps the frame and which is neither the owner nor a member, place it below the frame (right of it in vertical layout) with a small gap.
 */
function avoidFrames(graph: WorkflowGraph, positions: Map<string, NodePosition>, direction: LayoutDirection): Map<string, NodePosition> {
  const memberships = deriveLoopMemberships(graph);
  if (memberships.length === 0) return positions;
  const frames: FlowFrameData[] = memberships.map((m) => ({ id: m.loopNodeId, variant: 'loop', ownerNodeId: m.loopNodeId, memberNodeIds: m.memberIds, collapsed: false, header: { title: '' } }));
  const bounds = computeFrameBounds(frames, positions, direction);
  for (const m of [...memberships].sort((a, b) => a.memberIds.length - b.memberIds.length)) {
    const rect = bounds.get(m.loopNodeId);
    if (!rect) continue;
    const inside = new Set([m.loopNodeId, ...m.memberIds]);
    for (const [id, p] of positions) {
      if (inside.has(id)) continue;
      if (!rectsIntersect(rect, { x: p.x, y: p.y, width: NODE_WIDTH, height: NODE_HEIGHT })) continue;
      positions.set(id, direction === 'horizontal' ? { x: p.x, y: rect.y + rect.height + FRAME_CLEARANCE } : { x: rect.x + rect.width + FRAME_CLEARANCE, y: p.y });
    }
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
